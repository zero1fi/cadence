"""The click engine: one dedicated thread, absolute-timeline scheduling, XTest output."""
from __future__ import annotations

import ctypes
import ctypes.util
import math
import os
import random
import threading
import time
from dataclasses import dataclass

MIN_CPS = 1.0
MAX_CPS = 1000.0

IDLE, CLICKING, PAUSED_SELF, PAUSED_TARGET = "idle", "clicking", "paused_self", "paused_target"
_BUTTONS = {"left": 1, "middle": 2, "right": 3}


@dataclass(frozen=True)
class ClickConfig:
    cps: float = 15.0
    randomize: bool = True
    jitter_percent: float = 12.0
    output: str = "left"          # left | right | middle | key
    keycode: int = 0              # X keycode when output == "key"
    press_ms: float = 0.0
    restrict_to_target: bool = False
    target: str = "sober"         # process name or window class fragment


def next_interval_ms(cfg: ClickConfig, rng: random.Random) -> float:
    """Interval to the next click. Humanization is ~normal, bounded to ±jitter, mean-preserving."""
    cps = min(max(cfg.cps, MIN_CPS), MAX_CPS)
    interval = 1000.0 / cps
    if cfg.randomize and cfg.jitter_percent > 0:
        u1, u2 = 1.0 - rng.random(), rng.random()
        z = math.sqrt(-2.0 * math.log(u1)) * math.cos(2.0 * math.pi * u2)
        interval *= 1.0 + max(-1.0, min(1.0, z * 0.4)) * (cfg.jitter_percent / 100.0)
    return max(interval, 0.5)


def _precise_timers() -> None:
    """Shrink this thread's timer slack from 50 µs to 1 ns so sleeps end on time."""
    try:
        libc = ctypes.CDLL(ctypes.util.find_library("c"), use_errno=True)
        libc.prctl(29, 1, 0, 0, 0)  # PR_SET_TIMERSLACK
    except (OSError, AttributeError):
        pass


class ForegroundGate:
    """Whether a click may land now: never on Cadence itself, optionally only on the target game."""

    def __init__(self, conn) -> None:
        self._conn = conn
        self._own_pid = os.getpid()
        self._checked_at = 0
        self._window = 0
        self._pid = 0
        self._identity = ""
        self._names: dict[int, str] = {}

    def check(self, cfg: ClickConfig) -> str:
        now = time.monotonic_ns()
        if now - self._checked_at > 40_000_000:   # the focused window changes rarely; re-check every 40 ms
            self._checked_at = now
            window = self._conn.active_window()
            if window != self._window:
                self._window = window
                self._pid = self._conn.window_pid(window) if window else 0
                self._identity = f"{self._process_name(self._pid)} {self._conn.window_class(window) if window else ''}".lower()
        if self._pid == self._own_pid:
            return PAUSED_SELF
        if not cfg.restrict_to_target:
            return CLICKING
        target = cfg.target.strip().lower()
        return CLICKING if target and self._window and target in self._identity else PAUSED_TARGET

    def _process_name(self, pid: int) -> str:
        if not pid:
            return ""
        name = self._names.get(pid)
        if name is None:
            try:
                with open(f"/proc/{pid}/comm", encoding="utf-8") as f:
                    name = f.read().strip()
            except OSError:
                name = ""
            self._names[pid] = name
        return name


class ClickEngine:
    """Thread-safe start/stop/toggle; the click thread sleeps on an event while idle (zero CPU).

    Clicks follow an absolute timeline (`next += interval`), so timing errors never accumulate;
    after a stall the schedule resynchronises instead of bursting. The first click of a burst
    is sent the instant the thread wakes, before any bookkeeping.
    """

    def __init__(self, stats, connection_factory) -> None:
        self._stats = stats
        self._connect = connection_factory
        self._config = ClickConfig()
        self._active = False
        self._disposed = False
        self._wake = threading.Event()
        self.state = IDLE
        self.on_state = None                # callable(state), invoked on the click thread
        self._thread = threading.Thread(target=self._run, name="cadence-clicker", daemon=True)
        self._thread.start()

    @property
    def config(self) -> ClickConfig:
        return self._config

    @config.setter
    def config(self, value: ClickConfig) -> None:
        self._config = value

    @property
    def active(self) -> bool:
        return self._active

    def start(self) -> None:
        if not self._active:
            self._active = True
            self._wake.set()

    def stop(self) -> None:
        if self._active:
            self._active = False
            self._wake.set()

    def toggle(self) -> None:
        self.stop() if self._active else self.start()

    def dispose(self) -> None:
        self._disposed = True
        self._active = False
        self._wake.set()
        self._thread.join(timeout=1)

    def _publish(self, state: str) -> None:
        if state == self.state:
            return
        self.state = state
        self._stats.set_active(state == CLICKING)
        if self.on_state:
            self.on_state(state)

    def _run(self) -> None:
        _precise_timers()
        conn = self._connect()
        gate = ForegroundGate(conn)
        rng = random.Random()
        try:
            while not self._disposed:
                if not self._active:
                    self._publish(IDLE)
                    self._wake.wait()
                    self._wake.clear()
                    continue
                next_at = time.perf_counter_ns()
                while self._active and not self._disposed:
                    cfg = self._config
                    state = gate.check(cfg)
                    interval = next_interval_ms(cfg, rng)
                    if state == CLICKING:
                        press = min(cfg.press_ms, interval * 0.8)
                        down_at = time.perf_counter_ns()
                        self._down(conn, cfg)
                        if press < 0.5:
                            self._up(conn, cfg)
                        self._publish(state)
                        if press >= 0.5:
                            self._sleep_until(down_at + int(press * 1e6), allow_stop=False)
                            self._up(conn, cfg)
                        self._stats.record(down_at)
                    else:
                        self._publish(state)
                    next_at += int(interval * 1e6)
                    now = time.perf_counter_ns()
                    if next_at < now:
                        next_at = now  # fell behind: resynchronise rather than burst
                    self._sleep_until(next_at, allow_stop=True)
        finally:
            self._publish(IDLE)
            conn.close()

    def _sleep_until(self, deadline_ns: int, allow_stop: bool) -> None:
        while True:
            remaining = deadline_ns - time.perf_counter_ns()
            if remaining <= 0:
                return
            if self._wake.wait(remaining / 1e9):
                self._wake.clear()
                if allow_stop and not self._active:
                    return
                # Otherwise a config change: keep the schedule.

    @staticmethod
    def _down(conn, cfg: ClickConfig) -> None:
        if cfg.output == "key":
            if cfg.keycode:
                conn.key(cfg.keycode, True)
        else:
            conn.button(_BUTTONS.get(cfg.output, 1), True)

    @staticmethod
    def _up(conn, cfg: ClickConfig) -> None:
        if cfg.output == "key":
            if cfg.keycode:
                conn.key(cfg.keycode, False)
        else:
            conn.button(_BUTTONS.get(cfg.output, 1), False)
