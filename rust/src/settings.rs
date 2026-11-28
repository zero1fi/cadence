//! Persistent settings (JSON), profiles and the built-in presets.

use serde::{Deserialize, Serialize};
use std::path::PathBuf;

pub const MIN_CPS: f64 = 1.0;
pub const MAX_CPS: f64 = 1000.0;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Output {
    Left,
    Right,
    Middle,
    Key,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "lowercase")]
pub enum Mode {
    Toggle,
    Hold,
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct Profile {
    pub id: String,
    pub name: String,
    pub cps: f64,
    pub randomize: bool,
    pub jitter: f64,
    pub output: Output,
    pub key: String,
    pub press_ms: f64,
    pub mode: Mode,
    pub hotkey: String,
    pub restrict_to_target: bool,
    pub target: String,
    pub accent: String,
    /// Competition mode: real-time priority, spin-wait precision, catch-up of missed clicks.
    pub compete: bool,
    pub catch_up: bool,
    pub preset: String,
}

pub fn default_target() -> &'static str {
    if cfg!(windows) {
        "roblox"
    } else {
        "sober"
    }
}

pub fn new_id() -> String {
    use std::time::{SystemTime, UNIX_EPOCH};
    let n = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_nanos()).unwrap_or(0);
    format!("{:012x}", (n ^ (n >> 17)) as u64 & 0xffff_ffff_ffff)
}

impl Default for Profile {
    fn default() -> Self {
        Self {
            id: new_id(),
            name: "Profile".into(),
            cps: 15.0,
            randomize: true,
            jitter: 12.0,
            output: Output::Left,
            key: "Space".into(),
            press_ms: 0.0,
            mode: Mode::Toggle,
            hotkey: "F6".into(),
            restrict_to_target: false,
            target: default_target().into(),
            accent: "#7C5CFF".into(),
            compete: false,
            catch_up: true,
            preset: String::new(),
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct General {
    pub language: String,
    pub autostart: bool,
    pub start_in_tray: bool,
    pub close_to_tray: bool,
    pub safe_limit: bool,
    pub safe_limit_cps: f64,
    pub animations: bool,
    pub high_priority: bool,
    pub emergency_hotkey: String,
    pub hud_toggle_hotkey: String,
    pub hud_edit_hotkey: String,
}

impl Default for General {
    fn default() -> Self {
        Self {
            language: "auto".into(),
            autostart: false,
            start_in_tray: false,
            close_to_tray: true,
            safe_limit: true,
            safe_limit_cps: 120.0,
            animations: true,
            high_priority: true,
            emergency_hotkey: "End".into(),
            hud_toggle_hotkey: "Ctrl+Shift+O".into(),
            hud_edit_hotkey: "Ctrl+Shift+H".into(),
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct Hud {
    pub enabled: bool,
    pub theme: String,
    pub accent: String,
    pub opacity: f32,
    pub scale: f32,
    pub radius: f32,
    pub border: String,
    pub show_state: bool,
    pub show_cps: bool,
    pub show_profile: bool,
    pub show_clicks: bool,
    pub show_cpu: bool,
    pub show_fps: bool,
    pub image: String,
    pub x: f32,
    pub y: f32,
}

impl Default for Hud {
    fn default() -> Self {
        Self {
            enabled: true,
            theme: "glass".into(),
            accent: "#7C5CFF".into(),
            opacity: 0.9,
            scale: 1.0,
            radius: 14.0,
            border: "subtle".into(),
            show_state: true,
            show_cps: true,
            show_profile: true,
            show_clicks: false,
            show_cpu: false,
            show_fps: false,
            image: String::new(),
            x: -1.0,
            y: -1.0,
        }
    }
}

#[derive(Clone, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct Settings {
    pub schema: u32,
    pub general: General,
    pub hud: Hud,
    pub profiles: Vec<Profile>,
    pub active_profile: String,
}

impl Default for Settings {
    fn default() -> Self {
        let profiles = default_profiles();
        let active = profiles[0].id.clone();
        Self { schema: 1, general: General::default(), hud: Hud::default(), profiles, active_profile: active }
    }
}

impl Settings {
    pub fn active_index(&self) -> usize {
        self.profiles.iter().position(|p| p.id == self.active_profile).unwrap_or(0)
    }

    pub fn profile(&self) -> &Profile {
        &self.profiles[self.active_index()]
    }

    pub fn profile_mut(&mut self) -> &mut Profile {
        let i = self.active_index();
        &mut self.profiles[i]
    }

    /// Repairs anything a hand-edited or older file could break.
    pub fn normalize(&mut self) {
        if self.profiles.is_empty() {
            self.profiles = default_profiles();
        }
        let mut seen = std::collections::HashSet::new();
        for p in &mut self.profiles {
            if p.id.is_empty() || !seen.insert(p.id.clone()) {
                p.id = new_id();
                seen.insert(p.id.clone());
            }
            p.cps = p.cps.clamp(MIN_CPS, MAX_CPS);
            p.jitter = p.jitter.clamp(0.0, 50.0);
            p.press_ms = p.press_ms.clamp(0.0, 200.0);
        }
        if !self.profiles.iter().any(|p| p.id == self.active_profile) {
            self.active_profile = self.profiles[0].id.clone();
        }
        self.general.safe_limit_cps = self.general.safe_limit_cps.clamp(10.0, MAX_CPS);
        self.hud.scale = self.hud.scale.clamp(0.6, 2.5);
        self.hud.opacity = self.hud.opacity.clamp(0.15, 1.0);
    }
}

pub fn preset(kind: &str) -> Profile {
    let mut p = Profile { preset: kind.into(), ..Profile::default() };
    match kind {
        "legit" => {
            p.name = "Legit".into();
            p.cps = 11.0;
            p.jitter = 25.0;
            p.press_ms = 18.0;
            p.accent = "#34D399".into();
        }
        "mid" => {
            p.name = "Mid Legit".into();
            p.cps = 28.0;
            p.jitter = 14.0;
            p.press_ms = 6.0;
            p.accent = "#F59E0B".into();
        }
        _ => {
            p.name = "Ultra Hard".into();
            p.cps = 100.0;
            p.randomize = false;
            p.jitter = 0.0;
            p.press_ms = 0.0;
            p.accent = "#F43F5E".into();
            p.compete = true;
        }
    }
    p
}

pub fn default_profiles() -> Vec<Profile> {
    let mut v = vec![preset("legit"), preset("mid"), preset("ultra")];
    for (i, p) in v.iter_mut().enumerate() {
        p.id = format!("{}{}", p.id, i);
    }
    v
}

/// The rate the engine really runs at once the anti-crash limit is applied.
pub fn effective_cps(p: &Profile, g: &General) -> f64 {
    let cps = p.cps.clamp(MIN_CPS, MAX_CPS);
    if g.safe_limit {
        cps.min(g.safe_limit_cps.max(1.0))
    } else {
        cps
    }
}

pub fn config_dir() -> PathBuf {
    #[cfg(windows)]
    {
        let base = std::env::var_os("APPDATA").map(PathBuf::from).unwrap_or_else(|| PathBuf::from("."));
        base.join("Cadence")
    }
    #[cfg(not(windows))]
    {
        let base = std::env::var_os("XDG_CONFIG_HOME")
            .map(PathBuf::from)
            .or_else(|| std::env::var_os("HOME").map(|h| PathBuf::from(h).join(".config")))
            .unwrap_or_else(|| PathBuf::from("."));
        base.join("cadence")
    }
}

pub struct Store {
    pub dir: PathBuf,
}

impl Store {
    pub fn new(dir: PathBuf) -> Self {
        Self { dir }
    }

    pub fn path(&self) -> PathBuf {
        // Distinct from the .NET / GTK editions' files so switching editions never fights over one file.
        self.dir.join("cadence-rs.json")
    }

    pub fn load(&self) -> Settings {
        let mut s = std::fs::read_to_string(self.path())
            .ok()
            .and_then(|text| serde_json::from_str::<Settings>(&text).ok())
            .unwrap_or_default();
        s.normalize();
        s
    }

    /// Atomic write: a crash mid-save never leaves a truncated file.
    pub fn save(&self, s: &Settings) -> std::io::Result<()> {
        std::fs::create_dir_all(&self.dir)?;
        let tmp = self.dir.join(".cadence-rs.json.tmp");
        std::fs::write(&tmp, serde_json::to_vec_pretty(s).map_err(std::io::Error::other)?)?;
        std::fs::rename(&tmp, self.path())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn presets_and_limit() {
        let v = default_profiles();
        assert_eq!(v.iter().map(|p| p.name.as_str()).collect::<Vec<_>>(), ["Legit", "Mid Legit", "Ultra Hard"]);
        assert_eq!((v[2].cps, v[2].randomize, v[2].press_ms), (100.0, false, 0.0));
        let ids: std::collections::HashSet<_> = v.iter().map(|p| p.id.clone()).collect();
        assert_eq!(ids.len(), 3);
        let mut g = General::default();
        let p = Profile { cps: 1000.0, ..Profile::default() };
        assert_eq!(effective_cps(&p, &g), 120.0);
        g.safe_limit = false;
        assert_eq!(effective_cps(&p, &g), 1000.0);
    }

    #[test]
    fn roundtrip_and_tolerance() {
        let dir = std::env::temp_dir().join(format!("cadence-test-{}", new_id()));
        let store = Store::new(dir.clone());
        let mut s = store.load();
        s.profiles[1].cps = 42.0;
        s.active_profile = s.profiles[1].id.clone();
        store.save(&s).unwrap();
        assert_eq!(store.load().profile().cps, 42.0);
        std::fs::write(store.path(), r#"{"general":{"language":"fr","bogus":1},"profiles":[{"name":"A","cps":5000}]}"#).unwrap();
        let s = store.load();
        assert_eq!(s.general.language, "fr");
        assert_eq!(s.profiles.len(), 1);
        assert_eq!(s.profile().cps, MAX_CPS);
        std::fs::write(store.path(), "{broken").unwrap();
        assert_eq!(store.load().profiles.len(), 3);
        let _ = std::fs::remove_dir_all(dir);
    }
}
