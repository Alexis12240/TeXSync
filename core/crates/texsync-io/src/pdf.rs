use std::io::{self, Write};
use std::ops::Range;
use std::path::Path;
use std::sync::Arc;

use krilla::document::Document;
use krilla::geom::{PathBuilder, Point, Rect, Size, Transform};
use krilla::image::Image;
use krilla::page::PageSettings;
use krilla::text::{Font, GlyphId, KrillaGlyph};
use texsync_ir::{AcademicBlock, ImageFormat};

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
    pub font_size: f32,
    pub glyphs: Vec<PdfGlyph>,
}

pub struct PdfRaster(Image);

impl PdfRaster {
    pub fn from_bytes(bytes: &[u8]) -> io::Result<Self> {
        let data = bytes.to_vec().into();
        let image = match AcademicBlock::image_format(bytes) {
            Some(ImageFormat::Png) => Image::from_png(data, true),
            Some(ImageFormat::Jpeg) => Image::from_jpeg(data, true),
            None => return Err(invalid("expected a PNG or JPEG figure")),
        }
        .map_err(invalid)?;
        let (width, height) = image.size();
        if width == 0 || height == 0 || u64::from(width) * u64::from(height) > 40_000_000 {
            return Err(invalid("figure exceeds the PDF image size limit"));
        }
        Ok(Self(image))
    }

    pub fn size(&self) -> (u32, u32) {
        self.0.size()
    }
}

pub struct PdfPicture<'a> {
    pub image: &'a PdfRaster,
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
}

pub fn export_pdf<'a>(
    font: Arc<Vec<u8>>,
    width: f32,
    height: f32,
    pages: impl Iterator<
        Item = (
            impl Iterator<Item = PdfLine<'a>>,
            impl Iterator<Item = PdfPicture<'a>>,
            impl Iterator<Item = [f32; 4]>,
        ),
    >,
) -> io::Result<Vec<u8>> {
    let font = Font::new(font.into(), 0).ok_or_else(|| invalid("invalid PDF font"))?;
    let mut document = Document::new();
    for (lines, pictures, cells) in pages {
        let size =
            PageSettings::from_wh(width, height).ok_or_else(|| invalid("invalid PDF page size"))?;
        let mut page = document.start_page_with(size);
        let mut surface = page.surface();
        for picture in pictures {
            let size = Size::from_wh(picture.width, picture.height)
                .ok_or_else(|| invalid("invalid figure dimensions"))?;
            surface.push_transform(&Transform::from_translate(picture.x, picture.y));
            surface.draw_image(picture.image.0.clone(), size);
            surface.pop();
        }
        let mut path = PathBuilder::new();
        for [x, y, width, height] in cells {
            for rect in [
                [x, y, width, 0.45],
                [x, y + height, width, 0.45],
                [x, y, 0.45, height],
                [x + width, y, 0.45, height],
            ] {
                if let Some(rect) = Rect::from_xywh(rect[0], rect[1], rect[2], rect[3]) {
                    path.push_rect(rect);
                }
            }
        }
        if let Some(path) = path.finish() {
            surface.draw_path(&path);
        }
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
                line.font_size,
                false,
            );
        }
        surface.finish();
    }
    document
        .finish()
        .map_err(|error| invalid(format!("{error:?}")))
}

pub(crate) fn missing_picture() -> io::Result<Vec<u8>> {
    let mut document = Document::new();
    let mut page = document.start_page_with(PageSettings::from_wh(640.0, 420.0).unwrap());
    let mut surface = page.surface();
    let mut path = PathBuilder::new();
    for (x, y, w, h) in [
        (0.0, 0.0, 640.0, 3.0),
        (0.0, 417.0, 640.0, 3.0),
        (0.0, 3.0, 3.0, 414.0),
        (637.0, 3.0, 3.0, 414.0),
        (235.0, 209.0, 170.0, 2.0),
    ] {
        path.push_rect(Rect::from_xywh(x, y, w, h).unwrap());
    }
    surface.draw_path(&path.finish().unwrap());
    surface.finish();
    page.finish();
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
