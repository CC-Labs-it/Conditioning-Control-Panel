#!/usr/bin/env bash
# Run from the repository root on an isolated runner. Only --human waits for a press.
set -euo pipefail
export GIT_LFS_SKIP_SMUDGE=1 GIT_NO_LAZY_FETCH=1
umask 077
if [[ -z ${1:-} || $# -gt 2 || ( $# -eq 2 && ${2:-} != --human ) ]]; then
    echo 'Usage: bash tools/macos/panic/probe.sh EVIDENCE_DIR [--human]' >&2
    exit 2
fi

src=tools/macos/panic
out=$1/panic
[[ ! -L "$out" ]]
mkdir -p "$out"
report=$(mktemp "$out/run.XXXXXXXX")
stage=metadata
work=
finish() {
    local rc=$?
    if (( rc != 0 )); then
        echo "outcome=harness_error stage=$stage exit=$rc" | tee -a "$report" >&2
    fi
    if [[ -n "$work" ]]; then rm -rf -- "$work"; fi
}
trap finish EXIT

sha=$(git rev-parse --verify HEAD)
[[ $sha =~ ^[0-9a-f]{40}$ ]]
os=$(uname -s)
arch=$(uname -m)
version=$(uname -r)
if [[ $os == Darwin ]]; then
    version=$(sw_vers -productVersion)
    build=$(sw_vers -buildVersion)
    [[ $version =~ ^[0-9]+(\.[0-9]+)*$ && $build =~ ^[[:alnum:]]+$ ]]
    echo "os_build=$build" >> "$report"
fi
printf 'os=%s version=%s arch=%s sha=%s\n' "$os" "$version" "$arch" "$sha" >> "$report"
echo 'shortcut=Ctrl+Cmd+Esc gate=safety_stop' >> "$report"
if [[ $os != Darwin || $arch != arm64 ]] || (( ${version%%.*} < 15 )); then
    echo 'outcome=unsupported_platform registration=untested background_trigger=untested' | tee -a "$report"
    exit 0
fi

# Use only the installed SDKs. Keep profiles, build products and diagnostics out of evidence.
stage=setup
git ls-files --error-unmatch "$src"/{probe.sh,Carbon.m,Program.cs,PanicProbe.csproj} >/dev/null
git diff --quiet HEAD -- "$src"
work=$(mktemp -d "${TMPDIR:-/tmp}/ccp-panic.XXXXXXXX")
export CCP_USERDATA_DIR="$work/profile" DOTNET_CLI_HOME="$work/cli" NUGET_PACKAGES="$work/packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false
mkdir "$CCP_USERDATA_DIR"
cp "$src"/{PanicProbe.csproj,Program.cs} "$work/"
echo '<configuration><packageSources><clear /></packageSources></configuration>' > "$work/NuGet.Config"

# Use the system Perl alarm across exec without requiring GNU timeout.
bounded() {
    /usr/bin/perl -e 'alarm shift; exec { $ARGV[0] } @ARGV or die "exec failed\n"' "$@"
}
stage=managed_build
bounded 60 dotnet build "$work/PanicProbe.csproj" -p:RestoreConfigFile="$work/NuGet.Config" \
    -p:NuGetAudit=false --disable-build-servers -c Release -o "$work/out"

stage=native_build
# Avoid invoking the developer tool installer on an unprovisioned host.
xcode-select -p >/dev/null
bounded 30 xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 -Wall -Wextra \
    -dynamiclib -fobjc-arc -framework AppKit -framework ApplicationServices -framework Carbon \
    "$src/Carbon.m" -o "$work/out/libPanicProbe.dylib"

launches=(initial relaunch)
if [[ ${2:-} == --human ]]; then launches=(human); fi
for stage in "${launches[@]}"; do
    rc=0
    bounded 15 dotnet "$work/out/PanicProbe.dll" "$report" "$stage" || rc=$?
    if (( rc != 0 && rc != 10 )); then exit "$rc"; fi
    # A host exit code alone cannot establish that the probe ran.
    [[ $(tail -n 1 "$report") == "completed=$stage exit=$rc" ]]
    if (( rc == 10 )); then
        echo 'outcome=safety_stop' | tee -a "$report"
        exit 0
    fi
done
echo 'outcome=probe_complete' | tee -a "$report"
