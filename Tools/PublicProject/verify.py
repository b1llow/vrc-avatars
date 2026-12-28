"""Check the exact, history-free source export against its independent hash list."""

import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import unicodedata
from urllib.parse import unquote, urlsplit

from Tools.PublicProject import companion
from Tools.UnityPackages.sources import check_hash, relative_path

LIST = "PUBLIC-FILES.sha256"
SETTINGS = "ProjectSettings/ProjectSettings.asset"
# Unity replaces a zero product GUID on first import. Use a stable offline project identity
# independent of the private checkout, its cloud project, and the machine performing the export.
PROJECT_IDS = {b"productGUID": hashlib.sha256(b"Selestia and Shinano offline project v1").hexdigest()[:32].encode(),
               b"clonedFromGUID": b"0" * 32}
REJECTED = {".git", ".gitmodules", ".lfsconfig", ".env", "builds", "library", "logs", "obj", "usersettings",
            "temp", "tmp", ".codex", ".ssh", "evidence", "screenshots"}
TEXT = {".cs", ".asmdef", ".csproj", ".py", ".mjs", ".ps1", ".sh", ".md", ".yml", ".json", ".tsv", ".txt"}
CONFIG = {".editorconfig", ".gitattributes", ".gitignore", ".gitkeep"}
PATTERNS = {
    "UUID": rb"\b[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\b",
    "release identity": rb"\b(?:usr|avtr|wrld|grp|file|org)_[0-9a-f-]{36}\b",
    "private path": rb"(?:[A-Z]:[/\\]+(?:users|workspace|documents and settings)[/\\]|/(?:users|home)/[^/\s]+/)",
    "sharing link": rb"https?://(?:www\.)?mega\.(?:nz|io)/[^\s\"']{0,260}#[\w-]{8,}",
    "embedded URL credentials": rb"https?://[^/ \r\n]{1,256}:[^/ \r\n]{1,256}@",
    "URL parameter": rb"[?&](?:access_token|auth|signature|token|password|secret|api_key)=[^&\s]{4,}",
    "private key": rb"-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|AGE-SECRET-KEY-1[A-Z0-9]{40,}",
    "service key": rb"""\bUAM_KEY_(?:ID|SECRET)["' ]*[:=]["' ]*[a-z0-9_./+-]{12,}""",
    "static credential": rb"(?<![a-z0-9])(?:password|api[_-]?key|client[_-]secret|access_token)[\"']?[ \t]*[:=][ \t]*[\"']?[\w/+.-]{16,}",
    "token": rb"(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|AKIA[A-Z0-9]{16}|sk-[\w-]{30,})",
    "access token": rb"\b[0-9a-f]{32}\.access\b",
    "cloud link": rb"(?m)^[ \t]*(?:cloudProjectId|organizationId|projectName|cloudOrganizationId):[ \t]*[^\s]",
    "content pointer": rb"(?m)^version https://git-lfs\.github\.com/spec/v1",
}
CHECKS = {name: re.compile(expr, re.I) for name, expr in PATTERNS.items()}


def allowed_name(name):
    parts = relative_path(name).split("/")
    if any(p.casefold() in REJECTED for p in parts) or name.startswith("Tools/GuidanceAudit/"):
        return False
    path = Path(name)
    if parts[0] == "Assets":
        if name == "Assets/.gitkeep":
            return True
        return (name == "Assets/_Project.meta" or name.startswith("Assets/_Project/") and
                (path.suffix in {".cs", ".asmdef"} or name.endswith(".meta")))
    if parts[0] == "ProjectSettings":
        return path.suffix in {".asset", ".json", ".txt"}
    if parts[0] == "Packages":
        return len(parts) == 2 and (path.suffix == ".json" or path.name == ".gitignore")
    return (parts[0] in {".github", "Tools"} or len(parts) == 1) and (
        path.suffix in TEXT or path.name in CONFIG)


def findings(data):
    return [category for category, pattern in CHECKS.items() if pattern.search(data)]


def check_file(name, data):
    if not allowed_name(name) or b"\x00" in data or len(data) > 4 * 1024**2:
        raise ValueError(f"Unapproved file type or size: {name}")
    data.decode("utf-8-sig")
    if name.endswith(".meta") and not (
            name.endswith((".cs.meta", ".asmdef.meta")) or b"\nfolderAsset: yes" in data):
        raise ValueError(f"Unexpected asset metadata: {name}")
    if name.endswith(".json"):
        json.loads(data, object_pairs_hook=companion.unique)
    if name == "Packages/unitypackage-lock.json":
        for dep in json.loads(data)["dependencies"]:
            uri = urlsplit(dep["uri"])
            if (uri.scheme != "booth" or uri.netloc != "" or uri.query or uri.fragment
                    or not uri.path.startswith("/") or uri.path.startswith("//")):
                raise ValueError("Only private mirror aliases belong in the exported package lock")
            relative_path(unquote(uri.path[1:], errors="strict"))
    if name == SETTINGS:
        for field, expected in PROJECT_IDS.items():
            values = re.findall(rb"(?m)^[ \t]*" + field + rb":[ \t]*([^\r\n]*)\r?$", data)
            if values != [expected]:
                raise ValueError("Expected one reviewed offline Unity project identity")
    issues = findings(name.encode() + b"\n" + data)
    if issues:
        raise ValueError(f"{name} rejected by {', '.join(issues)} check")


def digest(data):
    return hashlib.sha256(data).hexdigest()


def file_list(files):
    return "".join(f"{digest(data)}  {name}\n" for name, data in sorted(files.items())).encode()


def parse(raw):
    result = {}
    folded = set()
    for line in raw.decode().splitlines():
        value, sep, name = line.partition("  ")
        key = unicodedata.normalize("NFC", name).casefold()
        if not sep or key in folded or name == LIST or not allowed_name(name):
            raise ValueError("Invalid, unsafe or duplicate path in public hash list")
        result[name] = check_hash(value)
        folded.add(key)
    if not {"README.md", "Packages/manifest.json", "ProjectSettings/ProjectVersion.txt", SETTINGS,
            companion.PIN.as_posix(), "Tools/PublicProject/verify.py"} <= result.keys():
        raise ValueError("Incomplete public project")
    return result


def check_contents(root, expected=None):
    """Validate reviewed source bytes even after installing authorized ignored inputs."""
    if expected is None:
        expected = parse(companion.safe_path(root, LIST).read_bytes())
    for name, pinned in expected.items():
        data = companion.safe_path(root, name).read_bytes()
        if digest(data) != pinned:
            raise ValueError(f"Reviewed content changed: {name}")
        check_file(name, data)


def git(root, *args):
    return subprocess.check_output(["git", "--no-replace-objects", *args], cwd=root)


def checked_index(root):
    """Require a real checkout whose index is the exact committed tree, even with ignored inputs."""
    if Path(git(root, "rev-parse", "--show-toplevel").decode().strip()).resolve() != root:
        raise ValueError("Expected the checkout root")
    index = {}
    for record in git(root, "ls-files", "--stage", "-z").split(b"\0"):
        if not record:
            continue
        fields, name = record.split(b"\t", 1)
        mode, oid, stage = fields.split()
        name = name.decode()
        if mode not in {b"100644", b"100755"} or stage != b"0" or name in index:
            raise ValueError("Non-regular or conflicted Git entry")
        index[name] = (mode, oid)
    head = {}
    for record in git(root, "ls-tree", "--full-tree", "-rz", "HEAD").split(b"\0"):
        if not record:
            continue
        fields, name = record.split(b"\t", 1)
        mode, kind, oid = fields.split()
        if kind != b"blob":
            raise ValueError("Unexpected object in public commit")
        head[name.decode()] = (mode, oid)
    if head != index:
        raise ValueError("Staged files differ from the public commit")
    return index


def check_blobs(root, index):
    algorithm = git(root, "rev-parse", "--show-object-format").decode().strip()
    if algorithm not in {"sha1", "sha256"}:
        raise ValueError("Unexpected Git object format")
    for name, (mode, oid) in index.items():
        executable = name in {"Tools/BuildAutomation/pre-build.sh", "Tools/BuildAutomation/post-build.sh"}
        if mode != (b"100755" if executable else b"100644"):
            raise ValueError(f"Unreviewed executable mode: {name}")
        data = companion.safe_path(root, name).read_bytes()
        expected = hashlib.new(algorithm, f"blob {len(data)}\0".encode() + data).hexdigest().encode()
        if oid != expected:
            raise ValueError(f"Git blob differs from reviewed bytes: {name}")


def verify(root, trusted=None, *, checkout=False):
    root = root.resolve()
    raw = companion.safe_path(root, LIST).read_bytes()
    if trusted is not None and digest(raw) != check_hash(trusted):
        raise ValueError("Public file list differs from the reviewed digest")
    expected = parse(raw)
    if checkout:
        index = checked_index(root)
        actual = set(index)
    else:
        actual = set()
        for item in root.rglob("*"):
            if item.name.casefold() in REJECTED or item.is_symlink() or item.is_junction():
                raise ValueError("History, local state or a link in public tree")
            if item.is_dir():
                continue
            if not item.is_file():
                raise ValueError("Unexpected non-file in public tree")
            actual.add(item.relative_to(root).as_posix())
    if actual != set(expected) | {LIST}:
        raise ValueError("Extra or missing files in the public tree")
    check_contents(root, expected)
    if checkout:
        check_blobs(root, index)
    private = companion.manifest(root)["files"]
    if set(private) & actual or set(private.values()) & set(expected.values()):
        raise ValueError("Private authoring content in the public tree")
    print(f"Verified {len(expected)} public files, {len(private)} separate authoring inputs. List SHA-256 {digest(raw)}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path.cwd())
    parser.add_argument("--sha256", help="Expected public list SHA-256 from independent review")
    parser.add_argument("--checkout", action="store_true", help="Scan tracked files of a new public checkout")
    args = parser.parse_args()
    try:
        verify(args.root, args.sha256, checkout=args.checkout)
    except (OSError, ValueError, TypeError, KeyError, subprocess.CalledProcessError) as exc:
        sys.exit(str(exc))


if __name__ == "__main__":
    main()
