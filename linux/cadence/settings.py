"""Persistent settings (~/.config/cadence/settings.json), profiles and built-in presets."""
from __future__ import annotations

import json
import os
import tempfile
import uuid
from dataclasses import asdict, dataclass, field, fields

SCHEMA = 1


def config_dir() -> str:
    base = os.environ.get("XDG_CONFIG_HOME") or os.path.join(os.path.expanduser("~"), ".config")
    return os.path.join(base, "cadence")


@dataclass
class Profile:
    id: str = field(default_factory=lambda: uuid.uuid4().hex[:12])
    name: str = "Profile"
    cps: float = 15.0
    randomize: bool = True
    jitter: float = 12.0
    output: str = "left"            # left | right | middle | key
    key: str = "space"              # keysym when output == "key"
    press_ms: float = 0.0
    mode: str = "toggle"            # toggle | hold
    hotkey: str = "F6"
    restrict_to_target: bool = False
    target: str = "sober"
    accent: str = "#7C5CFF"
    preset: str = ""                # legit | mid | ultra for the built-in ones


@dataclass
class GeneralSettings:
    language: str = "auto"          # auto | en | fr
    autostart: bool = False
    start_in_tray: bool = False
    close_to_tray: bool = True
    tray_enabled: bool = True
    safe_limit: bool = True
    safe_limit_cps: float = 120.0
    animations: bool = True
    emergency_hotkey: str = "End"
    hud_toggle_hotkey: str = "Ctrl+Shift+o"
    hud_edit_hotkey: str = "Ctrl+Shift+h"


@dataclass
class HudSettings:
    enabled: bool = True
    theme: str = "glass"            # glass | solid | minimal | neon
    accent: str = "#7C5CFF"
    opacity: float = 0.9
    scale: float = 1.0
    radius: float = 14.0
    border: str = "subtle"          # none | subtle | accent | glow | animated
    font: str = "Ubuntu"
    show_state: bool = True
    show_cps: bool = True
    show_profile: bool = True
    show_clicks: bool = False
    show_cpu: bool = False
    image: str = ""                 # optional PNG/JPG/GIF shown on the left
    x: int = -1                     # -1 = default corner
    y: int = -1
    monitor: str = ""


@dataclass
class Settings:
    schema: int = SCHEMA
    general: GeneralSettings = field(default_factory=GeneralSettings)
    hud: HudSettings = field(default_factory=HudSettings)
    profiles: list[Profile] = field(default_factory=list)
    active_profile: str = ""

    def profile(self) -> Profile:
        for p in self.profiles:
            if p.id == self.active_profile:
                return p
        if not self.profiles:
            self.profiles = default_profiles()
        self.active_profile = self.profiles[0].id
        return self.profiles[0]


def preset(kind: str) -> dict:
    return {
        "legit": dict(cps=11.0, randomize=True, jitter=25.0, press_ms=18.0, accent="#34D399"),
        "mid":   dict(cps=28.0, randomize=True, jitter=14.0, press_ms=6.0, accent="#F59E0B"),
        "ultra": dict(cps=100.0, randomize=False, jitter=0.0, press_ms=0.0, accent="#F43F5E"),
    }[kind]


def default_profiles() -> list[Profile]:
    return [Profile(name="Legit", preset="legit", **preset("legit")),
            Profile(name="Mid Legit", preset="mid", **preset("mid")),
            Profile(name="Ultra Hard", preset="ultra", **preset("ultra"))]


def _load_into(cls, data):
    if not isinstance(data, dict):
        return cls()
    known = {f.name: f for f in fields(cls)}
    kwargs = {}
    defaults = cls()
    for name, value in data.items():
        if name not in known:
            continue
        expected = type(getattr(defaults, name))
        if expected is float and isinstance(value, (int, float)) and not isinstance(value, bool):
            kwargs[name] = float(value)
        elif isinstance(value, expected):
            kwargs[name] = value
    return cls(**kwargs)


def effective_cps(profile: Profile, general: GeneralSettings) -> float:
    cps = min(max(profile.cps, 1.0), 1000.0)
    if general.safe_limit:
        cps = min(cps, max(general.safe_limit_cps, 1.0))
    return cps


class SettingsStore:
    def __init__(self, directory: str | None = None) -> None:
        self.directory = directory or config_dir()
        self.path = os.path.join(self.directory, "settings.json")

    def load(self) -> Settings:
        try:
            with open(self.path, encoding="utf-8") as f:
                raw = json.load(f)
        except (OSError, ValueError):
            s = Settings(profiles=default_profiles())
            s.active_profile = s.profiles[0].id
            return s
        s = Settings(
            general=_load_into(GeneralSettings, raw.get("general")),
            hud=_load_into(HudSettings, raw.get("hud")),
            profiles=[_load_into(Profile, p) for p in raw.get("profiles", []) if isinstance(p, dict)],
            active_profile=raw.get("active_profile", "") if isinstance(raw.get("active_profile"), str) else "",
        )
        if not s.profiles:
            s.profiles = default_profiles()
        s.profile()
        return s

    def save(self, s: Settings) -> None:
        os.makedirs(self.directory, exist_ok=True)
        data = asdict(s)
        fd, tmp = tempfile.mkstemp(prefix=".settings-", dir=self.directory)
        try:
            with os.fdopen(fd, "w", encoding="utf-8") as f:
                json.dump(data, f, indent=2)
            os.replace(tmp, self.path)  # atomic: a crash never leaves a half-written file
        except OSError:
            try:
                os.unlink(tmp)
            except OSError:
                pass
            raise
