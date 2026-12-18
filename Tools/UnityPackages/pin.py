"""Generate a reviewable dependency entry from a local vendor download."""

import argparse
from dataclasses import asdict
import json
from pathlib import Path
import re
import sys
import tarfile
from urllib.parse import quote

from Tools.UnityPackages.archives import open_member_chain
from Tools.UnityPackages.sources import Source, sha256


def pin(archive: Path, uri: str, packages: list[list[str]]) -> dict:
    outer = Source(uri, sha256(archive), archive.stat().st_size)
    sidecar = archive.with_name(archive.name + ".sha256")
    if sidecar.exists():
        digest, name = sidecar.read_text(encoding="utf-8-sig").rstrip("\n").split(" ", 1)
        if digest.lower() != outer.sha256 or name.lstrip(" *") != archive.name:
            raise ValueError(f"Sidecar does not match {archive.name}")
    results = []
    for key, *members in packages:
        if not re.fullmatch(r"[A-Za-z0-9_.-]+", key) or any(p["key"] == key for p in results):
            raise ValueError(f"Invalid or duplicate key: {key}")
        package = dict(key=key, members=members)

        def remember_container(path):
            package["container"] = dict(size=path.stat().st_size, sha256=sha256(path))

        with open_member_chain(archive, outer.name, members, on_container=remember_container) as original:
            with tarfile.open(original, "r|gz", stream=True) as tf:
                if not any(i.isfile() and i.name.endswith("/pathname") for i in tf):
                    raise ValueError(f"Missing Unity asset paths: {key}")
            package.update(sha256=sha256(original), size=original.stat().st_size)
            results.append(package)
    return {**asdict(outer), "packages": results}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("--uri", help="Default: mega://booth/ and the URL-encoded archive name")
    parser.add_argument("--package", action="append", nargs="+", required=True,
                        help="A unique package key followed by each exact nested member path, outermost first")
    args = parser.parse_args()
    uri = args.uri or "mega://booth/" + quote(args.archive.name)
    try:
        result = pin(args.archive, uri, args.package)
    except (ValueError, OSError, tarfile.TarError) as exc:
        sys.exit(str(exc))
    print(json.dumps(result, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
