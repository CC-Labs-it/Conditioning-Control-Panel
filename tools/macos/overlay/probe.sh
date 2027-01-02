#!/usr/bin/env bash
set -euo pipefail
export GIT_LFS_SKIP_SMUDGE=1
if [[ $# != 1 || -z $1 ]]; then
    echo 'Usage: bash tools/macos/overlay/probe.sh EVIDENCE_ROOT' >&2
    exit 2
fi
root=$(git rev-parse --show-toplevel)
sha=$(git rev-parse --verify HEAD)
src="$root/tools/macos/overlay"
out="$1/overlay"
[[ ! -L "$out" ]] || exit 2
mkdir -p "$out"
out=$(cd "$out" && pwd -P)
status="$out/status.txt"
scratch=
phase=platform
finish() {
    code=$?
    if [[ $phase == capture ]]; then
        echo 'result=capture-failed' >> "$status"
    elif (( code != 0 )); then
        echo "harness-error phase=$phase exit=$code" | tee -a "$status" >&2
    fi
    if [[ -n $scratch ]]; then rm -rf -- "$scratch"; fi
}
trap finish EXIT

os=$(uname -s)
arch=$(uname -m)
version=$(uname -r)
if [[ $os == Darwin ]]; then version=$(sw_vers -productVersion); fi
printf 'os=%s version=%s arch=%s sha=%s\n' "$os" "$version" "$arch" "$sha" > "$status"
if [[ $os != Darwin || $arch != arm64 ]] || (( ${version%%.*} < 15 )); then
    echo 'unsupported=requires-macOS-15-or-newer-arm64' | tee -a "$status"
    exit 0
fi

phase=tools
xcode-select -p >/dev/null
command -v dotnet >/dev/null
scratch=$(mktemp -d "${TMPDIR:-/tmp}/ccp-overlay.XXXXXXXX")
export CCP_USERDATA_DIR="$scratch/profile" DOTNET_CLI_HOME="$scratch/cli"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
mkdir -p "$CCP_USERDATA_DIR"

# Bound each process group, including child compilers. macOS has no stock timeout command.
bounded() {
    /usr/bin/python3 - "$@" <<'PY'
import os, signal, subprocess, sys
p = subprocess.Popen(sys.argv[2:], start_new_session=True, stdin=subprocess.DEVNULL)
try:
    result = p.wait(timeout=int(sys.argv[1]))
except subprocess.TimeoutExpired:
    os.killpg(p.pid, signal.SIGKILL)
    p.wait()
    sys.exit(124)
sys.exit(result if result >= 0 else 128 - result)
PY
}

phase=managed-build
bounded 120 dotnet build "$src/OverlayProbe.csproj" -c Release --disable-build-servers \
    -p:BaseIntermediateOutputPath="$scratch/obj/" -p:UseAppHost=false -o "$scratch/bin"
phase=native-build
bounded 30 xcrun clang -arch arm64 -mmacosx-version-min=15.0 -fobjc-arc -dynamiclib \
    -framework AppKit -framework CoreGraphics "$src/Window.m" -o "$scratch/bin/libOverlayWindow.dylib"
failed=0
for phase in regular accessory; do
    rc=0
    bounded 25 dotnet "$scratch/bin/OverlayProbe.dll" "$phase" "$out" "$sha" || rc=$?
    case $rc in
        0) grep -qx 'run=complete' "$out/$phase-$sha-"*.txt ;;
        3) echo "$phase capture-failed" | tee -a "$status" >&2; failed=1 ;;
        *) exit "$rc" ;;
    esac
done
if (( failed )); then phase=capture; exit 3; fi
echo 'harness=complete' >> "$status"
