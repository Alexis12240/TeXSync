// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Pure-Rust BibTeX parser (`parse_bibtex`), APA 7th / IEEE reference formatters,
//! and Zotero/Word OOXML citation field code generators.

use std::collections::BTreeMap;
use std::fmt;
use std::fmt::Write as _;

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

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
        self.fields.get(&name.to_ascii_lowercase()).map(String::as_str)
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

/// Error returned when BibTeX input contains malformed syntax.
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
/// # Errors
/// Returns [`BibParseError`] if an entry or value is truncated or syntactically invalid.
pub fn parse_bibtex(input: &str) -> Result<BibDatabase, BibParseError> {
    let mut parser = BibParser::new(input);
    parser.parse_all()
}

struct BibParser<'a> {
    bytes: &'a [u8],
    pos: usize,
    line: usize,
    col: usize,
    strings: BTreeMap<String, String>,
}

impl<'a> BibParser<'a> {
    fn new(input: &'a str) -> Self {
        Self {
            bytes: input.as_bytes(),
            pos: 0,
            line: 1,
            col: 1,
            strings: BTreeMap::new(),
        }
    }

    fn err(&self, msg: impl Into<String>) -> BibParseError {
        BibParseError {
            line: self.line,
            column: self.col,
            message: msg.into(),
        }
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
                        _ => return Err(self.err("expected ',' or closing delimiter after field")),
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
                Ok(self.strings.get(&lower).cloned().unwrap_or(ident))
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
                        out.push(b);
                    }
                }
                b'}' => {
                    depth -= 1;
                    if depth == 0 {
                        return Ok(String::from_utf8_lossy(&out).into_owned());
                    }
                    if depth > 1 {
                        out.push(b);
                    }
                }
                other => out.push(other),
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
                other => out.push(other),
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

/// Generates both native Word OOXML and Zotero CSL citation field instructions.
#[must_use]
pub fn generate_word_citation_field(
    entry: &BibEntry,
    style: CitationStyle,
    index: usize,
) -> WordCitationField {
    let display_text = format_in_text_citation(entry, style, Some(index));
    let word_instr_text = format!(" CITATION {} \\l 1033 ", entry.cite_key);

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
        key = escape_json(&entry.cite_key),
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
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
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
        assert!(apa.contains("Journal of Typesetting Systems International, 14(2), 101--118."));
        assert!(apa.contains("https://doi.org/10.1234/texsync.2026.01"));

        let ieee = format_ieee(entry, 1);
        assert!(ieee.starts_with("[1] O. A. Diaz Perez and M. F. Lopez, "));
        assert!(ieee.contains("vol. 14, no. 2, pp. 101--118, 2026."));
        assert!(ieee.contains("doi: 10.1234/texsync.2026.01."));
    }

    #[test]
    fn generates_word_and_zotero_citation_fields() {
        let db = parse_bibtex(SAMPLE_BIB).expect("parse");
        let knuth = db.get("knuth1984texbook").expect("knuth");

        let field = generate_word_citation_field(knuth, CitationStyle::Apa7, 2);
        assert_eq!(field.display_text, "(Knuth, 1984)");
        assert_eq!(field.word_instr_text.trim(), "CITATION knuth1984texbook \\l 1033");
        assert!(field.zotero_field_code.contains("ADDIN ZOTERO_ITEM CSL_CITATION"));
        assert!(field.zotero_field_code.contains("\"title\":\"The TeXbook\""));
    }
}
