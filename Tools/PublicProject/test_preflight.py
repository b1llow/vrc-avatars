import argparse
import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from Tools.PublicProject import companion, preflight, prepare
from Tools.UnityPackages import lock, overlay, sources


class PreflightTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.project = Path(tmp.name).resolve()
        (self.project / "Packages").mkdir()
        (self.project / "UserSettings").mkdir()
        (self.project / "Assets").mkdir()
        (self.project / "Tools/UnityPackages").mkdir(parents=True)
        (self.project / "Packages/vpm-manifest.json").write_text('{"locked": {}}')
        self.purchases = self.project / "purchases"
        self.purchases.mkdir()
        outer = self.purchases / "download"
        outer.write_bytes(b"opaque pinned archive")
        package = dict(key="model", members=["model.unitypackage"], sha256="1" * 64, size=7)
        dep = dict(uri="booth:///12345%20-%20sample.tzst", sha256=sources.sha256(outer),
                   size=outer.stat().st_size, packages=[package])
        (self.project / lock.LOCK).write_text(json.dumps({"version": 1, "dependencies": [dep]}))
        rows = [lock.HEADER]
        for index, (group, path) in enumerate([("model", "Assets/Dummy/asset.mat"),
                                               (overlay.DERIVED, sorted(overlay.MESHES)[0])]):
            rows.append("\t".join((group, str(index) * 32, "1" * 64, "2" * 64, "-", "-", path)))
        (self.project / lock.INDEX).write_text("\n".join(rows))
        for path, spec in [(companion.LOCAL, companion.PIN), (overlay.LOCAL, overlay.PIN)]:
            file = self.project / path
            file.write_bytes(b"pinned archive")
            pin = dict(size=file.stat().st_size, sha256=sources.sha256(file))
            if spec == companion.PIN:
                pin.update(version=1, files={"Tools/UnityPackages/overrides.json": "2" * 64})
            (self.project / spec).write_text(json.dumps(pin))
        self.args = argparse.Namespace(bindings_from_project=None, bindings_from_env=False, licensed_project=None,
                                       booth_dir=None, purchases_dir=self.purchases)

    def run_offline(self, env, *, valid=True):
        before = {n: n.read_bytes() for n in self.project.rglob("*") if n.is_file()}
        log = io.StringIO()
        with contextlib.redirect_stdout(log), patch("os.environ", env), \
                patch.object(prepare.bindings, "configuration", return_value=({"blueprints": {"key": "hidden"}}, []),
                             side_effect=None if valid else ValueError("hidden")), \
                patch.object(sources.Downloads, "fetch", side_effect=AssertionError("download")), \
                patch("subprocess.run", side_effect=AssertionError("child process")):
            status = preflight.inspect(self.project, self.args)
        self.assertEqual(before, {n: n.read_bytes() for n in self.project.rglob("*") if n.is_file()})
        self.assertFalse((self.project / "Builds").exists())
        self.assertNotIn(str(self.project), log.getvalue())
        self.assertNotIn("hidden", log.getvalue())
        return status, log.getvalue()

    def test_offline_pins_without_unpacking_or_writing(self):
        status, log = self.run_offline({})
        self.assertEqual(status, 0)
        self.assertIn("https://booth.pm/ja/items/12345  model  archive", log)
        self.assertIn("0 unresolved", log)

    def test_single_slash_booth_uri_label(self):
        lock_path = self.project / lock.LOCK
        data = json.loads(lock_path.read_text(encoding="utf-8"))
        data["dependencies"][0]["uri"] = "booth:/12345%20-%20sample.tzst"
        lock_path.write_text(json.dumps(data), encoding="utf-8")
        status, log = self.run_offline({})
        self.assertEqual(status, 0)
        self.assertIn("https://booth.pm/ja/items/12345  model  archive", log)

    def test_report_all_missing_categories_and_never_print_private_fields(self):
        (self.purchases / "download").unlink()
        (self.project / overlay.LOCAL).write_bytes(b"bad")
        status, log = self.run_offline({"AVATAR_COMPANION_URI": "https://example.invalid/hidden"}, valid=False)
        self.assertEqual(status, 1)
        for field in ("Release  missing-or-invalid", "Authoring  remote-unchecked",
                      "Fitted assets  missing-or-invalid", "model  missing-or-invalid"):
            self.assertIn(field, log)

    def test_mirror_uses_the_exact_pinned_name(self):
        self.args.booth_dir = self.purchases
        self.args.purchases_dir = None
        self.assertEqual(self.run_offline({})[0], 1)
        (self.purchases / "download").rename(self.purchases / "12345 - sample.tzst")
        self.assertEqual(self.run_offline({})[0], 0)

    def test_cli_preflight_cannot_run_installation(self):
        with patch.object(preflight, "inspect", return_value=1) as check, patch.object(prepare, "prepare") as install:
            self.assertEqual(prepare.main(["--preflight", "--purchases-dir", str(self.purchases)]), 1)
            self.assertEqual(check.call_args.args[1].purchases_dir, self.purchases)
            install.assert_not_called()
