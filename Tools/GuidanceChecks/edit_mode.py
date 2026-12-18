"""Run a Selestia Edit Mode check in the project's pinned Windows editor."""

import argparse
from dataclasses import dataclass
import json
from pathlib import Path
import re
import subprocess
import sys
import time

from Tools.unity_editor import project_version, resolve_editor, run_editor
from Tools.VpmPackages.restore import RESTORE, problems as package_problems


@dataclass(frozen=True)
class Check:
    method: str
    menu: str
    report: str
    success: str
    timeout: int = 300


CHECKS = {
    "face": Check("SelestiaFaceTrackingValidation.Run", "Tools/Selestia/Validate Face Tracking and Expressions",
                  "Selestia-face-validation.txt",
                  "SELESTIA_FACE_VALIDATION_PASS"),
    "wardrobe": Check("SelestiaWardrobeValidation.Validate", "Selestia/Validate Wardrobe", "Selestia-wardrobe-validation.txt",
                      "WARDROBE_VALIDATION_PASS"),
    "nocturne": Check("SelestiaNocturneValidation.Validate", "Selestia/Validate Nocturne Wardrobe", "Selestia-nocturne-validation.txt",
                      "NOCTURNE_VALIDATION_PASS"),
    "flight": Check("SelestiaFlightChecks.Verify", "Selestia/Flight/Verify local build",
                    "flight-checks.txt", r"PASS [1-9]\d* local checks\..*"),
    # Five Selestia and four Shinano builds include texture compression and face tracking.
    "nade": Check("SelestiaNadeSystemChecks.Verify", "Selestia/Validate NadeSystem Build",
                  "Selestia-nade-validation.txt", r"SELESTIA_NADE_BUILD_PASS avatars=9", timeout=3600),
}


def check_hydration(project: Path) -> None:
    paths = subprocess.check_output(["git", "ls-files", "-z"], cwd=project)
    attributes = subprocess.check_output(["git", "check-attr", "--stdin", "-z", "filter"],
                                         input=paths, cwd=project)
    fields = iter(attributes.rstrip(b"\0").split(b"\0"))
    for raw, _, value in zip(fields, fields, fields):
        if value != b"lfs":
            continue
        path = project / raw.decode("utf-8")
        with path.open("rb") as asset:
            if asset.read(43).startswith(b"version https://git-lfs.github.com/spec/v1"):
                raise ValueError(f"Run git lfs pull to hydrate {raw.decode('utf-8')}")


def check_packages(project: Path) -> None:
    issues = package_problems(project)
    if issues:
        raise ValueError("\n".join([*issues, RESTORE]))


def stamp(path: Path) -> tuple[int, int, int] | None:
    try:
        stat = path.stat()
        return stat.st_ino, stat.st_mtime_ns, stat.st_size
    except FileNotFoundError:
        return None


def command(project: Path, action: str, *args: str, timeout: int = 300) -> dict:
    result = subprocess.run(["unity", "command", "--project-path", str(project), "--result-only",
                             "--no-log-proxy", "--timeout", str(timeout), action, *args],
                            capture_output=True, encoding="utf-8", errors="replace", timeout=timeout + 10)
    if result.returncode:
        raise subprocess.CalledProcessError(result.returncode, action, output=result.stderr or result.stdout)
    payload = json.loads(result.stdout)
    if not isinstance(payload, dict):
        raise ValueError(f"Unexpected Unity Pipeline response for {action}")
    return payload


def verify_open_target(project: Path, version: str, status: dict) -> None:
    if (not status.get("projectPath") or Path(status["projectPath"]).resolve() != project
            or status.get("unityVersion") != version or status.get("role") != "main"):
        raise ValueError("The connected main Editor must match this project and its pinned Unity version")
    if status.get("playMode") != "stopped":
        raise ValueError("Stop Play Mode before running Edit Mode checks")


def refresh_open(project: Path) -> None:
    version = project_version(project)
    verify_open_target(project, version, command(project, "editor status"))
    command(project, "script recompile")  # Calls AssetDatabase.Refresh() in the open Editor.
    deadline = time.monotonic() + 180
    last_error = ""
    while time.monotonic() < deadline:
        try:
            compile_state = command(project, "script recompile_status")
            status = command(project, "editor status")
        except subprocess.CalledProcessError as exc:
            # A domain reload temporarily tears down Pipeline's server.
            last_error = str(exc.output).strip()
            time.sleep(1)
            continue
        verify_open_target(project, version, status)
        if compile_state.get("failed") or compile_state.get("errors"):
            raise ValueError(f"Editor compilation failed: {compile_state.get('errors')}")
        if (compile_state.get("status") in {"up_to_date", "completed"}
                and compile_state.get("failed") is False and compile_state.get("compilationFailed") is False
                and status.get("status") == "ready" and status.get("compiling") is False
                and status.get("domainReloadInProgress") is False):
            return
        time.sleep(1)
    raise ValueError(f"Editor did not finish refreshing and compiling within 180 seconds. {last_error}")


def run_check(project: Path, editor: Path | None, name: str) -> None:
    check = CHECKS[name]
    path = project / check.report
    before = stamp(path)
    if editor is None:
        command(project, "editor invoke_menu", "--path", check.menu, timeout=check.timeout)
    else:
        log = project / "Logs" / f"{name}-validation.log"
        log.parent.mkdir(exist_ok=True)
        code = run_editor(editor, project, ["-quit", "-executeMethod", check.method, "-logFile", str(log)])
        if code:
            raise ValueError(f"{check.method} exited {code}. See {log.relative_to(project)}")
    if stamp(path) == before or not path.is_file():
        raise ValueError(f"{check.method} produced no fresh {check.report}")
    lines = path.read_text(encoding="utf-8-sig").strip().splitlines()
    if (not lines or not re.fullmatch(check.success, lines[-1])
            or any(line.startswith(("FAIL ", "EXCEPTION ")) for line in lines)):
        raise ValueError(f"{check.method} failed. See {check.report}")
    print(f"{name}: {lines[-1]}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checks", choices=CHECKS, nargs="+")
    parser.add_argument("--base", default="HEAD", help="Git base for SDK upgrade checks")
    target = parser.add_mutually_exclusive_group()
    target.add_argument("--editor", type=Path)
    target.add_argument("--open", action="store_true", help="refresh and validate the open Editor through Unity Pipeline")
    args = parser.parse_args()
    project = Path(__file__).resolve().parents[2]
    try:
        if (project / ".git").exists():  # Linked worktrees have a .git file.
            check_hydration(project)
            check_packages(project)
            subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-File",
                            str(Path(__file__).with_name("sdk_upgrade.ps1")),
                            "-Project", str(project), "-Base", args.base], check=True)
        else:
            print("Standalone project: Git hydration and SDK history checks skipped.")
        editor = None if args.open else resolve_editor(project, args.editor)
        if args.open:
            refresh_open(project)
        for name in args.checks:
            run_check(project, editor, name)
    except (OSError, ValueError, subprocess.SubprocessError) as exc:
        print(getattr(exc, "output", None) or exc, file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
