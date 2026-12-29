"""Prepare a licensed checkout or a verified source export before opening Unity. Never run the SDK."""

import argparse
import os
from pathlib import Path
import subprocess
import sys
import tarfile
import zipfile

from Tools.AvatarRelease import bindings
from Tools.PublicProject import companion, verify
from Tools.UnityPackages import restore as imports
from Tools.UnityPackages.sources import MirrorError
from Tools.VpmPackages.restore import editor_open

ROOT = Path(__file__).resolve().parents[2]


class PackageError(ValueError):
    """Only fixed categories and process exit codes may appear here."""


def vpm(project, check):
    command = [sys.executable, "-B", "-X", "utf8", "-m", "Tools.VpmPackages.restore"]
    if check:
        command.append("--check")
    # vrc-get uses the operator's configured public and private VPM listings.
    hidden = {"MEGA_FOLDER_LINK", "BOOTH_WORKER_URL", "CF_ACCESS_CLIENT_ID", "CF_ACCESS_CLIENT_SECRET",
              "AVATAR_RELEASE_BINDINGS", "AVATAR_COMPANION_URI", "AVATAR_OVERLAY_URI",
              "UNITY_CACHE_KEY", "UNITY_EMAIL", "UNITY_PASSWORD", "UNITY_SERIAL", "UNITY_LICENSING_CONFIG",
              "TRITURBO_VPM_URL", "TRITURBO_VPM_HEADER",
              "UAM_PROJECT", "UAM_KEY_ID", "UAM_KEY_SECRET", "UAM_AGE_IDENTITY"}
    env = {k: v for k, v in os.environ.items() if k.upper() not in hidden}
    result = subprocess.run(command, cwd=project, env=env, stdin=subprocess.DEVNULL, capture_output=True)
    if result.returncode:
        # Never surface a private listing or header in a terminal, PR log or UBA output.
        from Tools.VpmPackages.ci import reason
        category = reason((result.stdout + result.stderr).decode("utf-8", errors="replace"))
        raise PackageError(f"VPM exited with status {result.returncode} ({category}). "
                           "Check the vrc-get installation and authorized listings.")


def prepare(project, *, booth=None, licensed=None, legacy=None, from_env=False, check=False, purchase_dir=None):
    project = project.resolve()
    if not check and editor_open(project):
        raise ValueError("Close Unity before preparing a project")
    public = (project / companion.PIN).exists()
    if public and not (project / ".git").exists():
        print("Verifying the standalone source file list.", flush=True)
        verify.check_contents(project)
    if not check:
        # Check identities before downloading any dependency. Never use account data from an asset mirror.
        print("Checking the local owner and target catalog.", flush=True)
        bindings.configuration(project, source=legacy, env=from_env)
        if public:
            print("Restoring private authoring inputs.", flush=True)
            companion.prepare(project, source=licensed, booth=booth)
        print("Installing VPM packages, restoring seeds and applying patches.", flush=True)
        vpm(project, False)
        print("Verifying BOOTH imports, sound copies and fitted inputs.", flush=True)
        imports.restore(project, booth=booth, licensed=licensed, cache=False, purchase_dir=purchase_dir)
        print("Binding local scenes and manifests.", flush=True)
        bindings.prepare(project, source=legacy, env=from_env)
    print("Rechecking installed inputs and identities locally.", flush=True)
    if public:
        companion.prepare(project, check=True)
    vpm(project, True)
    imports.restore(project, check=True)
    ids = bindings.prepare(project, check=True)
    print(f"Ready to open in Unity. Verified {len(ids)} bound targets. No SDK build or upload requested.")


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--booth-dir", type=Path, help="Local mirror containing the pinned BOOTH archives")
    parser.add_argument("--purchases-dir", type=Path, help="Find purchased files by SHA-256 without a vendor mirror")
    parser.add_argument("--licensed-project", type=Path,
                        help="Optional matching private checkout for authoring files and fitted inputs")
    source = parser.add_mutually_exclusive_group()
    source.add_argument("--bindings-from-project", type=Path, help="Migrate identities from your legacy checkout")
    source.add_argument("--bindings-from-env", action="store_true", help="Use protected AVATAR_RELEASE_BINDINGS")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--check", action="store_true", help="Read-only local recheck, without downloading anything")
    mode.add_argument("--preflight", action="store_true", help="List and check required inputs offline before setup")
    args = parser.parse_args(argv)
    try:
        if args.preflight:
            from Tools.PublicProject.preflight import inspect
            return inspect(ROOT, args)
        prepare(ROOT, booth=args.booth_dir, licensed=args.licensed_project, legacy=args.bindings_from_project,
                from_env=args.bindings_from_env, check=args.check, purchase_dir=args.purchases_dir)
    except (OSError, ValueError, TypeError, KeyError, tarfile.TarError, zipfile.BadZipFile,
            subprocess.SubprocessError) as exc:
        confidential = any(os.environ.get(key) for key in ("MEGA_FOLDER_LINK", "AVATAR_OVERLAY_URI",
                                                           "AVATAR_COMPANION_URI", "AVATAR_RELEASE_BINDINGS",
                                                           "BOOTH_WORKER_URL", "CF_ACCESS_CLIENT_ID",
                                                           "CF_ACCESS_CLIENT_SECRET", "GITHUB_ACTIONS",
                                                           "UCB_BUILD_NUMBER"))
        safe = isinstance(exc, (PackageError, MirrorError)) or isinstance(exc, ValueError) and not confidential
        reason = str(exc) if safe else type(exc).__name__
        print(f"Prepare failed: {reason}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
