//! Shortcut model, shared by both platforms. Keys use egui's key names as the neutral vocabulary.

use crate::i18n::t;
use egui::Key;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum MouseButton {
    Left,
    Right,
    Middle,
    X1,
    X2,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum Trigger {
    Key(Key),
    Mouse(MouseButton),
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
pub struct Mods {
    pub ctrl: bool,
    pub shift: bool,
    pub alt: bool,
    pub sup: bool,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub struct Hotkey {
    pub trigger: Trigger,
    pub mods: Mods,
}

pub fn mouse_name(b: MouseButton) -> &'static str {
    match b {
        MouseButton::Left => "MouseLeft",
        MouseButton::Right => "MouseRight",
        MouseButton::Middle => "MouseMiddle",
        MouseButton::X1 => "Mouse4",
        MouseButton::X2 => "Mouse5",
    }
}

fn parse_trigger(s: &str) -> Option<Trigger> {
    Some(match s {
        "MouseMiddle" => Trigger::Mouse(MouseButton::Middle),
        "Mouse4" => Trigger::Mouse(MouseButton::X1),
        "Mouse5" => Trigger::Mouse(MouseButton::X2),
        _ => Trigger::Key(parse_key(s)?),
    })
}

/// Accepts egui names ("F6", "End", "O", "Space") and common lower-case variants.
pub fn parse_key(s: &str) -> Option<Key> {
    Key::from_name(s).or_else(|| {
        let mut c = s.chars();
        let first = c.next()?;
        let cap: String = first.to_uppercase().chain(c).collect();
        Key::from_name(&cap)
    })
}

impl Hotkey {
    pub fn parse(text: &str) -> Option<Hotkey> {
        let parts: Vec<&str> = text.split('+').map(str::trim).filter(|p| !p.is_empty()).collect();
        let (last, mods_part) = parts.split_last()?;
        let mut mods = Mods::default();
        for m in mods_part {
            match *m {
                "Ctrl" => mods.ctrl = true,
                "Shift" => mods.shift = true,
                "Alt" => mods.alt = true,
                "Super" => mods.sup = true,
                _ => return None,
            }
        }
        Some(Hotkey { trigger: parse_trigger(last)?, mods })
    }

    pub fn serialize(&self) -> String {
        let mut parts: Vec<&str> = Vec::new();
        if self.mods.ctrl {
            parts.push("Ctrl");
        }
        if self.mods.shift {
            parts.push("Shift");
        }
        if self.mods.alt {
            parts.push("Alt");
        }
        if self.mods.sup {
            parts.push("Super");
        }
        let last = match self.trigger {
            Trigger::Key(k) => k.name(),
            Trigger::Mouse(b) => mouse_name(b),
        };
        parts.push(last);
        parts.join("+")
    }
}

pub fn key_label(k: Key) -> String {
    match k {
        Key::Space => "Space".into(),
        Key::Enter => "Enter".into(),
        Key::Escape => "Esc".into(),
        Key::PageUp => "Page Up".into(),
        Key::PageDown => "Page Down".into(),
        other => other.symbol_or_name().to_string(),
    }
}

pub fn trigger_label(t_: Trigger) -> String {
    match t_ {
        Trigger::Key(k) => key_label(k),
        Trigger::Mouse(MouseButton::Middle) => t("key.middle").to_string(),
        Trigger::Mouse(MouseButton::X1) => "Mouse 4".into(),
        Trigger::Mouse(MouseButton::X2) => "Mouse 5".into(),
        Trigger::Mouse(MouseButton::Left) => "Mouse L".into(),
        Trigger::Mouse(MouseButton::Right) => "Mouse R".into(),
    }
}

/// Human label of a stored shortcut string ("None" when empty or invalid).
pub fn label(text: &str) -> String {
    match Hotkey::parse(text) {
        None => t("hotkey.none").to_string(),
        Some(h) => {
            let mut parts: Vec<String> = Vec::new();
            if h.mods.ctrl {
                parts.push("Ctrl".into());
            }
            if h.mods.shift {
                parts.push("Shift".into());
            }
            if h.mods.alt {
                parts.push("Alt".into());
            }
            if h.mods.sup {
                parts.push("Super".into());
            }
            parts.push(trigger_label(h.trigger));
            parts.join(" + ")
        }
    }
}

/// Matches raw input against registered shortcuts, tracking modifier state itself
/// (so it works whatever window has focus).
pub struct Matcher {
    bindings: Vec<(Hotkey, u32)>,
    mods: Mods,
    down: Vec<Trigger>,
}

pub enum MatchEvent {
    Pressed(u32),
    Released(u32),
}

impl Matcher {
    pub fn new() -> Self {
        Self { bindings: Vec::new(), mods: Mods::default(), down: Vec::new() }
    }

    pub fn set_bindings(&mut self, b: Vec<(Hotkey, u32)>) {
        self.bindings = b;
        self.down.clear();
    }

    pub fn modifier(&mut self, which: Modifier, pressed: bool) {
        match which {
            Modifier::Ctrl => self.mods.ctrl = pressed,
            Modifier::Shift => self.mods.shift = pressed,
            Modifier::Alt => self.mods.alt = pressed,
            Modifier::Super => self.mods.sup = pressed,
        }
    }

    /// Feeds one physical event; `out` receives at most one match.
    pub fn feed(&mut self, trig: Trigger, pressed: bool, suspended: bool) -> Option<MatchEvent> {
        if pressed {
            if suspended || self.down.contains(&trig) {
                return None;
            }
            let id = self.bindings.iter().find(|(h, _)| h.trigger == trig && h.mods == self.mods).map(|(_, id)| *id)?;
            self.down.push(trig);
            Some(MatchEvent::Pressed(id))
        } else {
            let pos = self.down.iter().position(|d| *d == trig)?;
            self.down.swap_remove(pos);
            self.bindings.iter().find(|(h, _)| h.trigger == trig).map(|(_, id)| MatchEvent::Released(*id))
        }
    }
}

#[derive(Clone, Copy, Debug)]
pub enum Modifier {
    Ctrl,
    Shift,
    Alt,
    Super,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parse_roundtrip() {
        let h = Hotkey::parse("Ctrl+Shift+O").unwrap();
        assert!(h.mods.ctrl && h.mods.shift && !h.mods.alt);
        assert_eq!(h.trigger, Trigger::Key(Key::O));
        assert_eq!(h.serialize(), "Ctrl+Shift+O");
        assert_eq!(Hotkey::parse("Ctrl+Shift+o").unwrap().trigger, Trigger::Key(Key::O));
        assert_eq!(Hotkey::parse("Mouse4").unwrap().trigger, Trigger::Mouse(MouseButton::X1));
        assert!(Hotkey::parse("").is_none());
        assert_eq!(Hotkey::parse("F6").unwrap().serialize(), "F6");
        assert_eq!(Hotkey::parse("End").unwrap().trigger, Trigger::Key(Key::End));
    }

    #[test]
    fn matcher_mods_and_hold() {
        let mut m = Matcher::new();
        m.set_bindings(vec![(Hotkey::parse("F6").unwrap(), 1), (Hotkey::parse("Ctrl+Shift+O").unwrap(), 2)]);
        let f6 = Trigger::Key(Key::F6);
        assert!(matches!(m.feed(f6, true, false), Some(MatchEvent::Pressed(1))));
        assert!(m.feed(f6, true, false).is_none(), "repeat ignored");
        assert!(matches!(m.feed(f6, false, false), Some(MatchEvent::Released(1))));
        let o = Trigger::Key(Key::O);
        assert!(m.feed(o, true, false).is_none());
        m.feed(o, false, false);
        m.modifier(Modifier::Ctrl, true);
        m.modifier(Modifier::Shift, true);
        assert!(matches!(m.feed(o, true, false), Some(MatchEvent::Pressed(2))));
        assert!(m.feed(f6, true, false).is_none(), "F6 with modifiers held is not F6");
        m.modifier(Modifier::Ctrl, false);
        m.modifier(Modifier::Shift, false);
        assert!(m.feed(f6, true, true).is_none(), "suspended");
    }
}
