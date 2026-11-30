// SPDX-License-Identifier: Apache-2.0
use std::ops::Range;

use automerge::{
    Cursor, ROOT, ReadDoc, ScalarValue,
    marks::{ExpandMark, Mark},
    transaction::Transactable,
};
use serde::{Deserialize, Serialize};

use crate::{
    AcademicBlock, Document, InvalidDelta,
    academic::{make_anchor, resolve_anchor},
};

pub const TEXT_FORMATS: &[&str] = &[
    "Bold",
    "Italic",
    "Underline",
    "Strike",
    "Subscript",
    "Superscript",
    "Highlight",
    "Heading",
    "Size",
    "Font",
    "Color",
    "Alignment",
    "Link",
    "Spacing",
];

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct WordMark {
    pub range: Range<usize>,
    pub kind: String,
    pub value: String,
}

#[derive(Clone, Debug, Serialize, Deserialize)]
struct StoredField {
    anchor: Vec<u8>,
    kind: String,
    value: String,
}

#[derive(Clone, Debug)]
pub struct WordField {
    pub position: usize,
    pub kind: String,
    pub value: String,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct CellSpan {
    pub row: usize,
    pub column: usize,
    pub columns: usize,
}

pub struct TextDifference {
    pub start: usize,
    pub before: String,
    pub after: String,
}

pub fn text_difference(before: &str, after: &str) -> TextDifference {
    let start = before
        .chars()
        .zip(after.chars())
        .take_while(|(a, b)| a == b)
        .map(|(a, _)| a.len_utf8())
        .sum();
    let old = &before[start..];
    let new = &after[start..];
    let tail: usize = old
        .chars()
        .rev()
        .zip(new.chars().rev())
        .take_while(|(a, b)| a == b)
        .map(|(a, _)| a.len_utf8())
        .sum();
    TextDifference {
        start,
        before: old[..old.len() - tail].into(),
        after: new[..new.len() - tail].into(),
    }
}

fn valid_value(kind: &str, value: &str) -> bool {
    if value.len() > 2000 || value.chars().any(char::is_control) {
        return false;
    }
    match kind {
        "Heading" => matches!(value, "1" | "2" | "title" | "subtitle"),
        "Size" => value.parse::<u8>().is_ok_and(|v| (8..=72).contains(&v)),
        "Spacing" => matches!(value, "1" | "1.5" | "2"),
        "Color" => value.len() == 6 && value.bytes().all(|b| b.is_ascii_hexdigit()),
        "Font" => matches!(value, "Serif" | "Sans" | "Monospace"),
        "Alignment" => matches!(value, "Left" | "Center" | "Right" | "Justify"),
        "Link" => {
            (value.starts_with("https://") || value.starts_with("http://"))
                && value
                    .bytes()
                    .all(|b| b.is_ascii_alphanumeric() || b":/.-_?&=+#%~".contains(&b))
        }
        "Bookmark" | "CrossReference" => crate::BibliographyEntry::valid_key(value),
        "Footnote" | "Endnote" | "IndexEntry" | "TextBox" => !value.trim().is_empty(),
        "Plot" => plot_coordinates(value).is_some(),
        "Contents" | "ListOfFigures" | "PrintIndex" | "Bold" | "Italic" | "Underline"
        | "Strike" | "Subscript" | "Superscript" | "Highlight" => value.is_empty(),
        _ => false,
    }
}

pub fn plot_coordinates(value: &str) -> Option<Vec<(f64, f64)>> {
    let points: Option<Vec<_>> = value
        .split(';')
        .map(|point| {
            let (x, y) = point.split_once(',')?;
            let parse = |axis: &str| {
                axis.trim()
                    .parse::<f64>()
                    .ok()
                    .filter(|v| v.abs() <= 1_000_000.0)
            };
            Some((parse(x)?, parse(y)?))
        })
        .collect();
    points.filter(|points| (2..=64).contains(&points.len()))
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct TableFormat {
    pub width_percent: u8,
    pub style: u8,
}

impl TableFormat {
    fn valid(self) -> bool {
        (25..=100).contains(&self.width_percent) && self.style <= 3
    }
}

impl Document {
    pub fn word_marks(&self) -> Vec<WordMark> {
        self.engine
            .marks(&self.body)
            .unwrap_or_default()
            .into_iter()
            .filter_map(|mark| {
                let kind = mark.name().strip_prefix("word:")?;
                let value = mark.value().as_str()?;
                (TEXT_FORMATS.contains(&kind)
                    && valid_value(kind, value)
                    && self.text().is_char_boundary(mark.start)
                    && self.text().is_char_boundary(mark.end)
                    && mark.start < mark.end)
                    .then(|| WordMark {
                        range: mark.start..mark.end,
                        kind: kind.into(),
                        value: value.into(),
                    })
            })
            .collect()
    }

    pub fn format_word(
        &mut self,
        range: Range<usize>,
        kind: &str,
        value: &str,
        remove: bool,
    ) -> Result<(), InvalidDelta> {
        let selected = self
            .text()
            .get(range.clone())
            .filter(|s| !s.is_empty())
            .ok_or(InvalidDelta)?;
        if !remove && (!TEXT_FORMATS.contains(&kind) || !valid_value(kind, value)) {
            return Err(InvalidDelta);
        }
        if !remove
            && matches!(kind, "Heading" | "Alignment" | "Spacing")
            && (selected.contains(['\n', '\u{000c}'])
                || self.word_marks().iter().any(|mark| {
                    matches!(mark.kind.as_str(), "Heading" | "Alignment" | "Spacing")
                        && mark.range != range
                        && mark.range.start < range.end
                        && range.start < mark.range.end
                })
                || self
                    .academic()
                    .iter()
                    .any(|item| range.start < item.position && item.position < range.end))
        {
            return Err(InvalidDelta);
        }
        if remove {
            for name in TEXT_FORMATS
                .iter()
                .copied()
                .filter(|name| kind.is_empty() || *name == kind)
            {
                self.engine
                    .unmark(
                        &self.body,
                        &format!("word:{name}"),
                        range.start,
                        range.end,
                        ExpandMark::None,
                    )
                    .map_err(|_| InvalidDelta)?;
            }
        } else {
            let mark = Mark::new(
                format!("word:{kind}"),
                ScalarValue::from(value),
                range.start,
                range.end,
            );
            self.engine
                .mark(&self.body, mark, ExpandMark::None)
                .map_err(|_| InvalidDelta)?;
        }
        self.commit_word();
        Ok(())
    }

    pub fn word_fields(&self) -> Vec<WordField> {
        let mut values: Vec<_> = self
            .engine
            .keys(ROOT)
            .filter(|key| key.starts_with("word-field/"))
            .filter_map(|key| {
                let (value, _) = self.engine.get(ROOT, key).ok().flatten()?;
                let data: StoredField = serde_json::from_str(value.as_str()?).ok()?;
                if !valid_value(&data.kind, &data.value) {
                    return None;
                }
                let anchor = Cursor::try_from(data.anchor.as_slice()).ok()?;
                let position =
                    resolve_anchor(&self.engine, &self.body, &anchor, self.text()).ok()?;
                Some(WordField {
                    position,
                    kind: data.kind,
                    value: data.value,
                })
            })
            .collect();
        values.sort_by_key(|value| value.position);
        values
    }

    pub fn insert_word_field(
        &mut self,
        position: usize,
        kind: &str,
        value: &str,
    ) -> Result<(), InvalidDelta> {
        if TEXT_FORMATS.contains(&kind)
            || !valid_value(kind, value)
            || self.word_fields().len() >= 256
            || !self.text().is_char_boundary(position)
        {
            return Err(InvalidDelta);
        }
        let anchor = make_anchor(&self.engine, &self.body, self.text(), position)?.to_bytes();
        let field = StoredField {
            anchor,
            kind: kind.into(),
            value: value.into(),
        };
        let property = format!(
            "word-field/{}/{}",
            self.engine.get_actor().to_hex_string(),
            self.revision
        );
        self.engine
            .put(
                ROOT,
                property,
                serde_json::to_string(&field).map_err(|_| InvalidDelta)?,
            )
            .map_err(|_| InvalidDelta)?;
        self.commit_word();
        Ok(())
    }

    pub fn word_table_format(&self, asset: usize) -> Option<TableFormat> {
        let item = self.academic().get(asset)?;
        if !matches!(item.block, AcademicBlock::Table(_)) {
            return None;
        }
        let (value, _) = self
            .engine
            .get(ROOT, format!("word-table-format/{}", item.node_id()))
            .ok()??;
        let format = serde_json::from_str::<TableFormat>(value.as_str()?).ok()?;
        format.valid().then_some(format)
    }

    pub fn set_word_table_format(
        &mut self,
        asset: usize,
        format: TableFormat,
    ) -> Result<(), InvalidDelta> {
        let item = self.academic().get(asset).ok_or(InvalidDelta)?;
        if !matches!(item.block, AcademicBlock::Table(_)) || !format.valid() {
            return Err(InvalidDelta);
        }
        self.engine
            .put(
                ROOT,
                format!("word-table-format/{}", item.node_id()),
                serde_json::to_string(&format).map_err(|_| InvalidDelta)?,
            )
            .map_err(|_| InvalidDelta)?;
        self.commit_word();
        Ok(())
    }

    pub fn word_cell_spans(&self, asset: usize) -> Vec<CellSpan> {
        let Some(item) = self.academic().get(asset) else {
            return Vec::new();
        };
        let AcademicBlock::Table(rows) = &item.block else {
            return Vec::new();
        };
        self.engine
            .get(ROOT, format!("word-table/{}", item.node_id()))
            .ok()
            .flatten()
            .and_then(|(value, _)| serde_json::from_str::<Vec<CellSpan>>(value.as_str()?).ok())
            .unwrap_or_default()
            .into_iter()
            .filter(|span| {
                span.columns >= 2
                    && rows
                        .get(span.row)
                        .is_some_and(|row| span.column.saturating_add(span.columns) <= row.len())
            })
            .collect()
    }

    pub fn merge_word_cells(
        &mut self,
        asset: usize,
        row: usize,
        column: usize,
        columns: usize,
    ) -> Result<(), InvalidDelta> {
        let item = self.academic().get(asset).ok_or(InvalidDelta)?;
        let AcademicBlock::Table(rows) = &item.block else {
            return Err(InvalidDelta);
        };
        let count = rows.get(row).ok_or(InvalidDelta)?.len();
        if column >= count || columns == 1 || columns > count - column {
            return Err(InvalidDelta);
        }
        let mut spans = self.word_cell_spans(asset);
        if columns == 0 {
            spans.retain(|s| s.row != row || !(s.column..s.column + s.columns).contains(&column));
        } else {
            if spans.iter().any(|s| {
                s.row == row && s.column < column + columns && column < s.column + s.columns
            }) {
                return Err(InvalidDelta);
            }
            spans.push(CellSpan {
                row,
                column,
                columns,
            });
        }
        self.engine
            .put(
                ROOT,
                format!("word-table/{}", item.node_id()),
                serde_json::to_string(&spans).map_err(|_| InvalidDelta)?,
            )
            .map_err(|_| InvalidDelta)?;
        self.commit_word();
        Ok(())
    }

    pub fn tracking_baseline(&self) -> Option<String> {
        Some(
            self.engine
                .get(ROOT, "word-tracking")
                .ok()
                .flatten()?
                .0
                .as_str()?
                .to_owned(),
        )
    }

    pub fn word_tracking(&mut self, action: &str) -> Result<(), InvalidDelta> {
        match action {
            "Start" | "Accept" => {
                if action == "Start" && self.tracking_baseline().is_some() {
                    return Ok(());
                }
                let baseline = self.text().to_owned();
                self.engine
                    .put(ROOT, "word-tracking", baseline)
                    .map_err(|_| InvalidDelta)?;
            }
            "Stop" => {
                self.engine
                    .delete(ROOT, "word-tracking")
                    .map_err(|_| InvalidDelta)?;
            }
            "Reject" => {
                let baseline = self.tracking_baseline().ok_or(InvalidDelta)?;
                self.set_text(&baseline);
                return Ok(());
            }
            _ => return Err(InvalidDelta),
        }
        self.commit_word();
        Ok(())
    }

    fn commit_word(&mut self) {
        self.engine.commit();
        self.revision += 1;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn unicode_marks_and_anchored_fields_survive_a_snapshot_and_an_insertion() {
        let mut doc = Document::default();
        doc.set_text("é café");
        doc.format_word(3..8, "Bold", "", false).unwrap();
        doc.insert_word_field(8, "Footnote", "Observación").unwrap();
        doc.replace_text(0..0, "¡").unwrap();

        let mut restored = Document::default();
        restored.restore(&doc.snapshot()).unwrap();
        assert_eq!(restored.word_marks()[0].range, 5..10);
        assert_eq!(restored.word_fields()[0].position, 10);
        assert_eq!(restored.word_fields()[0].value, "Observación");
        restored.format_word(5..10, "Bold", "", true).unwrap();
        assert!(restored.word_marks().is_empty());
    }

    #[test]
    fn tracking_rejects_text_without_replacing_unchanged_positions() {
        let mut doc = Document::default();
        doc.set_text("é hola mundo");
        doc.format_word(3..7, "Italic", "", false).unwrap();
        doc.word_tracking("Start").unwrap();
        doc.replace_text(8..13, "planeta").unwrap();
        let diff = text_difference(&doc.tracking_baseline().unwrap(), doc.text());
        assert_eq!(
            (diff.start, diff.before.as_str(), diff.after.as_str()),
            (8, "mundo", "planeta")
        );
        doc.word_tracking("Reject").unwrap();
        assert_eq!(doc.text(), "é hola mundo");
        assert_eq!(doc.word_marks()[0].range, 3..7);
    }
}
