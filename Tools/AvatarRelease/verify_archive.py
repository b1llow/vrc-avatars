"""Verify a versioned Selestia .tar.zst and its adjacent .sha256 without extracting files."""

import argparse
from contextlib import contextmanager
import hashlib
import ntpath
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile


MANIFEST = "SOURCE-FILES.sha256"
PROJECT_INPUTS = {"Packages/manifest.json", "ProjectSettings/ProjectVersion.txt"}
# Older packages used the shared Avatars folder or a standalone authoring scene.
MAIN_SCENES = {
    "Assets/_Project/Selestia/Avatar/Original/Authoring/SelestiaPrivate.unity",
    "Assets/_Project/Avatars/Selestia/Original/Authoring/SelestiaPrivate.unity",
    "Assets/_Project/SelestiaPrivate.unity",
}
CHECKSUM = re.compile(r"([0-9a-fA-F]{64})  (.+)")
BLOCK_SIZE = 1024 * 1024


def checksum_line(raw: bytes) -> tuple[str, str]:
    match = CHECKSUM.fullmatch(raw.decode("utf-8").rstrip("\r\n"))
    if not match:
        raise ValueError("Expected a SHA-256 digest, two spaces, and a relative filename")
    return match[1].lower(), match[2]


@contextmanager
def decompress(source):
    try:
        from compression import zstd  # Python 3.14+
    except ImportError:
        zstd = None
    if zstd:
        try:
            with zstd.open(source, "rb") as stream:
                yield stream
        except zstd.ZstdError as exc:
            raise ValueError(f"zstd decompression failed: {exc}") from exc
        return

    cli = shutil.which("zstd")
    seven_zip = shutil.which("7z")
    if not cli and not seven_zip:
        raise ValueError("Use Python 3.14+ with compression.zstd, zstd, or 7-Zip with zstd support")
    cmd = [cli, "-dc"] if cli else [seven_zip, "x", "-tzstd", "-si", "-so"]
    with tempfile.TemporaryFile() as errors, subprocess.Popen(
            cmd, stdin=source, stdout=subprocess.PIPE, stderr=errors) as process:
        try:
            yield process.stdout
            if process.wait():
                errors.seek(0)
                raise ValueError("zstd decompression failed: " + errors.read(512).decode(errors="replace"))
        finally:
            if process.poll() is None:
                process.kill()


def verify_contents(stream, root: str) -> int:
    archived, expected, seen = {}, {}, set()
    destinations = {}
    manifest_seen = False
    with tarfile.open(fileobj=stream, mode="r|", bufsize=BLOCK_SIZE, stream=True) as archive:
        for member in archive:
            path = member.name.removeprefix("./")
            if path == "." and member.isdir():
                continue
            parts = path.split("/")
            if (parts[0] != root or "\\" in path
                    or any(part in ("", ".", "..") or ntpath.isreserved(part) for part in parts)):
                raise ValueError(f"Member outside the versioned project path: {member.name!r}")
            if path in seen:
                raise ValueError(f"Duplicate archive member: {path}")
            seen.add(path)
            for i in range(1, len(parts) + 1):
                prefix = "/".join(parts[:i])
                destination = (prefix, i < len(parts) or member.isdir())
                if destinations.setdefault(ntpath.normcase(prefix), destination) != destination:
                    raise ValueError(f"Conflicting Windows extraction paths: {prefix}")
            if member.isdir():
                continue
            if not member.isfile() or len(parts) == 1:
                raise ValueError(f"Expected a project file: {path}")
            name = "/".join(parts[1:])
            with archive.extractfile(member) as data:
                if name == MANIFEST:
                    manifest_seen = True
                    for line in data:
                        digest, entry = checksum_line(line)
                        if entry in expected:
                            raise ValueError(f"Duplicate manifest entry: {entry}")
                        expected[entry] = digest
                else:
                    archived[name] = hashlib.file_digest(data, "sha256").hexdigest()

        # Consume the decoder through EOF, including buffered tar blocks after its end marker.
        while chunk := archive.fileobj.read(BLOCK_SIZE):
            if chunk.strip(b"\0"):
                raise ValueError("Unexpected data after the tar end marker")
    if not manifest_seen:
        raise ValueError(f"Missing {root}/{MANIFEST}")
    for name, digest in expected.items():
        if archived.get(name) != digest:
            raise ValueError(f"Missing file or SHA-256 mismatch: {name}")
    missing = PROJECT_INPUTS - archived.keys()
    if not MAIN_SCENES.intersection(archived):
        missing.add("SelestiaPrivate.unity")
    extra = archived.keys() - expected.keys()
    if missing or extra:
        raise ValueError(f"Missing required project inputs: {sorted(missing)}; unlisted files: {sorted(extra)[:5]}")
    return len(archived)


def verify(archive: Path) -> int:
    name = archive.name
    if not re.fullmatch(r"selestia-unity6-\d+\.\d+\.\d+\.tar\.zst", name):
        raise ValueError("Expected selestia-unity6-<version>.tar.zst")
    sidecar = archive.with_suffix(".zst.sha256")
    digest, target = checksum_line(sidecar.read_bytes())
    if target != name:
        raise ValueError(f"{sidecar.name} names the wrong archive")
    with archive.open("rb") as source:
        before = os.fstat(source.fileno())
        if hashlib.file_digest(source, "sha256").hexdigest() != digest:
            raise ValueError(f"Archive SHA-256 mismatch: {name}")
        source.seek(0)
        with decompress(source) as stream:
            count = verify_contents(stream, name.removesuffix(".tar.zst"))
        after = os.fstat(source.fileno())
        if (before.st_size, before.st_mtime_ns) != (after.st_size, after.st_mtime_ns):
            raise ValueError("Archive changed during verification")
    return count


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    args = parser.parse_args()
    try:
        print(f"Verified archive checksum and {verify(args.archive)} project file digests.")
    except (OSError, ValueError, tarfile.TarError) as exc:
        sys.exit(str(exc))
