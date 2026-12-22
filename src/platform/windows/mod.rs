//! Windows implementation of the platform layer.

pub mod audio;
pub mod input;
mod integration;
mod process;
pub mod sysmon;
mod system;
mod window;
mod workspace;

pub use integration::*;
pub use system::*;
pub use window::*;
pub use workspace::*;

pub const OS: &str = "windows";

/// Nothing to check at start on Windows. Returns notices (title, text) to show the user.
pub fn startup_checks() -> Vec<(String, String)> {
    Vec::new()
}
