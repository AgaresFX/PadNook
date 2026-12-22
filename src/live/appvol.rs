//! Per-app volume memory. The OS only exposes an app's volume while it has an audio session, so the
//! level of every app slider is kept here and saved (appvolumes.json): a closed app's slider still
//! shows its level. A level set while the app is closed is "pending" and applied as soon as the app's
//! session appears; an app that reopens with a different level is brought back to the saved one.

use super::v;
use crate::core::paths::AppPaths;
use crate::platform::normalize_app;
use crate::util::{JsonExt, write_atomic};
use crate::{log_error, tr};
use parking_lot::Mutex;
use serde_json::{Value, json};
use std::collections::{HashMap, HashSet};
use std::path::PathBuf;

#[derive(Clone, Copy)]
struct Level {
    volume: f32,
    muted: bool,
    pending: bool,
}

impl Level {
    fn state(self) -> (f32, bool) {
        (self.volume, self.muted)
    }
    fn same(self, st: (f32, bool)) -> bool {
        (self.volume - st.0).abs() < 0.005 && self.muted == st.1
    }
}

#[derive(Default)]
struct Inner {
    levels: HashMap<String, Level>,
    /// Apps whose session was present at the last reading.
    present: HashSet<String>,
    /// Apps seen with a session since PadNook started.
    seen: HashSet<String>,
}

pub struct AppVolumeMemory {
    file: PathBuf,
    inner: Mutex<Inner>,
}

fn level_value(volume: f32, muted: bool, sub: String) -> Value {
    let pct = (volume as f64 * 100.0).round();
    v(if muted { tr!("Muto") } else { format!("{pct:.0}%") }).value(pct).state(muted).sub(sub).j()
}

impl AppVolumeMemory {
    pub fn load(paths: &AppPaths) -> Self {
        let file = paths.root.join("appvolumes.json");
        let mut levels = HashMap::new();
        if let Some(Value::Object(root)) = std::fs::read_to_string(&file).ok().and_then(|s| serde_json::from_str(s.trim_start_matches('\u{feff}')).ok()) {
            for (app, o) in root {
                if let Some(vol) = o.num("volume") {
                    // Older files held only pending levels, without the flag.
                    let pending = o.bool_("pending").unwrap_or(true);
                    levels.insert(app, Level { volume: vol.clamp(0.0, 1.0) as f32, muted: o.bool_("muted").unwrap_or(false), pending });
                }
            }
        }
        Self { file, inner: Mutex::new(Inner { levels, ..Default::default() }) }
    }

    pub fn has_pending(&self) -> bool {
        self.inner.lock().levels.values().any(|l| l.pending)
    }

    pub fn pending_apps(&self) -> HashSet<String> {
        self.inner.lock().levels.iter().filter(|(_, l)| l.pending).map(|(k, _)| k.clone()).collect()
    }

    pub fn set_pending(&self, app: &str, volume: Option<f32>, toggle_mute: bool) -> Result<Value, String> {
        let key = normalize_app(app);
        if key.is_empty() {
            return Err(tr!("Nessuna app configurata"));
        }
        let mut g = self.inner.lock();
        let mut e = g.levels.get(&key).copied().unwrap_or(Level { volume: 1.0, muted: false, pending: true });
        if let Some(vol) = volume {
            e.volume = vol.clamp(0.0, 1.0);
            if vol > 0.0 {
                e.muted = false;
            }
        }
        if toggle_mute {
            e.muted = !e.muted;
        }
        e.pending = true;
        g.levels.insert(key, e);
        self.save(&g.levels);
        Ok(level_value(e.volume, e.muted, tr!("si applica all'avvio")))
    }

    /// The app has a session with this state: returns a saved level to apply, else records the state.
    pub fn observe(&self, key: &str, state: (f32, bool)) -> Option<(f32, bool)> {
        let mut g = self.inner.lock();
        let reopened = g.present.insert(key.to_string()) && !g.seen.insert(key.to_string());
        let saved = g.levels.get(key).copied();
        if let Some(mut l) = saved {
            if l.pending {
                l.pending = false;
                g.levels.insert(key.to_string(), l);
                self.save(&g.levels);
                return Some(l.state());
            }
            if l.same(state) {
                return None;
            }
            if reopened {
                return Some(l.state());
            }
        }
        g.levels.insert(key.to_string(), Level { volume: state.0, muted: state.1, pending: false });
        self.save(&g.levels);
        None
    }

    /// The app has no session at this reading.
    pub fn absent(&self, key: &str) {
        self.inner.lock().present.remove(key);
    }

    pub fn idle_value(&self, app: &str) -> Value {
        let key = normalize_app(app);
        let g = self.inner.lock();
        match g.levels.get(&key) {
            Some(l) if l.pending => level_value(l.volume, l.muted, tr!("si applica all'avvio")),
            Some(l) => level_value(l.volume, l.muted, tr!("non in riproduzione")),
            None => level_value(1.0, false, tr!("non in riproduzione")),
        }
    }

    fn save(&self, levels: &HashMap<String, Level>) {
        let root: serde_json::Map<String, Value> =
            levels.iter().map(|(k, l)| (k.clone(), json!({ "volume": l.volume, "muted": l.muted, "pending": l.pending }))).collect();
        if let Err(e) = write_atomic(&self.file, &Value::Object(root).to_string()) {
            log_error!("Saving appvolumes.json failed: {e}");
        }
    }
}
