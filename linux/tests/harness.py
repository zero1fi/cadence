"""X11 / GTK checks. Run ONLY against a throwaway X server (e.g. Xvfb :77): it sends real XTest input.

    Xvfb :77 -screen 0 1600x1000x24 &
    DISPLAY=:77 XDG_CONFIG_HOME=$(mktemp -d) python3 linux/tests/harness.py all [out_dir]
"""
from __future__ import annotations

import os
import sys
import threading
import time

sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))

if os.environ.get("DISPLAY", "") in ("", ":0", ":1", ":0.0") and "--force" not in sys.argv:
    sys.exit("Refusing to run on what looks like your real desktop. Start Xvfb and set DISPLAY (or pass --force).")

from cadence import x11  # noqa: E402

results: list[tuple[str, bool, str]] = []


def check(name: str, ok: bool, detail: str = "") -> None:
    results.append((name, ok, detail))
    print(f"[{'PASS' if ok else 'FAIL'}] {name}  {detail}")


def wait_for(pred, timeout=2.0):
    end = time.monotonic() + timeout
    while time.monotonic() < end:
        if pred():
            return True
        time.sleep(0.005)
    return pred()


# ── X11 input ────────────────────────────────────────────────────────────────

def test_x11() -> None:
    from cadence.engine import ClickConfig, ClickEngine
    from cadence.hotkeys import Hotkey, HotkeyListener
    from cadence.stats import ClickStats

    events: list[tuple[int, int, int, float]] = []
    rec = x11.InputRecorder(lambda t, d, s, tm: events.append((t, d, s, time.perf_counter())))
    th = threading.Thread(target=rec.run, daemon=True)
    th.start()
    time.sleep(0.2)
    conn = x11.Connection()
    conn.button(1, True)
    conn.button(1, False)
    ok = wait_for(lambda: sum(1 for e in events if e[0] in (4, 5) and e[1] == 1) >= 2)
    check("XTest click observed via XInput2", ok, f"{len(events)} events")

    # engine: real clicks at 100 CPS for 1 s
    events.clear()
    stats = ClickStats()
    eng = ClickEngine(stats, x11.Connection)
    eng.config = ClickConfig(cps=100, randomize=False)
    t0 = time.perf_counter()
    eng.start()
    time.sleep(1.0)
    eng.stop()
    wait_for(lambda: eng.state == "idle")
    time.sleep(0.1)
    downs = [e[3] for e in events if e[0] == 4 and e[1] == 1]
    ups = [e for e in events if e[0] == 5 and e[1] == 1]
    first_latency = (downs[0] - t0) * 1000 if downs else -1
    check("Engine 100 CPS: ~100 presses in 1 s", 95 <= len(downs) <= 103, f"{len(downs)} presses, {len(ups)} releases")
    check("Engine: every press released", len(downs) == len(ups))
    check("Engine start → first click latency < 5 ms", 0 <= first_latency < 5, f"{first_latency:.2f} ms")

    # engine timing accuracy at 1000 CPS (stats clock, includes XTest round trip)
    eng.config = ClickConfig(cps=1000, randomize=False)
    stats.reset()
    eng.start()
    time.sleep(2.0)
    eng.stop()
    wait_for(lambda: eng.state == "idle")
    with stats._lock:
        ts = list(stats._times)
    gaps = [(b - a) / 1e6 for a, b in zip(ts, ts[1:])]
    if gaps:
        mean = sum(gaps) / len(gaps)
        err = abs(1000 / mean - 1000) / 10
        check("Engine 1000 CPS mean rate within 2 %", err < 2, f"mean {mean:.4f} ms ({1000 / mean:.1f} CPS), max gap {max(gaps):.2f} ms")
    else:
        check("Engine 1000 CPS mean rate within 2 %", False, "no clicks")

    # humanized key output + press duration
    events.clear()
    space = conn.keycode("space")
    eng.config = ClickConfig(cps=20, randomize=True, jitter_percent=20, output="key", keycode=space, press_ms=15)
    eng.start()
    time.sleep(0.5)
    eng.stop()
    wait_for(lambda: eng.state == "idle")
    time.sleep(0.05)
    kd = [e[3] for e in events if e[0] == 2 and e[1] == space]
    ku = [e[3] for e in events if e[0] == 3 and e[1] == space]
    holds = [(u - d) * 1000 for d, u in zip(kd, ku)]
    check("Key output with 15 ms press", len(kd) >= 7 and holds and all(12 < h < 30 for h in holds),
          f"{len(kd)} presses, holds {min(holds or [0]):.1f}–{max(holds or [0]):.1f} ms")
    eng.dispose()

    # global hotkeys (observed, never grabbed)
    pressed, released = [], []
    lst = HotkeyListener(lambda i: pressed.append((i, time.perf_counter())), lambda i: released.append(i))
    lst.start()
    lst.set_bindings([(Hotkey.parse("F6"), 100), (Hotkey.parse("Ctrl+Shift+o"), 2), (Hotkey.parse("Mouse4"), 7)])
    time.sleep(0.2)
    f6 = conn.keycode("F6")
    t_send = time.perf_counter()
    conn.key(f6, True)
    got = wait_for(lambda: pressed)
    lat = (pressed[0][1] - t_send) * 1000 if got else -1
    check("Hotkey F6 detected", got, f"latency {lat:.2f} ms")
    time.sleep(0.08)  # held: raw events carry no auto-repeat
    conn.key(f6, False)
    wait_for(lambda: released, 0.5)
    check("Hotkey hold: one press, one release", len(pressed) == 1 and released == [100],
          f"pressed={len(pressed)} released={released}")
    pressed.clear()
    ctrl, shift, o = conn.keycode("Control_L"), conn.keycode("Shift_L"), conn.keycode("o")
    conn.key(o, True)
    conn.key(o, False)
    time.sleep(0.1)
    check("Plain 'o' does not trigger Ctrl+Shift+O", not pressed)
    for k in (ctrl, shift, o):
        conn.key(k, True)
    for k in (o, shift, ctrl):
        conn.key(k, False)
    check("Ctrl+Shift+O detected", wait_for(lambda: any(i == 2 for i, _ in pressed)))
    pressed.clear()
    conn.button(8, True)
    conn.button(8, False)
    check("Mouse4 detected", wait_for(lambda: any(i == 7 for i, _ in pressed)))
    pressed.clear()
    lst.suspended = True
    conn.key(f6, True)
    conn.key(f6, False)
    time.sleep(0.1)
    check("Suspended listener ignores shortcuts", not pressed)
    lst.stop()
    rec.stop()
    th.join(1)
    rec.close()
    conn.close()


# ── GTK UI ───────────────────────────────────────────────────────────────────

def test_ui(out_dir: str) -> None:
    import gi
    gi.require_version("Gtk", "3.0")
    gi.require_version("Gdk", "3.0")
    from gi.repository import Gdk, Gio, GLib, Gtk

    from cadence import i18n, system
    from cadence.app import Controller

    os.makedirs(out_dir, exist_ok=True)
    app = Gtk.Application(application_id="io.cadence.Test", flags=Gio.ApplicationFlags.NON_UNIQUE)
    errors: list[str] = []

    def pump(seconds=0.25):
        # time-bounded: animations keep the loop permanently busy
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            if not Gtk.main_iteration_do(False):
                time.sleep(0.002)

    def shot(widget, name):
        pump(0.6)
        win = widget.get_window()
        w, h = win.get_width(), win.get_height()
        pb = Gdk.pixbuf_get_from_window(win, 0, 0, w, h)
        path = os.path.join(out_dir, name + ".png")
        pb.savev(path, "png", [], [])
        return path

    def run(_app):
        try:
            c = Controller(app)
            park = x11.Connection()  # keep the pointer off the window so test clicks hit the root window
            x11._xtst.XTestFakeMotionEvent(park.dpy, -1, 1590, 990, 0)
            park.flush()
            c.settings.hud.enabled = True
            c.hud_changed()
            c.show_window()
            c.window.resize(1180, 900)
            for lang in ("en", "fr"):
                c.settings.general.language = lang
                c.general_changed("language")
                pump(0.4)
                for page in ("dashboard", "performance", "hud", "settings"):
                    c.window._nav_buttons[page].set_active(True)
                    shot(c.window, f"{lang}-{page}")
            check("UI pages render in EN and FR", True, out_dir)
            # FR strings really applied
            check("French labels applied", c.window._nav_buttons["settings"].get_label() == "Réglages",
                  c.window._nav_buttons["settings"].get_label())
            # live state while clicking (no real target: Xvfb only)
            c.window._nav_buttons["dashboard"].set_active(True)
            c.engine.config = c.engine.config  # keep
            c.toggle()
            pump(1.2)
            check("Engine clicking from UI", c.engine.state == "clicking", c.engine.state)
            shot(c.window, "fr-dashboard-clicking")
            if c.hud:
                shot(c.hud, "hud-clicking")
                for theme, border in (("glass", "glow"), ("neon", "animated"), ("minimal", "none"), ("solid", "accent")):
                    c.settings.hud.theme, c.settings.hud.border = theme, border
                    c.hud_changed()
                    shot(c.hud, f"hud-{theme}-{border}")
                c.toggle_hud_edit()
                shot(c.hud, "hud-editing")
                c.toggle_hud_edit()
                check("HUD themes render", True)
            c.toggle()
            # profile operations
            n = len(c.settings.profiles)
            c.add_profile()
            c.duplicate_profile()
            c.delete_profile()
            check("Profile add/duplicate/delete", len(c.settings.profiles) == n + 1)
            # autostart file
            c.settings.general.autostart = True
            c.general_changed("autostart")
            p = system.autostart_path()
            ok = os.path.exists(p) and "--tray" in open(p).read()
            c.settings.general.autostart = False
            c.general_changed("autostart")
            check("Autostart entry created and removed", ok and not os.path.exists(p))
            c._save_now()
            check("Settings saved", os.path.exists(c.store.path), c.store.path)
            c.quit()
        except Exception as e:  # report instead of hanging the loop
            import traceback
            traceback.print_exc()
            errors.append(repr(e))
            app.quit()

    app.connect("activate", run)
    app.run([sys.argv[0]])
    check("UI run without exceptions", not errors, "; ".join(errors))
    i18n.apply("en")


if __name__ == "__main__":
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    what = args[0] if args else "all"
    out = args[1] if len(args) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "out")
    if what in ("all", "x11"):
        test_x11()
    if what in ("all", "ui"):
        test_ui(out)
    failed = [r for r in results if not r[1]]
    print(f"\n{len(results) - len(failed)}/{len(results)} passed")
    sys.exit(1 if failed else 0)
