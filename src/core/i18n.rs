//! UI translation for the PC side (tray, windows, messages sent to the devices).
//! Source strings are Italian and double as keys; assets/en.json maps them to English.
//! Language: settings.language ("auto" | "it" | "en"); auto follows the system language.

use parking_lot::RwLock;
use std::collections::HashMap;
use std::sync::LazyLock;

static EN: LazyLock<HashMap<String, String>> =
    LazyLock::new(|| serde_json::from_str(include_str!("../../assets/en.json")).unwrap_or_default());

struct State {
    setting: String,
    english: bool,
}

static STATE: LazyLock<RwLock<State>> = LazyLock::new(|| RwLock::new(State { setting: "auto".into(), english: detect("auto") }));

fn detect(setting: &str) -> bool {
    match setting {
        "it" => false,
        "en" => true,
        _ => !sys_locale::get_locale().map(|l| l.to_lowercase().starts_with("it")).unwrap_or(false),
    }
}

pub fn init(setting: Option<&str>) {
    let s = match setting {
        Some("it") => "it",
        Some("en") => "en",
        _ => "auto",
    };
    let mut st = STATE.write();
    st.setting = s.to_string();
    st.english = detect(s);
}

pub fn setting() -> String {
    STATE.read().setting.clone()
}

pub fn english() -> bool {
    STATE.read().english
}

/// Translate a plain string.
pub fn t(it: &str) -> String {
    if english() {
        if let Some(en) = EN.get(it) {
            return en.clone();
        }
    }
    it.to_string()
}

/// Translate a format string with {0}, {1}… placeholders and fill it.
pub fn f(it: &str, args: &[&dyn std::fmt::Display]) -> String {
    let template = t(it);
    let mut out = String::with_capacity(template.len() + 16);
    let mut chars = template.char_indices().peekable();
    let bytes = template.as_str();
    while let Some((i, c)) = chars.next() {
        if c == '{' {
            if let Some(end) = bytes[i..].find('}') {
                let inner = &bytes[i + 1..i + end];
                let idx_part = inner.split(':').next().unwrap_or("");
                if let Ok(n) = idx_part.parse::<usize>() {
                    if let Some(a) = args.get(n) {
                        out.push_str(&a.to_string());
                        // skip to the closing brace
                        while let Some(&(j, _)) = chars.peek() {
                            chars.next();
                            if j == i + end {
                                break;
                            }
                        }
                        continue;
                    }
                }
            }
        }
        out.push(c);
    }
    out
}

/// Number with up to 2 decimals, decimal comma in Italian ("0.##").
pub fn num(d: f64) -> String {
    num_dec(d, 2)
}

pub fn num_dec(d: f64, decimals: usize) -> String {
    let mut s = format!("{:.*}", decimals, d);
    if s.contains('.') {
        while s.ends_with('0') {
            s.pop();
        }
        if s.ends_with('.') {
            s.pop();
        }
    }
    if s == "-0" {
        s = "0".into();
    }
    if english() { s } else { s.replace('.', ",") }
}

#[macro_export]
macro_rules! tr {
    ($s:expr) => {
        $crate::core::i18n::t($s)
    };
    ($s:expr, $($a:expr),+ $(,)?) => {
        $crate::core::i18n::f($s, &[$(&$a as &dyn std::fmt::Display),+])
    };
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::Path;

    fn sources(dir: &Path, out: &mut Vec<std::path::PathBuf>) {
        for e in std::fs::read_dir(dir).unwrap().flatten() {
            let p = e.path();
            if p.is_dir() {
                sources(&p, out);
            } else if p.extension().is_some_and(|x| x == "rs") {
                out.push(p);
            }
        }
    }

    /// Every text in tr!("…") has its English version.
    #[test]
    fn every_text_is_translated() {
        let re = regex::Regex::new(r#"\btr!\(\s*("(?:[^"\\]|\\.)*")"#).unwrap();
        let mut files = Vec::new();
        sources(&Path::new(env!("CARGO_MANIFEST_DIR")).join("src"), &mut files);
        let mut missing = Vec::new();
        for f in files.iter().filter(|f| !f.ends_with("core/i18n.rs")) {
            let code = std::fs::read_to_string(f).unwrap();
            for c in re.captures_iter(&code) {
                // The escapes used in these texts are the same in JSON.
                let text: String = serde_json::from_str(&c[1]).unwrap_or_else(|e| panic!("{}: {} ({e})", f.display(), &c[1]));
                if !EN.contains_key(&text) {
                    missing.push(format!("{}: {text}", f.display()));
                }
            }
        }
        assert!(missing.is_empty(), "missing in assets/en.json:\n{}", missing.join("\n"));
    }
}
