"""Install the two checksum-pinned Windows tools used by Unity Asset Manager, without credentials."""

import argparse
import os
from pathlib import Path
import shutil
import sys
import tempfile
import zipfile

from Tools.PublicProject.companion import safe_path
from Tools.UnityPackages.sources import Downloads, Source, relative_path

PROJECT = Path(__file__).resolve().parents[2]
CACHE = Path("Builds/AssetManager")
AGE = Source("https://github.com/FiloSottile/age/releases/download/v1.4.0/age-v1.4.0-windows-amd64.zip",
             "127128b0b996b289f83515cf623665c720260cbfbb3546fbf5954e5f50b7b45f", 20272849)
SDK = Source("https://unity3ddist.jfrog.io/artifactory/api/pypi/am-pypi-prod-local/"
             "unity-cloud/0.10.11/unity_cloud-0.10.11-py3-none-win_amd64.whl",
             "169bfa21129d66b658db0bf92680b8d9b90a3e5ed74d2c2d1df5c89a34e5c3a1", 11261742)


def tools(project, download=False):
    """Read a fresh copy of the verified SDK before loading its native library."""
    if os.name != "nt" or sys.maxsize < 2**32:
        raise ValueError("Asset Manager requires 64-bit Windows")
    cache = safe_path(project, CACHE)
    cache.mkdir(parents=True, exist_ok=True)
    sources = safe_path(cache, "downloads")
    work = None if download else Path(tempfile.mkdtemp(prefix="tools-", dir=cache))
    with Downloads(sources) as downloads:
        for source in (SDK, AGE):
            saved = safe_path(sources, source.sha256)
            if not saved.exists() and not download:
                raise ValueError("Install pinned Asset Manager tools before restoring")
            with downloads.fetch(source) as file, zipfile.ZipFile(file) as archive:
                if download:
                    continue
                for name in archive.namelist():
                    if name.endswith("/"):
                        continue
                    if source == SDK and name.startswith("unity_cloud/"):
                        target = work / relative_path(name)
                    elif source == AGE and name in {"age/age.exe", "age/age-keygen.exe"}:
                        target = work / Path(name).name
                    else:
                        continue
                    target.parent.mkdir(exist_ok=True, parents=True)
                    with archive.open(name) as inp, target.open("xb") as out:
                        shutil.copyfileobj(inp, out)
    if work and not all((work / name).is_file() for name in ("age.exe", "age-keygen.exe", "unity_cloud/UnityCloudNative.dll")):
        raise ValueError("Incomplete Asset Manager installation")
    return work


def main():
    argparse.ArgumentParser(description=__doc__).parse_args()
    tools(PROJECT, download=True)
    print("Verified Unity Cloud SDK 0.10.11 and age 1.4.0 for Windows.")


if __name__ == "__main__":
    main()
