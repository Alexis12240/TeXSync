// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Embedded IR manifest (`customXml/texsync-ir.json`) serialization, parsing,
//! and incremental reconciliation for `.docx` and `.pptx` packages.

use std::collections::{BTreeMap, BTreeSet};

use crate::{OoxmlError, OoxmlFormat};

/// Canonical package path for the embedded TeXSync IR manifest.
pub const MANIFEST_PART_PATH: &str = "customXml/texsync-ir.json";

/// Current manifest schema version.
pub const MANIFEST_SCHEMA_VERSION: u32 = 1;

/// Fingerprint entry linking a logical IR node to its OOXML part and content hash.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct NodeFingerprint {
    /// Stable IR node identifier (e.g., `blk-1`, `slide-2`).
    pub node_id: String,
    /// Target OOXML part path (e.g., `word/document.xml`, `ppt/slides/slide1.xml`).
    pub part_path: String,
    /// FNV-1a 64-bit hex digest of the canonical node representation.
    pub content_hash: String,
    /// Optional raw LaTeX source preserved for opaque/math reconciliation.
    pub opaque_tex: Option<String>,
}

/// Embedded manifest stored inside `customXml/texsync-ir.json`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct EmbeddedIrManifest {
    pub schema_version: u32,
    pub format: OoxmlFormat,
    pub ir_revision: u64,
    pub document_hash: String,
    pub nodes: Vec<NodeFingerprint>,
    pub preserved_bag_parts: Vec<String>,
}

/// Outcome of reconciling a newly encoded IR against an existing OOXML package.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct ReconciliationReport {
    pub unchanged_nodes: Vec<String>,
    pub modified_nodes: Vec<String>,
    pub added_nodes: Vec<String>,
    pub removed_nodes: Vec<String>,
    pub reused_zip_parts: Vec<String>,
}

/// Computes a deterministic 64-bit FNV-1a hex digest for content fingerprinting.
pub fn fnv1a_hex(data: &[u8]) -> String {
    let mut hash: u64 = 0xcbf29ce484222325;
    for &b in data {
        hash ^= u64::from(b);
        hash = hash.wrapping_mul(0x100000001b3);
    }
    format!("{hash:016x}")
}

impl EmbeddedIrManifest {
    /// Creates a new manifest from node fingerprints and preserved part paths.
    pub fn new(
        format: OoxmlFormat,
        ir_revision: u64,
        nodes: Vec<NodeFingerprint>,
        preserved_bag_parts: Vec<String>,
    ) -> Self {
        let mut combined = String::new();
        for n in &nodes {
            combined.push_str(&n.node_id);
            combined.push(':');
            combined.push_str(&n.content_hash);
            combined.push(';');
        }
        let document_hash = fnv1a_hex(combined.as_bytes());
        Self {
            schema_version: MANIFEST_SCHEMA_VERSION,
            format,
            ir_revision,
            document_hash,
            nodes,
            preserved_bag_parts,
        }
    }

    /// Serializes this manifest into compact, valid JSON for `customXml/texsync-ir.json`.
    pub fn to_json(&self) -> String {
        let mut out = String::new();
        out.push_str("{\n");
        out.push_str(&format!("  \"schema_version\": {},\n", self.schema_version));
        out.push_str(&format!("  \"format\": \"{}\",\n", self.format.as_str()));
        out.push_str(&format!("  \"ir_revision\": {},\n", self.ir_revision));
        out.push_str(&format!(
            "  \"document_hash\": \"{}\",\n",
            json_escape(&self.document_hash)
        ));

        out.push_str("  \"nodes\": [");
        for (i, node) in self.nodes.iter().enumerate() {
            if i > 0 {
                out.push(',');
            }
            out.push_str("\n    {");
            out.push_str(&format!("\"node_id\": \"{}\", ", json_escape(&node.node_id)));
            out.push_str(&format!(
                "\"part_path\": \"{}\", ",
                json_escape(&node.part_path)
            ));
            out.push_str(&format!(
                "\"content_hash\": \"{}\"",
                json_escape(&node.content_hash)
            ));
            if let Some(ref tex) = node.opaque_tex {
                out.push_str(&format!(", \"opaque_tex\": \"{}\"", json_escape(tex)));
            }
            out.push('}');
        }
        if !self.nodes.is_empty() {
            out.push_str("\n  ");
        }
        out.push_str("],\n");

        out.push_str("  \"preserved_bag_parts\": [");
        for (i, part) in self.preserved_bag_parts.iter().enumerate() {
            if i > 0 {
                out.push_str(", ");
            }
            out.push('"');
            out.push_str(&json_escape(part));
            out.push('"');
        }
        out.push_str("]\n}\n");
        out
    }

    /// Parses an [`EmbeddedIrManifest`] from JSON bytes/text.
    pub fn from_json(json: &str) -> Result<Self, OoxmlError> {
        let mut parser = JsonParser::new(json);
        let root = parser.parse_value()?;
        let obj = root
            .as_object()
            .ok_or_else(|| OoxmlError::InvalidManifest("root must be a JSON object".to_string()))?;

        let schema_version = obj
            .get("schema_version")
            .and_then(JsonValue::as_u64)
            .ok_or_else(|| OoxmlError::InvalidManifest("missing schema_version".to_string()))?
            as u32;
        let format_str = obj
            .get("format")
            .and_then(JsonValue::as_str)
            .ok_or_else(|| OoxmlError::InvalidManifest("missing format".to_string()))?;
        let format = OoxmlFormat::from_str(format_str).ok_or_else(|| {
            OoxmlError::InvalidManifest(format!("unsupported format: {format_str}"))
        })?;
        let ir_revision = obj
            .get("ir_revision")
            .and_then(JsonValue::as_u64)
            .unwrap_or(0);
        let document_hash = obj
            .get("document_hash")
            .and_then(JsonValue::as_str)
            .unwrap_or_default()
            .to_string();

        let mut nodes = Vec::new();
        if let Some(arr) = obj.get("nodes").and_then(JsonValue::as_array) {
            for item in arr {
                let nobj = item.as_object().ok_or_else(|| {
                    OoxmlError::InvalidManifest("node entry must be an object".to_string())
                })?;
                let node_id = nobj
                    .get("node_id")
                    .and_then(JsonValue::as_str)
                    .ok_or_else(|| OoxmlError::InvalidManifest("missing node_id".to_string()))?
                    .to_string();
                let part_path = nobj
                    .get("part_path")
                    .and_then(JsonValue::as_str)
                    .unwrap_or_default()
                    .to_string();
                let content_hash = nobj
                    .get("content_hash")
                    .and_then(JsonValue::as_str)
                    .unwrap_or_default()
                    .to_string();
                let opaque_tex = nobj
                    .get("opaque_tex")
                    .and_then(JsonValue::as_str)
                    .map(ToString::to_string);
                nodes.push(NodeFingerprint {
                    node_id,
                    part_path,
                    content_hash,
                    opaque_tex,
                });
            }
        }

        let mut preserved_bag_parts = Vec::new();
        if let Some(arr) = obj
            .get("preserved_bag_parts")
            .and_then(JsonValue::as_array)
        {
            for item in arr {
                if let Some(s) = item.as_str() {
                    preserved_bag_parts.push(s.to_string());
                }
            }
        }

        Ok(Self {
            schema_version,
            format,
            ir_revision,
            document_hash,
            nodes,
            preserved_bag_parts,
        })
    }

    /// Reconciles a previous manifest against the current manifest, classifying
    /// node changes and listing ZIP parts that remain reusable.
    pub fn reconcile(
        previous: Option<&Self>,
        current: &Self,
        reused_zip_parts: Vec<String>,
    ) -> ReconciliationReport {
        let mut report = ReconciliationReport {
            reused_zip_parts,
            ..ReconciliationReport::default()
        };

        let Some(prev) = previous else {
            report.added_nodes = current.nodes.iter().map(|n| n.node_id.clone()).collect();
            return report;
        };

        let prev_map: BTreeMap<&str, &str> = prev
            .nodes
            .iter()
            .map(|n| (n.node_id.as_str(), n.content_hash.as_str()))
            .collect();
        let mut seen: BTreeSet<&str> = BTreeSet::new();

        for node in &current.nodes {
            seen.insert(node.node_id.as_str());
            match prev_map.get(node.node_id.as_str()) {
                Some(&old_hash) if old_hash == node.content_hash => {
                    report.unchanged_nodes.push(node.node_id.clone());
                }
                Some(_) => {
                    report.modified_nodes.push(node.node_id.clone());
                }
                None => {
                    report.added_nodes.push(node.node_id.clone());
                }
            }
        }

        for old in &prev.nodes {
            if !seen.contains(old.node_id.as_str()) {
                report.removed_nodes.push(old.node_id.clone());
            }
        }

        report
    }
}

fn json_escape(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for ch in s.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out
}

// ---------------------------------------------------------------------------
// Minimal pure-Rust JSON parser for EmbeddedIrManifest
// ---------------------------------------------------------------------------

#[derive(Debug)]
enum JsonValue {
    Null,
    Bool(bool),
    Number(u64),
    String(String),
    Array(Vec<JsonValue>),
    Object(BTreeMap<String, JsonValue>),
}

impl JsonValue {
    fn as_object(&self) -> Option<&BTreeMap<String, JsonValue>> {
        match self {
            Self::Object(map) => Some(map),
            _ => None,
        }
    }

    fn as_array(&self) -> Option<&[JsonValue]> {
        match self {
            Self::Array(arr) => Some(arr),
            _ => None,
        }
    }

    fn as_str(&self) -> Option<&str> {
        match self {
            Self::String(s) => Some(s),
            _ => None,
        }
    }

    fn as_u64(&self) -> Option<u64> {
        match self {
            Self::Number(n) => Some(*n),
            _ => None,
        }
    }
}

struct JsonParser<'a> {
    src: &'a str,
    pos: usize,
}

impl<'a> JsonParser<'a> {
    fn new(src: &'a str) -> Self {
        Self { src, pos: 0 }
    }

    fn rest(&self) -> &'a str {
        &self.src[self.pos..]
    }

    fn skip_ws(&mut self) {
        while let Some(c) = self.rest().chars().next() {
            if c.is_whitespace() {
                self.pos += c.len_utf8();
            } else {
                break;
            }
        }
    }

    fn parse_value(&mut self) -> Result<JsonValue, OoxmlError> {
        self.skip_ws();
        let ch = self
            .rest()
            .chars()
            .next()
            .ok_or_else(|| OoxmlError::InvalidManifest("unexpected end of JSON".to_string()))?;
        match ch {
            '{' => self.parse_object(),
            '[' => self.parse_array(),
            '"' => self.parse_string().map(JsonValue::String),
            't' if self.rest().starts_with("true") => {
                self.pos += 4;
                Ok(JsonValue::Bool(true))
            }
            'f' if self.rest().starts_with("false") => {
                self.pos += 5;
                Ok(JsonValue::Bool(false))
            }
            'n' if self.rest().starts_with("null") => {
                self.pos += 4;
                Ok(JsonValue::Null)
            }
            c if c.is_ascii_digit() => self.parse_u64().map(JsonValue::Number),
            other => Err(OoxmlError::InvalidManifest(format!(
                "unexpected JSON token '{other}' at byte {}",
                self.pos
            ))),
        }
    }

    fn parse_object(&mut self) -> Result<JsonValue, OoxmlError> {
        self.pos += 1; // '{'
        let mut map = BTreeMap::new();
        self.skip_ws();
        if self.rest().starts_with('}') {
            self.pos += 1;
            return Ok(JsonValue::Object(map));
        }
        loop {
            self.skip_ws();
            let key = self.parse_string()?;
            self.skip_ws();
            if !self.rest().starts_with(':') {
                return Err(OoxmlError::InvalidManifest(format!(
                    "expected ':' after key '{key}'"
                )));
            }
            self.pos += 1;
            let val = self.parse_value()?;
            map.insert(key, val);
            self.skip_ws();
            if self.rest().starts_with(',') {
                self.pos += 1;
            } else if self.rest().starts_with('}') {
                self.pos += 1;
                break;
            } else {
                return Err(OoxmlError::InvalidManifest(
                    "expected ',' or '}' in JSON object".to_string(),
                ));
            }
        }
        Ok(JsonValue::Object(map))
    }

    fn parse_array(&mut self) -> Result<JsonValue, OoxmlError> {
        self.pos += 1; // '['
        let mut arr = Vec::new();
        self.skip_ws();
        if self.rest().starts_with(']') {
            self.pos += 1;
            return Ok(JsonValue::Array(arr));
        }
        loop {
            let val = self.parse_value()?;
            arr.push(val);
            self.skip_ws();
            if self.rest().starts_with(',') {
                self.pos += 1;
            } else if self.rest().starts_with(']') {
                self.pos += 1;
                break;
            } else {
                return Err(OoxmlError::InvalidManifest(
                    "expected ',' or ']' in JSON array".to_string(),
                ));
            }
        }
        Ok(JsonValue::Array(arr))
    }

    fn parse_string(&mut self) -> Result<String, OoxmlError> {
        if !self.rest().starts_with('"') {
            return Err(OoxmlError::InvalidManifest(
                "expected '\"' for JSON string".to_string(),
            ));
        }
        self.pos += 1;
        let mut out = String::new();
        while let Some(ch) = self.rest().chars().next() {
            self.pos += ch.len_utf8();
            match ch {
                '"' => return Ok(out),
                '\\' => {
                    let esc = self.rest().chars().next().ok_or_else(|| {
                        OoxmlError::InvalidManifest("unterminated JSON escape".to_string())
                    })?;
                    self.pos += esc.len_utf8();
                    match esc {
                        '"' => out.push('"'),
                        '\\' => out.push('\\'),
                        '/' => out.push('/'),
                        'n' => out.push('\n'),
                        'r' => out.push('\r'),
                        't' => out.push('\t'),
                        'u' => {
                            if self.rest().len() < 4 {
                                return Err(OoxmlError::InvalidManifest(
                                    "short \\uXXXX escape".to_string(),
                                ));
                            }
                            let hex = &self.rest()[..4];
                            self.pos += 4;
                            let code = u32::from_str_radix(hex, 16).map_err(|_| {
                                OoxmlError::InvalidManifest(format!("invalid \\u{hex}"))
                            })?;
                            if let Some(c) = char::from_u32(code) {
                                out.push(c);
                            }
                        }
                        other => out.push(other),
                    }
                }
                c => out.push(c),
            }
        }
        Err(OoxmlError::InvalidManifest(
            "unterminated JSON string".to_string(),
        ))
    }

    fn parse_u64(&mut self) -> Result<u64, OoxmlError> {
        let start = self.pos;
        while let Some(c) = self.rest().chars().next() {
            if c.is_ascii_digit() {
                self.pos += 1;
            } else {
                break;
            }
        }
        self.src[start..self.pos].parse::<u64>().map_err(|_| {
            OoxmlError::InvalidManifest(format!(
                "invalid integer '{}'",
                &self.src[start..self.pos]
            ))
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn manifest_json_round_trip_and_reconcile() {
        let m1 = EmbeddedIrManifest::new(
            OoxmlFormat::Docx,
            1,
            vec![
                NodeFingerprint {
                    node_id: "blk-1".to_string(),
                    part_path: "word/document.xml".to_string(),
                    content_hash: fnv1a_hex(b"Intro"),
                    opaque_tex: None,
                },
                NodeFingerprint {
                    node_id: "blk-2".to_string(),
                    part_path: "word/document.xml".to_string(),
                    content_hash: fnv1a_hex(b"\\frac{a}{b}"),
                    opaque_tex: Some(r"\customMacro{x}".to_string()),
                },
            ],
            vec!["word/styles.xml".to_string()],
        );

        let json = m1.to_json();
        let parsed = EmbeddedIrManifest::from_json(&json).expect("manifest JSON should parse");
        assert_eq!(parsed, m1);

        let m2 = EmbeddedIrManifest::new(
            OoxmlFormat::Docx,
            2,
            vec![
                NodeFingerprint {
                    node_id: "blk-1".to_string(),
                    part_path: "word/document.xml".to_string(),
                    content_hash: fnv1a_hex(b"Intro"),
                    opaque_tex: None,
                },
                NodeFingerprint {
                    node_id: "blk-2".to_string(),
                    part_path: "word/document.xml".to_string(),
                    content_hash: fnv1a_hex(b"\\frac{a}{c}"),
                    opaque_tex: None,
                },
                NodeFingerprint {
                    node_id: "blk-3".to_string(),
                    part_path: "word/document.xml".to_string(),
                    content_hash: fnv1a_hex(b"Conclusion"),
                    opaque_tex: None,
                },
            ],
            vec!["word/styles.xml".to_string()],
        );

        let report = EmbeddedIrManifest::reconcile(
            Some(&parsed),
            &m2,
            vec!["word/styles.xml".to_string()],
        );
        assert_eq!(report.unchanged_nodes, vec!["blk-1"]);
        assert_eq!(report.modified_nodes, vec!["blk-2"]);
        assert_eq!(report.added_nodes, vec!["blk-3"]);
        assert!(report.removed_nodes.is_empty());
        assert_eq!(report.reused_zip_parts, vec!["word/styles.xml"]);
    }
}
