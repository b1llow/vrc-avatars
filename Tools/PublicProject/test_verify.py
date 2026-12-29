import json
from pathlib import Path
import tempfile
import unittest

from Tools.PublicProject import companion, verify as v


class PublicReviewTests(unittest.TestCase):
    offline = b"".join(b"  " + name + b": " + value + b"\n" for name, value in v.PROJECT_IDS.items())

    def test_only_the_stable_offline_project_identity_is_allowed(self):
        product = v.PROJECT_IDS[b"productGUID"]
        self.assertRegex(product, rb"^[0-9a-f]{32}$")
        self.assertNotEqual(product, b"0" * 32)
        v.check_file(v.SETTINGS, self.offline)
        v.check_file(v.SETTINGS, self.offline.replace(b"\n", b"\r\n"))
        for bad in (self.offline.replace(product, b"a" * 32), self.offline.replace(product, b"0" * 32),
                    self.offline.replace(b"0" * 32, b"b" * 32), self.offline * 2, b"PlayerSettings:\n",
                    self.offline + b"  cloudProject" + b"Id: linked\n"):
            with self.assertRaises(ValueError):
                v.check_file(v.SETTINGS, bad)

    def test_rejects_identity_and_archive_leaks(self):
        for value in [b"-".join(b"a" * size for size in [8, 4, 4, 4, 12]),
                      b"password=" + b"x" * 20, b"usr_" + b"a" * 36, b"avtr_" + b"b" * 36, b"ghp_" + b"x" * 40,
                      b"cloudProject" + b"Id: linked", b"version https://" + b"git-lfs.github.com/spec/v1",
                      b"https://" + b"name:pass@example.invalid", b"c:" + b"/Users" + b"/member/Downloads",
                      b"-----BEGIN " + b"PRIVATE KEY-----", b"https://mega.nz/" + b"folder/test#sensitive",
                      b"0" * 32 + b".access", b"CF-Access-Client-Secret: " + b"a" * 64,
                      b'"CF-Access-Client-Secret": "' + b"a" * 64 + b'"']:
            with self.subTest(kind=value[:3]), self.assertRaises(ValueError):
                v.check_file("README.md", value)

    def test_worker_header_from_environment_is_not_a_literal(self):
        v.check_file("README.md", b'CF-Access-Client-Secret: ${CF_ACCESS_CLIENT_SECRET}')

    def test_class_declaration_is_not_a_credential(self):
        v.check_file("Assets/_Project/Example.cs", b"class ExamplePassword : IAuthenticationProvider {}")

    def test_rejects_restricted_paths_and_binaries(self):
        for name in [".git/config", "Library/file.txt", "UserSettings/publish.json", "README.md:secret",
                     "Assets/_Project/Avatar.unity", "Assets/_Project/Logo.png", "Assets/_Project/Test.prefab",
                     "Tools/VpmPackages/patches/SDK.patch", "Tools/GuidanceAudit/evidence/proof.json",
                     "Tools/AvatarRelease/Scenes/Test.unity", ".github/screenshots/Test.md"]:
            with self.subTest(path=name), self.assertRaises(ValueError):
                v.check_file(name, b"test")
        with self.assertRaises(ValueError):
            v.check_file("README.md", b"binary\0data")

    def test_lock_uri_scheme_must_be_booth(self):
        good = json.dumps({"dependencies": [{"uri": "booth:///12345%20-%20Model.tzst"}]}).encode()
        v.check_file("Packages/unitypackage-lock.json", good)
        for bad_uri in ("mega://booth/12345.tar.zst", "https://example.invalid/12345.tzst",
                        "booth://host/12345.tzst", "booth://12345.tzst", "booth:///",
                        "booth:///%2e%2e/12345.tzst", "booth:///a%5c12345.tzst"):
            with self.subTest(uri=bad_uri), self.assertRaises(ValueError):
                payload = json.dumps({"dependencies": [{"uri": bad_uri}]}).encode()
                v.check_file("Packages/unitypackage-lock.json", payload)

    def test_independent_digest_and_exact_closed_tree(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            inputs = dict(version=1, size=100, sha256="1" * 64, files={"Assets/_Project/Test.asset": "2" * 64})
            files = {"README.md": b"source", "Packages/manifest.json": b"{}", v.SETTINGS: self.offline,
                     "ProjectSettings/ProjectVersion.txt": b"version", "Tools/PublicProject/verify.py": b"pass",
                     companion.PIN.as_posix(): json.dumps(inputs).encode()}
            for name, data in files.items():
                (root / name).parent.mkdir(parents=True, exist_ok=True)
                (root / name).write_bytes(data)
            raw = v.file_list(files)
            (root / v.LIST).write_bytes(raw)
            v.verify(root, v.digest(raw))
            with self.assertRaises(ValueError):
                v.verify(root, "0" * 64)
            (root / "extra.txt").touch()
            with self.assertRaises(ValueError):
                v.verify(root)
            (root / "extra.txt").unlink()
            (root / "README.md").write_bytes(b"tamper")
            with self.assertRaises(ValueError):
                v.verify(root)
            (root / "README.md").write_bytes(b"source")
            (root / ".git").mkdir()
            with self.assertRaises(ValueError):
                v.verify(root)
