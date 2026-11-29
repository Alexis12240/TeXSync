use std::borrow::Cow;
use std::io;
use std::ops::Range;
use std::sync::Arc;

use harfrust::{FontRef, GlyphBuffer, ShapeOptions, Shaper, ShaperData, UnicodeBuffer};
use read_fonts::TableProvider;
use texsync_ir::Formula;
use unicode_segmentation::UnicodeSegmentation;

pub const PAGE_WIDTH: f32 = 595.28;
pub const PAGE_HEIGHT: f32 = 841.89;
pub const FONT_SIZE: f32 = 12.0;
const MARGIN: f32 = 48.0;
const LINE_HEIGHT: f32 = 18.0;
const LINES_PER_PAGE: usize = ((PAGE_HEIGHT - 2.0 * MARGIN) / LINE_HEIGHT) as usize;
const MAX_TEXT_BYTES: usize = 1024 * 1024;

pub struct PdfLayout {
    pub font: Arc<Vec<u8>>,
    pub missing_glyphs: bool,
    lines: Vec<Line>,
    pictures: Vec<Picture>,
}

pub enum PageBlock<'a> {
    Figure(Figure<'a>),
    Equation(&'a Formula),
}

pub struct Figure<'a> {
    pub asset: usize,
    pub pixel_width: u32,
    pub pixel_height: u32,
    pub caption: &'a str,
}

pub struct Picture {
    pub page: usize,
    pub asset: usize,
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
}

pub struct Line {
    pub text: String,
    pub source: Range<usize>,
    pub width: f32,
    pub x: f32,
    pub baseline: f32,
    pub glyphs: Vec<Glyph>,
    editable: bool,
}

pub struct Glyph {
    pub id: u32,
    pub text: Range<usize>,
    pub advance: f32,
    pub offset_x: f32,
    pub offset_y: f32,
}

impl PdfLayout {
    pub fn pages(&self) -> impl ExactSizeIterator<Item = &[Line]> {
        self.lines.chunks(LINES_PER_PAGE)
    }

    pub fn page(&self, index: usize) -> Option<&[Line]> {
        let start = index.checked_mul(LINES_PER_PAGE)?;
        if start >= self.lines.len() {
            return None;
        }
        Some(&self.lines[start..(start + LINES_PER_PAGE).min(self.lines.len())])
    }

    pub fn pictures(&self, page: usize) -> impl Iterator<Item = &Picture> {
        self.pictures
            .iter()
            .filter(move |picture| picture.page == page)
    }

    pub fn drop_anchor(&self, page: usize, x: f32, y: f32) -> Option<usize> {
        if !(0.0..=PAGE_WIDTH).contains(&x) || !(0.0..=PAGE_HEIGHT).contains(&y) {
            return None;
        }
        let lines = self.page(page)?;
        let first_row = ((y - MARGIN) / LINE_HEIGHT).max(0.0) as usize;
        if let Some(line) = lines.iter().skip(first_row).find(|line| line.editable) {
            return Some(line.source.start);
        }
        lines
            .iter()
            .rev()
            .find(|line| line.editable)
            .map(|line| line.source.end)
            .or_else(|| {
                self.lines[..page * LINES_PER_PAGE]
                    .iter()
                    .rev()
                    .find(|line| line.editable)
                    .map(|line| line.source.end)
            })
            .or(Some(0))
    }

    pub fn hit(&self, page: usize, x: f32, y: f32) -> Option<&Line> {
        if !x.is_finite() || !y.is_finite() || y < MARGIN || x < MARGIN {
            return None;
        }
        let row = ((y - MARGIN) / LINE_HEIGHT) as usize;
        let line = self.page(page)?.get(row)?;
        (line.editable && x <= line.x + line.width.max(FONT_SIZE)).then_some(line)
    }
}

struct LineBuilder<'font> {
    shaper: Shaper<'font>,
    ascent: f32,
    relative_scale: f32,
}

impl LineBuilder<'_> {
    fn shape(&self, text: &str) -> GlyphBuffer {
        let mut input = UnicodeBuffer::new();
        input.push_str(text);
        input.guess_segment_properties();
        self.shaper.shape(input, ShapeOptions::new())
    }

    fn width(&self, output: &GlyphBuffer) -> f32 {
        output
            .glyph_positions()
            .iter()
            .map(|glyph| glyph.x_advance as f32)
            .sum::<f32>()
            * self.relative_scale
            * FONT_SIZE
    }

    fn line(&self, original: &str, source: Range<usize>, index: usize) -> Line {
        let text = display_text(original).into_owned();
        let shaped = self.shape(&text);
        let infos = shaped.glyph_infos();
        let mut boundaries = infos
            .iter()
            .map(|info| info.cluster as usize)
            .collect::<Vec<_>>();
        boundaries.push(text.len());
        boundaries.sort_unstable();
        boundaries.dedup();
        let glyphs = infos
            .iter()
            .zip(shaped.glyph_positions())
            .map(|(info, position)| {
                let start = info.cluster as usize;
                let next = boundaries[boundaries.partition_point(|&boundary| boundary <= start)];
                Glyph {
                    id: info.glyph_id,
                    text: start..next,
                    advance: position.x_advance as f32 * self.relative_scale,
                    offset_x: position.x_offset as f32 * self.relative_scale,
                    offset_y: position.y_offset as f32 * self.relative_scale,
                }
            })
            .collect();
        Line {
            text,
            source,
            width: self.width(&shaped),
            x: MARGIN,
            baseline: self.baseline(index),
            glyphs,
            editable: true,
        }
    }

    fn baseline(&self, index: usize) -> f32 {
        MARGIN + (index % LINES_PER_PAGE) as f32 * LINE_HEIGHT + self.ascent
    }

    fn paragraphs(&self, text: &str, mut offset: usize, lines: &mut Vec<Line>) {
        for paragraph in text.split('\n') {
            self.wrap(paragraph, offset, lines);
            offset += paragraph.len() + 1;
        }
    }

    fn reserve(&self, rows: usize, lines: &mut Vec<Line>) {
        lines.extend((0..rows).map(|_| Line {
            text: String::new(),
            source: 0..0,
            width: 0.0,
            x: MARGIN,
            baseline: 0.0,
            glyphs: Vec::new(),
            editable: false,
        }));
    }

    fn wrap(&self, paragraph: &str, offset: usize, lines: &mut Vec<Line>) {
        let mut start = 0;
        for (index, word) in paragraph.split_word_bound_indices() {
            let end = index + word.len();
            if self.fits(&paragraph[start..end]) {
                continue;
            }
            if index > start {
                lines.push(self.line(
                    &paragraph[start..index],
                    offset + start..offset + index,
                    lines.len(),
                ));
                start = index;
            }
            if self.fits(word) {
                continue;
            }
            for (local, grapheme) in word.grapheme_indices(true) {
                let boundary = index + local;
                if boundary > start && !self.fits(&paragraph[start..boundary + grapheme.len()]) {
                    lines.push(self.line(
                        &paragraph[start..boundary],
                        offset + start..offset + boundary,
                        lines.len(),
                    ));
                    start = boundary;
                }
            }
        }
        lines.push(self.line(
            &paragraph[start..],
            offset + start..offset + paragraph.len(),
            lines.len(),
        ));
    }

    fn equation(&self, formula: &Formula, lines: &mut Vec<Line>) -> io::Result<()> {
        let parts = match formula {
            Formula::Expression(expression) => vec![expression.clone()],
            Formula::Composition(atoms) => vec![
                texsync_ir::math_label(atoms)
                    .replace('ₚ', "[p]")
                    .replace('ᵢ', "[i]"),
            ],
            Formula::SquareRoot(radicand) => vec![format!("√({radicand})")],
            Formula::Fraction {
                numerator,
                denominator,
            } => {
                let width = [numerator, denominator]
                    .iter()
                    .map(|part| self.width(&self.shape(part)))
                    .fold(0.0_f32, f32::max);
                let stroke = if self
                    .shape("─")
                    .glyph_infos()
                    .iter()
                    .all(|glyph| glyph.glyph_id != 0)
                {
                    "─"
                } else {
                    "_"
                };
                let stroke_width = self.width(&self.shape(stroke)).max(1.0);
                let bar = stroke.repeat((width / stroke_width).ceil().max(1.0) as usize);
                vec![numerator.clone(), bar, denominator.clone()]
            }
        };
        let used = lines.len() % LINES_PER_PAGE;
        if used + parts.len() > LINES_PER_PAGE {
            self.reserve(LINES_PER_PAGE - used, lines);
        }
        for part in parts {
            if !self.fits(&part) {
                return Err(invalid("equation exceeds the page width"));
            }
            let mut line = self.line(&part, 0..0, lines.len());
            line.x = (PAGE_WIDTH - line.width) / 2.0;
            line.editable = false;
            lines.push(line);
        }
        Ok(())
    }

    fn fits(&self, text: &str) -> bool {
        text.len() <= 4096
            && self.width(&self.shape(&display_text(text))) <= PAGE_WIDTH - 2.0 * MARGIN
    }
}

pub fn layout_pdf(text: &str, blocks: &[(usize, PageBlock<'_>)]) -> io::Result<PdfLayout> {
    if text.len() > MAX_TEXT_BYTES {
        return Err(invalid("document exceeds the PDF layout size limit"));
    }
    let font = Arc::new(texsync_pkg::preview_font()?);
    let shaping_font = FontRef::new(&font).map_err(|_| invalid("invalid preview font"))?;
    let permissions = shaping_font
        .os2()
        .map_err(|_| invalid("unknown font embedding permissions"))?
        .fs_type();
    const RESTRICTED_OR_NO_SUBSETTING_OR_BITMAP_ONLY: u16 = 0x0302;
    if permissions & RESTRICTED_OR_NO_SUBSETTING_OR_BITMAP_ONLY != 0 {
        return Err(invalid("preview font does not permit PDF embedding"));
    }
    let ascent = shaping_font
        .hhea()
        .map_err(|_| invalid("missing font metrics"))?
        .ascender()
        .to_i16();
    let data = ShaperData::new(&shaping_font);
    let shaper = data.shaper(&shaping_font).build();
    let relative_scale = 1.0 / shaper.units_per_em() as f32;
    let builder = LineBuilder {
        shaper,
        ascent: (f32::from(ascent) * relative_scale * FONT_SIZE).min(LINE_HEIGHT),
        relative_scale,
    };
    let mut lines = Vec::new();
    let mut pictures = Vec::new();
    let mut offset = 0;
    for (position, block) in blocks {
        let before = text
            .get(offset..*position)
            .ok_or_else(|| invalid("invalid block position"))?;
        if !before.is_empty() {
            builder.paragraphs(before, offset, &mut lines);
        }
        offset = *position;
        let figure = match block {
            PageBlock::Figure(figure) => figure,
            PageBlock::Equation(formula) => {
                builder.equation(formula, &mut lines)?;
                continue;
            }
        };
        let width = figure.pixel_width as f32;
        let height = figure.pixel_height as f32;
        if width == 0.0 || height == 0.0 {
            return Err(invalid("invalid figure dimensions"));
        }
        let scale = (360.0 / width).min(252.0 / height);
        let (width, height) = (width * scale, height * scale);
        let rows = ((height + 7.0) / LINE_HEIGHT).ceil() as usize;
        let mut caption = Vec::new();
        builder.wrap(figure.caption, 0, &mut caption);
        if rows + caption.len() > LINES_PER_PAGE {
            return Err(invalid("figure and caption exceed the page height"));
        }
        let used = lines.len() % LINES_PER_PAGE;
        if used != 0 && used + rows + caption.len() > LINES_PER_PAGE {
            builder.reserve(LINES_PER_PAGE - used, &mut lines);
        }
        pictures.push(Picture {
            page: lines.len() / LINES_PER_PAGE,
            asset: figure.asset,
            x: (PAGE_WIDTH - width) / 2.0,
            y: MARGIN + (lines.len() % LINES_PER_PAGE) as f32 * LINE_HEIGHT,
            width,
            height,
        });
        builder.reserve(rows, &mut lines);
        for mut line in caption {
            line.editable = false;
            line.x = (PAGE_WIDTH - line.width) / 2.0;
            line.baseline = builder.baseline(lines.len());
            lines.push(line);
        }
    }
    if offset < text.len() || lines.is_empty() {
        builder.paragraphs(&text[offset..], offset, &mut lines);
    }
    let missing_glyphs = lines
        .iter()
        .any(|line| line.glyphs.iter().any(|glyph| glyph.id == 0));
    Ok(PdfLayout {
        font,
        lines,
        pictures,
        missing_glyphs,
    })
}

fn display_text(text: &str) -> Cow<'_, str> {
    if text.contains('\t') {
        Cow::Owned(text.replace('\t', "    "))
    } else {
        Cow::Borrowed(text)
    }
}

fn invalid(message: &'static str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidData, message)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn wraps_and_paginates_with_valid_source_ranges() {
        let paragraph = "Ingeniería acústica y medición ".repeat(12);
        let text = (paragraph + "\n").repeat(60);
        let layout = layout_pdf(&text, &[]).unwrap();
        assert!(layout.pages().len() > 1);
        for line in &layout.lines {
            assert_eq!(line.text, text[line.source.clone()]);
            assert!(line.width <= PAGE_WIDTH - 2.0 * MARGIN + 0.01);
        }
        let hit = layout.hit(0, MARGIN + 3.0, MARGIN + 2.0).unwrap();
        assert_eq!(hit.source.start, 0);
        assert!(layout.hit(0, MARGIN - 1.0, MARGIN + 2.0).is_none());
        assert!(layout.hit(999, MARGIN + 3.0, MARGIN + 2.0).is_none());
    }
}
