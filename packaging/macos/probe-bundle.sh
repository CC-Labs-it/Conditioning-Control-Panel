#!/usr/bin/env bash
# From the repository root on a clean Apple silicon runner with the .NET 10 SDK.
set -euo pipefail
export GIT_LFS_SKIP_SMUDGE=1
umask 077
if [[ $# != 1 || $1 != /* || ! -f packaging/macos/BundleProbe.csproj ]]; then
    echo 'Run bash packaging/macos/probe-bundle.sh "$RUNNER_TEMP/mac-evidence" from the repository root.' >&2
    exit 2
fi
if [[ $(uname -s) != Darwin || $(uname -m) != arm64 ]]; then
    echo 'Bundle probe requires native Apple silicon macOS 15+.' >&2
    exit 2
fi
exec python3 -I packaging/macos/probe_bundle.py "$1"
