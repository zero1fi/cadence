"""In-game HUD: a transparent, always-on-top, click-through overlay window drawn with cairo."""
from __future__ import annotations

import colorsys
import math
import time
from dataclasses import dataclass

import gi

gi.require_version("Gtk", "3.0")
gi.require_version("Gdk", "3.0")
gi.require_version("GdkPixbuf", "2.0")
gi.require_version("Pango", "1.0")
gi.require_version("PangoCairo", "1.0")
from gi.repository import Gdk, GdkPixbuf, GLib, Gtk, Pango, PangoCairo  # noqa: E402

from .i18n import T  # noqa: E402
from .widgets import mix, rgb, rounded_rect  # noqa: E402


@dataclass
class HudModel:
    state: str = "idle"
    cps: float = 0.0
    profile: str = ""
    accent: str = "#7C5CFF"
    clicks: int = 0
    cpu: float = 0.0


class HudImage:
    """A still image or an animated GIF, scaled once per frame to the HUD's height."""

    def __init__(self) -> None:
        self.path = ""
        self._still: GdkPixbuf.Pixbuf | None = None
        self._anim_iter = None
        self._frame: GdkPixbuf.Pixbuf | None = None
        self._scaled: GdkPixbuf.Pixbuf | None = None
        self._scaled_for: tuple | None = None
        self.animated = False

    def load(self, path: str) -> None:
        if path == self.path:
            return
        self.path = path
        self._still = self._anim_iter = self._frame = self._scaled = None
        self._scaled_for = None
        self.animated = False
        if not path:
            return
        try:
            anim = GdkPixbuf.PixbufAnimation.new_from_file(path)
        except GLib.Error:
            return
        if anim.is_static_image():
            self._still = anim.get_static_image()
        else:
            self.animated = True
            self._anim_iter = anim.get_iter(None)
            self._frame = self._anim_iter.get_pixbuf()

    def advance(self) -> bool:
        """Moves an animated GIF to the current frame; True if it changed."""
        if self._anim_iter is not None and self._anim_iter.advance(None):
            self._frame = self._anim_iter.get_pixbuf()
            self._scaled_for = None
            return True
        return False

    def delay_ms(self) -> int:
        if self._anim_iter is None:
            return 0
        d = self._anim_iter.get_delay_time()
        return max(20, d) if d > 0 else 100

    def pixbuf(self, height: int) -> GdkPixbuf.Pixbuf | None:
        src = self._frame if self.animated else self._still
        if src is None or height < 4:
            return None
        key = (id(src), height)
        if self._scaled_for != key:
            w = max(1, round(src.get_width() * height / src.get_height()))
            self._scaled = src.scale_simple(w, height, GdkPixbuf.InterpType.BILINEAR)
            self._scaled_for = key
        return self._scaled


def _layout(cr, text: str, font: str, size: float, bold: bool = False):
    lay = PangoCairo.create_layout(cr)
    desc = Pango.FontDescription.from_string(f"{font} Bold" if bold else font)
    desc.set_absolute_size(max(size, 1.0) * Pango.SCALE)
    lay.set_font_description(desc)
    lay.set_text(text, -1)
    return lay


def _rows(hs, model: HudModel) -> list[tuple[str, str]]:
    rows = []
    if hs.show_cps:
        rows.append((T("hudrow.cps"), f"{model.cps:.0f}" if model.cps >= 10 else f"{model.cps:.1f}"))
    if hs.show_clicks:
        rows.append((T("hudrow.clicks"), f"{model.clicks:,}".replace(",", " ")))
    if hs.show_cpu:
        rows.append((T("hudrow.cpu"), f"{model.cpu:.1f} %"))
    return rows


def margin(hs) -> float:
    return (14 if hs.border in ("glow", "animated") or hs.theme == "neon" else 4) * hs.scale


def measure(cr, hs, model: HudModel, image: HudImage) -> tuple[int, int]:
    return draw(cr, hs, model, image, 0.0, measure_only=True)


def draw(cr, hs, model: HudModel, image: HudImage, t: float, measure_only: bool = False, editing: bool = False):
    """Draws the HUD at (0, 0) of `cr`; returns the full size including the glow margin."""
    s = hs.scale
    m = margin(hs)
    pad = 12 * s
    font = hs.font or "Ubuntu"
    accent = rgb(model.accent if hs.accent == "profile" else hs.accent)
    active = model.state == "clicking"
    paused = model.state.startswith("paused")
    state_text = T("hud.on") if active else T("hud.paused") if paused else T("hud.off")
    dot = (0.20, 0.83, 0.60) if active else (0.96, 0.62, 0.04) if paused else (0.55, 0.57, 0.65)

    title_lay = _layout(cr, state_text, font, 13 * s, bold=True) if hs.show_state else None
    prof_lay = _layout(cr, model.profile, font, 11 * s) if hs.show_profile and model.profile else None
    rows = [(_layout(cr, k.upper(), font, 9.5 * s), _layout(cr, v, font, 15 * s, bold=True)) for k, v in _rows(hs, model)]

    def px(lay):
        if lay is None:
            return 0, 0
        w, h = lay.get_pixel_size()
        return w, h

    header_h = max(px(title_lay)[1], px(prof_lay)[1])
    header_w = (14 * s + px(title_lay)[0] if title_lay else 0) + (10 * s + px(prof_lay)[0] if prof_lay else 0)
    col_w = [max(px(k)[0], px(v)[0]) for k, v in rows]
    rows_w = sum(col_w) + 16 * s * max(0, len(rows) - 1)
    rows_h = max((px(k)[1] + px(v)[1] for k, v in rows), default=0)
    content_w = max(header_w, rows_w, 60 * s)
    content_h = header_h + (8 * s if header_h and rows_h else 0) + rows_h
    img_h = int(content_h)
    pix = image.pixbuf(img_h) if image.path else None
    img_w = pix.get_width() + 10 * s if pix else 0
    card_w = pad * 2 + img_w + content_w
    card_h = pad * 2 + max(content_h, 18 * s)
    total = (int(math.ceil(card_w + 2 * m)), int(math.ceil(card_h + 2 * m)))
    if measure_only:
        return total

    import cairo
    op = max(0.15, min(1.0, hs.opacity))
    r = hs.radius * s
    x0, y0 = m, m

    # border glow underneath
    if hs.border in ("glow", "animated") or hs.theme == "neon":
        for i in range(6, 0, -1):
            rounded_rect(cr, x0 - i * 1.6 * s, y0 - i * 1.6 * s, card_w + i * 3.2 * s, card_h + i * 3.2 * s, r + i * 1.6 * s)
            cr.set_source_rgba(*accent, 0.05 * op * (1.5 if active else 1))
            cr.fill()

    # card body
    rounded_rect(cr, x0, y0, card_w, card_h, r)
    if hs.theme == "glass":
        g = cairo.LinearGradient(0, y0, 0, y0 + card_h)
        g.add_color_stop_rgba(0, *mix((0.10, 0.10, 0.16), accent, 0.12), 0.78 * op)
        g.add_color_stop_rgba(1, 0.05, 0.05, 0.09, 0.70 * op)
        cr.set_source(g)
        cr.fill_preserve()
        cr.save()
        cr.clip()
        hl = cairo.LinearGradient(0, y0, 0, y0 + card_h * 0.5)
        hl.add_color_stop_rgba(0, 1, 1, 1, 0.10 * op)
        hl.add_color_stop_rgba(1, 1, 1, 1, 0.0)
        cr.set_source(hl)
        cr.paint()
        cr.restore()
    elif hs.theme == "solid":
        cr.set_source_rgba(0.075, 0.078, 0.11, op)
        cr.fill_preserve()
    elif hs.theme == "neon":
        cr.set_source_rgba(0.03, 0.03, 0.06, 0.85 * op)
        cr.fill_preserve()
    else:  # minimal: no panel, only a soft shadow behind the text
        cr.set_source_rgba(0, 0, 0, 0.18 * op)
        cr.fill_preserve()

    # border
    border = "accent" if hs.theme == "neon" and hs.border in ("none", "subtle") else hs.border
    if border != "none" and hs.theme != "minimal" or editing:
        cr.set_line_width(max(1.0, 1.4 * s))
        if editing:
            cr.set_source_rgba(1, 1, 1, 0.9)
            cr.set_dash([6 * s, 4 * s], (t * 30) % 10)
        elif border == "subtle":
            cr.set_source_rgba(1, 1, 1, 0.13 * op)
        elif border == "animated":
            ang = t * 1.6
            cx, cy = x0 + card_w / 2, y0 + card_h / 2
            dx, dy = math.cos(ang) * card_w / 2, math.sin(ang) * card_h / 2
            g = cairo.LinearGradient(cx - dx, cy - dy, cx + dx, cy + dy)
            h, l_, sat = colorsys.rgb_to_hls(*accent)
            for k in range(5):
                c = colorsys.hls_to_rgb((h + k * 0.12 + t * 0.05) % 1.0, max(0.5, l_), max(0.7, sat))
                g.add_color_stop_rgba(k / 4, *c, 0.95)
            cr.set_source(g)
            cr.set_line_width(max(1.5, 2 * s))
        else:
            cr.set_source_rgba(*accent, 0.85)
        cr.stroke()
        cr.set_dash([], 0)
    else:
        cr.new_path()

    # image
    x = x0 + pad
    if pix:
        cr.save()
        rounded_rect(cr, x, y0 + pad, pix.get_width(), pix.get_height(), 6 * s)
        cr.clip()
        Gdk.cairo_set_source_pixbuf(cr, pix, x, y0 + pad)
        cr.paint()
        cr.restore()
        x += img_w

    shadow = hs.theme == "minimal"

    def text(lay, tx, ty, color, alpha):
        if shadow:
            cr.move_to(tx + 1, ty + 1)
            cr.set_source_rgba(0, 0, 0, 0.75)
            PangoCairo.show_layout(cr, lay)
        cr.move_to(tx, ty)
        cr.set_source_rgba(*color, alpha)
        PangoCairo.show_layout(cr, lay)

    y = y0 + pad
    if header_h:
        hx = x
        if title_lay:
            tw, th = px(title_lay)
            cr.arc(hx + 4 * s, y + header_h / 2, 4 * s, 0, 2 * math.pi)
            cr.set_source_rgb(*dot)
            cr.fill()
            if active:
                pulse = 0.5 + 0.5 * math.sin(t * 6)
                cr.arc(hx + 4 * s, y + header_h / 2, (5 + 3 * pulse) * s, 0, 2 * math.pi)
                cr.set_source_rgba(*dot, 0.25 * (1 - pulse))
                cr.fill()
            text(title_lay, hx + 14 * s, y + (header_h - th) / 2, (1, 1, 1), 0.97)
            hx += 14 * s + tw + 10 * s
        if prof_lay:
            pw, ph = px(prof_lay)
            text(prof_lay, hx, y + (header_h - ph) / 2, mix(accent, (1, 1, 1), 0.35), 0.95)
        y += header_h + (8 * s if rows else 0)
    cx = x
    for (k, v), cw in zip(rows, col_w):
        text(k, cx, y, (1, 1, 1), 0.5)
        text(v, cx, y + px(k)[1], (1, 1, 1), 0.97)
        cx += cw + 16 * s
    return total


class HudWindow(Gtk.Window):
    """Override-redirect overlay above every window (fullscreen games included).

    The input shape is empty, so every click goes straight through to the game. In edit
    mode the shape is restored: drag to move, scroll to resize, as on Windows.
    """

    def __init__(self, settings_getter, on_moved, on_scaled) -> None:
        super().__init__(type=Gtk.WindowType.POPUP)
        self._settings = settings_getter
        self._on_moved = on_moved
        self._on_scaled = on_scaled
        self.model = HudModel()
        self.image = HudImage()
        self.editing = False
        self._drag: tuple[float, float] | None = None
        self._t0 = time.monotonic()
        self._anim_source = 0
        self._gif_source = 0
        self.set_app_paintable(True)
        self.set_accept_focus(False)
        self.set_keep_above(True)
        self.set_skip_taskbar_hint(True)
        self.set_skip_pager_hint(True)
        self.set_type_hint(Gdk.WindowTypeHint.NOTIFICATION)
        visual = self.get_screen().get_rgba_visual()
        self._composited = bool(visual and self.get_screen().is_composited())
        if visual:
            self.set_visual(visual)
        self.add_events(Gdk.EventMask.BUTTON_PRESS_MASK | Gdk.EventMask.BUTTON_RELEASE_MASK |
                        Gdk.EventMask.POINTER_MOTION_MASK | Gdk.EventMask.SCROLL_MASK)
        self.connect("draw", self._draw)
        self.connect("realize", lambda *_: self._apply_input_shape())
        self.connect("button-press-event", self._press)
        self.connect("button-release-event", self._release)
        self.connect("motion-notify-event", self._motion)
        self.connect("scroll-event", self._scroll)
        self.connect("map", lambda *_: self._update_timers())
        self.connect("unmap", lambda *_: self._stop_timers())

    # ── content ─────────────────────────────────────────────────────────────

    def update(self, model: HudModel | None = None) -> None:
        if model is not None:
            self.model = model
        hs = self._settings()
        self.image.load(hs.image)
        self._resize_to_content()
        self._update_timers()
        self.queue_draw()

    def _resize_to_content(self) -> None:
        import cairo
        surf = cairo.ImageSurface(cairo.FORMAT_ARGB32, 1, 1)
        w, h = measure(cairo.Context(surf), self._settings(), self.model, self.image)
        cw, ch = self.get_size()
        if (w, h) != (cw, ch):
            self.resize(w, h)
            self.set_size_request(w, h)

    def _draw(self, _w, cr) -> bool:
        import cairo
        cr.set_operator(cairo.OPERATOR_SOURCE)
        if self._composited:
            cr.set_source_rgba(0, 0, 0, 0)
        else:
            cr.set_source_rgb(0.05, 0.05, 0.08)  # no compositor: an opaque box is all X can do
        cr.paint()
        cr.set_operator(cairo.OPERATOR_OVER)
        draw(cr, self._settings(), self.model, self.image, time.monotonic() - self._t0, editing=self.editing)
        return False

    def _needs_animation(self) -> bool:
        hs = self._settings()
        return self.editing or hs.border == "animated" or (self.model.state == "clicking" and hs.show_state)

    def _update_timers(self) -> None:
        if not self.get_mapped():
            return
        if self._needs_animation() and not self._anim_source:
            self._anim_source = GLib.timeout_add(33, self._anim_tick, priority=GLib.PRIORITY_DEFAULT_IDLE)
        if self.image.animated and not self._gif_source:
            self._gif_source = GLib.timeout_add(self.image.delay_ms(), self._gif_tick)

    def _stop_timers(self) -> None:
        for name in ("_anim_source", "_gif_source"):
            src = getattr(self, name)
            if src:
                GLib.source_remove(src)
                setattr(self, name, 0)

    def _anim_tick(self) -> bool:
        if not self.get_mapped() or not self._needs_animation():
            self._anim_source = 0
            return False
        self.queue_draw()
        return True

    def _gif_tick(self) -> bool:
        self._gif_source = 0
        if not self.get_mapped() or not self.image.animated:
            return False
        if self.image.advance():
            self.queue_draw()
        self._gif_source = GLib.timeout_add(self.image.delay_ms(), self._gif_tick)
        return False

    # ── placement & editing ─────────────────────────────────────────────────

    def place(self) -> None:
        hs = self._settings()
        display = Gdk.Display.get_default()
        mon = None
        for i in range(display.get_n_monitors()):
            if display.get_monitor(i).get_model() == hs.monitor and hs.monitor:
                mon = display.get_monitor(i)
        mon = mon or display.get_primary_monitor() or display.get_monitor(0)
        geo = mon.get_geometry()
        w, h = self.get_size()
        if hs.x < 0 or hs.y < 0:
            x, y = geo.x + 24, geo.y + 24
        else:
            x, y = hs.x, hs.y
            # keep it reachable if a monitor was unplugged
            if not any(_contains(display.get_monitor(i).get_geometry(), x + w // 2, y + h // 2)
                       for i in range(display.get_n_monitors())):
                x, y = geo.x + 24, geo.y + 24
        self.move(x, y)

    def set_editing(self, editing: bool) -> None:
        self.editing = editing
        self._apply_input_shape()
        self._update_timers()
        self.queue_draw()

    def _apply_input_shape(self) -> None:
        gdk_window = self.get_window()
        if gdk_window is None:
            return
        import cairo
        self.input_shape_combine_region(None if self.editing else cairo.Region())

    def _press(self, _w, ev) -> bool:
        if self.editing and ev.button == 1:
            x, y = self.get_position()
            self._drag = (ev.x_root - x, ev.y_root - y)
        return True

    def _motion(self, _w, ev) -> bool:
        if self._drag:
            self.move(int(ev.x_root - self._drag[0]), int(ev.y_root - self._drag[1]))
        return True

    def _release(self, _w, ev) -> bool:
        if self._drag:
            self._drag = None
            x, y = self.get_position()
            display = Gdk.Display.get_default()
            mon = display.get_monitor_at_point(int(ev.x_root), int(ev.y_root))
            self._on_moved(x, y, mon.get_model() if mon else "")
        return True

    def _scroll(self, _w, ev) -> bool:
        if not self.editing:
            return False
        direction = ev.direction
        if direction == Gdk.ScrollDirection.SMOOTH:
            _, _, dy = ev.get_scroll_deltas()
            step = -0.05 if dy > 0 else 0.05
        else:
            step = 0.05 if direction == Gdk.ScrollDirection.UP else -0.05 if direction == Gdk.ScrollDirection.DOWN else 0
        if step:
            self._on_scaled(step)
        return True


def _contains(rect, x, y) -> bool:
    return rect.x <= x < rect.x + rect.width and rect.y <= y < rect.y + rect.height


class HudPreview(Gtk.DrawingArea):
    """The HUD drawn inside the main window, on a game-like checker backdrop."""

    def __init__(self, settings_getter, image: HudImage, animations) -> None:
        super().__init__()
        self._settings = settings_getter
        self.image = image
        self.model = HudModel(state="clicking", cps=28, profile="Mid Legit", clicks=1284, cpu=0.4)
        self._t0 = time.monotonic()
        self.set_size_request(-1, 190)
        self.connect("draw", self._draw)
        from .widgets import Animator
        self.anim = Animator(self, self.queue_draw, animations, 40)

    def _draw(self, _w, cr) -> bool:
        import cairo
        w, h = self.get_allocated_width(), self.get_allocated_height()
        rounded_rect(cr, 0, 0, w, h, 14)
        cr.clip()
        g = cairo.LinearGradient(0, 0, w, h)
        g.add_color_stop_rgb(0, 0.16, 0.30, 0.42)
        g.add_color_stop_rgb(0.5, 0.33, 0.24, 0.45)
        g.add_color_stop_rgb(1, 0.55, 0.32, 0.28)
        cr.set_source(g)
        cr.paint()
        cr.set_source_rgba(1, 1, 1, 0.05)
        for i in range(0, w + h, 24):
            cr.move_to(i, 0)
            cr.line_to(i - h, h)
        cr.set_line_width(10)
        cr.stroke()
        hs = self._settings()
        self.image.advance()
        tw, th = measure(cr, hs, self.model, self.image)
        cr.translate(max(8, (w - tw) / 2), max(8, (h - th) / 2))
        draw(cr, hs, self.model, self.image, time.monotonic() - self._t0)
        return False
