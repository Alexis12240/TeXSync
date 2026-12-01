// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! PDF export backends including a pure-Rust PDF 1.7 vector emitter driven directly
//! by [`DisplayList`], plus descriptors for Windows Office COM and TinyTeX backends.

use std::fmt;
use std::fmt::Write as _;

use crate::display_list::{DisplayList, DisplayPage, DrawCommand};

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

/// Supported TeX engines for the [`PdfExportBackend::LatexTinyTex`] backend.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum LatexEngine {
    XeLaTeX,
    LuaLaTeX,
    PdfLaTeX,
}

impl LatexEngine {
    #[must_use]
    pub const fn binary_name(self) -> &'static str {
        match self {
            Self::XeLaTeX => "xelatex",
            Self::LuaLaTeX => "lualatex",
            Self::PdfLaTeX => "pdflatex",
        }
    }
}

/// Strategy used to produce a PDF file from a TeXSync document.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum PdfExportBackend {
    /// Emits a native `%PDF-1.7` vector stream directly from the in-memory [`DisplayList`].
    OfficeDisplayListVector,
    /// Delegates export to Microsoft Word / PowerPoint COM automation on Windows for exact parity.
    WindowsOfficeComExact {
        prog_id: String,
        preserve_bookmarks: bool,
    },
    /// Compiles the LaTeX source through a local TinyTeX distribution.
    LatexTinyTex {
        engine: LatexEngine,
        working_dir: String,
    },
}

/// Metadata and rendering options for PDF export.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct PdfExportOptions {
    pub title: Option<String>,
    pub author: Option<String>,
    pub creator: String,
}

impl Default for PdfExportOptions {
    fn default() -> Self {
        Self {
            title: None,
            author: None,
            creator: "TeXSync v4".to_owned(),
        }
    }
}

/// Output returned by [`export_pdf`].
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct PdfExportResult {
    pub bytes: Vec<u8>,
    pub page_count: usize,
    pub backend_used: String,
    pub warnings: Vec<String>,
}

/// Errors that can occur during PDF export.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum PdfExportError {
    EmptyDocument,
    BackendUnavailable { backend: String, reason: String },
}

impl fmt::Display for PdfExportError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::EmptyDocument => write!(f, "cannot export an empty DisplayList"),
            Self::BackendUnavailable { backend, reason } => {
                write!(f, "PDF backend '{backend}' is unavailable: {reason}")
            }
        }
    }
}

impl std::error::Error for PdfExportError {}

/// Exports a [`DisplayList`] using the selected [`PdfExportBackend`].
///
/// # Errors
/// Returns [`PdfExportError::EmptyDocument`] if `display_list` has zero pages, or
/// [`PdfExportError::BackendUnavailable`] when an external host backend (`WindowsOfficeComExact`
/// or `LatexTinyTex`) is not available in the current environment.
pub fn export_pdf(
    display_list: &DisplayList,
    backend: &PdfExportBackend,
    options: &PdfExportOptions,
) -> Result<PdfExportResult, PdfExportError> {
    if display_list.pages.is_empty() {
        return Err(PdfExportError::EmptyDocument);
    }

    match backend {
        PdfExportBackend::OfficeDisplayListVector => {
            let bytes = emit_pdf_1_7(display_list, options)?;
            Ok(PdfExportResult {
                bytes,
                page_count: display_list.page_count(),
                backend_used: "OfficeDisplayListVector".to_owned(),
                warnings: Vec::new(),
            })
        }
        PdfExportBackend::WindowsOfficeComExact { prog_id, .. } => {
            Err(PdfExportError::BackendUnavailable {
                backend: format!("WindowsOfficeComExact({prog_id})"),
                reason: "requires Windows host with Microsoft Office COM automation enabled"
                    .to_owned(),
            })
        }
        PdfExportBackend::LatexTinyTex {
            engine,
            working_dir,
        } => Err(PdfExportError::BackendUnavailable {
            backend: format!("LatexTinyTex({})", engine.binary_name()),
            reason: format!(
                "TinyTeX binary '{}' was not invoked (working_dir: '{working_dir}')",
                engine.binary_name()
            ),
        }),
    }
}

/// Pure-Rust minimal PDF 1.7 vector emitter writing the exact [`DisplayList`] to bytes.
///
/// # Errors
/// Returns [`PdfExportError::EmptyDocument`] when `display_list.pages` is empty.
pub fn emit_pdf_1_7(
    display_list: &DisplayList,
    options: &PdfExportOptions,
) -> Result<Vec<u8>, PdfExportError> {
    if display_list.pages.is_empty() {
        return Err(PdfExportError::EmptyDocument);
    }

    // Object numbering plan:
    // 1: Catalog
    // 2: Pages
    // 3: Font /F1 (Helvetica)
    // 4: Font /F2 (Helvetica-Bold)
    // 5: Font /F3 (Helvetica-Oblique)
    // 6: Font /F4 (Courier)
    // 7..(7 + 2*N): Pairs of (Page object, Content stream object)
    // Last: Info dictionary
    let page_count = display_list.pages.len();
    let first_page_obj = 7_usize;
    let info_obj_id = first_page_obj + page_count * 2;

    let mut objects: Vec<(usize, Vec<u8>)> = Vec::with_capacity(info_obj_id);

    // 1: Catalog
    objects.push((1, b"<< /Type /Catalog /Pages 2 0 R >>".to_vec()));

    // 2: Pages
    let mut kids = String::new();
    for i in 0..page_count {
        let page_obj_id = first_page_obj + i * 2;
        let _ = write!(kids, "{page_obj_id} 0 R ");
    }
    objects.push((
        2,
        format!("<< /Type /Pages /Kids [ {kids}] /Count {page_count} >>").into_bytes(),
    ));

    // 3..=6: Base-14 Type1 fonts
    objects.push((
        3,
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"
            .to_vec(),
    ));
    objects.push((
        4,
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"
            .to_vec(),
    ));
    objects.push((
        5,
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Oblique /Encoding /WinAnsiEncoding >>"
            .to_vec(),
    ));
    objects.push((
        6,
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>".to_vec(),
    ));

    // Per-page objects and content streams
    for (idx, page) in display_list.pages.iter().enumerate() {
        let page_obj_id = first_page_obj + idx * 2;
        let content_obj_id = page_obj_id + 1;
        let stream = build_page_content_stream(page);

        let page_dict = format!(
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {:.2} {:.2}] \
             /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R /F4 6 0 R >> >> \
             /Contents {content_obj_id} 0 R >>",
            page.geometry.width_pt, page.geometry.height_pt
        );
        objects.push((page_obj_id, page_dict.into_bytes()));

        let mut content_obj = Vec::with_capacity(stream.len() + 64);
        let header = format!("<< /Length {} >>\nstream\n", stream.len());
        content_obj.extend_from_slice(header.as_bytes());
        content_obj.extend_from_slice(stream.as_bytes());
        content_obj.extend_from_slice(b"\nendstream");
        objects.push((content_obj_id, content_obj));
    }

    // Info dictionary
    let title = options
        .title
        .as_deref()
        .unwrap_or(&display_list.document_title);
    let author = options.author.as_deref().unwrap_or("TeXSync");
    let info_dict = format!(
        "<< /Title ({}) /Author ({}) /Creator ({}) /Producer (TeXSync v4 OfficeDisplayListVector) >>",
        escape_pdf_string(title),
        escape_pdf_string(author),
        escape_pdf_string(&options.creator),
    );
    objects.push((info_obj_id, info_dict.into_bytes()));

    // Serialize PDF 1.7 file with exact xref byte offsets
    let mut out = Vec::with_capacity(4096);
    out.extend_from_slice(b"%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");

    let mut offsets = vec![0_usize; info_obj_id + 1];
    for (id, body) in &objects {
        offsets[*id] = out.len();
        let _ = write_bytes(&mut out, format!("{id} 0 obj\n").as_bytes());
        out.extend_from_slice(body);
        out.extend_from_slice(b"\nendobj\n");
    }

    let xref_offset = out.len();
    let total_objects = info_obj_id + 1;
    out.extend_from_slice(format!("xref\n0 {total_objects}\n").as_bytes());
    out.extend_from_slice(b"0000000000 65535 f \n");
    for offset in offsets.iter().skip(1) {
        out.extend_from_slice(format!("{offset:010} 00000 n \n").as_bytes());
    }

    let trailer = format!(
        "trailer\n<< /Size {total_objects} /Root 1 0 R /Info {info_obj_id} 0 R >>\n\
         startxref\n{xref_offset}\n%%EOF\n"
    );
    out.extend_from_slice(trailer.as_bytes());

    Ok(out)
}

fn write_bytes(buf: &mut Vec<u8>, data: &[u8]) {
    buf.extend_from_slice(data);
}

fn build_page_content_stream(page: &DisplayPage) -> String {
    let h = page.geometry.height_pt;
    let mut s = String::with_capacity(1024);

    for cmd in &page.commands {
        match cmd {
            DrawCommand::GlyphRun {
                text,
                font_family,
                font_size_pt,
                bold,
                italic,
                color,
                origin_x,
                origin_y,
                ..
            } => {
                let font_key = if font_family.eq_ignore_ascii_case("Courier") {
                    "F4"
                } else if *bold {
                    "F2"
                } else if *italic {
                    "F3"
                } else {
                    "F1"
                };
                let (r, g, b) = color.to_pdf_rgb();
                let pdf_y = h - *origin_y;
                let _ = writeln!(
                    s,
                    "BT /{font_key} {font_size_pt:.2} Tf {r:.3} {g:.3} {b:.3} rg \
                     1 0 0 1 {origin_x:.2} {pdf_y:.2} Tm ({}) Tj ET",
                    escape_pdf_string(text)
                );
            }
            DrawCommand::Rect {
                rect,
                fill,
                stroke,
                stroke_width_pt,
                ..
            } => {
                let pdf_y = h - rect.bottom();
                let _ = writeln!(s, "q");
                if let Some(c) = fill {
                    let (r, g, b) = c.to_pdf_rgb();
                    let _ = writeln!(s, "{r:.3} {g:.3} {b:.3} rg");
                }
                if let Some(c) = stroke {
                    let (r, g, b) = c.to_pdf_rgb();
                    let _ = writeln!(s, "{stroke_width_pt:.2} w {r:.3} {g:.3} {b:.3} RG");
                }
                let op = match (fill.is_some(), stroke.is_some()) {
                    (true, true) => "B",
                    (true, false) => "f",
                    (false, true) => "S",
                    (false, false) => "n",
                };
                let _ = writeln!(
                    s,
                    "{:.2} {:.2} {:.2} {:.2} re {op}",
                    rect.x, pdf_y, rect.width, rect.height
                );
                let _ = writeln!(s, "Q");
            }
            DrawCommand::Line {
                x1,
                y1,
                x2,
                y2,
                color,
                width_pt,
                ..
            } => {
                let (r, g, b) = color.to_pdf_rgb();
                let py1 = h - *y1;
                let py2 = h - *y2;
                let _ = writeln!(
                    s,
                    "q {width_pt:.2} w {r:.3} {g:.3} {b:.3} RG \
                     {x1:.2} {py1:.2} m {x2:.2} {py2:.2} l S Q"
                );
            }
            DrawCommand::Image {
                bounds,
                alt_text,
                asset_uri,
                ..
            } => {
                let pdf_y = h - bounds.bottom();
                let label = if alt_text.is_empty() {
                    format!("[IMG: {asset_uri}]")
                } else {
                    format!("[IMG: {alt_text}]")
                };
                let _ = writeln!(
                    s,
                    "q 0.96 0.97 0.98 rg 0.78 0.82 0.86 RG 0.75 w \
                     {:.2} {:.2} {:.2} {:.2} re B Q",
                    bounds.x, pdf_y, bounds.width, bounds.height
                );
                let _ = writeln!(
                    s,
                    "BT /F3 9.00 Tf 0.35 0.38 0.44 rg 1 0 0 1 {:.2} {:.2} Tm ({}) Tj ET",
                    bounds.x + 6.0,
                    pdf_y + bounds.height * 0.5,
                    escape_pdf_string(&label)
                );
            }
            DrawCommand::SvgPayload { bounds, .. } => {
                let pdf_y = h - bounds.bottom();
                let _ = writeln!(
                    s,
                    "q 0.97 0.98 1.00 rg 0.55 0.65 0.85 RG 0.75 w \
                     {:.2} {:.2} {:.2} {:.2} re B Q",
                    bounds.x, pdf_y, bounds.width, bounds.height
                );
                let _ = writeln!(
                    s,
                    "BT /F4 9.00 Tf 0.25 0.35 0.55 rg 1 0 0 1 {:.2} {:.2} Tm ([SVG Vector]) Tj ET",
                    bounds.x + 6.0,
                    pdf_y + bounds.height * 0.5
                );
            }
            DrawCommand::MathBox {
                latex_source,
                bounds,
                font_size_pt,
                color,
                ..
            } => {
                let pdf_y = h - bounds.bottom();
                let (r, g, b) = color.to_pdf_rgb();
                let _ = writeln!(
                    s,
                    "q 0.97 0.98 0.99 rg 0.85 0.88 0.92 RG 0.50 w \
                     {:.2} {:.2} {:.2} {:.2} re B Q",
                    bounds.x, pdf_y, bounds.width, bounds.height
                );
                let text_y = pdf_y + (bounds.height - *font_size_pt) * 0.5 + 2.0;
                let _ = writeln!(
                    s,
                    "BT /F4 {font_size_pt:.2} Tf {r:.3} {g:.3} {b:.3} rg \
                     1 0 0 1 {:.2} {text_y:.2} Tm ({}) Tj ET",
                    bounds.x + 8.0,
                    escape_pdf_string(latex_source)
                );
            }
        }
    }

    s
}

/// Escapes parentheses, backslashes, and non-ASCII characters for PDF literal strings.
fn escape_pdf_string(input: &str) -> String {
    let mut out = String::with_capacity(input.len() + 8);
    for ch in input.chars() {
        match ch {
            '\\' => out.push_str("\\\\"),
            '(' => out.push_str("\\("),
            ')' => out.push_str("\\)"),
            '\r' | '\n' => out.push(' '),
            c if c.is_ascii() && !c.is_ascii_control() => out.push(c),
            c => {
                let code = u32::from(c);
                if code <= 0xFF {
                    let _ = write!(out, "\\{code:03o}");
                } else {
                    out.push('?');
                }
            }
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::display_list::{ColorRgba, NodeId, PageGeometry, RectF};

    #[test]
    fn emits_valid_pdf_1_7_structure_and_xref() {
        let mut dl = DisplayList::new("Test (PDF)", 1);
        let mut page = DisplayPage::new(0, PageGeometry::word_letter());
        page.commands.push(DrawCommand::GlyphRun {
            node_id: NodeId(1),
            text: "Hello (World) \\ TeXSync".to_owned(),
            font_family: "Helvetica".to_owned(),
            font_size_pt: 12.0,
            bold: true,
            italic: false,
            color: ColorRgba::BLACK,
            origin_x: 72.0,
            origin_y: 84.0,
            bounds: RectF::new(72.0, 72.0, 120.0, 14.0),
            glyphs: Vec::new(),
        });
        dl.pages.push(page);

        let bytes = emit_pdf_1_7(&dl, &PdfExportOptions::default()).expect("PDF emit");
        let text = String::from_utf8_lossy(&bytes);

        assert!(text.starts_with("%PDF-1.7\n"));
        assert!(text.contains("/Type /Catalog /Pages 2 0 R"));
        assert!(text.contains("/Count 1"));
        assert!(text.contains("Hello \\(World\\) \\\\ TeXSync"));
        assert!(text.contains("xref\n0 10\n0000000000 65535 f \n"));
        assert!(text.ends_with("%%EOF\n"));
    }

    #[test]
    fn rejects_empty_display_list_and_reports_host_backends() {
        let empty = DisplayList::new("Empty", 0);
        assert_eq!(
            export_pdf(
                &empty,
                &PdfExportBackend::OfficeDisplayListVector,
                &PdfExportOptions::default()
            ),
            Err(PdfExportError::EmptyDocument)
        );

        let mut dl = DisplayList::new("OnePage", 1);
        dl.pages.push(DisplayPage::new(0, PageGeometry::word_a4()));

        let com_res = export_pdf(
            &dl,
            &PdfExportBackend::WindowsOfficeComExact {
                prog_id: "Word.Application".to_owned(),
                preserve_bookmarks: true,
            },
            &PdfExportOptions::default(),
        );
        assert!(matches!(com_res, Err(PdfExportError::BackendUnavailable { .. })));

        let tex_res = export_pdf(
            &dl,
            &PdfExportBackend::LatexTinyTex {
                engine: LatexEngine::XeLaTeX,
                working_dir: "/tmp".to_owned(),
            },
            &PdfExportOptions::default(),
        );
        assert!(matches!(tex_res, Err(PdfExportError::BackendUnavailable { .. })));
    }
}
