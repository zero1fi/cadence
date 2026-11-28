"""Click statistics (lock-light ring buffer) and process metrics from /proc."""
from __future__ import annotations

import os
import threading
import time
from collections import deque


class ClickStats:
    """`record()` is called on the click thread; everything else on the UI thread."""

    def __init__(self, capacity: int = 4096) -> None:
        self._times: deque[int] = deque(maxlen=capacity)   # perf_counter_ns of each press
        self._lock = threading.Lock()
        self.session_clicks = 0
        self.total_clicks = 0
        self.peak_cps = 0.0
        self.active = False
        self.active_since = 0.0
        self.active_seconds = 0.0

    def record(self, t_ns: int) -> None:
        with self._lock:
            self._times.append(t_ns)
            self.session_clicks += 1
            self.total_clicks += 1

    def set_active(self, active: bool) -> None:
        now = time.monotonic()
        with self._lock:
            if active and not self.active:
                self.active_since = now
            elif not active and self.active:
                self.active_seconds += now - self.active_since
            self.active = active

    def uptime(self) -> float:
        with self._lock:
            return self.active_seconds + (time.monotonic() - self.active_since if self.active else 0.0)

    def reset(self) -> None:
        with self._lock:
            self._times.clear()
            self.session_clicks = 0
            self.peak_cps = 0.0
            self.active_seconds = 0.0
            self.active_since = time.monotonic()

    def snapshot(self, window_s: float = 1.0) -> dict:
        """Live CPS over the last window plus interval mean / jitter (std dev) in ms."""
        now = time.perf_counter_ns()
        horizon = now - int(window_s * 1e9)
        with self._lock:
            recent = [t for t in self._times if t >= horizon]
        cps = 0.0
        mean = jitter = 0.0
        if len(recent) >= 2:
            span = (recent[-1] - recent[0]) / 1e9
            gaps = [(b - a) / 1e6 for a, b in zip(recent, recent[1:])]
            mean = sum(gaps) / len(gaps)
            jitter = (sum((g - mean) ** 2 for g in gaps) / len(gaps)) ** 0.5
            # Estimate from intervals (stable at low rates) unless the burst already ended.
            idle = (now - recent[-1]) / 1e9
            cps = (len(recent) - 1) / span if span > 0 and idle < max(2 * mean / 1000, 0.25) else len(recent) / window_s
        elif len(recent) == 1:
            cps = 1.0 / window_s
        if cps > self.peak_cps:
            self.peak_cps = cps
        return {"cps": cps, "interval_ms": mean, "jitter_ms": jitter, "session": self.session_clicks,
                "total": self.total_clicks, "peak": self.peak_cps}


class ProcessMetrics:
    """CPU % of this process (all threads) and resident memory, read from /proc/self."""

    def __init__(self) -> None:
        self._tick = os.sysconf("SC_CLK_TCK") if hasattr(os, "sysconf") else 100
        self._last_cpu = self._cpu_seconds()
        self._last_wall = time.monotonic()
        self.threads = 0

    def _cpu_seconds(self) -> float:
        try:
            with open("/proc/self/stat", encoding="ascii") as f:
                parts = f.read().rsplit(")", 1)[1].split()
            # fields after the comm: state(0) ... utime(11) stime(12) ... num_threads(17)
            self.threads = int(parts[17])
            return (int(parts[11]) + int(parts[12])) / self._tick
        except (OSError, IndexError, ValueError):
            return 0.0

    def sample(self) -> dict:
        cpu, wall = self._cpu_seconds(), time.monotonic()
        dt = wall - self._last_wall
        pct = max(0.0, (cpu - self._last_cpu) / dt * 100 / (os.cpu_count() or 1)) if dt > 0 else 0.0
        self._last_cpu, self._last_wall = cpu, wall
        rss = 0
        try:
            with open("/proc/self/status", encoding="ascii") as f:
                for line in f:
                    if line.startswith("VmRSS:"):
                        rss = int(line.split()[1]) * 1024
                        break
        except (OSError, ValueError):
            pass
        return {"cpu": pct, "rss": rss, "threads": self.threads}
