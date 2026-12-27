//! Owns security.json: paired devices (only token hashes are stored) and the edit PIN.
//! Kept separate from config.json so profile exports never contain secrets. Same format as
//! the classic PadNook, so devices paired there keep working.

use crate::core::paths::AppPaths;
use crate::util::{Event, SaveTimer, fixed_eq, random_bytes, truncate_chars, write_atomic};
use crate::{log_error, log_info, tr};
use base64::Engine;
use chrono::{DateTime, FixedOffset, Local};
use parking_lot::Mutex;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Duration;

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DeviceRecord {
    pub id: String,
    pub name: String,
    #[serde(default)]
    pub token_hash: String,
    #[serde(default)]
    pub default_profile_id: Option<String>,
    pub paired_at: DateTime<FixedOffset>,
    pub last_seen: DateTime<FixedOffset>,
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PinRecord {
    pub hash: String,
    pub salt: String,
    #[serde(default = "default_iterations")]
    pub iterations: u32,
}

fn default_iterations() -> u32 {
    100_000
}

#[derive(Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
struct SecurityData {
    #[serde(default)]
    pin: Option<PinRecord>,
    #[serde(default)]
    devices: Vec<DeviceRecord>,
}

struct Inner {
    data: SecurityData,
    dirty: bool,
}

pub struct SecurityStore {
    file: PathBuf,
    inner: Arc<Mutex<Inner>>,
    save: SaveTimer,
    pub devices_changed: Event<()>,
}

fn now() -> DateTime<FixedOffset> {
    Local::now().fixed_offset()
}

impl SecurityStore {
    pub fn load(paths: &AppPaths) -> Self {
        let file = paths.security_file();
        let (data, restored) = read_data(&file);
        let inner = Arc::new(Mutex::new(Inner { data, dirty: restored }));
        let save = {
            let inner = inner.clone();
            let file = file.clone();
            SaveTimer::new(Duration::from_millis(500), move || flush_impl(&inner, &file))
        };
        let store = Self { file, inner, save, devices_changed: Event::default() };
        store.flush();
        store
    }

    fn mark_dirty(&self, g: &mut Inner) {
        g.dirty = true;
        self.save.kick();
    }

    pub fn create_device(&self, name: &str) -> (DeviceRecord, String) {
        let token = base64::engine::general_purpose::URL_SAFE_NO_PAD.encode(random_bytes(32));
        let n = now();
        let rec = DeviceRecord {
            id: format!("d_{}", hex::encode(random_bytes(4))),
            name: sanitize_name(name),
            token_hash: hash_token(&token),
            default_profile_id: None,
            paired_at: n,
            last_seen: n,
        };
        {
            let mut g = self.inner.lock();
            g.data.devices.push(rec.clone());
            self.mark_dirty(&mut g);
        }
        log_info!("Device paired: {} ({})", rec.id, rec.name);
        self.devices_changed.emit(&());
        (rec, token)
    }

    pub fn authenticate(&self, token: &str) -> Option<DeviceRecord> {
        let hash = hash_token(token);
        let mut g = self.inner.lock();
        let i = g.data.devices.iter().position(|d| fixed_eq(d.token_hash.as_bytes(), hash.as_bytes()))?;
        g.data.devices[i].last_seen = now();
        let rec = g.data.devices[i].clone();
        self.mark_dirty(&mut g);
        Some(rec)
    }

    pub fn devices(&self) -> Vec<DeviceRecord> {
        self.inner.lock().data.devices.clone()
    }

    pub fn revoke(&self, id: &str) -> bool {
        let removed = {
            let mut g = self.inner.lock();
            let before = g.data.devices.len();
            g.data.devices.retain(|d| d.id != id);
            let removed = g.data.devices.len() != before;
            if removed {
                self.mark_dirty(&mut g);
            }
            removed
        };
        if removed {
            log_info!("Device revoked: {id}");
            self.devices_changed.emit(&());
        }
        removed
    }

    pub fn update(&self, id: &str, name: Option<&str>, set_default: bool, default_profile: Option<&str>) -> Option<DeviceRecord> {
        let result = {
            let mut g = self.inner.lock();
            let rec = g.data.devices.iter_mut().find(|d| d.id == id)?;
            if let Some(n) = name {
                rec.name = sanitize_name(n);
            }
            if set_default {
                rec.default_profile_id = default_profile.filter(|s| !s.trim().is_empty()).map(str::to_string);
            }
            let r = rec.clone();
            self.mark_dirty(&mut g);
            r
        };
        self.devices_changed.emit(&());
        Some(result)
    }

    pub fn has_pin(&self) -> bool {
        self.inner.lock().data.pin.is_some()
    }

    pub fn is_valid_pin(pin: Option<&str>) -> bool {
        pin.is_some_and(|p| (4..=8).contains(&p.len()) && p.bytes().all(|b| b.is_ascii_digit()))
    }

    pub fn verify_pin(&self, pin: &str) -> bool {
        let Some(rec) = self.inner.lock().data.pin.clone() else { return false };
        let b64 = base64::engine::general_purpose::STANDARD;
        let (Ok(salt), Ok(expected)) = (b64.decode(&rec.salt), b64.decode(&rec.hash)) else { return false };
        let mut actual = vec![0u8; expected.len()];
        pbkdf2::pbkdf2_hmac::<Sha256>(pin.as_bytes(), &salt, rec.iterations, &mut actual);
        fixed_eq(&actual, &expected)
    }

    pub fn set_pin(&self, pin: &str) -> Result<(), String> {
        if !Self::is_valid_pin(Some(pin)) {
            return Err(tr!("Il PIN deve avere da 4 a 8 cifre"));
        }
        let salt = random_bytes(16);
        let iterations = 100_000;
        let mut hash = [0u8; 32];
        pbkdf2::pbkdf2_hmac::<Sha256>(pin.as_bytes(), &salt, iterations, &mut hash);
        let b64 = base64::engine::general_purpose::STANDARD;
        let mut g = self.inner.lock();
        g.data.pin = Some(PinRecord { hash: b64.encode(hash), salt: b64.encode(salt), iterations });
        self.mark_dirty(&mut g);
        Ok(())
    }

    pub fn flush(&self) {
        flush_impl(&self.inner, &self.file);
    }
}

/// The saved data, and whether they come from security.json.bak because security.json is damaged. The
/// damaged file is set aside, so the next save does not copy it over the good .bak.
fn read_data(file: &Path) -> (SecurityData, bool) {
    let read = |f: &Path| -> Result<SecurityData, String> {
        let text = std::fs::read_to_string(f).map_err(|e| e.to_string())?;
        serde_json::from_str(text.trim_start_matches('\u{feff}')).map_err(|e| e.to_string())
    };
    if !file.exists() {
        return (SecurityData::default(), false);
    }
    let error = match read(file) {
        Ok(data) => return (data, false),
        Err(e) => e,
    };
    let _ = std::fs::rename(file, file.with_extension(format!("json.broken-{}", Local::now().format("%Y%m%d%H%M%S"))));
    match read(&file.with_extension("json.bak")) {
        Ok(data) => {
            log_error!("security.json is invalid ({error}), restored from security.json.bak");
            (data, true)
        }
        Err(_) => {
            log_error!("security.json is invalid, devices must be paired again: {error}");
            (SecurityData::default(), false)
        }
    }
}

fn flush_impl(inner: &Mutex<Inner>, file: &Path) {
    let text = {
        let mut g = inner.lock();
        if !g.dirty {
            return;
        }
        g.dirty = false;
        serde_json::to_string_pretty(&g.data).unwrap_or_default()
    };
    if let Err(e) = write_atomic(file, &text) {
        log_error!("Unable to save security.json: {e}");
        inner.lock().dirty = true;
    }
}

fn sanitize_name(name: &str) -> String {
    let n = truncate_chars(name.trim(), 40);
    if n.is_empty() { tr!("Dispositivo") } else { n }
}

fn hash_token(token: &str) -> String {
    hex::encode_upper(Sha256::digest(token.as_bytes()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn damaged_file_is_restored_from_the_previous_version() {
        let paths = AppPaths::test("security");
        let store = SecurityStore::load(&paths);
        let (_, token) = store.create_device("Telefono");
        store.flush();
        store.authenticate(&token).unwrap();
        store.flush(); // now there is a .bak
        std::fs::write(paths.security_file(), b"{\"devices\": [{\"id\"\0\xff").unwrap();

        for _ in 0..2 {
            let again = SecurityStore::load(&paths);
            assert_eq!(again.devices().len(), 1);
            assert!(again.authenticate(&token).is_some());
            again.flush();
        }
        // The damaged file did not replace the good copy.
        assert!(std::fs::read_to_string(paths.root.join("security.json.bak")).unwrap().contains("Telefono"));
        let _ = std::fs::remove_dir_all(&paths.root);
    }
}
