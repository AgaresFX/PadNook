//! Key actions. Each action is a JSON object with a "type"; execute() returns None on success or a
//! user-facing error message.

use crate::app::App;
use crate::live::http::error_detail;
use crate::loops::{KeyRef, Stop};
use crate::platform::{self, audio, input};
use crate::util::{AResult, JsonExt, expand_env};
use crate::{log_error, tr};
use serde_json::{Value, json};
use std::future::Future;
use std::pin::Pin;
use std::sync::Arc;
use std::time::Duration;

const MAX_MACRO_DEPTH: u32 = 4;
const MAX_IF_DEPTH: u32 = 6;
/// Shortest round of a macro that repeats: one without pauses must not flood the PC.
const MIN_ROUND: Duration = Duration::from_millis(50);

#[derive(Clone)]
pub struct Ctx {
    pub device_id: String,
    pub depth: u32,
    /// The key that runs the action. None: started by the PC, or a step of a macro.
    pub key: Option<Arc<KeyRef>>,
}

impl Ctx {
    pub fn new(device_id: &str) -> Self {
        Self { device_id: device_id.to_string(), depth: 0, key: None }
    }
    pub fn for_key(&self, key: KeyRef) -> Self {
        Self { key: Some(Arc::new(key)), ..self.clone() }
    }
    fn deeper(&self) -> Self {
        Self { depth: self.depth + 1, ..self.clone() }
    }
}

/// Runs a blocking platform call off the async threads.
pub async fn blocking<T: Send + 'static>(f: impl FnOnce() -> AResult<T> + Send + 'static) -> AResult<T> {
    match tokio::task::spawn_blocking(f).await {
        Ok(r) => r,
        Err(e) => {
            log_error!("Blocking task failed: {e}");
            Err(tr!("Errore interno del server"))
        }
    }
}

pub fn execute<'a>(app: &'a Arc<App>, action: &'a Value, ctx: &'a Ctx) -> Pin<Box<dyn Future<Output = Option<String>> + Send + 'a>> {
    Box::pin(async move {
        let kind = action.s("type").unwrap_or("");
        if kind.is_empty() || kind.eq_ignore_ascii_case("navigate") {
            return None; // handled by the webapp
        }
        match run(app, kind, action, ctx).await {
            Ok(()) => None,
            Err(e) => Some(e),
        }
    })
}

async fn run(app: &Arc<App>, kind: &str, a: &Value, ctx: &Ctx) -> AResult<()> {
    let a2 = a.clone();
    match kind.to_lowercase().as_str() {
        "hotkey" => {
            let keys: Vec<String> = a.arr("keys").into_iter().flatten().filter_map(Value::as_str).filter(|s| !s.trim().is_empty()).map(str::to_string).collect();
            if keys.is_empty() {
                return Err(tr!("Nessun tasto configurato"));
            }
            blocking(move || input::send_chord(&keys)).await
        }
        "launch" => blocking(move || launch(&a2)).await,
        "workspace" => blocking(move || crate::core::workspace::run(&a2)).await,
        "media" => blocking(move || media(&a2)).await,
        "text" => {
            let text = a.s("text").unwrap_or("").to_string();
            if text.is_empty() {
                return Err(tr!("Nessun testo configurato"));
            }
            if text.chars().count() > 10_000 {
                return Err(tr!("Testo troppo lungo (max 10.000 caratteri)"));
            }
            blocking(move || input::type_text(&text)).await
        }
        "command" => {
            let command = a.s("command").unwrap_or("").trim().to_string();
            if command.is_empty() {
                return Err(tr!("Nessun comando configurato"));
            }
            let hidden = a.bool_("hidden").unwrap_or(true);
            let shell = a.s("shell").unwrap_or("cmd").to_string();
            let cwd = a.s("cwd").filter(|c| !c.trim().is_empty()).map(expand_env);
            blocking(move || platform::run_command(&command, &shell, hidden, cwd.as_deref())).await
        }
        "macro" => {
            if ctx.depth >= MAX_MACRO_DEPTH {
                return Err(tr!("Macro annidate troppo in profondità"));
            }
            let steps: Vec<&Value> = a.arr("steps").into_iter().flatten().filter(|s| s.is_object()).collect();
            if steps.is_empty() {
                return Err(tr!("La macro non ha passi"));
            }
            // Without a key nobody could stop it: automations, event rules and tests run it once.
            let key = ctx.key.as_ref().filter(|_| a.bool_("repeat") == Some(true));
            let inner = Ctx { key: None, ..ctx.deeper() };
            let mut held = Vec::new();
            let Some(key) = key else {
                let r = macro_round(app, &steps, &inner, None, &mut held).await;
                if r.is_err() {
                    release_buttons(held).await;
                }
                return r;
            };
            let (id, mut stop) = app.loops.start(key);
            let r = loop {
                let round = tokio::time::Instant::now();
                if let Err(e) = macro_round(app, &steps, &inner, Some(&mut stop), &mut held).await {
                    break Err(e);
                }
                if stop.sleep(MIN_ROUND.saturating_sub(round.elapsed())).await {
                    break Ok(());
                }
            };
            app.loops.end(id);
            release_buttons(held).await;
            r
        }
        "mouse" => mouse(a).await,
        "system" => system(a).await,
        "window" => {
            let place = (a.s("command") == Some("move")).then(|| platform::Placement {
                monitor: a.int("monitor").unwrap_or(0) as i32,
                x: a.int("x").unwrap_or(0) as i32,
                y: a.int("y").unwrap_or(0) as i32,
                w: a.int("w").map(|v| v as i32),
                h: a.int("h").map(|v| v as i32),
            });
            blocking(move || {
                platform::window_execute(a2.s("command").unwrap_or(""), a2.s("app"), a2.s("launch"), a2.s("region"), place)
            })
            .await
        }
        "counter" => app.live.state.counter(a.s("name").unwrap_or(""), a.s("op").unwrap_or("inc"), a.num("step").unwrap_or(1.0), a.num("value")).map(|_| ()),
        "timer" => app.live.state.timer(
            a.s("name").unwrap_or(""),
            a.s("op").unwrap_or("toggle"),
            a.s("mode"),
            a.num("durationSec"),
            a.bool_("alertPc"),
            a.bool_("alertPhone"),
        ),
        "variable" => {
            let value = a.get("value").and_then(|v| match v {
                Value::String(s) => Some(s.clone()),
                Value::Number(n) => Some(n.to_string()),
                Value::Bool(b) => Some(b.to_string()),
                _ => None,
            });
            app.live.state.set_variable(a.s("name").unwrap_or(""), a.s("op").unwrap_or("set"), value.as_deref()).map(|_| ())
        }
        "if" => {
            if ctx.depth >= MAX_IF_DEPTH {
                return Err(tr!("Condizioni annidate troppo in profondità"));
            }
            let app2 = app.clone();
            let ok = blocking(move || Ok(app2.conditions.test_all(a2.get("conditions"), a2.s("match")))).await?;
            let next = if ok { a.get("then") } else { a.get("else") };
            if let Some(n) = next.filter(|n| n.is_object()) {
                if let Some(e) = execute(app, n, &ctx.deeper()).await {
                    return Err(e);
                }
            }
            Ok(())
        }
        "obs" => obs(app, a).await,
        "http" => {
            let r = app.http.send(a).await?;
            // Keys that show the state of the same device (e.g. a smart plug) refresh right away.
            app.poller.kick();
            if r.status >= 400 { Err(error_detail(&r)) } else { Ok(()) }
        }
        "sound" => app.sound.action(a).await,
        "twitch" => crate::live::twitch_action::run(app, a).await,
        "streamlabs" => app.streamlabs.action(&app.templating, a).await,
        "discord" => app.discord.run_action(a).await,
        "lightroom" => app.lightroom.run_action(a),
        "plugin" => app.plugins.run_action(a.s("plugin").unwrap_or(""), a.s("action").unwrap_or(""), a.obj("fields")).await,
        _ => Err(tr!("Azione non supportata: {0}", kind)),
    }
}

/// Runs the steps of a macro once, or up to the step where it is stopped. `held` follows the mouse
/// buttons pressed and not released by the steps.
async fn macro_round(app: &Arc<App>, steps: &[&Value], ctx: &Ctx, mut stop: Option<&mut Stop>, held: &mut Vec<String>) -> AResult<()> {
    for (i, step) in steps.iter().enumerate() {
        if stop.as_ref().is_some_and(|s| s.stopped()) {
            return Ok(());
        }
        if let Some(act) = step.get("action").filter(|x| x.is_object()) {
            if let Some(e) = execute(app, act, ctx).await {
                return Err(tr!("Passo {0}: {1}", i + 1, e));
            }
            if act.s("type") == Some("mouse") {
                let button = act.s("button").unwrap_or("left");
                match act.s("op") {
                    Some("down") => held.push(button.to_string()),
                    Some("up") => held.retain(|b| b != button),
                    _ => {}
                }
            }
        }
        let delay = Duration::from_millis(step.int("delayMs").unwrap_or(0).clamp(0, 60_000) as u64);
        match &mut stop {
            Some(s) => {
                s.sleep(delay).await;
            }
            None if !delay.is_zero() => tokio::time::sleep(delay).await,
            None => {}
        }
    }
    Ok(())
}

/// A macro interrupted halfway must not leave mouse buttons down.
async fn release_buttons(held: Vec<String>) {
    for b in held {
        let _ = blocking(move || input::mouse_button(&b, false)).await;
    }
}

fn launch(a: &Value) -> AResult<()> {
    let target = expand_env(a.s("target").unwrap_or("")).trim().trim_matches('"').to_string();
    if target.is_empty() {
        return Err(tr!("Nessun programma o indirizzo configurato"));
    }
    // "ifOpen": new (default) | focus | close. The process to check is "app", or the launched .exe.
    let if_open = a.s("ifOpen").unwrap_or("new");
    if if_open != "new" {
        let mut app = a.s("app").map(str::to_string).filter(|s| !s.trim().is_empty());
        if app.is_none() {
            app = platform::launched_app_name(&target);
        }
        if let Some(app) = app {
            if platform::handle_already_open(&app, if_open) {
                return Ok(());
            }
        }
    }
    let args = a.s("args").filter(|s| !s.trim().is_empty()).map(expand_env);
    let cwd = a.s("cwd").filter(|s| !s.trim().is_empty()).map(expand_env);
    platform::launch(&target, args.as_deref(), cwd.as_deref())
}

fn media(a: &Value) -> AResult<()> {
    let step = (a.num("step").unwrap_or(2.0).clamp(1.0, 50.0) / 100.0) as f32;
    let level = (a.num("level").unwrap_or(50.0).clamp(0.0, 100.0) / 100.0) as f32;
    let app = a.s("app").unwrap_or("");
    match a.s("command").unwrap_or("") {
        "playPause" => input::media_key(input::MediaKey::PlayPause),
        "next" => input::media_key(input::MediaKey::Next),
        "prev" => input::media_key(input::MediaKey::Prev),
        "stop" => input::media_key(input::MediaKey::Stop),
        "volUp" => audio::step_volume(step).map(|_| ()),
        "volDown" => audio::step_volume(-step).map(|_| ()),
        "volSet" => audio::set_volume(level),
        "mute" => audio::toggle_mute().map(|_| ()),
        "appVolUp" => audio::change_app(app, Some(step), None, false).map(|_| ()),
        "appVolDown" => audio::change_app(app, Some(-step), None, false).map(|_| ()),
        "appVolSet" => audio::change_app(app, None, Some(level), false).map(|_| ()),
        "appMute" => audio::change_app(app, None, None, true).map(|_| ()),
        "micMute" => audio::set_mic_mute(match a.s("mode") {
            Some("on") => Some(true),
            Some("off") => Some(false),
            _ => None,
        })
        .map(|_| ()),
        "output" => switch_output(a),
        _ => Err(tr!("Comando multimediale non valido")),
    }
}

/// devices = [{id, name}]: one device = select it, more = cycle through them.
fn switch_output(a: &Value) -> AResult<()> {
    let wanted: Vec<(String, String)> = a
        .arr("devices")
        .into_iter()
        .flatten()
        .map(|d| (d.s("id").unwrap_or("").to_string(), d.s("name").unwrap_or("").to_string()))
        .filter(|d| !d.0.is_empty())
        .collect();
    if wanted.is_empty() {
        return Err(tr!("Nessun dispositivo audio scelto"));
    }
    let available = audio::list_outputs();
    // Match by id, or by name if the id changed (device plugged into another port).
    let mut present: Vec<audio::AudioDevice> = Vec::new();
    for (id, name) in &wanted {
        if let Some(d) = available.iter().find(|x| &x.id == id).or_else(|| available.iter().find(|x| &x.name == name)) {
            if !present.iter().any(|p| p.id == d.id) {
                present.push(d.clone());
            }
        }
    }
    if present.is_empty() {
        return Err(tr!("Dispositivo non collegato: {0}", wanted[0].1));
    }
    let current = present.iter().position(|d| d.is_default);
    let next = &present[current.map(|c| (c + 1) % present.len()).unwrap_or(0)];
    audio::set_default_output(&next.id)
}

async fn mouse(a: &Value) -> AResult<()> {
    const MAX: i64 = 100_000;
    let op = a.s("op").unwrap_or("click").to_string();
    let button = a.s("button").unwrap_or("left").to_string();
    let x = a.int("x").map(|v| v.clamp(-MAX, MAX) as i32);
    let y = a.int("y").map(|v| v.clamp(-MAX, MAX) as i32);
    let a = a.clone();
    blocking(move || {
        let move_if_set = || match (x, y) {
            (Some(px), Some(py)) => input::move_cursor(px, py),
            _ => Ok(()),
        };
        match op.as_str() {
            "click" => {
                move_if_set()?;
                if x.is_some() {
                    std::thread::sleep(Duration::from_millis(20)); // let the target see the hover first
                }
                input::mouse_click(&button, a.int("count").unwrap_or(1).clamp(1, 3) as u32)
            }
            "down" => {
                move_if_set()?;
                input::mouse_button(&button, true)
            }
            "up" => {
                move_if_set()?;
                input::mouse_button(&button, false)
            }
            "move" => {
                if x.is_none() || y.is_none() {
                    return Err(tr!("Posizione del mouse non impostata"));
                }
                move_if_set()
            }
            "moveBy" => {
                let (cx, cy) = input::cursor_position()?;
                input::move_cursor(cx + a.int("dx").unwrap_or(0).clamp(-MAX, MAX) as i32, cy + a.int("dy").unwrap_or(0).clamp(-MAX, MAX) as i32)
            }
            "scroll" => {
                move_if_set()?;
                let amount = a.int("amount").unwrap_or(-3).clamp(-50, 50) as i32;
                if amount == 0 {
                    return Err(tr!("Scorrimento di 0 scatti"));
                }
                input::mouse_wheel(amount, a.bool_("horizontal").unwrap_or(false))
            }
            _ => Err(tr!("Operazione del mouse sconosciuta: {0}", op)),
        }
    })
    .await
}

async fn system(a: &Value) -> AResult<()> {
    let delay = a.int("delaySec").unwrap_or(0).clamp(0, 86400);
    let step = a.int("step").unwrap_or(10).clamp(1, 100) as i32;
    let cmd = a.s("command").unwrap_or("").to_string();
    let a = a.clone();
    match cmd.as_str() {
        "lock" => blocking(platform::lock).await,
        "sleep" => blocking(|| platform::sleep(false)).await,
        "hibernate" => blocking(|| platform::sleep(true)).await,
        "shutdown" => blocking(move || platform::shutdown(&format!("/s /t {delay}"))).await,
        "restart" => blocking(move || platform::shutdown(&format!("/r /t {delay}"))).await,
        "cancelShutdown" => blocking(|| platform::shutdown("/a")).await,
        "logoff" => blocking(platform::log_off).await,
        "screenshot" => {
            blocking(move || platform::screenshot(a.s("area").unwrap_or("all"), a.s("target").unwrap_or("file"), a.s("folder")).map(|_| ())).await
        }
        "snip" | "desktopNext" | "desktopPrev" | "desktopNew" | "desktopClose" | "taskView" | "showDesktop" => {
            blocking(move || platform::desktop_command(&cmd)).await
        }
        "brightnessUp" => blocking(move || platform::change_brightness(Some(step), None).map(|_| ())).await,
        "brightnessDown" => blocking(move || platform::change_brightness(Some(-step), None).map(|_| ())).await,
        "brightnessSet" => {
            let level = a.int("level").unwrap_or(50).clamp(0, 100) as i32;
            blocking(move || platform::change_brightness(None, Some(level)).map(|_| ())).await
        }
        _ => Err(tr!("Comando di sistema non valido")),
    }
}

async fn obs(app: &Arc<App>, a: &Value) -> AResult<()> {
    let scene = a.s("scene").unwrap_or("");
    let input = a.s("input").unwrap_or("");
    // Same action for OBS Studio and Streamlabs Desktop ("app": "slobs").
    if a.s("app") == Some("slobs") {
        return app.slobs.run_command(a.s("command").unwrap_or(""), scene, input).await;
    }
    let o = &app.obs;
    match a.s("command").unwrap_or("") {
        "streamToggle" => o.request("ToggleStream", None).await.map(|_| ()),
        "streamStart" => o.request("StartStream", None).await.map(|_| ()),
        "streamStop" => o.request("StopStream", None).await.map(|_| ()),
        "recordToggle" => o.request("ToggleRecord", None).await.map(|_| ()),
        "recordPause" => o.request("ToggleRecordPause", None).await.map(|_| ()),
        "replaySave" => o.request("SaveReplayBuffer", None).await.map(|_| ()),
        "replayToggle" => o.request("ToggleReplayBuffer", None).await.map(|_| ()),
        "virtualCam" => o.request("ToggleVirtualCam", None).await.map(|_| ()),
        "scene" => {
            if scene.is_empty() {
                return Err(tr!("Nessuna scena scelta"));
            }
            o.request("SetCurrentProgramScene", Some(json!({ "sceneName": scene }))).await.map(|_| ())
        }
        "muteToggle" => {
            if input.is_empty() {
                return Err(tr!("Nessuna sorgente audio scelta"));
            }
            o.request("ToggleInputMute", Some(json!({ "inputName": input }))).await.map(|_| ())
        }
        _ => Err(tr!("Comando OBS non valido")),
    }
}
