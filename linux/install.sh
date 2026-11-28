#!/usr/bin/env bash
# Cadence for Linux — per-user install (no root needed except for missing system packages).
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PREFIX="${XDG_DATA_HOME:-$HOME/.local/share}"
DEST="$PREFIX/cadence"
BIN="$HOME/.local/bin"
APPS="$PREFIX/applications"
ICONS="$PREFIX/icons/hicolor"

say() { printf '\033[1;35m==>\033[0m %s\n' "$*"; }

# 1. Dependencies (all preinstalled on Linux Mint Cinnamon; installed with apt if missing)
missing=()
python3 -c 'import gi; gi.require_version("Gtk","3.0"); from gi.repository import Gtk' 2>/dev/null || missing+=(python3-gi gir1.2-gtk-3.0)
python3 -c 'import cairo; import gi; gi.require_foreign("cairo")' 2>/dev/null || missing+=(python3-gi-cairo)
ldconfig -p 2>/dev/null | grep -q 'libXtst.so.6' || missing+=(libxtst6)
if ((${#missing[@]})); then
  say "Installing dependencies: ${missing[*]}"
  sudo apt-get update -qq && sudo apt-get install -y "${missing[@]}"
fi
python3 -c 'import gi; gi.require_version("XApp","1.0")' 2>/dev/null || \
  echo "   (optional) sudo apt install gir1.2-xapp-1.0  — tray icon on Cinnamon"

# 2. Files
say "Installing to $DEST"
rm -rf "$DEST"
mkdir -p "$DEST" "$BIN" "$APPS" "$ICONS/48x48/apps" "$ICONS/256x256/apps"
cp -r "$HERE/cadence" "$DEST/"
find "$DEST" -name '__pycache__' -prune -exec rm -rf {} +

cat > "$BIN/cadence" <<EOF
#!/bin/sh
export PYTHONPATH="$DEST\${PYTHONPATH:+:\$PYTHONPATH}"
exec python3 -m cadence "\$@"
EOF
chmod +x "$BIN/cadence"

cp "$HERE/cadence/data/cadence-48.png" "$ICONS/48x48/apps/cadence.png"
cp "$HERE/cadence/data/cadence-256.png" "$ICONS/256x256/apps/cadence.png"
gtk-update-icon-cache -q "$ICONS" 2>/dev/null || true

cat > "$APPS/cadence.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=Cadence
GenericName=Auto clicker
Comment=Precision auto clicker with in-game HUD
Comment[fr]=Auto clicker précis avec HUD en jeu
Exec="$BIN/cadence"
Icon=cadence
Terminal=false
Categories=Utility;Game;
Keywords=autoclicker;clicker;roblox;bladeball;
StartupNotify=true
StartupWMClass=cadence
EOF
update-desktop-database -q "$APPS" 2>/dev/null || true

say "Done. Launch Cadence from the menu, or run: cadence"
case ":$PATH:" in *":$BIN:"*) ;; *) echo "   Note: $BIN is not in PATH yet — log out and back in, or use the menu entry.";; esac
if [ "${XDG_SESSION_TYPE:-x11}" = "wayland" ]; then
  echo "   Warning: this is a Wayland session. Cadence needs X11: choose the Cinnamon (X11) session at login."
fi
