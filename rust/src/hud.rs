//! In-game HUD: a transparent, always-on-top, click-through window (an egui viewport).
//! The same painter draws the live HUD and the preview in the HUD page.

use crate::app::App;
use crate::engine::State;
use crate::i18n::t;
use crate::settings::Hud;
use crate::ui::{bold, hex, mix, regular};
use egui::epaint::{ColorMode, PathShape, PathStroke, Shadow};
use egui::{Color32, Context, CornerRadius, Painter, Pos2, Rect, Stroke, StrokeKind, TextureHandle, Vec2, ViewportBuilder, ViewportId};
use std::sync::Arc;
use std::time::Instant;

pub struct HudModel {
    pub state: State,
    pub cps: f64,
    pub profile: String,
    pub accent: Color32,
    pub clicks: usize,
    pub cpu: f64,
    pub fps: Option<f64>,
}

/// User image (PNG/JPG/GIF, animated GIFs play), uploaded once as textures.
#[derive(Default)]
pub struct HudImage {
    path: String,
    frames: Vec<(TextureHandle, f32)>, // texture, delay in seconds
    total: f32,
    size: Vec2,
    started: Option<Instant>,
}

impl HudImage {
    pub fn sync(&mut self, ctx: &Context, path: &str) {
        if self.path == path {
            return;
        }
        self.path = path.to_string();
        self.frames.clear();
        self.total = 0.0;
        self.started = Some(Instant::now());
        if path.is_empty() {
            return;
        }
        for (i, (img, delay)) in decode(path).into_iter().enumerate() {
            let size = [img.width() as usize, img.height() as usize];
            self.size = Vec2::new(size[0] as f32, size[1] as f32);
            let color = egui::ColorImage::from_rgba_unmultiplied(size, img.as_raw());
            let tex = ctx.load_texture(format!("hud-img-{i}"), color, egui::TextureOptions::LINEAR);
            self.total += delay;
            self.frames.push((tex, delay));
        }
    }

    pub fn animated(&self) -> bool {
        self.frames.len() > 1
    }

    pub fn current(&self) -> Option<(egui::TextureId, Vec2)> {
        if self.frames.is_empty() {
            return None;
        }
        let mut t = if self.total > 0.0 {
            self.started.map(|s| s.elapsed().as_secs_f32()).unwrap_or(0.0) % self.total
        } else {
            0.0
        };
        for (tex, d) in &self.frames {
            if t < *d {
                return Some((tex.id(), self.size));
            }
            t -= d;
        }
        Some((self.frames[0].0.id(), self.size))
    }
}

fn decode(path: &str) -> Vec<(image::RgbaImage, f32)> {
    use image::AnimationDecoder;
    let max = 160u32; // the HUD never shows images larger than this; keeps GPU memory tiny
    let shrink = |img: image::RgbaImage| -> image::RgbaImage {
        if img.height() > max || img.width() > max * 2 {
            let s = (max as f32 / img.height() as f32).min((max * 2) as f32 / img.width() as f32);
            image::imageops::resize(&img, (img.width() as f32 * s).max(1.0) as u32, (img.height() as f32 * s).max(1.0) as u32, image::imageops::FilterType::Triangle)
        } else {
            img
        }
    };
    if path.to_lowercase().ends_with(".gif") {
        if let Ok(f) = std::fs::File::open(path) {
            if let Ok(dec) = image::codecs::gif::GifDecoder::new(std::io::BufReader::new(f)) {
                let frames: Vec<_> = dec
                    .into_frames()
                    .take(300)
                    .filter_map(Result::ok)
                    .map(|fr| {
                        let (n, d) = fr.delay().numer_denom_ms();
                        let delay = (n as f32 / d.max(1) as f32 / 1000.0).max(0.02);
                        (shrink(fr.into_buffer()), delay)
                    })
                    .collect();
                if !frames.is_empty() {
                    return frames;
                }
            }
        }
    }
    image::open(path).map(|i| vec![(shrink(i.to_rgba8()), 0.0)]).unwrap_or_default()
}

pub fn margin(h: &Hud) -> f32 {
    (if h.border == "glow" || h.border == "animated" || h.theme == "neon" { 16.0 } else { 4.0 }) * h.scale
}

fn rounded_points(r: Rect, radius: f32) -> Vec<Pos2> {
    let radius = radius.min(r.width() / 2.0).min(r.height() / 2.0).max(0.0);
    let mut pts = Vec::new();
    let corners = [
        (Pos2::new(r.max.x - radius, r.min.y + radius), -90.0f32),
        (Pos2::new(r.max.x - radius, r.max.y - radius), 0.0),
        (Pos2::new(r.min.x + radius, r.max.y - radius), 90.0),
        (Pos2::new(r.min.x + radius, r.min.y + radius), 180.0),
    ];
    for (c, start) in corners {
        for i in 0..=8 {
            let a = (start + i as f32 * 90.0 / 8.0).to_radians();
            pts.push(c + Vec2::new(a.cos(), a.sin()) * radius);
        }
    }
    pts
}

pub fn hue_shift(c: Color32, turns: f32) -> Color32 {
    let hsva = egui::ecolor::Hsva::from(c);
    let h = (hsva.h + turns).rem_euclid(1.0);
    Color32::from(egui::ecolor::Hsva::new(h, hsva.s.max(0.65), hsva.v.max(0.8), 1.0))
}

/// Draws the HUD with its top-left corner at `origin`; returns its full size (glow margin included).
/// With `draw == false` only measures.
pub fn paint(p: &Painter, origin: Pos2, h: &Hud, m: &HudModel, img: Option<(egui::TextureId, Vec2)>, time: f32, editing: bool, draw: bool) -> Vec2 {
    let s = h.scale;
    let mg = margin(h);
    let pad = 12.0 * s;
    let accent = if h.accent == "profile" { m.accent } else { hex(&h.accent) };
    let active = m.state == State::Clicking;
    let paused = matches!(m.state, State::PausedSelf | State::PausedTarget);
    let white = Color32::WHITE;
    let muted = Color32::from_white_alpha(128);

    let title = h.show_state.then(|| {
        let txt = if active { t("hud.on") } else if paused { t("hud.paused") } else { t("hud.off") };
        p.layout_no_wrap(txt.to_string(), bold(13.0 * s), white)
    });
    let prof = (h.show_profile && !m.profile.is_empty())
        .then(|| p.layout_no_wrap(m.profile.clone(), regular(11.0 * s), mix(accent, white, 0.35)));
    let mut rows = Vec::new();
    if h.show_cps {
        rows.push((t("hudrow.cps"), if m.cps >= 10.0 { format!("{:.0}", m.cps) } else { format!("{:.1}", m.cps) }));
    }
    if h.show_clicks {
        rows.push((t("hudrow.clicks"), m.clicks.to_string()));
    }
    if h.show_cpu {
        rows.push((t("hudrow.cpu"), format!("{:.1} %", m.cpu)));
    }
    if h.show_fps {
        rows.push((t("hudrow.fps"), m.fps.map(|f| format!("{f:.0}")).unwrap_or_else(|| "—".into())));
    }
    let rows: Vec<_> = rows
        .into_iter()
        .map(|(k, v)| (p.layout_no_wrap(k.to_uppercase(), regular(9.5 * s), muted), p.layout_no_wrap(v, bold(15.0 * s), white)))
        .collect();

    let header_h = title.as_ref().map_or(0.0, |g| g.size().y).max(prof.as_ref().map_or(0.0, |g| g.size().y));
    let header_w = title.as_ref().map_or(0.0, |g| 14.0 * s + g.size().x) + prof.as_ref().map_or(0.0, |g| 10.0 * s + g.size().x);
    let col_w: Vec<f32> = rows.iter().map(|(k, v)| k.size().x.max(v.size().x)).collect();
    let rows_w = col_w.iter().sum::<f32>() + 16.0 * s * (rows.len().max(1) - 1) as f32;
    let rows_h = rows.iter().map(|(k, v)| k.size().y + v.size().y).fold(0.0, f32::max);
    let content_w = header_w.max(rows_w).max(60.0 * s);
    let content_h = header_h + if header_h > 0.0 && rows_h > 0.0 { 8.0 * s } else { 0.0 } + rows_h;
    let img_h = content_h.max(18.0 * s);
    let img_w = img.map_or(0.0, |(_, sz)| sz.x * img_h / sz.y.max(1.0) + 10.0 * s);
    let card = Vec2::new(pad * 2.0 + img_w + content_w, pad * 2.0 + content_h.max(18.0 * s));
    let total = card + Vec2::splat(mg * 2.0);
    if !draw {
        return total;
    }

    let op = h.opacity.clamp(0.15, 1.0);
    let alpha = |a: f32| (a * op * 255.0).round().clamp(0.0, 255.0) as u8;
    let r = CornerRadius::same((h.radius * s).round().clamp(0.0, 120.0) as u8);
    let rect = Rect::from_min_size(origin + Vec2::splat(mg), card);

    if h.border == "glow" || h.border == "animated" || h.theme == "neon" {
        let glow_color = if h.border == "animated" { hue_shift(accent, time * 0.08) } else { accent };
        let shadow = Shadow { offset: [0, 0], blur: (18.0 * s).min(255.0) as u8, spread: (2.0 * s) as u8, color: glow_color.gamma_multiply(if active { 0.55 } else { 0.38 } * op) };
        p.add(shadow.as_shape(rect, r));
    }

    match h.theme.as_str() {
        "solid" => {
            p.rect_filled(rect, r, Color32::from_rgba_unmultiplied(19, 20, 28, alpha(1.0)));
        }
        "neon" => {
            p.rect_filled(rect, r, Color32::from_rgba_unmultiplied(8, 8, 15, alpha(0.86)));
        }
        "minimal" => {
            p.rect_filled(rect, r, Color32::from_rgba_unmultiplied(0, 0, 0, alpha(0.2)));
        }
        _ => {
            let base = mix(Color32::from_rgb(22, 22, 34), accent, 0.10);
            p.rect_filled(rect, r, Color32::from_rgba_unmultiplied(base.r(), base.g(), base.b(), alpha(0.80)));
            // soft top highlight, built from a few stacked translucent layers
            for i in 0..5 {
                let hh = rect.height() * (0.5 - i as f32 * 0.08);
                let layer = Rect::from_min_size(rect.min, Vec2::new(rect.width(), hh));
                p.rect_filled(layer, r, Color32::from_white_alpha(alpha(0.018)));
            }
        }
    }

    let border = if h.theme == "neon" && (h.border == "none" || h.border == "subtle") { "accent" } else { h.border.as_str() };
    if editing {
        let dash = egui::Shape::dashed_line(&rounded_points(rect, r.nw as f32), Stroke::new(1.5, white), 6.0 * s, 4.0 * s);
        p.extend(dash);
    } else if h.theme != "minimal" {
        match border {
            "subtle" => {
                p.rect_stroke(rect, r, Stroke::new(1.0, Color32::from_white_alpha(alpha(0.14))), StrokeKind::Inside);
            }
            "accent" | "glow" => {
                p.rect_stroke(rect, r, Stroke::new((1.4 * s).max(1.0), accent.gamma_multiply(0.9)), StrokeKind::Inside);
            }
            "animated" => {
                let base = accent;
                let ang = time * 1.6;
                let center = rect.center();
                let color = ColorMode::UV(Arc::new(move |_bounds: Rect, pos: Pos2| {
                    let d = pos - center;
                    let a = d.y.atan2(d.x) / std::f32::consts::TAU + ang / std::f32::consts::TAU;
                    hue_shift(base, (a.rem_euclid(1.0) * 0.45) - 0.2)
                }));
                let pts = rounded_points(rect.shrink(1.0), r.nw as f32);
                p.add(PathShape { points: pts, closed: true, fill: Color32::TRANSPARENT, stroke: PathStroke { width: (2.0 * s).max(1.5), color, kind: StrokeKind::Middle } });
            }
            _ => {}
        }
    }

    let mut x = rect.min.x + pad;
    if let Some((tex, sz)) = img {
        let w = sz.x * img_h / sz.y.max(1.0);
        let ir = Rect::from_min_size(Pos2::new(x, rect.min.y + pad), Vec2::new(w, img_h));
        p.add(egui::epaint::RectShape::filled(ir, CornerRadius::same((6.0 * s) as u8), Color32::WHITE).with_texture(tex, Rect::from_min_max(Pos2::ZERO, Pos2::new(1.0, 1.0))));
        x += img_w;
    }
    let shadow_text = h.theme == "minimal";
    let text = |g: &Arc<egui::Galley>, pos: Pos2| {
        if shadow_text {
            p.galley(pos + Vec2::splat(1.0), g.clone(), Color32::BLACK);
            p.galley_with_override_text_color(pos + Vec2::splat(1.0), g.clone(), Color32::from_black_alpha(190));
        }
        p.galley(pos, g.clone(), white);
    };
    let mut y = rect.min.y + pad;
    if header_h > 0.0 {
        let mut hx = x;
        if let Some(g) = &title {
            let dot = if active { Color32::from_rgb(52, 211, 153) } else if paused { Color32::from_rgb(245, 158, 11) } else { Color32::from_rgb(140, 145, 165) };
            let c = Pos2::new(hx + 4.0 * s, y + header_h / 2.0);
            if active {
                let pulse = 0.5 + 0.5 * (time * 6.0).sin();
                p.circle_filled(c, (5.0 + 3.0 * pulse) * s, dot.gamma_multiply(0.25 * (1.0 - pulse)));
            }
            p.circle_filled(c, 4.0 * s, dot);
            text(g, Pos2::new(hx + 14.0 * s, y + (header_h - g.size().y) / 2.0));
            hx += 14.0 * s + g.size().x + 10.0 * s;
        }
        if let Some(g) = &prof {
            text(g, Pos2::new(hx, y + (header_h - g.size().y) / 2.0));
        }
        y += header_h + if rows.is_empty() { 0.0 } else { 8.0 * s };
    }
    let mut cx = x;
    for ((k, v), w) in rows.iter().zip(col_w) {
        text(k, Pos2::new(cx, y));
        text(v, Pos2::new(cx, y + k.size().y));
        cx += w + 16.0 * s;
    }
    total
}

pub fn model(app: &App) -> HudModel {
    let p = app.settings.profile();
    HudModel {
        state: app.state(),
        cps: app.live_cps(),
        profile: p.name.clone(),
        accent: hex(&p.accent),
        clicks: app.snapshot.session,
        cpu: app.cpu_percent,
        fps: app.fps.as_ref().and_then(|f| f.foreground_fps()),
    }
}

/// Shows (or keeps alive) the HUD window. Called every frame of the main viewport.
pub fn show_viewport(app: &mut App, ctx: &Context) {
    if !app.settings.hud.enabled {
        return;
    }
    app.hud_image.sync(ctx, &app.settings.hud.image.clone());
    let h = app.settings.hud.clone();
    let m = model(app);
    let img = app.hud_image.current();
    let size = paint(&ctx.layer_painter(egui::LayerId::background()), Pos2::ZERO, &h, &m, img, 0.0, false, false);
    let monitor = ctx.input(|i| i.viewport().monitor_size).unwrap_or(Vec2::new(1920.0, 1080.0));
    let pos = if h.x < 0.0 || h.y < 0.0 { Pos2::new(24.0, 24.0) } else { Pos2::new(h.x.min(monitor.x - 20.0).max(-size.x + 20.0), h.y.min(monitor.y - 20.0).max(0.0)) };
    let editing = app.hud_editing;

    let mut builder = ViewportBuilder::default()
        .with_title("Cadence HUD")
        .with_decorations(false)
        .with_transparent(true)
        .with_always_on_top()
        .with_taskbar(false)
        .with_resizable(false)
        .with_active(false)
        .with_mouse_passthrough(!editing)
        .with_inner_size(size)
        .with_position(pos);
    if cfg!(target_os = "linux") {
        // Override-redirect: above fullscreen games, never focused, never in the task list.
        builder = builder.with_override_redirect(true);
    }

    let animate = editing || h.border == "animated" || (m.state == State::Clicking && h.show_state) || app.hud_image.animated();
    let mut moved: Option<Pos2> = None;
    let mut scaled = 0.0f32;
    let drag_anchor = &mut app.hud_drag;
    ctx.show_viewport_immediate(ViewportId::from_hash_of("cadence-hud"), builder, |ui, _class| {
        let ctx = ui.ctx().clone();
        let painter = ctx.layer_painter(egui::LayerId::background());
        let time = ctx.input(|i| i.time) as f32;
        paint(&painter, Pos2::ZERO, &h, &m, img, time, editing, true);
        if editing {
            let (outer, pointer, down, scroll) = ctx.input(|i| {
                (i.viewport().outer_rect, i.pointer.latest_pos(), i.pointer.primary_down(), i.smooth_scroll_delta.y)
            });
            if let (Some(outer), Some(local)) = (outer, pointer) {
                let global = outer.min + local.to_vec2();
                if down {
                    let anchor = *drag_anchor.get_or_insert(Pos2::new(global.x - outer.min.x, global.y - outer.min.y));
                    let target = Pos2::new(global.x - anchor.x, global.y - anchor.y);
                    if (target - outer.min).length() > 0.5 {
                        moved = Some(target);
                    }
                } else {
                    *drag_anchor = None;
                }
            }
            if scroll.abs() > 0.5 {
                scaled = if scroll > 0.0 { 0.05 } else { -0.05 };
            }
        }
        if animate {
            ctx.request_repaint_after(std::time::Duration::from_millis(33));
        }
    });
    // Re-assert z-order twice a second (a game going fullscreen would otherwise cover the HUD).
    let now = ctx.input(|i| i.time);
    let last = ctx.data(|d| d.get_temp::<f64>(egui::Id::NULL.with("hud-raise"))).unwrap_or(-1.0);
    if now - last > 0.5 || now < last {
        ctx.data_mut(|d| d.insert_temp(egui::Id::NULL.with("hud-raise"), now));
        crate::platform::keep_on_top("Cadence HUD");
    }
    if let Some(p) = moved {
        app.settings.hud.x = p.x;
        app.settings.hud.y = p.y;
        app.mark_dirty();
    }
    if scaled != 0.0 {
        app.settings.hud.scale = (app.settings.hud.scale + scaled).clamp(0.6, 2.5);
        app.mark_dirty();
    }
}
