import io
import os
import subprocess
import tempfile
import unittest
from contextlib import redirect_stderr
from pathlib import Path
from unittest.mock import patch

from Tools import unity_editor
from Tools.AvatarRelease import run


class ReleaseCommandTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="avatar batch ")
        self.addCleanup(temp.cleanup)
        self.project = Path(temp.name).resolve()
        settings = self.project / "ProjectSettings"
        settings.mkdir()
        (settings / "ProjectVersion.txt").write_text("m_EditorVersion: 6000.0.67f1\n", encoding="utf-8")
        self.manifest = self.project / "UserSettings/AvatarReleaseBatch.json"
        self.manifest.parent.mkdir()
        self.manifest.write_text("{}", encoding="utf-8")
        self.editor = self.project / "fixture editor.exe"
        self.editor.touch()
        self.args = ["--project", str(self.project), "--editor", str(self.editor)]

    def test_all_modes_deliver_exact_arguments_and_editor_exit_code(self):
        for mode in ("Plan", "Prepare", "Test", "VerifyPending", "Publish"):
            with self.subTest(mode=mode):
                confirmation = ["--confirm-rights"] if mode == "Publish" else []
                version = subprocess.CompletedProcess([], 0, stdout="6000.0.67f1\n")
                exit_status = subprocess.CompletedProcess([], 23)
                # Keep the exact-argument test independent of the caller's environment and out of failure logs.
                with patch.object(os, "environ", {}), \
                        patch.object(subprocess, "run", side_effect=[version, exit_status]) as process:
                    self.assertEqual(run.main([mode, *self.args, *confirmation]), 23)
                expected = [str(self.editor), "-batchmode", "-projectPath", str(self.project),
                            "-buildTarget", "Win64", "-force-d3d11", "-executeMethod",
                            "AvatarReleaseCommandLine.Run", "-avatarReleaseManifest", str(self.manifest),
                            "-avatarReleaseMode", mode, "-logFile", "-"]
                if confirmation:
                    expected.append("-avatarReleaseConfirmRights")
                self.assertEqual(process.call_args.args, (expected,))
                self.assertEqual(process.call_args.kwargs, {"cwd": self.project})

    def test_plan_filters_even_empty_protected_variables(self):
        for value in ("", "fixture"):
            environment = {"PATH": "tools", "AVATAR_RELEASE_BINDINGS": value, "UNITY_CACHE_KEY": value,
                           "UAM_KEY_SECRET": value, "UAM_KEY_ID": value, "UAM_AGE_IDENTITY": value, "UAM_PROJECT": value}
            with self.subTest(empty=not value), patch.object(os, "environ", environment), \
                    patch.object(run, "resolve_editor", return_value=self.editor), \
                    patch.object(subprocess, "run", return_value=subprocess.CompletedProcess([], 0)) as process:
                self.assertEqual(run.main(["Plan", *self.args]), 0)
                self.assertEqual(process.call_args.kwargs, {"cwd": self.project, "env": {"PATH": "tools"}})

    def test_invalid_arguments_never_start_editor(self):
        cases = (["Publish"], ["VerifyPending", "--confirm-rights"], ["Plan", "--confirm-rights"],
                 ["Publish", "--confirm"], ["UndeclaredMode"], ["Prepare", "--manifest", "missing.json"])
        for args in cases:
            with self.subTest(args=args), patch.object(subprocess, "run") as process:
                with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as result:
                    run.main([*self.args, *args])
                self.assertEqual(result.exception.code, 2)
                process.assert_not_called()

    def test_absolute_manifest_with_unicode_and_punctuation(self):
        manifest = self.project / "本地清单 & test.json"
        manifest.touch()
        with patch.object(run, "resolve_editor", return_value=self.editor), patch.object(run, "run_editor") as call:
            run.main(["Plan", *self.args, "--manifest", str(manifest)])
        argv = call.call_args.args[2]
        self.assertEqual(argv[argv.index("-avatarReleaseManifest") + 1], str(manifest))

    def test_unity_exe_must_match_project_pin(self):
        # patch.dict clears and recreates the Windows environment, dropping empty Git config values.
        with patch.object(os, "environ", {**os.environ, "UNITY_EXE": str(self.editor)}):
            for version, expected in (("6000.0.67f1_revision", True), ("2022.3.22f1", False), ("", False)):
                with self.subTest(version=version), patch.object(
                    subprocess, "run", return_value=subprocess.CompletedProcess([], 0, stdout=version)
                ):
                    if expected:
                        self.assertEqual(unity_editor.resolve_editor(self.project), self.editor)
                    else:
                        with self.assertRaises(ValueError):
                            unity_editor.resolve_editor(self.project)

    def test_real_child_receives_arguments_and_its_exit_status_propagates(self):
        if os.name == "nt":
            stub = self.project / "fixture child.cmd"
            stub.write_text(
                '@echo off\n:next\nif "%~1"=="" exit /b 23\n>>received.txt echo(%~1\nshift\ngoto next\n',
                encoding="ascii",
            )
        else:
            stub = self.project / "fixture child"
            stub.write_text('#!/bin/sh\nprintf "%s\\n" "$@" > received.txt\nexit 23\n', encoding="ascii")
            stub.chmod(0o755)
        with patch.object(run, "resolve_editor", return_value=stub):
            self.assertEqual(run.main(["Plan", *self.args]), 23)
        actual = (self.project / "received.txt").read_text().splitlines()
        self.assertEqual(actual[actual.index("-avatarReleaseManifest") + 1], str(self.manifest))
        self.assertEqual(actual[actual.index("-avatarReleaseMode") + 1], "Plan")
        self.assertNotIn("-quit", actual)


if __name__ == "__main__":
    unittest.main()
