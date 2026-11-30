use std::io::{self, Cursor};

use image::{ImageFormat, ImageReader, Limits};

use crate::storage::invalid;

/// Insets measured in percent from each edge, in left/top/right/bottom order.
pub fn crop_figure(bytes: &[u8], [left, top, right, bottom]: [u32; 4]) -> io::Result<Vec<u8>> {
    if left.saturating_add(right) >= 100 || top.saturating_add(bottom) >= 100 {
        return Err(invalid("crop must leave part of the image"));
    }
    let mut reader = ImageReader::new(Cursor::new(bytes)).with_guessed_format()?;
    let mut limits = Limits::default();
    limits.max_image_width = Some(8192);
    limits.max_image_height = Some(8192);
    limits.max_alloc = Some(160 * 1024 * 1024);
    reader.limits(limits);
    let image = reader.decode().map_err(invalid)?;
    let (width, height) = (image.width(), image.height());
    let x = width * left / 100;
    let y = height * top / 100;
    let crop_width = width - x - width * right / 100;
    let crop_height = height - y - height * bottom / 100;
    let mut output = Cursor::new(Vec::new());
    image
        .crop_imm(x, y, crop_width, crop_height)
        .write_to(&mut output, ImageFormat::Png)
        .map_err(invalid)?;
    Ok(output.into_inner())
}

pub fn valid_trim(bytes: &[u8], crop: texsync_ir::FigureCrop) -> bool {
    ImageReader::new(Cursor::new(bytes))
        .with_guessed_format()
        .ok()
        .and_then(|reader| reader.into_dimensions().ok())
        .is_some_and(|(width, height)| {
            crop.left.saturating_add(crop.right) < width
                && crop.top.saturating_add(crop.bottom) < height
        })
}

pub fn render_word_shape(shape: texsync_ir::VisualShape) -> io::Result<Vec<u8>> {
    use texsync_ir::VisualShape::{Ellipse, None, Rectangle, Triangle};
    let image = image::RgbaImage::from_fn(192, 110, |x, y| {
        let (a, b) = ((f64::from(x) - 95.5) / 94., (f64::from(y) - 54.5) / 53.);
        let inside = match shape {
            None => false,
            Rectangle => a.abs() <= 1. && b.abs() <= 1.,
            Ellipse => a * a + b * b <= 1.,
            Triangle => b.abs() <= 1. && a.abs() <= (b + 1.) / 2.,
        };
        image::Rgba([49, 111, 198, if inside { 255 } else { 0 }])
    });
    let mut output = Cursor::new(Vec::new());
    image
        .write_to(&mut output, ImageFormat::Png)
        .map_err(invalid)?;
    Ok(output.into_inner())
}
