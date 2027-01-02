#!/usr/bin/env bash
# Run from the repository root. Only the dedicated hosted dispatch builds a sender.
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
    if (( rc != 0 )) && [[ $stage != safety_stop ]]; then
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
git ls-files --error-unmatch "$src"/{probe.sh,Carbon.m,Sender.m,Program.cs,PanicProbe.csproj} >/dev/null
git diff --quiet HEAD -- "$src"
trial_allowed() {
    [[ ${GITHUB_ACTIONS:-} == true && ${RUNNER_ENVIRONMENT:-} == github-hosted &&
       ${RUNNER_OS:-} == macOS && ${GITHUB_REPOSITORY:-} == CC-Labs-it/Conditioning-Control-Panel &&
       ${GITHUB_REF:-} == refs/heads/mac/ci-gate-a && ${GITHUB_EVENT_NAME:-} == workflow_dispatch &&
       ${CCP_PANIC_SYNTHETIC_OPT_IN:-} == send-ctrl-cmd-esc-once ]]
}
temp=${TMPDIR:-/tmp}
if [[ $# == 1 ]] && trial_allowed; then temp=${RUNNER_TEMP:?}; fi
work=$(mktemp -d "$temp/ccp-panic.XXXXXXXX")
work=$(cd "$work" && pwd -P)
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
app="$work/PanicProbe.app"
identifier="org.ccp.s3.x$(/usr/bin/uuidgen)"
[[ $identifier =~ ^org\.ccp\.s3\.x[0-9A-Fa-f-]{36}$ ]]
mkdir -p "$app/Contents/MacOS"
cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<plist version="1.0"><dict>
  <key>CFBundleIdentifier</key><string>$identifier</string>
  <key>CFBundleExecutable</key><string>PanicProbe</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>1</string>
  <key>LSMinimumSystemVersion</key><string>15.0</string>
  <key>LSUIElement</key><true/>
</dict></plist>
PLIST
bounded 30 xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 -Wall -Wextra \
    -fobjc-arc -framework AppKit -framework ApplicationServices -framework Carbon \
    "$src/Carbon.m" -o "$work/PanicProbe"

if [[ $# == 1 ]] && trial_allowed; then
    bounded 30 xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 -Wall -Wextra \
        -fobjc-arc -fblocks -framework AppKit -framework ApplicationServices -framework Carbon \
        "$src/Sender.m" -o "$work/out/Sender"
fi

stage=sign
# Replace only the linker's temporary signature on our new executable, before bundling.
if /usr/bin/codesign --display "$work/PanicProbe" 2>/dev/null; then
    bounded 10 /usr/bin/codesign --remove-signature "$work/PanicProbe"
fi
mv "$work/PanicProbe" "$app/Contents/MacOS/"
bounded 10 /usr/bin/codesign --sign - --timestamp=none "$app"
bounded 10 /usr/bin/codesign --verify --strict "$app"
echo "bundle=$identifier signature=ad_hoc_verified launcher=LaunchServices" >> "$report"

stage=launch
mode=ci
if [[ ${2:-} == --human ]]; then mode=human; fi
rc=0
bounded 75 dotnet "$work/out/PanicProbe.dll" "$report" "$app" "$identifier" "$mode" || rc=$?
case $rc in
    0)
        expected=clean_registration_repeat
        if [[ $mode == human ]]; then expected=human_check
        elif trial_allowed; then expected=synthetic; fi
        grep -Eq "^${expected}=observed(_inactive)?$" "$report" ;;
    10)
        grep -Eq '^(completed=(initial|relaunch|human|synthetic) exit=10|synthetic=unconfirmed)$' "$report"
        echo 'outcome=safety_stop' | tee -a "$report"
        stage=safety_stop
        exit 10 ;;
    *) exit "$rc" ;;
esac
echo 'outcome=probe_complete' | tee -a "$report"
