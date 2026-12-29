#!/bin/bash
set +x
set -euo pipefail

# On Windows UBA invokes Bash inside Cygwin. Keep POSIX paths out of the native tools.
if [[ "${BUILDER_OS:-}" != WINDOWS || -z "${PROJECT_DIRECTORY:-}" || -z "${UCB_BUILD_NUMBER:-}" ]]; then
    echo 'Use the Windows Build Automation target with the repository root as project directory.' >&2
    exit 1
fi
if [[ -z "${AVATAR_UBA_PROJECT:-}" || "${PROJECT_GUID:-}" != "${AVATAR_UBA_PROJECT:-}" ||
      -z "${AVATAR_UBA_TARGET:-}" || "${TARGET_ID:-}" != "${AVATAR_UBA_TARGET:-}" ]]; then
    echo 'Unexpected Unity project or build target.' >&2
    exit 1
fi
cd "$(cygpath -au "$PROJECT_DIRECTORY")"
export PROJECT_DIRECTORY="$(cygpath -aw .)"
export MSYS2_ARG_CONV_EXCL='*'
powershell.exe -NoProfile -NonInteractive -File "$(cygpath -aw Tools/BuildAutomation/prepare.ps1)"

# UBA keeps this file open. Append through Cygwin to share the existing handle.
printf '%s\n' \
    'MEGA_FOLDER_LINK=' \
    'BOOTH_WORKER_URL=' \
    'CF_ACCESS_CLIENT_ID=' \
    'CF_ACCESS_CLIENT_SECRET=' \
    'TRITURBO_VPM_URL=' \
    'TRITURBO_VPM_HEADER=' \
    'AVATAR_RELEASE_BINDINGS=' \
    'AVATAR_OVERLAY_URI=' \
    'AVATAR_COMPANION_URI=' >> "$(cygpath -au "${DEVOPS_ENV:?Missing UBA environment file}")"
