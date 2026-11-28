"""Composition root: settings, engine, shortcuts, HUD, tray and the main window."""
from __future__ import annotations

import copy
import os
import uuid
from collections import deque

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, Gio, GLib, Gtk  # noqa: E402

from . import i18n, system, x11  # noqa: E402
from .engine import ClickConfig, ClickEngine  # noqa: E402
from .hotkeys import Hotkey, HotkeyListener  # noqa: E402
from .hud import HudImage, HudModel, HudWindow  # noqa: E402
from .i18n import T  # noqa: E402
from .settings import Profile, Settings, SettingsStore, default_profiles, effective_cps  # noqa: E402
from .stats import ClickStats, ProcessMetrics  # noqa: E402

DATA = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
EMERGENCY, HUD_TOGGLE, HUD_EDIT, PROFILE_BASE = 1, 2, 3, 100


class Controller:
    def __init__(self, app: Gtk.Application, store: SettingsStore | None = None) -> None:
        self.app = app
        self.store = store or SettingsStore()
        self.settings: Settings = self.store.load()
        i18n.apply(self.settings.general.language)
        self.stats = ClickStats()
        self.metrics = ProcessMetrics()
        self.last_snapshot: dict = {}
        self.last_metrics: dict = self.metrics.sample()
        self.history: deque[float] = deque([0.0] * 60, maxlen=60)
        self._history_tick = 0
        self._save_source = 0
        self._sample_source = 0
        self._active_id = ""
        self._active_mode = "toggle"
        self._bound_profiles: list[str] = []

        self.x = x11.Connection()                       # UI-thread lookups (keysym → keycode)
        self.engine = ClickEngine(self.stats, x11.Connection)
        self.engine.on_state = lambda state: GLib.idle_add(self._on_state, state, priority=GLib.PRIORITY_HIGH)

        self.listener = HotkeyListener(self._hotkey_pressed, self._hotkey_released)
        self.listener.start()
        self.hotkeys_ok = self.listener.error is None

        self.hud_image = HudImage()
        self.hud: HudWindow | None = None
        self.hud_editing = False

        self._css = Gtk.CssProvider()
        Gtk.StyleContext.add_provider_for_screen(Gdk.Screen.get_default(), self._css,
                                                 Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        self.apply_accent()

        from .tray import Tray
        from .ui import MainWindow
        self.window = MainWindow(self)
        self.tray = Tray(self) if self.settings.general.tray_enabled else None
        i18n.listeners.append(self._language_changed)

        self.apply_config()
        self.rebind()
        system.sync_autostart(self.settings.general.autostart)
        self.hud_changed(save=False)
        if x11.is_wayland_session():
            self.window.set_banner(T("warn.wayland"))
        elif not self.hotkeys_ok:
            self.window.set_banner(T("warn.record"))
        self._schedule_sampler(0)

    @staticmethod
    def asset(name: str) -> str:
        return os.path.join(DATA, name)

    # ── engine ──────────────────────────────────────────────────────────────

    def apply_config(self) -> None:
        p, g = self.settings.profile(), self.settings.general
        self._active_id, self._active_mode = p.id, p.mode
        self.engine.config = ClickConfig(
            cps=effective_cps(p, g), randomize=p.randomize, jitter_percent=p.jitter, output=p.output,
            keycode=self.x.keycode(p.key) if p.output == "key" else 0, press_ms=p.press_ms,
            restrict_to_target=p.restrict_to_target, target=p.target)

    def toggle(self) -> None:
        self.engine.toggle()

    def _on_state(self, state: str) -> bool:
        self.window.update_state(state)
        self.window.refresh_live()
        if self.tray:
            self.tray.update()
        self._update_hud()
        self._schedule_sampler(0)
        return False

    # ── shortcuts (called on the listener thread: act on the engine directly, UI via idle) ──

    def rebind(self) -> None:
        g = self.settings.general
        active = self.settings.profile()
        bindings = [(Hotkey.parse(g.emergency_hotkey), EMERGENCY), (Hotkey.parse(g.hud_toggle_hotkey), HUD_TOGGLE),
                    (Hotkey.parse(g.hud_edit_hotkey), HUD_EDIT)]
        self._bound_profiles = [p.id for p in self.settings.profiles]
        used = {Hotkey.parse(active.hotkey)}
        profile_bindings = [(Hotkey.parse(active.hotkey), PROFILE_BASE + self.settings.profiles.index(active))]
        for i, p in enumerate(self.settings.profiles):
            hk = Hotkey.parse(p.hotkey)
            if p is not active and not hk.empty and hk not in used:
                used.add(hk)
                profile_bindings.append((hk, PROFILE_BASE + i))
        self.listener.set_bindings(profile_bindings + bindings)

    def _hotkey_pressed(self, ident: int) -> None:
        if ident == EMERGENCY:
            self.engine.stop()
            GLib.idle_add(self._toast, T("toast.emergency"), priority=GLib.PRIORITY_HIGH)
        elif ident == HUD_TOGGLE:
            GLib.idle_add(self.toggle_hud, priority=GLib.PRIORITY_HIGH)
        elif ident == HUD_EDIT:
            GLib.idle_add(self.toggle_hud_edit, priority=GLib.PRIORITY_HIGH)
        elif ident >= PROFILE_BASE:
            idx = ident - PROFILE_BASE
            pid = self._bound_profiles[idx] if idx < len(self._bound_profiles) else ""
            if pid == self._active_id:
                if self._active_mode == "hold":
                    self.engine.start()
                else:
                    self.engine.toggle()
            elif pid:
                GLib.idle_add(self.select_profile, pid, True, priority=GLib.PRIORITY_HIGH)

    def _hotkey_released(self, ident: int) -> None:
        if ident >= PROFILE_BASE:
            idx = ident - PROFILE_BASE
            if idx < len(self._bound_profiles) and self._bound_profiles[idx] == self._active_id and self._active_mode == "hold":
                self.engine.stop()

    def set_capturing(self, on: bool) -> None:
        self.listener.suspended = on

    # ── profiles & settings ─────────────────────────────────────────────────

    def select_profile(self, pid: str, start: bool = False) -> bool:
        if pid != self.settings.active_profile:
            self.settings.active_profile = pid
            self.apply_config()
            self.rebind()
            self.save_soon()
            self.apply_accent()
            self.window.rebuild_soon()
            self._toast(T("toast.profile", name=self.settings.profile().name))
            self._update_hud()
        if start:
            self.engine.start()
        return False

    def add_profile(self) -> None:
        n = len(self.settings.profiles) + 1
        p = Profile(name=f"{T('dash.identity')} {n}")
        self.settings.profiles.append(p)
        self.rebind()
        self.select_profile(p.id)

    def duplicate_profile(self) -> None:
        src = self.settings.profile()
        p = copy.deepcopy(src)
        p.id, p.name, p.preset = uuid.uuid4().hex[:12], f"{src.name} (2)", ""
        self.settings.profiles.insert(self.settings.profiles.index(src) + 1, p)
        self.rebind()
        self.select_profile(p.id)

    def delete_profile(self) -> None:
        if len(self.settings.profiles) <= 1:
            return
        src = self.settings.profile()
        idx = self.settings.profiles.index(src)
        self.settings.profiles.remove(src)
        self.engine.stop()
        self.rebind()
        self.select_profile(self.settings.profiles[max(0, idx - 1)].id)

    def profile_changed(self, rebind: bool = False) -> None:
        self.apply_config()
        if rebind:
            self.rebind()
        self.window.update_state(self.engine.state)
        self._update_hud()
        self.save_soon()

    def general_changed(self, attr: str) -> None:
        g = self.settings.general
        if attr == "language":
            i18n.apply(g.language)
        elif attr == "autostart":
            system.sync_autostart(g.autostart)
        elif attr == "tray_enabled":
            if g.tray_enabled and not self.tray:
                from .tray import Tray
                self.tray = Tray(self)
            elif not g.tray_enabled and self.tray:
                self.tray.destroy()
                self.tray = None
        elif attr in ("safe_limit", "safe_limit_cps"):
            self.apply_config()
            self.window.update_state(self.engine.state)
        elif attr.endswith("_hotkey"):
            self.rebind()
            if attr == "hud_edit_hotkey":
                self.window.rebuild_soon()
        elif attr == "animations":
            self.window.backdrop.anim.update()
        self.save_soon()

    def _language_changed(self) -> None:
        self.window.rebuild_soon()
        if self.tray:
            self.tray.update()
        self._update_hud()

    def reset_settings(self) -> None:
        self.engine.stop()
        self.settings = Settings(profiles=default_profiles())
        self.settings.profile()
        self.store.save(self.settings)
        i18n.apply(self.settings.general.language)
        system.sync_autostart(False)
        self.apply_config()
        self.rebind()
        self.apply_accent()
        self.hud_changed(save=False)
        self.window.rebuild_soon()
        self._toast(T("toast.reset"))

    def save_soon(self) -> None:
        if self._save_source:
            GLib.source_remove(self._save_source)
        self._save_source = GLib.timeout_add(400, self._save_now)

    def _save_now(self) -> bool:
        self._save_source = 0
        try:
            self.store.save(self.settings)
        except OSError:
            pass
        return False

    def apply_accent(self) -> None:
        accent = self.settings.profile().accent
        with open(self.asset("style.css"), encoding="utf-8") as f:
            css = f.read().replace("@define-color accent #7C5CFF;", f"@define-color accent {accent};")
        self._css.load_from_data(css.encode())
        if hasattr(self, "window"):
            from .widgets import rgb
            self.window.backdrop.accent = rgb(accent)
            self.window.backdrop.queue_draw()

    def open_config_folder(self) -> None:
        os.makedirs(self.store.directory, exist_ok=True)
        try:
            Gio.AppInfo.launch_default_for_uri(GLib.filename_to_uri(self.store.directory, None), None)
        except GLib.Error:
            pass

    # ── HUD ─────────────────────────────────────────────────────────────────

    def hud_changed(self, save: bool = True) -> None:
        h = self.settings.hud
        if h.enabled and self.hud is None:
            self.hud = HudWindow(lambda: self.settings.hud, self._hud_moved, self._hud_scaled)
            self._update_hud()
            self.hud.show_all()
            self.hud.place()
            if self.hud_editing:
                self.hud.set_editing(True)
        elif not h.enabled and self.hud is not None:
            self.hud.destroy()
            self.hud = None
            self.hud_editing = False
        else:
            self._update_hud()
        if save:
            self.save_soon()
        self._schedule_sampler(0)

    def _hud_model(self) -> HudModel:
        p = self.settings.profile()
        live = self.last_snapshot.get("cps", 0.0) if self.engine.state == "clicking" else 0.0
        return HudModel(state=self.engine.state, cps=live, profile=p.name, accent=p.accent,
                        clicks=self.last_snapshot.get("session", 0), cpu=self.last_metrics.get("cpu", 0.0))

    def _update_hud(self) -> None:
        if self.hud is not None:
            self.hud.update(self._hud_model())
        self.hud_image.load(self.settings.hud.image)

    def toggle_hud(self) -> bool:
        self.settings.hud.enabled = not self.settings.hud.enabled
        self.hud_changed()
        self._toast(T("toast.hud.on") if self.settings.hud.enabled else T("toast.hud.off"))
        self.window.rebuild_soon()
        if self.tray:
            self.tray.update()
        return False

    def toggle_hud_edit(self) -> bool:
        if not self.settings.hud.enabled:
            self.settings.hud.enabled = True
            self.hud_changed()
        self.hud_editing = not self.hud_editing
        if self.hud:
            self.hud.set_editing(self.hud_editing)
        if self.hud_editing:
            self._toast(T("toast.edit"))
        if getattr(self.window, "edit_btn", None):
            self.window.edit_btn.set_label(T("hud.edit.done") if self.hud_editing else T("hud.edit"))
        return False

    def reset_hud_position(self) -> None:
        h = self.settings.hud
        h.x = h.y = -1
        h.monitor = ""
        if self.hud:
            self.hud.place()
        self.save_soon()

    def _hud_moved(self, x: int, y: int, monitor: str) -> None:
        h = self.settings.hud
        h.x, h.y, h.monitor = x, y, monitor
        self.save_soon()

    def _hud_scaled(self, step: float) -> None:
        h = self.settings.hud
        h.scale = round(min(2.5, max(0.6, h.scale + step)), 2)
        self.hud_changed()

    # ── sampling (only as often as something on screen needs it) ───────────

    def _schedule_sampler(self, delay_ms: int) -> None:
        if self._sample_source:
            GLib.source_remove(self._sample_source)
        self._sample_source = GLib.timeout_add(max(delay_ms, 1), self._sample)

    def _sample(self) -> bool:
        self._sample_source = 0
        self.last_snapshot = self.stats.snapshot()
        self._history_tick += 1
        clicking = self.engine.state == "clicking"
        interval = 100 if self.engine.active else 500
        if self._history_tick * interval >= 1000:
            self._history_tick = 0
            self.last_metrics = self.metrics.sample()
            self.history.append(self.last_snapshot["cps"] if clicking else 0.0)
        if self.window.get_visible():
            self.window.refresh_live()
        self._update_hud()
        self._sample_source = GLib.timeout_add(interval, self._sample)
        return False

    def reset_stats(self) -> None:
        self.stats.reset()
        self.history.extend([0.0] * 60)
        self.window.refresh_live(force=True)

    # ── window / tray / lifetime ────────────────────────────────────────────

    def tray_available(self) -> bool:
        return self.tray is not None and self.tray.available

    def show_window(self) -> None:
        self.window.show_all()
        self.window.present()
        self.window.refresh_live(force=True)

    def on_window_hidden(self) -> None:
        pass

    def on_page_changed(self) -> None:
        self.window.refresh_live(force=True)

    def _toast(self, text: str) -> bool:
        self.window.show_toast(text)
        return False

    def quit(self) -> None:
        self.engine.dispose()
        self.listener.stop()
        if self._save_source:
            GLib.source_remove(self._save_source)
        self._save_now()
        if self.hud:
            self.hud.destroy()
        if self.tray:
            self.tray.destroy()
        self.x.close()
        self.window.destroy()
        self.app.quit()
