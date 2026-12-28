"""Fetch immutable dependencies from booth-worker, HTTPS or local mirrors without leaking credentials."""

from contextlib import contextmanager
from dataclasses import dataclass
import hashlib
import http.client
import math
import ntpath
import os
from pathlib import Path
import re
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request


WORKER_USER_AGENT = "vrc-avatars-restore/1"
_INTERVAL = 15
_RETRYABLE_HTTP = frozenset({429, 500, 502, 503, 504})
_CACHE_STATUSES = frozenset({"HIT", "MISS", "EXPIRED", "STALE", "BYPASS", "REVALIDATED", "UPDATING", "DYNAMIC",
                             "NONE", "UNKNOWN", "NONE/UNKNOWN"})


def sha256(path: Path) -> str:
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def check_hash(value: str) -> str:
    if not isinstance(value, str) or not re.fullmatch(r"[0-9a-f]{64}", value):
        raise ValueError("Expected a lowercase SHA-256 digest")
    return value


def relative_path(name: str) -> str:
    # Interpret lock paths identically on Windows and in the Linux contract tests.
    if (not isinstance(name, str) or "\\" in name or any(
            part in ("", ".", "..") or ntpath.isreserved(part) or part.endswith((" ", "."))
            for part in name.split("/"))):
        raise ValueError(f"Invalid relative path: {name!r}")
    return name


@dataclass(frozen=True)
class Source:
    uri: str
    sha256: str
    size: int

    def __post_init__(self):
        check_hash(self.sha256)
        if type(self.size) is not int or self.size <= 0:
            raise ValueError("Expected a positive download size")
        u = urllib.parse.urlsplit(self.uri)
        if (u.scheme not in {"file", "https", "booth"} or u.username is not None or
                u.password is not None or u.fragment or not u.path.startswith("/")):
            raise ValueError("Expected file://, https:// or booth:/// without credentials or fragments")
        if u.scheme == "booth":
            if u.netloc != "" or u.query or u.path.startswith("//"):
                raise ValueError("Use booth:///<relative path>")
            relative_path(self.name)
        elif u.scheme == "file":
            if u.netloc not in ("", "localhost") or u.query or u.path.startswith("//"):
                raise ValueError("Use a local file URI")
        elif not u.hostname:
            raise ValueError("Expected an HTTPS host")

    @property
    def name(self) -> str:
        return urllib.parse.unquote(urllib.parse.urlsplit(self.uri).path[1:], errors="strict")

    def verify(self, path: Path) -> None:
        if (path.is_symlink() or not path.is_file() or path.stat().st_size != self.size
                or sha256(path) != self.sha256):
            raise ValueError(f"Size or SHA-256 mismatch for {self.sha256}")


class HttpsOnly(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        if urllib.parse.urlsplit(newurl).scheme != "https":
            raise ValueError("Refusing non-HTTPS redirect")
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def https_get(source: Source, path: Path) -> None:
    with urllib.request.build_opener(HttpsOnly).open(source.uri, timeout=90) as response, path.open("xb") as dst:
        remaining = source.size
        while chunk := response.read(min(1024 * 1024, remaining + 1)):
            remaining -= len(chunk)
            if remaining < 0:
                raise ValueError("Download exceeds pinned size")
            dst.write(chunk)


class MirrorError(ValueError):
    """A fixed diagnostic without remote paths, links, hostnames or credentials."""


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        raise MirrorError(f"BOOTH worker authentication required or redirected (HTTP {code})")

    def http_error_301(self, req, fp, code, msg, headers):
        raise MirrorError(f"BOOTH worker authentication required or redirected (HTTP {code})")

    http_error_302 = http_error_303 = http_error_307 = http_error_308 = http_error_301


def worker_config(base_url: str | None = None) -> tuple[str, dict[str, str]]:
    base = (base_url if base_url is not None else os.getenv("BOOTH_WORKER_URL", "")).strip()
    if not base or any(ch in base for ch in "\r\n\0"):
        raise MirrorError("Set BOOTH_WORKER_URL to an HTTPS booth-worker URL, or supply --booth-dir")
    u = urllib.parse.urlsplit(base)
    if (u.scheme != "https" or not u.hostname or u.username is not None or
            u.password is not None or u.query or u.fragment):
        raise MirrorError("Set BOOTH_WORKER_URL to an HTTPS booth-worker URL, or supply --booth-dir")
    normalized = urllib.parse.urlunsplit((u.scheme, u.netloc, u.path.rstrip("/"), "", ""))

    client_id = os.getenv("CF_ACCESS_CLIENT_ID", "").strip()
    client_secret = os.getenv("CF_ACCESS_CLIENT_SECRET", "").strip()
    if bool(client_id) != bool(client_secret):
        raise MirrorError("Set both CF_ACCESS_CLIENT_ID and CF_ACCESS_CLIENT_SECRET, or neither")
    if any(ch in client_id + client_secret for ch in "\r\n\0"):
        raise MirrorError("Invalid Cloudflare Access service token format")

    headers = {
        "User-Agent": WORKER_USER_AGENT,
        "Accept-Encoding": "identity",
    }
    if client_id:
        headers["CF-Access-Client-Id"] = client_id
        headers["CF-Access-Client-Secret"] = client_secret
    return normalized, headers


def rate(value):
    return f"{value / 1024:.1f} KiB/s" if value < 1024**2 else f"{value / 1024**2:.2f} MiB/s"


def eta(remaining, speed):
    if speed <= 0:
        return "unknown"
    minutes, seconds = divmod(math.ceil(remaining / speed), 60)
    hours, minutes = divmod(minutes, 60)
    return f"{hours:02d}:{minutes:02d}:{seconds:02d}"


class Transfer:
    """Only emit numeric progress counters, never URLs, hostnames, tokens or filenames."""

    def __init__(self, size, number, count, prior, total):
        self.size = size
        self.label = f"BOOTH {number}/{count}"
        self.prior = prior
        self.total = total
        self.amount = 0
        self.started = self.last = self.changed = time.monotonic()

    def start(self):
        self.amount = 0
        self.started = self.last = self.changed = time.monotonic()
        print(f"{self.label} | worker starting {self.size / 1024**2:.2f} MiB", flush=True)

    def update(self, amount: int, *, force: bool = False):
        now = time.monotonic()
        if not force and now - self.last < _INTERVAL:
            return
        elapsed = max(now - self.started, 0.001)
        speed = (amount - self.amount) / max(now - self.last, 0.001)
        if amount > self.amount:
            self.changed = now
        self.last, self.amount = now, amount
        status = f"no change {now - self.changed:.0f}s" if speed == 0 else f"ETA {eta(self.size - amount, speed)}"
        print(f"{self.label} | worker {amount / 1024**2:.2f}/{self.size / 1024**2:.2f} MiB "
              f"({100 * amount / self.size:.2f}%) | {rate(speed)} | avg {rate(amount / elapsed)} | {status} "
              f"| total {100 * (self.prior + amount) / self.total:.2f}%", flush=True)

    def finish(self, cache_status: str = "-"):
        elapsed = max(time.monotonic() - self.started, 0.001)
        print(f"{self.label} | worker finished in {elapsed:.1f}s | avg {rate(self.size / elapsed)} "
              f"| cf-cache {cache_status} | SHA-256 verified", flush=True)


def _sanitize_cache_status(value: str | None) -> str:
    status = (value or "").strip().upper()
    return status if status in _CACHE_STATUSES else "-"


def _unlink_quiet(path: Path) -> None:
    try:
        path.unlink(missing_ok=True)
    except OSError:
        pass


def _set_response_timeout(response, value: float) -> None:
    fp = getattr(response, "fp", None)
    raw = getattr(fp, "raw", None)
    for target in (getattr(raw, "_sock", None), getattr(fp, "_sock", None), raw, fp, response):
        setter = getattr(target, "settimeout", None)
        if callable(setter):
            try:
                setter(value)
            except OSError:
                pass
            return


def worker_get(base: str, headers: dict[str, str], digest: str, size: int, path: Path,
               transfer: Transfer | None = None, *, retries: int = 2,
               retry_delay: float = 2.0, timeout: float = 120.0,
               attempt_timeout: float = 1800.0) -> None:
    check_hash(digest)
    if type(size) is not int or size <= 0:
        raise ValueError("Expected a positive download size")
    url = f"{base}/sha={digest}"
    opener = urllib.request.build_opener(NoRedirect)

    for attempt in range(retries + 1):
        if transfer:
            transfer.start()
        req = urllib.request.Request(url, headers=headers, method="GET")
        retryable = False
        failure = None
        deadline = time.monotonic() + attempt_timeout
        dst = None
        try:
            remaining = deadline - time.monotonic()
            if remaining <= 0:
                raise TimeoutError("BOOTH worker timed out")
            with opener.open(req, timeout=min(timeout, remaining)) as response:
                encoding = (response.headers.get("Content-Encoding") or "").strip().lower()
                if encoding not in ("", "identity"):
                    raise MirrorError("BOOTH worker returned unexpected Content-Encoding")
                content_length = response.headers.get("Content-Length")
                if content_length is not None and content_length.strip() != str(size):
                    raise MirrorError("BOOTH worker Content-Length does not match pinned size")
                header_sha = response.headers.get("X-Content-SHA256")
                if header_sha is not None and header_sha.strip().lower() != digest:
                    raise MirrorError("BOOTH worker X-Content-SHA256 does not match lock")
                cache_status = _sanitize_cache_status(response.headers.get("CF-Cache-Status"))

                hasher = hashlib.sha256()
                received = 0
                reader = getattr(response, "read1", response.read)
                try:
                    dst = path.open("wb")
                except OSError:
                    raise MirrorError("BOOTH worker local storage error") from None
                while True:
                    remaining = deadline - time.monotonic()
                    if remaining <= 0:
                        raise TimeoutError("BOOTH worker timed out")
                    _set_response_timeout(response, min(timeout, remaining))
                    chunk = reader(min(1024 * 1024, size - received + 1))
                    if not chunk:
                        break
                    received += len(chunk)
                    if received > size:
                        raise MirrorError("BOOTH worker transfer exceeds pinned size")
                    hasher.update(chunk)
                    try:
                        dst.write(chunk)
                    except OSError:
                        raise MirrorError("BOOTH worker local storage error") from None
                    if transfer:
                        transfer.update(received)
                    if received < size and time.monotonic() >= deadline:
                        raise TimeoutError("BOOTH worker timed out")
                handle = dst
                dst = None
                try:
                    handle.close()
                except OSError:
                    raise MirrorError("BOOTH worker local storage error") from None
                if received < size:
                    retryable = True
                    failure = MirrorError("BOOTH worker incomplete transfer")
                elif hasher.hexdigest() != digest:
                    raise MirrorError("BOOTH worker transfer did not match the pinned size or SHA-256")
                else:
                    if transfer:
                        transfer.finish(cache_status)
                    return
        except MirrorError:
            if dst is not None:
                try:
                    dst.close()
                except OSError:
                    pass
                dst = None
            _unlink_quiet(path)
            raise
        except urllib.error.HTTPError as err:
            if dst is not None:
                try:
                    dst.close()
                except OSError:
                    pass
                dst = None
            _unlink_quiet(path)
            code = int(err.code)
            try:
                err.close()
            except OSError:
                pass
            if code in _RETRYABLE_HTTP:
                retryable = True
                failure = MirrorError(f"BOOTH worker HTTP {code}")
            elif code in (401, 403):
                raise MirrorError(f"BOOTH worker access denied (HTTP {code})") from None
            elif code == 404:
                raise MirrorError("BOOTH worker asset not found (HTTP 404)") from None
            elif code in (400, 405):
                raise MirrorError(f"BOOTH worker rejected request (HTTP {code})") from None
            else:
                raise MirrorError(f"BOOTH worker returned HTTP {code}") from None
        except TimeoutError:
            if dst is not None:
                try:
                    dst.close()
                except OSError:
                    pass
                dst = None
            _unlink_quiet(path)
            retryable = True
            failure = MirrorError("BOOTH worker timed out")
        except (urllib.error.URLError, http.client.HTTPException, OSError):
            if dst is not None:
                try:
                    dst.close()
                except OSError:
                    pass
                dst = None
            _unlink_quiet(path)
            retryable = True
            failure = MirrorError("BOOTH worker network error")
        finally:
            if dst is not None:
                try:
                    dst.close()
                except OSError:
                    pass

        _unlink_quiet(path)
        if not retryable or attempt >= retries:
            raise failure
        time.sleep(retry_delay * (attempt + 1))


class Downloads:
    def __init__(self, cache: Path | None, booth: Path | None = None, worker: str | None = None):
        self.cache = cache
        self.booth = booth
        self.worker = worker

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False

    def local(self, source: Source) -> Path | None:
        """Verify an explicit local input without starting a download or inspecting credentials."""
        uri = urllib.parse.urlsplit(source.uri)
        if uri.scheme == "file":
            path = Path(urllib.request.url2pathname(uri.path))
            if not path.is_absolute() or path.drive.startswith("\\\\"):
                raise ValueError("Expected an absolute local file")
        elif uri.scheme == "booth" and self.booth is not None:
            path = self.booth / source.name
            if not path.resolve().is_relative_to(self.booth.resolve()):
                raise ValueError("Mirror path escapes --booth-dir")
        else:
            return None
        source.verify(path)
        return path

    @contextmanager
    def fetch_sha(self, digest: str, size: int, *, transfer=None):
        check_hash(digest)
        if type(size) is not int or size <= 0:
            raise ValueError("Expected a positive download size")
        cached = self.cache / digest if self.cache else None
        if cached:
            cached.parent.mkdir(parents=True, exist_ok=True)
            if cached.exists():
                if (cached.is_symlink() or not cached.is_file() or cached.stat().st_size != size
                        or sha256(cached) != digest):
                    raise ValueError(f"Size or SHA-256 mismatch for {digest}")
                yield cached
                return

        base, headers = worker_config(self.worker)
        with tempfile.TemporaryDirectory(dir=self.cache, prefix="unitypackage-") as scratch:
            path = Path(scratch) / "download"
            worker_get(base, headers, digest, size, path, transfer=transfer)
            if (path.is_symlink() or not path.is_file() or path.stat().st_size != size
                    or sha256(path) != digest):
                raise MirrorError("BOOTH worker transfer did not match the pinned size or SHA-256")
            if cached:
                path.replace(cached)
                path = cached
            yield path

    @contextmanager
    def fetch(self, source: Source, *, transfer=None):
        path = self.local(source)
        if path is not None:
            yield path
            return

        uri = urllib.parse.urlsplit(source.uri)
        if uri.scheme == "booth":
            with self.fetch_sha(source.sha256, source.size, transfer=transfer) as fetched:
                yield fetched
            return

        cached = self.cache / source.sha256 if self.cache else None
        if cached:
            cached.parent.mkdir(parents=True, exist_ok=True)
            if cached.exists():
                source.verify(cached)
                yield cached
                return

        with tempfile.TemporaryDirectory(dir=self.cache, prefix="unitypackage-") as scratch:
            path = Path(scratch) / "download"
            https_get(source, path)
            source.verify(path)
            if cached:
                path.replace(cached)
                path = cached
            yield path
