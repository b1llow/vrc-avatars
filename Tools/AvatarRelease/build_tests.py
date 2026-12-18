"""Build audited Windows avatars sequentially. Never publish or install in VRChat."""

import argparse
from contextlib import contextmanager
from dataclasses import dataclass
from itertools import batched
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

from Tools.AvatarRelease import bindings
from Tools.GuidanceChecks.repository import logical_id
from Tools.PublicProject import companion
from Tools.unity_editor import resolve_editor, run_editor
from Tools.UnityPackages.restore import PROJECT, restore
from Tools.VpmPackages.restore import editor_open, problems


PROFILES = bindings.PROFILES
CI_BATCHES = 4
WINDOWS_ACCESS_VIOLATION = 3221225477
UNITY_NATIVE_FAILURE = 3758096385


@dataclass(frozen=True)
class Case:
    profile: str
    target: dict

    @property
    def key(self):
        return self.target["key"]

    @property
    def model(self):
        return self.profile.split("-")[0]


def catalog(project: Path) -> list[Case]:
    records = bindings.catalog(project)
    withheld = companion.declared(project)
    for scene, key, count in bindings.plans(records):
        if withheld:
            if bindings.template(scene).as_posix() not in withheld:
                raise ValueError(f"Missing private template pin for {key}")
        else:
            bindings.checked_template(project, scene, key, count)
    return [Case(profile, dict(entry, blueprintId=logical_id(entry["key"]))) for profile, entry in records]


def affected(paths) -> set[str]:
    models = set()
    for path in paths:
        if path.lower().endswith((".md", ".rst")) or path.startswith((".github/screenshots/", "Docs/")):
            continue
        match = re.match(r"Assets/_Project/(Selestia|Shinano)(?:/|\.meta$)", path)
        if match:
            models.add(match[1].lower())
        else:
            return {"selestia", "shinano"}
    return models


def select(cases: list[Case], names: str) -> list[Case]:
    requested = {name.strip().lower() for name in names.split(",")}
    unknown = requested - {"all", "selestia", "shinano"} - {c.key.lower() for c in cases}
    if unknown:
        raise ValueError("Unknown build test targets: " + ", ".join(sorted(unknown)))
    return [c for c in cases if {"all", c.model, c.key.lower()} & requested]


def plan(project: Path, targets: str, base: str | None) -> list[Case]:
    cases = catalog(project)
    if base:
        if not re.fullmatch("[a-f0-9]{40}", base):
            raise ValueError("Expected a base commit SHA")
        # Include both ends of renames. A force-pushed, unavailable base requires a full build.
        result = subprocess.run(["git", "diff", "--no-renames", "--name-only", "-z", base, "HEAD", "--"],
                                cwd=project, capture_output=True)
        if result.returncode == 0:
            models = affected(s.decode() for s in result.stdout.split(b"\0") if s)
            cases = [c for c in cases if c.model in models]
    return select(cases, targets) if cases else []


def ci_batches(cases: list[Case]) -> list[str]:
    """Group Actions steps for reporting without limiting how many avatars can run."""
    size = max(1, (len(cases) + CI_BATCHES - 1) // CI_BATCHES)
    return [",".join(case.key for case in group) for group in batched(cases, size)]


def memory_status() -> str:
    if os.name != "nt":
        return ""
    import ctypes

    class MemoryStatus(ctypes.Structure):
        _fields_ = [("length", ctypes.c_uint32), ("load", ctypes.c_uint32)] + [
            (name, ctypes.c_uint64) for name in ("physical", "free", "commit", "available",
                                                "virtual", "free_virtual", "extended")]

    status = MemoryStatus()
    status.length = ctypes.sizeof(status)
    if not ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status)):
        return ""
    return f" | {status.free / 1024**3:.1f} GiB RAM available | {status.available / 1024**3:.1f} GiB commit available"


class BuildLog:
    """Keep only receipts and progress markers. Never forward a raw Unity log to Actions."""

    def __init__(self, path: Path):
        self.path = path
        self.offset = 0
        self.lines = []
        self.started = self.last_report = time.monotonic()
        self.phase = "Editor startup and import"
        self.import_seconds = None
        self.imports = 0
        self.diagnostics = set()

    def import_progress(self, line: bytes) -> None:
        if line.startswith(b"[Package Manager] Connected"):
            self.phase = "Resolving UPM packages"
        elif line.startswith(b"[ScriptCompilation] Requested"):
            self.phase = "Compiling scripts"
        elif line.startswith(b"Start importing "):
            self.imports += 1
            self.phase = f"Importing assets ({self.imports:,} started)"
        elif line.startswith(b"Asset Pipeline Refresh (id="):
            refresh = re.search(rb"Total: (\d+(?:\.\d+)?) seconds - Initiated by InitialRefreshV2\(", line)
            if refresh:
                self.import_seconds = float(refresh[1])
                print(f"Unity initial asset refresh: {self.import_seconds:.1f} s (imports started: {self.imports:,})",
                      flush=True)
                self.phase = "Initial refresh complete"

    def update(self):
        now = time.monotonic()
        if now - self.last_report >= 120:
            free = shutil.disk_usage(self.path.parent).free / 1024**3
            print(f"Unity {int(now - self.started)}s | {self.phase} | "
                  f"{self.offset:,} log bytes | {free:.1f} GiB free{memory_status()}", flush=True)
            self.last_report = now
        try:
            with self.path.open("rb") as stream:
                stream.seek(self.offset)
                for line in stream:
                    if not line.endswith(b"\n"):
                        break
                    self.offset += len(line)
                    if b"Could not allocate memory" in line or b"System out of memory" in line:
                        self.diagnostics.add("memory allocation failed")
                    if b"OutOfMemoryException:" in line:
                        self.diagnostics.add("managed memory exhausted")
                    if b"DXGI_ERROR_DEVICE" in line:
                        self.diagnostics.add("graphics device error")
                    if line.lstrip().startswith(b"Shader error in "):
                        self.diagnostics.add("shader compiler error")
                    if b"error CS" in line:
                        self.diagnostics.add("C# compiler error")
                    if self.import_seconds is None and not self.lines:
                        self.import_progress(line)
                    if not line.startswith(b"AVATAR_"):
                        continue
                    marker = line.decode("utf-8", errors="replace").rstrip()
                    if re.fullmatch(r"AVATAR_BUILD_TEST_(?:BEGIN|PASS|FAIL|BYTES) [\w-]+(?: \d+)?", marker):
                        self.phase = marker
                        print(marker, flush=True)
                    if marker.startswith(("AVATAR_BUILD_TEST_", "AVATAR_BATCH ", "AVATAR_RELEASE_CLI_")):
                        self.lines.append(marker)
        except (FileNotFoundError, PermissionError):
            # Editor startup can briefly hold the file exclusively.
            return


def evidence(folder: Path, cases: list[Case], log: str) -> list[dict]:
    results = []
    for case in cases:
        key = case.key
        status = "not run"
        elapsed = size = None
        if f"AVATAR_BUILD_TEST_BEGIN {key}\n" in log:
            status = "failed"
            end = re.search(rf"^AVATAR_BUILD_TEST_(PASS|FAIL) {key} (\d+)$", log, re.M)
            exported = re.search(rf"^AVATAR_BUILD_TEST_BYTES {key} (\d+)$", log, re.M)
            if end:
                elapsed = int(end[2])
            if exported:
                size = int(exported[1])
            state = folder / "state" / key / "state.json"
            if (end and end[1] == "PASS" and size and state.is_file()
                    and f"AVATAR_BATCH {key} {key} PUBLISH_BUILD_VERIFIED\n" in log):
                targets = json.loads(state.read_text(encoding="utf-8-sig"))["targets"]
                if (len(targets) == 1 and targets[0]["key"] == key
                        and targets[0]["blueprintId"] == case.target["blueprintId"]
                        and targets[0]["preparedForUpload"] is True and not targets[0].get("attempt")):
                    status = "passed"
        results.append(dict(key=key, status=status, milliseconds=elapsed, bytes=size))
    return results


def summarize(rows: list[dict]) -> None:
    lines = ["### Windows avatar build tests", "", "| Avatar | Build and audit | Size | Time |", "|---|---|---:|---:|"]
    for row in rows:
        size = f"{row['bytes'] / 1024**2:.1f} MiB" if row["bytes"] else "—"
        time = f"{row['milliseconds'] / 1000:.1f} s" if row["milliseconds"] is not None else "—"
        lines.append(f"| {row['key']} | {row['status']} | {size} | {time} |")
    report = "\n".join(lines) + "\n"
    print(report, flush=True)
    if os.getenv("GITHUB_STEP_SUMMARY"):
        with Path(os.environ["GITHUB_STEP_SUMMARY"]).open("a", encoding="utf-8") as stream:
            stream.write(report)


GRAPHICS = "ProjectSettings/ProjectSettings.asset"
# The SDK serializes constraint state and graphics settings when saving a fresh test scene.
# Scope the cached group to the VRC constraint script also recognized by AuthoringScenes.cs.
CONSTRAINT = b"  m_Script: {fileID: 1116338486, guid: 58e2f01a24261a14cb82e6d3399e8b16, type: 3}"


def sdk_serialization(name, source):
    """Predict only known Editor writes. Every other source byte must match."""
    if name == GRAPHICS:
        return re.sub(rb"(?m)^(  - m_BuildTarget: iOSSupport\r?\n    m_APIs: 10000000\r?\n    m_Automatic: )1(?=\r?$)",
                      rb"\g<1>0", source)
    if b"  cachedExecutionGroupIndex: -1" not in source:
        return source
    documents = source.split(b"\n--- !u!")
    for i, doc in enumerate(documents):
        if doc.startswith(b"114 &") and CONSTRAINT in doc.splitlines():
            documents[i] = re.sub(rb"(?m)^  cachedExecutionGroupIndex: -1(?=\r?\n  latestValidExecutionGroupIndex: 0\r?$)",
                                  b"  cachedExecutionGroupIndex: 0", doc)
    return b"\n--- !u!".join(documents)


def known_editor_write(name, original, current):
    expected = sdk_serialization(name, original)
    if current == expected:
        return True
    if name != GRAPHICS:
        return False
    # VRC EnvConfig sets the legacy clamp on. Avatar Optimizer turns it off two Editor
    # updates after a reload. Either value can reach disk at shutdown, with or without iOS changes.
    clamp = rb"(?m)^  legacyClampBlendShapeWeights: [01](?=\r?$)"
    if len(re.findall(clamp, original)) != 1:
        return False
    for variant in (original, expected):
        toggled = re.sub(clamp, lambda m: m[0][:-1] + (b"1" if m[0].endswith(b"0") else b"0"), variant)
        if current == toggled:
            return True
    return False


class InputChanged(ValueError):
    """Stop the entire batch before a later Editor can overwrite an unrecognized change."""


@contextmanager
def preserve_test_inputs(project, cases):
    """Keep a fresh SDK build repeatable without accepting edited scenes or discarding user changes."""
    saved = {}
    for name in [GRAPHICS, *(bindings.scene_path(case.target) for case in cases)]:
        path = bindings.local_path(project, name)
        if path.is_file():
            saved[name] = path.read_bytes()
    try:
        yield
    finally:
        for name, original in saved.items():
            path = bindings.local_path(project, name)
            current = path.read_bytes()
            if current == original:
                continue
            if not known_editor_write(name, original, current) or editor_open(project):
                raise InputChanged(f"Unexpected Editor changes preserved in {name}")
            # Restore only the pre-build bytes. Recheck immediately before replacing the file.
            scratch = bindings.local_path(project, "Builds/AvatarBuildTests")
            scratch.mkdir(parents=True, exist_ok=True)
            with tempfile.TemporaryDirectory(dir=scratch) as temp:
                staged = Path(temp) / "original"
                staged.write_bytes(original)
                if editor_open(project) or bindings.local_path(project, name).read_bytes() != current:
                    raise InputChanged(f"Concurrent edit preserved in {name}")
                staged.replace(path)


def launch(exe, project: Path, folder: Path, args: list[str], background: bool):
    """Once only, reopen the imported project after a native crash before any SDK code ran."""
    for name in ("Editor.log", "Editor-retry.log"):
        progress = BuildLog(folder / name)
        print(f"Editor log: {progress.path}", flush=True)
        code = run_editor(exe, project, [*args, "-logFile", str(progress.path)],
                          progress=progress.update, background=background)
        progress.update()
        if not code and progress.diagnostics.intersection({"shader compiler error", "C# compiler error"}):
            # A successful SDK receipt alone does not guarantee that Unity compiled every pass.
            code = 1
        if code and progress.diagnostics:
            print("Unity diagnostics: " + ", ".join(sorted(progress.diagnostics)), flush=True)
        # A cold import can leave a usable database even if the Editor terminates while
        # finalizing the refresh. Only the explicit import pass may retry this second code.
        importing = "-quit" in args and progress.imports > 0
        cold_failure = code == UNITY_NATIVE_FAILURE and importing
        if (not (code == WINDOWS_ACCESS_VIOLATION or cold_failure) or not background or name != "Editor.log"
                or not progress.offset or progress.lines or (folder / "state").exists()
                or (progress.diagnostics and not importing)
                or progress.diagnostics.intersection({"C# compiler error", "graphics device error", "shader compiler error"})
                or not (project / "Library/ArtifactDB").is_file() or editor_open(project)):
            return code, progress
        print(f"::warning::Unity exited with {code} before SDK startup. Retrying once with the existing Library.",
              flush=True)


def new_test_folder(root: Path) -> Path:
    # The verified SDK nests two more GUIDs under this path. Reserve the run directory
    # atomically with a short name so the Windows Editor can still open avatar.buildreport.
    root.mkdir(parents=True, exist_ok=True)
    return Path(tempfile.mkdtemp(prefix="", dir=root))


def run(project, cases, editor, booth, *, background=False, import_only=False, isolate=False):
    if editor_open(project):
        raise ValueError("Close Unity or choose an isolated project")
    issues = problems(project)
    if issues:
        raise ValueError("Restore VPM packages first:\n" + "\n".join(issues))
    restore(project, booth=booth)
    exe = resolve_editor(project, editor)
    root = project / "Builds/AvatarBuildTests"
    if import_only:
        folder = new_test_folder(root)
        started = time.monotonic()
        with preserve_test_inputs(project, []):
            code, _ = launch(exe, project, folder, ["-quit"], background)
        if code or not (project / "Library/ArtifactDB").is_file():
            print(f"Unity import failed (exit {code}).", file=sys.stderr)
            return 1
        print(f"Imported project in {time.monotonic() - started:.1f} s.", flush=True)
        return 0
    rows = []
    passed = True
    groups = ([case] for case in cases) if isolate else [cases]
    for group in groups:
        if isolate:
            print(f"Starting independent Editor for {group[0].key}", flush=True)
        if editor_open(project):
            raise ValueError("The previous Editor has not released the project")
        try:
            ok, result = export_group(exe, project, root, group, background)
        except InputChanged:
            raise
        except (OSError, ValueError, KeyError) as exc:
            if not isolate:
                raise
            print(f"Failed to build or read receipts for {group[0].key} ({type(exc).__name__})", flush=True)
            ok, result = False, [dict(key=group[0].key, status="failed", milliseconds=None, bytes=None)]
        passed = passed and ok
        rows.extend(result)
    summarize(rows)
    return 0 if passed else 1


def export_group(exe, project, root, cases, background):
    folder = new_test_folder(root)
    for case in cases:
        doc = dict(run=case.key, profile=case.profile, targets=[case.target])
        (folder / f"{case.key}.json").write_text(json.dumps(doc, ensure_ascii=False), encoding="utf-8")
    args = ["-executeMethod", "AvatarReleaseCommandLine.Run", "-avatarReleaseManifest", str(folder),
            "-avatarReleaseMode", "Prepare", "-avatarReleaseBuildTests"]
    with preserve_test_inputs(project, cases):
        code, progress = launch(exe, project, folder, args, background)
    log = "\n".join(progress.lines) + "\n"
    rows = evidence(folder, cases, log)
    passed = (code == 0 and "AVATAR_RELEASE_CLI_COMPLETE Prepare" in progress.lines
              and all(r["status"] == "passed" for r in rows))
    if not passed:
        for row in rows:
            if row["status"] == "passed" and (code or len(rows) == 1):
                row["status"] = "failed"
    (folder / "results.json").write_text(json.dumps({"passed": passed, "targets": rows, "exitCode": code}, indent=2),
                                         encoding="utf-8")
    if not passed:
        print(f"Unity exited with {code}. Inspect the Editor log for missing or failed cases.", file=sys.stderr)
    return passed, rows


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--targets", default="all", help="all, selestia, shinano or comma-separated catalog keys")
    parser.add_argument("--base", help="Limit to models affected since this commit")
    parser.add_argument("--plan", action="store_true", help="Only check identities and select cases")
    parser.add_argument("--import-only", action="store_true", help="Warm the Unity Library without running SDK tests")
    parser.add_argument("--isolate", action="store_true", help="Launch a fresh Editor for each avatar")
    parser.add_argument("--background", action="store_true",
                        help="Use below-normal Windows priority and leave one CPU for the runner")
    parser.add_argument("--editor", type=Path)
    parser.add_argument("--project", type=Path, default=PROJECT)
    parser.add_argument("--booth-dir", type=Path)
    args = parser.parse_args(argv)
    project = args.project.resolve()
    try:
        cases = plan(project, args.targets, args.base)
        names = ",".join(c.key for c in cases)
        print(f"Selected {len(cases)} avatars: {names}", flush=True)
        if args.plan:
            if os.getenv("GITHUB_OUTPUT"):
                with Path(os.environ["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as output:
                    output.write(f"targets={names}\n")
                    for n, group in enumerate(ci_batches(cases), 1):
                        output.write(f"batch{n}={group}\n")
            return 0
        if cases:
            if (project / companion.PIN).exists():
                companion.prepare(project, check=True)
            ids = bindings.prepare(project)
            cases = [Case(case.profile, dict(case.target, blueprintId=ids[case.key])) for case in cases]
        return run(project, cases, args.editor, args.booth_dir, background=args.background,
                   import_only=args.import_only, isolate=args.isolate) if cases else 0
    except (OSError, KeyError, ValueError) as exc:
        print(f"Avatar build tests failed: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
