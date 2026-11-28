//! Application state, shortcut handling and the eframe `App` implementation.

use crate::engine::{Config, Engine, EngineHandle, OutputKind, State};
use crate::hotkey::{Hotkey, MatchEvent, Matcher, MouseButton, Trigger};
use crate::hud::HudImage;
use crate::i18n::{self, t, tf};
use crate::platform::{self, RawEvent};
use crate::settings::{self, Mode, Output, Profile, Settings, Store};
use crate::stats::{now_ns, Snapshot, Stats};
use crate::tray::Tray;
use crate::ui;
use egui::{Context, ViewportCommand};
use parking_lot::Mutex;
use std::collections::VecDeque;
use std::sync::atomic::{AtomicBool, AtomicU8, Ordering};
use std::sync::{Arc, OnceLock};
use std::time::{Duration, Instant};

pub const EMERGENCY: u32 = 1;
pub const HUD_TOGGLE: u32 = 2;
pub const HUD_EDIT: u32 = 3;
pub const PROFILE_BASE: u32 = 100;

#[derive(Clone, Debug)]
pub enum Cmd {
    Toast(String),
    ToggleHud,
    ToggleHudEdit,
    SelectProfile(String, bool),
    Show,
    Toggle,
    Quit,
}

#[derive(Default)]
pub struct Bound {
    pub profile_ids: Vec<String>,
    pub active_id: String,
    pub hold: bool,
}

/// State reachable from the input listener, tray and click threads.
pub struct Shared {
    pub engine: EngineHandle,
    pub stats: Arc<Stats>,
    pub matcher: Mutex<Matcher>,
    pub suspended: AtomicBool,
    pub cmds: Mutex<Vec<Cmd>>,
    pub ctx: OnceLock<Context>,
    pub bound: Mutex<Bound>,
    /// Which injected mouse button counts as a delivered click (0 = none, 1..=5 = MouseButton).
    pub counted: AtomicU8,
}

impl Shared {
    pub fn push(&self, c: Cmd) {
        self.cmds.lock().push(c);
        if let Some(ctx) = self.ctx.get() {
            ctx.request_repaint();
        }
    }

    fn on_match(&self, m: MatchEvent) {
        match m {
            MatchEvent::Pressed(EMERGENCY) => {
                self.engine.stop();
                self.push(Cmd::Toast(t("toast.emergency").into()));
            }
            MatchEvent::Pressed(HUD_TOGGLE) => self.push(Cmd::ToggleHud),
            MatchEvent::Pressed(HUD_EDIT) => self.push(Cmd::ToggleHudEdit),
            MatchEvent::Pressed(id) if id >= PROFILE_BASE => {
                let b = self.bound.lock();
                let Some(pid) = b.profile_ids.get((id - PROFILE_BASE) as usize).cloned() else { return };
                if pid == b.active_id {
                    // Acted on right here, on the listener thread: no UI round trip before the first click.
                    if b.hold {
                        self.engine.start()
                    } else {
                        self.engine.toggle()
                    }
                } else {
                    drop(b);
                    self.push(Cmd::SelectProfile(pid, true));
                }
            }
            MatchEvent::Released(id) if id >= PROFILE_BASE => {
                let b = self.bound.lock();
                if b.hold && b.profile_ids.get((id - PROFILE_BASE) as usize) == Some(&b.active_id) {
                    self.engine.stop();
                }
            }
            _ => {}
        }
    }

    pub fn handle(&self, ev: RawEvent) {
        match ev {
            RawEvent::Mouse { button, down, injected: true } => {
                if down && self.counted.load(Ordering::Relaxed) == button_code(button) {
                    self.stats.delivered.record(now_ns());
                }
            }
            RawEvent::Mouse { button, down, .. } => {
                let m = self.matcher.lock().feed(Trigger::Mouse(button), down, self.suspended.load(Ordering::Relaxed));
                if let Some(m) = m {
                    self.on_match(m);
                }
            }
            RawEvent::Key { modifier: Some(m), down, .. } => self.matcher.lock().modifier(m, down),
            RawEvent::Key { key: Some(k), down, .. } => {
                let m = self.matcher.lock().feed(Trigger::Key(k), down, self.suspended.load(Ordering::Relaxed));
                if let Some(m) = m {
                    self.on_match(m);
                }
            }
            _ => {}
        }
    }
}

fn button_code(b: MouseButton) -> u8 {
    match b {
        MouseButton::Left => 1,
        MouseButton::Right => 2,
        MouseButton::Middle => 3,
        MouseButton::X1 => 4,
        MouseButton::X2 => 5,
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Page {
    Dashboard,
    Performance,
    Hud,
    Settings,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Capture {
    ProfileHotkey,
    OutputKey,
    Emergency,
    HudToggle,
    HudEdit,
}

pub struct Args {
    pub tray: bool,
    pub wait_for: Option<u32>,
}

pub struct App {
    pub settings: Settings,
    pub store: Store,
    pub engine: Engine,
    pub stats: Arc<Stats>,
    pub shared: Arc<Shared>,
    pub page: Page,
    pub toast: Option<(String, Instant)>,
    pub capture: Option<Capture>,
    pub hud_editing: bool,
    pub hud_image: HudImage,
    pub history: VecDeque<f32>,
    pub snapshot: Snapshot,
    pub cpu_percent: f64,
    pub rss: u64,
    pub threads: u32,
    pub listener_error: Option<String>,
    pub tray: Option<Tray>,
    pub visible: bool,
    pub fps: Option<crate::fps::GameFps>,
    pub hud_drag: Option<egui::Pos2>,
    dirty_at: Option<Instant>,
    last_sample: Instant,
    last_history: Instant,
    last_cpu: (f64, Instant),
    quitting: bool,
    first_frame: bool,
    start_hidden: bool,
    tray_state: (bool, bool, bool),
}

impl App {
    pub fn new(cc: &eframe::CreationContext<'_>, args: Args) -> App {
        let store = Store::new(settings::config_dir());
        let settings = store.load();
        i18n::apply(&settings.general.language);
        ui::install_style(&cc.egui_ctx);

        let stats = Arc::new(Stats::default());
        let engine = Engine::new(stats.clone());
        let shared = Arc::new(Shared {
            engine: engine.handle(),
            stats: stats.clone(),
            matcher: Mutex::new(Matcher::new()),
            suspended: AtomicBool::new(false),
            cmds: Mutex::new(Vec::new()),
            ctx: OnceLock::new(),
            bound: Mutex::new(Bound::default()),
            counted: AtomicU8::new(0),
        });
        let _ = shared.ctx.set(cc.egui_ctx.clone());
        {
            let ctx = cc.egui_ctx.clone();
            engine.on_state(move |_| ctx.request_repaint());
        }
        let sink_shared = shared.clone();
        let show_shared = shared.clone();
        let listener_error = platform::start_listener(
            Arc::new(move |ev| sink_shared.handle(ev)),
            Box::new(move || show_shared.push(Cmd::Show)),
        )
        .err();

        platform::set_process_priority(settings.general.high_priority);
        platform::set_autostart(settings.general.autostart);
        let tray = Tray::new(shared.clone());
        let now = Instant::now();
        let mut app = App {
            settings,
            store,
            engine,
            stats,
            shared,
            // CADENCE_PAGE lets screenshots / tests open a given page directly.
            page: match std::env::var("CADENCE_PAGE").as_deref() {
                Ok("performance") => Page::Performance,
                Ok("hud") => Page::Hud,
                Ok("settings") => Page::Settings,
                _ => Page::Dashboard,
            },
            toast: None,
            capture: None,
            hud_editing: false,
            hud_image: HudImage::default(),
            history: VecDeque::from(vec![0.0; 60]),
            snapshot: Snapshot::default(),
            cpu_percent: 0.0,
            rss: 0,
            threads: 0,
            listener_error,
            tray,
            visible: true,
            fps: crate::fps::GameFps::new(),
            hud_drag: None,
            dirty_at: None,
            last_sample: now,
            last_history: now,
            last_cpu: (platform::process_metrics().cpu_seconds, now),
            quitting: false,
            first_frame: true,
            start_hidden: args.tray,
            tray_state: (false, false, false),
        };
        app.apply_config();
        app.rebind();
        app
    }

    // ── engine & shortcuts ──────────────────────────────────────────────────

    pub fn apply_config(&mut self) {
        let g = &self.settings.general;
        let p = self.settings.profile();
        let output = match p.output {
            Output::Left => OutputKind::Button(MouseButton::Left),
            Output::Right => OutputKind::Button(MouseButton::Right),
            Output::Middle => OutputKind::Button(MouseButton::Middle),
            Output::Key => OutputKind::Key(
                crate::hotkey::parse_key(&p.key).and_then(platform::key_code).unwrap_or(0),
            ),
        };
        let counted = match output {
            OutputKind::Button(b) => button_code(b),
            OutputKind::Key(_) => 0,
        };
        self.shared.counted.store(counted, Ordering::Relaxed);
        self.engine.set_config(Config {
            cps: settings::effective_cps(p, g),
            randomize: p.randomize,
            jitter_percent: p.jitter,
            output,
            press_ms: p.press_ms,
            restrict_to_target: p.restrict_to_target,
            target: p.target.clone(),
            compete: p.compete,
            catch_up: p.catch_up,
        });
        let mut b = self.shared.bound.lock();
        b.active_id = p.id.clone();
        b.hold = p.mode == Mode::Hold;
    }

    pub fn rebind(&mut self) {
        let g = &self.settings.general;
        let active = self.settings.profile().clone();
        let mut bindings: Vec<(Hotkey, u32)> = Vec::new();
        let mut used = Vec::new();
        let ai = self.settings.active_index();
        if let Some(h) = Hotkey::parse(&active.hotkey) {
            bindings.push((h, PROFILE_BASE + ai as u32));
            used.push(h);
        }
        for (i, p) in self.settings.profiles.iter().enumerate() {
            if i == ai {
                continue;
            }
            if let Some(h) = Hotkey::parse(&p.hotkey) {
                if !used.contains(&h) {
                    used.push(h);
                    bindings.push((h, PROFILE_BASE + i as u32));
                }
            }
        }
        for (text, id) in [(&g.emergency_hotkey, EMERGENCY), (&g.hud_toggle_hotkey, HUD_TOGGLE), (&g.hud_edit_hotkey, HUD_EDIT)] {
            if let Some(h) = Hotkey::parse(text) {
                bindings.push((h, id));
            }
        }
        self.shared.bound.lock().profile_ids = self.settings.profiles.iter().map(|p| p.id.clone()).collect();
        self.shared.matcher.lock().set_bindings(bindings);
    }

    pub fn profile_changed(&mut self, rebind: bool) {
        self.apply_config();
        if rebind {
            self.rebind();
        }
        self.mark_dirty();
    }

    pub fn general_changed(&mut self) {
        i18n::apply(&self.settings.general.language);
        platform::set_process_priority(self.settings.general.high_priority);
        self.apply_config();
        self.rebind();
        self.mark_dirty();
    }

    pub fn set_autostart(&mut self, on: bool) {
        self.settings.general.autostart = on;
        platform::set_autostart(on);
        self.mark_dirty();
    }

    pub fn select_profile(&mut self, id: &str, start: bool) {
        if self.settings.active_profile != id && self.settings.profiles.iter().any(|p| p.id == id) {
            self.settings.active_profile = id.to_string();
            self.apply_config();
            self.rebind();
            self.mark_dirty();
            let name = self.settings.profile().name.clone();
            self.show_toast(tf("toast.profile", &[("name", &name)]));
        }
        if start {
            self.engine.start();
        }
    }

    pub fn add_profile(&mut self) {
        let n = self.settings.profiles.len() + 1;
        let p = Profile { name: format!("{} {n}", t("dash.identity")), ..Profile::default() };
        let id = p.id.clone();
        self.settings.profiles.push(p);
        self.rebind();
        self.select_profile(&id, false);
    }

    pub fn duplicate_profile(&mut self) {
        let mut p = self.settings.profile().clone();
        p.id = settings::new_id();
        p.name = format!("{} (2)", p.name);
        p.preset.clear();
        let id = p.id.clone();
        let at = self.settings.active_index() + 1;
        self.settings.profiles.insert(at, p);
        self.rebind();
        self.select_profile(&id, false);
    }

    pub fn delete_profile(&mut self) {
        if self.settings.profiles.len() <= 1 {
            return;
        }
        self.engine.stop();
        let i = self.settings.active_index();
        self.settings.profiles.remove(i);
        let id = self.settings.profiles[i.saturating_sub(1).min(self.settings.profiles.len() - 1)].id.clone();
        self.settings.active_profile = String::new();
        self.rebind();
        self.select_profile(&id, false);
    }

    pub fn reset_settings(&mut self) {
        self.engine.stop();
        self.settings = Settings::default();
        i18n::apply(&self.settings.general.language);
        platform::set_autostart(false);
        self.apply_config();
        self.rebind();
        self.save_now();
        self.show_toast(t("toast.reset").into());
    }

    pub fn reset_stats(&mut self) {
        self.stats.reset();
        self.history = VecDeque::from(vec![0.0; 60]);
    }

    pub fn set_capture(&mut self, c: Option<Capture>) {
        self.shared.suspended.store(c.is_some(), Ordering::Relaxed);
        self.capture = c;
    }

    // ── HUD ─────────────────────────────────────────────────────────────────

    pub fn toggle_hud(&mut self) {
        self.settings.hud.enabled = !self.settings.hud.enabled;
        if !self.settings.hud.enabled {
            self.hud_editing = false;
        }
        self.mark_dirty();
        self.show_toast(t(if self.settings.hud.enabled { "toast.hud.on" } else { "toast.hud.off" }).into());
    }

    pub fn toggle_hud_edit(&mut self) {
        if !self.settings.hud.enabled {
            self.settings.hud.enabled = true;
            self.mark_dirty();
        }
        self.hud_editing = !self.hud_editing;
        if self.hud_editing {
            self.show_toast(t("toast.edit").into());
        }
    }

    pub fn reset_hud_position(&mut self) {
        self.settings.hud.x = -1.0;
        self.settings.hud.y = -1.0;
        self.mark_dirty();
    }

    // ── persistence, toasts, sampling ───────────────────────────────────────

    pub fn mark_dirty(&mut self) {
        self.dirty_at = Some(Instant::now());
    }

    pub fn save_now(&mut self) {
        self.dirty_at = None;
        let _ = self.store.save(&self.settings);
    }

    pub fn show_toast(&mut self, text: String) {
        self.toast = Some((text, Instant::now()));
    }

    pub fn state(&self) -> State {
        self.engine.state()
    }

    pub fn live_cps(&self) -> f64 {
        if self.state() == State::Clicking {
            self.snapshot.cps
        } else {
            0.0
        }
    }

    fn sample(&mut self) {
        let now = Instant::now();
        self.snapshot = self.stats.snapshot();
        if now.duration_since(self.last_history) >= Duration::from_secs(1) {
            self.last_history = now;
            self.history.pop_front();
            self.history.push_back(self.live_cps() as f32);
            let m = platform::process_metrics();
            let dt = now.duration_since(self.last_cpu.1).as_secs_f64();
            if dt > 0.0 {
                let cores = std::thread::available_parallelism().map(|n| n.get()).unwrap_or(1) as f64;
                self.cpu_percent = ((m.cpu_seconds - self.last_cpu.0) / dt * 100.0 / cores).max(0.0);
            }
            self.last_cpu = (m.cpu_seconds, now);
            self.rss = m.rss_bytes;
            self.threads = m.threads;
        }
    }

    fn process_commands(&mut self, ctx: &Context) {
        let cmds: Vec<Cmd> = std::mem::take(&mut *self.shared.cmds.lock());
        for c in cmds {
            match c {
                Cmd::Toast(s) => self.show_toast(s),
                Cmd::ToggleHud => self.toggle_hud(),
                Cmd::ToggleHudEdit => self.toggle_hud_edit(),
                Cmd::SelectProfile(id, start) => self.select_profile(&id, start),
                Cmd::Toggle => self.engine.toggle(),
                Cmd::Show => {
                    self.visible = true;
                    ctx.send_viewport_cmd(ViewportCommand::Visible(true));
                    ctx.send_viewport_cmd(ViewportCommand::Minimized(false));
                    ctx.send_viewport_cmd(ViewportCommand::Focus);
                }
                Cmd::Quit => self.quit(ctx),
            }
        }
    }

    pub fn hide_to_tray(&mut self, ctx: &Context) {
        self.visible = false;
        ctx.send_viewport_cmd(ViewportCommand::Visible(false));
    }

    pub fn quit(&mut self, ctx: &Context) {
        self.quitting = true;
        self.engine.stop();
        self.save_now();
        ctx.send_viewport_cmd(ViewportCommand::Close);
    }
}

impl eframe::App for App {
    fn logic(&mut self, ctx: &Context, _frame: &mut eframe::Frame) {
        if self.first_frame {
            self.first_frame = false;
            if (self.start_hidden || self.settings.general.start_in_tray) && self.tray.is_some() {
                self.hide_to_tray(ctx);
            }
        }
        self.process_commands(ctx);

        if ctx.input(|i| i.viewport().close_requested()) && !self.quitting {
            if self.settings.general.close_to_tray && self.tray.is_some() {
                ctx.send_viewport_cmd(ViewportCommand::CancelClose);
                self.hide_to_tray(ctx);
            } else {
                self.quit(ctx);
            }
        }

        let active = self.engine.active();
        let interval = if active { Duration::from_millis(100) } else { Duration::from_millis(500) };
        if self.last_sample.elapsed() >= interval {
            self.last_sample = Instant::now();
            self.sample();
        }
        if let Some(fps) = &mut self.fps {
            fps.tick(self.settings.hud.enabled && self.settings.hud.show_fps || self.page == Page::Performance && self.visible);
        }
        if self.dirty_at.is_some_and(|t| t.elapsed() > Duration::from_millis(400)) {
            self.save_now();
        }
        let tray_state = (active, self.settings.hud.enabled, i18n::is_french());
        if tray_state != self.tray_state {
            self.tray_state = tray_state;
            if let Some(tray) = &mut self.tray {
                tray.update(active, self.settings.hud.enabled);
            }
        }
        if !self.visible && self.settings.hud.enabled {
            // Keep the HUD (drawn from `ui`) alive while the main window sits in the tray.
            ctx.send_viewport_cmd(ViewportCommand::RequestPaintWhileHidden);
        }
        ctx.request_repaint_after(interval);
    }

    fn ui(&mut self, ui: &mut egui::Ui, _frame: &mut eframe::Frame) {
        ui::draw(self, ui);
        crate::hud::show_viewport(self, ui.ctx());
    }

    fn clear_color(&self, _visuals: &egui::Visuals) -> [f32; 4] {
        [0.0, 0.0, 0.0, 0.0]
    }

    fn on_exit(&mut self, _gl: Option<&eframe::glow::Context>) {
        self.engine.stop();
        self.save_now();
    }
}
