"""Custom cairo widgets: animated background, power ring, sparkline, shortcut recorder."""
from __future__ import annotations

import math
import time

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
from gi.repository import Gdk, GLib, Gtk  # noqa: E402

from . import hotkeys  # noqa: E402
from .i18n import T  # noqa: E402


def rgb(hex_color: str) -> tuple[float, float, float]:
    h = (hex_color or "#7C5CFF").lstrip("#")
    if len(h) == 3:
        h = "".join(c * 2 for c in h)
    try:
        return tuple(int(h[i:i + 2], 16) / 255 for i in (0, 2, 4))  # type: ignore[return-value]
    except ValueError:
        return (0.486, 0.361, 1.0)


def mix(a, b, t):
    return tuple(x + (y - x) * t for x, y in zip(a, b))


def rounded_rect(cr, x, y, w, h, r):
    r = max(0.0, min(r, w / 2, h / 2))
    cr.new_sub_path()
    cr.arc(x + w - r, y + r, r, -math.pi / 2, 0)
    cr.arc(x + w - r, y + h - r, r, 0, math.pi / 2)
    cr.arc(x + r, y + h - r, r, math.pi / 2, math.pi)
    cr.arc(x + r, y + r, r, math.pi, 3 * math.pi / 2)
    cr.close_path()


class Animator:
    """Runs `tick()` at ~30 fps only while the widget is mapped and `wanted()` is true."""

    def __init__(self, widget: Gtk.Widget, tick, wanted, interval_ms: int = 33) -> None:
        self._widget, self._tick, self._wanted, self._interval = widget, tick, wanted, interval_ms
        self._source = 0
        widget.connect("map", lambda *_: self.update())
        widget.connect("unmap", lambda *_: self._stop())

    def update(self) -> None:
        if self._wanted() and self._widget.get_mapped():
            if not self._source:
                self._source = GLib.timeout_add(self._interval, self._run, priority=GLib.PRIORITY_DEFAULT_IDLE)
        else:
            self._stop()

    def _run(self) -> bool:
        if not (self._wanted() and self._widget.get_mapped()):
            self._source = 0
            return False
        self._tick()
        return True

    def _stop(self) -> None:
        if self._source:
            GLib.source_remove(self._source)
            self._source = 0


class Backdrop(Gtk.DrawingArea):
    """Deep background with slowly drifting colour blobs (the glass panels sit on top)."""

    BLOBS = [((0.49, 0.36, 1.00), 0.18, 0.12, 0.55, 0.050),
             ((0.13, 0.83, 0.93), 0.85, 0.20, 0.45, 0.037),
             ((0.96, 0.25, 0.47), 0.70, 0.95, 0.50, 0.043),
             ((0.20, 0.83, 0.60), 0.10, 0.85, 0.38, 0.031)]

    def __init__(self, animations) -> None:
        super().__init__()
        self._t0 = time.monotonic()
        self.accent = (0.49, 0.36, 1.00)
        self.anim = Animator(self, self.queue_draw, animations, 40)
        self.connect("draw", self._draw)

    def _draw(self, _w, cr) -> bool:
        w, h = self.get_allocated_width(), self.get_allocated_height()
        cr.set_source_rgb(0.043, 0.047, 0.071)
        cr.paint()
        t = time.monotonic() - self._t0
        import cairo
        for i, (color, bx, by, br, speed) in enumerate(self.BLOBS):
            if i == 0:
                color = self.accent
            x = (bx + 0.08 * math.sin(t * speed * 6.28 + i)) * w
            y = (by + 0.08 * math.cos(t * speed * 5.0 + i * 2)) * h
            r = br * max(w, h)
            g = cairo.RadialGradient(x, y, 0, x, y, r)
            g.add_color_stop_rgba(0, *color, 0.30)
            g.add_color_stop_rgba(0.55, *color, 0.10)
            g.add_color_stop_rgba(1, *color, 0.0)
            cr.set_source(g)
            cr.paint()
        return False


class PowerRing(Gtk.DrawingArea):
    """The big start/stop control: live CPS in the centre, an animated gradient arc around it."""

    def __init__(self, on_click, animations) -> None:
        super().__init__()
        self.set_size_request(210, 210)
        self.add_events(Gdk.EventMask.BUTTON_PRESS_MASK | Gdk.EventMask.ENTER_NOTIFY_MASK |
                        Gdk.EventMask.LEAVE_NOTIFY_MASK)
        self.set_tooltip_text("")
        self._on_click = on_click
        self._animations = animations
        self.value = 0.0
        self._shown = 0.0
        self.maximum = 20.0
        self.state = "idle"
        self.accent = rgb("#7C5CFF")
        self._hover = 0.0
        self._hovering = False
        self._phase = 0.0
        self.anim = Animator(self, self._tick, lambda: self._busy(), 16)
        self.connect("draw", self._draw)
        self.connect("button-press-event", self._press)
        self.connect("enter-notify-event", lambda *_: self._set_hover(True))
        self.connect("leave-notify-event", lambda *_: self._set_hover(False))

    def _set_hover(self, on: bool) -> None:
        self._hovering = on
        self.anim.update()
        self.queue_draw()

    def _press(self, _w, ev) -> bool:
        if ev.button == 1 and ev.type == Gdk.EventType.BUTTON_PRESS:
            self._on_click()
        return True

    def set(self, value: float, maximum: float, state: str, accent: str) -> None:
        self.value, self.maximum, self.state, self.accent = value, max(maximum, 1.0), state, rgb(accent)
        if not self._animations():
            self._shown = value
        self.anim.update()
        self.queue_draw()

    def _busy(self) -> bool:
        if not self._animations():
            return False
        return (abs(self._shown - self.value) > 0.05 or self.state == "clicking" or
                abs(self._hover - (1.0 if self._hovering else 0.0)) > 0.01)

    def _tick(self) -> None:
        self._shown += (self.value - self._shown) * 0.18
        self._hover += ((1.0 if self._hovering else 0.0) - self._hover) * 0.2
        self._phase = (self._phase + 0.012) % 1.0
        self.queue_draw()

    def _draw(self, _w, cr) -> bool:
        import cairo
        w, h = self.get_allocated_width(), self.get_allocated_height()
        cx, cy = w / 2, h / 2
        r = min(w, h) / 2 - 16
        active = self.state == "clicking"
        paused = self.state.startswith("paused")
        a = self.accent
        # glow
        glow = cairo.RadialGradient(cx, cy, r * 0.6, cx, cy, r + 16)
        glow.add_color_stop_rgba(0, *a, 0.0)
        glow.add_color_stop_rgba(0.7, *a, 0.10 + 0.18 * active + 0.06 * self._hover)
        glow.add_color_stop_rgba(1, *a, 0.0)
        cr.set_source(glow)
        cr.paint()
        # disc
        cr.arc(cx, cy, r - 12, 0, 2 * math.pi)
        disc = cairo.LinearGradient(0, cy - r, 0, cy + r)
        disc.add_color_stop_rgba(0, 1, 1, 1, 0.09 + 0.03 * self._hover)
        disc.add_color_stop_rgba(1, 1, 1, 1, 0.02)
        cr.set_source(disc)
        cr.fill_preserve()
        cr.set_source_rgba(1, 1, 1, 0.10)
        cr.set_line_width(1)
        cr.stroke()
        # track
        cr.set_line_width(10)
        cr.set_line_cap(cairo.LINE_CAP_ROUND)
        cr.arc(cx, cy, r, 0, 2 * math.pi)
        cr.set_source_rgba(1, 1, 1, 0.07)
        cr.stroke()
        # value arc, drawn as short segments for a sweep gradient
        frac = max(0.0, min(1.0, self._shown / self.maximum))
        if active and frac < 0.02:
            frac = 0.02
        start = -math.pi / 2
        segs = int(frac * 90) + 1 if frac > 0.002 else 0
        light = mix(a, (1, 1, 1), 0.45)
        for i in range(segs):
            t0, t1 = i / segs, (i + 1) / segs
            col = mix(mix(a, (0.13, 0.83, 0.93), 0.5) if not paused else (0.96, 0.62, 0.04), light,
                      0.5 + 0.5 * math.sin((t0 + self._phase) * 2 * math.pi)) if active else a
            cr.set_source_rgba(*col, 0.95 if active or paused else 0.55)
            cr.arc(cx, cy, r, start + t0 * frac * 2 * math.pi, start + t1 * frac * 2 * math.pi + 0.01)
            cr.stroke()
        # texts
        cr.select_font_face("Ubuntu", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_BOLD)
        cr.set_font_size(r * 0.42)
        text = f"{self._shown:.0f}" if self._shown >= 10 or not active else f"{self._shown:.1f}"
        if not active and self.value < 0.05:
            text = "0"
        ext = cr.text_extents(text)
        cr.move_to(cx - ext.x_advance / 2, cy + r * 0.10)
        cr.set_source_rgba(1, 1, 1, 0.96)
        cr.show_text(text)
        cr.select_font_face("Ubuntu", cairo.FONT_SLANT_NORMAL, cairo.FONT_WEIGHT_NORMAL)
        cr.set_font_size(r * 0.12)
        sub = T("ring.cps")
        ext = cr.text_extents(sub)
        cr.move_to(cx - ext.x_advance / 2, cy + r * 0.32)
        cr.set_source_rgba(1, 1, 1, 0.5)
        cr.show_text(sub)
        # state dot
        dot = (0.20, 0.83, 0.60) if active else (0.96, 0.62, 0.04) if paused else (0.55, 0.57, 0.65)
        cr.arc(cx, cy - r * 0.42, 4.5, 0, 2 * math.pi)
        cr.set_source_rgb(*dot)
        cr.fill()
        return False


class Sparkline(Gtk.DrawingArea):
    def __init__(self, height: int = 150) -> None:
        super().__init__()
        self.set_size_request(-1, height)
        self.values: list[float] = []
        self.accent = rgb("#7C5CFF")
        self.connect("draw", self._draw)

    def set_values(self, values, accent: str) -> None:
        self.values, self.accent = list(values), rgb(accent)
        self.queue_draw()

    def _draw(self, _w, cr) -> bool:
        import cairo
        w, h = self.get_allocated_width(), self.get_allocated_height()
        pad = 8
        cr.set_source_rgba(1, 1, 1, 0.05)
        cr.set_line_width(1)
        for i in range(1, 4):
            y = pad + (h - 2 * pad) * i / 4
            cr.move_to(0, y + 0.5)
            cr.line_to(w, y + 0.5)
        cr.stroke()
        vals = self.values
        if len(vals) < 2:
            return False
        top = max(max(vals) * 1.15, 1.0)
        step = w / (len(vals) - 1)
        pts = [(i * step, h - pad - (v / top) * (h - 2 * pad)) for i, v in enumerate(vals)]
        cr.move_to(*pts[0])
        for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
            mx = (x0 + x1) / 2
            cr.curve_to(mx, y0, mx, y1, x1, y1)
        path = cr.copy_path()
        cr.line_to(w, h)
        cr.line_to(0, h)
        cr.close_path()
        fill = cairo.LinearGradient(0, 0, 0, h)
        fill.add_color_stop_rgba(0, *self.accent, 0.35)
        fill.add_color_stop_rgba(1, *self.accent, 0.0)
        cr.set_source(fill)
        cr.fill()
        cr.append_path(path)
        cr.set_source_rgba(*mix(self.accent, (1, 1, 1), 0.25), 1)
        cr.set_line_width(2)
        cr.stroke()
        x, y = pts[-1]
        cr.arc(x - 3, y, 3.5, 0, 2 * math.pi)
        cr.set_source_rgb(1, 1, 1)
        cr.fill()
        return False


class HotkeyButton(Gtk.Button):
    """Click, then press a key (with modifiers) or a middle / side mouse button. Esc cancels, Backspace clears."""

    def __init__(self, value: str, on_change, on_capture, allow_mouse: bool = True) -> None:
        super().__init__()
        self.get_style_context().add_class("pill")
        self.get_style_context().add_class("hotkey")
        self.value = value
        self._on_change = on_change
        self._on_capture = on_capture       # callable(bool): suspend global shortcuts while recording
        self._allow_mouse = allow_mouse
        self._capturing = False
        self.add_events(Gdk.EventMask.KEY_PRESS_MASK | Gdk.EventMask.BUTTON_PRESS_MASK)
        self.connect("clicked", self._begin)
        self.connect("key-press-event", self._key)
        self.connect("button-press-event", self._button)
        self.connect("focus-out-event", lambda *_: self._end())
        self.refresh()

    def refresh(self) -> None:
        self.set_label(T("hotkey.press") if self._capturing else hotkeys.Hotkey.parse(self.value).label(T))

    def set_value(self, value: str) -> None:
        self.value = value
        self.refresh()

    def _begin(self, *_):
        if self._capturing:
            return
        self._capturing = True
        self.get_style_context().add_class("capturing")
        self._on_capture(True)
        self.grab_focus()
        self.refresh()

    def _end(self) -> None:
        if not self._capturing:
            return
        self._capturing = False
        self.get_style_context().remove_class("capturing")
        self._on_capture(False)
        self.refresh()

    def _commit(self, value: str) -> None:
        self.value = value
        self._end()
        self._on_change(value)

    def _key(self, _w, ev) -> bool:
        if not self._capturing:
            return False
        name = Gdk.keyval_name(Gdk.keyval_to_lower(ev.keyval)) or ""
        if name == "Escape":
            self._end()
            return True
        if name == "BackSpace":
            self._commit("")
            return True
        if hotkeys.is_modifier_keysym(name) or not name:
            return True
        mods = []
        st = ev.state
        if st & Gdk.ModifierType.CONTROL_MASK:
            mods.append("Ctrl")
        if st & Gdk.ModifierType.SHIFT_MASK:
            mods.append("Shift")
        if st & Gdk.ModifierType.MOD1_MASK:
            mods.append("Alt")
        if st & Gdk.ModifierType.SUPER_MASK or st & Gdk.ModifierType.MOD4_MASK:
            mods.append("Super")
        self._commit(hotkeys.Hotkey(name, tuple(mods)).serialize())
        return True

    def _button(self, _w, ev) -> bool:
        if not self._capturing or ev.type != Gdk.EventType.BUTTON_PRESS:
            return False
        names = {2: "MouseMiddle", 8: "Mouse4", 9: "Mouse5"}
        if self._allow_mouse and ev.button in names:
            self._commit(names[ev.button])
            return True
        return ev.button != 1


class KeyButton(HotkeyButton):
    """Picks a single key (no modifiers, no mouse) for the 'keyboard key' output."""

    def __init__(self, value: str, on_change, on_capture) -> None:
        super().__init__(value, on_change, on_capture, allow_mouse=False)

    def refresh(self) -> None:
        self.set_label(T("hotkey.press") if self._capturing else hotkeys.key_label(self.value, T) if self.value else T("hotkey.none"))

    def _key(self, _w, ev) -> bool:
        if not self._capturing:
            return False
        name = Gdk.keyval_name(Gdk.keyval_to_lower(ev.keyval)) or ""
        if name == "Escape":
            self._end()
        elif name:
            self._commit(name)
        return True
