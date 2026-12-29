#!/bin/bash
set +x
set -euo pipefail

# UBA's Editor has now exited. Reuse its imported Library and installed Editor for one SDK export.
if [[ "${BUILDER_OS:-}" != WINDOWS || -z "${AVATAR_UBA_PROJECT:-}" || "${PROJECT_GUID:-}" != "${AVATAR_UBA_PROJECT:-}" ||
      -z "${AVATAR_UBA_TARGET:-}" || "${TARGET_ID:-}" != "${AVATAR_UBA_TARGET:-}" || ! "${UCB_BUILD_NUMBER:-}" =~ ^[0-9]+$ ]]; then
    echo 'Unexpected Windows build target.' >&2
    exit 1
fi
unset MEGA_FOLDER_LINK BOOTH_WORKER_URL CF_ACCESS_CLIENT_ID CF_ACCESS_CLIENT_SECRET TRITURBO_VPM_URL TRITURBO_VPM_HEADER AVATAR_RELEASE_BINDINGS AVATAR_OVERLAY_URI AVATAR_COMPANION_URI
cd "$(cygpath -au "${PROJECT_DIRECTORY:?Missing checkout}")"
python="./Builds/BuildAutomation/$UCB_BUILD_NUMBER/python/python.exe"
if [[ ! -f "$python" ]]; then
    echo 'The pre-build hook did not complete for this build number.' >&2
    exit 1
fi
editor="$(cygpath -aw "${UNITY_EXE:?Missing UBA Editor}")"
export MSYS2_ARG_CONV_EXCL='*'
echo 'Starting the audited Win64 SDK export of ShinanoOptimized'
"$python" -B -X utf8 -m Tools.AvatarRelease.build_tests --editor "$editor" --targets ShinanoOptimized
echo "UBA_AVATAR_VERIFIED ShinanoOptimized $UCB_BUILD_NUMBER"
