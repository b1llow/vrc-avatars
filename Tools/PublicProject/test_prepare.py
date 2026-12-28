import io
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from Tools.PublicProject import prepare


class PrepareTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        (self.root / "Packages").mkdir()
        (self.root / prepare.companion.PIN).touch()

    def test_invalid_identity_stops_before_download(self):
        with patch.object(prepare.verify, "check_contents"), patch.object(prepare.bindings, "catalog", return_value=[]), \
                patch.object(prepare.companion, "prepare") as materials, patch.object(prepare, "vpm") as packages:
            with self.assertRaisesRegex(ValueError, "local release bindings"):
                prepare.prepare(self.root)
            materials.assert_not_called()
            packages.assert_not_called()

    def test_check_only_invokes_local_checks(self):
        with patch.object(prepare.verify, "check_contents"), patch.object(prepare, "vpm") as packages, \
                patch.object(prepare.companion, "prepare") as materials, \
                patch.object(prepare.imports, "restore") as assets, \
                patch.object(prepare.bindings, "prepare", return_value={}) as bindings:
            prepare.prepare(self.root, check=True)
            packages.assert_called_once_with(self.root, True)
            materials.assert_called_once_with(self.root, check=True)
            assets.assert_called_once_with(self.root, check=True)
            bindings.assert_called_once_with(self.root, check=True)

    def test_credentials_do_not_reach_vpm_or_console(self):
        env = {"PATH": "tools", "AVATAR_RELEASE_BINDINGS": "private", "AVATAR_COMPANION_URI": "private",
               "AVATAR_OVERLAY_URI": "private", "MEGA_FOLDER_LINK": "private",
               "BOOTH_WORKER_URL": "private", "CF_ACCESS_CLIENT_ID": "private",
               "CF_ACCESS_CLIENT_SECRET": "private",
               "UNITY_PASSWORD": "private", "TRITURBO_VPM_HEADER": "private"}
        with patch("os.environ", env), patch("subprocess.run") as run:
            run.return_value.returncode = 1
            run.return_value.stdout = b""
            run.return_value.stderr = b"private"
            with self.assertRaises(ValueError) as failure:
                prepare.vpm(self.root, False)
            self.assertNotIn("private", str(failure.exception))
            self.assertEqual(run.call_args.kwargs["env"], {"PATH": "tools"})
            self.assertTrue(run.call_args.kwargs["capture_output"])

    def test_confidential_prepare_preserves_only_safe_worker_diagnostics(self):
        env = {"BOOTH_WORKER_URL": "https://private.invalid", "CF_ACCESS_CLIENT_SECRET": "private"}
        with patch("os.environ", env), patch.object(prepare, "prepare") as run:
            for error, reason in ((prepare.MirrorError("BOOTH worker access denied (HTTP 403)"),
                                   "BOOTH worker access denied (HTTP 403)"),
                                  (ValueError("private exception text"), "ValueError")):
                with self.subTest(error=type(error)), patch("sys.stderr", new_callable=io.StringIO) as log:
                    run.side_effect = error
                    self.assertEqual(prepare.main([]), 1)
                    self.assertEqual(log.getvalue(), f"Prepare failed: {reason}\n")

    def test_public_snapshot_fails_closed_on_edited_tracked_input(self):
        with patch.object(prepare.verify, "check_contents", side_effect=ValueError("snapshot changed")), \
                patch.object(prepare, "vpm") as packages:
            with self.assertRaisesRegex(ValueError, "snapshot changed"):
                prepare.prepare(self.root)
            packages.assert_not_called()
