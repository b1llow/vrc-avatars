"""Provision the private listing on a disposable Windows runner without logging credentials."""

import os
from pathlib import Path
import re
import subprocess
import sys

from Tools.VpmPackages.restore import PATCHES


def reason(message):
    # Emit only fixed labels, known patch names and status codes. vrc-get diagnostics may include private URLs.
    for name in PATCHES:
        if re.search(re.escape(name) + r": (does not apply|not applied|patch file missing|git)", message):
            return "patch " + name
    for pattern, label in (
        (r"\b(?:401|403)\b|forbidden|unauthorized", "access denied"),
        (r"\b404\b|not found on server", "resource missing"),
        (r"\b429\b|rate limit", "rate limited"),
        (r"\b(?:502|503|504)\b", "upstream unavailable"),
        (r"certificate|tls|SSL", "certificate validation"),
        (r"dns|resolve host|timed out|network|connect error", "network"),
        (r"already exists|duplicat", "duplicate listing"),
        (r"invalid .*(?:header|url)|failed to parse header", "listing format"),
        (r"Restore runs in a Git checkout", "missing .git"),
        (r"vpm-manifest.json locks|not found in any|not found.*package", "package version"),
        (r"FileNotFoundError|WinError 2|not recognized", "missing executable or file"),
        (r"PermissionError|Access is denied|Permission denied", "filesystem permissions"),
        (r"UnicodeEncodeError|UnicodeDecodeError", "encoding"),
        (r"no space|disk full", "disk space"),
        (r"python.*module|ModuleNotFoundError", "Python module"),
    ):
        if re.search(pattern, message, re.IGNORECASE):
            return label
    return "unclassified tool error"


def run(stage, command):
    print(f"VPM: {stage}", flush=True)
    try:
        result = subprocess.run(command, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, timeout=900)
    except (OSError, subprocess.TimeoutExpired) as error:
        # Exceptions can contain the entire command, including private request headers.
        raise RuntimeError(f"VPM: {stage}: {type(error).__name__}") from None
    if result.returncode:
        detail = reason(result.stdout.decode("utf-8", errors="replace"))
        raise RuntimeError(f"VPM: {stage}: exit {result.returncode}, {detail}")


def main():
    url = os.environ.pop("TRITURBO_VPM_URL", "")
    header = os.environ.pop("TRITURBO_VPM_HEADER", "")
    if not url.startswith("https://") or not header or any(c in url + header for c in "\r\n\0"):
        raise RuntimeError("Expected a private HTTPS listing and its single-line request header")
    vrc = Path(os.environ["RUNNER_TEMP"]) / "vrc-get.exe"
    run("register private listing", [str(vrc), "repo", "add", url, "--header", header])
    restore = [sys.executable, "-B", "-X", "utf8", "-m", "Tools.VpmPackages.restore"]
    run("install locked packages and apply patches", restore)
    run("verify versions, patches and seeded GUIDs", [*restore, "--check"])
    print("VPM packages restored and verified.", flush=True)


if __name__ == "__main__":
    try:
        main()
    except RuntimeError as error:
        print(str(error), file=sys.stderr)
        sys.exit(1)
