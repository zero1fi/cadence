"""Tray icon: XApp.StatusIcon (Linux Mint), then Ayatana AppIndicator, then Gtk.StatusIcon."""
from __future__ import annotations

import gi

gi.require_version("Gtk", "3.0")
from gi.repository import Gtk  # noqa: E402

from .i18n import T  # noqa: E402


def _try_import(namespace: str, version: str):
    try:
        gi.require_version(namespace, version)
        return __import__("gi.repository", fromlist=[namespace]).__dict__[namespace]
    except (ValueError, ImportError, KeyError):
        return None


class Tray:
    def __init__(self, controller) -> None:
        self.c = controller
        self.available = False
        self._backend = None
        self._icon = None
        self._menu = Gtk.Menu()
        self._show = Gtk.MenuItem()
        self._power = Gtk.MenuItem()
        self._hud = Gtk.CheckMenuItem()
        self._quit = Gtk.MenuItem()
        self._show.connect("activate", lambda *_: self.c.show_window())
        self._power.connect("activate", lambda *_: self.c.toggle())
        self._hud_handler = self._hud.connect("toggled", lambda *_: self.c.toggle_hud())
        self._quit.connect("activate", lambda *_: self.c.quit())
        for item in (self._show, self._power, self._hud, Gtk.SeparatorMenuItem(), self._quit):
            self._menu.append(item)
        self._menu.show_all()

        XApp = _try_import("XApp", "1.0")
        if XApp is not None and hasattr(XApp, "StatusIcon"):
            icon = XApp.StatusIcon()
            icon.set_name("cadence")
            icon.connect("activate", lambda *_: self.c.show_window())
            icon.set_secondary_menu(self._menu)
            self._backend, self._icon, self.available = "xapp", icon, True
        else:
            AI = _try_import("AyatanaAppIndicator3", "0.1") or _try_import("AppIndicator3", "0.1")
            if AI is not None:
                ind = AI.Indicator.new("cadence", self.c.asset("cadence-48.png"), AI.IndicatorCategory.APPLICATION_STATUS)
                ind.set_status(AI.IndicatorStatus.ACTIVE)
                ind.set_menu(self._menu)
                self._backend, self._icon, self.available = "appindicator", ind, True
            else:
                icon = Gtk.StatusIcon()
                icon.connect("activate", lambda *_: self.c.show_window())
                icon.connect("popup-menu", lambda _i, button, time: self._menu.popup(None, None, None, None, button, time))
                self._backend, self._icon, self.available = "gtk", icon, True
        self.update()

    def update(self) -> None:
        active = self.c.engine.active
        icon = self.c.asset("cadence-active-48.png" if active else "cadence-48.png")
        tip = f"Cadence — {T('state.clicking') if active else T('state.idle')}"
        if self._backend == "xapp":
            self._icon.set_icon_name(icon)
            self._icon.set_tooltip_text(tip)
        elif self._backend == "appindicator":
            self._icon.set_icon_full(icon, tip)
        elif self._backend == "gtk":
            self._icon.set_from_file(icon)
            self._icon.set_tooltip_text(tip)
        self._show.set_label(T("tray.show"))
        self._power.set_label(T("tray.stop") if active else T("tray.start"))
        self._quit.set_label(T("tray.quit"))
        self._hud.set_label(T("tray.hud"))
        self._hud.handler_block(self._hud_handler)
        self._hud.set_active(self.c.settings.hud.enabled)
        self._hud.handler_unblock(self._hud_handler)

    def destroy(self) -> None:
        if self._backend == "xapp":
            self._icon.set_visible(False)
        elif self._backend == "appindicator":
            gi_ai = self._icon
            try:
                from gi.repository import AyatanaAppIndicator3 as AI  # type: ignore
            except ImportError:  # pragma: no cover
                AI = None
            if AI is not None:
                gi_ai.set_status(AI.IndicatorStatus.PASSIVE)
        elif self._backend == "gtk":
            self._icon.set_visible(False)
        self.available = False
