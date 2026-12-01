// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-ooxml` — Bidirectional OOXML (`.docx` & `.pptx`) codec, embedded IR
//! manifest (`customXml/texsync-ir.json`), pure-Rust stored ZIP container, and
//! optional `ooxmlsdk` lazy part-loading adapter for TeXSync v4.

pub mod docx_codec;
pub mod manifest;
pub mod pptx_codec;

use std::collections::BTreeMap;
use std::fmt;

use texsync_math::{MathAst, MathError, latex_to_ast};

pub use docx_codec::DocxCodec;
pub use manifest::{
    EmbeddedIrManifest, MANIFEST_PART_PATH, MANIFEST_SCHEMA_VERSION, NodeFingerprint,
    ReconciliationReport, fnv1a_hex,
};
pub use pptx_codec::{BEAMER_16_9_HEIGHT_EMU, BEAMER_16_9_WIDTH_EMU, PptxCodec};

/// Supported OOXML target formats.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum OoxmlFormat {
    Docx,
    Pptx,
}

impl OoxmlFormat {
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::Docx => "docx",
            Self::Pptx => "pptx",
        }
    }

    pub fn from_str(s: &str) -> Option<Self> {
        match s {
            "docx" => Some(Self::Docx),
            "pptx" => Some(Self::Pptx),
            _ => None,
        }
    }
}

/// Errors returned by OOXML encoding, decoding, ZIP handling, or reconciliation.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum OoxmlError {
    MissingPart(String),
    InvalidZip(String),
    InvalidXml(String),
    InvalidManifest(String),
    Math(MathError),
}

impl fmt::Display for OoxmlError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::MissingPart(p) => write!(f, "missing required OOXML part: {p}"),
            Self::InvalidZip(msg) => write!(f, "invalid OOXML ZIP archive: {msg}"),
            Self::InvalidXml(msg) => write!(f, "invalid OOXML XML: {msg}"),
            Self::InvalidManifest(msg) => write!(f, "invalid texsync-ir.json manifest: {msg}"),
            Self::Math(err) => write!(f, "math conversion error: {err}"),
        }
    }
}

impl std::error::Error for OoxmlError {}

impl From<MathError> for OoxmlError {
    fn from(value: MathError) -> Self {
        Self::Math(value)
    }
}

// ---------------------------------------------------------------------------
// Document & Presentation IR Types + OoxmlBag
// ---------------------------------------------------------------------------

/// Preserves unmodeled OOXML XML fragments and untouched ZIP parts for lossless round-trip.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct OoxmlBag {
    pub raw_fragments: Vec<String>,
    pub preserved_parts: BTreeMap<String, Vec<u8>>,
}

/// Inline content node inside a Word paragraph or PowerPoint text run.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum InlineNode {
    Text {
        text: String,
        bold: bool,
        italic: bool,
        code: bool,
    },
    MathInline {
        latex: String,
        ast: MathAst,
    },
    Hyperlink {
        text: String,
        target: String,
    },
    OpaqueXml(String),
}

impl InlineNode {
    pub fn plain(text: impl Into<String>) -> Self {
        Self::Text {
            text: text.into(),
            bold: false,
            italic: false,
            code: false,
        }
    }

    pub fn math_inline(latex: impl Into<String>) -> Self {
        let src = latex.into();
        let ast = latex_to_ast(&src);
        Self::MathInline { latex: src, ast }
    }
}

/// Table cell containing inline runs.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct TableCellIr {
    pub inlines: Vec<InlineNode>,
}

/// Table block (`w:tbl`).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TableIr {
    pub id: String,
    pub headers: Vec<TableCellIr>,
    pub rows: Vec<Vec<TableCellIr>>,
}

/// Embedded figure / image (`w:drawing` or `p:pic`).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FigureIr {
    pub id: String,
    pub rel_id: String,
    pub target: String,
    pub alt_text: String,
    pub caption: Option<String>,
    pub width_emu: u64,
    pub height_emu: u64,
    pub media_bytes: Option<Vec<u8>>,
}

/// Block-level content node.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum BlockNode {
    Heading {
        id: String,
        level: u8,
        inlines: Vec<InlineNode>,
    },
    Paragraph {
        id: String,
        inlines: Vec<InlineNode>,
    },
    DisplayMath {
        id: String,
        latex: String,
        ast: MathAst,
    },
    Table(TableIr),
    Figure(FigureIr),
    OpaqueBlock {
        id: String,
        raw_xml: String,
    },
}

/// Word document IR (`DocxCodec`).
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct DocumentIr {
    pub title: Option<String>,
    pub blocks: Vec<BlockNode>,
    pub bag: OoxmlBag,
}

/// Beamer / PowerPoint slide layout kind.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum SlideLayoutKind {
    Title,
    #[default]
    Content,
    TwoColumn,
    Blank,
}

/// Single presentation slide IR (`p:sld` + optional `notesSlide`).
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct SlideIr {
    pub id: String,
    pub index: usize,
    pub layout: SlideLayoutKind,
    pub title: String,
    pub subtitle: Option<String>,
    pub body_blocks: Vec<BlockNode>,
    pub figures: Vec<FigureIr>,
    pub notes: Option<String>,
    pub bag: OoxmlBag,
}

/// Presentation IR (`PptxCodec`), defaulting to Beamer 16:9 widescreen dimensions.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PresentationIr {
    pub title: String,
    pub slide_width_emu: u64,
    pub slide_height_emu: u64,
    pub slides: Vec<SlideIr>,
    pub bag: OoxmlBag,
}

impl PresentationIr {
    pub fn new_beamer_16_9(title: impl Into<String>) -> Self {
        Self {
            title: title.into(),
            slide_width_emu: BEAMER_16_9_WIDTH_EMU,
            slide_height_emu: BEAMER_16_9_HEIGHT_EMU,
            slides: Vec::new(),
            bag: OoxmlBag::default(),
        }
    }
}

/// Unified trait implemented by [`DocxCodec`] and [`PptxCodec`].
pub trait OoxmlCodec<Ir> {
    fn format(&self) -> OoxmlFormat;
    fn encode(&self, ir: &Ir) -> Result<OoxmlPackage, OoxmlError>;
    fn decode(&self, package: &OoxmlPackage) -> Result<Ir, OoxmlError>;
    fn reconcile_encode(
        &self,
        ir: &Ir,
        existing: &OoxmlPackage,
    ) -> Result<(OoxmlPackage, ReconciliationReport), OoxmlError>;
}

// ---------------------------------------------------------------------------
// In-Memory OOXML Package + Pure-Rust Stored ZIP (Method 0 + IEEE CRC-32)
// ---------------------------------------------------------------------------

/// In-memory representation of an Open Packaging Conventions (OPC) ZIP archive.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct OoxmlPackage {
    parts: BTreeMap<String, Vec<u8>>,
}

impl OoxmlPackage {
    pub fn new() -> Self {
        Self {
            parts: BTreeMap::new(),
        }
    }

    pub fn insert_part(&mut self, path: String, data: Vec<u8>) {
        self.parts.insert(path, data);
    }

    pub fn get_part(&self, path: &str) -> Option<&[u8]> {
        self.parts.get(path).map(Vec::as_slice)
    }

    pub fn get_part_str(&self, path: &str) -> Option<&str> {
        self.parts.get(path).and_then(|b| std::str::from_utf8(b).ok())
    }

    pub fn remove_part(&mut self, path: &str) -> Option<Vec<u8>> {
        self.parts.remove(path)
    }

    pub fn part_names(&self) -> impl Iterator<Item = &str> {
        self.parts.keys().map(String::as_str)
    }

    pub fn parts(&self) -> impl Iterator<Item = (&String, &Vec<u8>)> {
        self.parts.iter()
    }

    /// Serializes all package parts into a valid ZIP archive (Store method 0 + CRC-32).
    pub fn to_zip_bytes(&self) -> Vec<u8> {
        write_stored_zip(
            self.parts
                .iter()
                .map(|(k, v)| (k.as_str(), v.as_slice())),
        )
    }

    /// Reads an uncompressed (Store method 0) ZIP archive into an [`OoxmlPackage`].
    pub fn from_zip_bytes(bytes: &[u8]) -> Result<Self, OoxmlError> {
        let entries = index_stored_zip(bytes)?;
        let mut pkg = Self::new();
        for (name, span) in entries {
            let slice = bytes
                .get(span.data_offset..span.data_offset + span.size)
                .ok_or_else(|| OoxmlError::InvalidZip(format!("truncated part {name}")))?;
            if crc32_ieee(slice) != span.crc32 {
                return Err(OoxmlError::InvalidZip(format!("CRC-32 mismatch for {name}")));
            }
            pkg.insert_part(name, slice.to_vec());
        }
        Ok(pkg)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct ZipEntrySpan {
    pub data_offset: usize,
    pub size: usize,
    pub crc32: u32,
}

pub(crate) fn crc32_ieee(data: &[u8]) -> u32 {
    let mut crc: u32 = 0xFFFF_FFFF;
    for &byte in data {
        crc ^= u32::from(byte);
        for _ in 0..8 {
            let mask = (crc & 1).wrapping_neg();
            crc = (crc >> 1) ^ (0xEDB8_8320 & mask);
        }
    }
    !crc
}

pub(crate) fn write_stored_zip<'a>(
    entries: impl IntoIterator<Item = (&'a str, &'a [u8])>,
) -> Vec<u8> {
    let mut out = Vec::new();
    let mut central_dir = Vec::new();
    let mut count: u16 = 0;

    for (name, data) in entries {
        let name_bytes = name.as_bytes();
        let crc = crc32_ieee(data);
        let size = data.len() as u32;
        let local_offset = out.len() as u32;

        // Local file header (PK\x03\x04)
        out.extend_from_slice(&0x0403_4B50u32.to_le_bytes());
        out.extend_from_slice(&20u16.to_le_bytes()); // version needed
        out.extend_from_slice(&0u16.to_le_bytes()); // flags
        out.extend_from_slice(&0u16.to_le_bytes()); // method 0 (stored)
        out.extend_from_slice(&0u16.to_le_bytes()); // mod time
        out.extend_from_slice(&0u16.to_le_bytes()); // mod date
        out.extend_from_slice(&crc.to_le_bytes());
        out.extend_from_slice(&size.to_le_bytes());
        out.extend_from_slice(&size.to_le_bytes());
        out.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes()); // extra len
        out.extend_from_slice(name_bytes);
        out.extend_from_slice(data);

        // Central directory header (PK\x01\x02)
        central_dir.extend_from_slice(&0x0201_4B50u32.to_le_bytes());
        central_dir.extend_from_slice(&20u16.to_le_bytes()); // version made by
        central_dir.extend_from_slice(&20u16.to_le_bytes()); // version needed
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // flags
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // method 0
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // mod time
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // mod date
        central_dir.extend_from_slice(&crc.to_le_bytes());
        central_dir.extend_from_slice(&size.to_le_bytes());
        central_dir.extend_from_slice(&size.to_le_bytes());
        central_dir.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // extra len
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // comment len
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // disk start
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // internal attrs
        central_dir.extend_from_slice(&0u32.to_le_bytes()); // external attrs
        central_dir.extend_from_slice(&local_offset.to_le_bytes());
        central_dir.extend_from_slice(name_bytes);

        count = count.wrapping_add(1);
    }

    let cd_offset = out.len() as u32;
    let cd_size = central_dir.len() as u32;
    out.extend_from_slice(&central_dir);

    // End of central directory record (PK\x05\x06)
    out.extend_from_slice(&0x0605_4B50u32.to_le_bytes());
    out.extend_from_slice(&0u16.to_le_bytes()); // disk number
    out.extend_from_slice(&0u16.to_le_bytes()); // cd disk
    out.extend_from_slice(&count.to_le_bytes());
    out.extend_from_slice(&count.to_le_bytes());
    out.extend_from_slice(&cd_size.to_le_bytes());
    out.extend_from_slice(&cd_offset.to_le_bytes());
    out.extend_from_slice(&0u16.to_le_bytes()); // comment len

    out
}

pub(crate) fn index_stored_zip(bytes: &[u8]) -> Result<BTreeMap<String, ZipEntrySpan>, OoxmlError> {
    let mut map = BTreeMap::new();
    let mut pos = 0usize;
    while pos + 4 <= bytes.len() {
        let sig = u32::from_le_bytes([bytes[pos], bytes[pos + 1], bytes[pos + 2], bytes[pos + 3]]);
        if sig == 0x0201_4B50 || sig == 0x0605_4B50 {
            break;
        }
        if sig != 0x0403_4B50 {
            return Err(OoxmlError::InvalidZip(format!(
                "unexpected ZIP signature 0x{sig:08x} at offset {pos}"
            )));
        }
        if pos + 30 > bytes.len() {
            return Err(OoxmlError::InvalidZip("truncated local file header".to_string()));
        }
        let method = u16::from_le_bytes([bytes[pos + 8], bytes[pos + 9]]);
        if method != 0 {
            return Err(OoxmlError::InvalidZip(format!(
                "unsupported ZIP compression method {method} (offline std reader supports method 0)"
            )));
        }
        let crc32 = u32::from_le_bytes([
            bytes[pos + 14],
            bytes[pos + 15],
            bytes[pos + 16],
            bytes[pos + 17],
        ]);
        let size = u32::from_le_bytes([
            bytes[pos + 18],
            bytes[pos + 19],
            bytes[pos + 20],
            bytes[pos + 21],
        ]) as usize;
        let name_len = u16::from_le_bytes([bytes[pos + 26], bytes[pos + 27]]) as usize;
        let extra_len = u16::from_le_bytes([bytes[pos + 28], bytes[pos + 29]]) as usize;
        let name_start = pos + 30;
        let data_offset = name_start + name_len + extra_len;
        if data_offset + size > bytes.len() {
            return Err(OoxmlError::InvalidZip("truncated ZIP entry payload".to_string()));
        }
        let name = std::str::from_utf8(&bytes[name_start..name_start + name_len])
            .map_err(|_| OoxmlError::InvalidZip("non-UTF-8 ZIP part path".to_string()))?
            .to_string();
        map.insert(
            name,
            ZipEntrySpan {
                data_offset,
                size,
                crc32,
            },
        );
        pos = data_offset + size;
    }
    Ok(map)
}

// ---------------------------------------------------------------------------
// Shared XML Utility Helpers
// ---------------------------------------------------------------------------

pub(crate) fn xml_escape(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for ch in s.chars() {
        match ch {
            '&' => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&apos;"),
            _ => out.push(ch),
        }
    }
    out
}

pub(crate) fn xml_unescape(s: &str) -> String {
    s.replace("&quot;", "\"")
        .replace("&apos;", "'")
        .replace("&lt;", "<")
        .replace("&gt;", ">")
        .replace("&amp;", "&")
}

pub(crate) fn extract_attr(tag_xml: &str, attr_name: &str) -> Option<String> {
    let pat = format!("{attr_name}=\"");
    let idx = tag_xml.find(&pat)?;
    let start = idx + pat.len();
    let end = tag_xml[start..].find('"')?;
    Some(xml_unescape(&tag_xml[start..start + end]))
}

pub(crate) fn extract_tag_blocks(xml: &str, tag_name: &str) -> Vec<String> {
    let mut blocks = Vec::new();
    let open_prefix = format!("<{tag_name}");
    let close_tag = format!("</{tag_name}>");
    let mut pos = 0usize;

    while pos < xml.len() {
        let Some(rel) = xml[pos..].find(&open_prefix) else {
            break;
        };
        let start = pos + rel;
        let after_char = xml[start + open_prefix.len()..].chars().next();
        if !matches!(
            after_char,
            Some('>') | Some(' ') | Some('/') | Some('\t') | Some('\n')
        ) {
            pos = start + open_prefix.len();
            continue;
        }
        let Some(gt_rel) = xml[start..].find('>') else {
            break;
        };
        if xml[start..start + gt_rel].ends_with('/') {
            blocks.push(xml[start..=start + gt_rel].to_string());
            pos = start + gt_rel + 1;
            continue;
        }
        let mut depth = 1usize;
        let mut scan = start + gt_rel + 1;
        while scan < xml.len() && depth > 0 {
            if xml[scan..].starts_with(&close_tag) {
                depth -= 1;
                scan += close_tag.len();
                continue;
            } else if xml[scan..].starts_with(&open_prefix) {
                let next_c = xml[scan + open_prefix.len()..].chars().next();
                if matches!(next_c, Some('>') | Some(' ') | Some('/') | Some('\t') | Some('\n'))
                {
                    if let Some(inner_gt) = xml[scan..].find('>') {
                        if !xml[scan..scan + inner_gt].ends_with('/') {
                            depth += 1;
                        }
                        scan += inner_gt + 1;
                        continue;
                    }
                }
            }
            // String offsets must remain on UTF-8 character boundaries.
            scan += xml[scan..].chars().next().map_or(1, char::len_utf8);
        }
        blocks.push(xml[start..scan].to_string());
        pos = scan;
    }

    blocks
}

// ---------------------------------------------------------------------------
// Optional `ooxmlsdk` Feature Adapter: Lazy Part Loading & Intact Part Reuse
// ---------------------------------------------------------------------------

#[cfg(feature = "ooxmlsdk")]
pub mod ooxmlsdk_adapter {
    //! Lazy-loading OOXML package adapter designed to integrate with `ooxmlsdk`.
    //!
    //! Indexes an existing `.docx`/`.pptx` ZIP archive without eagerly decoding
    //! untouched parts, loads parts on demand, tracks dirty parts, and reuses
    //! unmodified ZIP parts byte-for-byte on commit.

    use std::collections::BTreeMap;

    use crate::{OoxmlError, ZipEntrySpan, index_stored_zip, write_stored_zip};

    #[derive(Debug, Clone)]
    enum PartSlot {
        Unloaded(ZipEntrySpan),
        Loaded(Vec<u8>),
        Dirty(Vec<u8>),
    }

    /// Lazy OOXML ZIP package enabling zero-copy reuse of untouched archive parts.
    #[derive(Debug, Clone)]
    pub struct OoxmlSdkLazyPackage {
        backing_archive: Vec<u8>,
        slots: BTreeMap<String, PartSlot>,
    }

    /// Summary of an incremental lazy commit.
    #[derive(Debug, Clone, PartialEq, Eq)]
    pub struct LazyCommitStats {
        pub reused_intact_parts: Vec<String>,
        pub rewritten_parts: Vec<String>,
    }

    impl OoxmlSdkLazyPackage {
        /// Opens a ZIP archive lazily, indexing part offsets without copying payloads.
        pub fn open_lazy(archive_bytes: Vec<u8>) -> Result<Self, OoxmlError> {
            let index = index_stored_zip(&archive_bytes)?;
            let slots = index
                .into_iter()
                .map(|(name, span)| (name, PartSlot::Unloaded(span)))
                .collect();
            Ok(Self {
                backing_archive: archive_bytes,
                slots,
            })
        }

        /// Returns `true` if a part has not yet been materialized into memory.
        pub fn is_unloaded(&self, path: &str) -> bool {
            matches!(self.slots.get(path), Some(PartSlot::Unloaded(_)))
        }

        /// Lazily loads a part into memory on first read.
        pub fn read_part(&mut self, path: &str) -> Result<Option<&[u8]>, OoxmlError> {
            let span_to_load = match self.slots.get(path) {
                Some(PartSlot::Unloaded(span)) => Some(*span),
                Some(PartSlot::Loaded(_)) | Some(PartSlot::Dirty(_)) => None,
                None => return Ok(None),
            };
            if let Some(span) = span_to_load {
                let bytes = self
                    .backing_archive
                    .get(span.data_offset..span.data_offset + span.size)
                    .ok_or_else(|| OoxmlError::InvalidZip(format!("truncated part {path}")))?
                    .to_vec();
                self.slots.insert(path.to_string(), PartSlot::Loaded(bytes));
            }
            Ok(match self.slots.get(path) {
                Some(PartSlot::Loaded(b)) | Some(PartSlot::Dirty(b)) => Some(b.as_slice()),
                _ => None,
            })
        }

        /// Replaces or inserts a part, marking it dirty for rewrite on commit.
        pub fn write_part(&mut self, path: impl Into<String>, data: Vec<u8>) {
            self.slots.insert(path.into(), PartSlot::Dirty(data));
        }

        /// Emits a new ZIP archive reusing untouched parts directly from the backing buffer.
        pub fn commit_zip(&self) -> Result<(Vec<u8>, LazyCommitStats), OoxmlError> {
            let mut entries: Vec<(&str, &[u8])> = Vec::with_capacity(self.slots.len());
            let mut reused_intact_parts = Vec::new();
            let mut rewritten_parts = Vec::new();

            for (name, slot) in &self.slots {
                match slot {
                    PartSlot::Unloaded(span) => {
                        let slice = self
                            .backing_archive
                            .get(span.data_offset..span.data_offset + span.size)
                            .ok_or_else(|| {
                                OoxmlError::InvalidZip(format!("truncated backing part {name}"))
                            })?;
                        entries.push((name.as_str(), slice));
                        reused_intact_parts.push(name.clone());
                    }
                    PartSlot::Loaded(bytes) => {
                        entries.push((name.as_str(), bytes.as_slice()));
                        reused_intact_parts.push(name.clone());
                    }
                    PartSlot::Dirty(bytes) => {
                        entries.push((name.as_str(), bytes.as_slice()));
                        rewritten_parts.push(name.clone());
                    }
                }
            }

            let out = write_stored_zip(entries);
            Ok((
                out,
                LazyCommitStats {
                    reused_intact_parts,
                    rewritten_parts,
                },
            ))
        }
    }
}

#[cfg(all(test, feature = "ooxmlsdk"))]
mod ooxmlsdk_tests {
    use super::*;
    use crate::ooxmlsdk_adapter::OoxmlSdkLazyPackage;

    #[test]
    fn lazy_package_reuses_untouched_parts_without_loading() {
        let mut pkg = OoxmlPackage::new();
        pkg.insert_part("word/document.xml".to_string(), b"<w:document/>".to_vec());
        pkg.insert_part("word/styles.xml".to_string(), b"<w:styles/>".to_vec());
        pkg.insert_part("word/media/img1.png".to_string(), vec![1, 2, 3, 4]);

        let raw_zip = pkg.to_zip_bytes();
        let mut lazy = OoxmlSdkLazyPackage::open_lazy(raw_zip).expect("open_lazy");
        assert!(lazy.is_unloaded("word/styles.xml"));
        assert!(lazy.is_unloaded("word/media/img1.png"));

        lazy.write_part(
            "word/document.xml",
            b"<w:document><w:body/></w:document>".to_vec(),
        );
        let (committed, stats) = lazy.commit_zip().expect("commit_zip");
        assert!(stats.reused_intact_parts.contains(&"word/styles.xml".to_string()));
        assert!(stats.reused_intact_parts.contains(&"word/media/img1.png".to_string()));
        assert_eq!(stats.rewritten_parts, vec!["word/document.xml"]);

        let reopened = OoxmlPackage::from_zip_bytes(&committed).expect("reopen committed zip");
        assert_eq!(reopened.get_part("word/media/img1.png"), Some(&[1, 2, 3, 4][..]));
    }
}

#[cfg(test)]
mod xml_utf8_tests {
    use super::extract_tag_blocks;

    #[test]
    fn extracts_unicode_text_without_splitting_utf8() {
        let xml = "<root>ñ<w:t>± π café 中文 🧪</w:t><w:t>áβ</w:t></root>";
        assert_eq!(
            extract_tag_blocks(xml, "w:t"),
            vec!["<w:t>± π café 中文 🧪</w:t>", "<w:t>áβ</w:t>"],
        );
    }

    #[test]
    fn extracts_nested_unicode_blocks_and_ignores_similar_tag_names() {
        let xml = "<r><w:p>α<w:pPr>ñ</w:pPr><w:p>π</w:p>±<w:p/>🧪</w:p><w:p>é</w:p></r>";
        assert_eq!(
            extract_tag_blocks(xml, "w:p"),
            vec!["<w:p>α<w:pPr>ñ</w:pPr><w:p>π</w:p>±<w:p/>🧪</w:p>", "<w:p>é</w:p>"],
        );
    }
}
