#!/usr/bin/env bash
# Proves install.sh deduplicates stale CCP panel desktop entries (such as legacy icon-less
# cclabs-panel.desktop), writes one canonical .desktop entry with a valid absolute PNG icon
# and +x when a Desktop shortcut already exists, leaves unrelated and game shortcuts alone,
# and does not spam Desktop when no shortcut existed. Runs in a temp HOME.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

export HOME="$tmp/home with spaces"
export XDG_DATA_HOME="$tmp/data"
export XDG_CACHE_HOME="$tmp/cache"
export XDG_CONFIG_HOME="$tmp/config"
export CCP_USERDATA_DIR="$tmp/userdata"
unset DBUS_SESSION_BUS_ADDRESS

id=io.github.CodeBambi.ConditioningControlPanel
desk="$HOME/Desktop"
app="$tmp/build/ConditioningControlPanel"
mkdir -p "$app" "$desk" "$XDG_DATA_HOME/applications" "$XDG_CONFIG_HOME"
cp -r "$root/packaging/linux/share" "$app/"
printf '#!/bin/sh\nexit 0\n' > "$app/CCP.Avalonia"
printf '#!/bin/sh\nexec "$(dirname "$0")/CCP.Avalonia" "$@"\n' > "$app/conditioning-control-panel.sh"
chmod +x "$app/CCP.Avalonia" "$app/conditioning-control-panel.sh"
tar -czf "$tmp/build.tar.gz" -C "$tmp/build" ConditioningControlPanel

# 1. Clean Desktop: install.sh must not drop an unasked icon onto Desktop.
bash "$root/packaging/linux/install.sh" --tarball "$tmp/build.tar.gz" --no-deps --no-check -y >/dev/null
test ! -e "$desk/$id.desktop"
desktop-file-validate "$XDG_DATA_HOME/applications/$id.desktop"

# 2. Existing duplicate blank cclabs-panel.desktop + canonical shortcut + unrelated + game shortcut.
cat > "$desk/$id.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Conditioning Control Panel
Exec="$HOME/.local/bin/conditioning-control-panel"
Icon=$id
Terminal=false
EOF
cat > "$desk/cclabs-panel.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Conditioning Control Panel
Exec="$HOME/.local/opt/conditioning-control-panel/CCP.Avalonia" --panel
Terminal=false
Categories=Game;
EOF
cp "$desk/cclabs-panel.desktop" "$XDG_DATA_HOME/applications/cclabs-panel.desktop"
cat > "$desk/cclabs-dtrh.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=CC Labs - Down the Rabbit Hole
Exec="$HOME/.local/bin/conditioning-control-panel" --game dtrh
Icon=$id
Terminal=false
Categories=Game;
EOF
cat > "$desk/unrelated.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Unrelated App
Exec=/usr/bin/true
Terminal=false
EOF

bash "$root/packaging/linux/install.sh" --tarball "$tmp/build.tar.gz" --no-deps --no-check -y >/dev/null

test -f "$desk/$id.desktop"
test -x "$desk/$id.desktop"
test ! -e "$desk/cclabs-panel.desktop"
test ! -e "$XDG_DATA_HOME/applications/cclabs-panel.desktop"
test -f "$desk/cclabs-dtrh.desktop"
test -f "$desk/unrelated.desktop"

desktop-file-validate "$desk/$id.desktop"
grep -Fx "Exec=\"$HOME/.local/bin/conditioning-control-panel\" --panel" "$desk/$id.desktop"
grep -Fx "Icon=$XDG_DATA_HOME/icons/hicolor/256x256/apps/$id.png" "$desk/$id.desktop"
grep -Fx "StartupWMClass=$id" "$desk/$id.desktop"

# 3. Uninstall cleans up the canonical CCP desktop shortcut without touching unrelated or game shortcuts.
bash "$root/packaging/linux/install.sh" --uninstall -y >/dev/null
test ! -e "$desk/$id.desktop"
test ! -e "$XDG_DATA_HOME/applications/$id.desktop"
test -f "$desk/cclabs-dtrh.desktop"
test -f "$desk/unrelated.desktop"

echo 'Desktop shortcut install, dedupe, and uninstall passed'
