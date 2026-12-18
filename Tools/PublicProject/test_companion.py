import hashlib
import io
import json
from pathlib import Path
import tarfile
import tempfile
import unittest
from unittest.mock import patch

from Tools.PublicProject import companion as c


def digest(data):
    return hashlib.sha256(data).hexdigest()


class CompanionTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.source = self.root / "licensed"
        self.source.mkdir()
        self.tar = self.root / c.LOCAL
        self.tar.parent.mkdir()
        (self.root / "Packages").mkdir()
        self.files = {"Assets/_Project/Module/Menu.asset": b"menu fixture",
                      "Tools/AvatarRelease/Scenes/Selestia/Avatar/Test.unity": b"neutral fixture"}
        self.bundle(list(self.files.items()))
        env = patch("os.environ", {"AVATAR_COMPANION_URI": ""})
        env.start()
        self.addCleanup(env.stop)

    def bundle(self, members):
        with tarfile.open(self.tar, "w") as tar:
            for name, data in members:
                info = tarfile.TarInfo(name)
                if data is None:
                    info.type = tarfile.SYMTYPE
                    info.linkname = "other"
                    tar.addfile(info)
                else:
                    info.size = len(data)
                    tar.addfile(info, io.BytesIO(data))
        self.pin = dict(version=1, size=self.tar.stat().st_size, sha256=c.sha256(self.tar),
                        files={name: digest(data) for name, data in self.files.items()})
        self.write()

    def write(self):
        (self.root / c.PIN).write_text(json.dumps(self.pin), encoding="utf-8")

    def test_local_restore_then_offline_check_and_no_rewrite(self):
        self.assertEqual(c.declared(self.root), self.pin["files"])
        self.assertEqual(c.prepare(self.root), 2)
        self.tar.unlink()
        self.assertEqual(c.prepare(self.root, check=True), 0)
        self.assertEqual(c.declared(self.root), {})
        path = self.root / next(iter(self.files))
        path.write_bytes(b"work in progress")
        with self.assertRaisesRegex(ValueError, "Local edit"):
            c.prepare(self.root)
        self.assertEqual(path.read_bytes(), b"work in progress")

    def test_reject_duplicate_extra_truncated_or_linked_archive(self):
        name = next(iter(self.files))
        entries = list(self.files.items())
        for members in (entries + entries[:1], entries + [("../secret", b"bad")], entries[1:],
                        [(name, None), entries[1]], [(name, b"wrong"), entries[1]]):
            with self.subTest(entries=len(members)), self.assertRaises(ValueError):
                self.bundle(members)
                c.prepare(self.root)
            self.assertFalse((self.root / name).exists())

    def test_deny_code_and_arbitrary_settings_even_when_hash_matches(self):
        for name in ("Assets/_Project/new.cs", "ProjectSettings/ProjectSettings.asset", ".git/config",
                     "Tools/AvatarRelease/Scenes/../../code.unity", "Tools/UnityPackages/restore.py",
                     "Tools/VpmPackages/seed/demo/plugin.dll", "Assets/_Project/test.asset:stream"):
            with self.subTest(path=name), self.assertRaises(ValueError):
                self.pin["files"] = {name: digest(b"payload")}
                self.write()
                c.prepare(self.root)

    def test_alternative_source_has_to_match_every_file(self):
        for name, data in self.files.items():
            file = self.source / name
            file.parent.mkdir(parents=True)
            file.write_bytes(data)
        self.tar.unlink()
        self.assertEqual(c.prepare(self.root, source=self.source), len(self.files))
        self.assertEqual(c.prepare(self.root), 0)

    def test_partial_tree_cannot_be_reported_as_source_only(self):
        name = next(iter(self.files))
        path = self.root / name
        path.parent.mkdir(parents=True)
        path.write_bytes(self.files[name])
        with self.assertRaisesRegex(ValueError, "Incomplete"):
            c.declared(self.root)
        self.assertEqual(c.prepare(self.root), 1)

    def test_tampering_and_private_uri_never_reach_output(self):
        self.tar.write_bytes(b"tampered")
        with self.assertRaises(ValueError):
            c.prepare(self.root)
        with patch("os.environ", {"AVATAR_COMPANION_URI": "https://example.invalid/?" + "token=" + "unlogged"}), \
                patch.object(c.Downloads, "fetch", side_effect=OSError("unlogged")), \
                patch("sys.stderr", new_callable=io.StringIO) as log:
            self.assertEqual(c.main(["--project", str(self.root)]), 1)
            self.assertNotIn("unlogged", log.getvalue())
