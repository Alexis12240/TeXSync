//! Resolves resources used by the document engine.

mod fonts;
pub use fonts::download_font;

/// Original LPPL distribution from CTAN, staged privately when a project needs it.
pub const TIKZ_CD_DISTRIBUTION: &[u8] = include_bytes!("../vendor/tikz-cd-1.0.zip");

use std::path::PathBuf;
use std::{env, fs, io};

/// Loads the regular Georgia face installed by Windows.
pub fn preview_font() -> io::Result<Vec<u8>> {
    let system = env::var_os("WINDIR").ok_or_else(|| {
        io::Error::new(
            io::ErrorKind::NotFound,
            "Windows font directory unavailable",
        )
    })?;
    fs::read(PathBuf::from(system).join("Fonts").join("georgia.ttf"))
}
