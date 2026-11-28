"""Minimal ctypes bindings to Xlib, XTest and XInput2.

Everything Cadence needs from X11 lives here: synthetic input (XTest), passive global
hotkey monitoring (XInput2 raw events, which observe input without grabbing it, so hotkeys
still reach the game) and the focused window's process. Only libX11, libXtst and libXi are
used; all three ship with every X11 desktop, Linux Mint included.
"""
from __future__ import annotations

import ctypes
import ctypes.util
import os
from ctypes import (CFUNCTYPE, POINTER, Structure, byref, c_char_p, c_int, c_long, c_ubyte,
                    c_uint, c_ulong, c_ushort, c_void_p)

_x11 = ctypes.CDLL(ctypes.util.find_library("X11") or "libX11.so.6")
_xtst = ctypes.CDLL(ctypes.util.find_library("Xtst") or "libXtst.so.6")

# Several threads open their own connections; Xlib must be told before the first one.
_x11.XInitThreads()

Display = c_void_p
Window = c_ulong
Atom = c_ulong
KeySym = c_ulong

_x11.XOpenDisplay.argtypes = [c_char_p]
_x11.XOpenDisplay.restype = Display
_x11.XCloseDisplay.argtypes = [Display]
_x11.XDefaultRootWindow.argtypes = [Display]
_x11.XDefaultRootWindow.restype = Window
_x11.XInternAtom.argtypes = [Display, c_char_p, c_int]
_x11.XInternAtom.restype = Atom
_x11.XFlush.argtypes = [Display]
_x11.XSync.argtypes = [Display, c_int]
_x11.XFree.argtypes = [c_void_p]
_x11.XGetWindowProperty.argtypes = [Display, Window, Atom, c_long, c_long, c_int, Atom,
                                    POINTER(Atom), POINTER(c_int), POINTER(c_ulong), POINTER(c_ulong),
                                    POINTER(c_void_p)]
_x11.XKeysymToKeycode.argtypes = [Display, KeySym]
_x11.XKeysymToKeycode.restype = c_ubyte
_x11.XStringToKeysym.argtypes = [c_char_p]
_x11.XStringToKeysym.restype = KeySym
_x11.XkbKeycodeToKeysym.argtypes = [Display, c_ubyte, c_int, c_int]
_x11.XkbKeycodeToKeysym.restype = KeySym
_x11.XKeysymToString.argtypes = [KeySym]
_x11.XKeysymToString.restype = c_char_p
_x11.XSetErrorHandler.argtypes = [c_void_p]
_x11.XSetErrorHandler.restype = c_void_p

_xtst.XTestFakeButtonEvent.argtypes = [Display, c_uint, c_int, c_ulong]
_xtst.XTestFakeKeyEvent.argtypes = [Display, c_uint, c_int, c_ulong]

# A window can disappear between "which window is focused" and reading its properties.
# The default Xlib handler would exit the process on that BadWindow; ignore errors instead.
_ERROR_HANDLER = CFUNCTYPE(c_int, c_void_p, c_void_p)(lambda d, e: 0)
_x11.XSetErrorHandler(ctypes.cast(_ERROR_HANDLER, c_void_p))

AnyPropertyType = 0
KeyPress, KeyRelease, ButtonPress, ButtonRelease = 2, 3, 4, 5
ShiftMask, ControlMask, Mod1Mask, Mod4Mask = 1, 4, 8, 64


def available() -> bool:
    """True when an X11 display is reachable (X11 session, or XWayland)."""
    d = _x11.XOpenDisplay(None)
    if not d:
        return False
    _x11.XCloseDisplay(d)
    return True


def is_wayland_session() -> bool:
    return os.environ.get("XDG_SESSION_TYPE", "").lower() == "wayland"


class Connection:
    """One Xlib connection. Xlib calls on a connection must stay on one thread."""

    def __init__(self) -> None:
        self.dpy = _x11.XOpenDisplay(None)
        if not self.dpy:
            raise OSError("Cannot open the X display (is DISPLAY set? Cadence needs an X11 session).")
        self.root = _x11.XDefaultRootWindow(self.dpy)
        self._atoms: dict[str, int] = {}

    def close(self) -> None:
        if self.dpy:
            _x11.XCloseDisplay(self.dpy)
            self.dpy = None

    def atom(self, name: str) -> int:
        a = self._atoms.get(name)
        if a is None:
            a = self._atoms[name] = _x11.XInternAtom(self.dpy, name.encode(), 0)
        return a

    # ── synthetic input ──────────────────────────────────────────────────────

    def button(self, button: int, press: bool, flush: bool = True) -> None:
        _xtst.XTestFakeButtonEvent(self.dpy, button, 1 if press else 0, 0)
        if flush:
            _x11.XFlush(self.dpy)

    def key(self, keycode: int, press: bool, flush: bool = True) -> None:
        _xtst.XTestFakeKeyEvent(self.dpy, keycode, 1 if press else 0, 0)
        if flush:
            _x11.XFlush(self.dpy)

    def flush(self) -> None:
        _x11.XFlush(self.dpy)

    def keycode(self, keysym_name: str) -> int:
        sym = _x11.XStringToKeysym(keysym_name.encode())
        return _x11.XKeysymToKeycode(self.dpy, sym) if sym else 0

    def keysym_name(self, keycode: int) -> str | None:
        sym = _x11.XkbKeycodeToKeysym(self.dpy, keycode, 0, 0)
        if not sym:
            return None
        name = _x11.XKeysymToString(sym)
        return name.decode() if name else None

    # ── window properties ────────────────────────────────────────────────────

    def _property(self, window: int, name: str, max_items: int = 1024) -> tuple[bytes, int, int]:
        actual_type, actual_format = Atom(), c_int()
        nitems, after, data = c_ulong(), c_ulong(), c_void_p()
        status = _x11.XGetWindowProperty(self.dpy, window, self.atom(name), 0, max_items, 0, AnyPropertyType,
                                         byref(actual_type), byref(actual_format), byref(nitems), byref(after),
                                         byref(data))
        if status != 0 or not data.value:
            return b"", 0, 0
        try:
            fmt, n = actual_format.value, nitems.value
            # Format-32 items are C longs (8 bytes on 64-bit), per Xlib.
            size = n * (ctypes.sizeof(c_long) if fmt == 32 else fmt // 8)
            return ctypes.string_at(data.value, size), fmt, n
        finally:
            _x11.XFree(data)

    def active_window(self) -> int:
        raw, fmt, n = self._property(self.root, "_NET_ACTIVE_WINDOW", 1)
        return c_ulong.from_buffer_copy(raw[:ctypes.sizeof(c_ulong)]).value if n and fmt == 32 else 0

    def window_pid(self, window: int) -> int:
        raw, fmt, n = self._property(window, "_NET_WM_PID", 1)
        return c_ulong.from_buffer_copy(raw[:ctypes.sizeof(c_ulong)]).value if n and fmt == 32 else 0

    def window_class(self, window: int) -> str:
        raw, _, _ = self._property(window, "WM_CLASS", 256)
        return raw.replace(b"\0", b" ").decode(errors="replace").strip()


# ── XInput2 raw events (passive global input monitoring) ─────────────────────
#
# Raw events are delivered to every client that selects them on the root window, in real
# time and regardless of focus or grabs, and they never consume the input: the game still
# receives every key. (The RECORD extension was tried first but the server batches its
# data, which delayed hotkeys by up to seconds on an idle display.)

_xi = ctypes.CDLL(ctypes.util.find_library("Xi") or "libXi.so.6")


class _XIEventMask(Structure):
    _fields_ = [("deviceid", c_int), ("mask_len", c_int), ("mask", POINTER(c_ubyte))]


class _XGenericEventCookie(Structure):
    _fields_ = [("type", c_int), ("serial", c_ulong), ("send_event", c_int), ("display", c_void_p),
                ("extension", c_int), ("evtype", c_int), ("cookie", c_uint), ("data", c_void_p)]


class _XEvent(ctypes.Union):
    _fields_ = [("type", c_int), ("cookie", _XGenericEventCookie), ("pad", c_long * 24)]


class _XIValuatorState(Structure):
    _fields_ = [("mask_len", c_int), ("mask", POINTER(c_ubyte)), ("values", POINTER(ctypes.c_double))]


class _XIRawEvent(Structure):
    _fields_ = [("type", c_int), ("serial", c_ulong), ("send_event", c_int), ("display", c_void_p),
                ("extension", c_int), ("evtype", c_int), ("time", c_ulong), ("deviceid", c_int),
                ("sourceid", c_int), ("detail", c_int), ("flags", c_int),
                ("valuators", _XIValuatorState), ("raw_values", POINTER(ctypes.c_double))]


_xi.XIQueryVersion.argtypes = [Display, POINTER(c_int), POINTER(c_int)]
_xi.XISelectEvents.argtypes = [Display, Window, POINTER(_XIEventMask), c_int]
_x11.XQueryExtension.argtypes = [Display, c_char_p, POINTER(c_int), POINTER(c_int), POINTER(c_int)]
_x11.XPending.argtypes = [Display]
_x11.XNextEvent.argtypes = [Display, POINTER(_XEvent)]
_x11.XGetEventData.argtypes = [Display, POINTER(_XGenericEventCookie)]
_x11.XFreeEventData.argtypes = [Display, POINTER(_XGenericEventCookie)]
_x11.XConnectionNumber.argtypes = [Display]

_GenericEvent = 35
_XIAllMasterDevices = 1
_XI_RawKeyPress, _XI_RawKeyRelease, _XI_RawButtonPress, _XI_RawButtonRelease = 13, 14, 15, 16
_XIKeyRepeat = 1 << 16
_RAW_TO_CORE = {_XI_RawKeyPress: KeyPress, _XI_RawKeyRelease: KeyRelease,
                _XI_RawButtonPress: ButtonPress, _XI_RawButtonRelease: ButtonRelease}
_MODIFIER_BITS = {"Shift_L": ShiftMask, "Shift_R": ShiftMask, "Control_L": ControlMask, "Control_R": ControlMask,
                  "Alt_L": Mod1Mask, "Alt_R": Mod1Mask, "Meta_L": Mod1Mask, "Meta_R": Mod1Mask,
                  "Super_L": Mod4Mask, "Super_R": Mod4Mask}


class InputRecorder:
    """Streams every key and mouse-button event on the display to `handler(type, detail, mods, time)`.

    `type` uses the core constants (KeyPress … ButtonRelease); `mods` is the Shift/Ctrl/Alt/Super
    mask, tracked from the raw stream itself. Auto-repeat presses are dropped. `run()` blocks
    (call it on its own thread); `stop()` may be called from any thread.
    """

    def __init__(self, handler) -> None:
        self._handler = handler
        self._conn = Connection()
        dpy = self._conn.dpy
        opcode, ev, err = c_int(), c_int(), c_int()
        if not _x11.XQueryExtension(dpy, b"XInputExtension", byref(opcode), byref(ev), byref(err)):
            self._conn.close()
            raise OSError("The X server has no XInput extension; global shortcuts are unavailable.")
        major, minor = c_int(2), c_int(2)
        if _xi.XIQueryVersion(dpy, byref(major), byref(minor)) != 0 or (major.value, minor.value) < (2, 1):
            self._conn.close()
            raise OSError("XInput 2.1 or newer is required for global shortcuts.")
        self._opcode = opcode.value
        bits = (c_ubyte * 3)()
        for e in _RAW_TO_CORE:
            bits[e >> 3] |= 1 << (e & 7)
        mask = _XIEventMask(_XIAllMasterDevices, len(bits), ctypes.cast(bits, POINTER(c_ubyte)))
        _xi.XISelectEvents(dpy, self._conn.root, byref(mask), 1)
        _x11.XFlush(dpy)
        self._mod_codes: dict[int, int] = {}
        for name, bit in _MODIFIER_BITS.items():
            code = self._conn.keycode(name)
            if code:
                self._mod_codes[code] = bit
        self._held_mods: dict[int, int] = {}
        self._wake_r, self._wake_w = os.pipe()
        self._running = False

    def _mods(self) -> int:
        m = 0
        for bit in self._held_mods.values():
            m |= bit
        return m

    def _dispatch(self, raw: _XIRawEvent) -> None:
        core = _RAW_TO_CORE.get(raw.evtype)
        if core is None:
            return
        if core == KeyPress and raw.flags & _XIKeyRepeat:
            return
        detail = raw.detail
        if detail in self._mod_codes:
            if core == KeyPress:
                self._held_mods[detail] = self._mod_codes[detail]
            elif core == KeyRelease:
                self._held_mods.pop(detail, None)
        try:
            self._handler(core, detail, self._mods(), raw.time)
        except Exception:  # a handler bug must not kill the listener
            pass

    def run(self) -> None:
        import select
        dpy = self._conn.dpy
        fd = _x11.XConnectionNumber(dpy)
        event = _XEvent()
        self._running = True
        while self._running:
            while _x11.XPending(dpy):
                _x11.XNextEvent(dpy, byref(event))
                cookie = event.cookie
                if event.type != _GenericEvent or cookie.extension != self._opcode:
                    continue
                if _x11.XGetEventData(dpy, byref(event.cookie)):
                    try:
                        self._dispatch(ctypes.cast(event.cookie.data, POINTER(_XIRawEvent)).contents)
                    finally:
                        _x11.XFreeEventData(dpy, byref(event.cookie))
            if not self._running:
                break
            readable, _, _ = select.select([fd, self._wake_r], [], [])
            if self._wake_r in readable:
                os.read(self._wake_r, 64)

    def stop(self) -> None:
        self._running = False
        try:
            os.write(self._wake_w, b"x")
        except OSError:
            pass

    def close(self) -> None:
        self._conn.close()
        for fd in (self._wake_r, self._wake_w):
            try:
                os.close(fd)
            except OSError:
                pass
