//! Click statistics. Writers never block: each ring has a single writer thread and
//! readers copy the slots they need (a torn read only costs one sample of accuracy).

use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering};
use std::sync::OnceLock;
use std::time::Instant;

const CAP: usize = 4096;

fn epoch() -> Instant {
    static E: OnceLock<Instant> = OnceLock::new();
    *E.get_or_init(Instant::now)
}

/// Nanoseconds since the process-wide epoch (monotonic).
pub fn now_ns() -> u64 {
    epoch().elapsed().as_nanos() as u64
}

pub fn instant_ns(t: Instant) -> u64 {
    t.saturating_duration_since(epoch()).as_nanos() as u64
}

pub struct Ring {
    slots: Box<[AtomicU64]>,
    count: AtomicUsize,
}

impl Default for Ring {
    fn default() -> Self {
        Self { slots: (0..CAP).map(|_| AtomicU64::new(0)).collect(), count: AtomicUsize::new(0) }
    }
}

impl Ring {
    pub fn record(&self, t_ns: u64) {
        let n = self.count.load(Ordering::Relaxed);
        self.slots[n % CAP].store(t_ns, Ordering::Relaxed);
        self.count.store(n + 1, Ordering::Release);
    }

    pub fn total(&self) -> usize {
        self.count.load(Ordering::Acquire)
    }

    /// Timestamps newer than `since_ns`, oldest first.
    pub fn since(&self, since_ns: u64) -> Vec<u64> {
        let n = self.count.load(Ordering::Acquire);
        let mut out = Vec::new();
        let mut i = n;
        while i > 0 && n - i < CAP - 1 {
            let t = self.slots[(i - 1) % CAP].load(Ordering::Relaxed);
            if t < since_ns {
                break;
            }
            out.push(t);
            i -= 1;
        }
        out.reverse();
        out
    }

    pub fn clear(&self) {
        self.count.store(0, Ordering::Release);
    }
}

#[derive(Clone, Copy, Debug, Default)]
pub struct Snapshot {
    pub cps: f64,
    pub interval_ms: f64,
    pub jitter_ms: f64,
    pub session: usize,
    pub peak: f64,
    pub delivered_cps: f64,
    pub delivered_total: usize,
}

#[derive(Default)]
pub struct Stats {
    pub sent: Ring,
    /// Clicks seen by the OS input stream, counted by the input listener (independent proof).
    pub delivered: Ring,
    active_since: AtomicU64,
    active_ns: AtomicU64,
    peak_milli: AtomicU64,
    session_base: AtomicUsize,
    delivered_base: AtomicUsize,
}

pub fn rate(ts: &[u64], now: u64, window_ns: u64) -> (f64, f64, f64) {
    if ts.len() < 2 {
        return (if ts.len() == 1 { 1.0e9 / window_ns as f64 } else { 0.0 }, 0.0, 0.0);
    }
    let gaps: Vec<f64> = ts.windows(2).map(|w| (w[1] - w[0]) as f64 / 1e6).collect();
    let mean = gaps.iter().sum::<f64>() / gaps.len() as f64;
    let var = gaps.iter().map(|g| (g - mean).powi(2)).sum::<f64>() / gaps.len() as f64;
    let span = (ts[ts.len() - 1] - ts[0]) as f64 / 1e9;
    let idle = (now.saturating_sub(ts[ts.len() - 1])) as f64 / 1e9;
    // Interval-based estimate is exact and stable while clicking; once the burst ended it decays.
    let cps = if span > 0.0 && idle < (2.0 * mean / 1000.0).max(0.25) {
        (ts.len() - 1) as f64 / span
    } else {
        ts.len() as f64 * 1e9 / window_ns as f64
    };
    (cps, mean, var.sqrt())
}

impl Stats {
    pub fn set_active(&self, active: bool) {
        let now = now_ns();
        if active {
            self.active_since.store(now.max(1), Ordering::Relaxed);
        } else {
            let since = self.active_since.swap(0, Ordering::Relaxed);
            if since != 0 {
                self.active_ns.fetch_add(now - since, Ordering::Relaxed);
            }
        }
    }

    pub fn uptime_s(&self) -> f64 {
        let since = self.active_since.load(Ordering::Relaxed);
        let extra = if since != 0 { now_ns() - since } else { 0 };
        (self.active_ns.load(Ordering::Relaxed) + extra) as f64 / 1e9
    }

    pub fn reset(&self) {
        self.session_base.store(self.sent.total(), Ordering::Relaxed);
        self.delivered_base.store(self.delivered.total(), Ordering::Relaxed);
        self.peak_milli.store(0, Ordering::Relaxed);
        self.active_ns.store(0, Ordering::Relaxed);
        if self.active_since.load(Ordering::Relaxed) != 0 {
            self.active_since.store(now_ns(), Ordering::Relaxed);
        }
    }

    pub fn snapshot(&self) -> Snapshot {
        let now = now_ns();
        let window = 1_000_000_000;
        let horizon = now.saturating_sub(window);
        let (cps, interval_ms, jitter_ms) = rate(&self.sent.since(horizon), now, window);
        let (dcps, _, _) = rate(&self.delivered.since(horizon), now, window);
        let peak = self.peak_milli.fetch_max((cps * 1000.0) as u64, Ordering::Relaxed).max((cps * 1000.0) as u64);
        Snapshot {
            cps,
            interval_ms,
            jitter_ms,
            session: self.sent.total() - self.session_base.load(Ordering::Relaxed).min(self.sent.total()),
            peak: peak as f64 / 1000.0,
            delivered_cps: dcps,
            delivered_total: self.delivered.total() - self.delivered_base.load(Ordering::Relaxed).min(self.delivered.total()),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn live_rate() {
        let s = Stats::default();
        let now = now_ns() + 5_000_000_000;
        let ts: Vec<u64> = (0..50).map(|i| now - (49 - i) * 20_000_000).collect();
        let (cps, mean, jitter) = rate(&ts, now, 1_000_000_000);
        assert!((cps - 50.0).abs() < 0.5, "{cps}");
        assert!((mean - 20.0).abs() < 1e-6);
        assert!(jitter < 1e-6);
        for t in &ts {
            s.sent.record(*t);
        }
        assert_eq!(s.sent.total(), 50);
        assert_eq!(s.sent.since(ts[10]).len(), 40);
    }
}
