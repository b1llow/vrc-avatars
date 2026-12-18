from contextlib import redirect_stderr, redirect_stdout
import io
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

from Tools.AvatarRelease import bindings, select_targets
from Tools.AvatarRelease.test_bindings import fixture


class SelectTargetTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.config = fixture(self.root)
        (self.root / bindings.LOCAL).parent.mkdir()
        (self.root / bindings.LOCAL).write_bytes(bindings.json_bytes(self.config))

    def test_reordering_preserves_canonical_avatars_and_covers(self):
        catalog = json.loads(Path(select_targets.__file__).with_name("selestia.json").read_bytes())
        selected = [entry for entry in catalog["targets"] if entry["key"] in {"Chromium", "LilithVice"}]
        selected.reverse()
        for entry in selected:
            entry["blueprintId"] = self.config["blueprints"][entry["key"]]
        keys = [item["key"] for item in selected]
        output = subprocess.check_output([sys.executable, "-B", "-m", "Tools.AvatarRelease.select_targets",
                                          "--project", str(self.root), "--run", "fit-review-01", *keys])
        self.assertEqual(json.loads(output), {"run": "fit-review-01", "profile": "selestia", "targets": selected})
        self.assertTrue(all(set(item) == {"key", "blueprintId"} for item in selected))

    def test_invalid_inputs_emit_no_partial_manifest(self):
        for args in (["--run", "good"], ["--run", "good", "Chromium", "Chromium"],
                     ["--run", "good", "Original", "unknown"], ["--run", "../other", "Original"],
                     ["--run", "cOm3", "Original"], ["--run", "x" * 81, "Original"]):
            with self.subTest(args=args), redirect_stderr(io.StringIO()), redirect_stdout(io.StringIO()) as output:
                with self.assertRaises(SystemExit) as failure:
                    select_targets.main(["--project", str(self.root), *args])
                self.assertEqual(failure.exception.code, 2)
                self.assertEqual(output.getvalue(), "")


if __name__ == "__main__":
    unittest.main()
