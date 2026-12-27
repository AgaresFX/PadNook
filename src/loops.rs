//! Macros that repeat until they are stopped ("repeat"). One per key and gesture: doing the same gesture
//! again stops it, as do turning its toggle off and editing or deleting the key.

use crate::util::Event;
use parking_lot::Mutex;
use serde_json::Value;
use std::sync::Arc;
use std::time::Duration;
use tokio::sync::watch;

/// The key that started an action, as it was when it was pressed.
pub struct KeyRef {
    pub profile_id: String,
    pub key_id: String,
    pub gesture: String,
    pub key: Value,
}

struct Running {
    id: u64,
    key: Arc<KeyRef>,
    /// Dropping it stops the macro.
    _stop: watch::Sender<()>,
}

#[derive(Default)]
struct Inner {
    running: Vec<Running>,
    next_id: u64,
}

#[derive(Default)]
pub struct Loops {
    inner: Mutex<Inner>,
    /// The ids of the keys with a running macro changed.
    pub changed: Event<Vec<String>>,
}

/// Told to a running macro: whether it was stopped.
pub struct Stop(watch::Receiver<()>);

impl Stop {
    pub fn stopped(&self) -> bool {
        self.0.has_changed().is_err()
    }

    /// Waits; true as soon as the macro is stopped.
    pub async fn sleep(&mut self, d: Duration) -> bool {
        if !d.is_zero() {
            tokio::select! {
                _ = tokio::time::sleep(d) => {}
                _ = self.0.changed() => {}
            }
        }
        self.stopped()
    }
}

impl Loops {
    /// Registers a running macro. One already running for the same key and gesture is stopped.
    pub fn start(&self, key: &Arc<KeyRef>) -> (u64, Stop) {
        let (tx, rx) = watch::channel(());
        let id = {
            let mut g = self.inner.lock();
            g.running.retain(|r| !same(&r.key, &key.key_id, &key.gesture));
            g.next_id += 1;
            let id = g.next_id;
            g.running.push(Running { id, key: key.clone(), _stop: tx });
            id
        };
        self.changed.emit(&self.keys());
        (id, Stop(rx))
    }

    /// The macro ended by itself (error) or after a stop.
    pub fn end(&self, id: u64) {
        self.remove(|r| r.id == id);
    }

    /// Stops the macro of a key. False if none was running.
    pub fn stop(&self, key_id: &str, gesture: &str) -> bool {
        self.remove(|r| same(&r.key, key_id, gesture))
    }

    /// Stops the macros of the keys that were edited or deleted.
    pub fn keep_unchanged(&self, profiles: &[Value]) {
        self.remove(|r| !still_there(profiles, &r.key));
    }

    /// Ids of the keys with a running macro.
    pub fn keys(&self) -> Vec<String> {
        let mut keys: Vec<String> = self.inner.lock().running.iter().map(|r| r.key.key_id.clone()).collect();
        keys.sort();
        keys.dedup();
        keys
    }

    pub fn is_empty(&self) -> bool {
        self.inner.lock().running.is_empty()
    }

    fn remove(&self, which: impl Fn(&Running) -> bool) -> bool {
        let removed = {
            let mut g = self.inner.lock();
            let before = g.running.len();
            g.running.retain(|r| !which(r));
            g.running.len() != before
        };
        if removed {
            self.changed.emit(&self.keys());
        }
        removed
    }
}

fn same(k: &KeyRef, key_id: &str, gesture: &str) -> bool {
    k.key_id == key_id && k.gesture == gesture
}

fn still_there(profiles: &[Value], k: &KeyRef) -> bool {
    use crate::util::JsonExt;
    let Some(p) = profiles.iter().find(|p| p.s("id") == Some(&k.profile_id)) else { return false };
    p.arr("pages").into_iter().flatten().any(|pg| crate::core::rules::keys_of(pg).contains(&k.key))
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn key(id: &str, gesture: &str) -> Arc<KeyRef> {
        Arc::new(KeyRef { profile_id: "p".into(), key_id: id.into(), gesture: gesture.into(), key: json!({ "id": id }) })
    }

    #[test]
    fn stops_by_key_and_gesture() {
        let l = Loops::default();
        let (_, a) = l.start(&key("a", "press"));
        let (_, b) = l.start(&key("a", "long"));
        assert_eq!(l.keys(), ["a"]);
        assert!(l.stop("a", "press"));
        assert!(a.stopped() && !b.stopped());
        assert!(!l.stop("a", "press"));
        assert_eq!(l.keys(), ["a"]);
    }

    #[test]
    fn a_new_start_replaces_the_old_one() {
        let l = Loops::default();
        let (old, first) = l.start(&key("a", "press"));
        let (_, second) = l.start(&key("a", "press"));
        assert!(first.stopped());
        l.end(old); // the first one ends late: the second goes on
        assert!(!second.stopped());
    }

    #[test]
    fn stops_when_its_key_changes() {
        let l = Loops::default();
        let (_, a) = l.start(&key("a", "press"));
        let (_, b) = l.start(&key("b", "press"));
        l.keep_unchanged(&[json!({ "id": "p", "pages": [{ "keys": [{ "id": "a" }, { "id": "b", "kind": "toggle" }] }] })]);
        assert!(!a.stopped() && b.stopped());
    }
}
