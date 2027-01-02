#!/usr/bin/env bash
# Explicitly invoked on a hosted branch build only. No ordinary probe discovery.
set -euo pipefail
umask 077
if [[ $# != 1 || ( ${1:-} != --off-on && ${1:-} != --on-off ) ||
      ${CI:-} != true || ${GITHUB_ACTIONS:-} != true || ${RUNNER_ENVIRONMENT:-} != github-hosted ||
      ${RUNNER_OS:-} != macOS || ${RUNNER_ARCH:-} != ARM64 ||
      ${GITHUB_REPOSITORY:-} != CC-Labs-it/Conditioning-Control-Panel ||
      ${GITHUB_REF:-} != refs/heads/* ||
      ( ${GITHUB_EVENT_NAME:-} != workflow_dispatch && ${GITHUB_EVENT_NAME:-} != push ) ]]; then
    echo 'Requires an explicit --off-on or --on-off hosted Mac branch trial.' >&2
    exit 2
fi
[[ $(uname -m) == arm64 && ${RUNNER_TEMP:-} == /* ]]
os=$(/usr/bin/sw_vers -productVersion)
[[ $os =~ ^[0-9]+(\.[0-9]+)*$ ]] && (( ${os%%.*} >= 15 )) || exit 2
/usr/bin/xcode-select -p >/dev/null
[[ -x /usr/bin/sandbox-exec ]]
src=tools/macos/cadence
export GIT_LFS_SKIP_SMUDGE=1 GIT_NO_LAZY_FETCH=1
git ls-files --error-unmatch "$src"/{measure.sh,VisibleCadence.csproj,Program.cs,Activity.m} >/dev/null
git diff --quiet HEAD -- "$src" CCP.Avalonia CCP.Core
sha=$(git rev-parse --verify HEAD)
[[ $sha =~ ^[0-9a-f]{40}$ ]]
work=$(mktemp -d "$RUNNER_TEMP/cadence.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
export NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}" NUGET_CERT_REVOCATION_MODE=offline
export DOTNET_CLI_HOME="$work/cli" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false
export DOTNET_EnableDiagnostics=0 CCP_FRAME_STATS=0 CCP_CADENCE_TRIAL=static-tile
export HOME="$work/home"
mkdir "$HOME" "$DOTNET_CLI_HOME"
echo '<configuration><packageSources><clear /></packageSources></configuration>' > "$work/NuGet.Config"

# No managed restore sources, diagnostics in scratch only, no network for either build or run.
bounded() {
    /usr/bin/perl -e 'alarm shift; exec { $ARGV[0] } @ARGV or die "exec failed\n"' "$1" \
        /usr/bin/sandbox-exec -p '(version 1) (allow default) (deny network*)' "${@:2}"
}
if ! bounded 240 dotnet build "$src/VisibleCadence.csproj" -c Release --artifacts-path "$work/build" \
    --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false \
    -p:RestoreConfigFile="$work/NuGet.Config" >"$work/build.log" 2>&1; then
    echo 'Cadence build failed. Check the offline package cache and toolchain.' >&2
    exit 2
fi
bin="$work/build/bin/VisibleCadence/release"
[[ -x "$bin/VisibleCadence" && -f "$bin/CCP.Avalonia.dll" ]]
bounded 30 /usr/bin/xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 \
    -Wall -Wextra -fobjc-arc -dynamiclib -framework AppKit -framework Foundation \
    "$src/Activity.m" -o "$bin/libCadenceActivity.dylib"

printf 'cadence sha=%s macOS=%s arch=arm64 order=%s\n' "$sha" "$os" "$1"
modes=(off on)
if [[ $1 == --on-off ]]; then modes=(on off); fi
status=0
for mode in "${modes[@]}"; do
    export CCP_USERDATA_DIR="$work/$mode"
    mkdir "$CCP_USERDATA_DIR"
    rc=0
    bounded 110 "$bin/VisibleCadence" "$mode" </dev/null >"$work/$mode.log" 2>&1 || rc=$?
    if [[ $rc != 0 && $rc != 3 ]]; then
        printf 'cadence mode=%s harness_error=%d\n' "$mode" "$rc" >&2
        exit 2
    fi
    if [[ -s "$CCP_USERDATA_DIR/aggregate.json" ]]; then
        cat "$CCP_USERDATA_DIR/aggregate.json"
        printf '\n'
    elif [[ $rc == 3 ]]; then
        printf 'cadence mode=%s inconclusive=window_unavailable\n' "$mode"
    else
        exit 2
    fi
    if [[ $rc == 3 ]]; then status=3; fi
done
exit "$status"
