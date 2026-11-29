//! Converts document formats at the boundary of the semantic model.

use std::io;
use std::path::Path;

mod docx;
mod office;
mod pptx;

pub use docx::{export_docx, save_docx};

pub fn import_office_text(path: &Path) -> io::Result<String> {
    if !path.is_absolute() {
        return Err(office::invalid("expected an absolute Office file path"));
    }
    match path.extension().and_then(|ext| ext.to_str()) {
        Some(ext) if ext.eq_ignore_ascii_case("docx") => docx::import_docx(path),
        Some(ext) if ext.eq_ignore_ascii_case("pptx") => pptx::import_pptx(path),
        _ => Err(office::invalid("expected a .docx or .pptx file")),
    }
}
