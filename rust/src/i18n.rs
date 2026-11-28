//! English / French strings. "auto" follows the OS display language.

use std::collections::HashMap;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::OnceLock;

#[path = "i18n_data.rs"]
mod data;

static TABLE: OnceLock<HashMap<&'static str, (&'static str, &'static str)>> = OnceLock::new();
static FRENCH: AtomicBool = AtomicBool::new(false);

fn table() -> &'static HashMap<&'static str, (&'static str, &'static str)> {
    TABLE.get_or_init(|| data::STRINGS.iter().map(|(k, en, fr)| (*k, (*en, *fr))).collect())
}

pub fn detect() -> &'static str {
    match sys_locale::get_locale() {
        Some(l) if l.to_lowercase().starts_with("fr") => "fr",
        _ => "en",
    }
}

/// Applies a language setting ("auto", "en", "fr"); returns true if the language changed.
pub fn apply(setting: &str) -> bool {
    let code = match setting {
        "en" | "fr" => setting,
        _ => detect(),
    };
    let fr = code == "fr";
    FRENCH.swap(fr, Ordering::Relaxed) != fr
}

pub fn is_french() -> bool {
    FRENCH.load(Ordering::Relaxed)
}

/// Translated string for `key` (the key itself if unknown).
pub fn t(key: &str) -> &str {
    match table().get(key) {
        Some((en, fr)) => {
            if is_french() {
                fr
            } else {
                en
            }
        }
        None => key,
    }
}

/// `t` with `{name}` placeholders replaced.
pub fn tf(key: &str, args: &[(&str, &str)]) -> String {
    let mut s = t(key).to_string();
    for (name, value) in args {
        s = s.replace(&format!("{{{name}}}"), value);
    }
    s
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn languages_and_placeholders() {
        apply("fr");
        assert_eq!(t("nav.settings"), "Réglages");
        assert!(tf("ring.hint", &[("key", "F6")]).contains("F6"));
        apply("en");
        assert_eq!(t("nav.settings"), "Settings");
        for (k, en, fr) in data::STRINGS {
            assert!(!en.is_empty() && !fr.is_empty(), "{k}");
        }
    }
}
