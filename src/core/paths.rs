//! Locations of the persisted data. Default: %APPDATA%\PadNook-rs (Windows),
//! ~/Library/Application Support/PadNook-rs (macOS), ~/.config/PadNook-rs (Linux).
//! Portable mode (Windows): a "data" folder next to PadNook.exe is used instead.
//! PADNOOK_DATA overrides both (development/testing). On the very first start the data of the
//! classic PadNook (.NET) is copied over, so keys and paired devices carry across (not in portable mode).

use std::path::{Path, PathBuf};

/// Default port of the classic PadNook.
const CLASSIC_PORT: u16 = 8765;

pub struct AppPaths {
    pub root: PathBuf,
    /// True when the data folder was just created (first run).
    pub created: bool,
    /// Data imported from the classic PadNook on this start.
    pub imported: bool,
}

impl AppPaths {
    pub fn config_file(&self) -> PathBuf {
        self.root.join("config.json")
    }
    pub fn security_file(&self) -> PathBuf {
        self.root.join("security.json")
    }
    pub fn images_dir(&self) -> PathBuf {
        self.root.join("images")
    }
    pub fn logs_dir(&self) -> PathBuf {
        self.root.join("logs")
    }

    /// The data folder, without creating or importing anything (the MCP bridge only reads from it).
    pub fn data_root() -> PathBuf {
        match std::env::var("PADNOOK_DATA").ok().filter(|s| !s.trim().is_empty()) {
            Some(d) => PathBuf::from(d),
            None => Self::portable_dir().unwrap_or_else(|| base_dir().join("PadNook-rs")),
        }
    }

    /// The "data" folder next to the exe, if there is one. The installed copy never uses it:
    /// uninstalling removes its whole folder.
    pub fn portable_dir() -> Option<PathBuf> {
        if !cfg!(windows) || crate::install::is_installed_copy() {
            return None;
        }
        data_beside(&std::env::current_exe().ok()?)
    }

    /// from_classic: this copy replaces the classic PadNook, so the imported data keep its port
    /// (the paired phones open that address).
    pub fn new(from_classic: bool) -> Self {
        let override_dir = std::env::var("PADNOOK_DATA").ok().filter(|s| !s.trim().is_empty());
        let root = Self::data_root();
        let created = !root.join("config.json").exists();
        let _ = std::fs::create_dir_all(&root);
        let mut imported = false;
        if created && override_dir.is_none() && Self::portable_dir().is_none() {
            let legacy = base_dir().join("PadNook");
            if legacy.join("config.json").exists() {
                imported = import_legacy(&legacy, &root, from_classic);
            }
        }
        let p = Self { root, created, imported };
        let _ = std::fs::create_dir_all(p.images_dir());
        let _ = std::fs::create_dir_all(p.logs_dir());
        p
    }

    /// An empty data folder for a test.
    #[cfg(test)]
    pub fn test(name: &str) -> Self {
        let root = std::env::temp_dir().join(format!("padnook-{name}-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&root);
        let p = Self { root, created: true, imported: false };
        std::fs::create_dir_all(p.images_dir()).unwrap();
        p
    }
}

fn base_dir() -> PathBuf {
    dirs::config_dir().unwrap_or_else(|| std::env::temp_dir())
}

fn data_beside(exe: &Path) -> Option<PathBuf> {
    let dir = exe.with_file_name("data");
    dir.is_dir().then_some(dir)
}

/// Copies the classic PadNook data (config, devices, toggles, counters, images, plugins).
fn import_legacy(from: &Path, to: &Path, keep_port: bool) -> bool {
    let mut ok = false;
    for f in ["config.json", "security.json", "state.json", "live-state.json", "appvolumes.json"] {
        if std::fs::copy(from.join(f), to.join(f)).is_ok() {
            ok = true;
        }
    }
    // Side by side, the classic app keeps its port and this edition moves to the next one so both can run.
    let new_port = if keep_port { CLASSIC_PORT } else { crate::core::config::DEFAULT_PORT };
    let cfg = to.join("config.json");
    if let Ok(mut v) = std::fs::read_to_string(&cfg).map_err(|_| ()).and_then(|t| serde_json::from_str::<serde_json::Value>(&t).map_err(|_| ())) {
        let port = v.pointer("/settings/port").and_then(serde_json::Value::as_i64);
        if port.is_none() || port == Some(CLASSIC_PORT as i64) {
            if let Some(s) = v.get_mut("settings").and_then(serde_json::Value::as_object_mut) {
                s.insert("port".into(), serde_json::json!(new_port));
                let _ = std::fs::write(&cfg, serde_json::to_string_pretty(&v).unwrap_or_default());
            }
        }
    }
    for d in ["images", "plugins"] {
        copy_dir(&from.join(d), &to.join(d));
    }
    ok
}

fn copy_dir(from: &Path, to: &Path) {
    let Ok(rd) = std::fs::read_dir(from) else { return };
    let _ = std::fs::create_dir_all(to);
    for e in rd.flatten() {
        let dst = to.join(e.file_name());
        if e.path().is_dir() {
            copy_dir(&e.path(), &dst);
        } else {
            let _ = std::fs::copy(e.path(), dst);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn import(name: &str, config: &str, keep_port: bool) -> (PathBuf, i64) {
        let base = std::env::temp_dir().join(format!("padnook-import-{name}-{}", std::process::id()));
        let (from, to) = (base.join("from"), base.join("to"));
        std::fs::create_dir_all(from.join("plugins/cpu")).unwrap();
        std::fs::create_dir_all(&to).unwrap();
        std::fs::write(from.join("config.json"), config).unwrap();
        std::fs::write(from.join("plugins/cpu/plugin.json"), "{}").unwrap();
        assert!(import_legacy(&from, &to, keep_port));
        let v: serde_json::Value = serde_json::from_str(&std::fs::read_to_string(to.join("config.json")).unwrap()).unwrap();
        (base, v["settings"]["port"].as_i64().unwrap())
    }

    #[test]
    fn portable_needs_a_data_folder() {
        let base = std::env::temp_dir().join(format!("padnook-portable-{}", std::process::id()));
        let exe = base.join("PadNook.exe");
        std::fs::create_dir_all(&base).unwrap();
        assert_eq!(data_beside(&exe), None);
        std::fs::write(base.join("data"), "").unwrap(); // a file is not enough
        assert_eq!(data_beside(&exe), None);
        std::fs::remove_file(base.join("data")).unwrap();
        std::fs::create_dir(base.join("data")).unwrap();
        assert_eq!(data_beside(&exe), Some(base.join("data")));
        let _ = std::fs::remove_dir_all(base);
    }

    #[test]
    fn import_port_and_plugins() {
        for (name, config, keep, port) in [
            ("a", r#"{"settings":{"port":8765}}"#, true, 8765),
            ("b", r#"{"settings":{}}"#, true, 8765),
            ("c", r#"{"settings":{"port":8765}}"#, false, 8766),
            ("d", r#"{"settings":{"port":9000}}"#, false, 9000),
        ] {
            let (base, got) = import(name, config, keep);
            assert_eq!(got, port, "{config} keep={keep}");
            assert!(base.join("to/plugins/cpu/plugin.json").is_file());
            let _ = std::fs::remove_dir_all(base);
        }
    }
}
