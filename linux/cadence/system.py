"""Desktop integration: start with the session (XDG autostart)."""
from __future__ import annotations

import os
import shutil
import sys


def _config_home() -> str:
    return os.environ.get("XDG_CONFIG_HOME") or os.path.join(os.path.expanduser("~"), ".config")


def autostart_path() -> str:
    return os.path.join(_config_home(), "autostart", "cadence.desktop")


def _quote(arg: str) -> str:
    """Desktop Entry Exec quoting."""
    if arg and not any(c in arg for c in ' \t\n"\'\\><~|&;$*?#()`'):
        return arg
    return '"' + "".join("\\" + c if c in '"`$\\' else c for c in arg) + '"'


def launch_command(extra: list[str]) -> str:
    launcher = shutil.which("cadence") or os.path.join(os.path.expanduser("~"), ".local", "bin", "cadence")
    if os.path.isfile(launcher) and os.access(launcher, os.X_OK):
        return " ".join(_quote(a) for a in [launcher, *extra])
    package_parent = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    return " ".join(_quote(a) for a in ["env", f"PYTHONPATH={package_parent}", sys.executable, "-m", "cadence", *extra])


def desktop_entry(extra: list[str], autostart: bool) -> str:
    lines = ["[Desktop Entry]", "Type=Application", "Name=Cadence", "Comment=Auto clicker with in-game HUD",
             "Comment[fr]=Auto clicker avec HUD en jeu", f"Exec={launch_command(extra)}", "Icon=cadence",
             "Terminal=false", "Categories=Utility;Game;", "StartupNotify=false"]
    if autostart:
        lines += ["X-GNOME-Autostart-enabled=true", "X-GNOME-Autostart-Delay=3"]
    return "\n".join(lines) + "\n"


def sync_autostart(enabled: bool) -> None:
    path = autostart_path()
    try:
        if enabled:
            os.makedirs(os.path.dirname(path), exist_ok=True)
            with open(path, "w", encoding="utf-8") as f:
                f.write(desktop_entry(["--tray"], autostart=True))
        elif os.path.exists(path):
            os.unlink(path)
    except OSError:
        pass
