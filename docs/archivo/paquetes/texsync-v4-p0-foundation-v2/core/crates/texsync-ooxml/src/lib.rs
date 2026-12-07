// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-ooxml` — Bidirectional OOXML (`.docx` & `.pptx`) codec, canonical IR
//! adapter, embedded IR manifest (`customXml/texsync-ir.json`), hardened ZIP
//! container (Store + DEFLATE with anti-Zip-Slip & anti-ZIP-bomb enforcement),
//! and optional `ooxmlsdk` lazy part-loading adapter for TeXSync v4.

#![forbid(unsafe_code)]

pub mod docx_codec;
pub mod ir_adapter;
pub mod manifest;
pub mod pptx_codec;

use std::collections::BTreeMap;
use std::fmt;
#[cfg(feature = "deflate")]
use std::io::{Read, Write};

use texsync_ir::limits::ResourceLimits;
use texsync_ir::security::{validate_zip_budget, validate_zip_entry_path};
use texsync_math::{MathAst, MathError, latex_to_ast};

pub use docx_codec::DocxCodec;
pub use ir_adapter::{
    CANONICAL_SIDEBAR_PART_PATH, CanonicalOoxmlAdapter, build_escaped_content_types,
};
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
    #[must_use]
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::Docx => "docx",
            Self::Pptx => "pptx",
        }
    }

    #[must_use]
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
    #[must_use]
    pub fn plain(text: impl Into<String>) -> Self {
        Self::Text {
            text: text.into(),
            bold: false,
            italic: false,
            code: false,
        }
    }

    #[must_use]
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
    #[must_use]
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
    /// Encodes `ir` into an [`OoxmlPackage`].
    ///
    /// # Errors
    /// Returns [`OoxmlError`] if encoding fails.
    fn encode(&self, ir: &Ir) -> Result<OoxmlPackage, OoxmlError>;
    /// Decodes an [`OoxmlPackage`] into `Ir`.
    ///
    /// # Errors
    /// Returns [`OoxmlError`] if required parts are missing or invalid.
    fn decode(&self, package: &OoxmlPackage) -> Result<Ir, OoxmlError>;
    /// Reconciles `ir` against an existing [`OoxmlPackage`], reusing untouched parts.
    ///
    /// # Errors
    /// Returns [`OoxmlError`] if reconciliation or encoding fails.
    fn reconcile_encode(
        &self,
        ir: &Ir,
        existing: &OoxmlPackage,
    ) -> Result<(OoxmlPackage, ReconciliationReport), OoxmlError>;
}

// ---------------------------------------------------------------------------
// In-Memory OOXML Package + Hardened ZIP (Store Method 0 + DEFLATE Method 8)
// ---------------------------------------------------------------------------

/// In-memory representation of an Open Packaging Conventions (OPC) ZIP archive.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct OoxmlPackage {
    parts: BTreeMap<String, Vec<u8>>,
}

impl OoxmlPackage {
    #[must_use]
    pub fn new() -> Self {
        Self {
            parts: BTreeMap::new(),
        }
    }

    pub fn insert_part(&mut self, path: String, data: Vec<u8>) {
        self.parts.insert(path, data);
    }

    #[must_use]
    pub fn get_part(&self, path: &str) -> Option<&[u8]> {
        self.parts.get(path).map(Vec::as_slice)
    }

    #[must_use]
    pub fn get_part_str(&self, path: &str) -> Option<&str> {
        self.parts
            .get(path)
            .and_then(|b| std::str::from_utf8(b).ok())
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

    /// Serializes all package parts into a valid ZIP archive (DEFLATE method 8 when the
    /// `deflate` feature is active, or Store method 0 otherwise, with IEEE CRC-32).
    #[must_use]
    pub fn to_zip_bytes(&self) -> Vec<u8> {
        write_zip_entries(self.parts.iter().map(|(k, v)| (k.as_str(), v.as_slice())))
    }

    /// Reads a ZIP archive (Store method 0 or DEFLATE method 8) into an [`OoxmlPackage`],
    /// enforcing default [`ResourceLimits`], [`validate_zip_entry_path`], and
    /// [`validate_zip_budget`].
    ///
    /// # Errors
    /// Returns [`OoxmlError::InvalidZip`] on malformed ZIP structures, Zip Slip paths,
    /// ZIP bomb budget violations, unsupported compression methods, or CRC-32 mismatches.
    pub fn from_zip_bytes(bytes: &[u8]) -> Result<Self, OoxmlError> {
        Self::from_zip_bytes_with_limits(bytes, &ResourceLimits::default())
    }

    /// Reads a ZIP archive into an [`OoxmlPackage`] using caller-provided [`ResourceLimits`].
    ///
    /// # Errors
    /// Returns [`OoxmlError::InvalidZip`] on Zip Slip, ZIP bomb, CRC mismatch, or format errors.
    pub fn from_zip_bytes_with_limits(
        bytes: &[u8],
        limits: &ResourceLimits,
    ) -> Result<Self, OoxmlError> {
        let entries = index_zip_entries(bytes, limits)?;
        let mut pkg = Self::new();
        let mut total_entries = 0usize;
        let mut total_compressed = 0u64;
        let mut total_uncompressed = 0u64;

        for (name, span) in entries {
            let safe_name = validate_zip_entry_path(&name)
                .map_err(|err| OoxmlError::InvalidZip(format!("Zip Slip rejected: {err}")))?;

            let end = span
                .data_offset
                .checked_add(span.compressed_size)
                .ok_or_else(|| OoxmlError::InvalidZip(format!("offset overflow for {safe_name}")))?;
            let raw_slice = bytes
                .get(span.data_offset..end)
                .ok_or_else(|| OoxmlError::InvalidZip(format!("truncated part {safe_name}")))?;

            let remaining_budget = limits
                .max_zip_uncompressed_bytes
                .saturating_sub(total_uncompressed);

            let payload = match span.method {
                0 => {
                    if (raw_slice.len() as u64) > remaining_budget {
                        return Err(OoxmlError::InvalidZip(format!(
                            "ZIP bomb rejected: part {safe_name} exceeds uncompressed budget"
                        )));
                    }
                    raw_slice.to_vec()
                }
                8 => decompress_deflate_bounded(raw_slice, remaining_budget, &safe_name)?,
                other => {
                    return Err(OoxmlError::InvalidZip(format!(
                        "unsupported ZIP compression method {other} for {safe_name}"
                    )));
                }
            };

            total_entries = total_entries.checked_add(1).ok_or_else(|| {
                OoxmlError::InvalidZip("ZIP entry count overflow".to_string())
            })?;
            total_compressed = total_compressed
                .checked_add(raw_slice.len() as u64)
                .ok_or_else(|| OoxmlError::InvalidZip("ZIP compressed size overflow".to_string()))?;
            total_uncompressed = total_uncompressed
                .checked_add(payload.len() as u64)
                .ok_or_else(|| {
                    OoxmlError::InvalidZip("ZIP uncompressed size overflow".to_string())
                })?;

            validate_zip_budget(total_entries, total_compressed, total_uncompressed, limits)
                .map_err(|err| OoxmlError::InvalidZip(format!("ZIP bomb rejected: {err}")))?;

            if crc32_ieee(&payload) != span.crc32 {
                return Err(OoxmlError::InvalidZip(format!(
                    "CRC-32 mismatch for {safe_name}"
                )));
            }

            if !safe_name.ends_with('/') {
                pkg.insert_part(safe_name, payload);
            }
        }
        Ok(pkg)
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) struct ZipEntrySpan {
    pub data_offset: usize,
    pub compressed_size: usize,
    pub uncompressed_size: usize,
    pub method: u16,
    pub crc32: u32,
}

#[cfg(feature = "deflate")]
fn decompress_deflate_bounded(
    compressed: &[u8],
    max_output_bytes: u64,
    part_name: &str,
) -> Result<Vec<u8>, OoxmlError> {
    let cap = max_output_bytes.saturating_add(1);
    let decoder = flate2::read::DeflateDecoder::new(compressed);
    let mut limited = decoder.take(cap);
    let mut out = Vec::new();
    limited.read_to_end(&mut out).map_err(|err| {
        OoxmlError::InvalidZip(format!("DEFLATE decompression failed for {part_name}: {err}"))
    })?;
    if (out.len() as u64) > max_output_bytes {
        return Err(OoxmlError::InvalidZip(format!(
            "ZIP bomb rejected: DEFLATE expansion of {part_name} exceeded {max_output_bytes} bytes"
        )));
    }
    Ok(out)
}

#[cfg(not(feature = "deflate"))]
fn decompress_deflate_bounded(
    _compressed: &[u8],
    _max_output_bytes: u64,
    part_name: &str,
) -> Result<Vec<u8>, OoxmlError> {
    Err(OoxmlError::InvalidZip(format!(
        "ZIP entry {part_name} uses DEFLATE (method 8), which requires the `deflate` feature"
    )))
}

#[cfg(feature = "deflate")]
fn compress_for_zip(data: &[u8]) -> (u16, Vec<u8>) {
    let mut encoder =
        flate2::write::DeflateEncoder::new(Vec::new(), flate2::Compression::default());
    if encoder.write_all(data).is_ok() {
        if let Ok(compressed) = encoder.finish() {
            if compressed.len() < data.len() {
                return (8, compressed);
            }
        }
    }
    (0, data.to_vec())
}

#[cfg(not(feature = "deflate"))]
fn compress_for_zip(data: &[u8]) -> (u16, Vec<u8>) {
    (0, data.to_vec())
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

pub(crate) fn write_zip_entries<'a>(
    entries: impl IntoIterator<Item = (&'a str, &'a [u8])>,
) -> Vec<u8> {
    let mut out = Vec::new();
    let mut central_dir = Vec::new();
    let mut count: u16 = 0;

    for (name, data) in entries {
        let name_bytes = name.as_bytes();
        let crc = crc32_ieee(data);
        let uncompressed_size = data.len() as u32;
        let (method, payload) = compress_for_zip(data);
        let compressed_size = payload.len() as u32;
        let local_offset = out.len() as u32;

        // Local file header (PK\x03\x04)
        out.extend_from_slice(&0x0403_4B50u32.to_le_bytes());
        out.extend_from_slice(&20u16.to_le_bytes()); // version needed
        out.extend_from_slice(&0u16.to_le_bytes()); // flags
        out.extend_from_slice(&method.to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes()); // mod time
        out.extend_from_slice(&0u16.to_le_bytes()); // mod date
        out.extend_from_slice(&crc.to_le_bytes());
        out.extend_from_slice(&compressed_size.to_le_bytes());
        out.extend_from_slice(&uncompressed_size.to_le_bytes());
        out.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes()); // extra len
        out.extend_from_slice(name_bytes);
        out.extend_from_slice(&payload);

        // Central directory header (PK\x01\x02)
        central_dir.extend_from_slice(&0x0201_4B50u32.to_le_bytes());
        central_dir.extend_from_slice(&20u16.to_le_bytes()); // version made by
        central_dir.extend_from_slice(&20u16.to_le_bytes()); // version needed
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // flags
        central_dir.extend_from_slice(&method.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // mod time
        central_dir.extend_from_slice(&0u16.to_le_bytes()); // mod date
        central_dir.extend_from_slice(&crc.to_le_bytes());
        central_dir.extend_from_slice(&compressed_size.to_le_bytes());
        central_dir.extend_from_slice(&uncompressed_size.to_le_bytes());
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

pub(crate) fn index_zip_entries(
    bytes: &[u8],
    limits: &ResourceLimits,
) -> Result<BTreeMap<String, ZipEntrySpan>, OoxmlError> {
    if let Some(map) = try_index_via_central_directory(bytes, limits)? {
        return Ok(map);
    }
    index_via_local_headers(bytes, limits)
}

fn find_eocd_offset(bytes: &[u8]) -> Option<usize> {
    if bytes.len() < 22 {
        return None;
    }
    let min_pos = bytes.len().saturating_sub(22 + 65_535);
    let mut pos = bytes.len() - 22;
    loop {
        if bytes[pos..pos + 4] == 0x0605_4B50u32.to_le_bytes() {
            return Some(pos);
        }
        if pos == min_pos {
            return None;
        }
        pos -= 1;
    }
}

fn try_index_via_central_directory(
    bytes: &[u8],
    limits: &ResourceLimits,
) -> Result<Option<BTreeMap<String, ZipEntrySpan>>, OoxmlError> {
    let Some(eocd_pos) = find_eocd_offset(bytes) else {
        return Ok(None);
    };
    let entry_count = u16::from_le_bytes([bytes[eocd_pos + 10], bytes[eocd_pos + 11]]) as usize;
    let cd_size = u32::from_le_bytes([
        bytes[eocd_pos + 12],
        bytes[eocd_pos + 13],
        bytes[eocd_pos + 14],
        bytes[eocd_pos + 15],
    ]) as usize;
    let cd_offset = u32::from_le_bytes([
        bytes[eocd_pos + 16],
        bytes[eocd_pos + 17],
        bytes[eocd_pos + 18],
        bytes[eocd_pos + 19],
    ]) as usize;

    limits
        .validate_zip_entries(entry_count)
        .map_err(|err| OoxmlError::InvalidZip(format!("ZIP bomb rejected: {err}")))?;

    let cd_end = cd_offset
        .checked_add(cd_size)
        .ok_or_else(|| OoxmlError::InvalidZip("central directory offset overflow".to_string()))?;
    if cd_end > bytes.len() {
        return Err(OoxmlError::InvalidZip(
            "truncated ZIP central directory".to_string(),
        ));
    }

    let mut map = BTreeMap::new();
    let mut pos = cd_offset;
    let mut seen = 0usize;
    let mut total_compressed = 0u64;
    let mut total_uncompressed = 0u64;

    while pos < cd_end && seen < entry_count {
        if pos + 46 > cd_end {
            return Err(OoxmlError::InvalidZip(
                "truncated central directory header".to_string(),
            ));
        }
        let sig = u32::from_le_bytes([bytes[pos], bytes[pos + 1], bytes[pos + 2], bytes[pos + 3]]);
        if sig != 0x0201_4B50 {
            return Err(OoxmlError::InvalidZip(format!(
                "unexpected central directory signature 0x{sig:08x} at offset {pos}"
            )));
        }

        let method = u16::from_le_bytes([bytes[pos + 10], bytes[pos + 11]]);
        let crc32 = u32::from_le_bytes([
            bytes[pos + 16],
            bytes[pos + 17],
            bytes[pos + 18],
            bytes[pos + 19],
        ]);
        let compressed_size = u32::from_le_bytes([
            bytes[pos + 20],
            bytes[pos + 21],
            bytes[pos + 22],
            bytes[pos + 23],
        ]) as usize;
        let uncompressed_size = u32::from_le_bytes([
            bytes[pos + 24],
            bytes[pos + 25],
            bytes[pos + 26],
            bytes[pos + 27],
        ]) as usize;
        let name_len = u16::from_le_bytes([bytes[pos + 28], bytes[pos + 29]]) as usize;
        let extra_len = u16::from_le_bytes([bytes[pos + 30], bytes[pos + 31]]) as usize;
        let comment_len = u16::from_le_bytes([bytes[pos + 32], bytes[pos + 33]]) as usize;
        let local_offset = u32::from_le_bytes([
            bytes[pos + 42],
            bytes[pos + 43],
            bytes[pos + 44],
            bytes[pos + 45],
        ]) as usize;

        let name_start = pos + 46;
        let name_end = name_start
            .checked_add(name_len)
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP entry name length overflow".to_string()))?;
        let next_pos = name_end
            .checked_add(extra_len)
            .and_then(|v| v.checked_add(comment_len))
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP CD header length overflow".to_string()))?;
        if next_pos > cd_end {
            return Err(OoxmlError::InvalidZip(
                "truncated central directory entry".to_string(),
            ));
        }

        let raw_name = std::str::from_utf8(&bytes[name_start..name_end])
            .map_err(|_| OoxmlError::InvalidZip("non-UTF-8 ZIP part path".to_string()))?;
        let safe_name = validate_zip_entry_path(raw_name)
            .map_err(|err| OoxmlError::InvalidZip(format!("Zip Slip rejected: {err}")))?;

        // Validate local file header to find exact payload offset.
        if local_offset + 30 > bytes.len() {
            return Err(OoxmlError::InvalidZip(
                "truncated local file header".to_string(),
            ));
        }
        let local_sig = u32::from_le_bytes([
            bytes[local_offset],
            bytes[local_offset + 1],
            bytes[local_offset + 2],
            bytes[local_offset + 3],
        ]);
        if local_sig != 0x0403_4B50 {
            return Err(OoxmlError::InvalidZip(format!(
                "invalid local header signature 0x{local_sig:08x} for {safe_name}"
            )));
        }
        let local_name_len =
            u16::from_le_bytes([bytes[local_offset + 26], bytes[local_offset + 27]]) as usize;
        let local_extra_len =
            u16::from_le_bytes([bytes[local_offset + 28], bytes[local_offset + 29]]) as usize;
        let data_offset = local_offset
            .checked_add(30)
            .and_then(|v| v.checked_add(local_name_len))
            .and_then(|v| v.checked_add(local_extra_len))
            .ok_or_else(|| OoxmlError::InvalidZip("local data offset overflow".to_string()))?;
        let data_end = data_offset
            .checked_add(compressed_size)
            .ok_or_else(|| OoxmlError::InvalidZip("entry payload size overflow".to_string()))?;
        if data_end > bytes.len() {
            return Err(OoxmlError::InvalidZip(format!(
                "truncated ZIP entry payload for {safe_name}"
            )));
        }

        seen += 1;
        total_compressed = total_compressed
            .checked_add(compressed_size as u64)
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP compressed total overflow".to_string()))?;
        total_uncompressed = total_uncompressed
            .checked_add(uncompressed_size as u64)
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP uncompressed total overflow".to_string()))?;

        validate_zip_budget(seen, total_compressed, total_uncompressed, limits)
            .map_err(|err| OoxmlError::InvalidZip(format!("ZIP bomb rejected: {err}")))?;

        map.insert(
            safe_name,
            ZipEntrySpan {
                data_offset,
                compressed_size,
                uncompressed_size,
                method,
                crc32,
            },
        );
        pos = next_pos;
    }

    Ok(Some(map))
}

fn index_via_local_headers(
    bytes: &[u8],
    limits: &ResourceLimits,
) -> Result<BTreeMap<String, ZipEntrySpan>, OoxmlError> {
    let mut map = BTreeMap::new();
    let mut pos = 0usize;
    let mut seen = 0usize;
    let mut total_compressed = 0u64;
    let mut total_uncompressed = 0u64;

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
            return Err(OoxmlError::InvalidZip(
                "truncated local file header".to_string(),
            ));
        }
        let method = u16::from_le_bytes([bytes[pos + 8], bytes[pos + 9]]);
        let crc32 = u32::from_le_bytes([
            bytes[pos + 14],
            bytes[pos + 15],
            bytes[pos + 16],
            bytes[pos + 17],
        ]);
        let compressed_size = u32::from_le_bytes([
            bytes[pos + 18],
            bytes[pos + 19],
            bytes[pos + 20],
            bytes[pos + 21],
        ]) as usize;
        let uncompressed_size = u32::from_le_bytes([
            bytes[pos + 22],
            bytes[pos + 23],
            bytes[pos + 24],
            bytes[pos + 25],
        ]) as usize;
        let name_len = u16::from_le_bytes([bytes[pos + 26], bytes[pos + 27]]) as usize;
        let extra_len = u16::from_le_bytes([bytes[pos + 28], bytes[pos + 29]]) as usize;
        let name_start = pos + 30;
        let data_offset = name_start
            .checked_add(name_len)
            .and_then(|v| v.checked_add(extra_len))
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP header length overflow".to_string()))?;
        let data_end = data_offset
            .checked_add(compressed_size)
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP payload size overflow".to_string()))?;
        if data_end > bytes.len() {
            return Err(OoxmlError::InvalidZip(
                "truncated ZIP entry payload".to_string(),
            ));
        }

        let raw_name = std::str::from_utf8(&bytes[name_start..name_start + name_len])
            .map_err(|_| OoxmlError::InvalidZip("non-UTF-8 ZIP part path".to_string()))?;
        let safe_name = validate_zip_entry_path(raw_name)
            .map_err(|err| OoxmlError::InvalidZip(format!("Zip Slip rejected: {err}")))?;

        seen += 1;
        total_compressed = total_compressed
            .checked_add(compressed_size as u64)
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP compressed total overflow".to_string()))?;
        total_uncompressed = total_uncompressed
            .checked_add(uncompressed_size as u64)
            .ok_or_else(|| OoxmlError::InvalidZip("ZIP uncompressed total overflow".to_string()))?;
        validate_zip_budget(seen, total_compressed, total_uncompressed, limits)
            .map_err(|err| OoxmlError::InvalidZip(format!("ZIP bomb rejected: {err}")))?;

        map.insert(
            safe_name,
            ZipEntrySpan {
                data_offset,
                compressed_size,
                uncompressed_size,
                method,
                crc32,
            },
        );
        pos = data_end;
    }
    Ok(map)
}

// ---------------------------------------------------------------------------
// Shared XML Utility Helpers (UTF-8 char-boundary safe)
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
            } else if xml[scan..].starts_with(&open_prefix) {
                let next_c = xml[scan + open_prefix.len()..].chars().next();
                if matches!(
                    next_c,
                    Some('>') | Some(' ') | Some('/') | Some('\t') | Some('\n')
                ) {
                    if let Some(inner_gt) = xml[scan..].find('>') {
                        if !xml[scan..scan + inner_gt].ends_with('/') {
                            depth += 1;
                        }
                        scan += inner_gt + 1;
                        continue;
                    }
                }
                let step = xml[scan..].chars().next().map_or(1, char::len_utf8);
                scan += step;
            } else {
                let step = xml[scan..].chars().next().map_or(1, char::len_utf8);
                scan += step;
            }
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

    use texsync_ir::limits::ResourceLimits;

    use crate::{
        OoxmlError, ZipEntrySpan, decompress_deflate_bounded, index_zip_entries, write_zip_entries,
    };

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
        limits: ResourceLimits,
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
        ///
        /// # Errors
        /// Returns [`OoxmlError::InvalidZip`] if archive validation fails.
        pub fn open_lazy(archive_bytes: Vec<u8>) -> Result<Self, OoxmlError> {
            let limits = ResourceLimits::default();
            let index = index_zip_entries(&archive_bytes, &limits)?;
            let slots = index
                .into_iter()
                .map(|(name, span)| (name, PartSlot::Unloaded(span)))
                .collect();
            Ok(Self {
                backing_archive: archive_bytes,
                limits,
                slots,
            })
        }

        /// Returns `true` if a part has not yet been materialized into memory.
        #[must_use]
        pub fn is_unloaded(&self, path: &str) -> bool {
            matches!(self.slots.get(path), Some(PartSlot::Unloaded(_)))
        }

        /// Lazily loads a part into memory on first read.
        ///
        /// # Errors
        /// Returns [`OoxmlError::InvalidZip`] if the part is truncated or fails decompression.
        pub fn read_part(&mut self, path: &str) -> Result<Option<&[u8]>, OoxmlError> {
            let span_to_load = match self.slots.get(path) {
                Some(PartSlot::Unloaded(span)) => Some(*span),
                Some(PartSlot::Loaded(_) | PartSlot::Dirty(_)) => None,
                None => return Ok(None),
            };
            if let Some(span) = span_to_load {
                let raw = self
                    .backing_archive
                    .get(span.data_offset..span.data_offset + span.compressed_size)
                    .ok_or_else(|| OoxmlError::InvalidZip(format!("truncated part {path}")))?;
                let bytes = match span.method {
                    0 => raw.to_vec(),
                    8 => decompress_deflate_bounded(raw, self.limits.max_zip_uncompressed_bytes, path)?,
                    m => {
                        return Err(OoxmlError::InvalidZip(format!(
                            "unsupported compression method {m} for {path}"
                        )));
                    }
                };
                self.slots.insert(path.to_string(), PartSlot::Loaded(bytes));
            }
            Ok(match self.slots.get(path) {
                Some(PartSlot::Loaded(b) | PartSlot::Dirty(b)) => Some(b.as_slice()),
                _ => None,
            })
        }

        /// Replaces or inserts a part, marking it dirty for rewrite on commit.
        pub fn write_part(&mut self, path: impl Into<String>, data: Vec<u8>) {
            self.slots.insert(path.into(), PartSlot::Dirty(data));
        }

        /// Emits a new ZIP archive reusing untouched parts directly from the backing buffer.
        ///
        /// # Errors
        /// Returns [`OoxmlError::InvalidZip`] if any backing part cannot be read.
        pub fn commit_zip(&self) -> Result<(Vec<u8>, LazyCommitStats), OoxmlError> {
            let mut materialized: Vec<(String, Vec<u8>)> = Vec::with_capacity(self.slots.len());
            let mut reused_intact_parts = Vec::new();
            let mut rewritten_parts = Vec::new();

            for (name, slot) in &self.slots {
                match slot {
                    PartSlot::Unloaded(span) => {
                        let raw = self
                            .backing_archive
                            .get(span.data_offset..span.data_offset + span.compressed_size)
                            .ok_or_else(|| {
                                OoxmlError::InvalidZip(format!("truncated backing part {name}"))
                            })?;
                        let bytes = match span.method {
                            0 => raw.to_vec(),
                            8 => decompress_deflate_bounded(
                                raw,
                                self.limits.max_zip_uncompressed_bytes,
                                name,
                            )?,
                            m => {
                                return Err(OoxmlError::InvalidZip(format!(
                                    "unsupported compression method {m} for {name}"
                                )));
                            }
                        };
                        materialized.push((name.clone(), bytes));
                        reused_intact_parts.push(name.clone());
                    }
                    PartSlot::Loaded(bytes) => {
                        materialized.push((name.clone(), bytes.clone()));
                        reused_intact_parts.push(name.clone());
                    }
                    PartSlot::Dirty(bytes) => {
                        materialized.push((name.clone(), bytes.clone()));
                        rewritten_parts.push(name.clone());
                    }
                }
            }

            let out = write_zip_entries(
                materialized
                    .iter()
                    .map(|(k, v)| (k.as_str(), v.as_slice())),
            );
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

#[cfg(test)]
mod security_tests {
    use super::*;

    #[test]
    fn extract_tag_blocks_handles_multibyte_utf8_without_panicking() {
        let xml = "<w:p><w:r><w:t>Diseño de Controladores: Acción (ñ, á, é, í, ó, ú, ∑, α)</w:t></w:r></w:p>";
        let blocks = extract_tag_blocks(xml, "w:p");
        assert_eq!(blocks.len(), 1);
        assert!(blocks[0].contains("Diseño"));
        assert!(blocks[0].contains("∑"));
    }

    #[test]
    fn from_zip_bytes_rejects_zip_slip_paths() {
        let malicious = write_zip_entries([("../../evil.xml", b"<evil/>".as_slice())]);
        let err = OoxmlPackage::from_zip_bytes(&malicious)
            .expect_err("Zip Slip path must be rejected");
        assert!(matches!(err, OoxmlError::InvalidZip(_)));

        let backslash = write_zip_entries([(r"word\evil.xml", b"<evil/>".as_slice())]);
        let err_bs = OoxmlPackage::from_zip_bytes(&backslash)
            .expect_err("Backslash path must be rejected");
        assert!(matches!(err_bs, OoxmlError::InvalidZip(_)));
    }

    #[test]
    fn from_zip_bytes_enforces_resource_limits_against_zip_bomb() {
        let mut pkg = OoxmlPackage::new();
        // Highly compressible payload (256 KiB of spaces) triggers ratio > 100:1 under DEFLATE
        // and exceeds a tight uncompressed budget under any mode.
        pkg.insert_part("word/document.xml".to_string(), vec![b' '; 262_144]);
        let zip_bytes = pkg.to_zip_bytes();

        let tight_limits = ResourceLimits {
            max_zip_uncompressed_bytes: 65_536,
            max_zip_compression_ratio: 10,
            ..ResourceLimits::default()
        };
        let err = OoxmlPackage::from_zip_bytes_with_limits(&zip_bytes, &tight_limits)
            .expect_err("ZIP bomb exceeding budget/ratio must be rejected");
        assert!(matches!(err, OoxmlError::InvalidZip(_)));
    }

    #[test]
    fn zip_round_trip_preserves_utf8_parts() {
        let mut pkg = OoxmlPackage::new();
        let content = "<w:document><w:body><w:p><w:r><w:t>Ecuación: áéíóúñ — TeXSync</w:t></w:r></w:p></w:body></w:document>";
        pkg.insert_part("word/document.xml".to_string(), content.as_bytes().to_vec());

        let zip_bytes = pkg.to_zip_bytes();
        let reopened = OoxmlPackage::from_zip_bytes(&zip_bytes).expect("valid ZIP must reopen");
        assert_eq!(reopened.get_part_str("word/document.xml"), Some(content));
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
        assert!(stats
            .reused_intact_parts
            .contains(&"word/styles.xml".to_string()));
        assert!(stats
            .reused_intact_parts
            .contains(&"word/media/img1.png".to_string()));
        assert_eq!(stats.rewritten_parts, vec!["word/document.xml"]);

        let reopened = OoxmlPackage::from_zip_bytes(&committed).expect("reopen committed zip");
        assert_eq!(
            reopened.get_part("word/media/img1.png"),
            Some(&[1, 2, 3, 4][..])
        );
    }
}
