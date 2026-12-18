"""Local-only tests for the two non-vendor inputs."""

from dataclasses import replace
import json
import tarfile
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from Tools.UnityPackages import capture, lock, overlay
from Tools.UnityPackages.restore import PROJECT, restore
from Tools.UnityPackages import test_restore
from Tools.UnityPackages.test_restore import ASSET, KEY, META, digest


class OverlayTests(unittest.TestCase):
    def setUp(self):
        # Use the same tiny nested package as the vendor restore tests.
        fixture = test_restore.RestoreTests()
        fixture.setUp()
        self.addCleanup(fixture.doCleanups)
        self.root = fixture.root
        self.origin = fixture.mirror
        self.guid = "5" * 32
        self.meta = META.replace(KEY.encode(), self.guid.encode())
        self.path = "Assets/_Project/Selestia/Hair/Fancy/preview.png"
        self.asset = lock.Asset(overlay.DERIVED, self.guid, digest(b"local"), digest(self.meta), "-", "-", self.path)
        self.source = self.origin / self.path
        self.source.parent.mkdir(parents=True)
        self.source.write_bytes(b"local")
        self.source.with_suffix(".png.meta").write_bytes(self.meta)
        self.package = self.root / overlay.LOCAL
        self.package.parent.mkdir()
        self.pin = overlay.pack(self.origin, [self.asset], self.package)
        (self.root / overlay.PIN).write_text(json.dumps(self.pin), encoding="utf-8")
        with (self.root / lock.INDEX).open("a", encoding="utf-8") as index:
            index.write("\t".join(vars(self.asset).values()) + "\n")
        env = patch("os.environ", {"AVATAR_OVERLAY_URI": ""})
        env.start()
        self.addCleanup(env.stop)

    def test_packing_before_private_recipes_or_recapturing_new_vendor_package(self):
        restore(self.root)
        index = self.root / lock.INDEX
        original = index.read_text(encoding="utf-8")
        (self.root / lock.EDITS).unlink()
        # The old index cannot yet reference the newly added vendor package.
        index.write_text("\n".join([original.splitlines()[0], original.splitlines()[-1]]) + "\n", encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "Unreferenced"):
            lock.read_lock(self.root)
        self.assertEqual(list(lock.read_inventory(self.root, fitted_only=True)[1]), [self.guid])
        with patch.object(capture, "installed", return_value=({KEY: ASSET}, {})):
            result = capture.capture(self.root, self.origin)
        self.assertEqual(result[lock.INDEX], original)

    def test_fitted_archive_is_reproducible_without_codec_dependencies(self):
        duplicate = self.root / "repeat.tar"
        self.assertEqual(overlay.pack(self.origin, [self.asset], duplicate), self.pin)
        self.assertEqual(self.package.read_bytes(), duplicate.read_bytes())
        with tarfile.open(duplicate, "r:") as archive:
            self.assertEqual(archive.getnames(), [self.guid + "/" + name
                                                  for name in ("pathname", "asset", "asset.meta")])
            self.assertTrue(all(item.mtime == 0 and item.uid == 0 and item.gid == 0 for item in archive))

    def test_checked_package_and_local_edits(self):
        restore(self.root)
        self.package.unlink()
        restore(self.root, check=True)
        (self.root / self.path).write_bytes(b"edited")
        with self.assertRaisesRegex(ValueError, "Modified asset"):
            restore(self.root)
        self.assertEqual((self.root / self.path).read_bytes(), b"edited")

    def test_no_implicit_remote_or_partial_restore(self):
        self.package.write_bytes(b"wrong")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            restore(self.root)
        self.package.unlink()
        with self.assertRaisesRegex(ValueError, "Private fitted assets missing"):
            restore(self.root)
        self.assertFalse((self.root / ASSET).exists())

    def test_reuse_verified_licensed_inputs_only(self):
        self.package.unlink()
        self.source.write_bytes(b"wrong")
        with self.assertRaisesRegex(ValueError, "SHA-256"):
            restore(self.root, licensed=self.origin)
        self.assertFalse((self.root / ASSET).exists())
        self.source.write_bytes(b"local")
        restore(self.root, licensed=self.origin)
        restore(self.root, check=True)

    def test_scoped_project_writes_and_packing(self):
        for i, bad in enumerate(("Assets/_Project/Editor/code.cs", "Assets/_Project/other.png", "Assets/other.png",
                    "Assets/_Project/Selestia/Hair/Hush/../../Editor/tool.png")):
            with self.subTest(bad=bad), self.assertRaises(ValueError):
                overlay.pack(self.origin, [replace(self.asset, path=bad)], self.root / f"bad-{i}.tar")
        index = self.root / lock.INDEX
        index.write_text(index.read_text(encoding="utf-8").replace(self.path, "Assets/_Project/unsafe.cs"),
                         encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "vendor path"):
            restore(self.root)

    def test_vpm_sound_copy_requires_exact_upstream_bytes(self):
        folder = self.root / overlay.SFX_SOURCE
        folder.mkdir(parents=True)
        name = "SFX.prefab"
        (folder / name).write_bytes(b"sound")
        (folder / (name + ".meta")).write_bytes(META)
        pins = {name: digest(b"sound"), name + ".meta": digest(META)}
        (self.root / overlay.SFX_LOCK).write_text(json.dumps(pins))
        paths = {self.guid: overlay.SFX_ROOT + name}
        overlay.stage_sfx(self.root, paths, self.package.parent)
        (folder / name).write_bytes(b"drift")
        with self.assertRaisesRegex(ValueError, "VPM sound"):
            overlay.stage_sfx(self.root, paths, self.package.parent)
        with self.assertRaises(ValueError):
            overlay.sfx_member(overlay.SFX_ROOT + "Audio/secret.cs")

    def test_inventory_covers_reviewed_sources(self):
        sources, assets, _ = lock.read_inventory(PROJECT)
        self.assertGreaterEqual(len(sources), 23)
        self.assertEqual(sum(a.package == overlay.DERIVED for a in assets.values()), 86)
        self.assertEqual(sum(a.package == overlay.SFX for a in assets.values()), 8)
        self.assertEqual({a.path for a in assets.values() if a.path in overlay.ICONS}, overlay.ICONS)
        sfx = {overlay.sfx_member(a.path) + ext for a in assets.values() if a.package == overlay.SFX
               for ext in ("", ".meta")}
        self.assertEqual(set(json.loads((PROJECT / overlay.SFX_LOCK).read_bytes())), sfx)
