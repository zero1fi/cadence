//! Notification-area icon: show / start-stop / HUD / quit.
//! Windows: tray-icon (Shell_NotifyIcon). Linux: StatusNotifierItem over D-Bus (ksni).

use crate::app::{Cmd, Shared};
use crate::i18n::t;
use std::sync::Arc;

fn png_rgba(bytes: &[u8]) -> Option<(Vec<u8>, u32, u32)> {
    let img = image::load_from_memory(bytes).ok()?.to_rgba8();
    let (w, h) = img.dimensions();
    Some((img.into_raw(), w, h))
}

const IDLE_PNG: &[u8] = include_bytes!("../assets/cadence-48.png");
const ACTIVE_PNG: &[u8] = include_bytes!("../assets/cadence-active-48.png");

#[cfg(windows)]
pub use win::Tray;

#[cfg(windows)]
mod win {
    use super::*;
    use tray_icon::menu::{Menu, MenuEvent, MenuItem, PredefinedMenuItem};
    use tray_icon::{Icon, MouseButton, MouseButtonState, TrayIcon, TrayIconBuilder, TrayIconEvent};

    pub struct Tray {
        icon: TrayIcon,
        show: MenuItem,
        toggle: MenuItem,
        hud: MenuItem,
        quit: MenuItem,
        idle: Icon,
        active: Icon,
    }

    fn icon(bytes: &[u8]) -> Option<Icon> {
        let (rgba, w, h) = png_rgba(bytes)?;
        Icon::from_rgba(rgba, w, h).ok()
    }

    impl Tray {
        pub fn new(shared: Arc<Shared>) -> Option<Tray> {
            let idle = icon(IDLE_PNG)?;
            let active = icon(ACTIVE_PNG)?;
            let show = MenuItem::new(t("tray.show"), true, None);
            let toggle = MenuItem::new(t("tray.start"), true, None);
            let hud = MenuItem::new(t("tray.hud"), true, None);
            let quit = MenuItem::new(t("tray.quit"), true, None);
            let menu = Menu::new();
            menu.append_items(&[&show, &toggle, &PredefinedMenuItem::separator(), &hud, &PredefinedMenuItem::separator(), &quit]).ok()?;
            let icon = TrayIconBuilder::new()
                .with_menu(Box::new(menu))
                .with_menu_on_left_click(false)
                .with_tooltip("Cadence")
                .with_icon(idle.clone())
                .build()
                .ok()?;

            let ids = (show.id().clone(), toggle.id().clone(), hud.id().clone(), quit.id().clone());
            let s = shared.clone();
            MenuEvent::set_event_handler(Some(move |e: MenuEvent| {
                if e.id == ids.0 {
                    s.push(Cmd::Show);
                } else if e.id == ids.1 {
                    s.push(Cmd::Toggle);
                } else if e.id == ids.2 {
                    s.push(Cmd::ToggleHud);
                } else if e.id == ids.3 {
                    s.push(Cmd::Quit);
                }
            }));
            TrayIconEvent::set_event_handler(Some(move |e: TrayIconEvent| {
                if let TrayIconEvent::Click { button: MouseButton::Left, button_state: MouseButtonState::Up, .. } = e {
                    shared.push(Cmd::Show);
                }
            }));
            Some(Tray { icon, show, toggle, hud, quit, idle, active })
        }

        pub fn update(&mut self, active: bool, hud: bool) {
            let _ = self.icon.set_icon(Some(if active { self.active.clone() } else { self.idle.clone() }));
            self.show.set_text(t("tray.show"));
            self.toggle.set_text(t(if active { "tray.stop" } else { "tray.start" }));
            self.hud.set_text(format!("{} {}", if hud { "✓" } else { "  " }, t("tray.hud")));
            self.quit.set_text(t("tray.quit"));
        }
    }
}

#[cfg(target_os = "linux")]
pub use lin::Tray;

#[cfg(target_os = "linux")]
mod lin {
    use super::*;
    use ksni::blocking::{Handle, TrayMethods};
    use ksni::menu::{CheckmarkItem, StandardItem};
    use ksni::MenuItem;

    struct Item {
        shared: Arc<Shared>,
        active: bool,
        hud: bool,
        idle_icon: ksni::Icon,
        active_icon: ksni::Icon,
    }

    fn argb(bytes: &[u8]) -> ksni::Icon {
        let (rgba, w, h) = png_rgba(bytes).unwrap_or((vec![0; 4], 1, 1));
        let mut data = Vec::with_capacity(rgba.len());
        for px in rgba.chunks_exact(4) {
            data.extend_from_slice(&[px[3], px[0], px[1], px[2]]);
        }
        ksni::Icon { width: w as i32, height: h as i32, data }
    }

    impl ksni::Tray for Item {
        fn id(&self) -> String {
            "cadence".into()
        }
        fn title(&self) -> String {
            "Cadence".into()
        }
        fn icon_pixmap(&self) -> Vec<ksni::Icon> {
            vec![if self.active { self.active_icon.clone() } else { self.idle_icon.clone() }]
        }
        fn activate(&mut self, _x: i32, _y: i32) {
            self.shared.push(Cmd::Show);
        }
        fn menu(&self) -> Vec<MenuItem<Self>> {
            vec![
                StandardItem { label: t("tray.show").into(), activate: Box::new(|s: &mut Self| s.shared.push(Cmd::Show)), ..Default::default() }.into(),
                StandardItem {
                    label: t(if self.active { "tray.stop" } else { "tray.start" }).into(),
                    activate: Box::new(|s: &mut Self| s.shared.push(Cmd::Toggle)),
                    ..Default::default()
                }
                .into(),
                MenuItem::Separator,
                CheckmarkItem { label: t("tray.hud").into(), checked: self.hud, activate: Box::new(|s: &mut Self| s.shared.push(Cmd::ToggleHud)), ..Default::default() }.into(),
                MenuItem::Separator,
                StandardItem { label: t("tray.quit").into(), activate: Box::new(|s: &mut Self| s.shared.push(Cmd::Quit)), ..Default::default() }.into(),
            ]
        }
    }

    pub struct Tray {
        handle: Handle<Item>,
    }

    impl Tray {
        pub fn new(shared: Arc<Shared>) -> Option<Tray> {
            let item = Item { shared, active: false, hud: true, idle_icon: argb(IDLE_PNG), active_icon: argb(ACTIVE_PNG) };
            item.spawn().ok().map(|handle| Tray { handle })
        }

        pub fn update(&mut self, active: bool, hud: bool) {
            self.handle.update(|i| {
                i.active = active;
                i.hud = hud;
            });
        }
    }
}
