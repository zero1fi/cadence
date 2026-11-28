#!/usr/bin/env bash
# Builds the Linux pack of the Rust edition (run inside Linux/WSL after tools/build-linux.sh):
#   dist/rust/cadence_<version>_amd64.deb      double-click / apt install
#   dist/rust/cadence-<version>-linux-x86_64.tar.gz   portable (no install)
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
VERSION="$(sed -n 's/^version = "\(.*\)"/\1/p' "$HERE/Cargo.toml" | head -1)"
BIN="$HERE/dist/cadence-linux-x86_64"
OUT="$ROOT/dist/rust"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
PKG="$STAGE/cadence"

mkdir -p "$PKG/DEBIAN" "$PKG/usr/bin" "$PKG/usr/share/applications" \
         "$PKG/usr/share/icons/hicolor/48x48/apps" "$PKG/usr/share/icons/hicolor/256x256/apps" \
         "$PKG/usr/share/doc/cadence"
install -m 755 "$BIN" "$PKG/usr/bin/cadence"
cp "$HERE/assets/cadence-48.png" "$PKG/usr/share/icons/hicolor/48x48/apps/cadence.png"
cp "$HERE/assets/cadence-256.png" "$PKG/usr/share/icons/hicolor/256x256/apps/cadence.png"
cp "$HERE/README.md" "$PKG/usr/share/doc/cadence/README.md"
cat > "$PKG/usr/share/applications/cadence.desktop" <<'DESK'
[Desktop Entry]
Type=Application
Name=Cadence
GenericName=Auto clicker
Comment=Precision auto clicker with in-game HUD
Comment[fr]=Auto clicker précis avec HUD en jeu
Exec=cadence
Icon=cadence
Terminal=false
Categories=Utility;Game;
Keywords=autoclicker;clicker;roblox;bladeball;sober;
StartupNotify=true
StartupWMClass=cadence
DESK

SIZE="$(du -sk "$PKG/usr" | cut -f1)"
cat > "$PKG/DEBIAN/control" <<CTRL
Package: cadence
Version: $VERSION
Section: utils
Priority: optional
Architecture: amd64
Depends: libc6 (>= 2.31), libx11-6, libxcursor1, libxi6, libxrandr2, libxkbcommon-x11-0, libgl1, libegl1
Recommends: xapp-sn-watcher | xfce4-statusnotifier-plugin | gnome-shell-extension-appindicator
Installed-Size: $SIZE
Maintainer: Cadence <noreply@cadence.invalid>
Description: Precision auto clicker with in-game HUD (native Rust, X11)
 Auto clicker for Roblox (Sober) / Blade Ball and any X11 game. Native Rust
 engine on a real-time thread: 1-1000 CPS, competition mode with catch-up of
 missed clicks, delivered-click counter, global shortcuts that never block the
 game, click-through overlay HUD, tray icon, English / French interface.
 Needs an X11 session (Cinnamon or Xfce on Linux Mint).
CTRL

find "$PKG" -type d -exec chmod 755 {} +
find "$PKG/usr/share" -type f -exec chmod 644 {} +
mkdir -p "$OUT"
dpkg-deb --root-owner-group -Zxz --build "$PKG" "$OUT/cadence_${VERSION}_amd64.deb"

T="$STAGE/cadence-$VERSION"
mkdir -p "$T"
install -m 755 "$BIN" "$T/cadence"
cp "$HERE/assets/cadence-256.png" "$T/cadence.png"
cp "$HERE/README.md" "$T/README.md"
tar -C "$STAGE" -czf "$OUT/cadence-${VERSION}-linux-x86_64.tar.gz" "cadence-$VERSION"
echo "Built $OUT/cadence_${VERSION}_amd64.deb and the tarball"
