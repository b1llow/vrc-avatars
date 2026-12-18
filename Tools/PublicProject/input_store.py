"""Prepare small encrypted groups from authorized files and rebuild the two pinned archives."""

from collections import defaultdict
import io
import json
import os
from pathlib import Path
import subprocess
import tarfile
import tempfile
import zipfile

from Tools.PublicProject import companion, verify
from Tools.UnityPackages import lock, overlay
from Tools.UnityPackages.sources import sha256

MAX_BYTES = 128 * 1024**2


def inventory(project):
    authoring = companion.manifest(project)
    fitted = [item for item in lock.read_inventory(project, fitted_only=True)[1].values()
              if item.package == overlay.DERIVED]
    resources = {n: h for item in fitted for n, h, _ in item.files()}
    if set(resources) & authoring["files"].keys():
        raise ValueError("Overlapping input locks")
    return authoring, fitted, {**authoring["files"], **resources}


def module(name):
    # An edited scene or fitted mesh should not republish the other model's data.
    path = Path(name.removesuffix(".meta"))
    if path.suffix == ".unity" or path.as_posix() in overlay.MESHES:
        return path.as_posix()
    if path.parts[0] == "Tools":
        return "/".join(path.parts[:2])
    if path.suffix == ".png":
        return path.parent.as_posix() + "/images"
    return "/".join(path.parts[:5 if len(path.parts) > 3 and path.parts[3] in ("Outfit", "Avatar") else 4])


def group_files(files, recipient):
    groups = defaultdict(dict)
    for name, checksum in sorted(files.items()):
        groups[module(name)][name] = checksum
    # A public recipient change requires a fresh encryption of every group.
    def key(group):
        data = json.dumps([recipient, group], sort_keys=True, separators=(",", ":")).encode()
        return verify.digest(data) + ".age"
    return {key(group): group for group in groups.values()}


def revision(groups):
    return "Pinned inputs " + verify.digest("\n".join(sorted(groups)).encode())


def read_file(source, name, checksum):
    path = companion.safe_path(source, name)
    if not path.is_file() or path.stat().st_size > MAX_BYTES:
        raise ValueError("Missing or oversized local source")
    data = path.read_bytes()
    if verify.digest(data) != checksum:
        raise ValueError("Local file does not match its reviewed digest")
    return data


def archive(source, group):
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=3) as output:
        for name, checksum in sorted(group.items()):
            output.writestr(name, read_file(source, name, checksum))
    return stream.getvalue()


def extract(payload, scratch, group):
    with zipfile.ZipFile(io.BytesIO(payload)) as source:
        entries = source.infolist()
        if (len(entries) != len(group) or set(source.namelist()) != group.keys()
                or sum(item.file_size for item in entries) > MAX_BYTES):
            raise ValueError("Unreviewed or incomplete encrypted input")
        for name, checksum in group.items():
            raw = source.read(name)
            if verify.digest(raw) != checksum:
                raise ValueError("Incorrect decrypted input digest")
            target = companion.safe_path(scratch, name)
            target.parent.mkdir(parents=True, exist_ok=True)
            with target.open("xb") as output:
                output.write(raw)


def age(tool, args, payload):
    # Never pass a private key on the command line or inherit credentials in the child process.
    env = {k: v for k, v in os.environ.items() if k.upper() in {"PATH", "SYSTEMROOT", "TEMP", "TMP"}}
    result = subprocess.run([str(tool), *args], input=payload, env=env, capture_output=True, timeout=120)
    if result.returncode or not result.stdout or len(result.stdout) > MAX_BYTES:
        raise ValueError("Input encryption or authentication failed")
    return result.stdout


def encrypt(tool, recipient, payload):
    return age(tool, ["--encrypt", "--recipient", recipient], payload)


def recipient_for(tool, identity):
    return age(tool, ["-y"], (identity + "\n").encode()).decode().strip()


def decrypt(tool, identity, path):
    if not path.is_file() or path.is_symlink() or path.stat().st_size > MAX_BYTES:
        raise ValueError("Unexpected encrypted input size or path")
    return age(tool, ["--decrypt", "-i", "-", str(path)], (identity + "\n").encode())


def pack(project, scratch, target):
    """Recreate the exact PAX and USTAR bytes expected by the ordinary offline installer."""
    authoring, fitted, _ = inventory(project)
    package = target / companion.LOCAL.name
    with tarfile.open(package, "x", format=tarfile.PAX_FORMAT) as output:
        for name, checksum in sorted(authoring["files"].items()):
            raw = read_file(scratch, name, checksum)
            info = tarfile.TarInfo(name)
            info.size = len(raw)
            output.addfile(info, io.BytesIO(raw))
    if package.stat().st_size != authoring["size"] or sha256(package) != authoring["sha256"]:
        raise ValueError("Rebuilt authoring archive differs from the lock")
    pin = json.loads((project / overlay.PIN).read_bytes(), object_pairs_hook=companion.unique)
    if overlay.pack(scratch, fitted, target / overlay.LOCAL.name) != pin:
        raise ValueError("Rebuilt fitted archive differs from the lock")


def rebuild(project, scratch):
    with tempfile.TemporaryDirectory(dir=scratch) as tmp:
        target = Path(tmp)
        pack(project, scratch, target)
        install = []
        for relative in (companion.LOCAL, overlay.LOCAL):
            source = target / relative.name
            dest = companion.safe_path(project, relative)
            if not dest.exists():
                install.append((source, dest))
            elif not dest.is_file() or sha256(dest) != sha256(source):
                raise ValueError("Preserved an existing local package with different bytes")
        for source, dest in install:
            dest.parent.mkdir(exist_ok=True, parents=True)
            if os.name == "nt":
                source.rename(dest)
            else:
                os.link(source, dest)
