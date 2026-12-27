from collections.abc import Callable
import os
import re
import subprocess
from pathlib import Path


def project_version(project: Path) -> str:
    settings = (project / "ProjectSettings/ProjectVersion.txt").read_text(encoding="utf-8-sig")
    match = re.search(r"^m_EditorVersion: ([\w.]+)$", settings, re.MULTILINE)
    if not match:
        raise ValueError("Missing m_EditorVersion in ProjectSettings/ProjectVersion.txt")
    return match.group(1)


def resolve_editor(project: Path, override: Path | None = None) -> Path:
    version = project_version(project)
    hub = Path(os.environ.get("ProgramFiles", "C:/Program Files")) / "Unity/Hub/Editor"
    editor = Path(override or os.environ.get("UNITY_EXE") or hub / version / "Editor/Unity.exe").resolve()
    if not editor.is_file():
        raise FileNotFoundError(f"Set UNITY_EXE to Unity {version}. Editor missing at {editor}")
    if os.name == "nt":
        # Read the PE metadata without launching a potentially incompatible editor.
        result = subprocess.run(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
             "(Get-Item -LiteralPath $env:AVATAR_EDITOR_BINARY -ErrorAction Stop).VersionInfo.ProductVersion"],
            env={**os.environ, "AVATAR_EDITOR_BINARY": str(editor)}, capture_output=True, text=True,
        )
    else:
        result = subprocess.run([str(editor), "-version"], capture_output=True, text=True)
    actual = result.stdout.strip().partition("_")[0]
    if result.returncode or actual != version:
        raise ValueError(f"Expected Unity {version} at {editor}, found {actual or 'unknown version'}")
    return editor


def job_worker_count() -> int:
    """Leave one usable CPU for the runner and licensing client, with a minimum of one worker."""
    return max(1, (os.process_cpu_count() or 1) - 1)


def run_editor(editor: Path, project: Path, args: list[str], *, progress: Callable[[], None] | None = None,
               background: bool = False) -> int:
    project = project.resolve()
    command = [str(editor), "-batchmode", "-projectPath", str(project),
               "-buildTarget", "Win64", "-force-d3d11", *args]
    # Import-time Editor scripts should not inherit credentials used only for downloading packages.
    private = {"MEGA_FOLDER_LINK", "BOOTH_WORKER_URL", "CF_ACCESS_CLIENT_ID", "CF_ACCESS_CLIENT_SECRET",
               "TRITURBO_VPM_URL", "TRITURBO_VPM_HEADER",
               "AVATAR_RELEASE_BINDINGS", "AVATAR_OVERLAY_URI", "AVATAR_COMPANION_URI", "UNITY_CACHE_KEY",
               "UAM_PROJECT", "UAM_KEY_ID", "UAM_KEY_SECRET", "UAM_AGE_IDENTITY"}
    options = {"cwd": project}
    if background and os.name == "nt":
        options["creationflags"] = subprocess.BELOW_NORMAL_PRIORITY_CLASS
        workers = job_worker_count()
        command.extend(["-job-worker-count", str(workers)])
        print(f"Unity job workers: {workers}", flush=True)
    if private.intersection(os.environ):
        options["env"] = {k: v for k, v in os.environ.items() if k not in private}
    if progress is None:
        return subprocess.run(command, **options).returncode
    with subprocess.Popen(command, **options) as process:
        while True:
            try:
                return process.wait(timeout=10)
            except subprocess.TimeoutExpired:
                progress()
