"""Use synthetic bindings only, including when a developer's private settings exist."""

from contextlib import redirect_stderr
import io
import json
from pathlib import Path
import shutil
import tempfile
import unittest
from unittest.mock import patch
from uuid import UUID

from Tools.AvatarRelease import bindings as b
from Tools.AvatarRelease import build_tests as builds
from Tools.GuidanceChecks.repository import logical_id


def fixture(root):
    (root / b.ROOT).mkdir(parents=True)
    for profile in b.PROFILES:
        name = b.ROOT / (profile + ".json")
        shutil.copyfile(builds.PROJECT / name, root / name)
    records = b.catalog(root)
    ids = {entry["key"]: "avtr_" + str(UUID(int=i)) for i, (_, entry) in enumerate(records, 1)}
    config = dict(version=1, authorId="usr_" + str(UUID(int=100)), blueprints=ids)
    for scene, key, count in b.plans(records):
        path = root / b.template(scene)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes((f"  blueprintId: {logical_id(key)}\n" * count).encode())
    return config


class BindingTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.config = fixture(self.root)
        self.records = b.catalog(self.root)

    def prepare(self):
        with patch("os.environ", {"AVATAR_RELEASE_BINDINGS": json.dumps(self.config)}):
            return b.prepare(self.root, env=True)

    def test_logical_plan_needs_no_private_files_and_build_requires_them(self):
        self.assertEqual(len(builds.plan(self.root, "all", None)), 12)
        with patch.object(builds, "run") as run, redirect_stderr(io.StringIO()):
            self.assertEqual(builds.main(["--project", str(self.root)]), 1)
            run.assert_not_called()
        ids = self.prepare()
        self.assertEqual(ids, b.prepare(self.root, check=True))
        with patch.object(builds, "run", return_value=0) as run:
            self.assertEqual(builds.main(["--project", str(self.root)]), 0)
            cases = run.call_args.args[1]
            self.assertEqual({case.key: case.target["blueprintId"] for case in cases}, ids)
        for scene, key, count in b.plans(self.records):
            self.assertEqual((self.root / scene).read_bytes().count(ids[key].encode()), count)
            self.assertNotIn(ids[key].encode(), (self.root / b.template(scene)).read_bytes())

    def test_duplicate_missing_or_invalid_binding_is_refused_before_writing(self):
        ids = self.config["blueprints"]
        for replacement in (ids["Chromium"], None, "", "avtr_" + str(UUID(int=0))):
            with patch.dict(ids, {"Original": replacement}), self.assertRaises(ValueError):
                self.prepare()
        with patch.dict(self.config, {"authorId": "invalid"}), self.assertRaises(ValueError):
            self.prepare()
        with self.assertRaises(ValueError):
            b.decode('{"blueprints": {}, "blueprints": {}}')
        del ids["Original"]
        with self.assertRaises(ValueError):
            self.prepare()
        self.assertFalse((self.root / b.LOCAL).exists())

    def test_local_scene_edits_and_binding_changes_are_preserved(self):
        self.prepare()
        first, second = list(b.plans(self.records))[:2]
        (self.root / first[0]).unlink()
        edited = self.root / second[0]
        edited.write_bytes(b"uncommitted local edit")
        with self.assertRaisesRegex(ValueError, "Local edits"):
            b.prepare(self.root)
        self.assertFalse((self.root / first[0]).exists())
        self.assertEqual(edited.read_bytes(), b"uncommitted local edit")
        self.config["blueprints"]["Original"] = "avtr_" + str(UUID(int=500))
        with self.assertRaisesRegex(ValueError, "differ"):
            self.prepare()

    def test_template_cannot_smuggle_a_real_identity_or_another_target(self):
        scene, key, count = next(b.plans(self.records))
        template = self.root / b.template(scene)
        original = template.read_bytes()
        for data in [original + self.config["authorId"].encode(), original + self.config["blueprints"][key].encode(),
                     original.replace(logical_id(key).encode(), logical_id("Original").encode()), original * 2]:
            template.write_bytes(data)
            with self.assertRaises(ValueError):
                self.prepare()
        self.assertFalse((self.root / b.LOCAL).exists())

    def test_capture_replaces_only_the_expected_scene_identity(self):
        ids = self.prepare()
        scene, key, count = next(b.plans(self.records))
        path = self.root / scene
        template = self.root / b.template(scene)
        data = path.read_bytes() + b"  feature: changed\n"
        path.write_bytes(data)
        b.capture_scene(self.root, scene)
        safe = template.read_bytes()
        self.assertNotIn(ids[key].encode(), safe)
        self.assertIn(logical_id(key).encode(), safe)
        b.prepare(self.root, check=True)
        path.write_bytes(data + self.config["authorId"].encode())
        with self.assertRaises(ValueError):
            b.capture_scene(self.root, scene)
        self.assertEqual(template.read_bytes(), safe)

    def test_bad_profile_cannot_redirect_scene_writes(self):
        catalog = self.root / b.ROOT / "shinano-danzai.json"
        doc = json.loads(catalog.read_bytes())
        for path in ["../a.unity", "Assets/_Project/Shinano/Avatar/../Editor/x.unity",
                     "Assets/_Project/Shinano/Avatar/x.cs"]:
            doc["targets"][0]["scene"] = path
            catalog.write_bytes(b.json_bytes(doc))
            with self.assertRaises(ValueError):
                self.prepare()
