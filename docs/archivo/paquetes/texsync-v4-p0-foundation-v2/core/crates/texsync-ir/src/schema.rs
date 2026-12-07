// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

//! Lossless Intermediate Representation (IR) schema for TeXSync v4.
//!
//! Every node preserves enough structural, span, raw LaTeX, and OOXML metadata
//! to guarantee round-trip fidelity across `.tex`, `.docx`, and `.pptx` views.

use std::collections::BTreeMap;
use std::fmt;
use std::str::FromStr;

use crate::error::CoreError;

/// Current version of the embedded IR manifest schema.
pub const IR_SCHEMA_VERSION: u32 = 4;

/// High-level document class / layout mode.
///
/// Serializes consistently as canonical lowercase strings (`"article"`, `"report"`,
/// `"book"`, `"beamer"`) in both `serde_json` and the manual JSON serializer.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
#[cfg_attr(feature = "serde", serde(rename_all = "lowercase"))]
pub enum DocumentMode {
    /// Standard `\documentclass{article}`.
    #[default]
    Article,
    /// Multi-chapter `\documentclass{report}`.
    Report,
    /// Book layout `\documentclass{book}`.
    Book,
    /// Widescreen 16:9 presentation `\documentclass[aspectratio=169]{beamer}`.
    #[cfg_attr(feature = "serde", serde(rename = "beamer"))]
    Beamer16x9,
}

impl DocumentMode {
    /// Returns the canonical lowercase string representation shared by Serde and manual JSON.
    #[must_use]
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::Article => "article",
            Self::Report => "report",
            Self::Book => "book",
            Self::Beamer16x9 => "beamer",
        }
    }

    /// Parses a canonical lowercase mode name (`"article"`, `"report"`, `"book"`, `"beamer"`).
    #[must_use]
    #[allow(clippy::should_implement_trait)]
    pub fn from_str(input: &str) -> Option<Self> {
        match input.trim() {
            "article" => Some(Self::Article),
            "report" => Some(Self::Report),
            "book" => Some(Self::Book),
            "beamer" => Some(Self::Beamer16x9),
            _ => None,
        }
    }

    /// Returns the canonical LaTeX document class name.
    #[must_use]
    pub const fn latex_class_name(self) -> &'static str {
        self.as_str()
    }

    /// Resolves a LaTeX `\documentclass` name into a [`DocumentMode`].
    #[must_use]
    pub fn from_latex_class(class_name: &str) -> Option<Self> {
        Self::from_str(class_name)
    }

    /// Returns `true` when this mode represents a slide deck.
    #[must_use]
    pub const fn is_presentation(self) -> bool {
        matches!(self, Self::Beamer16x9)
    }
}

impl FromStr for DocumentMode {
    type Err = CoreError;

    fn from_str(s: &str) -> Result<Self, Self::Err> {
        Self::from_str(s).ok_or_else(|| {
            CoreError::invalid_input(
                "document_mode",
                format!("unsupported document mode `{s}` (expected article|report|book|beamer)"),
            )
        })
    }
}

impl fmt::Display for DocumentMode {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str(self.as_str())
    }
}

/// Byte-range and 1-based line/column anchor into the original source text.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct SpanAnchor {
    /// Inclusive UTF-8 byte offset where the construct starts.
    pub start: usize,
    /// Exclusive UTF-8 byte offset where the construct ends.
    pub end: usize,
    /// 1-based starting line number in the source buffer.
    pub line: u32,
    /// 1-based starting column (UTF-8 char offset within the line).
    pub column: u32,
}

impl SpanAnchor {
    /// Creates a span anchor with byte offsets and default line/column `(1, 1)`.
    #[must_use]
    pub const fn new(start: usize, end: usize) -> Self {
        Self {
            start,
            end,
            line: 1,
            column: 1,
        }
    }

    /// Creates a span anchor with explicit byte offsets and 1-based line/column.
    #[must_use]
    pub const fn with_position(start: usize, end: usize, line: u32, column: u32) -> Self {
        Self {
            start,
            end,
            line,
            column,
        }
    }

    /// Byte length of the span.
    #[must_use]
    pub const fn len(&self) -> usize {
        self.end.saturating_sub(self.start)
    }

    /// Returns `true` when `start >= end`.
    #[must_use]
    pub const fn is_empty(&self) -> bool {
        self.start >= self.end
    }

    /// Returns `true` if `offset` lies within `[start, end)`.
    #[must_use]
    pub const fn contains(&self, offset: usize) -> bool {
        offset >= self.start && offset < self.end
    }

    /// Shifts `start` and `end` by a signed byte delta, clamping at `0`.
    #[must_use]
    pub const fn shifted(&self, delta: isize) -> Self {
        let shift = |value: usize| -> usize {
            if delta >= 0 {
                value.saturating_add(delta as usize)
            } else {
                value.saturating_sub(delta.unsigned_abs())
            }
        };
        Self {
            start: shift(self.start),
            end: shift(self.end),
            line: self.line,
            column: self.column,
        }
    }
}

/// Verbatim LaTeX fragment preserved without modification for lossless round-trip.
#[derive(Debug, Clone, PartialEq, Eq, Hash, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct RawTex {
    /// Exact original LaTeX source substring.
    pub source: String,
    /// Optional source location anchor.
    pub span: Option<SpanAnchor>,
    /// Optional macro or environment name (e.g., `"tikzpicture"`, `"\\newcommand"`).
    pub macro_or_env: Option<String>,
    /// Optional diagnostic note explaining why this fragment stayed raw.
    pub note: Option<String>,
}

impl RawTex {
    /// Wraps an exact LaTeX snippet in a [`RawTex`] node payload.
    #[must_use]
    pub fn new(source: impl Into<String>) -> Self {
        Self {
            source: source.into(),
            span: None,
            macro_or_env: None,
            note: None,
        }
    }

    /// Wraps an exact LaTeX snippet along with its source [`SpanAnchor`].
    #[must_use]
    pub fn with_span(source: impl Into<String>, span: SpanAnchor) -> Self {
        Self {
            source: source.into(),
            span: Some(span),
            macro_or_env: None,
            note: None,
        }
    }

    /// Attaches the recognized macro or environment name.
    #[must_use]
    pub fn with_macro_or_env(mut self, name: impl Into<String>) -> Self {
        self.macro_or_env = Some(name.into());
        self
    }
}

/// Lossless property bag for Office Open XML (`.docx` / `.pptx`) metadata that
/// has no direct LaTeX representation (styles, custom XML parts, rels, theme IDs).
#[derive(Debug, Clone, PartialEq, Eq, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct OoxmlBag {
    /// Optional OPC part URI (e.g., `"/word/document.xml"` or `"/ppt/slides/slide1.xml"`).
    pub part_uri: Option<String>,
    /// Raw XML fragments preserved for round-trip serialization.
    pub xml_fragments: Vec<String>,
    /// Arbitrary key-value OOXML attributes (e.g., `w:pStyle`, `a:srgbClr`).
    pub properties: BTreeMap<String, String>,
    /// Relationship ID (`rId*`) to target URI mappings.
    pub relationships: BTreeMap<String, String>,
}

impl OoxmlBag {
    /// Creates an empty [`OoxmlBag`].
    #[must_use]
    pub fn new() -> Self {
        Self::default()
    }

    /// Returns `true` if no OOXML metadata is stored in this bag.
    #[must_use]
    pub fn is_empty(&self) -> bool {
        self.part_uri.is_none()
            && self.xml_fragments.is_empty()
            && self.properties.is_empty()
            && self.relationships.is_empty()
    }

    /// Inserts or updates a named OOXML property.
    pub fn insert_property(&mut self, key: impl Into<String>, value: impl Into<String>) {
        self.properties.insert(key.into(), value.into());
    }

    /// Appends a raw OOXML XML fragment.
    pub fn push_xml(&mut self, fragment: impl Into<String>) {
        self.xml_fragments.push(fragment.into());
    }

    /// Registers an OPC relationship mapping.
    pub fn insert_relationship(&mut self, rel_id: impl Into<String>, target: impl Into<String>) {
        self.relationships.insert(rel_id.into(), target.into());
    }
}

/// Inline formatting properties attached to a [`IrNodeKind::TextRun`].
#[derive(Debug, Clone, PartialEq, Eq, Hash, Default)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct TextStyle {
    /// Bold (`\textbf{...}` / `<w:b/>`).
    pub bold: bool,
    /// Italic (`\textit{...}` / `<w:i/>`).
    pub italic: bool,
    /// Underline (`\underline{...}` / `<w:u/>`).
    pub underline: bool,
    /// Monospace (`\texttt{...}`).
    pub monospace: bool,
    /// Strikethrough (`\sout{...}` / `<w:strike/>`).
    pub strikethrough: bool,
    /// Optional hex RGB color without `#` (e.g., `"1A73E8"`).
    pub color_hex: Option<String>,
    /// Optional font family name.
    pub font_family: Option<String>,
    /// Optional font size in tenths of a point (e.g., `120` = `12.0pt`) to preserve exact equality.
    pub font_size_tenths_pt: Option<u16>,
}

impl TextStyle {
    /// Returns `true` when no formatting flags or overrides are active.
    #[must_use]
    pub fn is_plain(&self) -> bool {
        !self.bold
            && !self.italic
            && !self.underline
            && !self.monospace
            && !self.strikethrough
            && self.color_hex.is_none()
            && self.font_family.is_none()
            && self.font_size_tenths_pt.is_none()
    }
}

/// Semantic kind of an [`IrNode`].
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub enum IrNodeKind {
    /// Structural heading (`\chapter`, `\section`, `\subsection`, `\subsubsection`).
    Heading {
        /// Hierarchy level: `0` = chapter, `1` = section, `2` = subsection, `3` = subsubsection.
        level: u8,
        /// Visible heading text.
        title: String,
        /// `false` for starred headings such as `\section*{...}`.
        numbered: bool,
        /// Optional `\label{...}` identifier.
        label: Option<String>,
    },
    /// Beamer presentation frame (`\begin{frame}...\end{frame}` / PowerPoint slide).
    SlideFrame {
        /// Optional frame title (`\begin{frame}{Title}` or `\frametitle{Title}`).
        title: Option<String>,
        /// Optional frame subtitle (`\framesubtitle{Subtitle}`).
        subtitle: Option<String>,
        /// Optional frame options inside `[...]` (e.g., `"fragile,t"`).
        options: Option<String>,
        /// Ordered child IR nodes inside the frame.
        children: Vec<IrNode>,
    },
    /// Paragraph composed of inline nodes (`TextRun`, `MathInline`, `Citation`, `Figure`, `RawTex`).
    Paragraph {
        /// Inline child nodes.
        children: Vec<IrNode>,
    },
    /// Styled run of UTF-8 text.
    TextRun {
        /// Plain text payload.
        text: String,
        /// Inline character formatting.
        style: TextStyle,
    },
    /// Inline mathematics (`$...$` or `\(...\)`).
    MathInline {
        /// Raw TeX math payload without surrounding delimiters.
        tex: String,
        /// Optional cached Office Math Markup Language (OMML) representation.
        omml: Option<String>,
    },
    /// Display mathematics (`\[...\]`, `$$...$$`, `\begin{equation}`, `\begin{align}`, etc.).
    MathBlock {
        /// Raw TeX math payload without surrounding delimiters/environment tags.
        tex: String,
        /// Whether the equation is numbered.
        numbered: bool,
        /// Optional environment name (`"equation"`, `"equation*"`, `"align"`, etc.); `None` means `\[...\]`.
        environment: Option<String>,
        /// Optional `\label{...}` identifier.
        label: Option<String>,
        /// Optional cached OMML representation.
        omml: Option<String>,
    },
    /// Image or floating figure (`\includegraphics` / `\begin{figure}`).
    Figure {
        /// Asset path or URI passed to `\includegraphics`.
        path: String,
        /// Optional `\includegraphics[options]` argument.
        options: Option<String>,
        /// Optional figure `\caption{...}`.
        caption: Option<String>,
        /// Optional figure `\label{...}`.
        label: Option<String>,
        /// Optional width in OOXML English Metric Units (EMU).
        width_emu: Option<u64>,
        /// Optional height in OOXML English Metric Units (EMU).
        height_emu: Option<u64>,
    },
    /// Structured table (`\begin{table}` / `\begin{tabular}`).
    Table {
        /// Optional table `\caption{...}`.
        caption: Option<String>,
        /// Optional table `\label{...}`.
        label: Option<String>,
        /// Optional LaTeX tabular column specification (e.g., `"lcr"`).
        column_spec: Option<String>,
        /// Header row cells.
        headers: Vec<String>,
        /// Data body rows.
        rows: Vec<Vec<String>>,
    },
    /// Bibliographic citation (`\cite`, `\citep`, `\citet`, `\autocite`, etc.).
    Citation {
        /// Citation keys (comma-separated in LaTeX).
        keys: Vec<String>,
        /// Optional prenote (`\cite[prenote][postnote]{keys}`).
        prenote: Option<String>,
        /// Optional postnote (`\cite[postnote]{keys}`).
        postnote: Option<String>,
        /// Original citation command name without leading backslash (default `"cite"`).
        command: String,
    },
    /// Verbatim unrecognized LaTeX macro or environment preserved losslessly.
    RawTex(RawTex),
}

/// A single addressable node in the TeXSync IR tree.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct IrNode {
    /// Stable node identifier used by CRDT marks, cursors, and manifest reconciliation.
    pub id: String,
    /// Semantic payload of this node.
    pub kind: IrNodeKind,
    /// Optional anchor into the original source buffer.
    pub span: Option<SpanAnchor>,
    /// Lossless OOXML metadata bag associated with this node.
    pub ooxml_bag: OoxmlBag,
    /// Optional verbatim LaTeX fallback for hybrid nodes.
    pub raw_fallback: Option<RawTex>,
}

impl IrNode {
    /// Creates a new [`IrNode`] with empty OOXML bag and no span.
    #[must_use]
    pub fn new(id: impl Into<String>, kind: IrNodeKind) -> Self {
        Self {
            id: id.into(),
            kind,
            span: None,
            ooxml_bag: OoxmlBag::new(),
            raw_fallback: None,
        }
    }

    /// Attaches a [`SpanAnchor`] to this node.
    #[must_use]
    pub fn with_span(mut self, span: SpanAnchor) -> Self {
        self.span = Some(span);
        self
    }

    /// Attaches an [`OoxmlBag`] to this node.
    #[must_use]
    pub fn with_ooxml_bag(mut self, bag: OoxmlBag) -> Self {
        self.ooxml_bag = bag;
        self
    }

    /// Attaches a verbatim [`RawTex`] fallback to this node.
    #[must_use]
    pub fn with_raw_fallback(mut self, raw: RawTex) -> Self {
        self.raw_fallback = Some(raw);
        self
    }

    /// Computes a deterministic 64-bit FNV-1a hex fingerprint for this node's content.
    #[must_use]
    pub fn fingerprint(&self) -> String {
        let mut buf = String::new();
        self.append_fingerprint_material(&mut buf);
        EmbeddedIrManifest::fnv1a_hex(&buf)
    }

    fn append_fingerprint_material(&self, out: &mut String) {
        out.push_str(&self.id);
        out.push('|');
        match &self.kind {
            IrNodeKind::Heading {
                level,
                title,
                numbered,
                label,
            } => {
                out.push_str("H:");
                out.push_str(&level.to_string());
                out.push(':');
                out.push_str(if *numbered { "1" } else { "0" });
                out.push(':');
                out.push_str(title);
                if let Some(lbl) = label {
                    out.push('#');
                    out.push_str(lbl);
                }
            }
            IrNodeKind::SlideFrame {
                title,
                subtitle,
                options,
                children,
            } => {
                out.push_str("F:");
                if let Some(opt) = options {
                    out.push_str(opt);
                }
                out.push(':');
                if let Some(t) = title {
                    out.push_str(t);
                }
                out.push(':');
                if let Some(st) = subtitle {
                    out.push_str(st);
                }
                for child in children {
                    out.push('[');
                    child.append_fingerprint_material(out);
                    out.push(']');
                }
            }
            IrNodeKind::Paragraph { children } => {
                out.push_str("P:");
                for child in children {
                    out.push('[');
                    child.append_fingerprint_material(out);
                    out.push(']');
                }
            }
            IrNodeKind::TextRun { text, style } => {
                out.push_str("T:");
                out.push_str(text);
                out.push(':');
                out.push(if style.bold { 'B' } else { '-' });
                out.push(if style.italic { 'I' } else { '-' });
                out.push(if style.underline { 'U' } else { '-' });
                out.push(if style.monospace { 'M' } else { '-' });
                out.push(if style.strikethrough { 'S' } else { '-' });
                if let Some(color) = &style.color_hex {
                    out.push_str(color);
                }
                if let Some(sz) = style.font_size_tenths_pt {
                    out.push('@');
                    out.push_str(&sz.to_string());
                }
            }
            IrNodeKind::MathInline { tex, .. } => {
                out.push_str("MI:");
                out.push_str(tex);
            }
            IrNodeKind::MathBlock {
                tex,
                numbered,
                environment,
                label,
                ..
            } => {
                out.push_str("MB:");
                out.push_str(if *numbered { "1:" } else { "0:" });
                if let Some(env) = environment {
                    out.push_str(env);
                }
                out.push(':');
                out.push_str(tex);
                if let Some(lbl) = label {
                    out.push('#');
                    out.push_str(lbl);
                }
            }
            IrNodeKind::Figure {
                path,
                options,
                caption,
                label,
                ..
            } => {
                out.push_str("FIG:");
                out.push_str(path);
                if let Some(opt) = options {
                    out.push('[');
                    out.push_str(opt);
                    out.push(']');
                }
                if let Some(cap) = caption {
                    out.push(':');
                    out.push_str(cap);
                }
                if let Some(lbl) = label {
                    out.push('#');
                    out.push_str(lbl);
                }
            }
            IrNodeKind::Table {
                caption,
                label,
                column_spec,
                headers,
                rows,
            } => {
                out.push_str("TBL:");
                if let Some(spec) = column_spec {
                    out.push_str(spec);
                }
                if let Some(cap) = caption {
                    out.push(':');
                    out.push_str(cap);
                }
                if let Some(lbl) = label {
                    out.push('#');
                    out.push_str(lbl);
                }
                for h in headers {
                    out.push('|');
                    out.push_str(h);
                }
                for row in rows {
                    out.push(';');
                    for cell in row {
                        out.push('|');
                        out.push_str(cell);
                    }
                }
            }
            IrNodeKind::Citation {
                keys,
                prenote,
                postnote,
                command,
            } => {
                out.push_str("CIT:");
                out.push_str(command);
                out.push(':');
                out.push_str(&keys.join(","));
                if let Some(pre) = prenote {
                    out.push('<');
                    out.push_str(pre);
                }
                if let Some(post) = postnote {
                    out.push('>');
                    out.push_str(post);
                }
            }
            IrNodeKind::RawTex(raw) => {
                out.push_str("RAW:");
                out.push_str(&raw.source);
            }
        }
    }
}

/// Embedded synchronization manifest stored inside `.docx`/`.pptx` customXml parts
/// or `.tex` metadata blocks to track revisions, fingerprints, and Automerge heads.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct EmbeddedIrManifest {
    /// Schema version (defaults to [`IR_SCHEMA_VERSION`]).
    pub schema_version: u32,
    /// Stable document identifier.
    pub document_id: String,
    /// Monotonically increasing logical revision counter.
    pub revision: u64,
    /// Deterministic hash of the canonical document content.
    pub source_hash: String,
    /// Document layout mode.
    pub mode: DocumentMode,
    /// Per-node content fingerprints keyed by [`IrNode::id`].
    pub node_fingerprints: BTreeMap<String, String>,
    /// Hex-encoded Automerge change heads associated with this manifest snapshot.
    pub automerge_heads: Vec<String>,
}

impl EmbeddedIrManifest {
    /// Creates a new manifest initialized at revision `0`.
    #[must_use]
    pub fn new(document_id: impl Into<String>, mode: DocumentMode) -> Self {
        Self {
            schema_version: IR_SCHEMA_VERSION,
            document_id: document_id.into(),
            revision: 0,
            source_hash: Self::fnv1a_hex(""),
            mode,
            node_fingerprints: BTreeMap::new(),
            automerge_heads: Vec::new(),
        }
    }

    /// Computes a deterministic 64-bit FNV-1a hex digest without external crates.
    #[must_use]
    pub fn fnv1a_hex(input: &str) -> String {
        Self::fnv1a_bytes_hex(input.as_bytes())
    }

    /// Computes a deterministic 64-bit FNV-1a hex digest over raw bytes.
    #[must_use]
    pub fn fnv1a_bytes_hex(input: &[u8]) -> String {
        const OFFSET_BASIS: u64 = 0xcbf2_9ce4_8422_2325;
        const PRIME: u64 = 0x0100_0000_01b3;

        let mut hash = OFFSET_BASIS;
        for byte in input {
            hash ^= u64::from(*byte);
            hash = hash.wrapping_mul(PRIME);
        }
        format!("{hash:016x}")
    }

    /// Serializes the manifest into a compact JSON string (works with or without `serde`).
    #[must_use]
    pub fn to_json_string(&self) -> String {
        #[cfg(feature = "serde")]
        {
            serde_json::to_string(self).unwrap_or_else(|_| self.to_manual_json())
        }
        #[cfg(not(feature = "serde"))]
        {
            self.to_manual_json()
        }
    }

    /// Manual zero-dependency JSON serializer kept in strict byte-for-byte parity with `serde_json`.
    #[must_use]
    pub fn to_manual_json(&self) -> String {
        let mut out = String::from("{");
        out.push_str(&format!("\"schema_version\":{},", self.schema_version));
        out.push_str(&format!(
            "\"document_id\":\"{}\",",
            escape_json(&self.document_id)
        ));
        out.push_str(&format!("\"revision\":{},", self.revision));
        out.push_str(&format!(
            "\"source_hash\":\"{}\",",
            escape_json(&self.source_hash)
        ));
        out.push_str(&format!("\"mode\":\"{}\",", self.mode.as_str()));

        out.push_str("\"node_fingerprints\":{");
        for (idx, (k, v)) in self.node_fingerprints.iter().enumerate() {
            if idx > 0 {
                out.push(',');
            }
            out.push_str(&format!("\"{}\":\"{}\"", escape_json(k), escape_json(v)));
        }
        out.push_str("},\"automerge_heads\":[");
        for (idx, head) in self.automerge_heads.iter().enumerate() {
            if idx > 0 {
                out.push(',');
            }
            out.push_str(&format!("\"{}\"", escape_json(head)));
        }
        out.push_str("]}");
        out
    }
}

fn escape_json(input: &str) -> String {
    let mut escaped = String::with_capacity(input.len());
    for ch in input.chars() {
        match ch {
            '"' => escaped.push_str("\\\""),
            '\\' => escaped.push_str("\\\\"),
            '\x08' => escaped.push_str("\\b"),
            '\x0c' => escaped.push_str("\\f"),
            '\n' => escaped.push_str("\\n"),
            '\r' => escaped.push_str("\\r"),
            '\t' => escaped.push_str("\\t"),
            c if (c as u32) < 0x20 => escaped.push_str(&format!("\\u{:04x}", c as u32)),
            c => escaped.push(c),
        }
    }
    escaped
}

/// Root lossless IR document shared by the LaTeX, DOCX, PPTX, and CRDT engines.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(serde::Serialize, serde::Deserialize))]
pub struct IrDocument {
    /// Stable document identifier.
    pub id: String,
    /// Document mode / LaTeX class.
    pub mode: DocumentMode,
    /// Optional `\documentclass[...]` options.
    pub class_options: Vec<String>,
    /// Optional `\title{...}` metadata.
    pub title: Option<String>,
    /// Optional `\author{...}` metadata.
    pub author: Option<String>,
    /// Optional `\date{...}` metadata.
    pub date: Option<String>,
    /// Verbatim preamble commands (`\usepackage`, `\newcommand`, `\usetheme`, etc.).
    pub preamble: Vec<RawTex>,
    /// Top-level body nodes in document order.
    pub nodes: Vec<IrNode>,
    /// Document-level OOXML property bag (themes, styles, custom properties).
    pub ooxml_bag: OoxmlBag,
    /// Embedded synchronization manifest.
    pub manifest: EmbeddedIrManifest,
}

impl IrDocument {
    /// Creates an empty [`IrDocument`] for the given identifier and [`DocumentMode`].
    #[must_use]
    pub fn new(id: impl Into<String>, mode: DocumentMode) -> Self {
        let id = id.into();
        let manifest = EmbeddedIrManifest::new(id.clone(), mode);
        Self {
            id,
            mode,
            class_options: Vec::new(),
            title: None,
            author: None,
            date: None,
            preamble: Vec::new(),
            nodes: Vec::new(),
            ooxml_bag: OoxmlBag::new(),
            manifest,
        }
    }

    /// Appends a top-level node and records its fingerprint in the manifest.
    pub fn push_node(&mut self, node: IrNode) {
        self.manifest
            .node_fingerprints
            .insert(node.id.clone(), node.fingerprint());
        self.nodes.push(node);
    }

    /// Finds a node anywhere in the IR tree (including inside `SlideFrame` and `Paragraph`).
    #[must_use]
    pub fn find_node(&self, id: &str) -> Option<&IrNode> {
        find_node_recursive(&self.nodes, id)
    }

    /// Mutably finds a node anywhere in the IR tree.
    #[must_use]
    pub fn find_node_mut(&mut self, id: &str) -> Option<&mut IrNode> {
        find_node_mut_recursive(&mut self.nodes, id)
    }

    /// Counts all nodes recursively in the document body.
    #[must_use]
    pub fn total_node_count(&self) -> usize {
        count_nodes_recursive(&self.nodes)
    }

    /// Recomputes all node fingerprints and the overall manifest `source_hash`.
    pub fn refresh_manifest(&mut self) {
        self.manifest.document_id = self.id.clone();
        self.manifest.mode = self.mode;
        self.manifest.node_fingerprints.clear();

        let mut combined = String::new();
        combined.push_str(self.mode.as_str());
        combined.push('|');
        for raw in &self.preamble {
            combined.push_str(&raw.source);
            combined.push('\n');
        }
        for node in &self.nodes {
            let fp = node.fingerprint();
            combined.push_str(&node.id);
            combined.push('=');
            combined.push_str(&fp);
            combined.push(';');
            self.manifest.node_fingerprints.insert(node.id.clone(), fp);
        }
        self.manifest.source_hash = EmbeddedIrManifest::fnv1a_hex(&combined);
    }
}

fn find_node_recursive<'a>(nodes: &'a [IrNode], id: &str) -> Option<&'a IrNode> {
    for node in nodes {
        if node.id == id {
            return Some(node);
        }
        match &node.kind {
            IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
                if let Some(found) = find_node_recursive(children, id) {
                    return Some(found);
                }
            }
            _ => {}
        }
    }
    None
}

fn find_node_mut_recursive<'a>(nodes: &'a mut [IrNode], id: &str) -> Option<&'a mut IrNode> {
    for node in nodes {
        if node.id == id {
            return Some(node);
        }
        match &mut node.kind {
            IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
                if let Some(found) = find_node_mut_recursive(children, id) {
                    return Some(found);
                }
            }
            _ => {}
        }
    }
    None
}

fn count_nodes_recursive(nodes: &[IrNode]) -> usize {
    let mut count = 0;
    for node in nodes {
        count += 1;
        match &node.kind {
            IrNodeKind::SlideFrame { children, .. } | IrNodeKind::Paragraph { children } => {
                count += count_nodes_recursive(children);
            }
            _ => {}
        }
    }
    count
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn document_mode_as_str_and_from_str_match_canonical_lowercase() {
        let modes = [
            (DocumentMode::Article, "article"),
            (DocumentMode::Report, "report"),
            (DocumentMode::Book, "book"),
            (DocumentMode::Beamer16x9, "beamer"),
        ];

        for (mode, expected) in modes {
            assert_eq!(mode.as_str(), expected);
            assert_eq!(mode.latex_class_name(), expected);
            assert_eq!(mode.to_string(), expected);
            assert_eq!(DocumentMode::from_str(expected), Some(mode));
            assert_eq!(DocumentMode::from_latex_class(expected), Some(mode));
            assert_eq!(expected.parse::<DocumentMode>(), Ok(mode));

            let manifest = EmbeddedIrManifest::new("doc-mode-check", mode);
            let manual_json = manifest.to_manual_json();
            assert!(
                manual_json.contains(&format!("\"mode\":\"{expected}\"")),
                "manual JSON missing canonical mode `{expected}`: {manual_json}"
            );
        }

        // Legacy PascalCase variant names must not match canonical lowercase parser.
        assert_eq!(DocumentMode::from_str("Article"), None);
        assert_eq!(DocumentMode::from_str("Beamer16x9"), None);
        assert!("Beamer16x9".parse::<DocumentMode>().is_err());
    }

    #[cfg(feature = "serde")]
    #[test]
    fn document_mode_and_manifest_serde_json_parity_with_manual_serializer() {
        let modes = [
            (DocumentMode::Article, "article"),
            (DocumentMode::Report, "report"),
            (DocumentMode::Book, "book"),
            (DocumentMode::Beamer16x9, "beamer"),
        ];

        for (mode, canonical) in modes {
            let expected_token = format!("\"{canonical}\"");
            let serialized_mode =
                serde_json::to_string(&mode).expect("DocumentMode must serialize with serde_json");
            assert_eq!(serialized_mode, expected_token);

            let parsed_mode: DocumentMode = serde_json::from_str(&expected_token)
                .expect("canonical lowercase mode must deserialize");
            assert_eq!(parsed_mode, mode);
            assert_eq!(DocumentMode::from_str(canonical), Some(parsed_mode));

            let mut manifest = EmbeddedIrManifest::new("paper-074d8b6", mode);
            manifest.revision = 7;
            manifest.source_hash = EmbeddedIrManifest::fnv1a_hex("texsync-v4");
            manifest
                .node_fingerprints
                .insert("n1".to_string(), "1111222233334444".to_string());
            manifest
                .node_fingerprints
                .insert("n2".to_string(), "aaaabbbbccccdddd".to_string());
            manifest.automerge_heads = vec!["head-a".to_string(), "head-b".to_string()];

            let serde_json_str = serde_json::to_string(&manifest)
                .expect("EmbeddedIrManifest must serialize with serde_json");
            let manual_json_str = manifest.to_manual_json();
            assert_eq!(
                serde_json_str, manual_json_str,
                "serde_json and manual JSON must match byte-for-byte for mode `{canonical}`"
            );
            assert_eq!(manifest.to_json_string(), manual_json_str);

            let roundtrip: EmbeddedIrManifest = serde_json::from_str(&manual_json_str)
                .expect("manual JSON must deserialize cleanly with serde_json");
            assert_eq!(roundtrip, manifest);
        }
    }
}
