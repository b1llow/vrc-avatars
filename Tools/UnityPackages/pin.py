"""Generate a reviewable dependency entry from a local vendor download."""

import argparse
from dataclasses import asdict
import json
from pathlib import Path
import re
import sys
import tarfile
from urllib.parse import quote

from Tools.UnityPackages.archives import is_gzip, open_member_chain
from Tools.UnityPackages.sources import Source, sha256


def pin(archive: Path, uri: str, packages: list[list[str]]) -> dict:
    outer = Source(uri, sha256(archive), archive.stat().st_size)
    sidecar = archive.with_name(archive.name + ".sha256")
    if sidecar.exists():
        digest, name = sidecar.read_text(encoding="utf-8-sig").rstrip("\n").split(" ", 1)
        if digest.lower() != outer.sha256 or name.lstrip(" *") != archive.name:
            raise ValueError(f"Sidecar does not match {archive.name}")
    json_sidecar = archive.with_name(archive.name + ".json")
    if json_sidecar.exists() and archive.name.lower().endswith(".tzst"):
        meta = json.loads(json_sidecar.read_text(encoding="utf-8"))
        info = meta.get("archive") if isinstance(meta, dict) else None
        if (not isinstance(meta, dict) or meta.get("format") != "booth-pipeline-sidecar-v3"
                or not isinstance(info, dict) or info.get("name") != archive.name
                or str(info.get("sha256", "")).lower() != outer.sha256):
            raise ValueError(f"Sidecar does not match {archive.name}")
    results = []
    for key, *members in packages:
        if not re.fullmatch(r"[A-Za-z0-9_.-]+", key) or any(p["key"] == key for p in results):
            raise ValueError(f"Invalid or duplicate key: {key}")
        package = dict(key=key, members=members)

        def remember_container(path):
            package["container"] = dict(size=path.stat().st_size, sha256=sha256(path))

        with open_member_chain(archive, outer.name, members, on_container=remember_container) as original:
            mode = "r|gz" if is_gzip(original) else "r|"
            with tarfile.open(original, mode, stream=True) as tf:
                if not any(i.isfile() and i.name.endswith("/pathname") for i in tf):
                    raise ValueError(f"Missing Unity asset paths: {key}")
            package.update(sha256=sha256(original), size=original.stat().st_size)
            results.append(package)
    return {**asdict(outer), "packages": results}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--uri", help="Default: booth:/// and the URL-encoded archive name")
    parser.add_argument("--package", action="append", nargs="+", required=True,
                        help="A unique package key followed by each exact nested member path, outermost first")
    args = parser.parse_args()
    uri = args.uri or "booth:///" + quote(args.archive.name)
    try:
        result = pin(args.archive, uri, args.package)
    except (ValueError, OSError, tarfile.TarError) as exc:
        sys.exit(str(exc))
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
