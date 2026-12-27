import contextlib
import io
import json
import os
from pathlib import Path, PureWindowsPath
import subprocess
import tempfile
import unittest
from unittest.mock import patch

from Tools.AvatarRelease import build_tests as builds
from Tools.AvatarRelease import run as release
from Tools import unity_editor


class BuildTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.cases = builds.catalog(builds.PROJECT)

    def test_catalog_and_scope(self):
        self.assertEqual(len(self.cases), 12)
        self.assertEqual(len(builds.select(self.cases, "selestia")), 9)
        shinano = builds.select(self.cases, "shinano")
        self.assertEqual({c.key for c in shinano}, {"ShinanoDanzai", "ShinanoOptimized", "ShinanoDanzaiNSFW"})
        self.assertEqual(len(builds.select(self.cases, "Original,Chromium,original")), 2)
        with self.assertRaises(ValueError):
            builds.select(self.cases, "Original,unknown")
        self.assertEqual(builds.affected(["README.md"]), set())
        self.assertEqual(builds.affected(["README.md", "Assets/_Project/Selestia/FaceTracking/x.cs"]), {"selestia"})
        self.assertEqual(builds.affected(["Assets/_Project/Shinano.meta"]), {"shinano"})
        for shared in ("Assets/_Project/Common/Foo.cs", "Packages/unitypackage-lock.json",
                       "ProjectSettings/ProjectVersion.txt", "Tools/VpmPackages/restore.py"):
            self.assertEqual(builds.affected([shared]), {"selestia", "shinano"})

    def test_short_run_folders_leave_room_for_nested_sdk_receipts(self):
        root = self.root / "Builds/AvatarBuildTests"
        first = builds.new_test_folder(root)
        second = builds.new_test_folder(root)
        self.assertNotEqual(first, second)
        self.assertTrue(first.is_dir() and second.is_dir())
        self.assertTrue(first.parent.samefile(root))
        checkout = PureWindowsPath("C:/" + "p" * 80)
        for target in self.cases:
            folder = checkout / "Builds/AvatarBuildTests" / first.name / "state" / target.key
            sdk = folder / "bundles/0" / ("a" * 32) / (".prepare-" + "b" * 32)
            for artifact in ("avatar.vrca", "avatar.buildreport", "sdk-receipt.json"):
                self.assertLess(len(str(sdk / artifact)), 260)

    def test_ci_plan_covers_each_target_once_and_skips_empty_steps(self):
        for names in ["all", "selestia", "shinano", "Original,ShinanoOptimized", "Chromium"]:
            output = self.root / (names + ".out")
            # Replacing the mapping preserves empty Windows environment values used by Git.
            environment = {**os.environ, "GITHUB_OUTPUT": str(output)}
            with patch.object(builds.os, "environ", environment), contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(builds.main(["--plan", "--targets", names]), 0)
            entries = dict(line.split("=", 1) for line in output.read_text(encoding="utf-8").splitlines())
            targets = entries.pop("targets")
            self.assertEqual(targets, ",".join(c.key for c in builds.select(self.cases, names)))
            self.assertEqual(",".join(entries.values()), targets)
            self.assertLessEqual(len(entries), builds.CI_BATCHES)
            self.assertEqual(list(entries), [f"batch{i+1}" for i in range(len(entries))])
        self.assertEqual(builds.ci_batches([]), [])
        self.assertEqual([len(group.split(",")) for group in builds.ci_batches(self.cases)], [3, 3, 3, 3])
        more = self.cases + [builds.Case("shinano", {"key": "Future"})]
        self.assertEqual(",".join(builds.ci_batches(more)), ",".join(c.key for c in more))

    def test_hosted_editor_reserves_cpu_for_the_runner(self):
        with patch.object(unity_editor, "os") as platform, patch("subprocess.Popen") as launch, \
                patch.object(subprocess, "BELOW_NORMAL_PRIORITY_CLASS", 123, create=True):
            platform.name = "nt"
            platform.environ = {}
            launch.return_value.__enter__.return_value.wait.return_value = 0
            for background, cpus, expected in [(False, 4, 0), (True, None, 1), (True, 1, 1), (True, 2, 1),
                                                (True, 4, 3), (True, 8, 7)]:
                platform.process_cpu_count.return_value = cpus
                unity_editor.run_editor(self.root / "Unity.exe", self.root, [], progress=lambda: None,
                                        background=background)
                args = launch.call_args.args[0]
                if background:
                    self.assertEqual(args[args.index("-job-worker-count") + 1], str(expected))
                    self.assertEqual(launch.call_args.kwargs["creationflags"], 123)
                else:
                    self.assertNotIn("-job-worker-count", args)
                    self.assertNotIn("creationflags", launch.call_args.kwargs)

    def test_prepare_restores_first_without_changing_release_modes(self):
        project = self.root
        (project / release.LOCK).parent.mkdir()
        (project / release.LOCK).touch()
        (project / "input.json").touch()
        args = ["--project", str(project), "--manifest", "input.json"]
        with patch.object(release, "restore", side_effect=ValueError("broken lock")) as restore, \
                patch.object(release, "resolve_editor") as editor, \
                patch.object(release, "run_editor", return_value=0) as launch:
            with self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
                release.main(["Prepare", *args])
            editor.assert_not_called()
            launch.assert_not_called()
            self.assertEqual(release.main(["Plan", *args]), 0)
            restore.assert_called_once()

    def test_all_cases_use_one_editor_and_fresh_journals(self):
        cases = builds.select(self.cases, "Original,ShinanoOptimized")
        def editor(exe, project, args, *, progress, background):
            self.assertFalse(background)
            self.assertIn("-avatarReleaseBuildTests", args)
            self.assertEqual(args[args.index("-avatarReleaseMode") + 1], "Prepare")
            self.assertNotIn("-avatarReleaseConfirmRights", args)
            self.assertNotIn("-quit", args)
            folder = Path(args[args.index("-avatarReleaseManifest") + 1])
            self.assertFalse((folder / "state").exists())
            self.assertEqual(len(list(folder.glob("*.json"))), 2)
            log = ""
            for case in cases:
                doc = json.loads((folder / f"{case.key}.json").read_text(encoding="utf-8"))
                self.assertEqual(doc["profile"], case.profile)
                self.assertEqual(doc["targets"], [case.target])
                log += self.success(folder, case)
            (folder / "Editor.log").write_text(log + "AVATAR_RELEASE_CLI_COMPLETE Prepare\n", encoding="utf-8")
            progress()
            return 0

        with patch.object(builds, "problems", return_value=[]), patch.object(builds, "restore"), \
                patch.object(builds, "resolve_editor"), patch.object(builds, "summarize"), \
                patch.object(builds, "run_editor", side_effect=editor) as launch:
            self.assertEqual(builds.run(self.root, cases, None, None), 0)
            launch.assert_called_once()

    def test_only_complete_progress_markers_reach_ci(self):
        log = builds.BuildLog(self.root / "Editor.log")
        with contextlib.redirect_stdout(io.StringIO()) as output:
            log.update()
            log.path.write_bytes(b"private data\nAVATAR_BUILD_TEST_BEGIN Orig")
            log.update()
            self.assertEqual(output.getvalue(), "")
            with log.path.open("ab") as f:
                f.write(b"inal\r\nAVATAR_BATCH Original Original PUBLISH_BUILD_VERIFIED\r\n")
            log.update()
            log.update()
        self.assertEqual(output.getvalue(), "AVATAR_BUILD_TEST_BEGIN Original\n")
        self.assertEqual(len(log.lines), 2)
        with contextlib.redirect_stdout(output), patch.object(builds.time, "monotonic", return_value=log.started + 121):
            log.update()
            log.update()
        self.assertEqual(output.getvalue().count("log bytes"), 1)
        self.assertNotIn("private data", output.getvalue())

    def test_isolated_sdk_crash_cannot_skip_the_next_avatar_or_be_reported_as_success(self):
        cases = self.cases[:3]
        folders = []

        def editor(exe, project, args, *, progress, background):
            folder = Path(args[args.index("-avatarReleaseManifest") + 1])
            case = cases[len(folders)]
            self.assertNotIn(folder, folders)
            folders.append(folder)
            self.assertEqual([p.stem for p in folder.glob("*.json")], [case.key])
            self.assertTrue(background)
            self.assertEqual(args[args.index("-avatarReleaseMode") + 1], "Prepare")
            if case == cases[1]:
                Path(args[-1]).write_text(f"AVATAR_BUILD_TEST_BEGIN {case.key}\n"
                                          "Could not allocate memory: private path\n", encoding="utf-8")
                return 3758096385
            Path(args[-1]).write_text(self.success(folder, case) + "AVATAR_RELEASE_CLI_COMPLETE Prepare\n",
                                      encoding="utf-8")
            return 0

        with patch.object(builds, "problems", return_value=[]), patch.object(builds, "restore") as restore, \
                patch.object(builds, "resolve_editor"), patch.object(builds, "summarize") as summary, \
                patch.object(builds, "run_editor", side_effect=editor) as launch, \
                contextlib.redirect_stdout(io.StringIO()) as output, contextlib.redirect_stderr(io.StringIO()):
            status = builds.run(self.root, cases, None, None, background=True, isolate=True)
            self.assertEqual(status, 1)
            self.assertEqual(launch.call_count, 3)
            restore.assert_called_once()
            self.assertIn("memory allocation failed", output.getvalue())
            self.assertNotIn("private path", output.getvalue())
            self.assertEqual([r["status"] for r in summary.call_args.args[0]], ["passed", "failed", "passed"])
            receipts = [json.loads((path / "results.json").read_text()) for path in folders]
            self.assertEqual([r["passed"] for r in receipts], [True, False, True])
            self.assertEqual([r["exitCode"] for r in receipts], [0, 3758096385, 0])

    def test_isolate_switch_reports_every_success(self):
        cases = self.cases[:2]
        pins = {case.key: case.target["blueprintId"] for case in cases}
        with patch.object(builds.bindings, "prepare", return_value=pins), \
                patch.object(builds, "problems", return_value=[]), patch.object(builds, "restore"), \
                patch.object(builds, "resolve_editor"), patch.object(builds, "summarize"), \
                patch.object(builds, "export_group", return_value=(True, [])) as export, \
                patch.object(builds, "plan", return_value=cases), contextlib.redirect_stdout(io.StringIO()):
            self.assertEqual(builds.main(["--isolate", "--project", str(self.root)]), 0)
            self.assertEqual([call.args[3] for call in export.call_args_list], [[cases[0]], [cases[1]]])

    def test_import_requires_clean_exit_and_artifact_database_without_launching_sdk(self):
        def editor(exe, project, args, *, progress, background):
            self.assertTrue(background)
            self.assertEqual(args[:2], ["-quit", "-logFile"])
            self.assertEqual(len(args), 3)
            path = Path(args[-1])
            self.assertEqual(list(path.parent.glob("*.json")), [])
            path.write_text("Start importing Assets/private data\n"
                            "Asset Pipeline Refresh (id=example): Total: 9.825 seconds - Initiated by "
                            "InitialRefreshV2(ForceSynchronousImport) private data\n", encoding="utf-8")
            progress()
            return result

        with patch.object(builds, "problems", return_value=[]), patch.object(builds, "restore") as restore, \
                patch.object(builds, "resolve_editor"), patch.object(builds, "run_editor", side_effect=editor), \
                contextlib.redirect_stdout(io.StringIO()) as output, contextlib.redirect_stderr(io.StringIO()):
            db = self.root / "Library/ArtifactDB"
            for result, has_db, expected in [(0, False, 1), (1, True, 1), (0, True, 0)]:
                if has_db:
                    db.parent.mkdir(exist_ok=True)
                    db.touch()
                self.assertEqual(builds.run(self.root, self.cases, None, None, background=True,
                                            import_only=True), expected)
            self.assertEqual(restore.call_count, 3)
            self.assertEqual(output.getvalue().count("initial asset refresh: 9.8 s"), 3)
            self.assertEqual(output.getvalue().count("imports started: 1"), 3)
            self.assertNotIn("private data", output.getvalue())
            self.assertNotIn("AVATAR_BUILD_TEST_PASS", output.getvalue())

    def test_fresh_sdk_restores_only_its_known_writes_even_after_a_failed_build(self):
        case = self.cases[-1]
        scene = self.root / builds.bindings.scene_path(case.target)
        settings = self.root / builds.GRAPHICS
        scene.parent.mkdir(parents=True)
        settings.parent.mkdir(parents=True)
        graphics = b"  - m_BuildTarget: iOSSupport\r\n    m_APIs: 10000000\r\n    m_Automatic: 1\r\n"
        original = (b"%YAML 1.1\n--- !u!114 &1\nMonoBehaviour:\n" + builds.CONSTRAINT +
                    b"\n  cachedExecutionGroupIndex: -1\n  latestValidExecutionGroupIndex: 0\n")
        settings.write_bytes(graphics)
        scene.write_bytes(original)
        with self.assertRaisesRegex(RuntimeError, "failed"), builds.preserve_test_inputs(self.root, [case]):
            settings.write_bytes(graphics.replace(b"Automatic: 1", b"Automatic: 0"))
            scene.write_bytes(original.replace(b"Index: -1", b"Index: 0"))
            raise RuntimeError("failed")
        self.assertEqual(scene.read_bytes(), original)
        self.assertEqual(settings.read_bytes(), graphics)
        self.assertEqual(builds.sdk_serialization(builds.GRAPHICS, graphics.replace(b"iOS", b"AppleTV")),
                         graphics.replace(b"iOS", b"AppleTV"))
        unrelated = original.replace(builds.CONSTRAINT, b"  m_Script: {fileID: 0}")
        self.assertEqual(builds.sdk_serialization("test.unity", unrelated), unrelated)

    def test_blend_shape_clamp_race_matches_only_the_single_editor_field(self):
        settings = self.root / builds.GRAPHICS
        settings.parent.mkdir(parents=True)
        ios = b"  - m_BuildTarget: iOSSupport\r\n    m_APIs: 10000000\r\n    m_Automatic: 1\r\n"
        field = b"  legacyClampBlendShapeWeights: "
        for bit in (b"0", b"1"):
            original = ios + field + bit + b"\r\n"
            for graphics in (ios, ios.replace(b"Automatic: 1", b"Automatic: 0")):
                changed = graphics + field + (b"1" if bit == b"0" else b"0") + b"\r\n"
                settings.write_bytes(original)
                with builds.preserve_test_inputs(self.root, []):
                    settings.write_bytes(changed)
                self.assertEqual(settings.read_bytes(), original)
                for edit in (changed + b"  user: changed\r\n", changed.replace(b"iOS", b"AppleTV"),
                             changed + field + bit + b"\r\n"):
                    self.assertFalse(builds.known_editor_write(builds.GRAPHICS, original, edit))
                self.assertFalse(builds.known_editor_write("Avatar.unity", original, changed))

    def test_isolate_stops_after_an_unrecognized_editor_edit(self):
        with patch.object(builds, "problems", return_value=[]), patch.object(builds, "restore"), \
                patch.object(builds, "resolve_editor"), patch.object(builds, "export_group",
                side_effect=builds.InputChanged("retained")) as export, self.assertRaises(builds.InputChanged):
            builds.run(self.root, self.cases[:2], None, None, isolate=True)
        self.assertEqual(export.call_count, 1)

    def test_build_rollback_never_replaces_real_scene_edits_or_uses_a_live_editor(self):
        case = self.cases[-1]
        scene = self.root / builds.bindings.scene_path(case.target)
        scene.parent.mkdir(parents=True)
        original = (b"%YAML 1.1\n--- !u!114 &2\n" + builds.CONSTRAINT +
                    b"\n  cachedExecutionGroupIndex: -1\n  latestValidExecutionGroupIndex: 0\n")
        for active, edit in [(False, b"  local: changed\n"), (True, b"")]:
            scene.write_bytes(original)
            changed = original.replace(b"Index: -1", b"Index: 0") + edit
            with patch.object(builds, "editor_open", return_value=active), \
                    self.assertRaisesRegex(ValueError, "preserved"), builds.preserve_test_inputs(self.root, [case]):
                scene.write_bytes(changed)
            self.assertEqual(scene.read_bytes(), changed)

    def test_editor_does_not_inherit_download_secrets(self):
        environment = {"MEGA_FOLDER_LINK": "secret", "BOOTH_WORKER_URL": "secret",
                       "CF_ACCESS_CLIENT_ID": "secret", "CF_ACCESS_CLIENT_SECRET": "secret",
                       "TRITURBO_VPM_HEADER": "private",
                       "TRITURBO_VPM_URL": "listing", "AVATAR_RELEASE_BINDINGS": "sensitive",
                       "AVATAR_OVERLAY_URI": "local", "AVATAR_COMPANION_URI": "private",
                       "UNITY_CACHE_KEY": "private", "PATH": "tools"}
        with patch("os.environ", environment), patch("subprocess.run") as launch:
            unity_editor.run_editor(self.root / "Unity.exe", self.root, [])
        self.assertEqual(launch.call_args.kwargs["env"], {"PATH": "tools"})

    def test_background_native_startup_crash_reopens_library_only_once(self):
        folder = self.root / "attempt"
        folder.mkdir()
        (self.root / "Library").mkdir()
        (self.root / "Library/ArtifactDB").touch()
        crash = builds.WINDOWS_ACCESS_VIOLATION
        for first, last in ((crash, 0), (crash, crash), (builds.UNITY_NATIVE_FAILURE, 0)):
            def editor(exe, project, args, *, progress, background):
                path = Path(args[-1])
                if path.name == "Editor.log":
                    path.write_text("Start importing Assets/private\n", encoding="utf-8")
                    return first
                self.assertEqual(path.name, "Editor-retry.log")
                path.write_text("Reloaded\n", encoding="utf-8")
                return last

            with patch.object(builds, "run_editor", side_effect=editor) as launch, \
                    contextlib.redirect_stdout(io.StringIO()) as output:
                code, log = builds.launch(None, self.root, folder, ["-quit"], True)
                self.assertEqual(code, last)
                self.assertEqual(launch.call_count, 2)
                self.assertEqual(log.path.name, "Editor-retry.log")
                self.assertTrue((folder / "Editor.log").exists())
                self.assertEqual(output.getvalue().count("Retrying once"), 1)
                self.assertNotIn("Assets/private", output.getvalue())

    def test_no_retry_without_evidence_or_after_sdk_started(self):
        crash = builds.WINDOWS_ACCESS_VIOLATION
        db = self.root / "Library/ArtifactDB"
        db.parent.mkdir()
        for marker, code, background, imported, locked in [
            ("", crash, True, True, False),
            ("loading", 1, True, True, False),
            ("loading", builds.UNITY_NATIVE_FAILURE, True, True, False),
            ("Start importing asset", builds.UNITY_NATIVE_FAILURE, True, True, False),
            ("loading", crash, False, True, False),
            ("loading", crash, True, False, False),
            ("loading", crash, True, True, True),
            ("error CS1061", crash, True, True, False),
            ("System out of memory", crash, True, True, False),
            ("DXGI_ERROR_DEVICE_REMOVED", crash, True, True, False),
            ("AVATAR_RELEASE_CLI_BEGIN Prepare", crash, True, True, False),
            ("AVATAR_BUILD_TEST_BEGIN Original", crash, True, True, False),
            ("AVATAR_BUILD_TEST_FAIL Original 100", crash, True, True, False),
        ]:
            if imported:
                db.touch()
            else:
                db.unlink(missing_ok=True)
            (self.root / "Editor.log").write_text(marker + "\n" if marker else "", encoding="utf-8")
            with patch.object(builds, "run_editor", return_value=code) as launch, \
                    patch.object(builds, "editor_open", return_value=locked), contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(builds.launch(None, self.root, self.root, [], background)[0], code)
                launch.assert_called_once()

    def test_cold_import_native_failure_requires_real_import_and_no_build_errors(self):
        db = self.root / "Library/ArtifactDB"
        db.parent.mkdir()
        db.touch()
        for marker in ("Starting up", "Start importing asset\nerror CS1061",
                       "Start importing asset\nDXGI_ERROR_DEVICE_REMOVED",
                       "Start importing asset\nAVATAR_BUILD_TEST_BEGIN Original"):
            (self.root / "Editor.log").write_text(marker + "\n", encoding="utf-8")
            with patch.object(builds, "run_editor", return_value=builds.UNITY_NATIVE_FAILURE) as launch, \
                    contextlib.redirect_stdout(io.StringIO()):
                code, _ = builds.launch(None, self.root, self.root, ["-quit"], True)
                self.assertEqual(code, builds.UNITY_NATIVE_FAILURE)
                launch.assert_called_once()

    def success(self, folder, case):
        state = folder / "state" / case.key / "state.json"
        state.parent.mkdir(parents=True)
        record = dict(key=case.key, blueprintId=case.target["blueprintId"], preparedForUpload=True)
        state.write_text(json.dumps({"targets": [record]}), encoding="utf-8")
        return (f"AVATAR_BUILD_TEST_BEGIN {case.key}\nAVATAR_BUILD_TEST_BYTES {case.key} 1234\n"
                f"AVATAR_BATCH {case.key} {case.key} PUBLISH_BUILD_VERIFIED\nAVATAR_BUILD_TEST_PASS {case.key} 67\n")

    def test_shader_errors_override_successful_sdk_receipts_without_leaking_log_content(self):
        case = self.cases[0]
        def editor(exe, project, args, *, progress, background):
            folder = Path(args[args.index("-avatarReleaseManifest") + 1])
            text = "Shader error in 'private material': CBUFFER_START\n"
            text += self.success(folder, case) + "AVATAR_RELEASE_CLI_COMPLETE Prepare\n"
            Path(args[-1]).write_text(text, encoding="utf-8")
            return 0
        with patch.object(builds, "run_editor", side_effect=editor), contextlib.redirect_stdout(io.StringIO()) as log, \
                contextlib.redirect_stderr(io.StringIO()):
            passed, rows = builds.export_group("Unity.exe", self.root, self.root, [case], True)
        self.assertFalse(passed)
        self.assertEqual(rows[0]["status"], "failed")
        self.assertIn("shader compiler error", log.getvalue())
        self.assertNotIn("private material", log.getvalue())

    def test_failed_and_missing_cases_do_not_hide_later_success(self):
        failed, success, missing = self.cases[:3]
        log = (f"AVATAR_BUILD_TEST_BEGIN {failed.key}\nAVATAR_BUILD_TEST_FAIL {failed.key} 230\n"
               + self.success(self.root, success))
        rows = builds.evidence(self.root, [failed, success, missing], log)
        self.assertEqual([r["status"] for r in rows], ["failed", "passed", "not run"])
        for marker in ("PUBLISH_BUILD_VERIFIED", "AVATAR_BUILD_TEST_BYTES", "AVATAR_BUILD_TEST_PASS"):
            rows = builds.evidence(self.root, [success], log.replace(marker, "LOCAL_VERIFIED"))
            self.assertEqual(rows[0]["status"], "failed")
        self.assertEqual(builds.evidence(self.root, [failed], "")[0]["status"], "not run")
