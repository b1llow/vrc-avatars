"""These fixtures contain no licensed assets, network access or Unity installation."""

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

    def fixture(self, *, with_zstd=False):
        package = tar_bytes(self.outputs)
        buf = io.BytesIO()
        with zipfile.ZipFile(buf, "w") as z:
            z.writestr("other.unitypackage", b"unexpected")
            z.writestr("Folder/selected.unitypackage", package)
        chain = ["商品 A/raw.zip", "Folder/selected.unitypackage"]
        suffix = ".tar.zst" if with_zstd else ".tar.gz"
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
        self.fixture(with_zstd=True)
        restore(self.root)
        restore(self.root, check=True)

    def test_mirror_with_reserved_uri_characters(self):
        self.source["uri"] = "mega://booth/" + quote(self.path.name)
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

    def test_direct_unitypackage_source(self):
        data = tar_bytes(self.outputs)
        direct = self.mirror / "包.unitypackage"
        direct.write_bytes(data)
        spec = pin(direct, direct.as_uri(), [["outfit"]])
        self.pkg, = spec.pop("packages")
        self.source = spec
        self.write_source()
        restore(self.root)
        restore(self.root, check=True)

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
        for uri in ("mega://booth/%2e%2e/x", "mega://booth/x%5Cy", "mega://another/file",
                    "http://example.org/a", "file://other/share", "https://" + "user:pass@example.org"):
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

    def test_mirror_errors_keep_only_the_operation_code_and_category(self):
        link = "https://mega.nz/folder/" + "abc#hidden"
        native = subprocess.CompletedProcess([], 7, stdout=b"not found: sensitive file " + link.encode())
        with patch("os.environ", {**sources.os.environ, "MEGA_FOLDER_LINK": link}), \
                patch.object(sources.subprocess, "run", return_value=native) as call, \
                self.assertRaises(sources.MirrorError) as failure:
            sources.mega("get", "sensitive file")
        self.assertEqual("MEGA get failed (7), missing remote entry", str(failure.exception))
        self.assertNotIn("MEGA_FOLDER_LINK", call.call_args.kwargs["env"])
        with self.assertRaises(ValueError):
            sources.mega("get " + link)

    def test_nested_unicode_mirror_uses_only_a_unique_handle_and_checks_content(self):
        data = b"fixture"
        source = sources.Source("mega://booth/123456%20-%20Model.tar.zst", digest(data), len(data))
        output = io.StringIO()

        def native(command, *args):
            if command == "find":
                self.assertEqual(args, ("--type=f", "--print-only-handles", "--pattern=123456*.tar.zst"))
                return b"private native output\nH:ab_c-123\r\n"
            if command == "get":
                self.assertEqual(args[0], "H:ab_c-123")
                (Path(args[1]) / "alternate spelling.tar.zst").write_bytes(data)
            return b""

        with patch.object(sources, "mega", side_effect=native), patch("sys.stdout", output):
            with sources.Downloads(None) as downloads:
                downloads.connected = True
                with downloads.fetch(source) as saved:
                    self.assertEqual(data, saved.read_bytes())
                data = b"changed"
                with self.assertRaisesRegex(sources.MirrorError, "SHA-256"):
                    with downloads.fetch(source):
                        self.fail("accepted changed data")
        self.assertNotIn("ab_c-123", output.getvalue())
        self.assertNotIn("private native", output.getvalue())

    def test_mirror_search_fails_closed_for_ambiguous_product_and_unknown_flags(self):
        name = "123456 - Model.tar.zst"
        with patch.object(sources, "mega", return_value=b"H:abcd1234\nH:abcd5678\n"):
            with self.assertRaises(sources.MirrorError):
                sources.remote_archive(name)
        with self.assertRaises(ValueError):
            sources.mega("find", "--type=f", "--print-only-handles", "--pattern=*.txt")
        with patch.object(sources, "mega", return_value=b"no result"):
            self.assertEqual("/" + name, sources.remote_archive(name))

    def test_session_commands_do_not_wait_on_the_server_output_pipe(self):
        for command in ("login", "logout"):
            result = subprocess.CompletedProcess([], 0)
            with patch.object(sources.subprocess, "run", return_value=result) as run:
                sources.mega(command)
                self.assertEqual(subprocess.DEVNULL, run.call_args.kwargs["stdout"])
                self.assertEqual(subprocess.STDOUT, run.call_args.kwargs["stderr"])
                self.assertEqual(120, run.call_args.kwargs["timeout"])
                result.returncode = 12
                with self.assertRaises(sources.MirrorError):
                    sources.mega(command)

    def test_megacmd_progress_is_numeric_and_pinned_to_the_single_active_transfer(self):
        size = 4 * 1024**2
        row = b" 25.00% of      4.00 MB \r\n"
        self.assertEqual(size // 4, sources.transferred(b"PROGRESS\r\n" + row, size))
        self.assertEqual(size // 4, sources.transferred(b"25,00% of 4,00MB", size))
        self.assertEqual(size // 4, sources.transferred(b"1   1.00 MB   4.00 MB   25.00%   0   0 B   0 B   0.00%", size))
        for output in (b"no transfers", b"private filename 25.00% of 4.00 MB", row + row,
                       b"50% of 2 MB", b"110% of 4 MB", b"2 1.00 MB 4.00 MB 25.00% 0 0 B 0 B 0.00%"):
            self.assertIsNone(sources.transferred(output, size))
        with self.assertRaises(ValueError):
            sources.mega("transfers", "-c", "-a")

    def test_rates_distinguish_a_slow_download_a_stall_and_unknown_counters(self):
        output = io.StringIO()
        with patch.object(sources.time, "monotonic", side_effect=[0, 15, 30, 45, 60]), \
                patch("sys.stdout", output):
            meter = sources.Transfer(6000 * 1024, 2, 3, 6000 * 1024, 18000 * 1024)
            meter.report(1500 * 1024)
            meter.report(2250 * 1024)
            meter.report(2250 * 1024)
            meter.report(None)
        first, slow, stalled, unknown = output.getvalue().splitlines()
        self.assertIn("BOOTH 2/3", first)
        self.assertIn("100.0 KiB/s", first)
        self.assertIn("ETA 00:00:45", first)
        self.assertIn("total 41.67%", first)
        self.assertIn("50.0 KiB/s | avg 75.0 KiB/s", slow)
        self.assertIn("no change 15s", stalled)
        self.assertIn("speed and ETA unknown", unknown)

    def test_blocking_get_emits_progress_without_forwarding_native_text(self):
        from threading import Event

        done = Event()
        output = io.StringIO()
        polls = []

        def native(command, *args):
            if command == "get":
                if not done.wait(3):
                    raise AssertionError("progress was never sampled")
                return b"hidden output"
            self.assertEqual(command, "transfers")
            polls.append(args)
            if len(polls) == 1:
                raise sources.MirrorError("hidden diagnostics")
            if len(polls) == 2:
                return b"hidden diagnostic\n 25.00% of 4.00 MB\n"
            done.set()
            return b""

        with patch.object(sources, "mega", side_effect=native), patch.object(sources, "_INTERVAL", 0.01), \
                patch("sys.stdout", output):
            sources.Transfer(4 * 1024**2, 1, 1, 0, 4 * 1024**2).download("hidden path", self.root)
        self.assertIn("25.00%", output.getvalue())
        self.assertIn("checking size and SHA-256", output.getvalue())
        self.assertNotIn("hidden", output.getvalue())

    def test_logout_failure_cannot_hide_a_transfer_failure(self):
        with patch.object(sources, "mega", side_effect=sources.MirrorError("logout failed")), \
                self.assertRaisesRegex(sources.MirrorError, "transfer quota"):
            with sources.Downloads(None) as downloads:
                downloads.connected = True
                raise sources.MirrorError("transfer quota")

    def test_mega_secret_is_scoped_and_bad_download_is_discarded(self):
        self.source["uri"] = "mega://booth/test.tar.gz"
        self.write_source()
        calls = []

        def fake(command, *args):
            calls.append(command)
            if command == "get":
                self.assertEqual(args[0], "/test.tar.gz")
                (Path(args[1]) / "test.tar.gz").write_bytes(b"corrupt")

        with patch("os.environ", {"MEGA_FOLDER_LINK": "https://mega.nz/folder/" + "abc#secret"}), \
                patch.object(sources, "mega", side_effect=fake), self.assertRaisesRegex(ValueError, "SHA-256"):
            restore(self.root, cache=False)
        self.assertEqual(calls, ["login", "get", "logout"])
        self.assertFalse((self.root / ASSET).exists())

    def test_vendor_zip_or_direct_unitypackage_without_a_mirror(self):
        self.path.unlink()
        raw = self.mirror / "original" / "renamed"
        raw.parent.mkdir()
        for data in (self.vendor, self.package):
            raw.write_bytes(data)
            with self.subTest(size=len(data)), patch.object(sources.Downloads, "fetch") as fetch:
                restore(self.root, purchase_dir=self.mirror)
                restore(self.root, check=True)
                self.assertEqual((self.root / ASSET).read_bytes(), b"updated\n")
                self.assertEqual((self.root / (ASSET + ".meta")).read_bytes(), META)
                fetch.assert_not_called()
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
                           ("container", {"sha256": "bad", "size": 1})):
            with self.subTest(field=field), self.assertRaises(ValueError):
                original = self.pkg[field]
                self.pkg[field] = bad
                self.write_source()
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
        self.assertTrue(all(source.uri.startswith("mega://booth/") for source in sources_by_package))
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
