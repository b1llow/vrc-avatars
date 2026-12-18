import base64
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from uuid import UUID

from Tools.AvatarRelease.revision_table import revision_table


BP = "avtr_" + str(UUID(int=11))
OTHER = "avtr_" + str(UUID(int=22))


def entry(key="Chromium", blueprint=BP, previous=21, version=22):
    return {"key": key, "blueprintId": blueprint if previous >= 0 else None, "verified": True,
            "attempt": {"BlueprintId": blueprint, "SuccessId": blueprint, "AuthorId": "fixture-owner",
                        "PreviousVersion": previous, "VerifiedVersion": version}}


class ReleaseNotesTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)

    def receipt(self, name, *targets):
        path = self.root / name / "state.json"
        path.parent.mkdir(exist_ok=True)
        path.write_text(json.dumps({"manifestHash": base64.b64encode(bytes(32)).decode(),
                                    "targets": targets}), encoding="utf-8")
        return path

    def test_verified_update_and_creation_preserve_order_and_merge_identical_receipts(self):
        first = self.receipt("first", entry())
        second = self.receipt("second", entry("New|avatar", OTHER, -1, 1))
        self.assertEqual(revision_table([first, second, first]).splitlines()[2:],
                         [f"| Chromium | `{BP}` | 22 |", f"| New\\|avatar | `{OTHER}` | 1 |"])

    def test_conflicting_targets_and_versions_are_rejected(self):
        first = self.receipt("first", entry())
        for target in (entry("OtherName"), entry(blueprint=OTHER), entry(previous=22, version=23)):
            with self.subTest(target=target), self.assertRaisesRegex(ValueError, "conflicting"):
                revision_table([first, self.receipt("second", target)])

    def test_two_owners_can_have_separate_blueprints_for_the_same_target(self):
        second = entry(blueprint=OTHER, previous=1, version=2)
        second["attempt"]["AuthorId"] = "second-owner"
        rows = revision_table([self.receipt("first", entry()), self.receipt("second", second)]).splitlines()[2:]
        self.assertEqual(rows, [f"| Chromium | `{BP}` | 22 |", f"| Chromium | `{OTHER}` | 2 |"])

    def test_inconsistent_verification_fields_are_rejected(self):
        for field, value in (("SuccessId", OTHER), ("PreviousVersion", -1), ("VerifiedVersion", 21),
                             ("AuthorId", ""), ("VerifiedVersion", True)):
            target = entry()
            target["attempt"][field] = value
            with self.subTest(field=field), self.assertRaises(ValueError):
                revision_table([self.receipt("bad", target)])

    def test_pending_target_prevents_partial_stdout(self):
        target = entry("pending", OTHER)
        target["verified"] = False
        path = self.receipt("mixed", entry(), target)
        result = subprocess.run([sys.executable, "-B", "-m", "Tools.AvatarRelease.revision_table", str(path)],
                                capture_output=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(result.stdout, b"")
        self.assertIn(b"pending", result.stderr)


if __name__ == "__main__":
    unittest.main()
