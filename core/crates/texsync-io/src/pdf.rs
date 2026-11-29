use std::io::{self, Write};
use std::ops::Range;
use std::path::Path;
use std::sync::Arc;

use krilla::document::Document;
use krilla::geom::Point;
use krilla::page::PageSettings;
use krilla::text::{Font, GlyphId, KrillaGlyph};

use crate::storage::{invalid, save_atomic};

pub struct PdfGlyph {
    pub id: u32,
    pub text: Range<usize>,
    pub advance: f32,
    pub offset_x: f32,
    pub offset_y: f32,
}

pub struct PdfLine<'a> {
    pub text: &'a str,
    pub x: f32,
    pub baseline: f32,
    pub glyphs: Vec<PdfGlyph>,
}

pub fn export_pdf<'a>(
    font: Arc<Vec<u8>>,
    width: f32,
    height: f32,
    font_size: f32,
    pages: impl Iterator<Item = impl Iterator<Item = PdfLine<'a>>>,
) -> io::Result<Vec<u8>> {
    let font = Font::new(font.into(), 0).ok_or_else(|| invalid("invalid PDF font"))?;
    let mut document = Document::new();
    for lines in pages {
        let size =
            PageSettings::from_wh(width, height).ok_or_else(|| invalid("invalid PDF page size"))?;
        let mut page = document.start_page_with(size);
        let mut surface = page.surface();
        for line in lines.filter(|line| !line.glyphs.is_empty()) {
            let glyphs = line
                .glyphs
                .into_iter()
                .map(|glyph| {
                    KrillaGlyph::new(
                        GlyphId::new(glyph.id),
                        glyph.advance,
                        glyph.offset_x,
                        glyph.offset_y,
                        0.0,
                        glyph.text,
                        None,
                    )
                })
                .collect::<Vec<_>>();
            surface.draw_glyphs(
                Point::from_xy(line.x, line.baseline),
                &glyphs,
                font.clone(),
                line.text,
                font_size,
                false,
            );
        }
        surface.finish();
    }
    document
        .finish()
        .map_err(|error| invalid(format!("{error:?}")))
}

pub fn save_pdf(path: &Path, bytes: &[u8]) -> io::Result<()> {
    if !path.is_absolute()
        || !path
            .extension()
            .and_then(|ext| ext.to_str())
            .is_some_and(|ext| ext.eq_ignore_ascii_case("pdf"))
    {
        return Err(invalid("expected an absolute .pdf path"));
    }
    save_atomic(path, |file| file.write_all(bytes))
}
