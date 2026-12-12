#!/usr/bin/env bash
#
# Cheap greps the compiler cannot do. Run from anywhere:
#     bash .github/scripts/core-guards.sh
#
# GUARD 1 - forbidden APIs in CCP.Core.
#   Every pattern below compiles cleanly in a net10.0 library and then throws, no-ops, or
#   silently returns null at runtime on a non-Windows head. The target framework cannot
#   catch them, so they are caught here instead.

set -uo pipefail

# Anchor to the repo root. Without this, running from the wrong directory makes every grep
# fail with "No such file or directory" and the script would report success while checking
# nothing - a guard that fails open is worse than no guard.
cd "$(dirname "$0")/../.." || exit 1
for d in CCP.Core CCP.Avalonia; do
  [ -d "$d" ] || { echo "FATAL: $d not found - wrong repo root?"; exit 1; }
done

FAIL=0
# grep exits 1 on no-match (the success case here) and 2 on error, so never use `set -e`,
# and never conflate the two.
GREP_OPTS=(-rnE '--include=*.cs' --exclude-dir=obj --exclude-dir=bin)

WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

# ---------------------------------------------------------------------------------------------
# BASELINE - one entry (below). Everything else is enforced on every line of CCP.Core.
#
# It held seven WPF pack:// URIs in CompanionDefinition.cs and SeasonRecap.cs. Those are gone: Core
# now stores a bare file name and the WPF head composes "pack://application:,,,/Resources/{id}",
# so the entries were deleted here in the same PR, as the ratchet below requires.
#
# The mechanism is in use again (entry below). Rules for any entry: exact
# "file:line" only - no globs, no directory or pattern exemptions - and the guard FAILS on an entry
# that stops matching, so a listed line is either fixed-and-deleted or line-shifted-and-corrected.
# An allowlist that cannot go stale is how it stays a ratchet instead of a graveyard.
# ---------------------------------------------------------------------------------------------
# CCP.Core/Models/Quest.cs:336 - QuestDefinition.PackResources. Persisted data, not a load:
# quest_definitions_cache.json stores ImagePath in pack:// form (quests-core), and Core never
# resolves it. Goes when the cache format stops carrying head URIs.
# CCP.Core/Services/Awareness/AwarenessAngleCards.cs:247-248 - the embedded fail-closed angle deck.
# Its <EmbeddedResource> moved into CCP.Core.csproj with the class (awareness-core-a), so the read
# resolves; Tests/CCP.Core.Tests/AwarenessAngleCardTests.TheEmbeddedDeckIsPresentAndRich fails without it.
# Linux-only statx checks licence file type; the call is guarded by OperatingSystem.IsLinux().
# CCP.Core/Services/Race/RaceEngineFetcher.cs:155
cat > "$WORK/baseline.txt" <<'EOF'
CCP.Core/Models/Quest.cs:336
CCP.Core/Services/Race/RaceEngineFetcher.cs:155
CCP.Core/Services/Awareness/AwarenessAngleCards.cs:247
CCP.Core/Services/Awareness/AwarenessAngleCards.cs:248
EOF
: > "$WORK/seen.txt"

echo "== Guard 1: forbidden APIs in CCP.Core =="

# Comments are not calls. A doc comment saying <see cref="App.TutorialBaseUrl"/>, or a note that
# "App.UserDataPath is %APPDATA%/... by convention", must not fail the build - a guard that cries
# wolf over prose gets deleted. This drops comment-only lines and trailing //-comments, but only
# a "//" that is OUTSIDE a string literal, so a real "pack://application:,,,/x.png" still trips.
# Limit: a violation sitting inside a /* ... */ body whose lines start with neither * nor /* is
# still reported. Rare, and erring loud there is the right direction.
strip_comments() {
  PATTERN="$1" perl -ne '
    next unless /^([^:]*:\d+:)(.*)$/;
    my ($prefix, $code) = ($1, $2);
    next if $code =~ m{^\s*(//|\*|/\*)};
    $code =~ s{^((?:[^"/]+|"(?:\\.|[^"\\])*"|/(?!/))*)//.*$}{$1};
    print "$prefix$code\n" if $code =~ /$ENV{PATTERN}/;
  '
}

check() {
  local pattern="$1" why="$2" hits status
  hits=$(grep "${GREP_OPTS[@]}" -- "$pattern" CCP.Core); status=$?
  if [ "$status" -gt 1 ]; then
    echo "FATAL: grep failed (exit $status) for pattern [$pattern]"; FAIL=1; return 0
  fi
  [ "$status" -eq 1 ] && return 0
  hits=$(printf '%s\n' "$hits" | strip_comments "$pattern")
  [ -z "$hits" ] && return 0
  # Split the hits into baselined (known, scheduled for removal) and new (fail).
  local new="" h key rest
  while IFS= read -r h; do
    [ -z "$h" ] && continue
    rest="${h#*:}"; key="${h%%:*}:${rest%%:*}"      # file:line
    if grep -qxF "$key" "$WORK/baseline.txt"; then
      echo "$key" >> "$WORK/seen.txt"
    else
      new+="$h"$'\n'
    fi
  done <<< "$hits"
  [ -z "$new" ] && return 0
  echo "FAIL [$pattern] $why"
  printf '%s' "$new" | sed 's/^/    /'
  FAIL=1
}

check 'DllImport'                 'P/Invoke into a Win32 DLL. Not portable; use a managed API or push it behind an interface implemented by the head.'
check 'pack://'                   'WPF pack URI. Only PresentationFramework resolves these; Core has no resource loader.'
check 'Microsoft\.Win32'          'Win32 interop / registry / shell dialogs. Windows-only namespace.'
check 'ProtectedData'             'DPAPI. Windows-only encryption; throws PlatformNotSupportedException elsewhere.'
check '\bRegistry\b'              'Windows registry. Does not exist on Linux/Android; use a settings abstraction.'
check '\bApp\.[A-Z]'              'The WPF App singleton. Core must not reach into the application head.'
check 'GetManifestResourceStream' 'Embedded-resource read. Resources live in the app assembly; this silently returns null from Core.'
check 'GetExecutingAssembly'      'Returns whichever assembly the code compiled into - moving the caller to Core silently changes what it finds.'
check 'typeof\([^)]*\)\.Assembly' 'Same trap as GetExecutingAssembly: assembly identity changes when the type moves.'
check 'Assembly\.GetEntryAssembly' 'Entry assembly is the head (or null when hosted). Core must not depend on who started the process.'
check '^using System\.Windows\b'   'WPF namespace import. Resolves only because some BCL types share System.Windows.*; Core must not depend on it.'
[ "$FAIL" -eq 0 ] && echo "OK - no forbidden APIs in CCP.Core ($(wc -l < "$WORK/baseline.txt") baselined, see BASELINE)"

# The ratchet. A baselined line that no longer matches means the fix landed, so the entry is dead
# weight - and dead entries are how an allowlist turns into a permanent exemption nobody rereads.
sort -u "$WORK/seen.txt" > "$WORK/seen-uniq.txt"
while IFS= read -r entry; do
  [ -z "$entry" ] && continue
  grep -qxF "$entry" "$WORK/seen-uniq.txt" && continue
  echo "FAIL stale BASELINE entry: $entry no longer matches a forbidden pattern."
  echo "    Either the fix landed (delete that line from the BASELINE block in $0),"
  echo "    or an edit above it shifted the line number (correct the number)."
  FAIL=1
done < "$WORK/baseline.txt"

echo
[ "$FAIL" -eq 0 ] && echo "All Core guards passed." || echo "Core guards FAILED."
exit "$FAIL"
