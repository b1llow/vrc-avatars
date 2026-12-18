import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


SCRIPT = Path(__file__).with_name("sdk_upgrade.ps1").resolve()
RESOLVER = Path("Packages/com.vrchat.core.vpm-resolver/Editor/Dependencies/SemanticVersioning.dll")


def manifest(sdk: str | None, aao: str | None = None) -> str:
    locked = {} if sdk is None else {"com.vrchat.avatars": {"version": sdk, "dependencies": {"com.vrchat.base": sdk}}}
    if aao is not None:
        locked["com.anatawa12.avatar-optimizer"] = {
            "version": "1.9.25", "dependencies": {"com.vrchat.avatars": aao} if aao else {}}
    return json.dumps({"dependencies": {}, "locked": locked})


class SdkUpgradeTests(unittest.TestCase):
    def test_comparison_uses_locked_versions_and_vpm_semantics(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            pins = root / "Packages/vpm-manifest.json"
            pins.parent.mkdir(parents=True)
            pins.write_text(manifest("3.11.0-beta.1", ">=3.7.0 <3.11.0"))
            subprocess.run(["git", "init", "-q"], cwd=root, check=True)
            subprocess.run(["git", "add", "Packages"], cwd=root, check=True)
            subprocess.run(["git", "-c", "user.name=test", "-c", "user.email=test@invalid",
                            "-c", "commit.gpgsign=false", "commit", "-qm", "Pin versions"], cwd=root, check=True)
            def check():
                return subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-File", str(SCRIPT),
                                       "-Project", str(root), "-Base", "HEAD"],
                                      text=True, capture_output=True)
            result = check()
            self.assertEqual(0, result.returncode, result.stderr)
            pins.write_text(manifest(None))
            result = check()
            self.assertNotEqual(0, result.returncode)
            self.assertIn("Missing", result.stderr)
            local_dll = SCRIPT.parents[2] / RESOLVER
            if not local_dll.is_file():
                self.skipTest("Upgrade comparisons require the VPM resolver that the restore tool installs")
            (root / RESOLVER).parent.mkdir(parents=True)
            shutil.copyfile(local_dll, root / RESOLVER)
            pins.write_text(manifest("3.11.0", ">=3.7.0 <3.11.0"))
            result = check()
            self.assertNotEqual(0, result.returncode)
            self.assertIn("outside AAO", result.stderr)
            pins.write_text(manifest("3.11.0", "^3.11.0"))
            result = check()
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertIn("satisfies AAO", result.stdout)
            pins.write_text(manifest("3.10.0", "^3.11.0"))
            self.assertEqual(0, check().returncode)  # A downgrade is outside the upgrade policy.
            pins.write_text(manifest("4.0.0", ""))
            self.assertEqual(0, check().returncode)
            pins.write_text(manifest("4.0.0"))
            self.assertEqual(0, check().returncode)
