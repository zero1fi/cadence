#!/usr/bin/env bash
# Removes Cadence. Settings in ~/.config/cadence are kept unless --purge is given.
set -euo pipefail
PREFIX="${XDG_DATA_HOME:-$HOME/.local/share}"
pkill -f 'python3 -m cadence' 2>/dev/null || true
rm -rf "$PREFIX/cadence"
rm -f "$HOME/.local/bin/cadence" "$PREFIX/applications/cadence.desktop" \
      "$PREFIX/icons/hicolor/48x48/apps/cadence.png" "$PREFIX/icons/hicolor/256x256/apps/cadence.png" \
      "${XDG_CONFIG_HOME:-$HOME/.config}/autostart/cadence.desktop"
if [ "${1:-}" = "--purge" ]; then
  rm -rf "${XDG_CONFIG_HOME:-$HOME/.config}/cadence"
  echo "Cadence and its settings were removed."
else
  echo "Cadence was removed (settings kept in ~/.config/cadence; use --purge to delete them)."
fi
