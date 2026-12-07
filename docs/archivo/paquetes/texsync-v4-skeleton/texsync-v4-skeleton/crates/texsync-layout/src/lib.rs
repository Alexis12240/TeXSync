//! Motor único de layout (Word páginas + PowerPoint 16:9) -> DisplayList compartido con GPU y PDF.

use std::path::Path;
use serde::{Deserialize, Serialize};
use texsync_ir::{IrDocument, NodeId};
use thiserror::Error;

#[derive(Debug, Error)]
pub enum LayoutError {
    #[error("error de exportación PDF: {0}")]
    PdfExport(String),
}

/// Modo explícito de exportación PDF: separa fidelidad Office de tipografía LaTeX.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum PdfExportBackend {
    /// Emite el mismo DisplayList que dibuja la vista Word/PowerPoint (100% idéntico al lienzo).
    OfficeDisplayListVector,
    /// Usa automatización COM de Microsoft Word/PowerPoint si está instalado en Windows.
    WindowsOfficeComExact,
    /// Compila el código LaTeX con TinyTeX (pdfLaTeX / LuaLaTeX) + SyncTeX.
    LatexTinyTex,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct DisplayList {
    pub pages: Vec<DisplayPage>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct DisplayPage {
    pub index: u32,
    pub width_pt: f32,
    pub height_pt: f32,
    pub commands: Vec<DrawCommand>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub enum DrawCommand {
    GlyphRun {
        node_id: NodeId,
        x_pt: f32,
        y_pt: f32,
        font_family: String,
        font_size_pt: f32,
        color_rgba: u32,
        text: String,
    },
    Rect {
        node_id: NodeId,
        x_pt: f32,
        y_pt: f32,
        w_pt: f32,
        h_pt: f32,
        fill_rgba: Option<u32>,
        stroke_rgba: Option<u32>,
    },
    Image {
        node_id: NodeId,
        x_pt: f32,
        y_pt: f32,
        w_pt: f32,
        h_pt: f32,
        asset_path: String,
    },
    SvgPayload {
        node_id: NodeId,
        x_pt: f32,
        y_pt: f32,
        w_pt: f32,
        h_pt: f32,
        svg_bytes: Vec<u8>,
    },
}

pub trait LayoutEngine {
    fn layout_document(&self, doc: &IrDocument) -> DisplayList;
    fn export_pdf(
        &self,
        doc: &IrDocument,
        display_list: &DisplayList,
        backend: PdfExportBackend,
        output_path: &Path,
    ) -> Result<(), LayoutError>;
}
