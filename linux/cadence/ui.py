"""Main window: Dashboard / Performance / HUD / Settings on an animated glass backdrop."""
from __future__ import annotations

import math
import os

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, GdkPixbuf, GLib, Gtk, Pango  # noqa: E402

from . import __version__, hotkeys, settings as st  # noqa: E402
from .hud import HudPreview  # noqa: E402
from .i18n import T  # noqa: E402
from .widgets import Backdrop, HotkeyButton, KeyButton, PowerRing, Sparkline, rgb  # noqa: E402

PAGES = ("dashboard", "performance", "hud", "settings")
PALETTE = ("#7C5CFF", "#22D3EE", "#34D399", "#F59E0B", "#F43F5E", "#EC4899", "#A3E635", "#FFFFFF")
FONTS = ("Ubuntu", "Noto Sans", "DejaVu Sans", "Cantarell", "Ubuntu Mono", "DejaVu Sans Mono")


def label(text: str, *classes: str, xalign: float = 0.0, wrap: bool = False) -> Gtk.Label:
    lab = Gtk.Label(label=text, xalign=xalign)
    if not wrap:
        lab.set_single_line_mode(True)
    if wrap:
        lab.set_line_wrap(True)
        lab.set_line_wrap_mode(Pango.WrapMode.WORD_CHAR)
        lab.set_max_width_chars(60)
    for c in classes:
        lab.get_style_context().add_class(c)
    return lab


def card(title: str | None = None, sub: str | None = None) -> tuple[Gtk.Box, Gtk.Box]:
    outer = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12)
    outer.get_style_context().add_class("card")
    if title:
        head = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2)
        head.pack_start(label(title, "card-title"), False, False, 0)
        if sub:
            head.pack_start(label(sub, "card-sub", wrap=True), False, False, 0)
        outer.pack_start(head, False, False, 0)
    body = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10)
    outer.pack_start(body, True, True, 0)
    return outer, body


def row(text: str, widget: Gtk.Widget, desc: str | None = None) -> Gtk.Box:
    box = Gtk.Box(spacing=12)
    left = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=2, valign=Gtk.Align.CENTER)
    left.pack_start(label(text), False, False, 0)
    if desc:
        left.pack_start(label(desc, "card-sub", wrap=True), False, False, 0)
    box.pack_start(left, True, True, 0)
    widget.set_valign(Gtk.Align.CENTER)
    box.pack_end(widget, False, False, 0)
    return box


def combo(options: list[tuple[str, str]], active: str, on_change) -> Gtk.ComboBoxText:
    cb = Gtk.ComboBoxText()
    for ident, text in options:
        cb.append(ident, text)
    cb.set_active_id(active if any(o[0] == active for o in options) else options[0][0])
    cb.connect("changed", lambda w: on_change(w.get_active_id()))
    return cb


def switch(active: bool, on_change) -> Gtk.Switch:
    sw = Gtk.Switch(active=active)
    sw.connect("notify::active", lambda w, _p: on_change(w.get_active()))
    return sw


def scale(lo: float, hi: float, value: float, step: float, on_change, digits: int = 0, width: int = 220) -> Gtk.Scale:
    sc = Gtk.Scale.new_with_range(Gtk.Orientation.HORIZONTAL, lo, hi, step)
    sc.set_value(value)
    sc.set_digits(digits)
    sc.set_draw_value(True)
    sc.set_value_pos(Gtk.PositionType.RIGHT)
    sc.set_size_request(width, -1)
    sc.connect("value-changed", lambda w: on_change(w.get_value()))
    return sc


def spin(lo: float, hi: float, value: float, step: float, on_change, digits: int = 0) -> Gtk.SpinButton:
    sp = Gtk.SpinButton.new_with_range(lo, hi, step)
    sp.set_digits(digits)
    sp.set_value(value)
    sp.connect("value-changed", lambda w: on_change(w.get_value()))
    return sp


def pill(text: str, on_click, *classes: str) -> Gtk.Button:
    b = Gtk.Button(label=text)
    b.get_style_context().add_class("pill")
    for c in classes:
        b.get_style_context().add_class(c)
    b.connect("clicked", lambda *_: on_click())
    return b


def grid2(cards: list[Gtk.Widget]) -> Gtk.Grid:
    g = Gtk.Grid(column_spacing=16, row_spacing=16, column_homogeneous=True)
    for i, c in enumerate(cards):
        g.attach(c, i % 2, i // 2, 1, 1)
    return g


def fmt_int(n: int) -> str:
    return f"{n:,}".replace(",", " ")


def fmt_duration(s: float) -> str:
    s = int(s)
    return f"{s // 3600}:{s // 60 % 60:02d}:{s % 60:02d}" if s >= 3600 else f"{s // 60}:{s % 60:02d}"


class MainWindow(Gtk.ApplicationWindow):
    def __init__(self, controller) -> None:
        super().__init__(application=controller.app, title="Cadence")
        self.c = controller
        self.get_style_context().add_class("cadence")
        self.set_default_size(1120, 800)
        self.set_size_request(760, 560)
        self.set_icon_name("cadence")
        try:
            self.set_icon(GdkPixbuf.Pixbuf.new_from_file(controller.asset("cadence-256.png")))
        except GLib.Error:
            pass
        self.page = "dashboard"
        self._toast_source = 0
        self._live: dict[str, Gtk.Label] = {}
        self._build_header()

        overlay = Gtk.Overlay()
        self.backdrop = Backdrop(lambda: self.c.settings.general.animations)
        overlay.add(self.backdrop)
        body = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
        overlay.add_overlay(body)
        self.banner = Gtk.Revealer(transition_type=Gtk.RevealerTransitionType.SLIDE_DOWN)
        body.pack_start(self.banner, False, False, 0)
        self.stack = Gtk.Stack(transition_type=Gtk.StackTransitionType.CROSSFADE, transition_duration=220)
        body.pack_start(self.stack, True, True, 0)

        self.toast = Gtk.Revealer(transition_type=Gtk.RevealerTransitionType.SLIDE_UP, transition_duration=220,
                                  halign=Gtk.Align.CENTER, valign=Gtk.Align.END, margin_bottom=24)
        self.toast_label = label("", "toast", xalign=0.5)
        self.toast.add(self.toast_label)
        overlay.add_overlay(self.toast)
        overlay.set_overlay_pass_through(self.toast, True)
        self.add(overlay)
        self.rebuild()
        self.connect("delete-event", self._on_delete)

    # ── chrome ──────────────────────────────────────────────────────────────

    def _build_header(self) -> None:
        hb = Gtk.HeaderBar(show_close_button=True)
        self.set_titlebar(hb)
        self.nav = Gtk.Box(spacing=2)
        self.nav.get_style_context().add_class("nav")
        self._nav_buttons: dict[str, Gtk.ToggleButton] = {}
        for name in PAGES:
            b = Gtk.ToggleButton()
            b.connect("toggled", self._nav_toggled, name)
            self._nav_buttons[name] = b
            self.nav.pack_start(b, False, False, 0)
        hb.set_custom_title(self.nav)
        self.header_power = Gtk.Button()
        self.header_power.get_style_context().add_class("pill")
        self.header_power.connect("clicked", lambda *_: self.c.toggle())
        hb.pack_start(self.header_power)
        self._label_nav()

    def _label_nav(self) -> None:
        for name, b in self._nav_buttons.items():
            b.set_label(T(f"nav.{name}"))

    def _nav_toggled(self, button: Gtk.ToggleButton, name: str) -> None:
        if getattr(self, "_nav_guard", False):
            return
        self._nav_guard = True
        for n, b in self._nav_buttons.items():
            b.set_active(n == name)
        self._nav_guard = False
        self.page = name
        if self.stack.get_child_by_name(name):
            self.stack.set_visible_child_name(name)
        self.c.on_page_changed()

    def _on_delete(self, *_):
        if self.c.settings.general.close_to_tray and self.c.tray_available():
            self.hide()
            self.c.on_window_hidden()
            return True
        self.c.quit()
        return True

    def show_toast(self, text: str) -> None:
        self.toast_label.set_text(text)
        self.toast.set_reveal_child(True)
        if self._toast_source:
            GLib.source_remove(self._toast_source)
        self._toast_source = GLib.timeout_add(2200, self._hide_toast)

    def _hide_toast(self) -> bool:
        self.toast.set_reveal_child(False)
        self._toast_source = 0
        return False

    def set_banner(self, text: str | None) -> None:
        child = self.banner.get_child()
        if child:
            self.banner.remove(child)
        if text:
            box = Gtk.Box(margin=12)
            box.get_style_context().add_class("banner")
            box.pack_start(label(text, "warn", wrap=True), True, True, 0)
            self.banner.add(box)
            box.show_all()
        self.banner.set_reveal_child(bool(text))

    # ── pages ───────────────────────────────────────────────────────────────

    def rebuild(self) -> None:
        """(Re)creates every page — used at start, on language change and when the profile set changes."""
        self._label_nav()
        current = self.page
        for child in self.stack.get_children():
            self.stack.remove(child)
            child.destroy()
        self._live = {}
        for name, builder in (("dashboard", self._dashboard), ("performance", self._performance),
                              ("hud", self._hud_page), ("settings", self._settings_page)):
            sw = Gtk.ScrolledWindow(hscrollbar_policy=Gtk.PolicyType.NEVER)
            page = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=18, margin=26)
            page.get_style_context().add_class("page")
            builder(page)
            page.set_hexpand(True)
            sw.add(page)
            self.stack.add_named(sw, name)
        self.stack.show_all()
        self.stack.set_visible_child_name(current)
        self._nav_guard = True
        for n, b in self._nav_buttons.items():
            b.set_active(n == current)
        self._nav_guard = False
        self.update_state(self.c.engine.state)
        self.refresh_live(force=True)

    def rebuild_soon(self) -> None:
        """Rebuild from an idle callback, so the widget whose signal asked for it is not destroyed mid-signal."""
        if not getattr(self, "_rebuild_pending", False):
            self._rebuild_pending = True
            GLib.idle_add(self._rebuild_idle, priority=GLib.PRIORITY_DEFAULT)

    def _rebuild_idle(self) -> bool:
        self._rebuild_pending = False
        self.rebuild()
        return False

    # Dashboard ───────────────────────────────────────────────────────────

    def _dashboard(self, page: Gtk.Box) -> None:
        s, p = self.c.settings, self.c.settings.profile()
        hero, body = card()
        hrow = Gtk.Box(spacing=28)
        self.ring = PowerRing(self.c.toggle, lambda: s.general.animations)
        hrow.pack_start(self.ring, False, False, 0)
        info = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6, valign=Gtk.Align.CENTER)
        self.state_label = label("", "state-label")
        info.pack_start(self.state_label, False, False, 0)
        self.hint_label = label("", "muted")
        info.pack_start(self.hint_label, False, False, 0)
        stats = Gtk.Grid(column_spacing=34, row_spacing=2, margin_top=14)
        for i, (key, title) in enumerate((("hero_profile", T("hero.profile")), ("hero_real", T("hero.real")),
                                          ("hero_session", T("hero.session")), ("hero_peak", T("hero.peak")))):
            head = label(title.upper(), "section")
            head.set_valign(Gtk.Align.END)
            stats.attach(head, i, 0, 1, 1)
            value = label("—", "big")
            value.set_valign(Gtk.Align.START)
            self._live[key] = value
            stats.attach(value, i, 1, 1, 1)
        info.pack_start(stats, False, False, 0)
        self.cap_label = label("", "warn")
        info.pack_start(self.cap_label, False, False, 0)
        hrow.pack_start(info, True, True, 0)
        body.pack_start(hrow, False, False, 0)
        page.pack_start(hero, False, False, 0)

        # profiles
        page.pack_start(label(T("dash.profiles").upper(), "section"), False, False, 0)
        flow = Gtk.FlowBox(selection_mode=Gtk.SelectionMode.NONE, column_spacing=12, row_spacing=12,
                           max_children_per_line=6, homogeneous=False)
        for prof in s.profiles:
            b = Gtk.Button()
            b.get_style_context().add_class("profile")
            if prof.id == p.id:
                b.get_style_context().add_class("selected")
            inner = Gtk.Box(spacing=10)
            dot = Gtk.DrawingArea()
            dot.set_size_request(10, 10)
            dot.set_valign(Gtk.Align.CENTER)
            col = rgb(prof.accent)
            dot.connect("draw", lambda _w, cr, col=col: (cr.arc(5, 5, 5, 0, 2 * math.pi), cr.set_source_rgb(*col), cr.fill()) and False)
            inner.pack_start(dot, False, False, 0)
            txt = Gtk.Box(orientation=Gtk.Orientation.VERTICAL)
            txt.pack_start(label(prof.name, "p-name"), False, False, 0)
            mode = T("mode.hold") if prof.mode == "hold" else T("mode.toggle")
            txt.pack_start(label(f"{prof.cps:g} CPS · {hotkeys.Hotkey.parse(prof.hotkey).label(T)} · {mode}", "p-sub"), False, False, 0)
            inner.pack_start(txt, True, True, 0)
            b.add(inner)
            b.connect("clicked", lambda _b, pid=prof.id: self.c.select_profile(pid))
            flow.add(b)
        add = Gtk.Button(label="+  " + T("dash.new"))
        add.get_style_context().add_class("profile")
        add.get_style_context().add_class("add")
        add.connect("clicked", lambda *_: self.c.add_profile())
        flow.add(add)
        page.pack_start(flow, False, False, 0)

        page.pack_start(grid2([self._rate_card(p), self._humanize_card(p), self._input_card(p),
                               self._activation_card(p), self._target_card(p), self._safe_card(),
                               self._identity_card(p)]), False, False, 0)

    def _rate_card(self, p: st.Profile) -> Gtk.Widget:
        outer, body = card(T("dash.rate"))
        interval = label("", "card-sub")
        guard = {"on": False}

        def show(cps):
            interval.set_text(T("dash.interval", ms=f"{1000 / cps:.1f}".rstrip("0").rstrip(".")))

        def from_scale(v):
            if guard["on"]:
                return
            cps = round(10 ** v) if 10 ** v >= 10 else round(10 ** v, 1)
            guard["on"] = True
            sp.set_value(cps)
            guard["on"] = False
            self._set(p, "cps", float(cps))
            show(cps)

        def from_spin(v):
            if guard["on"]:
                return
            guard["on"] = True
            sc.set_value(math.log10(max(v, 1)))
            guard["on"] = False
            self._set(p, "cps", float(v))
            show(v)

        top = Gtk.Box(spacing=12)
        sp = spin(1, 1000, p.cps, 1, from_spin, digits=1)
        sp.get_style_context().add_class("big")
        top.pack_start(sp, False, False, 0)
        top.pack_start(label("CPS", "muted"), False, False, 0)
        body.pack_start(top, False, False, 0)
        sc = Gtk.Scale.new_with_range(Gtk.Orientation.HORIZONTAL, 0, 3, 0.001)
        sc.set_draw_value(False)
        sc.set_value(math.log10(max(p.cps, 1)))
        for mark in (1, 10, 100, 1000):
            sc.add_mark(math.log10(mark), Gtk.PositionType.BOTTOM, str(mark))
        sc.connect("value-changed", lambda w: from_scale(w.get_value()))
        body.pack_start(sc, False, False, 0)
        body.pack_start(interval, False, False, 0)
        show(p.cps)
        return outer

    def _humanize_card(self, p: st.Profile) -> Gtk.Widget:
        outer, body = card(T("dash.humanize"), T("dash.humanize.desc"))
        jitter = scale(0, 50, p.jitter, 1, lambda v: self._set(p, "jitter", round(v)), width=200)
        jitter.set_sensitive(p.randomize)

        def toggled(on):
            self._set(p, "randomize", on)
            jitter.set_sensitive(on)

        body.pack_start(row(T("dash.humanize"), switch(p.randomize, toggled)), False, False, 0)
        body.pack_start(row(T("dash.variation") + " (±%)", jitter), False, False, 0)
        return outer

    def _input_card(self, p: st.Profile) -> Gtk.Widget:
        outer, body = card(T("dash.input"))
        key_btn = KeyButton(p.key, lambda v: self._set(p, "key", v or "space"), self.c.set_capturing)
        key_row = row(T("dash.key"), key_btn)

        def out_changed(v):
            self._set(p, "output", v)
            key_row.set_visible(v == "key")

        body.pack_start(row(T("dash.output"), combo([(k, T(f"out.{k}")) for k in ("left", "right", "middle", "key")],
                                                     p.output, out_changed)), False, False, 0)
        body.pack_start(key_row, False, False, 0)
        key_row.set_no_show_all(p.output != "key")
        body.pack_start(row(T("dash.press") + " (ms)", spin(0, 200, p.press_ms, 1, lambda v: self._set(p, "press_ms", v))),
                        False, False, 0)
        return outer

    def _activation_card(self, p: st.Profile) -> Gtk.Widget:
        outer, body = card(T("dash.activation"))
        body.pack_start(row(T("dash.mode"), combo([("toggle", T("mode.toggle")), ("hold", T("mode.hold"))], p.mode,
                                                   lambda v: self._set(p, "mode", v, rebind=True))), False, False, 0)
        body.pack_start(row(T("dash.hotkey"), HotkeyButton(p.hotkey, lambda v: self._set(p, "hotkey", v, rebind=True),
                                                            self.c.set_capturing)), False, False, 0)
        return outer

    def _target_card(self, p: st.Profile) -> Gtk.Widget:
        outer, body = card(T("dash.target"), T("dash.target.desc"))
        entry = Gtk.Entry(text=p.target, width_chars=14)
        entry.set_sensitive(p.restrict_to_target)
        entry.connect("changed", lambda w: self._set(p, "target", w.get_text().strip()))

        def toggled(on):
            self._set(p, "restrict_to_target", on)
            entry.set_sensitive(on)

        body.pack_start(row(T("dash.target.only"), switch(p.restrict_to_target, toggled)), False, False, 0)
        body.pack_start(row(T("dash.target.process"), entry), False, False, 0)
        return outer

    def _safe_card(self) -> Gtk.Widget:
        g = self.c.settings.general
        outer, body = card(T("dash.safe"), T("dash.safe.desc"))
        limit = spin(10, 1000, g.safe_limit_cps, 5, lambda v: self._set_general("safe_limit_cps", v))
        limit.set_sensitive(g.safe_limit)

        def toggled(on):
            self._set_general("safe_limit", on)
            limit.set_sensitive(on)

        body.pack_start(row(T("dash.safe"), switch(g.safe_limit, toggled)), False, False, 0)
        body.pack_start(row("CPS max", limit), False, False, 0)
        return outer

    def _identity_card(self, p: st.Profile) -> Gtk.Widget:
        outer, body = card(T("dash.identity"))
        name = Gtk.Entry(text=p.name, width_chars=16)
        name.connect("changed", lambda w: self._set(p, "name", w.get_text().strip() or "Profile"))
        shown = {"name": p.name}

        def commit(*_):
            if p.name != shown["name"]:
                shown["name"] = p.name
                self.rebuild_soon()
            return False

        name.connect("focus-out-event", commit)
        name.connect("activate", commit)
        body.pack_start(row(T("dash.name"), name), False, False, 0)
        body.pack_start(row(T("dash.color"), self._swatches(p.accent, lambda v: (self._set(p, "accent", v), self.c.apply_accent(), self.rebuild_soon()))),
                        False, False, 0)
        actions = Gtk.Box(spacing=8, halign=Gtk.Align.END)
        actions.pack_start(pill(T("dash.duplicate"), lambda: self.c.duplicate_profile()), False, False, 0)
        delete = pill(T("dash.delete"), lambda: self.c.delete_profile(), "danger")
        delete.set_sensitive(len(self.c.settings.profiles) > 1)
        actions.pack_start(delete, False, False, 0)
        body.pack_start(actions, False, False, 0)
        return outer

    def _swatches(self, current: str, on_pick, extra: list[tuple[str, str]] | None = None) -> Gtk.Box:
        box = Gtk.Box(spacing=6)
        for ident, text in extra or []:
            b = Gtk.Button(label=text)
            b.get_style_context().add_class("pill")
            if current == ident:
                b.get_style_context().add_class("primary")
            b.connect("clicked", lambda _b, v=ident: on_pick(v))
            box.pack_start(b, False, False, 0)
        for color in PALETTE:
            b = Gtk.Button()
            b.get_style_context().add_class("swatch")
            b.set_valign(Gtk.Align.CENTER)
            if current.lower() == color.lower():
                b.get_style_context().add_class("selected")
            prov = Gtk.CssProvider()
            prov.load_from_data(f"button {{ background: {color}; }}".encode())
            b.get_style_context().add_provider(prov, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION + 1)
            b.connect("clicked", lambda _b, v=color: on_pick(v))
            box.pack_start(b, False, False, 0)
        picker = Gtk.ColorButton(valign=Gtk.Align.CENTER)
        rgba = Gdk.RGBA()
        if current.startswith("#") and rgba.parse(current):
            picker.set_rgba(rgba)
        picker.connect("color-set", lambda w: on_pick("#%02X%02X%02X" % tuple(round(x * 255) for x in (
            w.get_rgba().red, w.get_rgba().green, w.get_rgba().blue))))
        box.pack_start(picker, False, False, 0)
        return box

    def _set(self, p: st.Profile, attr: str, value, rebind: bool = False) -> None:
        if getattr(p, attr) == value:
            return
        setattr(p, attr, value)
        self.c.profile_changed(rebind=rebind)

    def _set_general(self, attr: str, value) -> None:
        if getattr(self.c.settings.general, attr) == value:
            return
        setattr(self.c.settings.general, attr, value)
        self.c.general_changed(attr)

    # Performance ─────────────────────────────────────────────────────────

    def _performance(self, page: Gtk.Box) -> None:
        outer, body = card(T("perf.history"))
        self.spark = Sparkline(170)
        body.pack_start(self.spark, False, False, 0)
        page.pack_start(outer, False, False, 0)
        tiles = Gtk.Grid(column_spacing=16, row_spacing=16, column_homogeneous=True)
        keys = ("live", "interval", "jitter", "peak", "session", "uptime", "cpu", "ram", "threads")
        for i, key in enumerate(keys):
            tile, tb = card()
            tb.pack_start(label(T(f"perf.{key}").upper(), "section"), False, False, 0)
            value = label("—", "huge")
            self._live[f"perf_{key}"] = value
            tb.pack_start(value, False, False, 0)
            tiles.attach(tile, i % 3, i // 3, 1, 1)
        page.pack_start(tiles, False, False, 0)
        fps, fb = card(T("perf.fps"), T("perf.fps.desc"))
        fb.pack_start(label("—", "huge"), False, False, 0)
        page.pack_start(fps, False, False, 0)
        reset = Gtk.Box(halign=Gtk.Align.END)
        reset.pack_start(pill(T("perf.reset"), self.c.reset_stats), False, False, 0)
        page.pack_start(reset, False, False, 0)

    # HUD ──────────────────────────────────────────────────────────────────

    def _hud_page(self, page: Gtk.Box) -> None:
        h = self.c.settings.hud
        outer, body = card(T("hud.preview"))
        self.preview = HudPreview(lambda: self.c.settings.hud, self.c.hud_image, lambda: self.c.settings.general.animations)
        body.pack_start(self.preview, False, False, 0)
        body.pack_start(row(T("hud.enabled"), switch(h.enabled, lambda v: self._set_hud("enabled", v))), False, False, 0)
        page.pack_start(outer, False, False, 0)

        look, lb = card(T("hud.appearance"))
        lb.pack_start(row(T("hud.theme"), combo([(k, T(f"theme.{k}")) for k in ("glass", "solid", "minimal", "neon")],
                                                 h.theme, lambda v: self._set_hud("theme", v))), False, False, 0)
        lb.pack_start(row(T("hud.border"), combo([(k, T(f"border.{k}")) for k in ("none", "subtle", "accent", "glow", "animated")],
                                                  h.border, lambda v: self._set_hud("border", v))), False, False, 0)
        lb.pack_start(row(T("hud.font"), combo([(f, f) for f in FONTS], h.font, lambda v: self._set_hud("font", v))),
                      False, False, 0)
        lb.pack_start(row(T("hud.opacity"), scale(0.2, 1, h.opacity, 0.05, lambda v: self._set_hud("opacity", round(v, 2)), 2)),
                      False, False, 0)
        lb.pack_start(row(T("hud.scale"), scale(0.6, 2.5, h.scale, 0.05, lambda v: self._set_hud("scale", round(v, 2)), 2)),
                      False, False, 0)
        lb.pack_start(row(T("hud.radius"), scale(0, 30, h.radius, 1, lambda v: self._set_hud("radius", round(v)))),
                      False, False, 0)
        accent_box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        accent_box.pack_start(label(T("hud.accent")), False, False, 0)
        accent_box.pack_start(self._swatches(h.accent, lambda v: (self._set_hud("accent", v), self.rebuild_soon()),
                                             [("profile", T("hud.row.profile"))]), False, False, 0)
        lb.pack_start(accent_box, False, False, 0)

        content, cb = card(T("hud.rows"))
        for key in ("state", "cps", "profile", "clicks", "cpu"):
            chk = Gtk.CheckButton(label=T(f"hud.row.{key}"), active=getattr(h, f"show_{key}"))
            chk.connect("toggled", lambda w, k=key: self._set_hud(f"show_{k}", w.get_active()))
            cb.pack_start(chk, False, False, 0)

        img, ib = card(T("hud.image"))
        name = os.path.basename(h.image) if h.image else T("hud.image.none")
        ib.pack_start(label(name, "muted"), False, False, 0)
        ibtn = Gtk.Box(spacing=8)
        ibtn.pack_start(pill(T("hud.image.choose"), self._choose_image), False, False, 0)
        clear = pill(T("hud.image.clear"), lambda: (self._set_hud("image", ""), self.rebuild_soon()))
        clear.set_sensitive(bool(h.image))
        ibtn.pack_start(clear, False, False, 0)
        ib.pack_start(ibtn, False, False, 0)

        pos, pb = card(T("hud.position"), T("hud.edit.desc", key=hotkeys.Hotkey.parse(self.c.settings.general.hud_edit_hotkey).label(T)))
        pbtn = Gtk.Box(spacing=8)
        self.edit_btn = pill(T("hud.edit.done") if self.c.hud_editing else T("hud.edit"), self.c.toggle_hud_edit, "primary")
        pbtn.pack_start(self.edit_btn, False, False, 0)
        pbtn.pack_start(pill(T("hud.reset_pos"), self.c.reset_hud_position), False, False, 0)
        pb.pack_start(pbtn, False, False, 0)

        right = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=16)
        for w in (content, img, pos):
            right.pack_start(w, False, False, 0)
        g = Gtk.Grid(column_spacing=16, row_spacing=16, column_homogeneous=True)
        g.attach(look, 0, 0, 1, 1)
        g.attach(right, 1, 0, 1, 1)
        page.pack_start(g, False, False, 0)

    def _set_hud(self, attr: str, value) -> None:
        if getattr(self.c.settings.hud, attr) == value:
            return
        setattr(self.c.settings.hud, attr, value)
        self.c.hud_changed()
        if hasattr(self, "preview"):
            self.preview.queue_draw()

    def _choose_image(self) -> None:
        dlg = Gtk.FileChooserNative.new(T("hud.image"), self, Gtk.FileChooserAction.OPEN, None, None)
        filt = Gtk.FileFilter()
        filt.set_name(T("hud.image.filter"))
        for pattern in ("*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp", "*.bmp", "*.PNG", "*.JPG", "*.GIF"):
            filt.add_pattern(pattern)
        dlg.add_filter(filt)
        if dlg.run() == Gtk.ResponseType.ACCEPT:
            self._set_hud("image", dlg.get_filename() or "")
            self.rebuild_soon()
        dlg.destroy()

    # Settings ─────────────────────────────────────────────────────────────

    def _settings_page(self, page: Gtk.Box) -> None:
        g = self.c.settings.general
        gen, gb = card(T("set.general"))
        gb.pack_start(row(T("set.language"), combo([("auto", T("lang.auto")), ("en", T("lang.en")), ("fr", T("lang.fr"))],
                                                    g.language, lambda v: self._set_general("language", v))), False, False, 0)
        for attr, key in (("autostart", "set.autostart"), ("start_in_tray", "set.start_tray"),
                          ("close_to_tray", "set.close_tray"), ("tray_enabled", "set.tray"), ("animations", "set.animations")):
            gb.pack_start(row(T(key), switch(getattr(g, attr), lambda v, a=attr: self._set_general(a, v))), False, False, 0)

        keys, kb = card(T("set.shortcuts"), T("set.shortcuts.desc"))
        for attr, key in (("emergency_hotkey", "set.emergency"), ("hud_toggle_hotkey", "set.hud_toggle"),
                          ("hud_edit_hotkey", "set.hud_edit")):
            kb.pack_start(row(T(key), HotkeyButton(getattr(g, attr), lambda v, a=attr: self._set_general(a, v),
                                                    self.c.set_capturing)), False, False, 0)

        data, db = card(T("set.data"))
        db.pack_start(row(self.c.store.path, pill(T("set.open_folder"), self.c.open_config_folder)), False, False, 0)
        db.pack_start(row(T("set.reset"), pill(T("common.reset"), self._confirm_reset, "danger")), False, False, 0)

        about, ab = card(T("set.about"))
        session = os.environ.get("XDG_SESSION_TYPE", "x11") or "x11"
        for title, value in ((T("about.version"), __version__), (T("about.session"), session.upper()),
                             (T("about.shortcuts"), T("about.ok") if self.c.hotkeys_ok else T("about.unavailable"))):
            ab.pack_start(row(title, label(value, "muted")), False, False, 0)
        ab.pack_start(label(T("about.fair"), "card-sub", wrap=True), False, False, 0)
        page.pack_start(grid2([gen, keys, data, about]), False, False, 0)

    def _confirm_reset(self) -> None:
        dlg = Gtk.MessageDialog(transient_for=self, modal=True, message_type=Gtk.MessageType.QUESTION,
                                buttons=Gtk.ButtonsType.NONE, text=T("set.reset.confirm"))
        dlg.add_button(T("common.cancel"), Gtk.ResponseType.CANCEL)
        dlg.add_button(T("common.reset"), Gtk.ResponseType.OK)
        if dlg.run() == Gtk.ResponseType.OK:
            self.c.reset_settings()
        dlg.destroy()

    # ── live data ──────────────────────────────────────────────────────────

    def update_state(self, state: str) -> None:
        p = self.c.settings.profile()
        hk = hotkeys.Hotkey.parse(p.hotkey).label(T)
        text = T(f"state.{state}", target=p.target or "?") if state != "idle" else T("state.idle")
        if hasattr(self, "state_label"):
            ctx = self.state_label.get_style_context()
            for c in ("state-clicking", "state-paused", "state-idle"):
                ctx.remove_class(c)
            ctx.add_class("state-clicking" if state == "clicking" else "state-paused" if state.startswith("paused") else "state-idle")
            self.state_label.set_text(text)
            self.hint_label.set_text(T("ring.hint", key=hk))
            capped = st.effective_cps(p, self.c.settings.general) < p.cps
            self.cap_label.set_text(T("dash.safe.capped", cps=f"{st.effective_cps(p, self.c.settings.general):g}") if capped else "")
            self.cap_label.set_visible(capped)
        self.header_power.set_label(("■  " + T("tray.stop")) if self.c.engine.active else ("▶  " + T("tray.start")))
        ctx = self.header_power.get_style_context()
        (ctx.add_class if self.c.engine.active else ctx.remove_class)("primary")

    def refresh_live(self, force: bool = False) -> None:
        snap, met = self.c.last_snapshot, self.c.last_metrics
        p = self.c.settings.profile()
        target = st.effective_cps(p, self.c.settings.general)
        live = snap.get("cps", 0.0) if self.c.engine.state == "clicking" else 0.0
        if hasattr(self, "ring"):
            self.ring.set(live, target, self.c.engine.state, p.accent)
        lv = self._live
        if "hero_profile" in lv:
            lv["hero_profile"].set_text(p.name)
            lv["hero_real"].set_text(f"{live:.1f}")
            lv["hero_session"].set_text(fmt_int(snap.get("session", 0)))
            lv["hero_peak"].set_text(f"{snap.get('peak', 0):.1f}")
        if self.page == "performance" or force:
            if "perf_live" in lv:
                lv["perf_live"].set_text(f"{live:.1f}")
                lv["perf_interval"].set_text(f"{snap.get('interval_ms', 0):.2f} ms" if live else "—")
                lv["perf_jitter"].set_text(f"{snap.get('jitter_ms', 0):.2f} ms" if live else "—")
                lv["perf_peak"].set_text(f"{snap.get('peak', 0):.1f}")
                lv["perf_session"].set_text(fmt_int(snap.get("session", 0)))
                lv["perf_uptime"].set_text(fmt_duration(self.c.stats.uptime()))
                lv["perf_cpu"].set_text(f"{met.get('cpu', 0):.1f} %")
                lv["perf_ram"].set_text(f"{met.get('rss', 0) / 1048576:.0f} MB")
                lv["perf_threads"].set_text(str(met.get("threads", 0)))
            if hasattr(self, "spark"):
                self.spark.set_values(self.c.history, p.accent)
