//! Geometry projected from the semantic document.

use texsync_ir::Document;

mod formula;
pub use formula::{MathDisplay, MathRun};
mod pdf;
pub use pdf::{
    FONT_SIZE, Figure, PAGE_HEIGHT, PAGE_WIDTH, PageBlock, PdfLayout, TableCell, layout_pdf,
    preview_formula,
};

pub struct TextRun<'doc> {
    pub text: &'doc str,
    pub x: f32,
    pub y: f32,
    pub width: f32,
}

pub fn layout_document(document: &Document, viewport_width: f32) -> TextRun<'_> {
    const MARGIN: f32 = 24.0;
    let margin = MARGIN.min(viewport_width / 4.0);

    TextRun {
        text: document.text(),
        x: margin,
        y: MARGIN,
        width: viewport_width - 2.0 * margin,
    }
}
