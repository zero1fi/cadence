#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
#![allow(dead_code)]
//! Cadence — precision auto clicker with an in-game HUD. Windows and Linux (X11).

mod app;
mod engine;
mod fps;
mod hotkey;
mod hud;
mod i18n;
mod platform;
mod settings;
mod stats;
mod tray;
mod ui;

fn parse_args() -> app::Args {
    let mut args = app::Args { tray: false, wait_for: None };
    let mut it = std::env::args().skip(1);
    while let Some(a) = it.next() {
        match a.as_str() {
            "--tray" | "--minimized" => args.tray = true,
            "--wait-for" => args.wait_for = it.next().and_then(|v| v.parse().ok()),
            "--version" | "-V" => {
                println!("cadence {}", env!("CARGO_PKG_VERSION"));
                std::process::exit(0);
            }
            _ => {}
        }
    }
    args
}

fn main() -> eframe::Result<()> {
    let args = parse_args();
    i18n::apply("auto");

    #[cfg(target_os = "linux")]
    if !platform::x11_available() {
        eprintln!("{}\n{}", i18n::t("err.title"), i18n::t("err.body"));
        std::process::exit(2);
    }

    if !platform::single_instance(args.wait_for) {
        // Another Cadence is running: it was asked to show its window.
        return Ok(());
    }

    let icon = image::load_from_memory(include_bytes!("../assets/cadence-256.png")).ok().map(|i| {
        let i = i.to_rgba8();
        let (w, h) = i.dimensions();
        std::sync::Arc::new(egui::IconData { rgba: i.into_raw(), width: w, height: h })
    });
    let mut viewport = egui::ViewportBuilder::default()
        .with_title("Cadence")
        .with_app_id("cadence")
        .with_inner_size([1120.0, 800.0])
        .with_min_inner_size([760.0, 560.0]);
    if let Some(icon) = icon {
        viewport = viewport.with_icon(icon);
    }
    let options = eframe::NativeOptions { viewport, ..Default::default() };
    eframe::run_native("Cadence", options, Box::new(move |cc| Ok(Box::new(app::App::new(cc, args)))))
}
