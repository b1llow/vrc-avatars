"""Read exact archive members and selected Unity GUIDs. Never extract vendor paths to disk."""

from contextlib import contextmanager, nullcontext
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import tempfile
import zipfile

from Tools.AvatarRelease.verify_archive import decompress
from Tools.UnityPackages.sources import relative_path, sha256


MAX_MEMBER = 2 * 1024**3
MAX_EXPANDED = 16 * 1024**3
GUID = re.compile(rb"^guid: ([a-f0-9]{32})\r?$", re.MULTILINE)


def guid(meta: bytes) -> str:
    found = GUID.findall(meta)
    if len(found) != 1:
        raise ValueError("Expected one Unity asset GUID")
    return found[0].decode("ascii")


def copy_limited(src, dest: Path, limit=MAX_MEMBER):
    with dest.open("xb") as output:
        while chunk := src.read(1024 * 1024):
            limit -= len(chunk)
            if limit < 0:
                raise ValueError("Archive member exceeds size limit")
            output.write(chunk)


def rar_member(archive: Path, name: str, dest: Path) -> None:
    # Windows ships bsdtar (libarchive). Use stdout only, never extract the RAR tree.
    tool = shutil.which("bsdtar") or shutil.which("tar")
    if not tool:
        raise ValueError("RAR extraction requires bsdtar")
    if re.search(r"[*?\[\]]", name):
        raise ValueError("RAR members must be literal paths")
    with subprocess.Popen([tool, "-xOf", str(archive), "--", name], stdin=subprocess.DEVNULL,
                          stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as child:
        try:
            copy_limited(child.stdout, dest)
        finally:
            child.stdout.close()
        if child.wait():
            raise ValueError(f"Cannot read {name} from RAR. Use bsdtar with RAR support.")


def member(archive: Path, archive_name: str, name: str, dest: Path) -> None:
    relative_path(name)
    lower = archive_name.lower()
    is_zstd = lower.endswith((".tzst", ".tar.zst"))
    if lower.endswith(".zip"):
        with zipfile.ZipFile(archive) as z:
            matches = [i for i in z.infolist() if i.filename == name and not i.is_dir()]
            if len(matches) != 1 or matches[0].file_size > MAX_MEMBER:
                raise ValueError(f"Missing, ambiguous or oversize ZIP member: {name}")
            with z.open(matches[0]) as src:
                copy_limited(src, dest)
    elif lower.endswith(".rar"):
        rar_member(archive, name, dest)
    elif is_zstd or lower.endswith((".tar.gz", ".tgz", ".tar")):
        with archive.open("rb") as raw:
            stream = decompress(raw) if is_zstd else nullcontext(raw)
            with stream as source, tarfile.open(fileobj=source, mode="r|*", stream=True) as tf:
                remaining = MAX_EXPANDED
                for info in tf:
                    remaining -= info.size
                    if remaining < 0:
                        raise ValueError("Expanded archive exceeds size limit")
                    if info.name.removeprefix("./") != name:
                        continue
                    if not info.isfile() or info.size > MAX_MEMBER or dest.exists():
                        raise ValueError(f"Invalid or duplicate tar member: {name}")
                    with tf.extractfile(info) as src:
                        copy_limited(src, dest)
                # Drain an external zstd process through EOF so we also see decoder errors.
                if is_zstd:
                    while source.read(1024 * 1024):
                        pass
            if not dest.exists():
                raise ValueError(f"Missing tar member: {name}")
    else:
        raise ValueError(f"Unsupported container: {archive_name}")


@contextmanager
def open_member_chain(archive: Path, name: str, members: list[str], *, on_container=None):
    if len(members) > 8:
        raise ValueError("Too many nested containers")
    with tempfile.TemporaryDirectory(prefix="unitypackage-inner-") as tmp:
        current = archive
        for level, item in enumerate(members):
            dest = Path(tmp) / str(level)
            member(current, name, item, dest)
            if level == 0 and len(members) > 1 and on_container is not None:
                on_container(dest)
            if level:
                current.unlink()
            current, name = dest, item
        if not name.lower().endswith(".unitypackage"):
            raise ValueError(f"Expected a UnityPackage, got {name}")
        yield current


@contextmanager
def package(archive: Path, name: str, members: list[str], expected: str):
    with open_member_chain(archive, name, members) as current:
        if sha256(current) != expected:
            raise ValueError(f"Inner UnityPackage SHA-256 mismatch: {(members or [name])[-1]}")
        yield current


def is_gzip(path: Path) -> bool:
    with path.open("rb") as probe:
        return probe.read(2) == b"\x1f\x8b"


def unpack(source: Path, paths: dict[str, str], scratch: Path, *, discover=False, plain_tar=False) -> set[str]:
    """Stage the selected asset/meta pairs by GUID, regardless of tar entry order."""
    remaining = MAX_EXPANDED
    seen = set()
    mode = "r|" if plain_tar or not is_gzip(source) else "r|gz"
    with tarfile.open(source, mode, stream=True) as archive:
        for info in archive:
            remaining -= info.size
            if remaining < 0:
                raise ValueError("Expanded UnityPackage exceeds size limit")
            key, _, field = info.name.removeprefix("./").partition("/")
            if key not in paths or field not in {"pathname", "asset", "asset.meta"}:
                continue
            if not info.isfile() or info.size > MAX_MEMBER or (key, field) in seen:
                raise ValueError(f"Invalid or duplicate package member: {key}/{field}")
            seen.add((key, field))
            with archive.extractfile(info) as src:
                if field == "pathname":
                    if info.size > 4096 or src.read().decode("utf-8-sig").rstrip("\0\r\n") != paths[key]:
                        raise ValueError(f"Unexpected asset path for {key}, expected {paths[key]}")
                elif field == "asset.meta":
                    if info.size > 16 * 1024**2:
                        raise ValueError("Oversize asset metadata")
                    meta = src.read()
                    if guid(meta) != key:
                        raise ValueError(f"Wrong GUID for {paths[key]}")
                    (scratch / (key + ".meta")).write_bytes(meta)
                else:
                    copy_limited(src, scratch / key)
    selected = {key for key, _ in seen} if discover else set(paths)
    for key in selected:
        if any((key, f) not in seen for f in ("pathname", "asset", "asset.meta")):
            raise ValueError(f"Missing UnityPackage member for {paths[key]}")
    return selected
