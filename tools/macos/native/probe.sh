#!/usr/bin/env bash
# Run from the repository root after restoring CCP.Avalonia.
set -eu
export GIT_LFS_SKIP_SMUDGE=1
if [ "$#" -ne 1 ] || [ -z "$1" ]; then
    echo 'usage: bash tools/macos/native/probe.sh EVIDENCE_DIR' >&2
    exit 2
fi
# Avoid launching developer tool shims on a Mac without command line tools.
if [ "$(uname -s)" = Darwin ] && ! /usr/bin/xcode-select -p >/dev/null 2>&1; then
    echo 'S7 requires existing Apple command line tools' >&2
    exit 2
fi
exec python3 -I -B -S tools/macos/native/probe.py "$1"
