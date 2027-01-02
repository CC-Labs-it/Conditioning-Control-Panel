#!/usr/bin/env bash
# Explicit hosted diagnostic only. This filename is outside automatic probe discovery.
# A pass requires two matching DOM and canvas snapshots of our detached page.
# Video is independent. A generated clip, two paused seeks and two correct
# video colors are all required to establish video=yes. This does not test
# sustained playback, third-party media, or the product's browser.
set -euo pipefail
umask 077
ulimit -c 0
source_kind=branch
if [[ $# != 1 || ${1:-} != --own-page || ${RUNNER_ENVIRONMENT:-} != github-hosted ||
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
        source_kind=draft-6899
        # Only the launcher validates the event. Never pass the event file to WebKit.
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
src=tools/macos/web-thumbnail
export GIT_LFS_SKIP_SMUDGE=1 GIT_NO_LAZY_FETCH=1
git ls-files --error-unmatch "$src"/{trial.sh,Movie.m,Trial.m} >/dev/null
git diff --no-ext-diff --no-textconv --quiet HEAD -- "$src"
sha=$(git rev-parse --verify HEAD)
[[ $sha =~ ^[0-9a-f]{40}$ ]]
work=$(mktemp -d "$RUNNER_TEMP/web-thumbnail.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
mkdir "$work/home" "$work/tmp"
bounded() {
    /usr/bin/env -i PATH=/usr/bin:/bin:/usr/sbin:/sbin HOME="$work/home" TMPDIR="$work/tmp/" \
        CFFIXED_USER_HOME="$work/home" /usr/bin/perl -e \
        'alarm shift; exec { $ARGV[0] } @ARGV or die "exec failed\n"' "$1" \
        /usr/bin/sandbox-exec -p '(version 1) (allow default) (deny network*)' "${@:2}"
}
printf 'web_thumbnail sha=%s macOS=%s arch=arm64\n' "$sha" "$os"
if ! bounded 40 /usr/bin/xcrun --sdk macosx clang -arch arm64 -mmacosx-version-min=15.0 \
    -fobjc-arc -fblocks -Wall -Wextra -framework AppKit -framework WebKit -framework Foundation \
    -framework CoreGraphics -framework CoreVideo -framework CoreMedia -framework AVFoundation \
    -framework UniformTypeIdentifiers "$src/Trial.m" "$src/Movie.m" -o "$work/trial" \
    >"$work/build.log" 2>&1; then
    grep -Eo '(Movie|Trial)\.m:[0-9]+:[0-9]+: (fatal )?error:' "$work/build.log" >&2 || true
    echo 'web_thumbnail=build_failed' >&2
    exit 2
fi
cd "$work"
# Distinguish launch failures from a failed pixel comparison without emitting
# command text, crash output or paths. Accept only the native fixed vocabulary.
exit_kind() {
    case "$1" in
        0) echo ok ;;
        2) echo harness ;;
        3) echo inconclusive ;;
        126) echo cannot_execute ;;
        127) echo missing_executable ;;
        132) echo illegal_instruction ;;
        133) echo trap ;;
        134) echo abort ;;
        137) echo killed ;;
        138) echo bus_error ;;
        139) echo invalid_address ;;
        142) echo timeout ;;
        143) echo terminated ;;
        *) echo other ;;
    esac
}
shape='^steps=[012] dom=(yes|no) canvas=(yes|no) movie=(yes|no) seek=(yes|no) video=(yes|no) stage=(load|policy|lease|script|snapshot|terminated|done)$'
marks='^(main|trusted|shared_app|activation_policy|launch|inactive|movie|movie_ready|movie_unavailable|configuration|data_store|view|load|policy|loaded|script_one|script_two|snapshot_one|snapshot_two|pixels_one|pixels_two|cleanup|reported)$'

run_phase() {
    local phase=$1 rc=0 last=launcher exception=no initial=unknown summary='' line mark count=0
    bounded 26 /usr/bin/env CI=true GITHUB_ACTIONS=true RUNNER_ENVIRONMENT=github-hosted \
        RUNNER_ARCH=ARM64 RUNNER_OS=macOS GITHUB_REPOSITORY="$GITHUB_REPOSITORY" \
        CCP_THUMBNAIL_TRIAL=own-page CCP_THUMBNAIL_SOURCE="$source_kind" CCP_THUMBNAIL_PHASE="$phase" \
        "$work/trial" --own-page </dev/null >"$work/summary" 2>/dev/null || rc=$?
    local seek='^seek_state step=[01] result=[1-6] ready=[0-4] network=[0-3] error=[0-4] ranges=[01] paused=[01] ms=[0-9]{1,4} frame=[0-3]$'
    while IFS= read -r line; do
        if [[ $line == checkpoint=* ]]; then
            mark=${line#checkpoint=}
            if [[ $mark =~ $marks ]]; then last=$mark; fi
        elif [[ $line == initial=prohibited ]]; then
            initial=prohibited
        elif [[ $line == initial=other ]]; then
            initial=other
        elif [[ $line == exception=yes ]]; then
            exception=yes
        elif [[ $line =~ $seek ]]; then
            printf 'web_thumbnail phase=%s %s\n' "$phase" "$line"
        elif [[ $line =~ $shape ]]; then
            summary=$line
            count=$((count+1))
        fi
    done < "$work/summary"
    printf 'web_thumbnail phase=%s last=%s exit=%s exception=%s initial=%s\n' \
        "$phase" "$last" "$(exit_kind "$rc")" "$exception" "$initial"
    if [[ $count != 1 ]]; then echo 'web_thumbnail=no_summary' >&2; return 2; fi
    if [[ $phase == page ]]; then
        printf 'phase=page %s stage=%s\n' "${summary%% movie=*}" "${summary##* stage=}"
    else
        printf 'phase=%s %s\n' "$phase" "$summary"
    fi
    if [[ $last != reported || $exception != no || $initial == unknown ]]; then return 2; fi
    case $rc in
        0) [[ $summary == 'steps=2 dom=yes canvas=yes '*' stage=done' ]] || return 2 ;;
        3) echo 'web_thumbnail=inconclusive'; return 3 ;;
        *) echo 'web_thumbnail=harness_error' >&2; return 2 ;;
    esac
}

# The page trial never instantiates the encoder or a video element. Finish
# reporting it before attempting the optional fixture in a new process.
run_phase page
run_phase video
# Repeat the identical movie from an in-memory object URL in a fresh process.
run_phase blob
# frame=1 matches nine generated pixels, 2 differs, 3 is an exception and 0 is
# unavailable. Only the hidden host uses this separate owned-frame diagnostic.
# Wait for the first playable frame before the attached seek. Never order or activate the panel.
run_phase host
