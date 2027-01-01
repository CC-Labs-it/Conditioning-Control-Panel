#!/usr/bin/env bash
set -euo pipefail
export GIT_LFS_SKIP_SMUDGE=1
if [[ $# != 1 || -z ${1:-} ]]; then
    echo 'Usage: bash tools/macos/video/probe.sh EVIDENCE_DIR' >&2
    exit 2
fi
if [[ $(uname -s) != Darwin || $(uname -m) != arm64 ]]; then
    echo 'Video probe requires an Apple silicon Mac running macOS 15 or later.' >&2
    exit 2
fi
# Avoid triggering the Command Line Tools installation prompt on an unprepared host.
if ! /usr/bin/xcode-select -p >/dev/null 2>&1; then
    echo 'Missing Command Line Tools.' >&2
    exit 1
fi
exec python3 -I -B tools/macos/video/probe.py "$1"
