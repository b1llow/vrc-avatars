import argparse
from pathlib import Path

from Tools.AvatarRelease import bindings
from Tools.unity_editor import resolve_editor, run_editor
from Tools.UnityPackages.lock import LOCK
from Tools.UnityPackages.restore import restore


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Run the Windows avatar release batch.", allow_abbrev=False)
    parser.add_argument("mode", choices=("Plan", "Prepare", "Test", "VerifyPending", "Publish"))
    parser.add_argument("--project", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--manifest", type=Path, default=Path("UserSettings/AvatarReleaseBatch.json"),
                        help="Manifest path, relative to the project or absolute")
    parser.add_argument("--editor", type=Path, help="Pinned Unity executable (defaults to UNITY_EXE or Unity Hub)")
    parser.add_argument("--booth-dir", type=Path, help="Local mirror of mega://booth/ for Prepare")
    parser.add_argument("--confirm-rights", action="store_true",
                        help="Confirm the SDK upload rights statement for this manifest")
    args = parser.parse_args(argv)
    if (args.mode == "Publish") != args.confirm_rights:
        parser.error("Publish requires --confirm-rights. Only Publish accepts it.")
    project = args.project.resolve()
    manifest = (project / args.manifest).resolve()
    if not manifest.is_file():
        parser.error(f"Manifest not found: {manifest}")
    if (project / bindings.SCENES).is_dir():
        try:
            if args.mode == "Prepare":
                bindings.prepare(project)
            if manifest in [(project / bindings.ROOT / (p + ".json")).resolve() for p in bindings.PROFILES]:
                if args.mode != "Plan":
                    parser.error("Use a private batch manifest with a fresh run name for this operation")
                bindings.prepare(project, check=True)
                manifest = project / bindings.PRIVATE / manifest.name
        except (KeyError, TypeError, ValueError, OSError) as exc:
            parser.error(str(exc))
    command = ["-executeMethod", "AvatarReleaseCommandLine.Run", "-avatarReleaseManifest", str(manifest),
               "-avatarReleaseMode", args.mode, "-logFile", "-"]
    if args.confirm_rights:
        command.append("-avatarReleaseConfirmRights")
    try:
        if args.mode == "Prepare" and (project / LOCK).is_file():
            restore(project, booth=args.booth_dir)
        return run_editor(resolve_editor(project, args.editor), project, command)
    except (ValueError, OSError) as exc:
        parser.error(str(exc))


if __name__ == "__main__":
    raise SystemExit(main())
