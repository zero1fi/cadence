"""Global shortcuts: parsing/formatting and a passive listener built on XInput2 raw events."""
from __future__ import annotations

import threading
from dataclasses import dataclass

from . import x11

MODIFIERS = {"Ctrl": x11.ControlMask, "Shift": x11.ShiftMask, "Alt": x11.Mod1Mask, "Super": x11.Mod4Mask}
MOD_MASK = x11.ControlMask | x11.ShiftMask | x11.Mod1Mask | x11.Mod4Mask
MOUSE_BUTTONS = {"MouseMiddle": 2, "Mouse4": 8, "Mouse5": 9}
_MODIFIER_KEYSYMS = {"Control_L", "Control_R", "Shift_L", "Shift_R", "Alt_L", "Alt_R", "Super_L", "Super_R",
                     "Meta_L", "Meta_R", "ISO_Level3_Shift", "Caps_Lock", "Num_Lock"}


@dataclass(frozen=True)
class Hotkey:
    """`key` is an X keysym name ("F6", "o", "End") or a mouse button name ("Mouse4")."""
    key: str = ""
    mods: tuple[str, ...] = ()

    @property
    def empty(self) -> bool:
        return not self.key

    @property
    def is_mouse(self) -> bool:
        return self.key in MOUSE_BUTTONS

    @property
    def mask(self) -> int:
        m = 0
        for name in self.mods:
            m |= MODIFIERS.get(name, 0)
        return m

    @staticmethod
    def parse(text: str | None) -> "Hotkey":
        if not text:
            return Hotkey()
        parts = [p for p in text.split("+") if p]
        if not parts:
            return Hotkey()
        mods = tuple(m for m in ("Ctrl", "Shift", "Alt", "Super") if m in parts[:-1])
        return Hotkey(parts[-1], mods)

    def serialize(self) -> str:
        return "+".join((*self.mods, self.key)) if self.key else ""

    def label(self, tr=lambda k: k) -> str:
        if self.empty:
            return tr("hotkey.none")
        return " + ".join((*self.mods, key_label(self.key, tr)))


_PRETTY = {"space": "Space", "Return": "Enter", "Escape": "Esc", "BackSpace": "Backspace", "Prior": "Page Up",
           "Next": "Page Down", "Print": "Print Screen", "KP_Add": "Num +", "KP_Subtract": "Num -",
           "KP_Multiply": "Num *", "KP_Divide": "Num /", "grave": "`", "minus": "-", "equal": "=",
           "bracketleft": "[", "bracketright": "]", "semicolon": ";", "apostrophe": "'", "comma": ",",
           "period": ".", "slash": "/", "backslash": "\\"}


def key_label(key: str, tr=lambda k: k) -> str:
    if key == "MouseMiddle":
        return tr("key.middle")
    if key in ("Mouse4", "Mouse5"):
        return key.replace("Mouse", "Mouse ")
    if key in _PRETTY:
        return _PRETTY[key]
    if key.startswith("KP_") and key[3:].isdigit():
        return "Num " + key[3:]
    return key.upper() if len(key) == 1 else key


def is_modifier_keysym(name: str | None) -> bool:
    return name in _MODIFIER_KEYSYMS


class HotkeyListener:
    """Calls `pressed(id)` / `released(id)` on its own thread for registered shortcuts.

    Keys keep reaching the focused application: raw events only observe. Raw events carry
    no auto-repeat, so a held key is one press and one release, which hold-to-click needs.
    """

    def __init__(self, pressed, released) -> None:
        self._pressed = pressed
        self._released = released
        self._lock = threading.Lock()
        self._bindings: list[tuple[str, int, int, int]] = []   # (kind, code, mask, id)
        self._down: set[tuple[str, int]] = set()
        self.suspended = False                                   # while the UI captures a new shortcut
        self.error: str | None = None
        self._conn = x11.Connection()                            # only for keysym → keycode lookups
        self._recorder: x11.InputRecorder | None = None
        self._thread = threading.Thread(target=self._run, name="cadence-hotkeys", daemon=True)

    def start(self) -> None:
        try:
            self._recorder = x11.InputRecorder(self._on_event)
        except OSError as e:
            self.error = str(e)
            return
        self._thread.start()

    def _run(self) -> None:
        try:
            self._recorder.run()
        except Exception as e:  # pragma: no cover - depends on the X server
            self.error = str(e)

    def stop(self) -> None:
        if self._recorder:
            self._recorder.stop()
            self._thread.join(timeout=1)
            self._recorder.close()
            self._recorder = None
        self._conn.close()

    def set_bindings(self, bindings: list[tuple[Hotkey, int]]) -> None:
        resolved = []
        for hk, ident in bindings:
            if hk.empty:
                continue
            if hk.is_mouse:
                resolved.append(("button", MOUSE_BUTTONS[hk.key], hk.mask, ident))
            else:
                code = self._conn.keycode(hk.key)
                if code:
                    resolved.append(("key", code, hk.mask, ident))
        with self._lock:
            self._bindings = resolved
            self._down.clear()

    # ── event stream (recorder thread) ──────────────────────────────────────

    def _on_event(self, ev_type: int, detail: int, state: int, _time: int) -> None:
        with self._lock:
            if ev_type in (x11.KeyRelease, x11.ButtonRelease):
                self._release("key" if ev_type == x11.KeyRelease else "button", detail)
                return
            kind = "key" if ev_type == x11.KeyPress else "button" if ev_type == x11.ButtonPress else None
            if kind is None or self.suspended:
                return
            mods = state & MOD_MASK
            for b_kind, code, mask, ident in self._bindings:
                if b_kind == kind and code == detail and mods == mask:
                    if (kind, detail) in self._down:
                        return
                    self._down.add((kind, detail))
                    self._pressed(ident)
                    return

    def _release(self, kind: str, code: int) -> None:
        if (kind, code) not in self._down:
            return
        self._down.discard((kind, code))
        for b_kind, b_code, _, ident in self._bindings:
            if b_kind == kind and b_code == code:
                self._released(ident)
