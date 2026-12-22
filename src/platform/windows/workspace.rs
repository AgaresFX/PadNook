//! What workspaces and the font picker need from Windows: installed font families, the programs with a
//! window open, the folders open in Explorer and where Chromium browsers keep their sessions.

use super::process::{name_of, path_of};
use std::collections::BTreeSet;
use std::path::PathBuf;
use windows::Win32::Foundation::LPARAM;
use windows::Win32::Graphics::Gdi::*;

/// Font families installed on the PC, sorted, without the vertical "@" variants.
pub fn font_families() -> Vec<String> {
    unsafe extern "system" fn cb(lf: *const LOGFONTW, _tm: *const TEXTMETRICW, _kind: u32, l: LPARAM) -> i32 {
        let set = unsafe { &mut *(l.0 as *mut BTreeSet<String>) };
        let face = unsafe { &(*lf).lfFaceName };
        let len = face.iter().position(|&c| c == 0).unwrap_or(face.len());
        let name = String::from_utf16_lossy(&face[..len]);
        if !name.is_empty() && !name.starts_with('@') {
            set.insert(name);
        }
        1
    }
    let mut set = BTreeSet::new();
    unsafe {
        let hdc = GetDC(None);
        let lf = LOGFONTW { lfCharSet: DEFAULT_CHARSET, ..Default::default() };
        EnumFontFamiliesExW(hdc, &lf, Some(cb), LPARAM(&mut set as *mut _ as isize), 0);
        ReleaseDC(None, hdc);
    }
    set.into_iter().collect()
}

/// Programs with a visible window: (process name, full .exe path), without duplicates.
pub fn open_apps() -> Vec<(String, String)> {
    let mut seen = BTreeSet::new();
    let mut out = Vec::new();
    for (pid, _) in super::app_window_pids() {
        let Some(path) = path_of(pid) else { continue };
        if seen.insert(path.to_lowercase()) {
            out.push((name_of(pid), path));
        }
    }
    out
}

/// Explorer windows: (folder path, window handle); real folders only, no "This PC" or other virtual ones.
pub fn open_folder_windows() -> Vec<(String, isize)> {
    let script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8; \
        (New-Object -ComObject Shell.Application).Windows() | ForEach-Object { try { '' + $_.HWND + '|' + $_.Document.Folder.Self.Path } catch {} }";
    super::system::powershell(script)
        .map(|out| {
            out.lines()
                .filter_map(|l| l.trim().split_once('|'))
                .filter(|(_, p)| !p.is_empty() && !p.starts_with("::") && std::path::Path::new(p).is_dir())
                .filter_map(|(h, p)| Some((p.to_string(), h.trim().parse::<i64>().ok()? as isize)))
                .collect()
        })
        .unwrap_or_default()
}

/// Chromium browsers: (process name, "User Data" folder).
pub fn browser_data_dirs() -> Vec<(&'static str, PathBuf)> {
    let Some(local) = dirs::data_local_dir() else { return Vec::new() };
    [
        ("brave", "BraveSoftware\\Brave-Browser\\User Data"),
        ("chrome", "Google\\Chrome\\User Data"),
        ("msedge", "Microsoft\\Edge\\User Data"),
        ("vivaldi", "Vivaldi\\User Data"),
    ]
    .into_iter()
    .map(|(n, p)| (n, local.join(p)))
    .filter(|(_, p)| p.is_dir())
    .collect()
}
