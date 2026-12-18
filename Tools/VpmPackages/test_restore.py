import contextlib
import hashlib
import io
import json
from pathlib import Path
import re
import subprocess
import tempfile
import unittest
from unittest import mock

from Tools.AvatarRelease.bindings import template
from Tools.PublicProject import companion
from Tools.GuidanceChecks.repository import MAIN_SCENE
from Tools.VpmPackages import restore

REAL_RUN = subprocess.run
PATCH = """diff --git a/Packages/demo/A.cs b/Packages/demo/A.cs
--- a/Packages/demo/A.cs
+++ b/Packages/demo/A.cs
@@ -1,2 +1,2 @@
 first
-second
+patched
diff --git a/Packages/demo/B.cs b/Packages/demo/B.cs
new file mode 100644
--- /dev/null
+++ b/Packages/demo/B.cs
@@ -0,0 +1 @@
+added
"""


def git(root: Path, *args: str) -> str:
    return REAL_RUN(["git", "-c", "user.name=test", "-c", "user.email=test@invalid", "-c", "commit.gpgsign=false",
                     *args], cwd=root, check=True, capture_output=True, text=True).stdout


def project(root: Path) -> Path:
    (root / "Packages/demo").mkdir(parents=True)
    (root / "Packages/.gitignore").write_bytes(b"/*/\n")
    (root / "Packages/demo/A.cs").write_bytes(b"first\nsecond\n")
    (root / "Packages/demo/package.json").write_text('{"version": "1.0.0"}')
    (root / "Packages/vpm-manifest.json").write_bytes(
        b'{\r\n  "dependencies": {},\r\n  "locked": {"demo": {"version": "1.0.0"}}\r\n}')
    (root / "Packages/manifest.json").write_text('{"dependencies": {}}')
    return root


class RestoreTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = project(Path(tmp.name))
        git(self.root, "init", "-q")
        git(self.root, "add", "Packages")
        git(self.root, "commit", "-qm", "Fixture")
        self.patch = self.root / "demo.patch"
        self.patch.write_bytes(PATCH.encode())
        seed = tempfile.TemporaryDirectory()
        self.addCleanup(seed.cleanup)
        self.seed = Path(seed.name)
        for name, value in {"patch_files": lambda: [self.patch], "SEED": self.seed}.items():
            patcher = mock.patch.object(restore, name, value)
            patcher.start()
            self.addCleanup(patcher.stop)

    def write_seed(self, files: dict[str, str]) -> None:
        for name, text in files.items():
            (self.seed / name).parent.mkdir(parents=True, exist_ok=True)
            (self.seed / name).write_text(text)

    def test_patches_ignored_files_idempotently(self):
        self.assertEqual(["demo.patch: not applied"], restore.problems(self.root))
        before = git(self.root, "status", "--porcelain", "--ignored")
        with contextlib.redirect_stdout(io.StringIO()):
            restore.apply_patches(self.root)
        self.assertEqual(b"first\npatched\n", (self.root / "Packages/demo/A.cs").read_bytes())
        self.assertEqual(b"added\n", (self.root / "Packages/demo/B.cs").read_bytes())
        self.assertEqual(before, git(self.root, "status", "--porcelain", "--ignored"))
        self.assertEqual("", git(self.root, "diff", "--cached", "--name-only"))
        self.assertEqual([], restore.problems(self.root))
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            restore.apply_patches(self.root)
        self.assertIn("already applied", output.getvalue())
        self.assertEqual(b"first\npatched\n", (self.root / "Packages/demo/A.cs").read_bytes())

    def test_liltoon_patch_keeps_the_original_crlf_with_and_without_git(self):
        self.patch = self.root / restore.LILTOON_PATCH
        self.patch.write_bytes(PATCH.encode())
        for root in (self.root, project(self.root / "archive")):
            source = root / "Packages/demo/A.cs"
            source.write_bytes(b"first\r\nsecond\r\n")
            self.assertEqual("pending", restore.patch_state(root, self.patch))
            with contextlib.redirect_stdout(io.StringIO()):
                restore.apply_patches(root)
            self.assertEqual(b"first\r\npatched\r\n", source.read_bytes())
            self.assertEqual("applied", restore.patch_state(root, self.patch))

    def test_conflict_names_the_package_and_deletes_nothing(self):
        (self.root / "Packages/demo/A.cs").write_bytes(b"first\nlocal edit\n")
        with self.assertRaisesRegex(ValueError, r"--reinstall demo"):
            restore.apply_patches(self.root)
        self.assertEqual(b"first\nlocal edit\n", (self.root / "Packages/demo/A.cs").read_bytes())

    def test_nested_copy_ignores_the_enclosing_repository(self):
        inner = project(self.root / "copy")
        self.assertEqual(["demo.patch: not applied"], restore.problems(inner))
        with contextlib.redirect_stdout(io.StringIO()):
            restore.apply_patches(inner)
        self.assertEqual(b"first\npatched\n", (inner / "Packages/demo/A.cs").read_bytes())
        self.assertEqual(b"first\nsecond\n", (self.root / "Packages/demo/A.cs").read_bytes())

    def test_vrcfury_temp_package_is_ready_before_the_first_upm_resolution(self):
        package = self.root / "Packages" / restore.VRCFURY
        source = package / "Editor-Common/TmpFilePackage.cs"
        source.parent.mkdir(parents=True)
        data = b'{"name": "com.vrcfury.temp"}'
        source.write_text('private static readonly string PackageJson =\n'
                          '"{\\"name\\": " +\n"\\"com.vrcfury.temp\\"}";\n', encoding="utf-8")
        target = self.root / "Packages/com.vrcfury.temp/package.json"
        before = git(self.root, "status", "--porcelain")
        with mock.patch.object(restore, "locked", return_value={restore.VRCFURY: "1"}), \
                mock.patch.object(restore, "VRCFURY_TEMP_DIGEST", hashlib.sha256(data).hexdigest()):
            with self.assertRaisesRegex(ValueError, "Missing VRCFury"):
                restore.vrcfury_temp_manifest(self.root, check=True)
            self.assertFalse(target.exists())
            restore.vrcfury_temp_manifest(self.root, check=False)
            self.assertEqual(target.read_bytes(), data)
            restore.vrcfury_temp_manifest(self.root, check=True)
            restore.vrcfury_temp_manifest(self.root, check=False)
            self.assertEqual(git(self.root, "status", "--porcelain"), before)
            target.write_bytes(b"local metadata")
            with self.assertRaisesRegex(ValueError, "Preserving unexpected"):
                restore.vrcfury_temp_manifest(self.root, check=False)
            self.assertEqual(target.read_bytes(), b"local metadata")
            source.write_text('private static readonly string PackageJson = "different";')
            with self.assertRaisesRegex(ValueError, "Review the changed"):
                restore.vrcfury_temp_manifest(self.root, check=False)
            source.write_text("private static readonly string PackageJson = GetMetadata();")
            with self.assertRaisesRegex(ValueError, "Cannot read"):
                restore.vrcfury_temp_manifest(self.root, check=False)
            self.assertEqual(target.read_bytes(), b"local metadata")

    def test_version_problems(self):
        self.assertEqual({}, restore.version_problems(self.root))
        (self.root / "Packages/demo/package.json").write_text('{"version": "0.9.0"}')
        self.assertIn("0.9.0, vpm-manifest.json locks 1.0.0", restore.version_problems(self.root)["demo"])
        (self.root / "Packages/demo/package.json").unlink()
        self.assertIn("missing", restore.version_problems(self.root)["demo"])

    def test_seed_restores_guids_and_reports_files_the_package_lost(self):
        (self.root / "Packages/demo/x.cs").write_text("code")
        self.write_seed({"demo/x.cs.meta": "guid: 1\n", "demo/Gone.cs.meta": "guid: 2\n",
                         "demo/Lib.meta": "guid: 3\n", "demo/Lib/y.cs.meta": "guid: 4\n",
                         "demo/XR.meta": "guid: 5\n", "demo/XR/Settings.asset": "settings",
                         "demo/XR/Settings.asset.meta": "guid: 6\n", "absent/XR/Settings.asset": "settings",
                         "absent/XR/Settings.asset.meta": "guid: 7\n"})
        missing = "seed gives it a GUID. Update Tools/VpmPackages/seed/demo for version 1.0.0."
        expected = [f"Packages/demo/Gone.cs: missing, but the {missing}",
                    f"Packages/demo/Lib: missing, but the {missing}",
                    f"Packages/demo/Lib/y.cs: missing, but the {missing}",
                    "Packages/demo: 3 seeded .meta files missing or regenerated with new GUIDs"]
        self.assertEqual(expected, restore.seed_problems(self.root))
        self.assertEqual([], restore.seed_problems(self.root, {"demo"}))
        self.assertEqual(["demo"], restore.apply_seed(self.root))
        package = self.root / "Packages/demo"
        self.assertEqual("guid: 1\n", (package / "x.cs.meta").read_text())
        self.assertEqual("settings", (package / "XR/Settings.asset").read_text())
        self.assertEqual("guid: 5\n", (package / "XR.meta").read_text())
        self.assertFalse((package / "Gone.cs.meta").exists())
        self.assertFalse((package / "Lib").exists() or (package / "Lib.meta").exists())
        self.assertFalse((self.root / "Packages/absent").exists())
        self.assertEqual(expected[:3], restore.seed_problems(self.root))
        self.assertEqual([], restore.apply_seed(self.root))
        (package / "x.cs.meta").write_text("guid: 8\n")  # Unity imported the package before the restore.
        self.assertEqual(["demo"], restore.apply_seed(self.root))
        self.assertEqual("guid: 1\n", (package / "x.cs.meta").read_text())
        (package / "package.json").write_text('{"version": "0.9.0"}')  # Restore reinstalls it before seeding.
        self.assertEqual(["Packages/demo: 0.9.0, vpm-manifest.json locks 1.0.0"], restore.problems(self.root))

    def test_main_reinstalls_only_missing_packages_and_restores_their_seed(self):
        (self.root / "Packages/demo/x.cs").write_text("code")
        meta = self.root / "Packages/demo/x.cs.meta"
        self.write_seed({"demo/x.cs.meta": "guid: 1\n"})
        (self.root / "Packages/demo/package.json").unlink()
        manifest = (self.root / "Packages/vpm-manifest.json").read_bytes()
        calls = []

        def fake(command, **kwargs):
            if command[0] != "vrc-get":
                return REAL_RUN(command, **kwargs)
            calls.append(command[1:])
            if command[1:3] == ["repo", "list"]:
                return subprocess.CompletedProcess(command, 0, "x: VRCFury (from https://vcc.vrcfury.com/)\n", "")
            if command[1] == "reinstall":
                (self.root / "Packages/demo/package.json").write_text('{"version": "1.0.0"}')
                (self.root / "Packages/vpm-manifest.json").write_text(json.dumps(json.loads(manifest)))
            return subprocess.CompletedProcess(command, 0, "", "")

        with mock.patch.object(restore, "PROJECT", self.root), \
                mock.patch.object(restore.shutil, "which", return_value="vrc-get"), \
                mock.patch.object(restore.subprocess, "run", side_effect=fake), \
                contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(0, restore.main([]))
            reinstall = [call for call in calls if call[0] == "reinstall"]
            self.assertEqual([["reinstall", "--yes", "--project", str(self.root), "demo"]], reinstall)
            self.assertEqual(["repo", "list"], calls[0])
            self.assertNotIn(["repo", "add", "https://vcc.vrcfury.com"], calls)
            self.assertEqual(calls.index(reinstall[0]), len(calls) - 1)
            self.assertEqual("guid: 1\n", meta.read_text())
            self.assertEqual(manifest, (self.root / "Packages/vpm-manifest.json").read_bytes())
            calls.clear()
            self.assertEqual(0, restore.main([]))
            self.assertEqual([], calls)
            meta.write_text("guid: 2\n")
            with contextlib.redirect_stderr(io.StringIO()) as err:
                self.assertEqual(1, restore.main(["--check"]))
            self.assertIn("Packages/demo: 1 seeded .meta files missing", err.getvalue())
            self.assertEqual(0, restore.main([]))
            self.assertEqual("guid: 1\n", meta.read_text())
            self.assertEqual([], calls)

    def test_main_check_changes_nothing(self):
        with mock.patch.object(restore, "PROJECT", self.root), contextlib.redirect_stderr(io.StringIO()) as err:
            self.assertEqual(1, restore.main(["--check"]))
        self.assertIn("demo.patch: not applied", err.getvalue())
        self.assertEqual(b"first\nsecond\n", (self.root / "Packages/demo/A.cs").read_bytes())


class ShippedFilesTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        # Source-only PRs check the pins. Protected builds repeat this suite on the actual bytes.
        cls.private = companion.declared(restore.PROJECT)

    def test_patches_touch_only_their_locked_packages_with_lf_only(self):
        locked = json.loads((restore.PROJECT / "Packages/vpm-manifest.json").read_text(encoding="utf-8-sig"))["locked"]
        for patch in restore.patch_files():
            with self.subTest(patch=patch.name):
                if self.private:
                    self.assertIn(patch.relative_to(restore.PROJECT).as_posix(), self.private)
                    continue
                data = patch.read_bytes()
                self.assertNotIn(b"\r", data)
                self.assertIsNone(re.search(rb"(?m)^\+.*[ \t]+$", data))
                names = restore.patch_packages(patch)
                self.assertTrue(names)
                allowed = {
                    "sdk-constraint-shutdown.patch": {"com.vrchat.base"},
                    "sdk-batch-avatar-panel.patch": {"com.vrchat.avatars"},
                    "sdk-batch-mipmaps.patch": {"com.vrchat.base"},
                    "fit-preview-shadow-hierarchy.patch": {"nadena.dev.modular-avatar"},
                    "armature-lock-transform-range.patch": {"nadena.dev.modular-avatar"},
                    "armature-lock-lifetime.patch": {"nadena.dev.modular-avatar"},
                    "ma-mesh-buffers.patch": {"nadena.dev.modular-avatar"},
                    "liltoon-build-materials.patch": {"jp.lilxyzw.liltoon"},
                    "liltoon-active-pipeline.patch": {"jp.lilxyzw.liltoon"},
                    "compressor-pruned-slots.patch": {"dev.limitex.avatar-compressor"},
                    "optimizer-build-materials.patch": {"com.anatawa12.avatar-optimizer"},
                    "optimizer-mesh-buffers.patch": {"com.anatawa12.avatar-optimizer"},
                }.get(patch.name, {"com.vrchat.base", "com.vrchat.avatars"})
                self.assertTrue(set(names) <= allowed & locked.keys())

    def test_listings_are_public(self):
        text = (restore.HERE / "listings.json").read_text(encoding="utf-8")
        urls = json.loads(text)["public"]
        self.assertEqual(len(urls), len({url.rstrip("/") for url in urls}))
        self.assertTrue(all(url.startswith("https://") for url in urls))
        self.assertIsNone(re.search(r"(?i)facetracking|header|authorization|token", text))

    def test_seed_matches_build_settings(self):
        settings = (restore.PROJECT / "ProjectSettings/EditorBuildSettings.asset").read_text(encoding="utf-8")
        seed = restore.SEED / "com.vrchat.base"
        if self.private:
            prefix = seed.relative_to(restore.PROJECT).as_posix() + "/"
            self.assertEqual(9, sum(name.startswith(prefix) for name in self.private))
            return
        guids = {restore.guid(meta) for meta in seed.rglob("*.meta")}
        for referenced in re.findall(r"guid: (\w+)", settings):
            if referenced in {"efdfdb0128dd018458c4157a4fa50333", "93cc124729222124f98ef7f7b2b55203"}:
                self.assertIn(referenced, guids)
        self.assertEqual(9, sum(1 for path in seed.rglob("*") if path.is_file()))

    def test_seed_keeps_the_ma2bt_script_guid_that_scenes_reference(self):
        locked = json.loads((restore.PROJECT / "Packages/vpm-manifest.json").read_text(encoding="utf-8-sig"))["locked"]
        if self.private:
            self.assertIn("Tools/VpmPackages/seed/com.zhuozhi.ma2bt-pro/Runtime/MAToBlendTreePro.cs.meta", self.private)
            self.assertIn(template(MAIN_SCENE).as_posix(), self.private)
            self.assertIn("com.zhuozhi.ma2bt-pro", locked)
            return
        self.assertTrue(set(restore.seeded_packages()) <= locked.keys())
        seed = restore.SEED / "com.zhuozhi.ma2bt-pro"
        self.assertTrue(all(path.suffix == ".meta" for path in seed.rglob("*") if path.is_file()))
        script = restore.guid(seed / "Runtime/MAToBlendTreePro.cs.meta")
        scene = (restore.PROJECT / template(MAIN_SCENE)).read_text(encoding="utf-8")
        self.assertIn(f"guid: {script}, type: 3", scene)


if __name__ == "__main__":
    unittest.main()
