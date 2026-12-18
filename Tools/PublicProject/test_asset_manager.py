"""Offline tests for the private input path. No Unity login, cloud writes or private data."""

import contextlib
import io
import os
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import Mock, patch
import zipfile

from Tools.PublicProject import asset_manager as manager, input_store as store, verify
from Tools.UnityPackages import overlay


class PacketTests(unittest.TestCase):
    def test_unchanged_groups_are_reused_and_rotation_reencrypts_all(self):
        scene = "Tools/AvatarRelease/Scenes/Model.unity"
        mesh = sorted(overlay.MESHES)[0]
        files = {name: "1" * 64 for name in [scene, mesh, mesh + ".meta", scene.replace("Model", "Extra")]}
        first = store.group_files(files, "recipient")
        edited = store.group_files({**files, scene: "2" * 64}, "recipient")
        self.assertEqual(3, len(first))
        self.assertEqual(2, len(first.keys() & edited.keys()))
        self.assertNotEqual(store.revision(first), store.revision(edited))
        self.assertEqual(store.revision(first), store.revision(dict(reversed(list(first.items())))))
        self.assertFalse(first.keys() & store.group_files(files, "other").keys())
        for name in first:
            self.assertRegex(name, r"^[a-f0-9]{64}\.age$")

    def test_only_extract_verified_bytes_without_overwriting(self):
        with tempfile.TemporaryDirectory() as td:
            root = Path(td)
            source = root / "input"
            source.mkdir()
            name = "model.unity"
            (source / name).write_bytes(b"example")
            group = {name: verify.digest(b"example")}
            raw = store.archive(source, group)
            for incorrect in [{}, {name: "0" * 64}, {**group, "other": "1" * 64}]:
                with self.assertRaises(ValueError):
                    store.extract(raw, root, incorrect)
            self.assertFalse((root / name).exists())
            store.extract(raw, root, group)
            self.assertEqual(b"example", (root / name).read_bytes())
            with self.assertRaises(FileExistsError):
                store.extract(raw, root, group)
            (source / name).write_bytes(b"edited")
            with self.assertRaises(ValueError):
                store.archive(source, group)

    def test_never_extract_unknown_members_even_with_valid_input(self):
        data = io.BytesIO()
        with zipfile.ZipFile(data, "w") as archive:
            archive.writestr("expected", b"valid")
            archive.writestr("../outside", b"other")
        with tempfile.TemporaryDirectory() as td, self.assertRaises(ValueError):
            store.extract(data.getvalue(), Path(td), {"expected": verify.digest(b"valid")})

    def test_age_receives_an_identity_only_on_stdin(self):
        with patch.dict(os.environ, {key: "hidden" for key in manager.PRIVATE}), \
                patch.object(store.subprocess, "run", return_value=SimpleNamespace(
                    returncode=0, stdout=b"recipient\n")) as command:
            self.assertEqual("recipient", store.recipient_for(Path("age-keygen.exe"), "fixture"))
        self.assertEqual(b"fixture\n", command.call_args.kwargs["input"])
        self.assertNotIn("fixture", str(command.call_args.args))
        self.assertFalse(set(manager.PRIVATE) & command.call_args.kwargs["env"].keys())

    def test_public_scan_rejects_private_age_and_service_keys(self):
        for sample in (b"AGE-SECRET-" + b"KEY-1" + b"X" * 50, b"UAM_KEY_" + b"SECRET=" + b"x" * 30):
            with self.assertRaises(ValueError):
                verify.check_file("README.md", sample)


class ManagerTests(unittest.TestCase):
    def test_use_only_an_exact_unique_frozen_version(self):
        good = SimpleNamespace(is_frozen=True, changelog="right")
        wrong = SimpleNamespace(is_frozen=True, changelog="old")
        draft = SimpleNamespace(is_frozen=False, changelog="right")
        self.assertIs(good, manager.frozen_version([wrong, draft, good], "right"))
        self.assertIsNone(manager.frozen_version([wrong, draft], "right"))
        with self.assertRaises(ValueError):
            manager.frozen_version([good, good], "right")

    def test_consumer_can_read_the_matching_frozen_asset_without_version_history(self):
        cloud = Mock()
        asset = SimpleNamespace(name=manager.ASSET, id="entry", changelog="pin", is_frozen=True)
        cloud.assets.get_asset_list.return_value = [asset]
        self.assertEqual([asset], manager.versions(cloud, ("org", "project"), "pin"))
        cloud.assets.search_versions_in_asset.assert_not_called()

    def test_do_not_modify_unrelated_drafts_or_reuse_a_frozen_version_for_upload(self):
        cloud = Mock()
        current = SimpleNamespace(id="entry", is_frozen=True, version="one", frozen_sequence_number=1)
        draft = SimpleNamespace(is_frozen=False, description="other")
        with self.assertRaises(ValueError):
            manager.select_draft(cloud, ("org", "project"), [current, draft], "right")
        cloud.assets.create_unfrozen_asset_version.return_value = current
        with self.assertRaises(ValueError):
            manager.select_draft(cloud, ("org", "project"), [current], "right")
        cloud.assets.update_asset.assert_not_called()
        cloud.assets.remove_file.assert_not_called()

    def test_refuse_extra_files_and_oversized_ciphertext(self):
        cloud = Mock()
        name = "0" * 64 + ".age"
        for path, size in [("asset.png", 1), ("../" + name, 1), (name, 0), (name, store.MAX_BYTES + 1)]:
            cloud.assets.get_file_list.return_value = [SimpleNamespace(path=path, size_by_bytes=size)]
            with self.assertRaises(ValueError):
                manager.contents(cloud, ("project",))
        cloud.assets.download_file.assert_not_called()

    def test_restore_is_read_only_and_pinned(self):
        files = {"asset": "0" * 64}
        groups = store.group_files(files, "recipient")
        cloud = Mock()
        match = SimpleNamespace(is_frozen=True, changelog=store.revision(groups))
        variables = {key: "fixture" for key in manager.PRIVATE}
        variables["UAM_PROJECT"] = "1/" + "-".join("a" * i for i in (8, 4, 4, 4, 12))
        with tempfile.TemporaryDirectory() as td, patch.dict(os.environ, variables), \
                patch.object(store, "recipient_for", return_value="recipient"), \
                patch.object(store, "inventory", return_value=({}, [], files)), \
                patch.object(manager, "session", return_value=contextlib.nullcontext(cloud)), \
                patch.object(manager, "versions", return_value=[match]), \
                patch.object(manager, "dataset", return_value=("source",)), \
                patch.object(manager, "contents", return_value=set(groups)), \
                patch.object(manager, "download", return_value=Path("packet")) as download, \
                patch.object(store, "decrypt", return_value=b"raw"), patch.object(store, "extract") as extract, \
                patch.object(store, "rebuild") as rebuild:
            manager.restore(Path(td), Path(td))
            self.assertFalse(os.environ.keys() & set(manager.PRIVATE))
            self.assertEqual(next(iter(groups)), download.call_args.args[2])
            self.assertEqual(files, extract.call_args.args[2])
            rebuild.assert_called_once()
            self.assertFalse(cloud.assets.method_calls)

    def test_disable_fallback_and_prevent_secret_disclosure(self):
        with patch.dict(os.environ, {}, clear=True), patch.object(manager, "session") as login:
            with self.assertRaises(ValueError):
                manager.restore(Path("."), Path("."))
            login.assert_not_called()
        error = io.StringIO()
        with patch.object(manager.uam_tools, "tools", side_effect=RuntimeError("sensitive-url")), \
                contextlib.redirect_stderr(error):
            self.assertEqual(1, manager.main(["--restore"]))
        self.assertNotIn("sensitive-url", error.getvalue())


if __name__ == "__main__":
    unittest.main()
