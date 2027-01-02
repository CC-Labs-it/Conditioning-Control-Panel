# Internal Mac install and update checks

Use a fresh test account on Apple silicon running macOS 15 or later. This check is for a
locally built, ad hoc signed image from a reviewed checkout. A matching checksum detects
a changed image. It cannot establish trust in a package supplied by someone else.
Leave Gatekeeper, quarantine and privacy permissions in place. Stop on any warning.

Build the current checkout using [the disk image procedure](../../packaging/macos/DISK-IMAGE.md)
on the same Mac. Use a new private scratch directory as `RUNNER_TEMP` for that procedure.
If `package_disk.py` is absent, use the integrated checkout containing the disk image work.
The current app ID is `invalid.example.ccp.bundleprobe`. It must stay separate from a real install.

## Copy and verify

From the same checkout in Bash, compare the image and signed executable to the recorded
build, then copy the app into a fresh directory. Leave existing apps and profiles alone.

```bash
set -euo pipefail
umask 077
package="${RUNNER_TEMP:?}/ccp-disk"
image="$package/CCP.Avalonia-osx-arm64.dmg"
python3 -I - "$package/evidence.json" "$image" "$(git rev-parse HEAD)" <<'PY'
import hashlib, json, pathlib, sys
info = json.loads(pathlib.Path(sys.argv[1]).read_text())
digest = hashlib.sha256()
with open(sys.argv[2], "rb") as stream:
    for block in iter(lambda: stream.read(1024 * 1024), b""):
        digest.update(block)
if (info["result"] != "pass" or info["commit"] != sys.argv[3] or
    info["dmg_sha256"] != digest.hexdigest() or info["arch"] != "arm64" or
    info["identifier"] != "invalid.example.ccp.bundleprobe"):
    raise SystemExit("Package evidence mismatch")
PY
hdiutil verify "$image"
stage=$(mktemp -d "$RUNNER_TEMP/install.XXXXXXXX")
mkdir "$stage/volume"
hdiutil attach -nobrowse -readonly -mountpoint "$stage/volume" "$image"
trap 'hdiutil detach "$stage/volume"' EXIT
source_app="$stage/volume/CCP.Avalonia.app"
app="$stage/CCP.Avalonia.app"
codesign --verify --deep --strict "$source_app"
ditto "$source_app" "$app"
hdiutil detach "$stage/volume"
trap - EXIT
codesign --verify --deep --strict "$app"
test "$(lipo -archs "$app/Contents/MacOS/CCP.Avalonia")" = arm64
test "$(shasum -a 256 "$app/Contents/MacOS/CCP.Avalonia" | cut -d' ' -f1)" = \
  "$(python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]))["apphost_sha256"])' "$package/evidence.json")"
```

## Offline panel only

Use the same shell and stop after the panel appears. Record the commit and PID privately,
quit normally and check that the copied app still verifies. The sandbox disables global
panic registration, so this procedure cannot test panic or authorize a session.

```bash
mkdir "$stage/home" "$stage/profile" "$stage/tmp"
printf '%s\n' '{"OfflineMode":true,"GentleVisuals":true,"MotionLevel":"Off"}' > "$stage/profile/settings.json"
(
  cd "$stage"
  exec env -i PATH=/usr/bin:/bin:/usr/sbin:/sbin HOME="$stage/home" CFFIXED_USER_HOME="$stage/home" \
    TMPDIR="$stage/tmp/" CCP_USERDATA_DIR="$stage/profile" CCP_DESCENT_CEREMONY=off \
    /usr/bin/sandbox-exec -p '(version 1) (allow default) (deny network*)' \
    "$app/Contents/MacOS/CCP.Avalonia" --panel
) > /dev/null 2>&1 &
pid=$!
printf 'Panel PID %s\n' "$pid"
wait "$pid"
codesign --verify --deep --strict "$app"
```

Bundled media resolves under `Contents/Resources/Resources`. Release packs stay in
`$stage/profile/content`, and the default optional asset packs stay in
`$stage/profile/assets/.packs`. Keep profiles out of the bundle and out of shared evidence.
An LFS pointer checkout cannot validate playback. Use the existing offline fixture tests
for pack recognition and update offers. No live feed, credentials or pack download is needed.

Mac update checks recognize an uploaded `CCP.Avalonia-osx-arm64.dmg` on a versioned release,
or a matching versioned disk image. The update action opens the repository's tag page.
An image name alone never authorizes installation. A future upgrade test should repeat the
copy into a second empty directory and reuse only the disposable test profile.
