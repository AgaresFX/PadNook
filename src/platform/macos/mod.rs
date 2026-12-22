//! macOS implementation of the platform layer (Apple Silicon and Intel, macOS 12+).

pub mod audio;
#[macro_use]
pub mod ffi;
pub mod input;

/// PC monitor (GPU, network, disks): Windows only for now; the keys show "—" here.
pub mod sysmon {
    use crate::platform::GpuStats;
    pub fn gpu() -> Option<GpuStats> {
        None
    }
    pub fn net_rates() -> Option<(f64, f64)> {
        None
    }
    pub fn disk_usage(_drive: &str) -> Option<(f64, f64)> {
        None
    }
    pub fn cpu_temp() -> Option<f64> {
        None
    }
}
mod integration;
mod system;
mod window;

pub use integration::*;
pub use system::*;
pub use window::*;

/// What the webapp calls this host (it hides the options macOS lacks).
pub const OS: &str = "mac";

/// Asks for the Accessibility permission at start if it is missing (keys, mouse and windows need it).
/// Returns notices (title, text) to show the user: none on macOS, the system dialog says it all.
pub fn startup_checks() -> Vec<(String, String)> {
    if !input::is_trusted() {
        input::ask_trust();
    }
    Vec::new()
}

// Workspaces and the font list are Windows-only for now: these give empty lists.
pub fn font_families() -> Vec<String> {
    Vec::new()
}
pub fn open_apps() -> Vec<(String, String)> {
    Vec::new()
}
pub fn browser_data_dirs() -> Vec<(&'static str, std::path::PathBuf)> {
    Vec::new()
}
pub fn open_folder_windows() -> Vec<(String, isize)> {
    Vec::new()
}
pub fn app_window_handles(_app: &str) -> Vec<isize> {
    Vec::new()
}
pub fn window_placement(_handle: isize) -> Option<(crate::platform::Placement, bool)> {
    None
}
pub fn place_window(_handle: isize, _p: crate::platform::Placement, _maximized: bool) -> crate::util::AResult<()> {
    Ok(())
}
