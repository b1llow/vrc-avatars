"""Fetch an immutable dependency without putting MEGA credentials in the lock or logs."""

from concurrent.futures import ThreadPoolExecutor, wait
from contextlib import contextmanager
from dataclasses import dataclass
import hashlib
import math
import ntpath
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import time
import urllib.parse
import urllib.request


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
        if (u.scheme not in {"file", "https", "mega"} or u.username is not None or
                u.password is not None or u.fragment or not u.path.startswith("/")):
            raise ValueError("Expected file://, https:// or mega:// without credentials or fragments")
        if u.scheme == "mega":
            if u.netloc != "booth" or u.query:
                raise ValueError("Use mega://booth/<relative path>")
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
    """A fixed diagnostic without remote paths, links or native output."""


def mirror_reason(message):
    for marker, reason in (
        (rb"over.?quota|quota exceeded|bandwidth limit|transfer limit", "transfer quota"),
        (rb"not logged|login required|not signed", "missing session"),
        (rb"already logged|already signed", "existing session"),
        (rb"invalid key|decryption key|invalid link|invalid folder|key error", "invalid folder access"),
        (rb"permission|denied|forbidden|access error|blocked", "access denied"),
        (rb"not found|could not find|no such|does not exist|couldn.t find", "missing remote entry"),
        (rb"running server|mega.?cmd.?server|daemon", "client service"),
        (rb"try again|timed out|connection|temporar|network|unavailable", "network or service"),
        (rb"disk full|not enough space", "disk space"),
    ):
        if re.search(marker, message, re.I):
            return reason
    return "unclassified client failure"


def mega(command: str, *args: str) -> bytes:
    if command == "transfers":
        if args not in {("--only-downloads", "--output-cols=PROGRESS"), ("--summary",)}:
            raise ValueError("Expected a read-only progress query")
    elif command == "find":
        if (len(args) != 3 or args[:2] != ("--type=f", "--print-only-handles")
                or not re.fullmatch(r"--pattern=(?:[0-9]{5,12})?\*(?:\.tar\.zst)?", args[2])):
            raise ValueError("Expected a read-only BOOTH archive query")
    elif command not in {"login", "get", "logout"}:
        raise ValueError("Unsupported MEGA operation")
    # Invoke the native client directly. Windows' .bat wrappers can reinterpret file names.
    if os.name == "nt":
        program = shutil.which("MEGAclient.exe") or str(Path(os.environ["LOCALAPPDATA"]) / "MEGAcmd/MEGAclient.exe")
        argv = [program, command, *args]
    else:
        argv = ["mega-" + command, *args]
    timeout = {"get": 1800, "transfers": 4}.get(command, 120)
    # Login can start the long-lived MEGAcmd server on Windows. An inherited pipe
    # can keep communicate() waiting for EOF after the short-lived client exits.
    output = subprocess.DEVNULL if command in {"login", "logout"} else subprocess.PIPE
    try:
        result = subprocess.run(argv, stdin=subprocess.DEVNULL, stdout=output,
                                stderr=subprocess.STDOUT, timeout=timeout,
                                env={k: v for k, v in os.environ.items() if k not in {
                                    "MEGA_FOLDER_LINK", "AVATAR_OVERLAY_URI", "AVATAR_COMPANION_URI",
                                    "AVATAR_RELEASE_BINDINGS", "TRITURBO_VPM_HEADER", "TRITURBO_VPM_URL",
                                    "UAM_PROJECT", "UAM_KEY_ID", "UAM_KEY_SECRET", "UAM_AGE_IDENTITY"}})
    except FileNotFoundError:
        raise MirrorError("Install MEGAcmd or use --booth-dir for a local mirror") from None
    except (subprocess.TimeoutExpired, OSError):
        raise MirrorError(f"MEGA {command} timed out or could not start") from None
    if result.returncode:
        # Never propagate subprocess arguments, output or exceptions into a hosted build log.
        reason = mirror_reason(result.stdout or b"")
        raise MirrorError(f"MEGA {command} failed ({int(result.returncode)}), {reason}")
    return result.stdout if command in {"transfers", "find"} else b""


def handles(pattern):
    # No listing, path or handle is forwarded to CI. The logged-in folder bounds the search.
    try:
        data = mega("find", "--type=f", "--print-only-handles", "--pattern=" + pattern)
    except MirrorError:
        return []
    return [line.strip().decode("ascii") for line in data.splitlines()
            if re.fullmatch(rb"H:[A-Za-z0-9_-]{8}", line.strip())]


def remote_archive(name):
    # MEGAcmd may resolve a Unicode path differently on a Windows runner. Resolve only
    # a unique product archive. Its exact byte length and SHA-256 remain mandatory.
    product = re.fullmatch(r"([0-9]{5,12}) - [^/]+\.tar\.zst", name)
    if not product:
        return "/" + name
    matches = handles(product[1] + "*.tar.zst")
    if len(matches) == 1:
        return matches[0]
    if matches:
        raise MirrorError("Multiple remote archives for a single BOOTH product")
    archives = len(handles("*.tar.zst"))
    related = len(handles(product[1] + "*"))
    print(f"BOOTH | no unique product archive | visible archives {archives} | product files {related}",
          flush=True)
    # An older client may not support handle output. Try the exact original path only.
    return "/" + name


# Use MEGAcmd's counters because a preallocated file length can overstate progress.
_SIZE = rb"(\d{1,12}(?:[.,]\d{1,3})?)\s*([KMGT]?i?B)?"
_PROGRESS = re.compile(rb"(\d{1,3}(?:[.,]\d{1,3})?)%\s+of\s+" + _SIZE, re.I)
_SUMMARY = re.compile(rb"1\s+" + _SIZE + rb"\s+" + _SIZE + rb"\s+(\d{1,3}(?:[.,]\d{1,3})?)%\s+.*", re.I)
_INTERVAL = 15


def transferred(output: bytes, size: int) -> int | None:
    # Accept one download matching this lock. Reject ambiguous concurrent transfers.
    rows = [m for line in output.splitlines() if (m := _PROGRESS.fullmatch(line.strip()))]
    if not rows:
        summaries = [m for line in output.splitlines() if (m := _SUMMARY.fullmatch(line.strip()))]
        if len(summaries) != 1:
            return None
        _, _, amount, unit, percent = summaries[0].groups()
    elif len(rows) == 1:
        percent, amount, unit = rows[0].groups()
    else:
        return None
    unit = (unit or b"B").upper().replace(b"I", b"")
    scale = 1024 ** (b"B", b"KB", b"MB", b"GB", b"TB").index(unit)
    displayed = float(amount.replace(b",", b".")) * scale
    value = float(percent.replace(b",", b"."))
    if abs(displayed - size) > max(1, scale * 0.0051) or value > 100:
        return None
    return round(size * value / 100)


def rate(value):
    return f"{value / 1024:.1f} KiB/s" if value < 1024**2 else f"{value / 1024**2:.2f} MiB/s"


def eta(remaining, speed):
    if speed <= 0:
        return "unknown"
    minutes, seconds = divmod(math.ceil(remaining / speed), 60)
    hours, minutes = divmod(minutes, 60)
    return f"{hours:02d}:{minutes:02d}:{seconds:02d}"


class Transfer:
    """Only emit counters, using an independent clock for each blocking get."""

    def __init__(self, size, number, count, prior, total):
        self.size = size
        self.label = f"BOOTH {number}/{count}"
        self.prior = prior
        self.total = total
        self.amount = 0
        self.started = self.last = self.changed = time.monotonic()

    def report(self, amount):
        now = time.monotonic()
        elapsed = max(now - self.started, 0.001)
        if amount is None:
            print(f"{self.label} | {elapsed:.0f}s elapsed | MEGA counters unavailable | speed and ETA unknown",
                  flush=True)
            return
        if amount < self.amount:
            self.amount = 0
            self.last = self.started = now
            print(f"{self.label} | MEGA counter restarted | waiting for speed sample", flush=True)
            self.changed = now
            return
        speed = (amount - self.amount) / max(now - self.last, 0.001)
        if amount > self.amount:
            self.changed = now
        self.last, self.amount = now, amount
        status = f"no change {now - self.changed:.0f}s" if speed == 0 else f"ETA {eta(self.size - amount, speed)}"
        print(f"{self.label} | MEGA {amount / 1024**2:.2f}/{self.size / 1024**2:.2f} MiB "
              f"({100 * amount / self.size:.2f}%) | {rate(speed)} | avg {rate(amount / elapsed)} | {status} "
              f"| total {100 * (self.prior + amount) / self.total:.2f}%", flush=True)

    def download(self, remote, folder):
        print(f"{self.label} | MEGA starting {self.size / 1024**2:.2f} MiB", flush=True)
        self.started = self.last = self.changed = time.monotonic()
        with ThreadPoolExecutor(max_workers=1) as worker:
            task = worker.submit(mega, "get", remote, str(folder))
            while not wait([task], timeout=_INTERVAL).done:
                try:
                    data = mega("transfers", "--only-downloads", "--output-cols=PROGRESS")
                    amount = transferred(data, self.size)
                except MirrorError:
                    amount = None
                if amount is None and not task.done():
                    try:
                        amount = transferred(mega("transfers", "--summary"), self.size)
                    except MirrorError:
                        pass
                if not task.done():
                    self.report(amount)
            task.result()
        elapsed = max(time.monotonic() - self.started, 0.001)
        print(f"{self.label} | MEGA get finished in {elapsed:.1f}s | avg {rate(self.size / elapsed)} "
              "| checking size and SHA-256", flush=True)


class Downloads:
    def __init__(self, cache: Path | None, booth: Path | None = None):
        self.cache = cache
        self.booth = booth
        self.connected = False

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        if self.connected:
            self.connected = False
            try:
                print("BOOTH | closing MEGA folder session", flush=True)
                mega("logout")
            except MirrorError:
                if exc[0] is None:
                    raise

    def mega_get(self, source: Source, folder: Path, transfer: Transfer | None) -> Path:
        if not self.connected:
            link = os.getenv("MEGA_FOLDER_LINK", "").strip()
            if not re.fullmatch(r"https://mega\.(?:nz|io)/folder/[\w-]+#[\w-]+", link, re.ASCII):
                raise MirrorError("Set MEGA_FOLDER_LINK to a folder link including its key, or supply --booth-dir")
            print("BOOTH | opening MEGA folder session", flush=True)
            started = time.monotonic()
            with ThreadPoolExecutor(max_workers=1) as worker:
                task = worker.submit(mega, "login", link)
                while not wait([task], timeout=_INTERVAL).done:
                    print(f"BOOTH | waiting for MEGA login {time.monotonic() - started:.0f}s", flush=True)
                task.result()
            self.connected = True
            print(f"BOOTH | MEGA session ready in {time.monotonic() - started:.1f}s", flush=True)
        remote = remote_archive(source.name)
        if transfer:
            transfer.download(remote, folder)
        else:
            mega("get", remote, str(folder))
        # A handle may return a different local spelling. Resolve only inside the empty scratch directory.
        files = list(folder.iterdir())
        if len(files) != 1 or files[0].is_symlink() or files[0].is_junction() or not files[0].is_file():
            raise MirrorError("MEGA did not return one regular archive")
        return files[0]

    def local(self, source: Source) -> Path | None:
        """Verify an explicit local input without starting a download or inspecting credentials."""
        uri = urllib.parse.urlsplit(source.uri)
        if uri.scheme == "file":
            path = Path(urllib.request.url2pathname(uri.path))
            if not path.is_absolute() or path.drive.startswith("\\\\"):
                raise ValueError("Expected an absolute local file")
        elif uri.scheme == "mega" and self.booth is not None:
            path = self.booth / source.name
            if not path.resolve().is_relative_to(self.booth.resolve()):
                raise ValueError("Mirror path escapes --booth-dir")
        else:
            return None
        source.verify(path)
        return path

    @contextmanager
    def fetch(self, source: Source, *, transfer=None):
        path = self.local(source)
        if path is not None:
            yield path
            return

        uri = urllib.parse.urlsplit(source.uri)
        cached = self.cache / source.sha256 if self.cache else None
        if cached:
            cached.parent.mkdir(parents=True, exist_ok=True)
            if cached.exists():
                source.verify(cached)
                yield cached
                return

        with tempfile.TemporaryDirectory(dir=self.cache, prefix="unitypackage-") as scratch:
            folder = Path(scratch)
            if uri.scheme == "https":
                path = folder / "download"
                https_get(source, path)
            else:
                path = self.mega_get(source, folder, transfer)
            try:
                source.verify(path)
            except ValueError:
                if uri.scheme != "mega":
                    raise
                raise MirrorError("MEGA transfer did not match the pinned size or SHA-256") from None
            if cached:
                path.replace(cached)
                path = cached
            yield path
