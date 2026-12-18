"""Restore reviewed authoring inputs that must stay outside public source control."""

import argparse
import json
import os
from pathlib import Path
import shutil
import sys
import tarfile
import tempfile

from Tools.UnityPackages.archives import MAX_MEMBER, copy_limited
from Tools.UnityPackages.sources import Downloads, Source, check_hash, relative_path, sha256
from Tools.VpmPackages.restore import editor_open

PIN = Path("Packages/authoring-inputs.json")
LOCAL = Path("UserSettings/authoring-inputs.tar")
SERIALIZED = {".anim", ".asset", ".controller", ".mask", ".mat", ".prefab"}
PROJECT = Path(__file__).resolve().parents[2]


def permitted(name):
    name = relative_path(name)
    if name == "Tools/UnityPackages/overrides.json":
        return True
    if name.startswith("Tools/AvatarRelease/Scenes/"):
        return name.endswith(".unity")
    if name.startswith("Tools/VpmPackages/seed/"):
        return name.endswith((".asset", ".meta"))
    if name.startswith("Tools/VpmPackages/patches/"):
        return name.count("/") == 3 and name.endswith(".patch")
    if name.startswith("Assets/_Project/"):
        return name.endswith(".meta") or Path(name).suffix in SERIALIZED
    return False


def unique(fields):
    result = {}
    for key, value in fields:
        if key in result:
            raise ValueError("Duplicate private input field")
        result[key] = value
    return result


def manifest(project):
    spec = json.loads((project / PIN).read_bytes(), object_pairs_hook=unique)
    if set(spec) != {"version", "sha256", "size", "files"} or spec["version"] != 1:
        raise ValueError("Expected the reviewed authoring input manifest")
    files = spec["files"]
    if not isinstance(files, dict) or not files or len({p.casefold() for p in files}) != len(files):
        raise ValueError("Empty or conflicting authoring inputs")
    for name, digest in files.items():
        if not permitted(name):
            raise ValueError(f"Disallowed private input: {name}")
        check_hash(digest)
    Source("file:///authoring-inputs.tar", spec["sha256"], spec["size"])
    return spec


def safe_path(root, name):
    path = root / name
    for part in (path, *path.parents):
        if part == root:
            break
        if part.is_symlink() or part.is_junction():
            raise ValueError(f"Refusing a linked input: {name}")
    if not path.resolve().is_relative_to(root.resolve()):
        raise ValueError("Private input path escaped the project")
    return path


def installed(project, files):
    missing = set()
    for name, digest in files.items():
        path = safe_path(project, name)
        if not path.exists():
            missing.add(name)
        elif not path.is_file() or sha256(path) != digest:
            raise ValueError(f"Local edit or unexpected input: {name}")
    return missing


def declared(project):
    """Identify a full or source-only checkout. Reject partial or edited private installations."""
    if not (project / PIN).exists():
        return {}
    files = manifest(project)["files"]
    missing = installed(project, files)
    if not missing:
        return {}
    if len(missing) != len(files):
        raise ValueError("Incomplete private inputs. Finish the companion restore before running checks.")
    return files


def unpack(source, scratch, files, missing):
    # Treat member paths solely as lookup keys, never as extraction destinations.
    seen = set()
    with tarfile.open(source, mode="r|", stream=True) as archive:
        for entry in archive:
            name = entry.name
            if (not entry.isfile() or name not in files or name in seen
                    or entry.size > MAX_MEMBER or entry.issparse()):
                raise ValueError("Unreviewed, repeated or invalid authoring input")
            seen.add(name)
            if name in missing:
                with archive.extractfile(entry) as data:
                    dest = scratch / name
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    copy_limited(data, dest)
    if seen != files.keys():
        raise ValueError("Incomplete private authoring archive")


def prepare(project=PROJECT, *, source=None, check=False, booth=None):
    project = project.resolve()
    spec = manifest(project)
    files = spec["files"]
    missing = installed(project, files)
    if not missing:
        return 0
    if check or editor_open(project):
        raise ValueError(f"{len(missing)} authoring inputs missing. Run companion with Unity closed.")
    work = safe_path(project, "Builds/Authoring")
    work.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=work) as tmp:
        scratch = Path(tmp)
        if source:
            source = source.resolve()
            if source == project or not source.is_dir():
                raise ValueError("Expected a separate authorized project")
            for name in missing:
                dest = scratch / name
                dest.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(safe_path(source, name), dest)
        else:
            uri = os.getenv("AVATAR_COMPANION_URI") or safe_path(project, LOCAL).as_uri()
            if not os.getenv("AVATAR_COMPANION_URI") and not (project / LOCAL).is_file():
                raise ValueError(f"Supply your authorized {LOCAL} or AVATAR_COMPANION_URI")
            mirror = booth or os.getenv("BOOTH_DIR")
            with Downloads(None, Path(mirror) if mirror else None) as downloads:
                remote = Source(uri, spec["sha256"], spec["size"])
                with downloads.fetch(remote) as archive:
                    unpack(archive, scratch, files, missing)
        if installed(scratch, {name: files[name] for name in missing}):
            raise ValueError("Missing staged authoring inputs")
        if editor_open(project) or installed(project, files) != missing:
            raise ValueError("Project changed during restore. No files installed.")
        for name in sorted(missing):
            dest = safe_path(project, name)
            dest.parent.mkdir(parents=True, exist_ok=True)
            if os.name == "nt":
                (scratch / name).rename(dest)
            else:
                os.link(scratch / name, dest)
    return len(missing)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--project", type=Path, default=PROJECT)
    parser.add_argument("--from-project", type=Path, help="Existing authorized working copy of this source revision")
    parser.add_argument("--booth-dir", type=Path)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args(argv)
    try:
        count = prepare(args.project, source=args.from_project, check=args.check, booth=args.booth_dir)
    except (ValueError, OSError, tarfile.TarError, TypeError, KeyError) as exc:
        # Never forward network exceptions that could include a private source URL.
        print(f"Authoring input check failed ({type(exc).__name__}). Check the local package, pins and edits.",
              file=sys.stderr)
        return 1
    print(f"Verified private authoring inputs. Restored {count} files.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
