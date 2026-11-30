//! Semantic document state owned by the core.

use std::borrow::Cow;
use std::ops::Range;

use automerge::transaction::Transactable;
use automerge::{
    AutoCommit, Change, ChangeHash, LoadOptions, ObjId, ObjType, OnPartialLoad, ROOT, ReadDoc,
    TextEncoding, Value,
};

const BODY: &str = "body";
/// Manual page break in the editable body.
pub const PAGE_BREAK: char = '\u{000c}';
mod academic;
pub mod latex;
mod math;
mod word;
mod word_authoring;
pub use word::{
    DocumentTheme, FigureCrop, FigureVisual, FigureWrap, VisualGroup, VisualGroupStyle,
    VisualShape, WordPageSettings,
};
pub use word_authoring::{
    CellSpan, TableFormat, TextDifference, WordField, WordMark, plot_coordinates, text_difference,
};
mod bibliography;
pub use academic::{
    AcademicBlock, AcademicItem, FigureAlignment, FigureFormat, FigurePlacement, Formula,
    ImageFormat, MAX_IMAGE_BYTES, MAX_ITEMS, MAX_MEDIA_BYTES, ProjectionEdit, SUBSCRIPTS,
    SUPERSCRIPTS,
};
pub use bibliography::{BibliographyEntry, BibliographyKind, CitationStyle};
pub use math::{MathAtom, math_label};

/// Causal frontier of the document. The replication engine owns the encoding.
#[derive(Debug, PartialEq, Eq)]
pub struct Frontier {
    body: ObjId,
    heads: Vec<ChangeHash>,
}

/// A replica update could not be verified as a change to this document.
#[derive(Debug, PartialEq, Eq)]
pub struct InvalidDelta;

pub struct Document {
    engine: AutoCommit,
    body: ObjId,
    academic_list: ObjId,
    academic: Vec<AcademicItem>,
    // The layout and file adapters borrow this projection. Only the CRDT changes its contents.
    projected_text: String,
    revision: u64,
}

impl Default for Document {
    fn default() -> Self {
        let mut engine = AutoCommit::new_with_encoding(TextEncoding::Utf8CodeUnit);
        let body = engine
            .put_object(ROOT, BODY, ObjType::Text)
            .expect("text root must be writable");
        let academic_list = engine
            .put_object(ROOT, academic::CONTENT, ObjType::List)
            .expect("academic list must be writable");
        engine.commit();
        Self {
            engine,
            body,
            academic_list,
            academic: Vec::new(),
            projected_text: String::new(),
            revision: 0,
        }
    }
}

impl Document {
    pub fn replace_with_import(&mut self, mut imported: Self) {
        imported.revision = self.revision + 1;
        *self = imported;
    }

    pub fn snapshot(&mut self) -> Vec<u8> {
        self.engine.save()
    }

    pub fn restore(&mut self, bytes: &[u8]) -> Result<(), InvalidDelta> {
        let options = LoadOptions::new()
            .text_encoding(TextEncoding::Utf8CodeUnit)
            .on_partial_load(OnPartialLoad::Error);
        let engine = AutoCommit::load_with_options(bytes, options).map_err(|_| InvalidDelta)?;
        let root = |key: &str, expected| {
            let values = engine.get_all(ROOT, key).map_err(|_| InvalidDelta)?;
            match &values[..] {
                [(Value::Object(kind), id)] if *kind == expected => Ok(id.clone()),
                _ => Err(InvalidDelta),
            }
        };
        let body = root(BODY, ObjType::Text)?;
        let academic_list = root(academic::CONTENT, ObjType::List)?;
        let projected_text = engine.text(&body).map_err(|_| InvalidDelta)?;
        if projected_text.contains('\r') {
            return Err(InvalidDelta);
        }
        let academic = academic::read_academic(&engine, &body, &academic_list, &projected_text)?;
        *self = Self {
            engine,
            body,
            academic_list,
            academic,
            projected_text,
            revision: self.revision + 1,
        };
        Ok(())
    }
    pub fn set_text(&mut self, text: &str) -> u64 {
        let text = normalize(text);
        if self.projected_text != text {
            self.engine
                .update_text(&self.body, &text)
                .expect("the document body is a text object");
            self.commit_text();
        }
        self.revision
    }

    pub fn replace_text(&mut self, range: Range<usize>, text: &str) -> Option<u64> {
        let current = self.projected_text.get(range.clone())?;
        let text = normalize(text);
        if current != text {
            let deleted = isize::try_from(range.len()).ok()?;
            self.engine
                .splice_text(&self.body, range.start, deleted, &text)
                .ok()?;
            self.commit_text();
        }
        Some(self.revision)
    }

    pub fn text(&self) -> &str {
        &self.projected_text
    }

    pub fn revision(&self) -> u64 {
        self.revision
    }

    pub fn fork(&mut self) -> Self {
        Self {
            engine: self.engine.fork(),
            body: self.body.clone(),
            academic_list: self.academic_list.clone(),
            academic: self.academic.clone(),
            projected_text: self.projected_text.clone(),
            revision: self.revision,
        }
    }

    pub fn frontier(&mut self) -> Frontier {
        let mut heads = self.engine.get_heads();
        heads.sort_unstable();
        Frontier {
            body: self.body.clone(),
            heads,
        }
    }

    pub fn delta_since(&mut self, peer: &Frontier) -> Result<Vec<Vec<u8>>, InvalidDelta> {
        if peer.body != self.body {
            return Err(InvalidDelta);
        }
        Ok(self
            .engine
            .get_changes(&peer.heads)
            .into_iter()
            .map(|change| change.raw_bytes().to_vec())
            .collect())
    }

    pub fn apply_delta(&mut self, records: &[Vec<u8>]) -> Result<(), InvalidDelta> {
        if records.is_empty() {
            return Ok(());
        }

        let changes = records
            .iter()
            .map(|bytes| Change::try_from(bytes.as_slice()))
            .collect::<Result<Vec<_>, _>>()
            .map_err(|_| InvalidDelta)?;
        // A change to the document root would invalidate the logical body identity.
        let mut candidate = self.engine.clone();
        candidate.apply_changes(changes).map_err(|_| InvalidDelta)?;
        let roots = candidate.get_all(ROOT, BODY).map_err(|_| InvalidDelta)?;
        if !matches!(&roots[..], [(Value::Object(ObjType::Text), id)] if *id == self.body) {
            return Err(InvalidDelta);
        }
        let text = candidate.text(&self.body).map_err(|_| InvalidDelta)?;
        if text.contains('\r') {
            return Err(InvalidDelta);
        }

        let items = academic::read_academic(&candidate, &self.body, &self.academic_list, &text)?;
        if self.projected_text != text || self.academic != items {
            self.revision += 1;
        }
        self.engine = candidate;
        self.projected_text = text;
        self.academic = items;
        Ok(())
    }

    fn commit_text(&mut self) {
        self.engine.commit();
        self.project(
            self.engine
                .text(&self.body)
                .expect("the document body is a text object"),
        );
        self.refresh_anchors();
    }

    fn project(&mut self, text: String) {
        if self.projected_text != text {
            self.projected_text = text;
            self.revision += 1;
        }
    }
}

fn normalize(text: &str) -> Cow<'_, str> {
    if text.contains('\r') {
        Cow::Owned(text.replace("\r\n", "\n").replace('\r', "\n"))
    } else {
        Cow::Borrowed(text)
    }
}

#[cfg(test)]
mod tests {
    use super::Document;

    #[test]
    fn unchanged_text_retains_its_revision() {
        let mut document = Document::default();
        assert_eq!(document.set_text("TeXSync"), 1);
        assert_eq!(document.set_text("TeXSync"), 1);
        assert_eq!(document.set_text(""), 2);
    }

    #[test]
    fn windows_line_endings_share_the_same_document_revision() {
        let mut document = Document::default();
        assert_eq!(document.set_text("uno\r\ndos\rtres"), 1);
        assert_eq!(document.text(), "uno\ndos\ntres");
        assert_eq!(document.set_text("uno\ndos\ntres"), 1);
    }

    #[test]
    fn byte_range_replaces_unicode_without_touching_other_fragments() {
        let mut document = Document::default();
        document.set_text("aé🧭z");
        assert_eq!(document.replace_text(2..3, "x"), None);
        assert_eq!(document.replace_text(1..7, "ñ"), Some(2));
        assert_eq!(document.text(), "añz");
    }
}
