#!/usr/bin/env bash
# Builds dist/linux/cadence_<version>_all.deb — one file, double-click to install on Linux Mint / Ubuntu / Debian.
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
VERSION="$(sed -n 's/^__version__ = "\(.*\)"/\1/p' "$HERE/cadence/__init__.py")"
OUT="$ROOT/dist/linux"
STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
PKG="$STAGE/cadence"

mkdir -p "$PKG/DEBIAN" "$PKG/usr/bin" "$PKG/usr/share/cadence" "$PKG/usr/share/applications" \
         "$PKG/usr/share/icons/hicolor/48x48/apps" "$PKG/usr/share/icons/hicolor/256x256/apps" \
         "$PKG/usr/share/doc/cadence"
cp -r "$HERE/cadence" "$PKG/usr/share/cadence/"
find "$PKG" -name '__pycache__' -prune -exec rm -rf {} +
cp "$HERE/cadence/data/cadence-48.png" "$PKG/usr/share/icons/hicolor/48x48/apps/cadence.png"
cp "$HERE/cadence/data/cadence-256.png" "$PKG/usr/share/icons/hicolor/256x256/apps/cadence.png"
cp "$HERE/README.md" "$PKG/usr/share/doc/cadence/README.md"

cat > "$PKG/usr/bin/cadence" <<'EOF'
#!/bin/sh
export PYTHONPATH="/usr/share/cadence${PYTHONPATH:+:$PYTHONPATH}"
exec python3 -m cadence "$@"
EOF

cat > "$PKG/usr/share/applications/cadence.desktop" <<'EOF'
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
EOF

SIZE="$(du -sk "$PKG/usr" | cut -f1)"
cat > "$PKG/DEBIAN/control" <<EOF
Package: cadence
Version: $VERSION
Section: utils
Priority: optional
Architecture: all
Depends: python3 (>= 3.8), python3-gi, python3-gi-cairo, gir1.2-gtk-3.0, libx11-6, libxtst6, libxi6
Recommends: gir1.2-xapp-1.0 | gir1.2-ayatanaappindicator3-0.1
Installed-Size: $SIZE
Maintainer: Cadence <noreply@cadence.invalid>
Description: Precision auto clicker with in-game HUD (X11)
 Auto clicker for Roblox (Sober) / Blade Ball and any X11 game: 1-1000 CPS on a
 dedicated thread, Legit / Mid Legit / Ultra Hard profiles, anti-crash limit,
 global shortcuts that never block the game, click-through overlay HUD, tray
 icon, English / French interface. Needs an X11 session (Cinnamon on Mint).
EOF

# python bytecode left behind at runtime is removed with the package
cat > "$PKG/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
find /usr/share/cadence -name '__pycache__' -prune -exec rm -rf {} + 2>/dev/null || true
EOF

find "$PKG" -type d -exec chmod 755 {} +
find "$PKG" -type f -exec chmod 644 {} +
chmod 755 "$PKG/usr/bin/cadence" "$PKG/DEBIAN/prerm"

mkdir -p "$OUT"
dpkg-deb --root-owner-group -Zxz --build "$PKG" "$OUT/cadence_${VERSION}_all.deb"
echo "Built $OUT/cadence_${VERSION}_all.deb"
