from contextlib import redirect_stdout
import io
import os
from pathlib import Path
import subprocess
import sys
import unittest
from unittest.mock import patch

from Tools.VpmPackages import ci


class CiTests(unittest.TestCase):
    def test_exit_code_controls_success_even_when_tool_uses_stderr(self):
        with redirect_stdout(io.StringIO()) as output:
            ci.run("check", [sys.executable, "-c", "import sys; print('private warning', file=sys.stderr)"])
        self.assertEqual(output.getvalue(), "VPM: check\n")

    def test_failures_keep_stage_without_command_or_raw_response(self):
        for result, category in (
            (subprocess.CompletedProcess([], 1, stdout=b"private-header HTTP 401"), "access denied"),
            (subprocess.CompletedProcess([], 1, stdout=b"private-header detail"), "unclassified tool error"),
            (subprocess.TimeoutExpired(["private-header"], 900), "TimeoutExpired"),
        ):
            with patch.object(subprocess, "run", side_effect=[result]), redirect_stdout(io.StringIO()) as output:
                with self.assertRaisesRegex(RuntimeError, "register: .*" + category) as caught:
                    ci.run("register", ["tool", "private-header"])
                self.assertNotIn("private-header", output.getvalue() + str(caught.exception))

    def test_only_registration_is_given_the_private_listing(self):
        url, header = "https://example.org/list", "X-Private: mock-only"
        environment = {"RUNNER_TEMP": "runner", "TRITURBO_VPM_URL": url, "TRITURBO_VPM_HEADER": header}
        with patch.object(os, "environ", environment), patch.object(ci, "run") as run, redirect_stdout(io.StringIO()):
            ci.main()
        self.assertEqual(environment, {"RUNNER_TEMP": "runner"})
        commands = [call.args[1] for call in run.call_args_list]
        self.assertEqual(commands[0], [str(Path("runner/vrc-get.exe")), "repo", "add", url, "--header", header])
        for command in commands[1:]:
            self.assertNotIn(header, command)
            self.assertNotIn(url, command)
        self.assertEqual(commands[1][-1], "Tools.VpmPackages.restore")
        self.assertEqual(commands[2], commands[1] + ["--check"])
