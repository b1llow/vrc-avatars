"""Rebuild purchased VPM copies and pack only the reviewed, locally fitted resources."""

import argparse
import io
import json
import os
from pathlib import Path
import re
import shutil
import tarfile
import tempfile

from Tools.UnityPackages import archives
from Tools.UnityPackages.sources import Source, sha256

DERIVED = "private-derived"
SFX = "vpm-sfx"
SFX_ROOT = "Assets/!Wholesome/SPS Configurator/3.0.1/SFX/"
SFX_SOURCE = Path("Packages/wholesomevr.sps-configurator/Assets/SFX")
SFX_LOCK = Path("Tools/UnityPackages/vpm-sfx.json")
PIN = Path("Packages/avatar-overlay.json")
LOCAL = Path("UserSettings/avatar-overlay.tar")
ICONS = {f"Assets/_Project/Selestia/Outfit/{name}/Icons" for name in ("NocturneClassmate", "SuccubusSister")}
MESHES = {"Assets/_Project/Selestia/FaceTracking/Selestia_FT_mesh_1.0.1.asset",
          "Assets/_Project/Shinano/FaceTracking/Shinano_FT_mesh_1.4.0.asset"}


def derived(path: str) -> bool:
    return (path in MESHES or path == "Assets/_Project/Shinano/Skins/Shinano_body_6115373.png"
            or (path.endswith(".png") and path.rpartition("/")[0] in ICONS)
            or bool(re.fullmatch(r"Assets/_Project/Selestia/Hair/(Fancy|Hush|Original)/[^/]+\.png", path)))


def sfx_member(path: str) -> str:
    name = path.removeprefix(SFX_ROOT)
    if name == path or not re.fullmatch(r"(?:Audio/[\w-]+\.wav|AAC_SFX\.controller|SFX\.prefab)", name):
        raise ValueError(f"Invalid VPM sound asset: {path}")
    return name


def checked_file(root, name):
    path = root / name
    if path.is_symlink() or path.is_junction() or not path.resolve().is_relative_to(root.resolve()):
        raise ValueError(f"Unsafe dependency path: {name}")
    return path


def stage_sfx(project, paths, scratch):
    pins = json.loads((project / SFX_LOCK).read_text(encoding="utf-8"))
    for key, path in paths.items():
        member = sfx_member(path)
        for suffix in ("", ".meta"):
            source = checked_file(project, SFX_SOURCE / (member + suffix))
            if not source.is_file() or sha256(source) != pins[member + suffix]:
                raise ValueError(f"Restore the locked VPM sound source first: {member}{suffix}")
            shutil.copyfile(source, scratch / (key + suffix))


def pack(source, assets, output):
    """Only data and importer settings, never project code, scenes or account configuration."""
    # gzip streams vary across zlib and zlib-ng even with identical bytes and timestamps.
    # Sorted, fixed USTAR records pin the same bytes on local Python and UBA.
    with tarfile.open(output, mode="x", format=tarfile.USTAR_FORMAT) as archive:
        for asset in sorted(assets, key=lambda a: a.path):
            if asset.package != DERIVED or not derived(asset.path):
                raise ValueError("Unexpected private input")
            name = asset.path.encode("utf-8")
            info = tarfile.TarInfo(asset.guid + "/pathname")
            info.size = len(name)
            archive.addfile(info, io.BytesIO(name))
            for path, expected, _ in asset.files():
                raw = checked_file(source, path)
                if sha256(raw) != expected:
                    raise ValueError(f"Edited or unhydrated private input: {path}")
                info = tarfile.TarInfo(asset.guid + ("/asset.meta" if path.endswith(".meta") else "/asset"))
                info.size = raw.stat().st_size
                with raw.open("rb") as content:
                    archive.addfile(info, content)
    return {"sha256": sha256(output), "size": output.stat().st_size}


def stage_private(project, paths, scratch, downloads):
    pin = json.loads((project / PIN).read_text(encoding="utf-8"))
    uri = os.environ.get("AVATAR_OVERLAY_URI") or (project / LOCAL).as_uri()
    if not os.environ.get("AVATAR_OVERLAY_URI") and not (project / LOCAL).is_file():
        raise ValueError(f"Private fitted assets missing. Supply {LOCAL} or AVATAR_OVERLAY_URI.")
    with downloads.fetch(Source(uri, **pin)) as package:
        archives.unpack(package, paths, scratch, plain_tar=True)


def main():
    from Tools.UnityPackages.lock import read_inventory

    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--from-project", type=Path, required=True, help="An existing licensed and hydrated checkout")
    parser.add_argument("--output", type=Path, default=LOCAL)
    args = parser.parse_args()
    project = Path(__file__).resolve().parents[2]
    entries = [a for a in read_inventory(project, fitted_only=True)[1].values() if a.package == DERIVED]
    output = args.output.resolve()
    if not entries or output.exists():
        parser.error("No fitted inputs selected or output already exists")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
        package = Path(tmp) / "overlay.tar"
        actual = pack(args.from_project.resolve(), entries, package)
        if actual != json.loads((project / PIN).read_text(encoding="utf-8")):
            parser.error("Private package digest differs. Keep the original or use --licensed-project.")
        os.link(package, output)
    print(f"Packed {len(entries)} verified private assets. Keep this package outside version control.")


if __name__ == "__main__":
    main()
