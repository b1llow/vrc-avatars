import hashlib
import io
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile
import unittest

from Tools.AvatarRelease import verify_archive as release


ROOT = "selestia-unity6-0.3.1"
CONTENTS = {
    "Assets/_Project/SelestiaPrivate.unity": b"scene",
    "Packages/manifest.json": b"{}",
    "ProjectSettings/ProjectVersion.txt": b"m_EditorVersion: 6000.0.67f1",
    "Assets/\u53d1\u578b style.bin": bytes(range(128)),
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def manifest(files):
    return "".join(f"{sha(data)}  {name}\n" for name, data in files.items()).encode()


def tar_bytes(files, root=ROOT, duplicate=None, symlink=None):
    stream = io.BytesIO()
    with tarfile.open(fileobj=stream, mode="w") as archive:
        for name, data in [*files.items(), *([] if duplicate is None else [(duplicate, files[duplicate])])]:
            member = tarfile.TarInfo(root + "/" + name)
            member.size = len(data)
            archive.addfile(member, io.BytesIO(data))
        if symlink:
            member = tarfile.TarInfo(root + "/" + symlink)
            member.type = tarfile.SYMTYPE
            member.linkname = "../outside"
            archive.addfile(member)
    stream.seek(0)
    return stream


class ReleaseArchiveTests(unittest.TestCase):
    def test_modular_scene_and_legacy_archive_paths(self):
        files = CONTENTS.copy()
        scene = files.pop("Assets/_Project/SelestiaPrivate.unity")
        with self.assertRaisesRegex(ValueError, "SelestiaPrivate"):
            release.verify_contents(tar_bytes(files | {release.MANIFEST: manifest(files)}), ROOT)
        for folder in ("Selestia/Avatar", "Avatars/Selestia"):
            with self.subTest(folder=folder):
                archive = files | {f"Assets/_Project/{folder}/Original/Authoring/SelestiaPrivate.unity": scene}
                stream = tar_bytes(archive | {release.MANIFEST: manifest(archive)})
                self.assertEqual(len(archive), release.verify_contents(stream, ROOT))

    def test_exact_file_set_and_hashes(self):
        original = CONTENTS | {release.MANIFEST: manifest(CONTENTS)}
        def check(files, **kwargs):
            return release.verify_contents(tar_bytes(files, **kwargs), ROOT)
        self.assertEqual(len(CONTENTS), check(original))
        for label, files, kwargs in [
            ("corrupt member", original | {"Packages/manifest.json": b"corrupt"}, {}),
            ("missing member", {k: v for k, v in original.items() if k != "Packages/manifest.json"}, {}),
            ("unlisted member", original | {"extra": b"x"}, {}),
            ("missing manifest", CONTENTS, {}),
            ("duplicate manifest entry", original | {release.MANIFEST: manifest(CONTENTS) * 2}, {}),
            ("duplicate member", original, {"duplicate": "Assets/_Project/SelestiaPrivate.unity"}),
            ("wrong root", original, {"root": "unexpected"}),
            ("escape", original | {"../outside": b"x"}, {}),
            ("Windows parent alias", original | {".. /outside": b"x"}, {}),
            ("backslash escape", original | {"..\\outside": b"x"}, {}),
            ("link", original, {"symlink": "link"}),
            ("case alias", original | {"assets/alias": b"x"}, {}),
            ("file as directory", original | {"Packages/manifest.json/child": b"x"}, {}),
            ("missing project settings", {release.MANIFEST: b""}, {}),
        ]:
            with self.subTest(label=label), self.assertRaises(ValueError):
                check(files, **kwargs)
        stream = tar_bytes(original)
        stream.seek(0, io.SEEK_END)
        stream.write(b"unlisted archive")
        stream.seek(0)
        with self.assertRaisesRegex(ValueError, "end marker"):
            release.verify_contents(stream, ROOT)

    def test_versioned_zstd_and_sidecar(self):
        with tempfile.TemporaryDirectory() as tmp:
            directory = Path(tmp)
            for name, content in (CONTENTS | {release.MANIFEST: manifest(CONTENTS)}).items():
                path = directory / ROOT / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(content)
            archive = directory / f"{ROOT}.tar.zst"
            if sys.version_info >= (3, 14):
                # The Windows 2025 runner's tar can crash when writing this Unicode fixture.
                # Keep real Zstandard compression, the versioned directory and all filenames.
                with tarfile.open(archive, "w:zst", format=tarfile.PAX_FORMAT) as package:
                    package.add(directory / ROOT, arcname=ROOT)
            else:
                subprocess.run(["tar", "--zstd", "-cf", str(archive), "-C", str(directory), ROOT], check=True)
            digest = sha(archive.read_bytes())
            sidecar = archive.with_suffix(".zst.sha256")
            sidecar.write_text(f"{digest}  {archive.name}\n", encoding="utf-8")
            self.assertEqual(len(CONTENTS), release.verify(archive))
            for text in [f"{digest}  wrong.tar.zst", f"{'0' * 64}  {archive.name}", digest, ""]:
                with self.subTest(text=text), self.assertRaises(ValueError):
                    sidecar.write_text(text, encoding="utf-8")
                    release.verify(archive)
            archive.write_bytes(b"not a zstd stream")
            sidecar.write_text(f"{sha(archive.read_bytes())}  {archive.name}", encoding="utf-8")
            with self.assertRaises((tarfile.TarError, ValueError, OSError)):
                release.verify(archive)


if __name__ == "__main__":
    unittest.main()
