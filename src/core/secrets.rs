//! Named credentials (tokens, webhook URLs, passwords) kept only on this PC, encrypted with the
//! platform's user-bound protection (DPAPI on Windows) inside settings.secrets. Profiles reference
//! them as {segreto:NAME}, so they never reach the devices nor exported profiles.
//! Names starting with "__" are internal (e.g. OBS).

use crate::core::config::ConfigStore;
use crate::platform;
use crate::{log_info, tr};
use base64::Engine;
use serde_json::{Value, json};
use std::sync::Arc;

pub struct SecretStore {
    config: Arc<ConfigStore>,
}

fn decrypt(stored: Option<&str>) -> Option<String> {
    let rest = stored?.strip_prefix(platform::SECRET_PREFIX)?;
    let raw = base64::engine::general_purpose::STANDARD.decode(rest).ok()?;
    let plain = platform::unprotect(&raw)?;
    String::from_utf8(plain).ok()
}

impl SecretStore {
    pub fn new(config: Arc<ConfigStore>) -> Self {
        let s = Self { config };
        s.log_unreadable();
        s
    }

    /// Entries this user cannot decrypt (a portable copy opened on another PC, a locked key store) stay
    /// saved: they work again where they were written. Until then they count as missing.
    fn log_unreadable(&self) {
        let Some(o) = self.config.setting("secrets").as_object().cloned() else { return };
        let bad: Vec<String> = o.iter().filter(|(_, v)| decrypt(v.as_str()).is_none()).map(|(k, _)| k.clone()).collect();
        if !bad.is_empty() {
            log_info!("{} saved secret(s) cannot be decrypted here (kept): {}", bad.len(), bad.join(", "));
        }
    }

    pub fn clean_name(name: Option<&str>) -> Result<String, String> {
        let n = name.unwrap_or("").trim();
        if n.is_empty() {
            return Err(tr!("Nome della credenziale mancante"));
        }
        if n.chars().count() > 40 {
            return Err(tr!("Nome troppo lungo (max 40 caratteri)"));
        }
        if n.contains(['{', '}', ':']) {
            return Err(tr!("Il nome non può contenere { } :"));
        }
        Ok(n.to_string())
    }

    /// Names visible to the editor (internal and unreadable ones excluded).
    pub fn names(&self) -> Vec<String> {
        let mut v: Vec<String> = self
            .config
            .setting("secrets")
            .as_object()
            .map(|o| o.iter().filter(|(k, v)| !k.starts_with("__") && decrypt(v.as_str()).is_some()).map(|(k, _)| k.clone()).collect())
            .unwrap_or_default();
        v.sort_by_key(|s| s.to_lowercase());
        v
    }

    fn find(&self, name: &str) -> Option<String> {
        let s = self.config.setting("secrets");
        let o = s.as_object()?;
        o.iter().find(|(k, _)| k.eq_ignore_ascii_case(name)).and_then(|(_, v)| v.as_str().map(str::to_string))
    }

    pub fn get(&self, name: &str) -> Option<String> {
        decrypt(self.find(name).as_deref())
    }

    pub fn set(&self, name: &str, value: &str) -> Result<(), String> {
        if value.chars().count() > 8192 {
            return Err(tr!("Valore troppo lungo"));
        }
        let enc = platform::protect(value.as_bytes()).ok_or_else(|| tr!("Impossibile cifrare la credenziale"))?;
        let stored = format!("{}{}", platform::SECRET_PREFIX, base64::engine::general_purpose::STANDARD.encode(enc));
        let name = name.to_string();
        self.config.update_settings(move |s| {
            let mut o = s.get("secrets").and_then(Value::as_object).cloned().unwrap_or_default();
            o.retain(|k, _| !k.eq_ignore_ascii_case(&name));
            o.insert(name, json!(stored));
            s.insert("secrets".into(), Value::Object(o));
        });
        self.config.flush();
        Ok(())
    }

    pub fn delete(&self, name: &str) -> bool {
        let mut removed = false;
        self.config.update_settings(|s| {
            if let Some(o) = s.get_mut("secrets").and_then(Value::as_object_mut) {
                let before = o.len();
                o.retain(|k, _| !k.eq_ignore_ascii_case(name));
                removed = o.len() != before;
            }
        });
        self.config.flush();
        removed
    }

    /// True if the secret is saved and can be read on this PC.
    pub fn has(&self, name: &str) -> bool {
        self.get(name).is_some()
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::paths::AppPaths;

    #[test]
    fn unreadable_secrets_are_kept_but_count_as_missing() {
        let paths = AppPaths::test("secrets");
        std::fs::write(paths.config_file(), r#"{"settings":{"secrets":{"Webhook":"altro-pc:AAAA"}},"profiles":[]}"#).unwrap();
        let secrets = SecretStore::new(Arc::new(ConfigStore::load(&paths)));
        assert!(!secrets.has("Webhook"));
        assert_eq!(secrets.get("webhook"), None);
        assert!(secrets.names().is_empty());
        secrets.config.flush();
        // Still on disk after a restart.
        assert_eq!(ConfigStore::load(&paths).setting("secrets")["Webhook"], "altro-pc:AAAA");
        let _ = std::fs::remove_dir_all(&paths.root);
    }
}
