// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Pure-Rust BibTeX parser (`parse_bibtex`) hardened with [`MAX_BIB_BYTES`] and
//! [`MAX_BIB_VALUE_BYTES`] against `@string` expansion bombs, APA 7th / IEEE
//! reference formatters, and sanitized Zotero/Word OOXML citation field code
//! generators.

#![forbid(unsafe_code)]

use std::collections::BTreeMap;
use std::fmt;
use std::fmt::Write as _;

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

pub use texsync_ir::limits::{MAX_BIB_BYTES, MAX_BIB_VALUE_BYTES};
use texsync_ir::security::sanitize_cite_key;

/// Canonical BibTeX entry types.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum BibEntryType {
    Article,
    Book,
    InProceedings,
    InCollection,
    PhdThesis,
    MastersThesis,
    TechReport,
    Misc,
    Online,
    Other(String),
}

impl BibEntryType {
    #[must_use]
    pub fn from_raw(raw: &str) -> Self {
        match raw.to_ascii_lowercase().as_str() {
            "article" => Self::Article,
            "book" => Self::Book,
            "inproceedings" | "conference" => Self::InProceedings,
            "incollection" => Self::InCollection,
            "phdthesis" => Self::PhdThesis,
            "mastersthesis" => Self::MastersThesis,
            "techreport" => Self::TechReport,
            "misc" => Self::Misc,
            "online" | "electronic" => Self::Online,
            other => Self::Other(other.to_owned()),
        }
    }

    #[must_use]
    pub fn csl_type(&self) -> &'static str {
        match self {
            Self::Article => "article-journal",
            Self::Book => "book",
            Self::InProceedings => "paper-conference",
            Self::InCollection => "chapter",
            Self::PhdThesis | Self::MastersThesis => "thesis",
            Self::TechReport => "report",
            Self::Online => "webpage",
            Self::Misc | Self::Other(_) => "document",
        }
    }
}

/// Parsed author name split into family and given parts.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct BibAuthor {
    pub family: String,
    pub given: String,
}

impl BibAuthor {
    /// Parses a BibTeX `author` field into individual [`BibAuthor`] records.
    #[must_use]
    pub fn parse_list(raw: &str) -> Vec<Self> {
        split_authors(raw)
            .into_iter()
            .filter_map(|part| {
                let trimmed = part.trim();
                if trimmed.is_empty() {
                    return None;
                }
                if let Some((family, given)) = trimmed.split_once(',') {
                    Some(Self {
                        family: normalize_whitespace(family),
                        given: normalize_whitespace(given),
                    })
                } else {
                    let tokens: Vec<&str> = trimmed.split_whitespace().collect();
                    match tokens.as_slice() {
                        [] => None,
                        [single] => Some(Self {
                            family: (*single).to_owned(),
                            given: String::new(),
                        }),
                        [given @ .., family] => Some(Self {
                            family: (*family).to_owned(),
                            given: given.join(" "),
                        }),
                    }
                }
            })
            .collect()
    }

    /// Formats initials from the given name (e.g., `"Oliver Alexis"` -> `"O. A."`).
    #[must_use]
    pub fn initials(&self) -> String {
        self.given
            .split_whitespace()
            .filter_map(|part| part.chars().next())
            .map(|ch| format!("{ch}."))
            .collect::<Vec<_>>()
            .join(" ")
    }
}

/// A single parsed BibTeX bibliography entry.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct BibEntry {
    pub entry_type: BibEntryType,
    pub cite_key: String,
    pub fields: BTreeMap<String, String>,
}

impl BibEntry {
    #[must_use]
    pub fn field(&self, name: &str) -> Option<&str> {
        self.fields
            .get(&name.to_ascii_lowercase())
            .map(String::as_str)
    }

    #[must_use]
    pub fn title(&self) -> &str {
        self.field("title").unwrap_or("Untitled")
    }

    #[must_use]
    pub fn year(&self) -> &str {
        self.field("year").unwrap_or("n.d.")
    }

    #[must_use]
    pub fn authors(&self) -> Vec<BibAuthor> {
        self.field("author")
            .or_else(|| self.field("editor"))
            .map(BibAuthor::parse_list)
            .unwrap_or_default()
    }
}

/// Parsed collection of BibTeX entries and `@string` macro definitions.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct BibDatabase {
    pub entries: Vec<BibEntry>,
    pub strings: BTreeMap<String, String>,
}

impl BibDatabase {
    #[must_use]
    pub fn get(&self, cite_key: &str) -> Option<&BibEntry> {
        self.entries.iter().find(|e| e.cite_key == cite_key)
    }
}

/// Error returned when BibTeX input contains malformed syntax or exceeds safety limits.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct BibParseError {
    pub line: usize,
    pub column: usize,
    pub message: String,
}

impl fmt::Display for BibParseError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(
            f,
            "BibTeX parse error at {}:{}: {}",
            self.line, self.column, self.message
        )
    }
}

impl std::error::Error for BibParseError {}

/// Parses a BibTeX `.bib` string into a [`BibDatabase`].
///
/// Supports `@string` macro definitions, `#` string concatenation, nested `{...}` braces,
/// quoted `"..."` values, bare numbers, `%` line comments, and `@comment`/`@preamble` blocks.
///
/// Enforces [`MAX_BIB_BYTES`] on raw input and cumulative expanded text, and
/// [`MAX_BIB_VALUE_BYTES`] on every individual field or `@string` expansion to
/// neutralize exponential `@string` bombs.
///
/// # Errors
/// Returns [`BibParseError`] if the input is truncated, syntactically invalid,
/// or exceeds [`MAX_BIB_BYTES`] / [`MAX_BIB_VALUE_BYTES`].
pub fn parse_bibtex(input: &str) -> Result<BibDatabase, BibParseError> {
    if input.len() > MAX_BIB_BYTES {
        return Err(BibParseError {
            line: 1,
            column: 1,
            message: format!(
                "BibTeX input size {} exceeds MAX_BIB_BYTES ({MAX_BIB_BYTES})",
                input.len()
            ),
        });
    }
    let mut parser = BibParser::new(input);
    parser.parse_all()
}

struct BibParser<'a> {
    bytes: &'a [u8],
    pos: usize,
    line: usize,
    col: usize,
    strings: BTreeMap<String, String>,
    total_expanded_bytes: usize,
}

impl<'a> BibParser<'a> {
    fn new(input: &'a str) -> Self {
        Self {
            bytes: input.as_bytes(),
            pos: 0,
            line: 1,
            col: 1,
            strings: BTreeMap::new(),
            total_expanded_bytes: 0,
        }
    }

    fn err(&self, msg: impl Into<String>) -> BibParseError {
        BibParseError {
            line: self.line,
            column: self.col,
            message: msg.into(),
        }
    }

    fn account_expanded_bytes(&mut self, added: usize) -> Result<(), BibParseError> {
        let next = self
            .total_expanded_bytes
            .checked_add(added)
            .ok_or_else(|| self.err("BibTeX expanded byte counter overflow"))?;
        if next > MAX_BIB_BYTES {
            return Err(self.err(format!(
                "BibTeX expanded output size {next} exceeds MAX_BIB_BYTES ({MAX_BIB_BYTES})"
            )));
        }
        self.total_expanded_bytes = next;
        Ok(())
    }

    fn peek(&self) -> Option<u8> {
        self.bytes.get(self.pos).copied()
    }

    fn bump(&mut self) -> Option<u8> {
        let b = self.peek()?;
        self.pos += 1;
        if b == b'\n' {
            self.line += 1;
            self.col = 1;
        } else {
            self.col += 1;
        }
        Some(b)
    }

    fn skip_ws_and_comments(&mut self) {
        while let Some(b) = self.peek() {
            if b.is_ascii_whitespace() {
                self.bump();
            } else if b == b'%' {
                while let Some(c) = self.bump() {
                    if c == b'\n' {
                        break;
                    }
                }
            } else {
                break;
            }
        }
    }

    fn parse_all(&mut self) -> Result<BibDatabase, BibParseError> {
        let mut entries = Vec::new();

        while self.pos < self.bytes.len() {
            // Skip junk/comments outside entries until '@'
            while let Some(b) = self.peek() {
                if b == b'@' {
                    break;
                }
                if b == b'%' {
                    while let Some(c) = self.bump() {
                        if c == b'\n' {
                            break;
                        }
                    }
                } else {
                    self.bump();
                }
            }

            if self.peek() != Some(b'@') {
                break;
            }
            self.bump(); // consume '@'
            self.skip_ws_and_comments();

            let raw_type = self.read_ident();
            if raw_type.is_empty() {
                return Err(self.err("expected entry type after '@'"));
            }
            self.skip_ws_and_comments();

            let close_delim = match self.bump() {
                Some(b'{') => b'}',
                Some(b'(') => b')',
                _ => return Err(self.err("expected '{' or '(' after entry type")),
            };

            let lower_type = raw_type.to_ascii_lowercase();
            if lower_type == "comment" || lower_type == "preamble" {
                self.skip_balanced(close_delim)?;
                continue;
            }

            if lower_type == "string" {
                self.skip_ws_and_comments();
                let key = self.read_ident().to_ascii_lowercase();
                if key.is_empty() {
                    return Err(self.err("expected macro name in @string"));
                }
                self.skip_ws_and_comments();
                if self.bump() != Some(b'=') {
                    return Err(self.err("expected '=' in @string"));
                }
                let val = self.parse_value()?;
                self.account_expanded_bytes(val.len())?;
                self.skip_ws_and_comments();
                if self.bump() != Some(close_delim) {
                    return Err(self.err("expected closing delimiter for @string"));
                }
                self.strings.insert(key, val);
                continue;
            }

            self.skip_ws_and_comments();
            let cite_key = self.read_cite_key(close_delim);
            if cite_key.is_empty() {
                return Err(self.err("expected citation key"));
            }
            self.skip_ws_and_comments();

            let mut fields = BTreeMap::new();
            if self.peek() == Some(b',') {
                self.bump();
                loop {
                    self.skip_ws_and_comments();
                    if self.peek() == Some(close_delim) {
                        self.bump();
                        break;
                    }
                    let field_name = self.read_ident().to_ascii_lowercase();
                    if field_name.is_empty() {
                        return Err(self.err("expected field name or closing delimiter"));
                    }
                    self.skip_ws_and_comments();
                    if self.bump() != Some(b'=') {
                        return Err(self.err(format!("expected '=' after field '{field_name}'")));
                    }
                    let val = self.parse_value()?;
                    self.account_expanded_bytes(val.len())?;
                    fields.insert(field_name, normalize_whitespace(&val));

                    self.skip_ws_and_comments();
                    match self.peek() {
                        Some(b',') => {
                            self.bump();
                        }
                        Some(c) if c == close_delim => {
                            self.bump();
                            break;
                        }
                        _ => {
                            return Err(self.err("expected ',' or closing delimiter after field"));
                        }
                    }
                }
            } else if self.bump() != Some(close_delim) {
                return Err(self.err("expected ',' or closing delimiter after citation key"));
            }

            entries.push(BibEntry {
                entry_type: BibEntryType::from_raw(&raw_type),
                cite_key,
                fields,
            });
        }

        Ok(BibDatabase {
            entries,
            strings: std::mem::take(&mut self.strings),
        })
    }

    fn skip_balanced(&mut self, close_delim: u8) -> Result<(), BibParseError> {
        let open_delim = if close_delim == b'}' { b'{' } else { b'(' };
        let mut depth = 1_usize;
        while let Some(b) = self.bump() {
            if b == open_delim {
                depth += 1;
            } else if b == close_delim {
                depth -= 1;
                if depth == 0 {
                    return Ok(());
                }
            }
        }
        Err(self.err("unterminated @comment or @preamble block"))
    }

    fn read_ident(&mut self) -> String {
        let start = self.pos;
        while let Some(b) = self.peek() {
            if b.is_ascii_alphanumeric() || matches!(b, b'_' | b'-' | b':' | b'.') {
                self.bump();
            } else {
                break;
            }
        }
        String::from_utf8_lossy(&self.bytes[start..self.pos]).into_owned()
    }

    fn read_cite_key(&mut self, close_delim: u8) -> String {
        let start = self.pos;
        while let Some(b) = self.peek() {
            if b == b',' || b == close_delim || b.is_ascii_whitespace() {
                break;
            }
            self.bump();
        }
        String::from_utf8_lossy(&self.bytes[start..self.pos]).into_owned()
    }

    fn parse_value(&mut self) -> Result<String, BibParseError> {
        let mut combined = String::new();
        loop {
            self.skip_ws_and_comments();
            let part = self.parse_value_atom()?;
            let next_len = combined
                .len()
                .checked_add(part.len())
                .ok_or_else(|| self.err("BibTeX field value length overflow"))?;
            if next_len > MAX_BIB_VALUE_BYTES {
                return Err(self.err(format!(
                    "BibTeX field value size {next_len} exceeds MAX_BIB_VALUE_BYTES ({MAX_BIB_VALUE_BYTES})"
                )));
            }
            combined.push_str(&part);
            self.skip_ws_and_comments();
            if self.peek() == Some(b'#') {
                self.bump();
            } else {
                break;
            }
        }
        Ok(combined)
    }

    fn parse_value_atom(&mut self) -> Result<String, BibParseError> {
        match self.peek() {
            Some(b'{') => self.parse_braced_value(),
            Some(b'"') => self.parse_quoted_value(),
            Some(b) if b.is_ascii_alphanumeric() || b == b'_' => {
                let ident = self.read_ident();
                let lower = ident.to_ascii_lowercase();
                let resolved = self.strings.get(&lower).cloned().unwrap_or(ident);
                if resolved.len() > MAX_BIB_VALUE_BYTES {
                    return Err(self.err(format!(
                        "BibTeX @string expansion exceeds MAX_BIB_VALUE_BYTES ({MAX_BIB_VALUE_BYTES})"
                    )));
                }
                Ok(resolved)
            }
            _ => Err(self.err("expected field value")),
        }
    }

    fn parse_braced_value(&mut self) -> Result<String, BibParseError> {
        self.bump(); // consume '{'
        let mut depth = 1_usize;
        let mut out = Vec::new();
        while let Some(b) = self.bump() {
            match b {
                b'{' => {
                    depth += 1;
                    // Strip outer protection braces when nested depth == 2, keep content
                    if depth > 2 {
                        if out.len() >= MAX_BIB_VALUE_BYTES {
                            return Err(self.err(format!(
                                "BibTeX braced value exceeds MAX_BIB_VALUE_BYTES ({MAX_BIB_VALUE_BYTES})"
                            )));
                        }
                        out.push(b);
                    }
                }
                b'}' => {
                    depth -= 1;
                    if depth == 0 {
                        return Ok(String::from_utf8_lossy(&out).into_owned());
                    }
                    if depth > 1 {
                        if out.len() >= MAX_BIB_VALUE_BYTES {
                            return Err(self.err(format!(
                                "BibTeX braced value exceeds MAX_BIB_VALUE_BYTES ({MAX_BIB_VALUE_BYTES})"
                            )));
                        }
                        out.push(b);
                    }
                }
                other => {
                    if out.len() >= MAX_BIB_VALUE_BYTES {
                        return Err(self.err(format!(
                            "BibTeX braced value exceeds MAX_BIB_VALUE_BYTES ({MAX_BIB_VALUE_BYTES})"
                        )));
                    }
                    out.push(other);
                }
            }
        }
        Err(self.err("unterminated braced value"))
    }

    fn parse_quoted_value(&mut self) -> Result<String, BibParseError> {
        self.bump(); // consume '"'
        let mut brace_depth = 0_usize;
        let mut out = Vec::new();
        while let Some(b) = self.bump() {
            match b {
                b'\\' => {
                    if let Some(next) = self.bump() {
                        if out.len() >= MAX_BIB_VALUE_BYTES {
                            return Err(self.err(format!(
                                "BibTeX quoted value exceeds MAX_BIB_VALUE_BYTES ({MAX_BIB_VALUE_BYTES})"
                            )));
                        }
                        out.push(next);
                    }
                }
                b'{' => {
                    brace_depth += 1;
                }
                b'}' => {
                    brace_depth = brace_depth.saturating_sub(1);
                }
                b'"' if brace_depth == 0 => {
                    return Ok(String::from_utf8_lossy(&out).into_owned());
                }
                other => {
                    if out.len() >= MAX_BIB_VALUE_BYTES {
                        return Err(self.err(format!(
                            "BibTeX quoted value exceeds MAX_BIB_VALUE_BYTES ({MAX_BIB_VALUE_BYTES})"
                        )));
                    }
                    out.push(other);
                }
            }
        }
        Err(self.err("unterminated quoted value"))
    }
}

/// Supported citation and bibliography styles.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum CitationStyle {
    Apa7,
    Ieee,
}

/// Formats a [`BibEntry`] according to APA 7th edition conventions.
#[must_use]
pub fn format_apa(entry: &BibEntry) -> String {
    let authors = entry.authors();
    let author_str = format_authors_apa(&authors);
    let year = entry.year();
    let title = entry.title();

    let mut out = String::new();
    if !author_str.is_empty() {
        let _ = write!(out, "{author_str} ");
    }
    let _ = write!(out, "({year}). {title}.");

    if let Some(journal) = entry.field("journal").or_else(|| entry.field("booktitle")) {
        let _ = write!(out, " {journal}");
        if let Some(vol) = entry.field("volume") {
            let _ = write!(out, ", {vol}");
            if let Some(num) = entry.field("number") {
                let _ = write!(out, "({num})");
            }
        }
        if let Some(pages) = entry.field("pages") {
            let _ = write!(out, ", {pages}");
        }
        out.push('.');
    } else if let Some(publisher) = entry.field("publisher") {
        let _ = write!(out, " {publisher}.");
    }

    if let Some(doi) = entry.field("doi") {
        if doi.starts_with("http") {
            let _ = write!(out, " {doi}");
        } else {
            let _ = write!(out, " https://doi.org/{doi}");
        }
    } else if let Some(url) = entry.field("url") {
        let _ = write!(out, " {url}");
    }

    out
}

/// Formats a [`BibEntry`] according to IEEE numbered reference conventions.
#[must_use]
pub fn format_ieee(entry: &BibEntry, index: usize) -> String {
    let authors = entry.authors();
    let author_str = format_authors_ieee(&authors);
    let title = entry.title();
    let year = entry.year();

    let mut out = format!("[{index}] ");
    if !author_str.is_empty() {
        let _ = write!(out, "{author_str}, ");
    }
    let _ = write!(out, "\"{title},\"");

    if let Some(journal) = entry.field("journal") {
        let _ = write!(out, " {journal}");
    } else if let Some(booktitle) = entry.field("booktitle") {
        let _ = write!(out, " in {booktitle}");
    } else if let Some(publisher) = entry.field("publisher") {
        let _ = write!(out, " {publisher}");
    }

    if let Some(vol) = entry.field("volume") {
        let _ = write!(out, ", vol. {vol}");
    }
    if let Some(num) = entry.field("number") {
        let _ = write!(out, ", no. {num}");
    }
    if let Some(pages) = entry.field("pages") {
        let _ = write!(out, ", pp. {pages}");
    }
    let _ = write!(out, ", {year}.");

    if let Some(doi) = entry.field("doi") {
        let _ = write!(out, " doi: {doi}.");
    }

    out
}

/// Formats an in-text citation marker for APA or IEEE.
#[must_use]
pub fn format_in_text_citation(
    entry: &BibEntry,
    style: CitationStyle,
    index: Option<usize>,
) -> String {
    match style {
        CitationStyle::Ieee => format!("[{}]", index.unwrap_or(1)),
        CitationStyle::Apa7 => {
            let authors = entry.authors();
            let year = entry.year();
            match authors.as_slice() {
                [] => format!("({}, {year})", entry.cite_key),
                [a] => format!("({}, {year})", a.family),
                [a, b] => format!("({} & {}, {year})", a.family, b.family),
                [a, ..] => format!("({} et al., {year})", a.family),
            }
        }
    }
}

/// Generated OOXML Word and Zotero citation field payload for insertion into `.docx`.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct WordCitationField {
    /// Native Word `w:instrText` field code (`CITATION key \l 1033`).
    pub word_instr_text: String,
    /// Zotero-compatible `ADDIN ZOTERO_ITEM CSL_CITATION {...}` field instruction.
    pub zotero_field_code: String,
    /// Visible rendered citation label inside the Word document.
    pub display_text: String,
}

fn safe_citation_key(raw: &str) -> String {
    if let Ok(valid) = sanitize_cite_key(raw) {
        return valid;
    }
    let filtered: String = raw
        .chars()
        .filter(|c| {
            c.is_ascii_alphanumeric() || matches!(c, '-' | '_' | ':' | '.' | '/' | '+')
        })
        .take(256)
        .collect();
    let trimmed = filtered.trim_start_matches('-').replace("..", "_");
    if trimmed.is_empty() {
        "invalid_cite_key".to_owned()
    } else {
        sanitize_cite_key(&trimmed).unwrap_or_else(|_| "invalid_cite_key".to_owned())
    }
}

/// Generates both native Word OOXML and Zotero CSL citation field instructions.
///
/// Sanitizes `entry.cite_key` with [`texsync_ir::security::sanitize_cite_key`] before
/// embedding it into Word `CITATION` field instructions and Zotero JSON IDs, and
/// escapes all JSON control characters (`0x00..=0x1F`).
#[must_use]
pub fn generate_word_citation_field(
    entry: &BibEntry,
    style: CitationStyle,
    index: usize,
) -> WordCitationField {
    let safe_key = safe_citation_key(&entry.cite_key);
    let display_text = format_in_text_citation(entry, style, Some(index));
    let word_instr_text = format!(" CITATION {safe_key} \\l 1033 ");

    let authors_json = entry
        .authors()
        .iter()
        .map(|a| {
            format!(
                "{{\"family\":\"{}\",\"given\":\"{}\"}}",
                escape_json(&a.family),
                escape_json(&a.given)
            )
        })
        .collect::<Vec<_>>()
        .join(",");

    let zotero_json = format!(
        "{{\"citationID\":\"texsync-{key}\",\"properties\":{{\"formattedCitation\":\"{disp}\",\
         \"plainCitation\":\"{disp}\"}},\"citationItems\":[{{\"id\":\"{key}\",\
         \"itemData\":{{\"id\":\"{key}\",\"type\":\"{csl_type}\",\"title\":\"{title}\",\
         \"author\":[{authors}],\"issued\":{{\"date-parts\":[[\"{year}\"]]}}}}}}],\
         \"schema\":\"https://github.com/citation-style-language/schema/raw/master/csl-citation.json\"}}",
        key = escape_json(&safe_key),
        disp = escape_json(&display_text),
        csl_type = entry.entry_type.csl_type(),
        title = escape_json(entry.title()),
        authors = authors_json,
        year = escape_json(entry.year()),
    );

    WordCitationField {
        word_instr_text,
        zotero_field_code: format!(" ADDIN ZOTERO_ITEM CSL_CITATION {zotero_json} "),
        display_text,
    }
}

fn format_authors_apa(authors: &[BibAuthor]) -> String {
    let formatted: Vec<String> = authors
        .iter()
        .map(|a| {
            let init = a.initials();
            if init.is_empty() {
                a.family.clone()
            } else {
                format!("{}, {init}", a.family)
            }
        })
        .collect();

    match formatted.as_slice() {
        [] => String::new(),
        [only] => only.clone(),
        [first, second] => format!("{first}, & {second}"),
        [head @ .., last] => format!("{}, & {last}", head.join(", ")),
    }
}

fn format_authors_ieee(authors: &[BibAuthor]) -> String {
    let formatted: Vec<String> = authors
        .iter()
        .map(|a| {
            let init = a.initials();
            if init.is_empty() {
                a.family.clone()
            } else {
                format!("{init} {}", a.family)
            }
        })
        .collect();

    match formatted.as_slice() {
        [] => String::new(),
        [only] => only.clone(),
        [first, second] => format!("{first} and {second}"),
        [head @ .., last] => format!("{}, and {last}", head.join(", ")),
    }
}

fn split_authors(raw: &str) -> Vec<String> {
    let mut parts = Vec::new();
    let mut current = String::new();
    let tokens: Vec<&str> = raw.split_whitespace().collect();
    for token in tokens {
        if token.eq_ignore_ascii_case("and") {
            if !current.is_empty() {
                parts.push(std::mem::take(&mut current));
            }
        } else {
            if !current.is_empty() {
                current.push(' ');
            }
            current.push_str(token);
        }
    }
    if !current.is_empty() {
        parts.push(current);
    }
    parts
}

fn normalize_whitespace(s: &str) -> String {
    s.split_whitespace().collect::<Vec<_>>().join(" ")
}

fn escape_json(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for ch in s.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\u{0008}' => out.push_str("\\b"),
            '\u{000C}' => out.push_str("\\f"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) <= 0x1F => {
                let _ = write!(out, "\\u{:04x}", c as u32);
            }
            c => out.push(c),
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    const SAMPLE_BIB: &str = r#"
% TeXSync bibliography sample
@string{jts = "Journal of Typesetting Systems"}

@article{diaz2026texsync,
  author = {Diaz Perez, Oliver Alexis and Lopez, Maria Fernanda},
  title = {{TeXSync v4}: A Modular {Rust} Core for {LaTeX} and {OOXML}},
  journal = jts # " International",
  year = 2026,
  volume = {14},
  number = {2},
  pages = {101--118},
  doi = {10.1234/texsync.2026.01}
}

@book{knuth1984texbook,
  author = "Donald E. Knuth",
  title = "The TeXbook",
  publisher = "Addison-Wesley",
  year = "1984"
}
"#;

    #[test]
    fn parses_bibtex_with_macros_concatenation_and_braces() {
        let db = parse_bibtex(SAMPLE_BIB).expect("valid BibTeX should parse");
        assert_eq!(db.entries.len(), 2);
        assert_eq!(
            db.strings.get("jts").map(String::as_str),
            Some("Journal of Typesetting Systems")
        );

        let entry = db.get("diaz2026texsync").expect("entry exists");
        assert_eq!(entry.entry_type, BibEntryType::Article);
        assert_eq!(
            entry.field("journal"),
            Some("Journal of Typesetting Systems International")
        );
        assert_eq!(entry.year(), "2026");
        assert_eq!(entry.authors().len(), 2);
        assert_eq!(entry.authors()[0].family, "Diaz Perez");
    }

    #[test]
    fn formats_apa_and_ieee_references() {
        let db = parse_bibtex(SAMPLE_BIB).expect("parse");
        let entry = db.get("diaz2026texsync").expect("entry");

        let apa = format_apa(entry);
        assert!(apa.contains("Diaz Perez, O. A., & Lopez, M. F. (2026)."));
        assert!(apa.contains("https://doi.org/10.1234/texsync.2026.01"));

        let ieee = format_ieee(entry, 1);
        assert!(ieee.starts_with("[1] O. A. Diaz Perez and M. F. Lopez,"));
        assert!(ieee.contains("vol. 14, no. 2, pp. 101--118, 2026."));
    }

    #[test]
    fn generates_word_and_zotero_citation_fields_with_sanitized_key_and_json_control_escape() {
        let mut fields = BTreeMap::new();
        fields.insert(
            "title".to_owned(),
            "Control\u{0000}\u{0007}\u{0008}\u{000C}\u{001F}Test".to_owned(),
        );
        fields.insert("author".to_owned(), "Knuth, Donald".to_owned());
        fields.insert("year".to_owned(), "2026".to_owned());

        let hostile_entry = BibEntry {
            entry_type: BibEntryType::Article,
            cite_key: r#"evil" \l 1033 } { \write18"#.to_owned(),
            fields,
        };

        let field = generate_word_citation_field(&hostile_entry, CitationStyle::Apa7, 1);
        assert!(!field.word_instr_text.contains('"'));
        assert!(!field.word_instr_text.contains('}'));
        assert!(!field.word_instr_text.contains("write18{"));
        assert!(field.zotero_field_code.contains(r"\u0000"));
        assert!(field.zotero_field_code.contains(r"\u0007"));
        assert!(field.zotero_field_code.contains(r"\b"));
        assert!(field.zotero_field_code.contains(r"\f"));
        assert!(field.zotero_field_code.contains(r"\u001f"));
    }

    #[test]
    fn rejects_string_expansion_bomb_exceeding_max_bib_value_bytes() {
        // Exponential @string doubling: 256 bytes * 2^9 = 131_072 > MAX_BIB_VALUE_BYTES (65_536)
        let mut bomb = String::from("@string{s0 = \"");
        bomb.push_str(&"A".repeat(256));
        bomb.push_str("\"}\n");
        for i in 1..=10 {
            let prev = i - 1;
            let _ = writeln!(bomb, "@string{{s{i} = s{prev} # s{prev}}}");
        }
        bomb.push_str("@misc{boom, title = s10}\n");

        let err = parse_bibtex(&bomb).expect_err("@string bomb must be rejected");
        assert!(
            err.message.contains("MAX_BIB_VALUE_BYTES"),
            "unexpected error message: {}",
            err.message
        );
    }
}
