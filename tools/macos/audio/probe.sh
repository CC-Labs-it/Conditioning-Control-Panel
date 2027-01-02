#!/usr/bin/env bash
set -euo pipefail
export GIT_LFS_SKIP_SMUDGE=1 LC_ALL=C
umask 077
if [[ $# != 1 || -z ${1:-} ]]; then
    echo 'Usage: bash tools/macos/audio/probe.sh EVIDENCE_ROOT' >&2
    exit 2
fi

src=tools/macos/audio
out=$1/audio
report=$out/probe.txt
[[ ! -L "$out" && ! -L "$report" ]] || exit 2
mkdir -p "$out"
: >"$report"
work=
stage=host
finish() {
    local rc=$?
    if (( rc != 0 )); then
        printf 'failure=%s exit=%d\n' "$stage" "$rc" | tee -a "$report" >&2
    fi
    if [[ -n "$work" ]]; then rm -rf -- "$work"; fi
    exit "$rc"
}
trap finish EXIT

# macOS has no guaranteed GNU timeout. Bound each build and the probe in its own process group.
bounded() {
    /usr/bin/perl -e '
        my $seconds = shift;
        my $pid = fork // die "fork failed";
        if (!$pid) {
            setpgrp(0, 0) or die "setpgrp failed";
            exec @ARGV or exit 127;
        }
        $SIG{ALRM} = sub { kill "KILL", -$pid; waitpid $pid, 0; exit 124 };
        alarm $seconds;
        waitpid($pid, 0) == $pid or exit 125;
        my $rc = $?;
        alarm 0;
        exit(($rc & 127) ? 128 + ($rc & 127) : $rc >> 8);
    ' "$@"
}

os=$(uname -s)
arch=$(uname -m)
[[ $os =~ ^[A-Za-z]+$ && $arch =~ ^[a-zA-Z0-9_]+$ ]]
if [[ $os == Darwin ]]; then
    os=macOS
    version=$(/usr/bin/sw_vers -productVersion)
    [[ $version =~ ^[0-9]+([.][0-9]+)*$ ]]
else
    kernel=$(uname -r)
    [[ $kernel =~ ^[0-9.]+ ]]
    version=${BASH_REMATCH[0]}
fi
printf 'os=%s version=%s arch=%s\n' "$os" "$version" "$arch" >>"$report"
if [[ $os == macOS ]]; then
    # Avoid invoking command line tool stubs on a machine without developer tools.
    stage=developer_tools
    /usr/bin/xcode-select -p >/dev/null
fi
stage=revision
sha=$(bounded 10 git rev-parse --verify 'HEAD^{commit}')
[[ $sha =~ ^[0-9a-f]{40}$ ]]
printf 'sha=%s\n' "$sha" >>"$report"
if [[ $os != macOS || $arch != arm64 || ${version%%.*} -lt 15 ]]; then
    echo 'status=unsupported_platform' | tee -a "$report"
    exit 0
fi

stage=sandbox
work=$(mktemp -d "${TMPDIR:-/tmp}/ccp-audio.XXXXXXXX")
export CCP_USERDATA_DIR="$work/userdata" DOTNET_CLI_HOME="$work/home" NUGET_PACKAGES="$work/packages"
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1
mkdir "$CCP_USERDATA_DIR"
echo '<configuration><packageSources><clear /></packageSources></configuration>' >"$work/NuGet.Config"

stage=managed_build
bounded 60 dotnet build "$src/AudioProbe.csproj" -c Release -o "$work/bin" --disable-build-servers \
    -p:RestoreConfigFile="$work/NuGet.Config" -p:NuGetAudit=false -p:BaseIntermediateOutputPath="$work/obj/"
stage=native_build
bounded 30 /usr/bin/xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 -fobjc-arc -fblocks \
    -dynamiclib "$src/Probe.m" -framework Foundation -framework CoreAudio -framework AVFoundation \
    -framework AudioToolbox -o "$work/bin/libAudioProbe.dylib"

stage=assessment
# Only Program.cs writes observations. Framework diagnostics can contain device names.
bounded 15 dotnet "$work/bin/AudioProbe.dll" "$report" </dev/null >/dev/null 2>&1
grep -q '^offline=' "$report"
cat "$report"
