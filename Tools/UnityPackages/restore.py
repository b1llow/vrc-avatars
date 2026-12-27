"""Restore pinned vendor assets before starting the Unity Editor."""

import argparse
from collections import defaultdict
import os
import shutil
from pathlib import Path
import sys
import tarfile
import tempfile
import urllib.parse
import zipfile

from Tools.UnityPackages import archives, overlay, purchases
from Tools.UnityPackages.lock import FOLDERS, apply_edits, read_lock
from Tools.UnityPackages.sources import Downloads, MirrorError, Transfer, sha256
from Tools.VpmPackages.restore import editor_open

PROJECT = Path(__file__).resolve().parents[2]


def inspect_assets(project, assets):
    """Fail closed on an edited file, a duplicate GUID or a link into another project."""
    missing, checked, errors = set(), set(), []
    for asset in assets.values():
        path = project / asset.path
        for parent in path.parents:
            if parent == project or parent in checked:
                break
            if parent.is_symlink() or parent.is_junction() or (parent.exists() and not parent.is_dir()):
                raise ValueError(f"Unsafe asset directory: {parent}")
            checked.add(parent)
        if asset.package in FOLDERS:
            if path.is_symlink() or path.is_junction() or (path.exists() and not path.is_dir()):
                raise ValueError(f"Expected a directory: {path}")
            if not path.exists():
                missing.add(asset.path)
        for name, digest, _ in asset.files():
            file = project / name
            if file.is_symlink() or file.is_junction():
                raise ValueError(f"Refusing linked asset: {name}")
            if not file.exists():
                missing.add(name)
            elif not file.is_file() or sha256(file) != digest:
                errors.append(f"Modified asset: {name}")
            elif name.endswith(".meta") and archives.guid(file.read_bytes()) != asset.guid:
                errors.append(f"Unexpected GUID: {name}")

    installed = {a.path + ".meta" for a in assets.values()}
    for meta in (project / "Assets").rglob("*.meta"):
        name = meta.relative_to(project).as_posix()
        if name in installed or meta.is_symlink() or not meta.is_file():
            continue
        with meta.open("rb") as stream:
            match = archives.GUID.search(stream.read(4096))
        if match and (asset := assets.get(match[1].decode())):
            errors.append(f"GUID collision: {name} and {asset.path}.meta")
    if errors:
        raise ValueError(f"{len(errors)} conflicts. No local changes were overwritten.\n" + "\n".join(errors[:10]))
    return missing


def stage(project: Path, scratch: Path, sources, assets, edits, missing, downloads, licensed=None, purchase_dir=None):
    copied = set()
    groups = defaultdict(dict)
    for asset in assets.values():
        if asset.path not in missing and asset.path + ".meta" not in missing:
            continue
        if asset.package in FOLDERS:
            (scratch / (asset.guid + ".meta")).write_bytes(asset.folder_meta())
        elif licensed and overlay.checked_file(licensed, asset.path).is_file():
            # Migration from an already restored copy. Final hashes and GUIDs still apply.
            for name, _, _ in asset.files():
                if name in missing:
                    raw = scratch / (asset.guid + (".meta" if name.endswith(".meta") else ""))
                    shutil.copyfile(overlay.checked_file(licensed, name), raw)
                    copied.add(name)
        else:
            groups[asset.package][asset.guid] = asset.path

    local = None
    if purchase_dir is not None:
        required = {pkg.key for packages in sources.values() for pkg in packages if pkg.key in groups}
        local = purchases.find(purchase_dir, sources, required)
        absent = sorted(required - local.keys())
        if absent:
            raise ValueError("Missing matching purchase files for " + ", ".join(absent))
    print(f"BOOTH | staging {len(missing)} missing paths and checking local inputs", flush=True)
    if overlay.DERIVED in groups:
        overlay.stage_private(project, groups[overlay.DERIVED], scratch, downloads)
    if overlay.SFX in groups:
        overlay.stage_sfx(project, groups[overlay.SFX], scratch)

    planned = [(source, selected) for source, packages in sources.items()
               if (selected := [pkg for pkg in packages if pkg.key in groups])]
    worker_pkgs = []
    archive_planned = []
    for source, selected in planned:
        if local is None and downloads.booth is None and urllib.parse.urlsplit(source.uri).scheme == "booth":
            worker_pkgs.extend(selected)
        else:
            archive_planned.append((source, selected))

    if local is None and worker_pkgs:
        missing_sizes = [pkg.key for pkg in worker_pkgs if type(pkg.size) is not int or pkg.size <= 0]
        if missing_sizes:
            raise ValueError("Missing pinned size for " + ", ".join(missing_sizes))
        total = sum(pkg.size for pkg in worker_pkgs)
        print(f"BOOTH | {len(worker_pkgs)} packages | {total / 1024**2:.2f} MiB locked", flush=True)
        prior = 0
        for index, pkg in enumerate(worker_pkgs, 1):
            transfer = Transfer(pkg.size, index, len(worker_pkgs), prior, total)
            with downloads.fetch_sha(pkg.sha256, pkg.size, transfer=transfer) as original:
                prior += pkg.size
                print(f"{transfer.label} | SHA-256 verified | {prior / 1024**2:.2f}/{total / 1024**2:.2f} MiB "
                      f"({100 * prior / total:.2f}%) | extracting", flush=True)
                archives.unpack(original, groups[pkg.key], scratch)

    total = sum(source.size for source, _ in archive_planned)
    if archive_planned and local is None:
        print(f"BOOTH | {len(archive_planned)} archives | {total / 1024**2:.2f} MiB locked", flush=True)
    prior = 0
    for index, (source, selected) in enumerate(archive_planned, 1):
        if local is not None:
            for pkg in selected:
                print(f"Restoring {pkg.key} from a verified local purchase", flush=True)
                with local[pkg.key].open(pkg) as original:
                    archives.unpack(original, groups[pkg.key], scratch)
            continue
        transfer = Transfer(source.size, index, len(archive_planned), prior, total)
        with downloads.fetch(source, transfer=transfer) as outer:
            prior += source.size
            print(f"{transfer.label} | SHA-256 verified | {prior / 1024**2:.2f}/{total / 1024**2:.2f} MiB "
                  f"({100 * prior / total:.2f}%) | extracting", flush=True)
            for pkg in selected:
                with archives.package(outer, source.name, pkg.members, pkg.sha256) as original:
                    if pkg.size and original.stat().st_size != pkg.size:
                        raise ValueError(f"Unexpected inner UnityPackage size: {pkg.key}")
                    archives.unpack(original, groups[pkg.key], scratch)

    pending = []
    for asset in assets.values():
        for name, digest, edit in asset.files():
            if name not in missing:
                continue
            raw = scratch / (asset.guid + (".meta" if name.endswith(".meta") else ""))
            if edit != "-" and name not in copied:
                raw.write_bytes(apply_edits(raw.read_bytes(), edits[edit]))
            if sha256(raw) != digest:
                raise ValueError(f"Restored SHA-256 mismatch: {name}")
            if name.endswith(".meta") and archives.guid(raw.read_bytes()) != asset.guid:
                raise ValueError(f"Unexpected GUID after import edits: {name}")
            pending.append((raw, project / name))
    return pending


def restore(project: Path = PROJECT, *, check=False, booth=None, cache=True, licensed=None, purchase_dir=None) -> None:
    project = project.resolve()
    if licensed is not None and (not licensed.is_dir() or licensed.resolve() == project):
        raise ValueError("Expected a separate licensed project")
    print("BOOTH | checking installed files against the lock", flush=True)
    sources, assets, edits = read_lock(project)
    missing = inspect_assets(project, assets)
    count = sum(a.package not in FOLDERS for a in assets.values())
    if missing and check:
        raise ValueError(f"Missing {len(missing)} paths, including {sorted(missing)[0]}. "
                         "Run python -m Tools.UnityPackages.restore with Unity closed.")
    if missing:
        if editor_open(project):
            raise ValueError("Close Unity before restoring UnityPackages")
        local = booth or os.environ.get("BOOTH_DIR")
        folder = project / "Builds/UnityPackages"
        folder.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=folder, prefix="stage-") as tmp:
            with Downloads(folder / "cache" if cache else None, Path(local) if local else None) as downloads:
                pending = stage(project, Path(tmp), sources, assets, edits, missing, downloads, licensed, purchase_dir)
            if editor_open(project):
                raise ValueError("Unity opened during restore. No assets installed.")
            for asset in assets.values():
                if asset.package in FOLDERS and asset.path in missing:
                    (project / asset.path).mkdir(parents=True, exist_ok=True)
            for raw, dest in pending:
                dest.parent.mkdir(parents=True, exist_ok=True)
                # Atomic create without replacement, even if someone added a file while downloading.
                if os.name == "nt":
                    raw.rename(dest)  # Windows rename fails if the destination exists.
                else:
                    os.link(raw, dest)
    print(f"UnityPackages verified: {count} assets, {len(assets) - count} folders, "
          f"{len(sources)} sources. Restored {len(missing)} paths.")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--project", type=Path, default=PROJECT)
    parser.add_argument("--booth-dir", type=Path, help="Resolve booth:/// against this local directory")
    parser.add_argument("--purchases-dir", type=Path, help="Match local purchase files by digest without a vendor mirror")
    parser.add_argument("--licensed-project", type=Path, help="Reuse hash-matching files from a licensed checkout")
    parser.add_argument("--check", action="store_true", help="Verify current imports without downloading or writing")
    parser.add_argument("--no-cache", action="store_true", help="Discard downloaded archives after use")
    args = parser.parse_args(argv)
    try:
        restore(args.project, check=args.check, booth=args.booth_dir, cache=not args.no_cache,
                licensed=args.licensed_project, purchase_dir=args.purchases_dir)
    except (ValueError, OSError, tarfile.TarError, zipfile.BadZipFile, KeyError, TypeError) as exc:
        private = (os.getenv("GITHUB_ACTIONS") or os.getenv("UCB_BUILD_NUMBER")
                   or os.getenv("MEGA_FOLDER_LINK") or os.getenv("AVATAR_OVERLAY_URI")
                   or os.getenv("BOOTH_WORKER_URL"))
        detail = type(exc).__name__ if private and not isinstance(exc, MirrorError) else str(exc)
        print(f"UnityPackage restore failed: {detail}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
