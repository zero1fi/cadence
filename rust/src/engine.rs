//! The click engine: one dedicated thread on an absolute timeline.
//!
//! * The first click of a burst is sent the instant the thread wakes, before any bookkeeping.
//! * Timing errors never accumulate (`next += interval`).
//! * Competition mode: real-time priority, a high-resolution sleep that hands over to a short
//!   spin for the last few hundred microseconds, and catch-up of clicks missed during a stall,
//!   so the delivered count per second stays exact even when the machine is loaded.
//! * A press with no hold time is sent as one atomic down+up batch, so nothing (not even another
//!   macro's input) can be interleaved between our press and our release.

use crate::hotkey::MouseButton;
use crate::platform::{self, ForegroundProbe, Injector, Signal};
use crate::settings::{MAX_CPS, MIN_CPS};
use crate::stats::{instant_ns, Stats};
use parking_lot::Mutex;
use std::sync::atomic::{AtomicBool, AtomicU8, Ordering};
use std::sync::Arc;
use std::time::{Duration, Instant};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum State {
    Idle = 0,
    Clicking = 1,
    PausedSelf = 2,
    PausedTarget = 3,
}

impl State {
    fn from_u8(v: u8) -> State {
        match v {
            1 => State::Clicking,
            2 => State::PausedSelf,
            3 => State::PausedTarget,
            _ => State::Idle,
        }
    }

    pub fn key(self) -> &'static str {
        match self {
            State::Idle => "idle",
            State::Clicking => "clicking",
            State::PausedSelf => "paused_self",
            State::PausedTarget => "paused_target",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq)]
pub enum OutputKind {
    Button(MouseButton),
    Key(u32),
}

#[derive(Clone, Debug, PartialEq)]
pub struct Config {
    pub cps: f64,
    pub randomize: bool,
    pub jitter_percent: f64,
    pub output: OutputKind,
    pub press_ms: f64,
    pub restrict_to_target: bool,
    pub target: String,
    pub compete: bool,
    pub catch_up: bool,
}

impl Default for Config {
    fn default() -> Self {
        Self {
            cps: 15.0,
            randomize: true,
            jitter_percent: 12.0,
            output: OutputKind::Button(MouseButton::Left),
            press_ms: 0.0,
            restrict_to_target: false,
            target: String::new(),
            compete: false,
            catch_up: true,
        }
    }
}

/// Small, fast PRNG (xorshift64*); quality is plenty for timing jitter.
pub struct Rng(u64);

impl Rng {
    pub fn new(seed: u64) -> Self {
        Rng(seed | 1)
    }
    pub fn next_f64(&mut self) -> f64 {
        self.0 ^= self.0 >> 12;
        self.0 ^= self.0 << 25;
        self.0 ^= self.0 >> 27;
        (self.0.wrapping_mul(0x2545_F491_4F6C_DD1D) >> 11) as f64 / (1u64 << 53) as f64
    }
}

/// Interval to the next click. Humanisation is ~normal, bounded to ±jitter, mean-preserving.
pub fn next_interval(cfg: &Config, rng: &mut Rng) -> Duration {
    let cps = cfg.cps.clamp(MIN_CPS, MAX_CPS);
    let mut ms = 1000.0 / cps;
    if cfg.randomize && cfg.jitter_percent > 0.0 {
        let u1 = 1.0 - rng.next_f64();
        let u2 = rng.next_f64();
        let z = (-2.0 * u1.ln()).sqrt() * (2.0 * std::f64::consts::PI * u2).cos();
        ms *= 1.0 + (z * 0.4).clamp(-1.0, 1.0) * (cfg.jitter_percent / 100.0);
    }
    Duration::from_secs_f64(ms.max(0.25) / 1000.0)
}

/// How far behind the timeline we may fall before giving up on catching up (in intervals).
const MAX_CATCH_UP: u32 = 4;

struct Shared {
    active: AtomicBool,
    disposed: AtomicBool,
    state: AtomicU8,
    config: Mutex<Arc<Config>>,
    signal: Signal,
    on_state: Mutex<Option<Box<dyn Fn(State) + Send + Sync>>>,
}

pub struct Engine {
    shared: Arc<Shared>,
    thread: Option<std::thread::JoinHandle<()>>,
}

impl Engine {
    pub fn new(stats: Arc<Stats>) -> Engine {
        let shared = Arc::new(Shared {
            active: AtomicBool::new(false),
            disposed: AtomicBool::new(false),
            state: AtomicU8::new(0),
            config: Mutex::new(Arc::new(Config::default())),
            signal: Signal::new(),
            on_state: Mutex::new(None),
        });
        let s2 = shared.clone();
        let thread = std::thread::Builder::new()
            .name("cadence-clicker".into())
            .spawn(move || run(s2, stats))
            .expect("spawn click thread");
        Engine { shared, thread: Some(thread) }
    }

    pub fn on_state(&self, f: impl Fn(State) + Send + Sync + 'static) {
        *self.shared.on_state.lock() = Some(Box::new(f));
    }

    pub fn set_config(&self, cfg: Config) {
        let mut cur = self.shared.config.lock();
        if **cur != cfg {
            *cur = Arc::new(cfg);
        }
    }

    pub fn config(&self) -> Arc<Config> {
        self.shared.config.lock().clone()
    }

    pub fn active(&self) -> bool {
        self.shared.active.load(Ordering::Acquire)
    }

    pub fn state(&self) -> State {
        State::from_u8(self.shared.state.load(Ordering::Acquire))
    }

    pub fn start(&self) {
        if !self.shared.active.swap(true, Ordering::AcqRel) {
            self.shared.signal.set();
        }
    }

    pub fn stop(&self) {
        if self.shared.active.swap(false, Ordering::AcqRel) {
            self.shared.signal.set();
        }
    }

    pub fn toggle(&self) {
        if self.active() {
            self.stop()
        } else {
            self.start()
        }
    }

    pub fn handle(&self) -> EngineHandle {
        EngineHandle(self.shared.clone())
    }
}

/// Cheap clonable control for other threads (shortcut listener, tray).
#[derive(Clone)]
pub struct EngineHandle(Arc<Shared>);

impl EngineHandle {
    pub fn start(&self) {
        if !self.0.active.swap(true, Ordering::AcqRel) {
            self.0.signal.set();
        }
    }
    pub fn stop(&self) {
        if self.0.active.swap(false, Ordering::AcqRel) {
            self.0.signal.set();
        }
    }
    pub fn toggle(&self) {
        if self.0.active.load(Ordering::Acquire) {
            self.stop()
        } else {
            self.start()
        }
    }
}

impl Drop for Engine {
    fn drop(&mut self) {
        self.shared.disposed.store(true, Ordering::Release);
        self.shared.active.store(false, Ordering::Release);
        self.shared.signal.set();
        if let Some(t) = self.thread.take() {
            let _ = t.join();
        }
    }
}

fn publish(shared: &Shared, stats: &Stats, st: State) {
    let prev = shared.state.swap(st as u8, Ordering::AcqRel);
    if prev != st as u8 {
        stats.set_active(st == State::Clicking);
        if let Some(cb) = shared.on_state.lock().as_ref() {
            cb(st);
        }
    }
}

/// Decides whether a click may land now: never on Cadence itself, optionally only on the game.
struct Gate {
    probe: ForegroundProbe,
    own_pid: u32,
    checked: Option<Instant>,
    pid: u32,
    identity: String,
}

impl Gate {
    fn check(&mut self, cfg: &Config, now: Instant) -> State {
        if self.checked.is_none_or(|t| now.duration_since(t) > Duration::from_millis(40)) {
            self.checked = Some(now);
            let (pid, identity) = self.probe.query();
            self.pid = pid;
            self.identity = identity;
        }
        if self.pid == self.own_pid && self.pid != 0 {
            return State::PausedSelf;
        }
        if !cfg.restrict_to_target {
            return State::Clicking;
        }
        let target = cfg.target.trim().to_lowercase();
        if !target.is_empty() && self.identity.contains(&target) {
            State::Clicking
        } else {
            State::PausedTarget
        }
    }
}

/// Injector wrapper; `CADENCE_DRY_RUN=1` runs the full timing loop without emitting input
/// (benchmarks and tests never touch the user's session).
struct Output {
    inj: Option<Injector>,
}

impl Output {
    fn new() -> Output {
        let dry = std::env::var_os("CADENCE_DRY_RUN").is_some_and(|v| v != "0");
        Output { inj: (!dry).then(Injector::new) }
    }
    fn click(&mut self, o: OutputKind) {
        if let Some(i) = &mut self.inj {
            match o {
                OutputKind::Button(b) => i.click(b),
                OutputKind::Key(k) => i.key_click(k),
            }
        }
    }
    fn set(&mut self, o: OutputKind, down: bool) {
        if let Some(i) = &mut self.inj {
            match o {
                OutputKind::Button(b) => i.button(b, down),
                OutputKind::Key(k) => i.key(k, down),
            }
        }
    }
}

fn run(shared: Arc<Shared>, stats: Arc<Stats>) {
    let mut injector = Output::new();
    let mut gate = Gate { probe: ForegroundProbe::new(), own_pid: std::process::id(), checked: None, pid: 0, identity: String::new() };
    let mut rng = Rng::new(instant_ns(Instant::now()) ^ 0x9E37_79B9_7F4A_7C15);
    let mut boost = platform::ThreadBoost::new();

    while !shared.disposed.load(Ordering::Acquire) {
        if !shared.active.load(Ordering::Acquire) {
            publish(&shared, &stats, State::Idle);
            boost.relax();
            shared.signal.wait(None, Duration::ZERO);
            continue;
        }
        let mut cfg = shared.config.lock().clone();
        boost.apply(cfg.compete);
        let mut next = Instant::now();
        while shared.active.load(Ordering::Acquire) && !shared.disposed.load(Ordering::Acquire) {
            {
                let latest = shared.config.lock();
                if !Arc::ptr_eq(&latest, &cfg) {
                    cfg = latest.clone();
                    drop(latest);
                    boost.apply(cfg.compete);
                }
            }
            let now = Instant::now();
            let st = gate.check(&cfg, now);
            let interval = next_interval(&cfg, &mut rng);
            if st == State::Clicking {
                let press = Duration::from_secs_f64((cfg.press_ms / 1000.0).min(interval.as_secs_f64() * 0.8));
                let down_at = Instant::now();
                if press < Duration::from_micros(500) {
                    injector.click(cfg.output);
                    publish(&shared, &stats, st);
                } else {
                    injector.set(cfg.output, true);
                    publish(&shared, &stats, st);
                    // A stop request during the hold still releases the button.
                    sleep_until(&shared, down_at + press, spin_tail(&cfg), false);
                    injector.set(cfg.output, false);
                }
                stats.sent.record(instant_ns(down_at));
            } else {
                publish(&shared, &stats, st);
            }

            next += interval;
            let now = Instant::now();
            if next < now {
                let behind = now - next;
                if !(cfg.catch_up && st == State::Clicking && behind < interval * MAX_CATCH_UP) {
                    next = now; // too far behind (or catch-up off): resynchronise instead of bursting
                }
                // else: leave `next` in the past so the missed clicks go out immediately.
            }
            if sleep_until(&shared, next, spin_tail(&cfg), true) {
                break;
            }
        }
    }
    publish(&shared, &stats, State::Idle);
}

/// Sleeps until `deadline`; config changes do not cut the sleep short. Returns true if a stop
/// request interrupted it (only when `stoppable`).
fn sleep_until(shared: &Shared, deadline: Instant, tail: Duration, stoppable: bool) -> bool {
    while Instant::now() < deadline {
        if shared.signal.wait(Some(deadline), tail)
            && stoppable
            && (!shared.active.load(Ordering::Acquire) || shared.disposed.load(Ordering::Acquire))
        {
            return true;
        }
    }
    false
}

fn spin_tail(cfg: &Config) -> Duration {
    if cfg.compete {
        Duration::from_micros(250)
    } else {
        Duration::ZERO
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn interval_math() {
        let mut rng = Rng::new(7);
        let cfg = Config { cps: 1000.0, randomize: false, ..Config::default() };
        assert_eq!(next_interval(&cfg, &mut rng), Duration::from_millis(1));
        let cfg = Config { cps: 20.0, randomize: true, jitter_percent: 25.0, ..Config::default() };
        let xs: Vec<f64> = (0..20000).map(|_| next_interval(&cfg, &mut rng).as_secs_f64() * 1000.0).collect();
        assert!(xs.iter().all(|x| (37.5 - 1e-6..=62.5 + 1e-6).contains(x)));
        let mean = xs.iter().sum::<f64>() / xs.len() as f64;
        assert!((mean - 50.0).abs() < 0.3, "{mean}");
    }

    /// Timing benchmark (no input is emitted). Run with:
    /// `cargo test --release -- --ignored --nocapture bench`
    #[test]
    #[ignore]
    fn bench_300cps_under_load() {
        std::env::set_var("CADENCE_DRY_RUN", "1");
        let cores = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(4);
        for (label, load) in [("idle", 0), ("all cores busy (rival macro + game)", cores)] {
            let stop = Arc::new(AtomicBool::new(false));
            let hogs: Vec<_> = (0..load)
                .map(|_| {
                    let stop = stop.clone();
                    std::thread::spawn(move || {
                        let mut x = 0u64;
                        while !stop.load(Ordering::Relaxed) {
                            x = x.wrapping_mul(6364136223846793005).wrapping_add(1);
                        }
                        x
                    })
                })
                .collect();
            for compete in [false, true] {
                let stats = Arc::new(Stats::default());
                let engine = Engine::new(stats.clone());
                engine.set_config(Config { cps: 300.0, randomize: false, compete, catch_up: compete, ..Config::default() });
                engine.start();
                std::thread::sleep(Duration::from_millis(300));
                let t0 = crate::stats::now_ns();
                let base = stats.sent.total();
                std::thread::sleep(Duration::from_secs(3));
                let sent = stats.sent.total() - base;
                let ts = stats.sent.since(t0);
                engine.stop();
                let gaps: Vec<f64> = ts.windows(2).map(|w| (w[1] - w[0]) as f64 / 1e6).collect();
                let mean = gaps.iter().sum::<f64>() / gaps.len().max(1) as f64;
                let sd = (gaps.iter().map(|g| (g - mean).powi(2)).sum::<f64>() / gaps.len().max(1) as f64).sqrt();
                let worst = gaps.iter().cloned().fold(0.0, f64::max);
                println!(
                    "{label:<38} compete={compete:<5} clicks/3s={sent:>4} (target 900) cps={:>6.1} mean={mean:.3}ms sd={sd:.3}ms worst gap={worst:.2}ms",
                    sent as f64 / 3.0
                );
            }
            stop.store(true, Ordering::Relaxed);
            for h in hogs {
                let _ = h.join();
            }
        }
    }
}
