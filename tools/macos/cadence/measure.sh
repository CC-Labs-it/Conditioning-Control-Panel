#!/usr/bin/env bash
# Explicit hosted invocation only. No ordinary probe discovery.
set -euo pipefail
umask 077
if [[ $# != 1 || ( ${1:-} != --off-on && ${1:-} != --on-off ) ||
      ${CI:-} != true || ${GITHUB_ACTIONS:-} != true || ${RUNNER_ENVIRONMENT:-} != github-hosted ||
      ${RUNNER_OS:-} != macOS || ${RUNNER_ARCH:-} != ARM64 ||
      ${GITHUB_REPOSITORY:-} != CC-Labs-it/Conditioning-Control-Panel ]]; then
    echo 'Requires an explicit --off-on or --on-off hosted Mac trial.' >&2
    exit 2
fi
[[ $(uname -m) == arm64 && ${RUNNER_TEMP:-} == /* ]]
os=$(/usr/bin/sw_vers -productVersion)
[[ $os =~ ^[0-9]+(\.[0-9]+)*$ ]] && (( ${os%%.*} >= 15 )) || exit 2
/usr/bin/xcode-select -p >/dev/null
[[ -x /usr/bin/sandbox-exec ]]
case "${GITHUB_EVENT_NAME:-}" in
    workflow_dispatch|push) [[ ${GITHUB_REF:-} == refs/heads/* ]] || exit 2 ;;
    pull_request)
        [[ ${GITHUB_REF:-} == refs/pull/6899/merge && ${GITHUB_HEAD_REF:-} == mac/ci-preflight &&
           ${GITHUB_BASE_REF:-} == port/macos && ${GITHUB_EVENT_PATH:-} == /* &&
           -f "$GITHUB_EVENT_PATH" && ! -L "$GITHUB_EVENT_PATH" ]] || exit 2
        # Branch names alone cannot establish that the draft belongs to this repository.
        /usr/bin/python3 -I -B -S - <<'PY'
import json, os, sys
try:
    with open(os.environ["GITHUB_EVENT_PATH"], "rb") as source:
        event = json.load(source)
    pr = event["pull_request"]
    head, base = pr["head"], pr["base"]
    repo = event["repository"]
    ident = repo["id"]
    trusted = (type(ident) is int and ident > 0 and pr["draft"] is True and pr["state"] == "open"
               and event["number"] == pr["number"] == 6899 and head["ref"] == "mac/ci-preflight"
               and base["ref"] == "port/macos" and all(
                   r["id"] == ident and r["full_name"] == "CC-Labs-it/Conditioning-Control-Panel"
                   and r["fork"] is False for r in (repo, head["repo"], base["repo"])))
except Exception:
    trusted = False
sys.exit(0 if trusted else 2)
PY
        ;;
    *) exit 2 ;;
esac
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
export DOTNET_CLI_UI_LANGUAGE=en DOTNET_EnableDiagnostics=0 CCP_FRAME_STATS=0 CCP_CADENCE_TRIAL=static-tile
export HOME="$work/home"
mkdir "$HOME" "$DOTNET_CLI_HOME"
echo '<configuration><packageSources><clear /></packageSources></configuration>' > "$work/NuGet.Config"

# The two platform projection references in the app project append their
# package names directly to NuGetPackageRoot, including during offline builds.
package_root="${NUGET_PACKAGES%/}/"
[[ "$package_root" == /* && -f "${package_root}microsoft.windows.sdk.net.ref/10.0.19041.57/lib/net8.0/Microsoft.Windows.SDK.NET.dll" ]]

# No managed restore sources, diagnostics in scratch only, no network for either build or run.
bounded() {
    /usr/bin/perl -e 'alarm shift; exec { $ARGV[0] } @ARGV or die "exec failed\n"' "$1" \
        /usr/bin/sandbox-exec -p '(version 1) (allow default) (deny network*)' "${@:2}"
}
# Only fixed categories and recognised, numbered diagnostics may leave the scratch directory.
report_errors() {
    /usr/bin/python3 -I -B -S - "$1" <<'PY'
import re, sys
codes = set()
types = set()
with open(sys.argv[1], encoding="utf-8", errors="replace") as log:
    for line in log:
        codes.update(re.findall(r"\berror ((?:CS|NETSDK|MSB|NU|AVA|AVLN|CA|SYSLIB)[0-9]{3,5})\b", line))
        if ": error CS" in line:
            source = re.search(r"([a-zA-Z0-9_.-]+\.cs)\((\d+),\d+\): error CS", line)
            if source:
                names = re.findall(r"'([a-zA-Z_][a-zA-Z0-9_.]{0,80})'", line)
                types.add(source[1] + " " + source[2] + " " + " ".join(names[:2]))
        if "undefined symbols" in line.lower() or line.startswith("ld: "):
            codes.add("linker")
        elif "fatal error:" in line:
            codes.add("fatal_error")
        elif "error:" in line:
            codes.add("compiler_error")
for symbol in sorted(types)[:12]:
    print("cadence unresolved", symbol, file=sys.stderr)
print("cadence errors=" + (",".join(sorted(codes)[:20]) or "unclassified"), file=sys.stderr)
PY
}
if ! bounded 240 dotnet build "$src/VisibleCadence.csproj" -c Release --artifacts-path "$work/build" \
    --disable-build-servers -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false -p:HostedCadence=true \
    -p:NuGetPackageRoot="$package_root" -p:RestoreConfigFile="$work/NuGet.Config" >"$work/build.log" 2>&1; then
    report_errors "$work/build.log"
    exit 2
fi
bin="$work/build/bin/VisibleCadence/release"
[[ -x "$bin/VisibleCadence" && -f "$bin/CCP.Avalonia.dll" ]]
if ! bounded 30 /usr/bin/xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 \
    -Wall -Wextra -fobjc-arc -fblocks -DCADENCE_HOSTED_HELPER -dynamiclib -framework AppKit -framework Foundation \
    "$src/Activity.m" -o "$bin/libCadenceActivity.dylib" >"$work/native.log" 2>&1; then
    report_errors "$work/native.log"
    exit 2
fi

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
        /usr/bin/python3 -I -B -S - "$mode" "$rc" <<'PY'
import json, math, os, sys
try:
    path = os.path.join(os.environ["CCP_USERDATA_DIR"], "aggregate.json")
    if os.path.islink(path):
        sys.exit(2)
    with open(path, "rb") as source:
        row = json.load(source)
    mode, rc = sys.argv[1:]
    status = "sampled" if rc == "0" else "inconclusive"
    if row["mode"] != mode or row["status"] != status:
        sys.exit(2)
    result = {"mode": mode, "status": status}
    for key in ("targetMs", "elapsedMs", "wallDifferenceMs", "ticks", "inactive", "invalid",
                "rawCount", "rawMedianMs", "rawP95Ms", "rawMaxMs",
                "uiCount", "uiMedianMs", "uiP95Ms", "uiMaxMs",
                "workerCount", "workerMedianMs", "workerP95Ms", "workerMaxMs",
                "acquired", "released", "firstMs", "tailMs", "medianMs", "p95Ms", "maxMs", "gapsOver100Ms"):
        value = row[key]
        if value is not None and (type(value) not in (int, float) or not math.isfinite(value)):
            sys.exit(2)
        result[key] = value
    print(json.dumps(result, separators=(",", ":")))
except Exception:
    sys.exit(2)
PY
    elif [[ $rc == 3 ]]; then
        printf 'cadence mode=%s inconclusive=window_unavailable\n' "$mode"
    else
        exit 2
    fi
    if [[ $rc == 3 ]]; then status=3; fi
done
exit "$status"
