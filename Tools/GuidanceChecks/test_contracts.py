from collections import Counter
import contextlib
import io
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from uuid import UUID
from unittest.mock import patch

from Tools.GuidanceChecks import edit_mode as edit
from Tools.GuidanceChecks import repository as repo


BLUEPRINT = "avtr_" + str(UUID(int=11))
OTHER = "avtr_" + str(UUID(int=22))
PARAMS = "Assets/Params.asset"


def meta(digit: str) -> bytes:
    return f"fileFormatVersion: 2\nguid: {digit * 32}\n".encode()


def fixture() -> dict[str, bytes]:
    files = {
        repo.MANIFEST: json.dumps({"profile": "selestia", "targets": [
            {"key": "Original", "blueprintId": BLUEPRINT}
        ]}).encode(),
        repo.MAIN_SCENE: f"      propertyPath: blueprintId\n      value: {BLUEPRINT}\n".encode(),
        repo.ASSEMBLY: b'{"includePlatforms":["Editor"]}',
        "Assets/_Project.meta": meta("f"),
        repo.MAIN_SCENE + ".meta": meta("a"),
        "ProjectSettings/ProjectVersion.txt": b"m_EditorVersion: 6000.0.67f1",
        PARAMS: b"  m_Script: {" + repo.EXPRESSION_SCRIPT + b", type: 3}\n"
                b"  parameters:\n  - name: Hair\n    valueType: 0\n    saved: 1\n",
        PARAMS + ".meta": meta("b"),
    }

    folder = repo.SELESTIA_AVATARS + "/Original"
    menus = ["/Menus/" + name + ".asset" for name in ("Menu", "Parameters", "Animes", "Settings", "Avatar Extra")]
    refs = [repo.BASE_PREFAB, "Assets/_Project/Selestia/Outfit/Dress/Dress.prefab"] + [folder + m for m in menus]
    private = [folder + "/Authoring" + item for item in menus + ["/Base/Selestia Base.prefab", "/Outfit/Original.prefab"]]
    for path in refs + private:
        files[path] = b""
    scene = folder + "/Original.unity"
    files[scene] = f"  blueprintId: {BLUEPRINT}\n".encode()
    # Distinct deterministic GUIDs for the full set of input files and parent folders.
    assets = {Path(path) for path in files if path.startswith("Assets/") and not path.endswith(".meta")}
    for path in list(assets):
        assets.update(parent for parent in path.parents if len(parent.parts) > 1)
    for index, path in enumerate(sorted(assets), 1):
        files.setdefault(path.as_posix() + ".meta", f"fileFormatVersion: 2\nguid: {index:032d}\n".encode())
    for target, paths in ((scene, refs), (repo.MAIN_SCENE, private)):
        for path in paths:
            files[target] += b"  guid: " + repo.GUID.search(files[path + ".meta"])[1] + b"\n"
    return files


def tree(data: dict[str, bytes]) -> repo.Tree:
    return repo.Tree(set(data), data.__getitem__)


class Contracts(unittest.TestCase):
    def issues(self, changed, renamed=None):
        return "\n".join(repo.problems(tree(changed), tree(fixture()), set(changed), renamed or {}))

    def test_happy_path_and_saved_defaults(self):
        files = fixture()
        files[PARAMS] += b"    defaultValue: 0.5\n  - name: Transient\n    saved: 0\n"
        self.assertEqual(self.issues(files), "")

    def test_meta_pairs_format_and_duplicates(self):
        for update, expected in [
            ({"Assets/new.cs": b""}, "missing .meta"),
            ({"Assets/orphan.meta": meta("c")}, "missing asset or directory"),
            ({PARAMS + ".meta": meta("a")}, "GUID also used"),
            ({PARAMS + ".meta": b"guid: bad\n"}, "expected one Unity GUID"),
            ({PARAMS + ".meta": meta("b") * 2}, "expected one Unity GUID"),
            ({"Assets/new/sub.cs": b"", "Assets/new/sub.cs.meta": meta("c")}, "Assets/new: missing .meta"),
        ]:
            with self.subTest(expected=expected):
                self.assertIn(expected, self.issues(fixture() | update))

    def test_guid_survives_move(self):
        files = fixture()
        new = "Assets/Renamed.asset"
        files[new], files[new + ".meta"] = files.pop(PARAMS), files.pop(PARAMS + ".meta")
        rename = {new: PARAMS}
        self.assertEqual("", self.issues(files, rename))
        files[new + ".meta"] = meta("c")
        self.assertIn("existing Unity GUID changed", self.issues(files, rename))

    def test_generated_files(self):
        for path in ("UserSettings/secret.json", "library/aa", "sub/build.vrca",
                     "Selestia-nocturne-validation.txt", "flight-checks.txt", "x-face-upload.txt"):
            with self.subTest(path=path):
                self.assertIn("generated output", self.issues(fixture() | {path: b""}))

    def test_folder_meta_rename_needs_moved_contents(self):
        before = fixture() | {"Assets/Old.meta": meta("d"), "Assets/Old/a.asset": b"", "Assets/Old/a.asset.meta": meta("e")}
        after = fixture() | {"Assets/New.meta": meta("c"), "Assets/New/a.asset": b"", "Assets/New/a.asset.meta": meta("e")}

        def issues(renamed):
            return "\n".join(repo.problems(tree(after), tree(before), set(after), renamed))

        moved = {"Assets/New.meta": "Assets/Old.meta", "Assets/New/a.asset": "Assets/Old/a.asset",
                 "Assets/New/a.asset.meta": "Assets/Old/a.asset.meta"}
        self.assertIn("Assets/New: existing Unity GUID changed", issues(moved))
        self.assertNotIn("GUID changed", issues({"Assets/New.meta": "Assets/Old.meta"}))

    def test_rename_with_new_content_and_guid_is_another_asset(self):
        before = fixture() | {"Assets/Old.bytes": b"old", "Assets/Old.bytes.meta": meta("d")}
        after = fixture() | {"Assets/New.bytes": b"new", "Assets/New.bytes.meta": meta("c")}
        renamed = {"Assets/New.bytes": "Assets/Old.bytes", "Assets/New.bytes.meta": "Assets/Old.bytes.meta"}

        def issues():
            return "\n".join(repo.problems(tree(after), tree(before), set(after), renamed))

        self.assertNotIn("GUID changed", issues())
        after["Assets/New.bytes"] = b"old"
        self.assertIn("Assets/New.bytes: existing Unity GUID changed", issues())

    def test_own_content_stays_in_project_folder(self):
        for path in ("Assets/Editor/Selestia.cs", "Assets/Editor.meta", "Assets/SelestiaPrivate.unity",
                     "Assets/SelestiaVariants/Chromium/Chromium.unity", "Assets/ShinanoDanzai.meta"):
            with self.subTest(path=path):
                self.assertIn("own content outside Assets/_Project", self.issues(fixture() | {path: b""}))
        for path in ("Assets/SELESTIA/Editor/x.cs", "Assets/SelestiaCustomizer/x.asset", "Assets/EditorTools/x.cs"):
            with self.subTest(path=path):
                self.assertNotIn("own content outside", self.issues(fixture() | {path: b""}))

    def test_composition_requires_own_scene_and_prefabs(self):
        scene = repo.SELESTIA_AVATARS + "/Original/Original.unity"
        for path, expected in [
            (scene, "missing maintained avatar scene"),
            (repo.BASE_PREFAB, "missing tracked dependency"),
            (repo.SELESTIA_AVATARS + "/Original/Menus/Menu.asset", "missing tracked dependency"),
            (repo.SELESTIA_AVATARS + "/Original/Authoring/Menus/Settings.asset", "missing tracked dependency"),
            (repo.SELESTIA_AVATARS + "/Original/Authoring/Outfit/Original.prefab", "missing tracked dependency"),
            ("Assets/_Project/Selestia/Outfit/Dress/Dress.prefab", "no reference to a tracked"),
        ]:
            with self.subTest(path=path):
                files = fixture()
                del files[path], files[path + ".meta"]
                self.assertIn(expected, self.issues(files))
        files = fixture()
        files[scene] = files[scene].replace(BLUEPRINT.encode(), OTHER.encode())
        self.assertIn("expected exactly the Original blueprint", self.issues(files))

    def test_assembly_scope_and_legacy_layout(self):
        self.assertIn("Editor-only", self.issues(fixture() | {repo.ASSEMBLY: b'{"includePlatforms":[]}'}))
        for path in ("Editor/SelestiaTest.cs", "Avatars/Selestia/Example.unity", "Avatars.meta",
                     "SelestiaCustom/Example.asset", "Shinano/Custom/Example.asset"):
            self.assertIn("obsolete project layout", self.issues(fixture() | {"Assets/_Project/" + path: b""}))

    def test_scenes_belong_to_each_models_avatar_folder(self):
        for location, allowed in [
            ("Selestia/Avatar/Original/Authoring", True), ("Shinano/Avatar/Danzai", True),
            ("NewModel/Avatar/Example", True), ("NewModel/Outfit/Example", False),
            ("Selestia/Avatar/Original/Authoring/Outfit", False), ("Shinano/Base", False),
            ("Common/Avatar", False), ("Tools/Avatar", False), ("Selestia", False),
        ]:
            with self.subTest(location=location):
                path = f"Assets/_Project/{location}/Example.unity"
                issues = self.issues(fixture() | {path: b""})
                self.assertEqual(allowed, "keep avatar scenes" not in issues)

    def test_validation_folders_are_peers_of_avatar(self):
        for location, allowed in [
            ("Selestia/Validation/FaceTracking", True), ("Shinano/Validation/Avatar", True),
            ("Tools/Validation", True), ("Shinano/Avatar/Release", True),
            ("Selestia/Avatar/Validation", False), ("Shinano/Avatar/Danzai/Validation", False),
            ("Selestia/FaceTracking/Validation", False),
        ]:
            with self.subTest(location=location):
                path = f"Assets/_Project/{location}/Example.cs"
                issues = self.issues(fixture() | {path: b""})
                self.assertEqual(allowed, "keep independent checks" not in issues)

    def test_no_vpm_package_is_tracked(self):
        for path, expected in [("Packages/com.vrchat.base/Runtime/x.cs", True),
                               ("Packages/nadena.dev.ndmf/package.json", True),
                               ("Packages/com.vrchat.core.vpm-resolver/package.json", True),
                               ("Packages/com.zhuozhi.ma2bt-pro/Runtime/x.cs.meta", True),
                               ("Packages/vpm-manifest.json", False), ("Packages/.gitignore", False)]:
            with self.subTest(path=path):
                found = "restored VPM package" in self.issues(fixture() | {path: b""})
                self.assertEqual(expected, found)

    def test_scene_blueprints_include_both_unity_forms(self):
        files = fixture()
        files[repo.MAIN_SCENE] = files[repo.MAIN_SCENE].replace(
            f"      propertyPath: blueprintId\n      value: {BLUEPRINT}\n".encode(), f"  blueprintId: {BLUEPRINT}\r\n".encode())
        self.assertEqual("", self.issues(files))
        files[repo.MAIN_SCENE] = f"  blueprintId: {OTHER}\r\n".encode()
        self.assertIn("scene blueprint removed or replaced", self.issues(files))

    def test_manifest_continuity_and_malformed_targets(self):
        files = fixture()
        manifest = json.loads(files[repo.MANIFEST])
        manifest["targets"][0]["blueprintId"] = OTHER
        files[repo.MANIFEST] = json.dumps(manifest).encode()
        self.assertIn("existing Original blueprint changed", self.issues(files))
        manifest["targets"] *= 2
        files[repo.MANIFEST] = json.dumps(manifest).encode()
        self.assertIn("duplicate target", self.issues(files))

    def test_renamed_disabled_or_retyped_saved_parameter(self):
        for start, end in [(b"Hair", b"Hat"), (b"saved: 1", b"saved: 0"),
                           (b"valueType: 0", b"valueType: 2")]:
            files = fixture()
            files[PARAMS] = files[PARAMS].replace(start, end)
            with self.subTest(end=end):
                self.assertIn("saved parameter 'Hair'", self.issues(files))

    def test_saved_parameter_width_and_sync(self):
        before = fixture()
        before[PARAMS] += b"    bitWidth: 5\n    networkSynced: 1\n"
        for field in (b"bitWidth: 5", b"networkSynced: 1"):
            after = before | {PARAMS: before[PARAMS].replace(field, field[:-1] + b"0")}
            self.assertIn("saved parameter 'Hair'", "\n".join(repo.problems(tree(after), tree(before), {PARAMS}, {})))

    def test_rewritten_scene_move_preserves_both_ma_declarations_and_blueprints(self):
        old, new = "Assets/_Project/Avatars/Selestia/Old.unity", repo.SELESTIA_AVATARS + "/New.unity"
        state = (b"--- !u!114\n  m_Script: {" + repo.MA_PARAMETERS_SCRIPT + b", type: 3}\n  parameters:\n"
                 b"  - nameOrPrefix: Hair\n    syncType: 1\n    bitWidth: 5\n    localOnly: 0\n    saved: 1\n")
        scene = f"  blueprintId: {BLUEPRINT}\n".encode() + state * 2
        before = fixture() | {old: scene, old + ".meta": meta("c")}

        def issues(contents):
            after = fixture() | {new: contents, new + ".meta": meta("c")}
            return "\n".join(repo.problems(tree(after), tree(before), {new}, {new + ".meta": old + ".meta"}))

        self.assertEqual("", issues(scene))
        self.assertIn("saved parameter 'Hair'", issues(scene.removesuffix(state)))
        self.assertIn("saved parameter 'Hair'", issues(scene.replace(b"bitWidth: 5", b"bitWidth: 4", 1)))
        self.assertIn("existing scene blueprint", issues(state * 2))

    def test_saved_menu_value_mapping_ignores_label_only_renames(self):
        path = "Assets/_Project/Hair.prefab"
        declarations = (b"--- !u!114\n  m_Script: {" + repo.MA_PARAMETERS_SCRIPT + b", type: 3}\n"
                        b"  parameters:\n  - nameOrPrefix: Hair\n    syncType: 1\n    saved: 1\n")
        def choice(name, number):
            return (b"--- !u!114\n  m_Script: {" + repo.MA_MENU_ITEM_SCRIPT + b", type: 3}\n  Control:\n"
                    b"    name: " + name + b"\n    parameter:\n      name: Hair\n    value: " + number + b"\n")
        before = fixture() | {path: declarations + choice(b"Blue", b"0") + choice(b"Red", b"1"),
                              path + ".meta": meta("c")}

        def issues(a, b):
            after = before | {path: (declarations + a + b).replace(b"\n", b"\r\n")}
            return "\n".join(repo.problems(tree(after), tree(before), {path}, {}))

        self.assertEqual("", issues(choice(b"Red", b"1"), choice(b"Sky", b"0")))
        self.assertIn("saved choice 'Hair'", issues(choice(b"Red", b"0"), choice(b"Blue", b"1")))
        self.assertIn("saved choice 'Hair'", issues(choice(b"Blue", b"0"), b""))

    def test_sdk_choices_follow_saved_parameters_across_pages(self):
        parameters = "Assets/_Project/Parameters.asset"
        first, second = "Assets/_Project/Colours.asset", "Assets/_Project/More.asset"
        header = b"  m_Script: {" + repo.SDK_MENU_SCRIPT + b", type: 3}\n  controls:\n"
        red = b"  - name: Red\n    parameter:\n      name: Hair\n    value: 0\n"
        blue = b"  - name: Blue\n    parameter:\n      name: Hair\n    value: 1\n"
        transient = b"  - name: Open\n    parameter:\n      name: Request\n    value: 2\n"
        before = fixture() | {parameters: fixture()[PARAMS], parameters + ".meta": meta("c"),
                              first: header + red + transient, first + ".meta": meta("d"),
                              second: header + blue, second + ".meta": meta("e")}

        def issues(*controls):
            after = before | {first: header, second: (header + b"".join(controls)).replace(b"\n", b"\r\n")}
            return "\n".join(repo.problems(tree(after), tree(before), {first, second}, {}))

        self.assertEqual("", issues(blue, red))
        self.assertEqual("", issues(red, blue.replace(b"Blue", b"Sky")))
        self.assertIn("saved choice 'Hair'", issues(blue))
        self.assertIn("saved choice 'Hair'", issues(red.replace(b"0", b"1"), blue.replace(b"1", b"0")))

    def test_renamed_choices_cannot_reuse_a_surviving_value(self):
        original = Counter({(b"Hair", b"Red", b"1"): 1, (b"Hair", b"Scarlet", b"1"): 1})
        remaining = Counter({(b"Hair", b"Red", b"1"): 1})
        self.assertEqual(1, len(repo.missing_choices(original, remaining)))

    def test_one_of_two_identical_controls_can_be_renamed_but_not_reassigned(self):
        original = Counter({(b"Hair", b"Red", b"1"): 2, (b"Hair", b"Blue", b"2"): 1})
        renamed = Counter({(b"Hair", b"Red", b"1"): 1, (b"Hair", b"Scarlet", b"1"): 1, (b"Hair", b"Blue", b"2"): 1})
        self.assertEqual([], repo.missing_choices(original, renamed))
        renamed[(b"Hair", b"Blue", b"2")] = 0
        renamed[(b"Hair", b"Red", b"2")] = 1
        self.assertEqual(1, len(repo.missing_choices(original, renamed)))

    def test_scenes_are_not_outfit_assets(self):
        misplaced = "Assets/_Project/Shinano/Outfit/Danzai/Example.unity"
        self.assertIn("keep avatar scenes", self.issues(fixture() | {misplaced: b""}))


class EditMode(unittest.TestCase):
    def test_restored_project_without_git_runs_pinned_editor_and_requires_fresh_report(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            checker = project / "Tools/GuidanceChecks/edit_mode.py"
            report = project / edit.CHECKS["face"].report
            report.write_text("old report")
            def validate(editor, root, args):
                self.assertEqual(root, project)
                self.assertIn(edit.CHECKS["face"].method, args)
                report.write_text("PASS a fresh check\n" + edit.CHECKS["face"].success + "\n")
                return 0
            with (patch.object(edit, "__file__", str(checker)), patch("sys.argv", ["edit_mode", "face"]),
                  patch.object(edit, "check_hydration") as hydration, patch.object(edit.subprocess, "run") as git,
                  patch.object(edit, "check_packages") as packages,
                  patch.object(edit, "resolve_editor", return_value=project / "Unity") as pin,
                  patch.object(edit, "run_editor", side_effect=validate)):
                self.assertEqual(0, edit.main())
                hydration.assert_not_called()
                packages.assert_not_called()
                git.assert_not_called()
                pin.assert_called_once_with(project, None)

    def test_unrestored_packages_stop_before_the_editor_starts(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            (project / ".git").mkdir()
            checker = project / "Tools/GuidanceChecks/edit_mode.py"
            stderr = io.StringIO()
            with (patch.object(edit, "__file__", str(checker)), patch("sys.argv", ["edit_mode", "face"]),
                  patch.object(edit, "check_hydration") as hydration,
                  patch.object(edit, "package_problems", return_value=["batch-copyright-input.patch: not applied"]),
                  patch.object(edit.subprocess, "run") as run, patch.object(edit, "resolve_editor") as pin,
                  contextlib.redirect_stderr(stderr)):
                self.assertEqual(1, edit.main())
            hydration.assert_called_once_with(project)
            run.assert_not_called()
            pin.assert_not_called()
            self.assertIn("python -m Tools.VpmPackages.restore", stderr.getvalue())

    def test_open_editor_waits_across_reload(self):
        project = Path.cwd().resolve()
        ready = {"projectPath": str(project), "unityVersion": "expected", "role": "main",
                 "playMode": "stopped", "status": "ready", "compiling": False, "domainReloadInProgress": False}
        compile_ok = {"status": "completed", "failed": False, "compilationFailed": False, "errors": []}
        results = [ready, {"status": "compiling"}, subprocess.CalledProcessError(1, "reloading"),
                   compile_ok, ready | {"domainReloadInProgress": True}, compile_ok, ready]
        with (patch.object(edit, "command", side_effect=results) as cmd,
              patch.object(edit, "project_version", return_value="expected"), patch.object(edit.time, "sleep")):
            edit.refresh_open(project)
        self.assertEqual([call.args[1] for call in cmd.call_args_list],
                         ["editor status", "script recompile", "script recompile_status",
                          "script recompile_status", "editor status", "script recompile_status", "editor status"])

    def test_open_editor_refuses_wrong_target_compile_failure_and_stale_reports(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp).resolve()
            ready = {"projectPath": str(project), "unityVersion": "expected", "playMode": "stopped", "role": "main"}
            for invalid in [{"unityVersion": "other"}, {"role": "player"}, {"playMode": "playing"},
                            {"projectPath": str(project.parent)}]:
                with self.subTest(invalid=invalid), patch.object(edit, "command", return_value=ready | invalid) as cmd:
                    with patch.object(edit, "project_version", return_value="expected"), self.assertRaises(ValueError):
                        edit.refresh_open(project)
                    self.assertEqual(1, cmd.call_count)
            with (patch.object(edit, "command", side_effect=[ready, {}, {"failed": True, "errors": ["CS0001"]}, ready]),
                  patch.object(edit, "project_version", return_value="expected"), self.assertRaisesRegex(ValueError, "CS0001")):
                edit.refresh_open(project)
            check = edit.CHECKS["face"]
            (project / check.report).write_text(check.success)
            with patch.object(edit, "command", return_value={}) as cmd, self.assertRaisesRegex(ValueError, "no fresh"):
                edit.run_check(project, None, "face")
            cmd.assert_called_once_with(project, "editor invoke_menu", "--path", check.menu, timeout=300)

    def test_nade_allows_time_for_serial_builds_in_the_open_editor(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp)
            check = edit.CHECKS["nade"]
            with patch.object(edit.subprocess, "run", return_value=subprocess.CompletedProcess([], 0, "{}")) as run:
                with self.assertRaisesRegex(ValueError, "no fresh"):
                    edit.run_check(project, None, "nade")
            args = run.call_args.args[0]
            timeout = int(args[args.index("--timeout") + 1])
            self.assertGreater(timeout, edit.CHECKS["face"].timeout)
            self.assertGreater(run.call_args.kwargs["timeout"], timeout)
            self.assertEqual(check.menu, args[-1])

    def test_stale_missing_failed_and_successful_reports(self):
        for outcome in ("stale", "missing", "failed marker", "contradiction", "editor failure", "success"):
            with self.subTest(outcome=outcome), tempfile.TemporaryDirectory() as tmp:
                project = Path(tmp)
                check = edit.CHECKS["face"]
                path = project / check.report
                if outcome != "missing":
                    path.write_text(check.success + "\n")

                def invoke(editor, root, args):
                    self.assertIn(check.method, args)
                    if outcome == "success":
                        path.write_text("PASS one check\n" + check.success + "\n")
                    if outcome == "failed marker":
                        path.write_text("SELESTIA_FACE_VALIDATION_FAIL\n")
                    if outcome == "contradiction":
                        path.write_text("FAIL one check\n" + check.success + "\n")
                    return int(outcome == "editor failure")

                with patch.object(edit, "run_editor", side_effect=invoke):
                    if outcome == "success":
                        edit.run_check(project, project / "Unity", "face")
                    else:
                        with self.assertRaises(ValueError):
                            edit.run_check(project, project / "Unity", "face")

    def test_lfs_pointer_is_detected_with_git_attributes(self):
        with tempfile.TemporaryDirectory() as tmp:
            project = Path(tmp)
            subprocess.run(["git", "init", "-q"], cwd=project, check=True)
            path = project / "space in name.fbx"
            path.write_bytes(b"version https://git-lfs.github.com/spec/v1\n")
            # Stage the path first, before assigning its filter.
            subprocess.run(["git", "add", "--", path.name], cwd=project, check=True)
            (project / ".gitattributes").write_text("*.fbx filter=lfs\n")
            with self.assertRaisesRegex(ValueError, "git lfs pull"):
                edit.check_hydration(project)
            path.write_bytes(b"hydrated binary")
            edit.check_hydration(project)


class CSharpStyle(unittest.TestCase):
    def test_manifest_matches_maintained_variants_and_allows_deliberate_retirement(self):
        with tempfile.TemporaryDirectory() as tmp:
            catalog, manifest = Path(tmp) / "Variants.cs", Path(tmp) / "selestia.json"
            def set_keys(names):
                items = ",".join('{ "' + key + '", "Display name" }' for key in names)
                catalog.write_text("class SelestiaOutfitVariants { static Dictionary<string,string> Names = new() { "
                                   + items + " }; }")
            manifest.write_text(json.dumps({"targets": [{"key": "Original"}]}))
            project = Path(__file__).parent / "CSharpStyle/CSharpStyle.csproj"
            cmd = ["dotnet", "run", "--project", str(project), "--no-launch-profile", "--", str(catalog), str(manifest)]
            set_keys(["Original", "Dress"])
            proc = subprocess.run(cmd, text=True, input="[]", capture_output=True)
            self.assertEqual(1, proc.returncode, proc.stderr + proc.stdout)
            self.assertIn("missing maintained variant Dress", proc.stderr)
            set_keys(["Original"])
            proc = subprocess.run(cmd, text=True, input="[]", capture_output=True)
            self.assertEqual(0, proc.returncode, proc.stderr + proc.stdout)

    def test_avatar_dependencies_resolve_types_and_ignore_paths_and_comments(self):
        with tempfile.TemporaryDirectory() as directory:
            editor = Path(directory)
            for folder in ("Common/Avatar", "Selestia/Avatar/Release", "Selestia/Outfit", "Selestia/Base", "Selestia/Hair",
                           "Selestia/Validation/Hair", "Shinano/Avatar", "Shinano/Outfit", "Shinano/Validation/Avatar",
                           "Tools/Validation", "Tools/AvatarRelease"):
                (editor / folder).mkdir(parents=True)
            catalog, manifest = editor / "Selestia/Avatar/SelestiaOutfitVariants.cs", editor / "selestia.json"
            catalog.write_text("class SelestiaOutfitVariants { static Dictionary<string,string> Names = new() { }; }")
            manifest.write_text('{"targets":[]}')
            (editor / "Common/Avatar/AvatarDefinition.cs").write_text("class AvatarDefinition {}")
            (editor / "Selestia/Avatar/SelestiaAvatars.cs").write_text(
                "class SelestiaAvatars : AvatarDefinition { Shirt fit; Hair hair; Release release; }")
            (editor / "Selestia/Base/Body.cs").write_text("class Body {}")
            (editor / "Selestia/Hair/Hair.cs").write_text("class Hair { Body body; }")
            (editor / "Selestia/Outfit/Shirt.cs").write_text("class Shirt { Body body; }")
            (editor / "Shinano/Avatar/Look.cs").write_text("class Look : AvatarDefinition { Dress fit; }")
            (editor / "Shinano/Outfit/Dress.cs").write_text("class Dress {}")
            (editor / "Tools/AvatarRelease/Release.cs").write_text("class Release {}")
            (editor / "Selestia/Avatar/Release/Audit.cs").write_text("partial class Audit { Shirt fit; }")
            (editor / "Selestia/Validation/Hair/Style.cs").write_text(
                "partial class Style { SelestiaAvatars avatar; Hair hair; Audit audit; Release release; }")
            (editor / "Selestia/Validation/Extra.cs").write_text("partial class Style { AvatarDefinition shared; }")
            (editor / "Shinano/Validation/Avatar/Detail.cs").write_text("class Detail { Look copy; Dress outfit; }")
            (editor / "Tools/Validation/Checks.cs").write_text("class Checks { SelestiaAvatars a; Look b; Style c; Detail d; }")
            common = editor / "Common/Shared.cs"
            common.write_text('class ProjectPaths { public const string SelestiaAvatars = "ShinanoBase"; } '
                              'class Shared { string path = ProjectPaths.SelestiaAvatars; } // Dress')
            project = Path(__file__).parent / "CSharpStyle/CSharpStyle.csproj"
            cmd = ["dotnet", "run", "--project", str(project), "--no-launch-profile", "--",
                   str(catalog), str(manifest), str(editor)]
            proc = subprocess.run(cmd, text=True, input="[]", capture_output=True)
            self.assertEqual(0, proc.returncode, proc.stdout + proc.stderr)
            (editor / "Shinano/Base.cs").write_text("class ShinanoBase { Dress dress; SelestiaOutfitVariants other; }")
            (editor / "Selestia/Outfit/Shirt.cs").write_text("class Shirt { SelestiaAvatars release; ShinanoBase body; }")
            (editor / "Selestia/Base/Body.cs").write_text("class Body { Shirt fitted; Hair hair; }")
            (editor / "Selestia/Avatar/Foreign.cs").write_text("class Foreign { Look other; }")
            (editor / "Selestia/Avatar/Release/Forbidden.cs").write_text("class Forbidden { Style tests; }")
            (editor / "Selestia/Validation/Leaked.cs").write_text("partial class Audit { }")
            (editor / "Shinano/Validation/Avatar/Foreign.cs").write_text("class Other { Style tests; SelestiaAvatars a; }")
            (editor / "Shinano/Avatar/Look.cs").write_text("class Look { Detail tests; Checks cross; }")
            common.write_text("class Shared { ShinanoBase body; Release release; }")
            (editor / "Shinano/Outfit/Dress.cs").write_text("class Dress { Look look; }")
            proc = subprocess.run(cmd, text=True, input="[]", capture_output=True)
            self.assertEqual(1, proc.returncode, proc.stdout + proc.stderr)
            self.assertIn("partial type Audit spans different project layers", proc.stderr)
            for source, dependency in [
                ("Common/Shared", "ShinanoBase"), ("Common/Shared", "Release"),
                ("Shinano/Base", "Dress"), ("Shinano/Base", "SelestiaOutfitVariants"),
                ("Shinano/Outfit/Dress", "Look"), ("Selestia/Avatar/Foreign", "Look"),
                ("Selestia/Outfit/Shirt", "SelestiaAvatars"), ("Selestia/Outfit/Shirt", "ShinanoBase"),
                ("Selestia/Base/Body", "Shirt"), ("Selestia/Base/Body", "Hair"),
                ("Selestia/Avatar/Release/Forbidden", "Style"), ("Shinano/Avatar/Look", "Detail"),
                ("Shinano/Avatar/Look", "Checks"), ("Shinano/Validation/Avatar/Foreign", "Style"),
                ("Shinano/Validation/Avatar/Foreign", "SelestiaAvatars"),
            ]:
                self.assertIn(f"{source}.cs:1: invalid avatar dependency on {dependency} in ", proc.stderr)

    def test_roslyn_detects_new_violations_ignores_comments_and_existing_issues(self):
        source = 'class SelestiaExample\n{\n    // 0xFF\n    void Good(int value)\n    {\n        int local = 2;\n    }\n}\n'
        bad = 'class selestiaExample { void bad(int Bad) { int BadLocal = 0xff + 2; } }'
        project = Path(__file__).parent / "CSharpStyle/CSharpStyle.csproj"
        cmd = ["dotnet", "run", "--project", str(project), "--no-launch-profile"]
        def run(before, after):
            data = [{"Path": "Assets/_Project/Selestia/SelestiaExample.cs", "Before": before, "After": after}]
            return subprocess.run(cmd, input=json.dumps(data), text=True, capture_output=True)
        for before, after in [("", source), (bad, bad)]:
            proc = run(before, after)
            self.assertEqual(0, proc.returncode, proc.stdout + proc.stderr)
        proc = run(source, bad)
        self.assertEqual(1, proc.returncode, proc.stdout + proc.stderr)
        for expected in ("PascalCase for bad", "camelCase for BadLocal", "camelCase for Bad",
                         "opening brace", "numeric base", "Selestia prefix"):
            self.assertIn(expected, proc.stderr)


if __name__ == "__main__":
    unittest.main()
