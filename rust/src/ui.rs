//! Main window: dark glass look, drawn with egui. Pages: dashboard, performance, HUD, settings.

use crate::app::{App, Capture, Page};
use crate::engine::State;
use crate::fps::FpsState;
use crate::hotkey::{self, Hotkey, Mods, MouseButton, Trigger};
use crate::hud;
use crate::i18n::{self, t, tf};
use crate::platform;
use crate::settings::{self, Mode, Output};
use egui::epaint::{Mesh, PathShape, PathStroke};
use egui::{
    Align, Color32, CornerRadius, Event, FontFamily, FontId, Key, Layout, Margin, PointerButton, Pos2, Rect, RichText,
    Sense, Shape, Stroke, StrokeKind, Ui, Vec2,
};
use std::time::Duration;

// ── palette & fonts ────────────────────────────────────────────────────────

pub const BG: Color32 = Color32::from_rgb(10, 10, 17);
pub const TEXT: Color32 = Color32::from_rgb(236, 237, 245);
pub const MUTED: Color32 = Color32::from_rgb(140, 144, 166);
pub const GREEN: Color32 = Color32::from_rgb(52, 211, 153);
pub const AMBER: Color32 = Color32::from_rgb(245, 158, 11);
pub const RED: Color32 = Color32::from_rgb(244, 63, 94);
pub const SWATCHES: [&str; 8] = ["#7C5CFF", "#3B82F6", "#06B6D4", "#10B981", "#F59E0B", "#F43F5E", "#EC4899", "#E5E7EB"];

pub fn hex(s: &str) -> Color32 {
    let s = s.trim_start_matches('#');
    if s.len() == 6 {
        if let Ok(v) = u32::from_str_radix(s, 16) {
            return Color32::from_rgb((v >> 16) as u8, (v >> 8) as u8, v as u8);
        }
    }
    Color32::from_rgb(124, 92, 255)
}

pub fn mix(a: Color32, b: Color32, t: f32) -> Color32 {
    let l = |x: u8, y: u8| (x as f32 + (y as f32 - x as f32) * t).round() as u8;
    Color32::from_rgba_unmultiplied(l(a.r(), b.r()), l(a.g(), b.g()), l(a.b(), b.b()), l(a.a(), b.a()))
}

fn alpha(c: Color32, a: f32) -> Color32 {
    Color32::from_rgba_unmultiplied(c.r(), c.g(), c.b(), (a * 255.0) as u8)
}

pub fn regular(size: f32) -> FontId {
    FontId::new(size, FontFamily::Proportional)
}

pub fn bold(size: f32) -> FontId {
    FontId::new(size, FontFamily::Name("bold".into()))
}

pub fn install_style(ctx: &egui::Context) {
    let mut fonts = egui::FontDefinitions::default();
    let mut bold_family = fonts.families.get(&FontFamily::Proportional).cloned().unwrap_or_default();
    if let Some((reg, b)) = platform::load_fonts() {
        fonts.font_data.insert("cad-regular".into(), egui::FontData::from_owned(reg).into());
        fonts.font_data.insert("cad-bold".into(), egui::FontData::from_owned(b).into());
        fonts.families.entry(FontFamily::Proportional).or_default().insert(0, "cad-regular".into());
        bold_family.insert(0, "cad-bold".into());
    }
    fonts.families.insert(FontFamily::Name("bold".into()), bold_family);
    ctx.set_fonts(fonts);

    let mut style = (*ctx.global_style()).clone();
    style.visuals = egui::Visuals::dark();
    let v = &mut style.visuals;
    v.panel_fill = BG;
    v.window_fill = Color32::from_rgb(20, 20, 30);
    v.extreme_bg_color = Color32::from_rgb(16, 16, 25);
    v.override_text_color = Some(TEXT);
    v.selection.bg_fill = Color32::from_rgb(124, 92, 255);
    v.selection.stroke = Stroke::new(1.0, Color32::WHITE);
    let r = CornerRadius::same(10);
    for w in [&mut v.widgets.noninteractive, &mut v.widgets.inactive, &mut v.widgets.hovered, &mut v.widgets.active, &mut v.widgets.open] {
        w.corner_radius = r;
    }
    v.widgets.inactive.bg_fill = Color32::from_white_alpha(14);
    v.widgets.inactive.weak_bg_fill = Color32::from_white_alpha(14);
    v.widgets.inactive.bg_stroke = Stroke::new(1.0, Color32::from_white_alpha(16));
    v.widgets.hovered.bg_fill = Color32::from_white_alpha(26);
    v.widgets.hovered.weak_bg_fill = Color32::from_white_alpha(26);
    v.widgets.hovered.bg_stroke = Stroke::new(1.0, Color32::from_white_alpha(40));
    v.widgets.active.bg_fill = Color32::from_white_alpha(36);
    v.widgets.active.weak_bg_fill = Color32::from_white_alpha(36);
    v.widgets.noninteractive.bg_stroke = Stroke::new(1.0, Color32::from_white_alpha(18));
    v.handle_shape = egui::style::HandleShape::Circle;
    style.spacing.item_spacing = Vec2::new(8.0, 8.0);
    style.spacing.button_padding = Vec2::new(12.0, 6.0);
    style.spacing.interact_size.y = 30.0;
    style.spacing.slider_width = 220.0;
    style.text_styles.insert(egui::TextStyle::Body, regular(14.0));
    style.text_styles.insert(egui::TextStyle::Button, regular(14.0));
    style.text_styles.insert(egui::TextStyle::Small, regular(12.0));
    style.text_styles.insert(egui::TextStyle::Heading, bold(20.0));
    ctx.set_global_style(style);
}

// ── small widgets ──────────────────────────────────────────────────────────

fn toggle(ui: &mut Ui, on: &mut bool, accent: Color32) -> bool {
    let (rect, resp) = ui.allocate_exact_size(Vec2::new(42.0, 24.0), Sense::click());
    if resp.clicked() {
        *on = !*on;
    }
    let k = ui.ctx().animate_bool(resp.id, *on);
    let p = ui.painter();
    p.rect_filled(rect, CornerRadius::same(12), mix(Color32::from_white_alpha(55), accent, k));
    let x = rect.min.x + 12.0 + k * (rect.width() - 24.0);
    p.circle_filled(Pos2::new(x, rect.center().y), 9.0, Color32::WHITE);
    resp.clicked()
}

fn card<R>(ui: &mut Ui, title: &str, accent: Color32, add: impl FnOnce(&mut Ui) -> R) -> R {
    egui::Frame::new()
        .fill(Color32::from_rgba_unmultiplied(255, 255, 255, 9))
        .stroke(Stroke::new(1.0, Color32::from_white_alpha(18)))
        .corner_radius(CornerRadius::same(16))
        .inner_margin(Margin::same(16))
        .show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.horizontal(|ui| {
                let (r, _) = ui.allocate_exact_size(Vec2::new(4.0, 16.0), Sense::hover());
                ui.painter().rect_filled(r, CornerRadius::same(2), accent);
                ui.label(RichText::new(title).font(bold(15.0)));
            });
            ui.add_space(4.0);
            add(ui)
        })
        .inner
}

fn desc(ui: &mut Ui, text: &str) {
    ui.label(RichText::new(text).color(MUTED).size(12.5));
}

/// Title on the left, control on the right.
fn row<R>(ui: &mut Ui, title: &str, add: impl FnOnce(&mut Ui) -> R) -> R {
    ui.horizontal(|ui| {
        ui.label(title);
        ui.with_layout(Layout::right_to_left(Align::Center), add).inner
    })
    .inner
}

fn chip(ui: &mut Ui, text: &str, selected: bool, accent: Color32) -> bool {
    let fill = if selected { alpha(accent, 0.28) } else { Color32::from_white_alpha(10) };
    let stroke = if selected { Stroke::new(1.0, accent) } else { Stroke::new(1.0, Color32::from_white_alpha(18)) };
    ui.add(egui::Button::new(RichText::new(text).size(13.0)).fill(fill).stroke(stroke).corner_radius(CornerRadius::same(9)))
        .clicked()
}

fn primary(ui: &mut Ui, text: &str, accent: Color32) -> bool {
    ui.add(egui::Button::new(RichText::new(text).font(bold(13.5)).color(Color32::WHITE)).fill(accent).corner_radius(CornerRadius::same(10)))
        .clicked()
}

fn swatches(ui: &mut Ui, current: &mut String, extra_profile: bool) -> bool {
    let mut changed = false;
    ui.horizontal_wrapped(|ui| {
        if extra_profile {
            let sel = current == "profile";
            if chip(ui, if i18n::is_french() { "Profil" } else { "Profile" }, sel, MUTED) {
                *current = "profile".into();
                changed = true;
            }
        }
        for s in SWATCHES {
            let (rect, resp) = ui.allocate_exact_size(Vec2::splat(24.0), Sense::click());
            let c = hex(s);
            let sel = current.eq_ignore_ascii_case(s);
            ui.painter().circle_filled(rect.center(), if resp.hovered() { 11.0 } else { 10.0 }, c);
            if sel {
                ui.painter().circle_stroke(rect.center(), 12.5, Stroke::new(2.0, Color32::WHITE));
            }
            if resp.clicked() {
                *current = s.to_string();
                changed = true;
            }
        }
    });
    changed
}

fn hotkey_button(ui: &mut Ui, app: &mut App, which: Capture, current: &str) {
    let capturing = app.capture.as_ref() == Some(&which);
    let text = if capturing { t("hotkey.press").to_string() } else { hotkey::label(current) };
    let accent = accent(app);
    let fill = if capturing { alpha(accent, 0.35) } else { Color32::from_white_alpha(14) };
    let r = ui.add(
        egui::Button::new(RichText::new(text).font(bold(13.0)))
            .fill(fill)
            .stroke(Stroke::new(1.0, if capturing { accent } else { Color32::from_white_alpha(22) }))
            .min_size(Vec2::new(120.0, 30.0)),
    );
    if r.clicked() {
        app.set_capture(if capturing { None } else { Some(which) });
    }
}

fn accent(app: &App) -> Color32 {
    hex(&app.settings.profile().accent)
}

fn state_label(app: &App) -> (String, Color32) {
    match app.state() {
        State::Clicking => (t("state.clicking").into(), GREEN),
        State::PausedSelf => (t("state.paused_self").into(), AMBER),
        State::PausedTarget => (tf("state.paused_target", &[("target", &app.settings.profile().target)]), AMBER),
        State::Idle => (t("state.idle").into(), MUTED),
    }
}

fn fmt_cps(v: f64) -> String {
    if v >= 100.0 {
        format!("{v:.0}")
    } else {
        format!("{v:.1}")
    }
}

// ── capture of shortcuts / keys ────────────────────────────────────────────

fn handle_capture(app: &mut App, ui: &Ui) {
    let Some(cap) = app.capture.clone() else { return };
    let events = ui.input(|i| i.events.clone());
    let mut result: Option<String> = None; // Some("") clears
    for ev in events {
        match ev {
            Event::Key { key: Key::Escape, pressed: true, .. } => {
                app.set_capture(None);
                return;
            }
            Event::Key { key: Key::Backspace, pressed: true, .. } if cap != Capture::OutputKey => {
                result = Some(String::new());
            }
            Event::Key { key, pressed: true, repeat: false, modifiers, .. } => {
                result = Some(if cap == Capture::OutputKey {
                    key.name().to_string()
                } else {
                    let mods = Mods { ctrl: modifiers.ctrl, shift: modifiers.shift, alt: modifiers.alt, sup: false };
                    Hotkey { trigger: Trigger::Key(key), mods }.serialize()
                });
            }
            Event::PointerButton { button, pressed: true, modifiers, .. } if cap != Capture::OutputKey => {
                let b = match button {
                    PointerButton::Middle => MouseButton::Middle,
                    PointerButton::Extra1 => MouseButton::X1,
                    PointerButton::Extra2 => MouseButton::X2,
                    _ => continue,
                };
                let mods = Mods { ctrl: modifiers.ctrl, shift: modifiers.shift, alt: modifiers.alt, sup: false };
                result = Some(Hotkey { trigger: Trigger::Mouse(b), mods }.serialize());
            }
            _ => {}
        }
        if result.is_some() {
            break;
        }
    }
    let Some(value) = result else { return };
    app.set_capture(None);
    match cap {
        Capture::ProfileHotkey => {
            app.settings.profile_mut().hotkey = value;
            app.profile_changed(true);
        }
        Capture::OutputKey => {
            app.settings.profile_mut().key = value;
            app.profile_changed(false);
        }
        Capture::Emergency => {
            app.settings.general.emergency_hotkey = value;
            app.general_changed();
        }
        Capture::HudToggle => {
            app.settings.general.hud_toggle_hotkey = value;
            app.general_changed();
        }
        Capture::HudEdit => {
            app.settings.general.hud_edit_hotkey = value;
            app.general_changed();
        }
    }
}

// ── backdrop ───────────────────────────────────────────────────────────────

fn blob(p: &egui::Painter, c: Pos2, r: f32, color: Color32) {
    let mut m = Mesh::default();
    m.colored_vertex(c, color);
    let n = 48;
    for i in 0..=n {
        let a = i as f32 / n as f32 * std::f32::consts::TAU;
        m.colored_vertex(c + Vec2::new(a.cos(), a.sin()) * r, Color32::TRANSPARENT);
    }
    for i in 1..=n as u32 {
        m.add_triangle(0, i, i + 1);
    }
    p.add(Shape::mesh(m));
}

fn backdrop(app: &App, ui: &Ui, rect: Rect) {
    let p = ui.painter();
    p.rect_filled(rect, CornerRadius::ZERO, BG);
    let accent = accent(app);
    let time = if app.settings.general.animations { ui.input(|i| i.time) as f32 * 0.6 } else { 0.0 };
    let w = rect.width();
    let h = rect.height();
    let a = Pos2::new(rect.min.x + w * (0.18 + 0.05 * (time * 0.21).sin()), rect.min.y + h * (0.12 + 0.05 * (time * 0.17).cos()));
    let b = Pos2::new(rect.min.x + w * (0.86 + 0.04 * (time * 0.13).cos()), rect.min.y + h * (0.78 + 0.06 * (time * 0.19).sin()));
    blob(p, a, w * 0.45, alpha(accent, 0.16));
    blob(p, b, w * 0.40, alpha(mix(accent, Color32::from_rgb(6, 182, 212), 0.6), 0.10));
}

// ── header ─────────────────────────────────────────────────────────────────

fn header(app: &mut App, ui: &mut Ui) {
    let accent = accent(app);
    ui.horizontal(|ui| {
        let (r, _) = ui.allocate_exact_size(Vec2::splat(34.0), Sense::hover());
        ui.painter().circle_filled(r.center(), 15.0, accent);
        ui.painter().circle_stroke(r.center(), 8.0, Stroke::new(3.0, Color32::WHITE));
        ui.vertical(|ui| {
            ui.spacing_mut().item_spacing.y = 0.0;
            ui.label(RichText::new("Cadence").font(bold(19.0)));
            ui.label(RichText::new(t("app.subtitle")).color(MUTED).size(12.0));
        });
        ui.add_space(18.0);
        egui::Frame::new()
            .fill(Color32::from_white_alpha(8))
            .stroke(Stroke::new(1.0, Color32::from_white_alpha(16)))
            .corner_radius(CornerRadius::same(12))
            .inner_margin(Margin::same(4))
            .show(ui, |ui| {
                ui.horizontal(|ui| {
                    ui.spacing_mut().item_spacing.x = 4.0;
                    for (page, key) in [(Page::Dashboard, "nav.dashboard"), (Page::Performance, "nav.performance"), (Page::Hud, "nav.hud"), (Page::Settings, "nav.settings")] {
                        let sel = app.page == page;
                        let b = egui::Button::new(RichText::new(t(key)).font(bold(13.0)).color(if sel { Color32::WHITE } else { MUTED }))
                            .fill(if sel { alpha(accent, 0.32) } else { Color32::TRANSPARENT })
                            .stroke(Stroke::NONE)
                            .corner_radius(CornerRadius::same(9));
                        if ui.add(b).clicked() {
                            app.page = page;
                        }
                    }
                });
            });
        ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
            let active = app.engine.active();
            let (rect, resp) = ui.allocate_exact_size(Vec2::splat(40.0), Sense::click());
            let c = rect.center();
            let col = if active { GREEN } else { Color32::from_white_alpha(60) };
            ui.painter().circle_filled(c, 19.0, if active { alpha(GREEN, 0.18) } else { Color32::from_white_alpha(12) });
            ui.painter().circle_stroke(c, 19.0, Stroke::new(1.0, alpha(col, 0.6)));
            power_icon(ui.painter(), c, 8.0, if active { GREEN } else { TEXT });
            if resp.on_hover_text(if active { t("tray.stop") } else { t("tray.start") }).clicked() {
                app.engine.toggle();
            }
            let (txt, col) = state_label(app);
            ui.label(RichText::new(txt).color(col).font(bold(13.0)));
        });
    });
}

fn power_icon(p: &egui::Painter, c: Pos2, r: f32, color: Color32) {
    let pts: Vec<Pos2> = (0..=28)
        .map(|i| {
            let a = (-60.0f32 + i as f32 * (300.0 / 28.0) - 90.0).to_radians();
            c + Vec2::new(a.cos(), a.sin()) * r
        })
        .collect();
    p.add(PathShape::line(pts, Stroke::new(2.2, color)));
    p.line_segment([c - Vec2::new(0.0, r + 1.5), c - Vec2::new(0.0, r * 0.25)], Stroke::new(2.2, color));
}

// ── entry point ────────────────────────────────────────────────────────────

pub fn draw(app: &mut App, ui: &mut Ui) {
    let full = ui.max_rect();
    backdrop(app, ui, full);
    handle_capture(app, ui);
    // The animated backdrop only runs while Cadence has focus: zero cost while you play.
    let focused = ui.input(|i| i.viewport().focused.unwrap_or(true));
    if app.settings.general.animations && focused {
        ui.ctx().request_repaint_after(Duration::from_millis(50));
    }

    // Image dropped on the window → HUD image.
    let dropped = ui.input(|i| i.raw.dropped_files.first().map(|f| f.path().to_path_buf()));
    if let Some(path) = dropped {
        app.settings.hud.image = path.to_string_lossy().into_owned();
        app.mark_dirty();
    }

    let inner = full.shrink2(Vec2::new(22.0, 16.0));
    let mut ui = ui.new_child(egui::UiBuilder::new().max_rect(inner).layout(Layout::top_down(Align::Min)));
    let ui = &mut ui;
    header(app, ui);
    ui.add_space(6.0);

    let warning = if app.listener_error.is_some() {
        Some(t(if cfg!(windows) { "warn.hooks" } else { "warn.record" }))
    } else if platform::is_wayland() {
        Some(t("warn.wayland"))
    } else {
        None
    };
    if let Some(w) = warning {
        egui::Frame::new().fill(alpha(AMBER, 0.14)).stroke(Stroke::new(1.0, alpha(AMBER, 0.5))).corner_radius(CornerRadius::same(12)).inner_margin(Margin::same(10)).show(ui, |ui| {
            ui.set_width(ui.available_width());
            ui.label(RichText::new(w).color(Color32::from_rgb(253, 230, 138)));
        });
    }

    egui::ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
        ui.add_space(4.0);
        match app.page {
            Page::Dashboard => dashboard(app, ui),
            Page::Performance => performance(app, ui),
            Page::Hud => hud_page(app, ui),
            Page::Settings => settings_page(app, ui),
        }
        ui.add_space(20.0);
    });

    toast(app, ui.ctx(), full);
}

fn toast(app: &mut App, ctx: &egui::Context, full: Rect) {
    let Some((text, at)) = app.toast.clone() else { return };
    let age = at.elapsed().as_secs_f32();
    if age > 2.6 {
        app.toast = None;
        return;
    }
    let fade = ((2.6 - age) / 0.35).clamp(0.0, 1.0) * (age / 0.15).clamp(0.0, 1.0);
    let p = ctx.layer_painter(egui::LayerId::new(egui::Order::Foreground, egui::Id::NULL.with("toast")));
    let g = p.layout_no_wrap(text, bold(13.5), alpha(Color32::WHITE, fade));
    let size = g.size() + Vec2::new(32.0, 18.0);
    let rect = Rect::from_center_size(Pos2::new(full.center().x, full.max.y - 40.0 + (1.0 - fade) * 10.0), size);
    p.rect_filled(rect, CornerRadius::same(14), Color32::from_rgba_unmultiplied(28, 28, 42, (235.0 * fade) as u8));
    p.rect_stroke(rect, CornerRadius::same(14), Stroke::new(1.0, alpha(accent(app), 0.6 * fade)), StrokeKind::Inside);
    p.galley(rect.min + Vec2::new(16.0, 9.0), g, Color32::WHITE);
    ctx.request_repaint_after(Duration::from_millis(16));
}

// ── dashboard ──────────────────────────────────────────────────────────────

fn ring(app: &mut App, ui: &mut Ui) {
    let accent = accent(app);
    let size = 210.0;
    let (rect, resp) = ui.allocate_exact_size(Vec2::splat(size), Sense::click());
    let c = rect.center();
    let p = ui.painter();
    let active = app.state() == State::Clicking;
    let target = settings::effective_cps(app.settings.profile(), &app.settings.general).max(1.0);
    let live = app.live_cps();
    let frac = ui.ctx().animate_value_with_time(resp.id, (live / target).clamp(0.0, 1.0) as f32, 0.25);
    let r = size / 2.0 - 14.0;
    if active {
        let pulse = 0.5 + 0.5 * (ui.input(|i| i.time) as f32 * 3.0).sin();
        blob(p, c, r + 26.0 + 6.0 * pulse, alpha(accent, 0.22));
    }
    p.circle_filled(c, r, Color32::from_rgba_unmultiplied(255, 255, 255, if resp.hovered() { 12 } else { 7 }));
    p.circle_stroke(c, r, Stroke::new(10.0, Color32::from_white_alpha(14)));
    if frac > 0.002 {
        let n = (frac * 90.0).ceil().max(2.0) as usize;
        let pts: Vec<Pos2> = (0..=n)
            .map(|i| {
                let a = (-90.0 + i as f32 / n as f32 * frac * 360.0).to_radians();
                c + Vec2::new(a.cos(), a.sin()) * r
            })
            .collect();
        let hi = mix(accent, Color32::WHITE, 0.3);
        let color = egui::epaint::ColorMode::UV(std::sync::Arc::new(move |b: Rect, pos: Pos2| {
            let tt = ((pos.x - b.min.x) / b.width().max(1.0)).clamp(0.0, 1.0);
            mix(accent, hi, tt)
        }));
        p.add(PathShape { points: pts, closed: false, fill: Color32::TRANSPARENT, stroke: PathStroke { width: 10.0, color, kind: StrokeKind::Middle } });
    }
    let big = p.layout_no_wrap(fmt_cps(if active { live } else { target }), bold(46.0), TEXT);
    let small = p.layout_no_wrap(
        if active { t("ring.cps").to_string() } else { format!("{} · {}", t("ring.cps"), t("state.idle")) },
        regular(12.0),
        MUTED,
    );
    p.galley(c - Vec2::new(big.size().x / 2.0, big.size().y / 2.0 + 8.0), big.clone(), TEXT);
    p.galley(c + Vec2::new(-small.size().x / 2.0, big.size().y / 2.0 - 4.0), small, MUTED);
    if resp.clicked() {
        app.engine.toggle();
    }
    if active {
        ui.ctx().request_repaint_after(Duration::from_millis(33));
    }
}

fn stat(ui: &mut Ui, label: &str, value: String, color: Color32) {
    egui::Frame::new().fill(Color32::from_white_alpha(8)).corner_radius(CornerRadius::same(12)).inner_margin(Margin::symmetric(14, 10)).show(ui, |ui| {
        ui.set_min_width(150.0);
        ui.vertical(|ui| {
            ui.spacing_mut().item_spacing.y = 2.0;
            ui.label(RichText::new(label.to_uppercase()).color(MUTED).size(11.0));
            ui.label(RichText::new(value).font(bold(22.0)).color(color));
        });
    });
}

fn dashboard(app: &mut App, ui: &mut Ui) {
    let accent = accent(app);
    // hero
    ui.horizontal(|ui| {
        ui.vertical(|ui| {
            ring(app, ui);
            let hk = hotkey::label(&app.settings.profile().hotkey);
            ui.add_sized([210.0, 18.0], egui::Label::new(RichText::new(tf("ring.hint", &[("key", &hk)])).color(MUTED).size(12.0)));
        });
        ui.add_space(12.0);
        ui.vertical(|ui| {
            ui.add_space(10.0);
            let s = app.snapshot;
            ui.horizontal_wrapped(|ui| {
                stat(ui, t("hero.real"), fmt_cps(app.live_cps()), TEXT);
                stat(ui, t("hero.peak"), fmt_cps(s.peak), TEXT);
            });
            ui.horizontal_wrapped(|ui| {
                stat(ui, t("hero.session"), s.session.to_string(), TEXT);
                stat(ui, t("hero.profile"), app.settings.profile().name.clone(), accent);
            });
            if app.settings.profile().compete {
                ui.label(RichText::new(format!("⚡ {}", t("dash.compete"))).color(AMBER).font(bold(12.5)));
            }
        });
    });
    ui.add_space(8.0);

    // profiles
    ui.label(RichText::new(t("dash.profiles")).font(bold(15.0)));
    let cards: Vec<(String, String, Color32, f64, String)> = app
        .settings
        .profiles
        .iter()
        .map(|p| (p.id.clone(), p.name.clone(), hex(&p.accent), p.cps, p.hotkey.clone()))
        .collect();
    let active_id = app.settings.profile().id.clone();
    ui.horizontal_wrapped(|ui| {
        for (id, name, color, cps, hk) in cards {
            let sel = id == active_id;
            let resp = egui::Frame::new()
                .fill(if sel { alpha(color, 0.18) } else { Color32::from_white_alpha(8) })
                .stroke(Stroke::new(1.0, if sel { color } else { Color32::from_white_alpha(18) }))
                .corner_radius(CornerRadius::same(14))
                .inner_margin(Margin::symmetric(14, 10))
                .show(ui, |ui| {
                    ui.set_min_width(150.0);
                    ui.vertical(|ui| {
                        ui.spacing_mut().item_spacing.y = 2.0;
                        ui.horizontal(|ui| {
                            let (r, _) = ui.allocate_exact_size(Vec2::splat(10.0), Sense::hover());
                            ui.painter().circle_filled(r.center(), 5.0, color);
                            ui.label(RichText::new(&name).font(bold(14.0)));
                        });
                        ui.label(RichText::new(format!("{} CPS · {}", fmt_cps(cps), hotkey::label(&hk))).color(MUTED).size(12.0));
                    });
                })
                .response
                .interact(Sense::click());
            if resp.clicked() {
                app.select_profile(&id, false);
            }
        }
        if ui.add(egui::Button::new(RichText::new(format!("+  {}", t("dash.new"))).size(13.0)).min_size(Vec2::new(110.0, 52.0)).corner_radius(CornerRadius::same(14))).clicked() {
            app.add_profile();
        }
    });
    ui.add_space(6.0);

    let wide = ui.available_width() > 900.0;
    if wide {
        ui.columns(2, |cols| {
            let (l, r) = cols.split_at_mut(1);
            let l = &mut l[0];
            let r = &mut r[0];
            rate_card(app, l, accent);
            l.add_space(8.0);
            humanize_card(app, l, accent);
            l.add_space(8.0);
            compete_card(app, l, accent);
            l.add_space(8.0);
            safe_card(app, l, accent);
            input_card(app, r, accent);
            r.add_space(8.0);
            activation_card(app, r, accent);
            r.add_space(8.0);
            target_card(app, r, accent);
            r.add_space(8.0);
            identity_card(app, r, accent);
        });
    } else {
        rate_card(app, ui, accent);
        compete_card(app, ui, accent);
        humanize_card(app, ui, accent);
        input_card(app, ui, accent);
        activation_card(app, ui, accent);
        target_card(app, ui, accent);
        safe_card(app, ui, accent);
        identity_card(app, ui, accent);
    }
}

fn rate_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.rate"), accent, |ui| {
        let mut changed = false;
        let max = settings::MAX_CPS;
        let p = app.settings.profile_mut();
        ui.horizontal(|ui| {
            ui.spacing_mut().slider_width = (ui.available_width() - 110.0).max(120.0);
            changed |= ui.add(egui::Slider::new(&mut p.cps, settings::MIN_CPS..=max).logarithmic(true).show_value(false)).changed();
            changed |= ui.add(egui::DragValue::new(&mut p.cps).range(settings::MIN_CPS..=max).speed(0.2).max_decimals(1).suffix(" CPS")).changed();
        });
        let ms = 1000.0 / p.cps.max(0.001);
        desc(ui, &tf("dash.interval", &[("ms", &format!("{ms:.2}"))]));
        ui.horizontal(|ui| {
            for (kind, label) in [("legit", "Legit"), ("mid", "Mid"), ("ultra", "Ultra")] {
                if chip(ui, label, p.preset == kind, accent) {
                    let pre = settings::preset(kind);
                    p.cps = pre.cps;
                    p.randomize = pre.randomize;
                    p.jitter = pre.jitter;
                    p.press_ms = pre.press_ms;
                    p.compete = pre.compete;
                    p.catch_up = pre.catch_up;
                    p.preset = kind.into();
                    changed = true;
                }
            }
        });
        if changed {
            if !p.preset.is_empty() && settings::preset(&p.preset).cps != p.cps {
                p.preset.clear();
            }
            app.profile_changed(false);
        }
        let eff = settings::effective_cps(app.settings.profile(), &app.settings.general);
        if eff + 0.01 < app.settings.profile().cps {
            ui.label(RichText::new(tf("dash.safe.capped", &[("cps", &format!("{eff:.0}"))])).color(AMBER).size(12.5));
        }
    });
}

fn humanize_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.humanize"), accent, |ui| {
        let mut changed = false;
        let p = app.settings.profile_mut();
        row(ui, t("dash.humanize"), |ui| changed |= toggle(ui, &mut p.randomize, accent));
        desc(ui, t("dash.humanize.desc"));
        ui.add_enabled_ui(p.randomize, |ui| {
            row(ui, t("dash.variation"), |ui| changed |= ui.add(egui::Slider::new(&mut p.jitter, 0.0..=40.0).suffix(" %").max_decimals(0)).changed());
        });
        row(ui, t("dash.press"), |ui| changed |= ui.add(egui::Slider::new(&mut p.press_ms, 0.0..=60.0).suffix(" ms").max_decimals(1)).changed());
        if changed {
            p.preset.clear();
            app.profile_changed(false);
        }
    });
}

fn compete_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.compete"), AMBER, |ui| {
        let mut changed = false;
        let p = app.settings.profile_mut();
        row(ui, t("dash.compete"), |ui| changed |= toggle(ui, &mut p.compete, AMBER));
        desc(ui, t("dash.compete.desc"));
        row(ui, t("dash.catchup"), |ui| changed |= toggle(ui, &mut p.catch_up, accent));
        desc(ui, t("dash.catchup.desc"));
        if changed {
            app.profile_changed(false);
        }
    });
}

fn input_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.input"), accent, |ui| {
        let mut changed = false;
        ui.label(t("dash.output"));
        ui.horizontal_wrapped(|ui| {
            let p = app.settings.profile_mut();
            for (o, key) in [(Output::Left, "out.left"), (Output::Right, "out.right"), (Output::Middle, "out.middle"), (Output::Key, "out.key")] {
                if chip(ui, t(key), p.output == o, accent) {
                    p.output = o;
                    changed = true;
                }
            }
        });
        if app.settings.profile().output == Output::Key {
            let key = app.settings.profile().key.clone();
            row(ui, t("dash.key"), |ui| hotkey_button(ui, app, Capture::OutputKey, &key));
        }
        if changed {
            app.profile_changed(false);
        }
    });
}

fn activation_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.activation"), accent, |ui| {
        let hk = app.settings.profile().hotkey.clone();
        row(ui, t("dash.hotkey"), |ui| hotkey_button(ui, app, Capture::ProfileHotkey, &hk));
        let mut changed = false;
        row(ui, t("dash.mode"), |ui| {
            let p = app.settings.profile_mut();
            if chip(ui, t("mode.hold"), p.mode == Mode::Hold, accent) {
                p.mode = Mode::Hold;
                changed = true;
            }
            if chip(ui, t("mode.toggle"), p.mode == Mode::Toggle, accent) {
                p.mode = Mode::Toggle;
                changed = true;
            }
        });
        if changed {
            app.profile_changed(false);
        }
    });
}

fn target_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.target"), accent, |ui| {
        let mut changed = false;
        let p = app.settings.profile_mut();
        row(ui, t("dash.target.only"), |ui| changed |= toggle(ui, &mut p.restrict_to_target, accent));
        desc(ui, t(if cfg!(windows) { "dash.target.desc.win" } else { "dash.target.desc" }));
        ui.add_enabled_ui(p.restrict_to_target, |ui| {
            row(ui, t("dash.target.process"), |ui| changed |= ui.add(egui::TextEdit::singleline(&mut p.target).desired_width(180.0)).changed());
        });
        if changed {
            app.profile_changed(false);
        }
    });
}

fn safe_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.safe"), accent, |ui| {
        let mut changed = false;
        let g = &mut app.settings.general;
        row(ui, t("dash.safe"), |ui| changed |= toggle(ui, &mut g.safe_limit, accent));
        desc(ui, t("dash.safe.desc"));
        ui.add_enabled_ui(g.safe_limit, |ui| {
            changed |= ui.add(egui::Slider::new(&mut g.safe_limit_cps, 10.0..=1000.0).logarithmic(true).suffix(" CPS").max_decimals(0)).changed();
        });
        if changed {
            app.general_changed();
        }
    });
}

fn identity_card(app: &mut App, ui: &mut Ui, accent: Color32) {
    card(ui, t("dash.identity"), accent, |ui| {
        let mut changed = false;
        let p = app.settings.profile_mut();
        row(ui, t("dash.name"), |ui| changed |= ui.add(egui::TextEdit::singleline(&mut p.name).desired_width(200.0)).changed());
        ui.label(t("dash.color"));
        changed |= swatches(ui, &mut p.accent, false);
        if changed {
            app.profile_changed(false);
        }
        ui.horizontal(|ui| {
            if ui.button(t("dash.duplicate")).clicked() {
                app.duplicate_profile();
            }
            let can = app.settings.profiles.len() > 1;
            if ui.add_enabled(can, egui::Button::new(RichText::new(t("dash.delete")).color(if can { RED } else { MUTED }))).clicked() {
                app.delete_profile();
            }
        });
    });
}

// ── performance ────────────────────────────────────────────────────────────

fn tile(ui: &mut Ui, label: &str, value: String, sub: Option<&str>, color: Color32) {
    tile_w(ui, 180.0, label, value, sub, color);
}

fn tile_w(ui: &mut Ui, width: f32, label: &str, value: String, sub: Option<&str>, color: Color32) {
    egui::Frame::new()
        .fill(Color32::from_rgba_unmultiplied(255, 255, 255, 9))
        .stroke(Stroke::new(1.0, Color32::from_white_alpha(18)))
        .corner_radius(CornerRadius::same(14))
        .inner_margin(Margin::symmetric(16, 12))
        .show(ui, |ui| {
            ui.set_width((width - 32.0).max(60.0));
            ui.vertical(|ui| {
                ui.spacing_mut().item_spacing.y = 2.0;
                ui.label(RichText::new(label.to_uppercase()).color(MUTED).size(11.0));
                ui.label(RichText::new(value).font(bold(24.0)).color(color));
                if let Some(s) = sub {
                    ui.label(RichText::new(s).color(MUTED).size(11.0));
                }
            });
        });
}

/// Lays tiles out in rows that always fit the available width.
fn tiles(ui: &mut Ui, min_w: f32, items: Vec<(&str, String, Color32)>) {
    let gap = 8.0;
    let avail = ui.available_width();
    let per_row = (((avail + gap) / (min_w + gap)).floor() as usize).clamp(1, items.len().max(1));
    let w = (avail - gap * (per_row as f32 - 1.0)) / per_row as f32;
    for chunk in items.chunks(per_row) {
        ui.horizontal(|ui| {
            ui.spacing_mut().item_spacing.x = gap;
            for (label, value, color) in chunk {
                tile_w(ui, w, label, value.clone(), None, *color);
            }
        });
    }
}

fn sparkline(ui: &mut Ui, data: &[f32], accent: Color32) {
    let (rect, _) = ui.allocate_exact_size(Vec2::new(ui.available_width(), 140.0), Sense::hover());
    let p = ui.painter();
    p.rect_filled(rect, CornerRadius::same(12), Color32::from_white_alpha(6));
    let max = data.iter().cloned().fold(10.0f32, f32::max) * 1.15;
    for i in 1..4 {
        let y = rect.max.y - rect.height() * i as f32 / 4.0;
        p.line_segment([Pos2::new(rect.min.x + 8.0, y), Pos2::new(rect.max.x - 8.0, y)], Stroke::new(1.0, Color32::from_white_alpha(10)));
    }
    if data.len() < 2 {
        return;
    }
    let inner = rect.shrink2(Vec2::new(8.0, 10.0));
    let pts: Vec<Pos2> = data
        .iter()
        .enumerate()
        .map(|(i, v)| Pos2::new(inner.min.x + inner.width() * i as f32 / (data.len() - 1) as f32, inner.max.y - inner.height() * (v / max)))
        .collect();
    let mut m = Mesh::default();
    for (i, pt) in pts.iter().enumerate() {
        m.colored_vertex(*pt, alpha(accent, 0.30));
        m.colored_vertex(Pos2::new(pt.x, inner.max.y), alpha(accent, 0.0));
        if i > 0 {
            let b = (i as u32) * 2;
            m.add_triangle(b - 2, b - 1, b);
            m.add_triangle(b - 1, b, b + 1);
        }
    }
    p.add(Shape::mesh(m));
    p.add(PathShape::line(pts, Stroke::new(2.0, accent)));
    let g = p.layout_no_wrap(format!("{:.0}", max / 1.15), regular(11.0), MUTED);
    p.galley(rect.min + Vec2::new(10.0, 6.0), g, MUTED);
}

fn performance(app: &mut App, ui: &mut Ui) {
    let accent = accent(app);
    let s = app.snapshot;
    let counting = app.shared.counted.load(std::sync::atomic::Ordering::Relaxed) != 0 && app.listener_error.is_none();
    tiles(ui, 170.0, vec![
        (t("perf.live"), fmt_cps(app.live_cps()), TEXT),
        (t("perf.interval"), if s.interval_ms > 0.0 { format!("{:.2} ms", s.interval_ms) } else { "—".into() }, TEXT),
        (t("perf.jitter"), if s.interval_ms > 0.0 { format!("±{:.3} ms", s.jitter_ms) } else { "—".into() }, TEXT),
        (t("perf.peak"), fmt_cps(s.peak), TEXT),
        (t("perf.session"), s.session.to_string(), TEXT),
        (t("perf.uptime"), format!("{:.0} s", app.stats.uptime_s()), TEXT),
    ]);
    ui.add_space(4.0);
    card(ui, t("perf.delivered"), GREEN, |ui| {
        desc(ui, t("perf.delivered.desc"));
        if counting {
            let lost = s.session.saturating_sub(s.delivered_total).saturating_sub(if app.engine.active() { 2 } else { 0 });
            tiles(ui, 170.0, vec![
                (t("perf.delivered"), fmt_cps(if app.engine.active() { s.delivered_cps } else { 0.0 }), GREEN),
                (t("perf.session"), s.delivered_total.to_string(), TEXT),
                (t("perf.lost"), lost.to_string(), if lost == 0 { GREEN } else { RED }),
            ]);
        } else {
            tile(ui, t("perf.delivered"), "—".into(), None, MUTED);
        }
    });
    ui.add_space(4.0);
    card(ui, t("perf.history"), accent, |ui| {
        let data: Vec<f32> = app.history.iter().cloned().collect();
        sparkline(ui, &data, accent);
        if ui.button(t("perf.reset")).clicked() {
            app.reset_stats();
        }
    });
    ui.add_space(4.0);
    tiles(ui, 170.0, vec![
        (t("perf.cpu"), format!("{:.2} %", app.cpu_percent), TEXT),
        (t("perf.ram"), format!("{:.1} MB", app.rss as f64 / 1048576.0), TEXT),
        (t("perf.threads"), app.threads.to_string(), TEXT),
    ]);
    ui.add_space(4.0);
    card(ui, t("perf.fps"), accent, |ui| {
        desc(ui, t(if cfg!(windows) { "perf.fps.desc.win" } else { "perf.fps.desc.linux" }));
        match app.fps.as_ref().map(|f| f.state()) {
            Some(FpsState::Running) => {
                let v = app.fps.as_ref().and_then(|f| f.foreground_fps());
                ui.label(RichText::new(v.map(|f| format!("{f:.0} FPS")).unwrap_or_else(|| "—".into())).font(bold(26.0)));
            }
            Some(FpsState::NeedsAdmin) => {
                if primary(ui, t("perf.admin"), accent) && platform::restart_as_admin() {
                    let ctx = ui.ctx().clone();
                    app.quit(&ctx);
                }
            }
            _ => {
                ui.label(RichText::new("—").font(bold(26.0)).color(MUTED));
            }
        }
    });
}

// ── HUD page ───────────────────────────────────────────────────────────────

fn hud_page(app: &mut App, ui: &mut Ui) {
    let accent = accent(app);
    card(ui, t("hud.preview"), accent, |ui| {
        let mut on = app.settings.hud.enabled;
        row(ui, t("hud.enabled"), |ui| {
            if toggle(ui, &mut on, accent) {
                app.toggle_hud();
            }
        });
        app.hud_image.sync(ui.ctx(), &app.settings.hud.image.clone());
        let m = hud::model(app);
        let img = app.hud_image.current();
        let h = app.settings.hud.clone();
        let size = hud::paint(ui.painter(), Pos2::ZERO, &h, &m, img, 0.0, false, false);
        let (rect, _) = ui.allocate_exact_size(Vec2::new(ui.available_width(), size.y + 40.0), Sense::hover());
        // checkered "game" background
        let p = ui.painter_at(rect);
        p.rect_filled(rect, CornerRadius::same(12), Color32::from_rgb(34, 40, 58));
        let cell = 18.0;
        let mut y = rect.min.y;
        let mut j = 0;
        while y < rect.max.y {
            let mut x = rect.min.x + if j % 2 == 0 { 0.0 } else { cell };
            while x < rect.max.x {
                p.rect_filled(Rect::from_min_size(Pos2::new(x, y), Vec2::splat(cell)).intersect(rect), CornerRadius::ZERO, Color32::from_rgb(40, 47, 68));
                x += cell * 2.0;
            }
            y += cell;
            j += 1;
        }
        let time = ui.input(|i| i.time) as f32;
        hud::paint(&p, Pos2::new(rect.center().x - size.x / 2.0, rect.center().y - size.y / 2.0), &h, &m, img, time, false, true);
        ui.ctx().request_repaint_after(Duration::from_millis(50));
    });
    ui.add_space(4.0);

    let mut changed = false;
    card(ui, t("hud.appearance"), accent, |ui| {
        let h = &mut app.settings.hud;
        ui.label(t("hud.theme"));
        ui.horizontal_wrapped(|ui| {
            for th in ["glass", "solid", "minimal", "neon"] {
                if chip(ui, t(&format!("theme.{th}")), h.theme == th, accent) {
                    h.theme = th.into();
                    changed = true;
                }
            }
        });
        ui.label(t("hud.border"));
        ui.horizontal_wrapped(|ui| {
            for b in ["none", "subtle", "accent", "glow", "animated"] {
                if chip(ui, t(&format!("border.{b}")), h.border == b, accent) {
                    h.border = b.into();
                    changed = true;
                }
            }
        });
        ui.label(t("hud.accent"));
        changed |= swatches(ui, &mut h.accent, true);
        row(ui, t("hud.opacity"), |ui| changed |= ui.add(egui::Slider::new(&mut h.opacity, 0.15..=1.0).custom_formatter(|v, _| format!("{:.0} %", v * 100.0))).changed());
        row(ui, t("hud.scale"), |ui| changed |= ui.add(egui::Slider::new(&mut h.scale, 0.6..=2.5).custom_formatter(|v, _| format!("{:.0} %", v * 100.0))).changed());
        row(ui, t("hud.radius"), |ui| changed |= ui.add(egui::Slider::new(&mut h.radius, 0.0..=30.0).max_decimals(0)).changed());
    });
    ui.add_space(4.0);
    card(ui, t("hud.rows"), accent, |ui| {
        let h = &mut app.settings.hud;
        for (key, v) in [
            ("hud.row.state", &mut h.show_state),
            ("hud.row.cps", &mut h.show_cps),
            ("hud.row.profile", &mut h.show_profile),
            ("hud.row.clicks", &mut h.show_clicks),
            ("hud.row.cpu", &mut h.show_cpu),
            ("hud.row.fps", &mut h.show_fps),
        ] {
            row(ui, t(key), |ui| changed |= toggle(ui, v, accent));
        }
    });
    ui.add_space(4.0);
    card(ui, t("hud.image"), accent, |ui| {
        let h = &mut app.settings.hud;
        desc(ui, if i18n::is_french() { "Glisse une image (PNG, JPG, GIF animé) sur la fenêtre, ou colle son chemin." } else { "Drop an image (PNG, JPG, animated GIF) on the window, or paste its path." });
        ui.horizontal(|ui| {
            changed |= ui.add(egui::TextEdit::singleline(&mut h.image).hint_text(t("hud.image.none")).desired_width(ui.available_width() - 110.0)).changed();
            if ui.button(t("hud.image.clear")).clicked() {
                h.image.clear();
                changed = true;
            }
        });
    });
    if changed {
        app.mark_dirty();
    }
    ui.add_space(4.0);
    card(ui, t("hud.position"), accent, |ui| {
        let key = hotkey::label(&app.settings.general.hud_edit_hotkey);
        desc(ui, &tf("hud.edit.desc", &[("key", &key)]));
        ui.horizontal(|ui| {
            if primary(ui, t(if app.hud_editing { "hud.edit.done" } else { "hud.edit" }), accent) {
                app.toggle_hud_edit();
            }
            if ui.button(t("hud.reset_pos")).clicked() {
                app.reset_hud_position();
            }
        });
    });
}

// ── settings page ──────────────────────────────────────────────────────────

fn settings_page(app: &mut App, ui: &mut Ui) {
    let accent = accent(app);
    card(ui, t("set.general"), accent, |ui| {
        let mut changed = false;
        row(ui, t("set.language"), |ui| {
            let g = &mut app.settings.general;
            for (code, key) in [("fr", "lang.fr"), ("en", "lang.en"), ("auto", "lang.auto")] {
                if chip(ui, t(key), g.language == code, accent) {
                    g.language = code.into();
                    changed = true;
                }
            }
        });
        let mut auto = app.settings.general.autostart;
        row(ui, t("set.autostart"), |ui| {
            if toggle(ui, &mut auto, accent) {
                app.set_autostart(auto);
            }
        });
        let tray = app.tray.is_some();
        let g = &mut app.settings.general;
        ui.add_enabled_ui(tray, |ui| {
            row(ui, t("set.start_tray"), |ui| changed |= toggle(ui, &mut g.start_in_tray, accent));
            row(ui, t("set.close_tray"), |ui| changed |= toggle(ui, &mut g.close_to_tray, accent));
        });
        row(ui, t("set.animations"), |ui| changed |= toggle(ui, &mut g.animations, accent));
        row(ui, t("set.priority"), |ui| changed |= toggle(ui, &mut g.high_priority, accent));
        if changed {
            app.general_changed();
        }
    });
    ui.add_space(4.0);
    card(ui, t("set.shortcuts"), accent, |ui| {
        desc(ui, t("set.shortcuts.desc"));
        let g = app.settings.general.clone();
        row(ui, t("set.emergency"), |ui| hotkey_button(ui, app, Capture::Emergency, &g.emergency_hotkey));
        row(ui, t("set.hud_toggle"), |ui| hotkey_button(ui, app, Capture::HudToggle, &g.hud_toggle_hotkey));
        row(ui, t("set.hud_edit"), |ui| hotkey_button(ui, app, Capture::HudEdit, &g.hud_edit_hotkey));
    });
    ui.add_space(4.0);
    card(ui, t("set.data"), accent, |ui| {
        ui.horizontal(|ui| {
            if ui.button(t("set.open_folder")).clicked() {
                platform::open_folder(&settings::config_dir());
            }
            let confirm_id = egui::Id::NULL.with("reset-confirm");
            let armed: Option<f64> = ui.ctx().data(|d| d.get_temp(confirm_id));
            let now = ui.input(|i| i.time);
            let armed = armed.is_some_and(|t0| now - t0 < 4.0);
            let label = if armed { t("set.reset.confirm") } else { t("set.reset") };
            if ui.add(egui::Button::new(RichText::new(label).color(RED))).clicked() {
                if armed {
                    ui.ctx().data_mut(|d| d.remove::<f64>(confirm_id));
                    app.reset_settings();
                } else {
                    ui.ctx().data_mut(|d| d.insert_temp(confirm_id, now));
                }
            }
        });
    });
    ui.add_space(4.0);
    card(ui, t("set.about"), accent, |ui| {
        let shortcuts = if app.listener_error.is_none() { t("about.ok") } else { t("about.unavailable") };
        egui::Grid::new("about").num_columns(2).spacing([24.0, 6.0]).show(ui, |ui| {
            for (k, v) in [
                (t("about.version"), env!("CARGO_PKG_VERSION").to_string()),
                (t("about.engine"), t("about.engine.value").to_string()),
                (t("about.timer"), platform::timer_description().to_string()),
                (t("about.session"), platform::display_info()),
                (t("about.shortcuts"), shortcuts.to_string()),
            ] {
                ui.label(RichText::new(k).color(MUTED));
                ui.label(v);
                ui.end_row();
            }
        });
        ui.add_space(4.0);
        let fair = if cfg!(windows) {
            if i18n::is_french() {
                "Cadence n'envoie que des entrées Windows standard (SendInput), exactement comme une vraie souris ou un vrai clavier. Il ne lit ni ne modifie jamais la mémoire du jeu, n'injecte aucun code et ne touche pas à l'anti-cheat. Respecte les règles des jeux auxquels tu joues."
            } else {
                "Cadence only emits standard Windows input (SendInput), exactly like a physical mouse or keyboard. It never reads or modifies game memory, injects code, or touches anti-cheat. Follow the rules of the games you play."
            }
        } else {
            t("about.fair")
        };
        desc(ui, fair);
    });
}
