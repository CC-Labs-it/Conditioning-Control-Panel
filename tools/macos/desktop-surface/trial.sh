#!/usr/bin/env bash
# Explicit hosted diagnostic only. This filename is outside automatic probe discovery.
set -euo pipefail
umask 077
if [[ $# != 1 || ${1:-} != --static-tile || ${RUNNER_ENVIRONMENT:-} != github-hosted ||
      ${CI:-} != true || ${GITHUB_ACTIONS:-} != true || ${RUNNER_OS:-} != macOS ||
      ${RUNNER_ARCH:-} != ARM64 || ${RUNNER_TEMP:-} != /* ||
      ${GITHUB_REPOSITORY:-} != CC-Labs-it/Conditioning-Control-Panel ]]; then exit 2; fi
/usr/bin/xcode-select -p >/dev/null
case "${GITHUB_EVENT_NAME:-}" in
    workflow_dispatch|push) [[ ${GITHUB_REF:-} == refs/heads/* ]] || exit 2 ;;
    pull_request)
        [[ ${GITHUB_REF:-} == refs/pull/6899/merge && ${GITHUB_HEAD_REF:-} == mac/ci-preflight &&
           ${GITHUB_BASE_REF:-} == port/macos && ${GITHUB_EVENT_PATH:-} == /* &&
           -f "$GITHUB_EVENT_PATH" && ! -L "$GITHUB_EVENT_PATH" ]] || exit 2
        # Verify the draft before building. The executable checks it again before AppKit.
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
[[ $(uname -m) == arm64 && -x /usr/bin/sandbox-exec ]]
os=$(/usr/bin/sw_vers -productVersion)
[[ $os =~ ^[0-9]+(\.[0-9]+)*$ ]] && (( ${os%%.*} >= 15 )) || exit 2
src=tools/macos/desktop-surface
export GIT_LFS_SKIP_SMUDGE=1 GIT_NO_LAZY_FETCH=1
git ls-files --error-unmatch "$src"/{trial.sh,Surface.h,Surface.m,SurfaceTests.c,Trial.m} >/dev/null
git diff --quiet HEAD -- "$src"
sha=$(git rev-parse --verify HEAD)
[[ $sha =~ ^[0-9a-f]{40}$ ]]
work=$(mktemp -d "$RUNNER_TEMP/desktop-surface.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
export HOME="$work/home" CCP_USERDATA_DIR="$work/profile"
mkdir "$HOME" "$CCP_USERDATA_DIR"
bounded() {
    /usr/bin/perl -e 'alarm shift; exec { $ARGV[0] } @ARGV or die "exec failed\n"' "$1" \
        /usr/bin/sandbox-exec -p '(version 1) (allow default) (deny network*)' "${@:2}"
}
printf 'desktop_surface sha=%s macOS=%s arch=arm64\n' "$sha" "$os"
clang=(/usr/bin/xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 -Wall -Wextra)
if ! bounded 30 "${clang[@]}" -std=c11 "$src/SurfaceTests.c" -o "$work/rules" >"$work/rules.log" 2>&1 ||
   ! bounded 5 "$work/rules" >>"$work/rules.log" 2>&1; then
    echo 'surface_rules=failed' >&2
    exit 2
fi
echo 'surface_rules=passed'
if ! bounded 30 "${clang[@]}" -fobjc-arc -framework AppKit -framework CoreGraphics \
     -framework CoreFoundation -framework Foundation "$src/Surface.m" "$src/Trial.m" \
     -o "$work/trial" >"$work/build.log" 2>&1; then
    echo 'desktop_surface=build_failed' >&2
    exit 2
fi
export CCP_SURFACE_TRIAL=static-tile
rc=0
bounded 12 "$work/trial" --static-tile </dev/null >"$work/summary" 2>"$work/error" || rc=$?
shape='^levels=-[0-9]+,-[0-9]+,-[0-9]+ screens=[1-4] checks=[0-9]+ visible=[0-9]+ closed=[0-4]$'
if ! grep -E "$shape" "$work/summary" && [[ $rc == 0 ]]; then exit 2; fi
case $rc in
    0) echo 'desktop_surface=sampled' ;;
    3) echo 'desktop_surface=inconclusive'; exit 3 ;;
    *) echo 'desktop_surface=harness_error' >&2; exit 2 ;;
esac
