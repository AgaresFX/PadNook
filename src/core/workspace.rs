//! Workspaces: a set of programs, sites, files and folders opened together with one key, and the capture
//! of what is open on the PC right now (programs, Explorer folders, tabs of Chromium browsers).
//! An item is { kind: 'app'|'url'|'file'|'folder', target, args?, name?, app?, place? }:
//! place = { monitor, x, y, w, h, max? } is where its window goes (opened, or moved if already open);
//! app = the browser whose window a site's place belongs to.

use crate::platform::{self, Placement};
use crate::tr;
use crate::util::{AResult, JsonExt, expand_env};
use serde_json::{Value, json};
use std::collections::{BTreeMap, HashMap, HashSet};
use std::path::Path;
use std::time::{Duration, Instant};

/// How long to wait for the windows of the opened items before giving up on placing them.
const PLACE_TIMEOUT: Duration = Duration::from_secs(15);

/// A window to place: what to look for, and where.
struct Pending {
    kind: String,
    target: String,
    app: String,
    place: Placement,
    max: bool,
    /// Windows the app already had before the launch (the new one is another).
    before: HashSet<isize>,
}

/// Opens every item; with "skipOpen" (default on) leaves out what is already open. Items with a saved
/// position get their window moved there, whether just opened or already open.
pub fn run(a: &Value) -> AResult<()> {
    let items: Vec<&Value> = a.arr("items").into_iter().flatten().filter(|i| i.s("target").is_some_and(|t| !t.trim().is_empty())).collect();
    if items.is_empty() {
        return Err(tr!("Il workspace è vuoto"));
    }
    let skip = a.bool_("skipOpen").unwrap_or(true);
    let has = |k: &str| items.iter().any(|i| i.s("kind") == Some(k));
    let apps: HashSet<String> = if has("app") { platform::windowed_apps().into_iter().collect() } else { HashSet::new() };
    let folders: Vec<(String, isize)> = if has("folder") { platform::open_folder_windows() } else { Vec::new() };
    let urls: HashSet<String> = if skip && has("url") { browser_tabs().into_iter().map(|t| url_key(&t.1)).collect() } else { HashSet::new() };

    let mut failed = Vec::new();
    let mut pending: Vec<Pending> = Vec::new();
    let mut first = true;
    for item in items {
        let kind = item.s("kind").unwrap_or("app").to_string();
        let target = expand_env(item.s("target").unwrap_or("")).trim().trim_matches('"').to_string();
        let app = match kind.as_str() {
            "app" => platform::launched_app_name(&target).map(|n| platform::normalize_app(&n)).unwrap_or_default(),
            _ => item.s("app").map(platform::normalize_app).unwrap_or_default(),
        };
        let place = item.get("place").filter(|p| p.is_object()).map(|p| {
            (
                Placement {
                    monitor: p.int("monitor").unwrap_or(0) as i32,
                    x: p.int("x").unwrap_or(0) as i32,
                    y: p.int("y").unwrap_or(0) as i32,
                    w: p.int("w").map(|v| v as i32),
                    h: p.int("h").map(|v| v as i32),
                },
                p.bool_("max").unwrap_or(false),
            )
        });
        // The window that is already open, if any.
        let open: Option<Option<isize>> = match kind.as_str() {
            "app" if apps.contains(&app) => Some(platform::app_window_handles(&app).first().copied()),
            "folder" => folders.iter().find(|(p, _)| folder_key(p) == folder_key(&target)).map(|(_, h)| Some(*h)),
            "url" if urls.contains(&url_key(&target)) => Some(platform::app_window_handles(&app).first().copied()),
            _ => None,
        };
        if skip {
            if let Some(win) = open {
                if let (Some(h), Some((p, max))) = (win, place) {
                    let _ = platform::place_window(h, p, max);
                }
                continue;
            }
        }
        if !first {
            // A short pause keeps the windows in the order of the list.
            std::thread::sleep(Duration::from_millis(150));
        }
        first = false;
        let before: HashSet<isize> = if place.is_some() && !app.is_empty() { platform::app_window_handles(&app).into_iter().collect() } else { HashSet::new() };
        let args = item.s("args").filter(|s| !s.trim().is_empty()).map(expand_env);
        match platform::launch(&target, args.as_deref(), None) {
            Err(e) => failed.push(e),
            Ok(()) => {
                if let Some((place, max)) = place {
                    pending.push(Pending { kind, target, app, place, max, before });
                }
            }
        }
    }
    place_new_windows(pending);
    match failed.len() {
        0 => Ok(()),
        1 => Err(failed.remove(0)),
        n => Err(tr!("{0} elementi non aperti: {1}", n, failed[0])),
    }
}

/// Waits for the windows of the opened items and moves each to its place. A site goes in the window of
/// its browser (the tab opens in the existing one, if the browser is open).
fn place_new_windows(mut pending: Vec<Pending>) {
    let start = Instant::now();
    let mut placed: Vec<(isize, Placement, bool)> = Vec::new();
    while !pending.is_empty() && start.elapsed() < PLACE_TIMEOUT {
        std::thread::sleep(Duration::from_millis(500));
        let folders = if pending.iter().any(|p| p.kind == "folder") { platform::open_folder_windows() } else { Vec::new() };
        pending.retain(|p| {
            let win = match p.kind.as_str() {
                "folder" => folders.iter().find(|(f, _)| folder_key(f) == folder_key(&p.target)).map(|(_, h)| *h),
                _ if p.app.is_empty() => return false,
                "url" => platform::app_window_handles(&p.app).first().copied(),
                _ => platform::app_window_handles(&p.app).into_iter().find(|h| !p.before.contains(h)),
            };
            match win {
                Some(h) => {
                    let _ = platform::place_window(h, p.place, p.max);
                    placed.push((h, p.place, p.max));
                    false
                }
                None => true,
            }
        });
    }
    // Some programs move their window once more while they finish starting: place them again.
    if !placed.is_empty() {
        std::thread::sleep(Duration::from_millis(1200));
        for (h, p, max) in placed {
            let _ = platform::place_window(h, p, max);
        }
    }
}

fn place_json(h: isize) -> Option<Value> {
    let (p, max) = platform::window_placement(h)?;
    Some(json!({ "monitor": p.monitor, "x": p.x, "y": p.y, "w": p.w, "h": p.h, "max": max }))
}

/// Where the window of an item is now (for the editor's «usa la posizione attuale»): { place, app? }.
/// A site without a browser takes the first open Chromium browser.
pub fn current_place(item: &Value) -> Option<Value> {
    let target = expand_env(item.s("target").unwrap_or("")).trim().trim_matches('"').to_string();
    let mut app = item.s("app").filter(|a| !a.trim().is_empty()).map(str::to_string);
    let h = match item.s("kind").unwrap_or("app") {
        "folder" => platform::open_folder_windows().into_iter().find(|(p, _)| folder_key(p) == folder_key(&target)).map(|(_, h)| h),
        "app" => platform::launched_app_name(&target).and_then(|n| platform::app_window_handles(&n).first().copied()),
        _ => {
            if app.is_none() {
                app = platform::browser_data_dirs().into_iter().map(|(b, _)| b.to_string()).find(|b| !platform::app_window_handles(b).is_empty());
            }
            app.as_deref().and_then(|a| platform::app_window_handles(a).first().copied())
        }
    }?;
    Some(json!({ "place": place_json(h)?, "app": app }))
}

/// What is open now, as workspace items with the position of their window: programs first, then folders,
/// then browser tabs.
pub fn capture() -> Value {
    let tabs = browser_tabs();
    let tab_browsers: HashSet<&str> = tabs.iter().map(|t| t.0).collect();
    let me = platform::self_process_name().to_lowercase();
    let mut items = Vec::new();
    for (name, path) in platform::open_apps() {
        if name.is_empty()
            || name == me
            || tab_browsers.contains(name.as_str())
            || platform::is_shell_app(&name)
            || ["explorer", "applicationframehost", "textinputhost", "systemsettings"].contains(&name.as_str())
        {
            continue;
        }
        let label = Path::new(&path).file_stem().map(|s| s.to_string_lossy().to_string()).unwrap_or(name.clone());
        let mut item = json!({ "kind": "app", "target": path, "name": label });
        if let Some(p) = platform::app_window_handles(&name).first().and_then(|h| place_json(*h)) {
            item["place"] = p;
        }
        items.push(item);
    }
    let mut seen_folders = HashSet::new();
    for (f, h) in platform::open_folder_windows() {
        if !seen_folders.insert(folder_key(&f)) {
            continue;
        }
        let label = Path::new(&f).file_name().map(|s| s.to_string_lossy().to_string()).unwrap_or_else(|| f.clone());
        let mut item = json!({ "kind": "folder", "target": f, "name": label });
        if let Some(p) = place_json(h) {
            item["place"] = p;
        }
        items.push(item);
    }
    // Sites: the position of their browser's window (the frontmost one, if the browser has several).
    let browser_place: HashMap<&str, Option<Value>> =
        tab_browsers.iter().map(|b| (*b, platform::app_window_handles(b).first().and_then(|h| place_json(*h)))).collect();
    let mut seen = HashSet::new();
    for (browser, url, title) in tabs {
        if seen.insert(url_key(&url)) {
            let mut item = json!({ "kind": "url", "target": url, "name": title, "app": browser });
            if let Some(Some(p)) = browser_place.get(browser) {
                item["place"] = p.clone();
            }
            items.push(item);
        }
    }
    Value::Array(items)
}

fn folder_key(p: &str) -> String {
    p.trim().trim_end_matches(['\\', '/']).to_lowercase()
}

fn url_key(u: &str) -> String {
    u.trim().trim_end_matches('/').to_lowercase()
}

/// Web pages open in running Chromium browsers: (browser process, url, title).
fn browser_tabs() -> Vec<(&'static str, String, String)> {
    let running: HashSet<String> = platform::windowed_apps().into_iter().collect();
    let mut out = Vec::new();
    for (browser, data) in platform::browser_data_dirs() {
        if !running.contains(browser) {
            continue;
        }
        let Ok(profiles) = std::fs::read_dir(&data) else { continue };
        for p in profiles.flatten() {
            let Some(file) = newest_session(&p.path().join("Sessions")) else { continue };
            let Ok(bytes) = std::fs::read(&file) else { continue };
            out.extend(parse_session(&bytes).into_iter().map(|(u, t)| (browser, u, t)));
        }
    }
    out
}

fn newest_session(dir: &Path) -> Option<std::path::PathBuf> {
    std::fs::read_dir(dir)
        .ok()?
        .flatten()
        .filter(|e| e.file_name().to_string_lossy().starts_with("Session_"))
        .max_by_key(|e| e.metadata().and_then(|m| m.modified()).ok())
        .map(|e| e.path())
}

/// Reads a Chromium session file (SNSS): the page each open tab shows, in the order tabs were seen.
fn parse_session(d: &[u8]) -> Vec<(String, String)> {
    #[derive(Default)]
    struct Tab {
        window: i32,
        selected: Option<i32>,
        navs: BTreeMap<i32, (String, String)>,
    }
    fn tab<'a>(tabs: &'a mut HashMap<i32, Tab>, order: &mut Vec<i32>, id: i32) -> &'a mut Tab {
        tabs.entry(id).or_insert_with(|| {
            order.push(id);
            Tab { window: -1, ..Default::default() }
        })
    }
    let i32_at = |b: &[u8], o: usize| b.get(o..o + 4).map(|x| i32::from_le_bytes([x[0], x[1], x[2], x[3]]));
    if d.len() < 8 || &d[..4] != b"SNSS" {
        return Vec::new();
    }
    let mut tabs: HashMap<i32, Tab> = HashMap::new();
    let mut order: Vec<i32> = Vec::new();
    let mut closed_windows: HashSet<i32> = HashSet::new();
    let mut p = 8;
    while p + 2 <= d.len() {
        let size = u16::from_le_bytes([d[p], d[p + 1]]) as usize;
        p += 2;
        if size == 0 || p + size > d.len() {
            break;
        }
        let (id, b) = (d[p], &d[p + 1..p + size]);
        p += size;
        match id {
            // SetTabWindow: window id, tab id.
            0 => {
                if let (Some(w), Some(t)) = (i32_at(b, 0), i32_at(b, 4)) {
                    tab(&mut tabs, &mut order, t).window = w;
                }
            }
            // UpdateTabNavigation (pickle): size, tab id, index, url, title (UTF-16).
            6 => {
                let (Some(t), Some(i), Some(ulen)) = (i32_at(b, 4), i32_at(b, 8), i32_at(b, 12)) else { continue };
                let ulen = ulen.max(0) as usize;
                let Some(url) = b.get(16..16 + ulen).map(|u| String::from_utf8_lossy(u).to_string()) else { continue };
                let o = 16 + ulen.div_ceil(4) * 4;
                let title = i32_at(b, o)
                    .and_then(|n| b.get(o + 4..o + 4 + n.max(0) as usize * 2))
                    .map(|x| String::from_utf16_lossy(&x.chunks_exact(2).map(|c| u16::from_le_bytes([c[0], c[1]])).collect::<Vec<_>>()))
                    .unwrap_or_default();
                tab(&mut tabs, &mut order, t).navs.insert(i, (url, title));
            }
            // SetSelectedNavigationIndex: tab id, index.
            7 => {
                if let (Some(t), Some(i)) = (i32_at(b, 0), i32_at(b, 4)) {
                    tab(&mut tabs, &mut order, t).selected = Some(i);
                }
            }
            // TabClosed / WindowClosed.
            16 => {
                if let Some(t) = i32_at(b, 0) {
                    tabs.remove(&t);
                }
            }
            17 => {
                if let Some(w) = i32_at(b, 0) {
                    closed_windows.insert(w);
                }
            }
            _ => {}
        }
    }
    order
        .into_iter()
        .filter_map(|id| tabs.get(&id))
        .filter(|t| !closed_windows.contains(&t.window))
        .filter_map(|t| t.selected.and_then(|i| t.navs.get(&i)).or_else(|| t.navs.values().next_back()))
        .filter(|(u, _)| u.starts_with("http://") || u.starts_with("https://"))
        .map(|(u, t)| (u.clone(), if t.trim().is_empty() { u.clone() } else { t.clone() }))
        .collect()
}
