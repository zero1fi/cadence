//! OS layer. Each platform module provides the same items:
//! `Signal`, `Injector`, `ForegroundProbe`, `ThreadBoost`, `start_listener`, `key_code`,
//! `set_process_priority`, `process_metrics`, `set_autostart`, `open_folder`,
//! `single_instance`, `show_window`, `hide_window`, `system_fonts`, `display_info`.

use crate::hotkey::{Modifier, MouseButton};
use egui::Key;
use std::sync::Arc;

#[cfg(windows)]
mod windows;
#[cfg(windows)]
pub use self::windows::*;

#[cfg(target_os = "linux")]
mod linux;
#[cfg(target_os = "linux")]
pub use self::linux::*;

/// One physical (or, for `injected`, Cadence-generated) input event.
#[derive(Clone, Copy, Debug)]
pub enum RawEvent {
    Key { key: Option<Key>, modifier: Option<Modifier>, down: bool },
    Mouse { button: MouseButton, down: bool, injected: bool },
}

pub type Sink = Arc<dyn Fn(RawEvent) + Send + Sync>;

/// Marker Cadence attaches to its synthetic input so the listener can count delivered clicks
/// and never mistake them for the user's own shortcuts.
pub const INJECT_MARK: usize = 0x00CA_DE7C;

#[derive(Clone, Copy, Debug, Default)]
pub struct ProcessMetrics {
    pub cpu_seconds: f64,
    pub rss_bytes: u64,
    pub threads: u32,
}

/// Neutral key table: egui key ↔ Windows virtual-key code ↔ X11 keysym.
pub const KEYS: &[(Key, u32, u32)] = &[
    (Key::A, 0x41, 0x61), (Key::B, 0x42, 0x62), (Key::C, 0x43, 0x63), (Key::D, 0x44, 0x64),
    (Key::E, 0x45, 0x65), (Key::F, 0x46, 0x66), (Key::G, 0x47, 0x67), (Key::H, 0x48, 0x68),
    (Key::I, 0x49, 0x69), (Key::J, 0x4A, 0x6A), (Key::K, 0x4B, 0x6B), (Key::L, 0x4C, 0x6C),
    (Key::M, 0x4D, 0x6D), (Key::N, 0x4E, 0x6E), (Key::O, 0x4F, 0x6F), (Key::P, 0x50, 0x70),
    (Key::Q, 0x51, 0x71), (Key::R, 0x52, 0x72), (Key::S, 0x53, 0x73), (Key::T, 0x54, 0x74),
    (Key::U, 0x55, 0x75), (Key::V, 0x56, 0x76), (Key::W, 0x57, 0x77), (Key::X, 0x58, 0x78),
    (Key::Y, 0x59, 0x79), (Key::Z, 0x5A, 0x7A),
    (Key::Num0, 0x30, 0x30), (Key::Num1, 0x31, 0x31), (Key::Num2, 0x32, 0x32), (Key::Num3, 0x33, 0x33),
    (Key::Num4, 0x34, 0x34), (Key::Num5, 0x35, 0x35), (Key::Num6, 0x36, 0x36), (Key::Num7, 0x37, 0x37),
    (Key::Num8, 0x38, 0x38), (Key::Num9, 0x39, 0x39),
    (Key::F1, 0x70, 0xFFBE), (Key::F2, 0x71, 0xFFBF), (Key::F3, 0x72, 0xFFC0), (Key::F4, 0x73, 0xFFC1),
    (Key::F5, 0x74, 0xFFC2), (Key::F6, 0x75, 0xFFC3), (Key::F7, 0x76, 0xFFC4), (Key::F8, 0x77, 0xFFC5),
    (Key::F9, 0x78, 0xFFC6), (Key::F10, 0x79, 0xFFC7), (Key::F11, 0x7A, 0xFFC8), (Key::F12, 0x7B, 0xFFC9),
    (Key::F13, 0x7C, 0xFFCA), (Key::F14, 0x7D, 0xFFCB), (Key::F15, 0x7E, 0xFFCC), (Key::F16, 0x7F, 0xFFCD),
    (Key::F17, 0x80, 0xFFCE), (Key::F18, 0x81, 0xFFCF), (Key::F19, 0x82, 0xFFD0), (Key::F20, 0x83, 0xFFD1),
    (Key::F21, 0x84, 0xFFD2), (Key::F22, 0x85, 0xFFD3), (Key::F23, 0x86, 0xFFD4), (Key::F24, 0x87, 0xFFD5),
    (Key::Space, 0x20, 0x20), (Key::Enter, 0x0D, 0xFF0D), (Key::Escape, 0x1B, 0xFF1B), (Key::Tab, 0x09, 0xFF09),
    (Key::Backspace, 0x08, 0xFF08), (Key::Insert, 0x2D, 0xFF63), (Key::Delete, 0x2E, 0xFFFF),
    (Key::Home, 0x24, 0xFF50), (Key::End, 0x23, 0xFF57), (Key::PageUp, 0x21, 0xFF55), (Key::PageDown, 0x22, 0xFF56),
    (Key::ArrowLeft, 0x25, 0xFF51), (Key::ArrowUp, 0x26, 0xFF52), (Key::ArrowRight, 0x27, 0xFF53),
    (Key::ArrowDown, 0x28, 0xFF54),
    (Key::Minus, 0xBD, 0x2D), (Key::Equals, 0xBB, 0x3D), (Key::Comma, 0xBC, 0x2C), (Key::Period, 0xBE, 0x2E),
    (Key::Semicolon, 0xBA, 0x3B), (Key::Slash, 0xBF, 0x2F), (Key::Backtick, 0xC0, 0x60),
    (Key::OpenBracket, 0xDB, 0x5B), (Key::Backslash, 0xDC, 0x5C), (Key::CloseBracket, 0xDD, 0x5D),
    (Key::Quote, 0xDE, 0x27), (Key::PrintScreen, 0x2C, 0xFF61), (Key::Pause, 0x13, 0xFF13),
    (Key::ScrollLock, 0x91, 0xFF14), (Key::CapsLock, 0x14, 0xFFE5), (Key::NumLock, 0x90, 0xFF7F),
];

pub fn key_from_vk(vk: u32) -> Option<Key> {
    KEYS.iter().find(|(_, v, _)| *v == vk).map(|(k, _, _)| *k)
}

pub fn vk_from_key(key: Key) -> Option<u32> {
    KEYS.iter().find(|(k, _, _)| *k == key).map(|(_, v, _)| *v)
}

pub fn key_from_keysym(sym: u32) -> Option<Key> {
    // Upper-case letters arrive when Shift is held.
    let sym = if (0x41..=0x5A).contains(&sym) { sym + 0x20 } else { sym };
    KEYS.iter().find(|(_, _, s)| *s == sym).map(|(k, _, _)| *k)
}

pub fn keysym_from_key(key: Key) -> Option<u32> {
    KEYS.iter().find(|(k, _, _)| *k == key).map(|(_, _, s)| *s)
}

/// Fonts used by the UI: (regular, bold), read from the system so the binary stays small.
pub fn load_fonts() -> Option<(Vec<u8>, Vec<u8>)> {
    for (regular, bold) in system_fonts() {
        if let (Ok(r), Ok(b)) = (std::fs::read(regular), std::fs::read(bold)) {
            return Some((r, b));
        }
    }
    None
}
