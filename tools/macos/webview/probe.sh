#!/usr/bin/env bash
set -euo pipefail
export GIT_LFS_SKIP_SMUDGE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
if [[ $# != 1 || -z "$1" ]]; then
    echo "Expected the evidence directory" >&2
    exit 2
fi
exec python3 -I -B tools/macos/webview/run.py "$1"
