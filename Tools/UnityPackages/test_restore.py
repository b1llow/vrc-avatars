"""These fixtures contain no licensed assets, network access or Unity installation."""

import errno
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile
import unittest
from unittest.mock import patch
import urllib.error
from urllib.parse import quote
import zipfile

from Tools.UnityPackages import archives, capture, lock, purchases, sources
from Tools.UnityPackages.pin import pin
from Tools.UnityPackages.restore import PROJECT, restore

KEY = "3" * 32
META = f"fileFormatVersion: 2\nguid: {KEY}\n".encode()
ASSET = "Assets/Outfit/服装.mat"


def digest(data):
    return hashlib.sha256(data).hexdigest()


def tar_bytes(entries, mode="w:gz"):
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode=mode) as tf:
        for path, data in entries:
            info = tarfile.TarInfo(path)
            info.size = len(data)
            tf.addfile(info, io.BytesIO(data))
    return buf.getvalue()


class FakeHTTPResponse:
    def __init__(self, body: bytes, headers: dict[str, str] | None = None, *, status: int = 200):
        self._stream = io.BytesIO(body)
        self.headers = headers or {}
        self.status = status

    def read(self, size=-1):
        return self._stream.read(size)

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        return False


class RestoreTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.mirror = self.root / "BOOTH 库"
        self.mirror.mkdir()
        for directory in ("Assets", "Packages", "Tools/UnityPackages"):
            (self.root / directory).mkdir(parents=True)
        self.outputs = [(f"./{KEY}/asset", b"material\n"), (f"{KEY}/asset.meta", META),
                        (f"{KEY}/pathname", ASSET.encode()), ("d" * 32 + "/asset", b"unused")]
        self.fixture()

    def fixture(self, *, with_zstd=False, raw_package=False):
        package = tar_bytes(self.outputs, "w" if raw_package else "w:gz")
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, "w") as z:
            z.writestr("other.unitypackage", b"unexpected")
            z.writestr("Folder/selected.unitypackage", package)
        chain = ["商品 A/raw.zip", "Folder/selected.unitypackage"]
        suffix = ".tzst" if with_zstd else ".tar.gz"
        data = tar_bytes([(chain[0], buf.getvalue())], "w:zst" if with_zstd else "w:gz")
        self.path = self.mirror / ("包 + #" + suffix)
        self.path.write_bytes(data)
        self.source = dict(uri=self.path.as_uri(), size=len(data), sha256=digest(data))
        self.vendor = buf.getvalue()
        self.package = package
        self.pkg = dict(key="outfit", members=chain, sha256=digest(package), size=len(package),
                        container=dict(sha256=digest(self.vendor), size=len(self.vendor)))
        self.write_source()
        self.recipe = [[0, 1, "updated\n"]]
        self.edit = lock.recipe_id(self.recipe)
        (self.root / lock.EDITS).write_text(json.dumps({self.edit: self.recipe}), encoding="utf-8")
        fields = ["outfit", KEY, digest(b"updated\n"), digest(META), self.edit, "-", ASSET]
        (self.root / lock.INDEX).write_text(lock.HEADER + "\n" + "\t".join(fields) + "\n", encoding="utf-8")

    def write_source(self):
        raw = {"version": 1, "dependencies": [dict(**self.source, packages=[self.pkg])]}
        (self.root / lock.LOCK).write_text(json.dumps(raw), encoding="utf-8")

    def test_nested_selective_restore_and_no_download_on_repeat(self):
        with self.assertRaisesRegex(ValueError, "Missing"):
            restore(self.root, check=True)
        restore(self.root)
        self.assertEqual((self.root / ASSET).read_bytes(), b"updated\n")
        self.assertEqual((self.root / (ASSET + ".meta")).read_bytes(), META)
        self.assertEqual(len(list((self.root / "Assets/Outfit").iterdir())), 2)
        self.path.unlink()
        restore(self.root, check=True)
        restore(self.root)

    @unittest.skipUnless(sys.version_info >= (3, 14), "Python 3.14 zstd")
    def test_real_booth_container(self):
        self.fixture(with_zstd=True, raw_package=True)
        restore(self.root)
        restore(self.root, check=True)

    def test_tzst_archive_and_raw_tar_package_via_decompress(self):
        raw_pkg = tar_bytes(self.outputs, "w")
        outer_tar = tar_bytes([("12345 - Model/Model.unitypackage", raw_pkg)], "w")
        tzst_file = self.mirror / "12345 - Model.tzst"
        tzst_file.write_bytes(b"fake-tzst-bytes")
        self.source = dict(uri="booth:///" + quote(tzst_file.name),
                           size=tzst_file.stat().st_size, sha256=digest(b"fake-tzst-bytes"))
        self.pkg = dict(key="outfit", members=["12345 - Model/Model.unitypackage"],
                        sha256=digest(raw_pkg), size=len(raw_pkg))
        self.write_source()
        with patch.object(archives, "decompress", side_effect=lambda _: io.BytesIO(outer_tar)):
            restore(self.root, booth=self.mirror)
            restore(self.root, check=True)
        self.assertEqual((self.root / ASSET).read_bytes(), b"updated\n")

    def test_mirror_with_reserved_uri_characters(self):
        self.source["uri"] = "booth:///" + quote(self.path.name)
        self.write_source()
        restore(self.root, booth=self.mirror)
        restore(self.root, check=True)

    def test_pin_and_capture_reproduce_settings_without_packaging_vendor_bytes(self):
        spec = [["outfit", *self.pkg["members"]]]
        expected = dict(**self.source, packages=[self.pkg])
        self.assertEqual(pin(self.path, self.source["uri"], spec), expected)
        restore(self.root)
        with patch.object(capture, "installed", return_value=({KEY: ASSET}, {})):
            files = capture.capture(self.root, self.mirror)
        self.assertEqual(files[lock.INDEX], (self.root / lock.INDEX).read_text(encoding="utf-8"))
        self.assertEqual(json.loads(files[lock.EDITS]), {self.edit: self.recipe})
        sidecar = self.path.with_name(self.path.name + ".sha256")
        sidecar.write_text("0" * 64 + " *" + self.path.name + "\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Sidecar"):
            pin(self.path, self.source["uri"], spec)

    def test_pin_validates_tzst_v3_sidecar_and_raw_package(self):
        raw_pkg = tar_bytes(self.outputs, "w")
        outer_tar = tar_bytes([("12345 - Model/Model.unitypackage", raw_pkg)], "w")
        tzst_file = self.mirror / "12345 - Model.tzst"
        payload = b"tzst-fixture"
        tzst_file.write_bytes(payload)
        sidecar = tzst_file.with_name(tzst_file.name + ".json")
        sidecar.write_text(json.dumps({
            "format": "booth-pipeline-sidecar-v3",
            "archive": {"name": tzst_file.name, "sha256": digest(payload)},
            "files": [],
        }), encoding="utf-8")
        uri = "booth:///" + quote(tzst_file.name)
        with patch.object(archives, "decompress", side_effect=lambda _: io.BytesIO(outer_tar)):
            result = pin(tzst_file, uri, [["outfit", "12345 - Model/Model.unitypackage"]])
        self.assertEqual(result["packages"][0]["sha256"], digest(raw_pkg))
        self.assertEqual(result["packages"][0]["size"], len(raw_pkg))

        sidecar.write_text(json.dumps({
            "format": "booth-pipeline-sidecar-v3",
            "archive": {"name": tzst_file.name, "sha256": "0" * 64},
            "files": [],
        }), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Sidecar"):
            pin(tzst_file, uri, [["outfit", "12345 - Model/Model.unitypackage"]])

    def test_direct_unitypackage_source(self):
        for mode in ("w:gz", "w"):
            with self.subTest(mode=mode):
                data = tar_bytes(self.outputs, mode)
                direct = self.mirror / ("包.unitypackage" if mode == "w:gz" else "包-raw.unitypackage")
                direct.write_bytes(data)
                spec = pin(direct, direct.as_uri(), [["outfit"]])
                self.pkg, = spec.pop("packages")
                self.source = spec
                self.write_source()
                restore(self.root)
                restore(self.root, check=True)
                (self.root / ASSET).unlink()
                (self.root / (ASSET + ".meta")).unlink()

    def test_changed_download_and_bad_inner_pin_install_nothing(self):
        self.pkg["sha256"] = "0" * 64
        self.write_source()
        with self.assertRaisesRegex(ValueError, "Inner UnityPackage"):
            restore(self.root)
        self.path.write_bytes(bytes(self.source["size"]))
        with self.assertRaisesRegex(ValueError, "Size or SHA-256"):
            restore(self.root)
        self.assertEqual(list((self.root / "Assets").iterdir()), [])

    def test_wrong_guid_wrong_path_duplicate_and_stale_edits_fail_closed(self):
        for field, data in ((1, b"guid: " + b"f" * 32), (2, b"Assets/_Project/override.cs")):
            original = self.outputs[field]
            self.outputs[field] = (original[0], data)
            self.fixture()
            with self.assertRaises(ValueError):
                restore(self.root)
            self.outputs[field] = original
        self.outputs.append(self.outputs[0])
        self.fixture()
        with self.assertRaisesRegex(ValueError, "duplicate"):
            restore(self.root)
        self.outputs.pop()
        self.outputs[0] = (self.outputs[0][0], b"material\nchanged\n")
        self.fixture()
        with self.assertRaisesRegex(ValueError, "Restored SHA"):
            restore(self.root)
        self.assertFalse((self.root / ASSET).exists())

    def test_collision_and_edits_are_preserved(self):
        conflict = self.root / "Assets/another.mat.meta"
        conflict.write_bytes(META)
        with self.assertRaisesRegex(ValueError, "GUID collision"):
            restore(self.root)
        conflict.unlink()
        restore(self.root)
        (self.root / ASSET).write_bytes(b"private edit")
        with self.assertRaisesRegex(ValueError, "Modified asset"):
            restore(self.root)
        self.assertEqual((self.root / ASSET).read_bytes(), b"private edit")

    def test_rejects_malicious_names_and_duplicates(self):
        for uri in ("mega://booth/file.tar.zst", "booth://host/file.tzst",
                    "booth:///%2e%2e/x", "booth:///x%5Cy", "booth:///x?a=1",
                    "booth:///x#frag", "http://example.org/a", "file://other/share",
                    "https://" + "user:pass@example.org"):
            with self.subTest(uri=uri), self.assertRaises(ValueError):
                sources.Source(uri, "a" * 64, 1)
        for name in ("../../private", "/absolute", "C:/path", "bad/./child", "name:stream"):
            with self.assertRaises(ValueError):
                archives.member(self.path, self.path.name, name, self.root / "tmp")
        index = self.root / lock.INDEX
        index.write_text(index.read_text(encoding="utf-8").replace(ASSET, "Assets/_Project/no.mat"), encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "vendor path"):
            restore(self.root)

    def test_https_hash_check_and_corrupted_cache(self):
        self.source["uri"] = "https://example.org/vendor.tar.gz"
        self.write_source()
        with patch("urllib.request.build_opener") as opener:
            opener.return_value.open.return_value = io.BytesIO(self.path.read_bytes())
            restore(self.root)
            self.assertEqual(opener.return_value.open.call_count, 1)
        cache = self.root / "Builds/UnityPackages/cache" / self.source["sha256"]
        cache.write_bytes(bytes(self.source["size"]))
        (self.root / ASSET).unlink()
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            restore(self.root)
        with self.assertRaisesRegex(ValueError, "non-HTTPS"):
            sources.HttpsOnly().redirect_request(None, None, 302, "", {}, "http://example.org/a")

    def test_worker_config_validation_and_access_headers(self):
        with patch("os.environ", {"BOOTH_WORKER_URL": "https://worker.example.invalid/"}):
            base, headers = sources.worker_config()
            self.assertEqual(base, "https://worker.example.invalid")
            self.assertEqual(headers["User-Agent"], sources.WORKER_USER_AGENT)
            self.assertEqual(headers["Accept-Encoding"], "identity")
            self.assertNotIn("CF-Access-Client-Id", headers)
        with patch("os.environ", {
            "BOOTH_WORKER_URL": "https://worker.example.invalid",
            "CF_ACCESS_CLIENT_ID": "id-val",
            "CF_ACCESS_CLIENT_SECRET": "sec-val",
        }):
            _, headers = sources.worker_config()
            self.assertEqual(headers["CF-Access-Client-Id"], "id-val")
            self.assertEqual(headers["CF-Access-Client-Secret"], "sec-val")
        for bad_env in (
            {},
            {"BOOTH_WORKER_URL": "http://worker.example.invalid"},
            {"BOOTH_WORKER_URL": "https://" + "user:pass@worker.example.invalid"},
            {"BOOTH_WORKER_URL": "https://worker.example.invalid?x=1"},
            {"BOOTH_WORKER_URL": "https://worker.example.invalid", "CF_ACCESS_CLIENT_ID": "only-id"},
            {"BOOTH_WORKER_URL": "https://worker.example.invalid", "CF_ACCESS_CLIENT_SECRET": "only-sec"},
            {"BOOTH_WORKER_URL": "https://worker.example.invalid", "CF_ACCESS_CLIENT_ID": "a\nb", "CF_ACCESS_CLIENT_SECRET": "s"},
        ):
            with self.subTest(bad_env=bad_env), patch("os.environ", bad_env), self.assertRaises(sources.MirrorError):
                sources.worker_config()

    def test_worker_direct_package_restore_and_progress_redaction(self):
        raw_pkg = tar_bytes(self.outputs, "w")
        pkg_sha = digest(raw_pkg)
        self.source = dict(uri="booth:///12345%20-%20Model.tzst", sha256="b" * 64, size=100)
        self.pkg = dict(key="outfit", members=["12345 - Model/Model.unitypackage"],
                        sha256=pkg_sha, size=len(raw_pkg))
        self.write_source()

        requests = []
        output = io.StringIO()

        def fake_open(req, timeout=None):
            requests.append(req)
            return FakeHTTPResponse(raw_pkg, {
                "Content-Length": str(len(raw_pkg)),
                "X-Content-SHA256": pkg_sha,
                "CF-Cache-Status": "HIT",
            })

        secret_url = "https://secret-worker.example.invalid"
        env = {
            "BOOTH_WORKER_URL": secret_url,
            "CF_ACCESS_CLIENT_ID": "secret-id",
            "CF_ACCESS_CLIENT_SECRET": "secret-token",
        }
        with patch("os.environ", env), patch("urllib.request.build_opener") as opener, patch("sys.stdout", output):
            opener.return_value.open.side_effect = fake_open
            restore(self.root, cache=False)
            restore(self.root, check=True)

        self.assertEqual(len(requests), 1)
        self.assertEqual(requests[0].full_url, f"{secret_url}/sha={pkg_sha}")
        req_headers = {k.lower(): v for k, v in requests[0].header_items()}
        self.assertEqual(req_headers["cf-access-client-id"], "secret-id")
        self.assertEqual(req_headers["cf-access-client-secret"], "secret-token")
        self.assertEqual(req_headers["accept-encoding"], "identity")
        self.assertEqual(req_headers["user-agent"], sources.WORKER_USER_AGENT)
        self.assertIn("BOOTH 1/1", output.getvalue())
        self.assertIn("cf-cache HIT", output.getvalue())
        self.assertNotIn("secret", output.getvalue())
        self.assertNotIn("Model.unitypackage", output.getvalue())
        self.assertEqual((self.root / ASSET).read_bytes(), b"updated\n")

    def test_worker_progress_does_not_reflect_private_cache_labels(self):
        data = b"package"
        transfer = sources.Transfer(len(data), 1, 1, 0, len(data))
        with patch("urllib.request.build_opener") as opener, patch("sys.stdout", new_callable=io.StringIO) as log:
            opener.return_value.open.return_value = FakeHTTPResponse(data, {"CF-Cache-Status": "private-mirror"})
            sources.worker_get("https://worker.invalid", {}, digest(data), len(data), self.root / "pkg", transfer)
        self.assertIn("cf-cache -", log.getvalue())
        self.assertNotIn("private-mirror", log.getvalue().lower())

    def test_single_slash_booth_uri_routes_consistently(self):
        raw_pkg = tar_bytes(self.outputs, "w")
        pkg_sha = digest(raw_pkg)
        outer_tar = tar_bytes([("12345 - Model/Model.unitypackage", raw_pkg)], "w")
        tzst_file = self.mirror / "12345 - Model.tzst"
        tzst_file.write_bytes(b"single-slash-tzst")
        self.source = dict(uri="booth:/" + quote(tzst_file.name),
                           sha256=digest(b"single-slash-tzst"),
                           size=len(b"single-slash-tzst"))
        self.pkg = dict(key="outfit", members=["12345 - Model/Model.unitypackage"],
                        sha256=pkg_sha, size=len(raw_pkg))
        self.write_source()

        requests = []

        def fake_open(req, timeout=None):
            requests.append(req)
            return FakeHTTPResponse(raw_pkg, {"Content-Length": str(len(raw_pkg))})

        env = {"BOOTH_WORKER_URL": "https://worker.example.invalid"}
        with patch("os.environ", env), patch("urllib.request.build_opener") as opener:
            opener.return_value.open.side_effect = fake_open
            restore(self.root, cache=False)
        self.assertEqual(len(requests), 1)
        self.assertEqual(requests[0].full_url, f"https://worker.example.invalid/sha={pkg_sha}")

        (self.root / ASSET).unlink()
        (self.root / (ASSET + ".meta")).unlink()
        with patch.object(archives, "decompress", side_effect=lambda _: io.BytesIO(outer_tar)):
            restore(self.root, booth=self.mirror)
            restore(self.root, check=True)

    def test_worker_local_storage_error_does_not_retry(self):
        data = b"unitypackage-payload"
        sha = digest(data)
        dest = self.root / "disk-full.bin"
        base = "https://worker.example.invalid"

        class FullWriter:
            def write(self, _chunk):
                raise OSError(errno.ENOSPC, "No space left on device")

            def close(self):
                pass

        original_open = Path.open

        def fake_open(path_self, mode="r", *args, **kwargs):
            if path_self == dest and "w" in mode:
                return FullWriter()
            return original_open(path_self, mode, *args, **kwargs)

        with patch("urllib.request.build_opener") as opener, patch.object(Path, "open", fake_open), \
                patch("time.sleep") as sleep:
            opener.return_value.open.return_value = FakeHTTPResponse(data, {"Content-Length": str(len(data))})
            with self.assertRaisesRegex(sources.MirrorError, "local storage"):
                sources.worker_get(base, {}, sha, len(data), dest, retries=2, retry_delay=0)
            self.assertEqual(opener.return_value.open.call_count, 1)
            sleep.assert_not_called()
            self.assertFalse(dest.exists())

    def test_worker_attempt_deadline_bounds_trickling_response(self):
        data = b"abcdefghij"
        sha = digest(data)
        dest = self.root / "trickle.bin"
        base = "https://worker.example.invalid"
        now = [0.0]
        timeouts = []
        read1_calls = []

        class TricklingResponse:
            def __init__(self):
                self.headers = {"Content-Length": str(len(data))}
                self._offset = 0

            def settimeout(self, value):
                timeouts.append(value)

            def read(self, _size=-1):
                raise AssertionError("Expected incremental read1")

            def read1(self, _size=-1):
                read1_calls.append(_size)
                now[0] += 2.0
                if self._offset >= len(data):
                    return b""
                chunk = data[self._offset:self._offset + 1]
                self._offset += 1
                return chunk

            def __enter__(self):
                return self

            def __exit__(self, *exc):
                return False

        with patch("urllib.request.build_opener") as opener, \
                patch.object(sources.time, "monotonic", side_effect=lambda: now[0]):
            opener.return_value.open.return_value = TricklingResponse()
            with self.assertRaisesRegex(sources.MirrorError, "timed out"):
                sources.worker_get(base, {}, sha, len(data), dest, retries=0,
                                   timeout=120.0, attempt_timeout=5.0)
        self.assertTrue(read1_calls)
        self.assertTrue(timeouts)
        self.assertTrue(all(t <= 5.0 for t in timeouts))
        self.assertGreater(timeouts[0], timeouts[-1])
        self.assertFalse(dest.exists())

    def test_worker_errors_redirect_retry_and_integrity_checks(self):
        data = b"unitypackage-payload"
        sha = digest(data)
        dest = self.root / "out.bin"
        base = "https://worker.example.invalid"

        # Redirect (Access login) fails closed without leaking target URL
        with self.assertRaisesRegex(sources.MirrorError, "HTTP 302"):
            sources.NoRedirect().http_error_302(None, None, 302, "Found", {"Location": "https://login.invalid/secret"})

        # Non-retryable 401/403/404 do not retry
        for code, pattern in ((401, "access denied"), (403, "access denied"), (404, "not found")):
            with self.subTest(code=code), patch("urllib.request.build_opener") as opener:
                opener.return_value.open.side_effect = urllib.error.HTTPError(
                    f"{base}/sha={sha}", code, "err", {}, None
                )
                with self.assertRaisesRegex(sources.MirrorError, pattern) as caught:
                    sources.worker_get(base, {}, sha, len(data), dest, retries=2, retry_delay=0)
                self.assertEqual(opener.return_value.open.call_count, 1)
                self.assertNotIn("worker.example.invalid", str(caught.exception))

        # Transient 502 and truncated body retry and succeed
        responses = [
            urllib.error.HTTPError(f"{base}/sha={sha}", 502, "bad gw", {}, None),
            FakeHTTPResponse(data[:5], {"Content-Length": str(len(data))}),
            FakeHTTPResponse(data, {"Content-Length": str(len(data)), "X-Content-SHA256": sha}),
        ]
        with patch("urllib.request.build_opener") as opener, patch("time.sleep"):
            opener.return_value.open.side_effect = responses
            sources.worker_get(base, {}, sha, len(data), dest, retries=2, retry_delay=0)
            self.assertEqual(opener.return_value.open.call_count, 3)
            self.assertEqual(dest.read_bytes(), data)
        dest.unlink()

        # Bad Content-Encoding, Content-Length, X-Content-SHA256, and body SHA fail closed
        for headers, body, pattern in (
            ({"Content-Encoding": "gzip"}, data, "Content-Encoding"),
            ({"Content-Length": "999"}, data, "Content-Length"),
            ({"X-Content-SHA256": "0" * 64}, data, "X-Content-SHA256"),
            ({"Content-Length": str(len(data))}, b"x" * len(data), "SHA-256"),
        ):
            with self.subTest(pattern=pattern), patch("urllib.request.build_opener") as opener:
                opener.return_value.open.return_value = FakeHTTPResponse(body, headers)
                with self.assertRaisesRegex(sources.MirrorError, pattern):
                    sources.worker_get(base, {}, sha, len(data), dest, retries=0)
                self.assertFalse(dest.exists())

    def test_worker_fetch_sha_cache_and_corruption(self):
        data = b"cached-package"
        sha = digest(data)
        cache_dir = self.root / "cache"
        with patch("os.environ", {"BOOTH_WORKER_URL": "https://worker.example.invalid"}), \
                patch("urllib.request.build_opener") as opener:
            opener.return_value.open.return_value = FakeHTTPResponse(data, {"Content-Length": str(len(data))})
            with sources.Downloads(cache_dir) as downloads:
                with downloads.fetch_sha(sha, len(data)) as path:
                    self.assertEqual(path.read_bytes(), data)
                with downloads.fetch_sha(sha, len(data)) as path:
                    self.assertEqual(path.read_bytes(), data)
            self.assertEqual(opener.return_value.open.call_count, 1)
            (cache_dir / sha).write_bytes(b"x" * len(data))
            with sources.Downloads(cache_dir) as downloads:
                with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
                    with downloads.fetch_sha(sha, len(data)):
                        pass

    def test_vendor_zip_or_direct_unitypackage_without_a_mirror(self):
        self.path.unlink()
        raw = self.mirror / "original" / "renamed"
        raw.parent.mkdir()
        for data in (self.vendor, self.package):
            raw.write_bytes(data)
            with self.subTest(size=len(data)), patch.object(sources.Downloads, "fetch_sha") as fetch_sha:
                restore(self.root, purchase_dir=self.mirror)
                restore(self.root, check=True)
                self.assertEqual((self.root / ASSET).read_bytes(), b"updated\n")
                self.assertEqual((self.root / (ASSET + ".meta")).read_bytes(), META)
                fetch_sha.assert_not_called()
            (self.root / ASSET).unlink()
            (self.root / (ASSET + ".meta")).unlink()

    def test_purchase_pin_matches_original_gzip_and_zip_container(self):
        gzip_pkg = tar_bytes(self.outputs, "w:gz")
        raw_pkg = tar_bytes(self.outputs, "w")
        zbuf = io.BytesIO()
        with zipfile.ZipFile(zbuf, "w") as z:
            z.writestr("inner.unitypackage", gzip_pkg)
        orig_zip = zbuf.getvalue()
        self.source = dict(uri="booth:///12345%20-%20Model.tzst", sha256="c" * 64, size=100)
        self.pkg = dict(
            key="outfit",
            members=["12345 - Model/inner.unitypackage"],
            sha256=digest(raw_pkg),
            size=len(raw_pkg),
            purchase=dict(
                sha256=digest(gzip_pkg),
                size=len(gzip_pkg),
                container=dict(
                    members=["vendor.zip", "inner.unitypackage"],
                    sha256=digest(orig_zip),
                    size=len(orig_zip),
                ),
            ),
        )
        self.write_source()
        purchase_dir = self.root / "purchases"
        purchase_dir.mkdir()
        for filename, content in (("orig.unitypackage", gzip_pkg), ("orig.zip", orig_zip), ("raw.unitypackage", raw_pkg)):
            target = purchase_dir / filename
            target.write_bytes(content)
            with self.subTest(filename=filename), patch.object(sources.Downloads, "fetch_sha") as fetch_sha:
                restore(self.root, purchase_dir=purchase_dir)
                restore(self.root, check=True)
                fetch_sha.assert_not_called()
            target.unlink()
            (self.root / ASSET).unlink()
            (self.root / (ASSET + ".meta")).unlink()

    def test_invalid_purchase_cannot_fall_back_to_a_valid_download(self):
        folder = self.root / "purchases"
        folder.mkdir()
        (folder / "wrong.zip").write_bytes(bytes(len(self.vendor)))
        (folder / ".git").mkdir()
        (folder / ".git/ignored").write_bytes(self.vendor)
        with patch.object(sources.Downloads, "fetch") as fetch, patch.object(archives, "unpack") as unpack:
            with self.assertRaisesRegex(ValueError, "Missing matching purchase files for outfit"):
                restore(self.root, purchase_dir=folder)
            fetch.assert_not_called()
            unpack.assert_not_called()
        self.assertFalse((self.root / ASSET).exists())

    def test_revalidate_a_purchase_before_unpacking(self):
        self.path.unlink()
        outer, = lock.read_sources(self.root)
        package = lock.Package(**self.pkg)
        for raw in (self.vendor, self.package):
            self.path.write_bytes(raw)
            found = purchases.find(self.mirror, {outer: [package]})["outfit"]
            self.path.write_bytes(bytes(len(raw)))
            with self.subTest(kind=found.choice.kind), self.assertRaisesRegex(ValueError, "SHA-256"):
                with found.open(package):
                    self.fail("Accepted changed purchase")

    def test_skip_linked_inputs(self):
        external = self.root / "elsewhere"
        external.mkdir()
        (external / "vendor").write_bytes(self.vendor)
        self.path.unlink()
        try:
            (self.mirror / "indirect").symlink_to(external, target_is_directory=True)
            self.path.symlink_to(external / "vendor")
        except OSError:
            self.skipTest("Cannot create symlinks on this runner")
        self.assertFalse(purchases.find(self.mirror, lock.read_sources(self.root)))

    def test_legacy_outer_archive_pins_and_invalid_new_pins(self):
        for field, bad in (("size", False), ("size", -1), ("container", {"sha256": "a" * 64}),
                           ("container", {"sha256": "bad", "size": 1}),
                           ("purchase", {"sha256": "a" * 64}),
                           ("purchase", {"sha256": "a" * 64, "size": 1, "container": {"sha256": "a" * 64, "size": 1}})):
            with self.subTest(field=field, bad=bad), self.assertRaises(ValueError):
                original = self.pkg.get(field)
                self.pkg[field] = bad
                self.write_source()
                if original is None:
                    del self.pkg[field]
                else:
                    self.pkg[field] = original
                lock.read_sources(self.root)
        del self.pkg["size"], self.pkg["container"]
        self.write_source()
        with patch.object(sources.Downloads, "fetch") as fetch:
            restore(self.root, purchase_dir=self.mirror)
            restore(self.root, check=True)
            fetch.assert_not_called()

    def test_real_inventory(self):
        from Tools.PublicProject import companion
        sources_by_package, assets, edits = lock.read_inventory(PROJECT)
        private = companion.declared(PROJECT)
        if private:
            self.assertIn(lock.EDITS.as_posix(), private)
        else:
            self.assertEqual(set(lock.read_lock(PROJECT)[2]), edits)
        self.assertEqual(len(sources_by_package), 25)
        self.assertTrue(all(source.uri.startswith("booth:///") and source.name.endswith(".tzst")
                            for source in sources_by_package))
        pkgs = [pkg for group in sources_by_package.values() for pkg in group]
        self.assertEqual(len(pkgs), 44)
        self.assertTrue(all(isinstance(pkg.size, int) and pkg.size > 0 and pkg.purchase is not None for pkg in pkgs))
        # These BOOTH originals are gzip packages, not the worker's normalized tar streams.
        for pkg in pkgs:
            self.assertNotEqual(pkg.purchase["sha256"], pkg.sha256, pkg.key)
        self.assertTrue(edits)
        for asset in assets.values():
            self.assertFalse(asset.path.startswith("Assets/FacialTracking/"))
            if asset.path.startswith("Assets/_Project/"):
                from Tools.UnityPackages import overlay
                self.assertTrue(overlay.derived(asset.path) or asset.path in overlay.ICONS)
            if asset.package in lock.FOLDERS:
                self.assertEqual(digest(asset.folder_meta()), asset.meta)
        inputs = {path for asset in assets.values() for path, _, _ in asset.files()}
        ignored = subprocess.check_output(["git", "check-ignore", "-z", "--stdin"], cwd=PROJECT,
                                          input="\0".join(inputs).encode("utf-8") + b"\0")
        self.assertEqual(set(ignored.decode("utf-8").rstrip("\0").split("\0")), inputs)
