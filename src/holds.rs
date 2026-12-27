//! Hotkeys that stay down while the finger is on the key ("hold"): push-to-talk, games. Windows.

use crate::log_info;
use crate::util::{AResult, JsonExt};
use serde_json::Value;
use std::sync::Arc;
use std::time::Duration;
use tokio::sync::mpsc;
use tokio::time::Instant;

/// The device says "hold" every second: after this silence (Wi-Fi lost, page closed) the keys come up.
const LOST: Duration = Duration::from_secs(3);
/// Some apps ignore shorter presses.
const SHORTEST: Duration = Duration::from_millis(30);
/// Repetition of the last key, as real keyboards do.
const REPEAT_AFTER: Duration = Duration::from_millis(500);
const REPEAT_EVERY: Duration = Duration::from_millis(33);
/// Windows can refuse the release for a moment (administrator prompt in front): it is tried again.
const RELEASE_TRIES: u32 = 40;

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Part {
    Down,
    Repeat,
    Up,
}

pub fn is_hold(action: &Value) -> bool {
    action.s("type") == Some("hotkey") && action.bool_("hold") == Some(true)
}

/// Keeps the keys down until the sender of `alive` is dropped or silent. Err if they could not be pressed.
pub async fn run(send: impl Fn(Part) -> AResult<()> + Send + Sync + 'static, mut alive: mpsc::UnboundedReceiver<()>) -> AResult<()> {
    let send = Arc::new(send);
    let part = |p: Part| {
        let send = send.clone();
        crate::actions::blocking(move || send(p))
    };
    part(Part::Down).await?;
    tokio::time::sleep(SHORTEST).await;
    let mut lost = Instant::now() + LOST;
    let mut repeat = Instant::now() + REPEAT_AFTER;
    loop {
        tokio::select! {
            m = alive.recv() => match m {
                Some(()) => lost = Instant::now() + LOST,
                None => break,
            },
            _ = tokio::time::sleep_until(lost) => {
                log_info!("Held keys released: the device stopped answering");
                break;
            }
            _ = tokio::time::sleep_until(repeat) => {
                let _ = part(Part::Repeat).await;
                repeat = Instant::now() + REPEAT_EVERY;
            }
        }
    }
    for _ in 0..RELEASE_TRIES {
        if part(Part::Up).await.is_ok() {
            break;
        }
        tokio::time::sleep(Duration::from_millis(500)).await;
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use parking_lot::Mutex;

    /// Runs a hold; `finger` gets the sender the device's messages arrive on.
    async fn hold(finger: impl AsyncFnOnce(mpsc::UnboundedSender<()>)) -> (Vec<Part>, Duration) {
        let sent = Arc::new(Mutex::new(Vec::new()));
        let (tx, rx) = mpsc::unbounded_channel();
        let start = Instant::now();
        let log = sent.clone();
        let task = tokio::spawn(run(move |p| { log.lock().push(p); Ok(()) }, rx));
        finger(tx).await;
        task.await.unwrap().unwrap();
        let parts = sent.lock().clone();
        (parts, start.elapsed())
    }

    #[tokio::test]
    async fn a_quick_tap_presses_and_releases() {
        let (parts, _) = hold(async |tx| drop(tx)).await;
        assert_eq!(parts, [Part::Down, Part::Up]);
    }

    #[tokio::test]
    async fn repeats_while_held() {
        let (parts, _) = hold(async |tx| {
            tokio::time::sleep(Duration::from_millis(800)).await;
            drop(tx);
        })
        .await;
        assert_eq!((parts[0], parts[parts.len() - 1]), (Part::Down, Part::Up));
        assert!(parts.len() > 3 && parts[1..parts.len() - 1].iter().all(|p| *p == Part::Repeat), "{parts:?}");
    }

    #[tokio::test]
    async fn releases_when_the_device_goes_silent() {
        let mut keep = None;
        let (parts, took) = hold(async |tx| {
            tokio::time::sleep(Duration::from_millis(500)).await;
            tx.send(()).unwrap();
            keep = Some(tx);
        })
        .await;
        assert_eq!(parts.last(), Some(&Part::Up));
        assert!(took > LOST + Duration::from_millis(400) && took < LOST * 2, "{took:?}");
    }
}
