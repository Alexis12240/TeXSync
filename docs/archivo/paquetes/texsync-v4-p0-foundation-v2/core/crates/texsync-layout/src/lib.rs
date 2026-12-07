// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-layout` converts a TeXSync intermediate representation (`IrDocument`)
//! into a page-oriented vector [`DisplayList`] suitable for interactive canvas
//! rendering, hit-testing, bidirectional SyncTeX mapping, and direct vector
//! PDF 1.7 export.

#![forbid(unsafe_code)]

pub mod display_list;
pub mod ir_adapter;
pub mod page_engine;
pub mod pdf_export;
pub mod synctex;

pub use display_list::{
    ColorRgba, DisplayList, DisplayPage, DrawCommand, Margins, NodeId, PageGeometry, PagePreset,
    PositionedGlyph, RectF,
};
pub use ir_adapter::{
    CanonicalLayoutAdapter, CanonicalLayoutOutput, EMU_PER_PT, LayoutAdapterError, NodeIdRegistry,
    PaperPreference, validate_display_list_finite, validate_draw_command_finite,
    validate_page_geometry_finite, wrap_text_linear,
};
pub use page_engine::{
    FallbackMetricsShaper, FigureAnchor, HarfRustShaperAdapter, IrDocument, IrNode, IrNodeKind,
    LayoutConfig, PageLayoutEngine, ShapedRun, SourceSpan, TextShaper, TextStyle,
};
pub use pdf_export::{
    LatexEngine, OfficeComApp, PdfExportBackend, PdfExportError, PdfExportOptions, PdfExportResult,
    emit_pdf_1_7, export_pdf,
};
pub use synctex::{
    SyncTexError, SyncTexIndex, SyncTexNode, SyncTexNodeKind, SyncTexPdfTarget,
    SyncTexSourceTarget,
};

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn end_to_end_layout_hit_test_and_pdf_export() {
        let mut doc = IrDocument::new("TeXSync v4 Architecture", PageGeometry::word_a4());
        let h1 = doc.push_node(IrNodeKind::Heading {
            level: 1,
            text: "Introduction".to_owned(),
        });
        let p1 = doc.push_node(IrNodeKind::Paragraph {
            text: "TeXSync renders a single DisplayList for both Flutter and PDF export."
                .to_owned(),
            style: TextStyle::default(),
        });
        let m1 = doc.push_node(IrNodeKind::MathBlock {
            latex: r"\int_0^\infty e^{-x^2}\,dx = \frac{\sqrt{\pi}}{2}".to_owned(),
            display_mode: true,
        });

        let engine = PageLayoutEngine::default();
        let display_list = engine.layout(&doc);

        assert_eq!(display_list.page_count(), 1);
        assert!(display_list.total_commands() >= 3);

        // Verify hit-testing finds every rendered node by its own bounding box center.
        for expected in [h1, p1, m1] {
            let cmd = display_list.pages[0]
                .commands
                .iter()
                .find(|c| c.node_id() == expected)
                .expect("expected command for node");
            let b = cmd.bounds();
            let hit = display_list.hit_test(0, b.x + b.width * 0.5, b.y + b.height * 0.5);
            assert_eq!(hit, Some(expected));
        }

        let pdf = export_pdf(
            &display_list,
            &PdfExportBackend::OfficeDisplayListVector,
            &PdfExportOptions::default(),
        )
        .expect("PDF 1.7 vector export should succeed");

        assert!(pdf.bytes.starts_with(b"%PDF-1.7\n"));
        assert!(pdf.bytes.ends_with(b"%%EOF\n"));
        assert_eq!(pdf.page_count, 1);
    }
}
