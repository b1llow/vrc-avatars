"""Restore the VPM packages, copy their seeded files and re-apply the project patches.

Git tracks only the package manifests, and this tool is the only supported way to install the packages.
Close Unity and VCC, then run from the repository root:

    python -m Tools.VpmPackages.restore                      # install missing packages and apply patches
    python -m Tools.VpmPackages.restore --check              # report problems and change nothing
    python -m Tools.VpmPackages.restore --reinstall NAME...  # discard local edits in these packages
"""

import argparse
from collections.abc import Container
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys

HERE = Path(__file__).resolve().parent
PROJECT = HERE.parents[1]  # Always the checkout this file belongs to.
LILTOON_PATCH = "liltoon-build-materials.patch"
LILTOON_PIPELINE = "liltoon-active-pipeline.patch"
PATCHES = (
    "batch-copyright-input.patch", "verified-avatar-build.patch", "sdk-constraint-shutdown.patch",
    "sdk-batch-avatar-panel.patch", "sdk-batch-mipmaps.patch", "fit-preview-shadow-hierarchy.patch",
    "armature-lock-transform-range.patch", "armature-lock-lifetime.patch",
    "ma-mesh-buffers.patch", LILTOON_PATCH, LILTOON_PIPELINE, "compressor-pruned-slots.patch",
    "optimizer-build-materials.patch", "optimizer-mesh-buffers.patch",
)
MANIFESTS = ("Packages/vpm-manifest.json", "Packages/manifest.json")
VRCFURY = "com.vrcfury.vrcfury"
VRCFURY_TEMP_DIGEST = "5d6d283126cb2bc2e032f59b9b0036528e0d44dc1ce9d614675d4f941b84a291"
# Restore copies these files over the installed packages, which Unity would otherwise give new GUIDs:
# - com.vrchat.base/Editor/XR: the SDK generates these settings on first import, and
#   ProjectSettings/EditorBuildSettings.asset references them.
# - com.zhuozhi.ma2bt-pro: the upstream zip has no .meta files, and scenes reference MAToBlendTreePro.cs by GUID.
SEED = HERE / "seed"
RESTORE = "Close Unity and VCC, then run: python -m Tools.VpmPackages.restore"


def read_json(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8-sig"))


def locked(project: Path) -> dict[str, str]:
    return {name: entry["version"] for name, entry in read_json(project / MANIFESTS[0])["locked"].items()}


def installed(project: Path, name: str) -> str | None:
    try:
        return read_json(project / "Packages" / name / "package.json").get("version")
    except FileNotFoundError:
        return None


def version_problems(project: Path) -> dict[str, str]:
    issues = {}
    for name, version in locked(project).items():
        actual = installed(project, name)
        if actual != version:
            issues[name] = f"Packages/{name}: {actual or 'missing'}, vpm-manifest.json locks {version}"
    return issues


def git_env(project: Path) -> dict[str, str]:
    # Stay inside this project's repository, or patch(1) mode for a standalone copy, never an enclosing repo.
    env = {key: value for key, value in os.environ.items() if not key.upper().startswith("GIT_")}
    env["GIT_CEILING_DIRECTORIES"] = str(project.parent)
    return env


def git_apply(project: Path, patch: Path, *args: str) -> bool:
    # The pinned lilToon zip uses CRLF. Match the original bytes even in release
    # archives without Git attributes. Keep the patch itself LF like all the others.
    data = patch.read_bytes()
    if patch.name in (LILTOON_PATCH, LILTOON_PIPELINE):
        data = data.replace(b"\n", b"\r\n")
    # Without -v, git apply skips paths outside the working directory silently and still exits 0.
    result = subprocess.run(["git", "-c", "core.autocrlf=false", "-c", "apply.ignoreWhitespace=no", "apply", "-v",
                             "--whitespace=nowarn", *args, "-"], cwd=project, env=git_env(project),
                            input=data, capture_output=True)
    return result.returncode == 0 and b"Skipped patch" not in result.stderr


def patch_files() -> list[Path]:
    return [HERE / "patches" / name for name in PATCHES]


def patch_packages(patch: Path) -> list[str]:
    text = patch.read_text(encoding="utf-8")
    return sorted(set(re.findall(r"^diff --git a/Packages/([^/]+)/", text, re.MULTILINE)))


def patch_state(project: Path, patch: Path) -> str:
    if not patch.is_file():
        return "missing"
    if git_apply(project, patch, "--reverse", "--check"):
        return "applied"
    return "pending" if git_apply(project, patch, "--check") else "conflict"


def describe(patch: Path, state: str) -> str:
    if state == "pending":
        return f"{patch.name}: not applied"
    if state == "missing":
        return f"{patch.name}: patch file missing"
    names = " ".join(patch_packages(patch))
    return (f"{patch.name}: does not apply to the installed package. Update the patch, or discard local edits with "
            f"python -m Tools.VpmPackages.restore --reinstall {names}")


def guid(path: Path) -> str | None:
    try:
        match = re.search(r"^guid: (\w+)", path.read_text(encoding="utf-8", errors="replace"), re.MULTILINE)
    except FileNotFoundError:
        return None
    return match.group(1) if match else None


def seeded_packages() -> list[str]:
    return sorted(path.name for path in SEED.iterdir() if path.is_dir())


def seeds_asset(asset: Path) -> bool:
    """Whether copying the seed creates this asset: a seeded file, or a folder that holds one."""
    source = SEED / asset
    if source.is_dir():
        return any(path.is_file() and path.suffix != ".meta" for path in source.rglob("*"))
    return source.is_file()


def seed_state(project: Path, package: str) -> tuple[list[Path], list[Path]]:
    """Return the seeded .meta files whose asset no longer exists, and those the installed package lacks."""
    orphans, wrong = [], []
    for meta in sorted((SEED / package).rglob("*.meta"), key=Path.as_posix):  # Same order on every OS
        asset = meta.relative_to(SEED).with_suffix("")
        if not seeds_asset(asset) and not (project / "Packages" / asset).exists():
            orphans.append(meta)
        elif guid(project / "Packages" / meta.relative_to(SEED)) != guid(meta):
            wrong.append(meta)
    return orphans, wrong


def seed_problems(project: Path, skip: Container[str] = ()) -> list[str]:
    issues = []
    for package in seeded_packages():
        if package in skip or installed(project, package) is None:
            continue  # Restore installs the package first; version_problems reports it.
        orphans, wrong = seed_state(project, package)
        for meta in orphans:
            asset = meta.relative_to(SEED).with_suffix("").as_posix()
            issues.append(f"Packages/{asset}: missing, but the seed gives it a GUID. Update Tools/VpmPackages/seed/"
                          f"{package} for version {installed(project, package)}.")
        if wrong:
            issues.append(f"Packages/{package}: {len(wrong)} seeded .meta files missing or regenerated with new GUIDs")
    return issues


def apply_seed(project: Path) -> list[str]:
    """Copy the seed over each installed package that lacks a seeded GUID, and return those packages."""
    changed = []
    for package in seeded_packages():
        if installed(project, package) is None:
            continue
        orphans, wrong = seed_state(project, package)
        if not wrong:
            continue
        for source in sorted((SEED / package).rglob("*")):
            if source.is_file() and source not in orphans:
                target = project / "Packages" / source.relative_to(SEED)
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(source, target)
        changed.append(package)
    return changed


def vrcfury_temp_manifest(project: Path, *, check: bool) -> None:
    """Supply the embedded package that the locked VRCFury normally creates after a delay."""
    if VRCFURY not in locked(project):
        return
    packages = project / "Packages"
    target = packages / "com.vrcfury.temp/package.json"
    if any(p.is_symlink() or p.is_junction() for p in (packages, target.parent, target)):
        raise ValueError("Refusing a linked VRCFury temp package path")

    # Read the literal metadata from the installed package. Never evaluate upstream code.
    source = packages / VRCFURY / "Editor-Common/TmpFilePackage.cs"
    try:
        text = source.read_text(encoding="utf-8-sig")
        value = text.partition("private static readonly string PackageJson =")[2].partition(";")[0]
        data = "".join(json.loads(line.strip().removesuffix("+").strip())
                       for line in value.strip().splitlines()).encode()
    except (OSError, ValueError, TypeError):
        raise ValueError("Cannot read the locked VRCFury temp package metadata") from None
    if hashlib.sha256(data).hexdigest() != VRCFURY_TEMP_DIGEST:
        raise ValueError("Review the changed VRCFury temp package metadata before upgrading")
    if target.exists():
        if not target.is_file() or target.read_bytes() != data:
            raise ValueError("Preserving unexpected local VRCFury temp package metadata")
        return
    if check:
        raise ValueError("Missing VRCFury temp package metadata")
    target.parent.mkdir(parents=True, exist_ok=True)
    with target.open("xb") as output:
        output.write(data)


def problems(project: Path) -> list[str]:
    versions = version_problems(project)
    issues = list(versions.values())
    if VRCFURY not in versions:
        try:
            vrcfury_temp_manifest(project, check=True)
        except ValueError as exc:
            issues.append(str(exc))
    for patch in patch_files():
        if versions.keys() & set(patch_packages(patch) if patch.is_file() else []):
            continue  # Restore reinstalls the package first; its patch state is meaningless now.
        state = patch_state(project, patch)
        if state != "applied":
            issues.append(describe(patch, state))
    return issues + seed_problems(project, versions.keys())


def editor_open(project: Path) -> bool:
    # Unity holds Temp/UnityLockfile open while the project is loaded.
    try:
        with (project / "Temp/UnityLockfile").open("r+b"):
            return False
    except FileNotFoundError:
        return False
    except PermissionError:
        return True


def configured(vrc_get: str) -> set[str]:
    # `repo list` prints "id: name (from URL)" and never the listing headers.
    output = subprocess.run([vrc_get, "repo", "list"], stdin=subprocess.DEVNULL, capture_output=True,
                            encoding="utf-8", errors="replace", check=True).stdout
    return {url.rstrip("/") for url in re.findall(r"\(from (\S+)\)\s*$", output, re.MULTILINE)}


def add_listings(vrc_get: str) -> None:
    present = configured(vrc_get)
    for url in read_json(HERE / "listings.json")["public"]:
        if url.rstrip("/") not in present:
            subprocess.run([vrc_get, "repo", "add", url], stdin=subprocess.DEVNULL, check=True)
            present.add(url.rstrip("/"))


def reinstall(project: Path, names: list[str], vrc_get: str) -> None:
    add_listings(vrc_get)
    saved = {path: (project / path).read_bytes() for path in MANIFESTS}
    result = subprocess.run([vrc_get, "reinstall", "--yes", "--project", str(project), *names],
                            stdin=subprocess.DEVNULL)
    for path, data in saved.items():
        current = project / path
        # Keep the committed bytes (CRLF, key order) when vrc-get only rewrote the same JSON.
        if current.read_bytes() != data and read_json(current) == json.loads(data.decode("utf-8-sig")):
            current.write_bytes(data)
    if result.returncode:
        raise ValueError("vrc-get reinstall failed; see its output above. Triturbo Face Tracking needs its private "
                         "VCC listing (README: Open the project).")


def apply_patches(project: Path) -> None:
    for patch in patch_files():
        state = patch_state(project, patch)
        if state == "applied":
            print(f"{patch.name}: already applied")
            continue
        if state == "pending":
            git_apply(project, patch)
            state = patch_state(project, patch)
        if state != "applied":
            raise ValueError(describe(patch, state) if state != "pending" else f"{patch.name}: git apply skipped it")
        print(f"{patch.name}: applied")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0], allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="report problems and change nothing")
    mode.add_argument("--reinstall", nargs="+", default=[], metavar="PACKAGE",
                      help="reinstall these locked packages, discarding local edits in them")
    args = parser.parse_args(argv)
    project = PROJECT
    try:
        if args.check:
            issues = problems(project)
            for issue in issues:
                print(issue, file=sys.stderr)
            if issues:
                print(RESTORE, file=sys.stderr)
            else:
                print("VPM packages, seeded files and patches are in place.")
            return int(bool(issues))
        if editor_open(project):
            raise ValueError("Close Unity before restoring packages.")
        if not (project / ".git").exists():
            if not (project / "PUBLIC-FILES.sha256").is_file():
                raise ValueError("Expected a Git checkout or a verified public source export.")
            from Tools.PublicProject import companion, verify
            verify.check_contents(project)
            companion.prepare(project, check=True)
        unknown = sorted(set(args.reinstall) - locked(project).keys())
        if unknown:
            raise ValueError(f"Not locked in vpm-manifest.json: {', '.join(unknown)}")
        names = sorted(version_problems(project).keys() | set(args.reinstall))
        if names:
            vrc_get = shutil.which("vrc-get")
            if not vrc_get:
                raise ValueError("Install vrc-get first: winget install anatawa12.vrc-get")
            print("Reinstalling " + ", ".join(names))
            reinstall(project, names, vrc_get)
            left = version_problems(project)
            if left:
                raise ValueError("\n".join(left.values()))
        vrcfury_temp_manifest(project, check=False)
        for package in apply_seed(project):
            print(f"Packages/{package}: copied the seeded files")
        apply_patches(project)
        issues = problems(project)
        if issues:
            raise ValueError("\n".join(issues))
    except (OSError, ValueError, subprocess.SubprocessError) as exc:
        print(exc, file=sys.stderr)
        return 1
    print("VPM packages restored.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
