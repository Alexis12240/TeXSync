//! Árbol IR canónico sin pérdidas para TeXSync v4.

use std::collections::BTreeMap;
use serde::{Deserialize, Serialize};

pub type NodeId = u64;

/// Modo del documento derivado de \documentclass o tipo de archivo Office.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum DocumentMode {
    Article,
    Report,
    Book,
    Beamer16x9,
}

/// Rango de bytes anclado al CST incremental de tree-sitter-latex.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct SpanAnchor {
    pub byte_start: u32,
    pub byte_end: u32,
    pub source_hash: u64,
}

/// Contenedor opaco para macros o entornos LaTeX sin equivalente nativo en Office.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct RawTex {
    pub raw_source: String,
    pub macro_hint: Option<String>,
    pub preview_svg: Option<Vec<u8>>,
    pub is_block: bool,
}

/// Bolsa de preservación OOXML: conserva estilos, partes y relaciones XML sin pérdida.
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
pub struct OoxmlBag {
    pub style_id: Option<String>,
    pub part_uri: Option<String>,
    pub xml_fragments: BTreeMap<String, String>,
    pub preserved_rels: Vec<String>,
}

/// Manifiesto embebido dentro de .docx/.pptx (customXml/texsync-ir.json) para round-trip.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct EmbeddedIrManifest {
    pub schema_version: u32,
    pub document_mode: DocumentMode,
    pub preamble_raw: String,
    pub node_map: BTreeMap<NodeId, OoxmlBag>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct IrDocument {
    pub mode: DocumentMode,
    pub preamble_raw: String,
    pub nodes: Vec<IrNode>,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct IrNode {
    pub id: NodeId,
    pub anchor: Option<SpanAnchor>,
    pub ooxml: Option<OoxmlBag>,
    pub kind: IrNodeKind,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub enum IrNodeKind {
    Heading {
        level: u8,
        title: Vec<IrNode>,
        label: Option<String>,
    },
    SlideFrame {
        title: String,
        subtitle: Option<String>,
        children: Vec<IrNode>,
        notes: Option<String>,
    },
    Paragraph {
        runs: Vec<IrNode>,
    },
    TextRun {
        text: String,
        bold: bool,
        italic: bool,
        underline: bool,
        code: bool,
    },
    MathInline {
        tex: String,
        omml_cached: Option<String>,
    },
    MathBlock {
        tex: String,
        omml_cached: Option<String>,
        label: Option<String>,
        aligned: bool,
    },
    Figure {
        asset_path: String,
        width_ratio: f32,
        caption: Option<String>,
        label: Option<String>,
    },
    Table {
        headers: Vec<Vec<IrNode>>,
        rows: Vec<Vec<IrNode>>,
        caption: Option<String>,
    },
    Citation {
        keys: Vec<String>,
        locator: Option<String>,
    },
    RawTex(RawTex),
}
