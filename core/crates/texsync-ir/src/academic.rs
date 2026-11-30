use automerge::transaction::Transactable;
use automerge::{AutoCommit, Cursor, MoveCursor, ObjId, ObjType, ReadDoc, ScalarValue, Value};

use crate::math::format_math_label;
use crate::math::valid_math_tree;
use crate::{Document, InvalidDelta, MathAtom};

pub(super) const CONTENT: &str = "academic_content";
pub const MAX_ITEMS: usize = 128;
pub const MAX_IMAGE_BYTES: usize = 8 * 1024 * 1024;
pub const MAX_MEDIA_BYTES: usize = 24 * 1024 * 1024;
const MAX_TABLE_ROWS: usize = 256;
const MAX_TABLE_COLUMNS: usize = 16;

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum Formula {
    Expression(String),
    Composition(Vec<MathAtom>),
    Fraction {
        numerator: String,
        denominator: String,
    },
    SquareRoot(String),
}

impl Formula {
    pub fn from_atoms(atoms: Vec<MathAtom>) -> Option<Self> {
        valid_math_tree(&atoms).then_some(Self::Composition(atoms))
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum AcademicBlock {
    Figure {
        caption: String,
        bytes: Vec<u8>,
        alignment: FigureAlignment,
        format: Option<FigureFormat>,
    },
    Equation(Formula),
    Table(Vec<Vec<String>>),
    Citation {
        author: String,
        title: String,
        year: String,
        publication: String,
        identifier: String,
    },
}

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum FigureAlignment {
    Left,
    #[default]
    Center,
    Right,
}

impl FigureAlignment {
    fn name(self) -> &'static str {
        match self {
            Self::Left => "left",
            Self::Center => "center",
            Self::Right => "right",
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub enum FigurePlacement {
    Here,
    Top,
    Bottom,
    FloatPage,
}

#[derive(Clone, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub struct FigureFormat {
    pub filename: String,
    pub width_percent: u8,
    pub placement: Vec<FigurePlacement>,
    pub relax_layout_limits: bool,
    #[serde(default)]
    pub preserve_filename: bool,
}

impl FigureFormat {
    fn valid(&self) -> bool {
        (5..=100).contains(&self.width_percent)
            && !self.filename.is_empty()
            && self.filename.len() <= 720
            && self.filename.trim_matches(['.', ' ']) == self.filename
            && self.filename.chars().all(|c| {
                !c.is_ascii() && !c.is_control()
                    || c.is_ascii_alphanumeric()
                    || matches!(c, '.' | ' ' | '_' | '-')
            })
            && !self.placement.is_empty()
            && self.placement.len() <= 4
            && self
                .placement
                .iter()
                .enumerate()
                .all(|(i, p)| !self.placement[..i].contains(p))
    }
}

pub enum ProjectionEdit {
    Equation(Formula),
    Table(Vec<Vec<String>>),
    Figure(FigureAlignment),
}

#[derive(Clone, Copy)]
pub enum ImageFormat {
    Png,
    Jpeg,
}

impl AcademicBlock {
    pub fn imported_table(mut rows: Vec<Vec<String>>) -> Option<Self> {
        let columns = rows.iter().map(Vec::len).max()?;
        if columns == 0 || columns > MAX_TABLE_COLUMNS || rows.len() > MAX_TABLE_ROWS {
            return None;
        }
        for row in &mut rows {
            row.resize(columns, String::new());
        }
        let table = Self::Table(rows);
        table.validate().ok()?;
        Some(table)
    }

    pub fn citation_reference(&self) -> Option<String> {
        let Self::Citation {
            author,
            title,
            year,
            publication,
            identifier,
        } = self
        else {
            return None;
        };
        let mut reference = format!("{author} ({year}). {title}.");
        for detail in [publication, identifier]
            .into_iter()
            .filter(|part| !part.is_empty())
        {
            reference.push(' ');
            reference.push_str(detail);
        }
        Some(reference)
    }

    pub fn image_format(bytes: &[u8]) -> Option<ImageFormat> {
        if bytes.starts_with(b"\x89PNG\r\n\x1a\n") && bytes.ends_with(b"IEND\xaeB`\x82") {
            Some(ImageFormat::Png)
        } else if bytes.starts_with(b"\xff\xd8\xff") && bytes.ends_with(b"\xff\xd9") {
            Some(ImageFormat::Jpeg)
        } else {
            None
        }
    }

    fn validate(&self) -> Result<(), InvalidDelta> {
        let valid = match self {
            Self::Figure {
                caption,
                bytes,
                format,
                ..
            } => {
                (caption.is_empty() || valid_text(caption))
                    && format.as_ref().is_none_or(FigureFormat::valid)
                    && bytes.len() <= MAX_IMAGE_BYTES
                    && Self::image_format(bytes).is_some()
            }
            Self::Equation(formula) => match formula {
                Formula::Expression(expression) | Formula::SquareRoot(expression) => {
                    valid_math(expression)
                }
                Formula::Composition(atoms) => valid_math_tree(atoms),
                Formula::Fraction {
                    numerator,
                    denominator,
                } => valid_math(numerator) && valid_math(denominator),
            },
            Self::Table(rows) => {
                let columns = rows.first().map_or(0, Vec::len);
                (1..=MAX_TABLE_COLUMNS).contains(&columns)
                    && rows.len() <= MAX_TABLE_ROWS
                    && rows.iter().all(|row| {
                        row.len() == columns
                            && row.iter().all(|cell| {
                                cell.len() <= 4096
                                    && !cell
                                        .chars()
                                        .any(|c| c.is_control() && c != '\n' && c != '\t')
                            })
                    })
                    && rows.iter().flatten().map(String::len).sum::<usize>() <= 128 * 1024
            }
            Self::Citation {
                author,
                title,
                year,
                publication,
                identifier,
            } => {
                (publication.is_empty() || valid_text(publication))
                    && (identifier.is_empty() || valid_text(identifier))
                    && valid_text(author)
                    && valid_text(title)
                    && year.len() == 4
                    && year.bytes().all(|byte| byte.is_ascii_digit())
            }
        };
        valid.then_some(()).ok_or(InvalidDelta)
    }
}

pub const SUPERSCRIPTS: &str = "⁰¹²³⁴⁵⁶⁷⁸⁹";
pub const SUBSCRIPTS: &str = "₀₁₂₃₄₅₆₇₈₉";

pub(crate) fn is_math_symbol(c: char) -> bool {
    c.is_ascii_alphanumeric()
        || " +-−=()[]/.,:!<>".contains(c)
        || SUPERSCRIPTS.contains(c)
        || SUBSCRIPTS.contains(c)
        || "αβγδεθλμπσφωΔΣΩ∑∫∞×·÷≤≥≠±→∂≃".contains(c)
}

fn valid_math(expression: &str) -> bool {
    valid_text(expression) && expression.chars().all(is_math_symbol)
}

fn valid_text(text: &str) -> bool {
    !text.trim().is_empty() && text.len() <= 1024 && !text.chars().any(char::is_control)
}

#[derive(Clone, PartialEq)]
pub struct AcademicItem {
    id: ObjId,
    anchor: Cursor,
    pub position: usize,
    pub block: AcademicBlock,
    pub visual: Option<crate::FigureVisual>,
    pub citation_key: Option<String>,
}

impl AcademicItem {
    pub(super) fn object_id(&self) -> &ObjId {
        &self.id
    }

    pub fn node_id(&self) -> String {
        self.id.to_string()
    }
}

impl Document {
    pub fn insert_academic(
        &mut self,
        position: usize,
        block: AcademicBlock,
    ) -> Result<(), InvalidDelta> {
        self.insert_academic_item(position, block, None, None)
    }

    pub fn insert_citation_reference(
        &mut self,
        position: usize,
        key: &str,
    ) -> Result<(), InvalidDelta> {
        let entry = self.bibliography_entry(key).ok_or(InvalidDelta)?;
        self.insert_academic_item(
            position,
            AcademicBlock::Citation {
                author: if entry.author.is_empty() {
                    "Anónimo".into()
                } else {
                    entry.author
                },
                title: entry.title,
                year: if entry.year.is_empty() {
                    "0000".into()
                } else {
                    entry.year
                },
                publication: entry.publication,
                identifier: entry.doi,
            },
            Some(key),
            None,
        )
    }

    pub fn insert_word_shape(
        &mut self,
        position: usize,
        bytes: Vec<u8>,
        shape: crate::VisualShape,
    ) -> Result<(), InvalidDelta> {
        if shape == crate::VisualShape::None {
            return Err(InvalidDelta);
        }
        self.insert_academic_item(
            position,
            AcademicBlock::Figure {
                caption: String::new(),
                bytes,
                alignment: FigureAlignment::Center,
                format: None,
            },
            None,
            Some(crate::FigureVisual {
                shape,
                width_percent: 30,
                ..crate::FigureVisual::default()
            }),
        )
    }

    fn insert_academic_item(
        &mut self,
        position: usize,
        block: AcademicBlock,
        key: Option<&str>,
        visual: Option<crate::FigureVisual>,
    ) -> Result<(), InvalidDelta> {
        block.validate()?;
        if !self.text().is_char_boundary(position) || self.academic.len() >= MAX_ITEMS {
            return Err(InvalidDelta);
        }
        if let AcademicBlock::Figure { bytes, .. } = &block {
            let total = self
                .academic
                .iter()
                .filter_map(|item| match &item.block {
                    AcademicBlock::Figure { bytes, .. } => Some(bytes.len()),
                    AcademicBlock::Equation(_)
                    | AcademicBlock::Table(_)
                    | AcademicBlock::Citation { .. } => None,
                })
                .sum::<usize>();
            if total + bytes.len() > MAX_MEDIA_BYTES {
                return Err(InvalidDelta);
            }
        }
        // An insertion at the caret follows the preceding character when the user appends text.
        let anchor = make_anchor(&self.engine, &self.body, self.text(), position)?;
        let list = &self.academic_list;
        let index = self.engine.length(list);
        let entry = self
            .engine
            .insert_object(list, index, ObjType::Map)
            .expect("academic list must be writable");
        let engine = &mut self.engine;
        engine
            .put(&entry, "anchor", anchor.to_bytes())
            .expect("academic entry must be writable");
        let (kind, fields) = match block {
            AcademicBlock::Figure {
                caption,
                bytes,
                alignment,
                format,
            } => {
                if let Some(format) = format {
                    engine
                        .put(
                            &entry,
                            "format",
                            serde_json::to_string(&format).expect("figure format serializes"),
                        )
                        .expect("academic entry must be writable");
                }
                engine
                    .put(&entry, "bytes", bytes)
                    .expect("academic entry must be writable");
                (
                    "figure",
                    vec![("caption", caption), ("alignment", alignment.name().into())],
                )
            }
            AcademicBlock::Equation(formula) => formula_fields(formula),
            AcademicBlock::Table(rows) => (
                "table",
                vec![(
                    "cells",
                    serde_json::to_string(&rows).expect("table serializes"),
                )],
            ),
            AcademicBlock::Citation {
                author,
                title,
                year,
                publication,
                identifier,
            } => (
                "citation",
                vec![
                    ("author", author),
                    ("title", title),
                    ("year", year),
                    ("publication", publication),
                    ("identifier", identifier),
                ],
            ),
        };
        engine
            .put(&entry, "kind", kind)
            .expect("academic entry must be writable");
        for (field, value) in fields {
            engine
                .put(&entry, field, value)
                .expect("academic entry must be writable");
        }
        if let Some(visual) = visual {
            engine
                .put(
                    &entry,
                    "visual",
                    serde_json::to_string(&visual).map_err(|_| InvalidDelta)?,
                )
                .map_err(|_| InvalidDelta)?;
        }
        if let Some(key) = key {
            engine
                .put(&entry, "citation_key", key)
                .map_err(|_| InvalidDelta)?;
        }
        self.commit_academic();
        Ok(())
    }

    pub fn academic(&self) -> &[AcademicItem] {
        &self.academic
    }

    /// Applies the projected body, revisions of existing entries, and new equations atomically.
    /// Existing positions and revisions are indexed by academic list order.
    pub fn apply_projection(
        &mut self,
        text: String,
        entries: Vec<(usize, Option<ProjectionEdit>)>,
        equations: Vec<(usize, Formula)>,
    ) -> Result<(), InvalidDelta> {
        if text.contains('\r')
            || entries.len() != self.academic.len()
            || entries.len() + equations.len() > MAX_ITEMS
        {
            return Err(InvalidDelta);
        }
        let mut candidate = self.engine.clone();
        if self.projected_text != text {
            candidate
                .update_text(&self.body, &text)
                .map_err(|_| InvalidDelta)?;
        }
        for (index, (position, edit)) in entries.into_iter().enumerate() {
            let item = &self.academic[index];
            if !text.is_char_boundary(position) {
                return Err(InvalidDelta);
            }
            let entry = candidate
                .get(&self.academic_list, index)
                .map_err(|_| InvalidDelta)?
                .ok_or(InvalidDelta)?
                .1;
            if resolve_anchor(&candidate, &self.body, &item.anchor, &text)? != position {
                let anchor = make_anchor(&candidate, &self.body, &text, position)?;
                candidate
                    .put(&entry, "anchor", anchor.to_bytes())
                    .map_err(|_| InvalidDelta)?;
            }
            if let Some(ProjectionEdit::Figure(alignment)) = &edit {
                let AcademicBlock::Figure {
                    alignment: previous,
                    ..
                } = &item.block
                else {
                    return Err(InvalidDelta);
                };
                if previous != alignment {
                    candidate
                        .put(&entry, "alignment", alignment.name())
                        .map_err(|_| InvalidDelta)?;
                }
            }
            if let Some(ProjectionEdit::Table(rows)) = &edit {
                let AcademicBlock::Table(previous) = &item.block else {
                    return Err(InvalidDelta);
                };
                if previous != rows {
                    candidate
                        .put(
                            &entry,
                            "cells",
                            serde_json::to_string(rows).map_err(|_| InvalidDelta)?,
                        )
                        .map_err(|_| InvalidDelta)?;
                }
            }
            if let Some(ProjectionEdit::Equation(formula)) = edit {
                let AcademicBlock::Equation(current) = &item.block else {
                    return Err(InvalidDelta);
                };
                if &formula != current {
                    if matches!(current, Formula::Composition(_))
                        && !matches!(formula, Formula::Composition(_))
                    {
                        candidate.delete(&entry, "math").map_err(|_| InvalidDelta)?;
                    }
                    let (kind, values) = formula_fields(formula);
                    candidate
                        .put(&entry, "kind", kind)
                        .map_err(|_| InvalidDelta)?;
                    if kind != "fraction" && matches!(current, Formula::Fraction { .. }) {
                        candidate
                            .delete(&entry, "denominator")
                            .map_err(|_| InvalidDelta)?;
                    }
                    for (key, value) in values {
                        candidate
                            .put(&entry, key, value)
                            .map_err(|_| InvalidDelta)?;
                    }
                }
            }
        }
        for (position, formula) in equations {
            let anchor = make_anchor(&candidate, &self.body, &text, position)?;
            let index = candidate.length(&self.academic_list);
            let item = candidate
                .insert_object(&self.academic_list, index, ObjType::Map)
                .map_err(|_| InvalidDelta)?;
            let (kind, fields) = formula_fields(formula);
            candidate
                .put(&item, "anchor", anchor.to_bytes())
                .map_err(|_| InvalidDelta)?;
            candidate
                .put(&item, "kind", kind)
                .map_err(|_| InvalidDelta)?;
            for (field, value) in fields {
                candidate
                    .put(&item, field, value)
                    .map_err(|_| InvalidDelta)?;
            }
        }
        let academic = read_academic(&candidate, &self.body, &self.academic_list, &text)?;
        if candidate.commit().is_some() {
            self.engine = candidate;
            self.projected_text = text;
            self.academic = academic;
            self.revision += 1;
        }
        Ok(())
    }

    pub fn replace_table_cell(
        &mut self,
        index: usize,
        row: usize,
        column: usize,
        text: String,
    ) -> Result<(), InvalidDelta> {
        let Some(AcademicBlock::Table(current)) = self.academic.get(index).map(|item| &item.block)
        else {
            return Err(InvalidDelta);
        };
        let mut rows = current.clone();
        let value = rows
            .get_mut(row)
            .and_then(|row| row.get_mut(column))
            .ok_or(InvalidDelta)?;
        if *value == text {
            return Ok(());
        }
        *value = text;
        let replacement = AcademicBlock::Table(rows);
        replacement.validate()?;
        let AcademicBlock::Table(rows) = replacement else {
            unreachable!()
        };
        let entry = self
            .engine
            .get(&self.academic_list, index)
            .map_err(|_| InvalidDelta)?
            .ok_or(InvalidDelta)?
            .1;
        self.engine
            .put(
                &entry,
                "cells",
                serde_json::to_string(&rows).map_err(|_| InvalidDelta)?,
            )
            .map_err(|_| InvalidDelta)?;
        self.commit_academic();
        Ok(())
    }

    pub fn replace_word_table(
        &mut self,
        index: usize,
        rows: Vec<Vec<String>>,
    ) -> Result<(), InvalidDelta> {
        let item = self.academic.get(index).ok_or(InvalidDelta)?;
        let AcademicBlock::Table(current) = &item.block else {
            return Err(InvalidDelta);
        };
        if *current == rows {
            return Ok(());
        }
        let block = AcademicBlock::Table(rows);
        block.validate()?;
        let AcademicBlock::Table(rows) = block else {
            unreachable!();
        };
        self.engine
            .put(
                &item.id,
                "cells",
                serde_json::to_string(&rows).map_err(|_| InvalidDelta)?,
            )
            .map_err(|_| InvalidDelta)?;
        self.commit_academic();
        Ok(())
    }

    pub fn move_figure(&mut self, index: usize, position: usize) -> Result<(), InvalidDelta> {
        self.update_figure_placement(index, Some(position), None, None)
    }

    pub fn align_figure(
        &mut self,
        index: usize,
        alignment: FigureAlignment,
    ) -> Result<(), InvalidDelta> {
        self.update_figure_placement(index, None, Some(alignment), None)
    }

    pub fn update_figure_placement(
        &mut self,
        index: usize,
        position: Option<usize>,
        alignment: Option<FigureAlignment>,
        visual: Option<crate::FigureVisual>,
    ) -> Result<(), InvalidDelta> {
        let item = self.academic.get(index).ok_or(InvalidDelta)?;
        let AcademicBlock::Figure {
            alignment: previous,
            ..
        } = &item.block
        else {
            return Err(InvalidDelta);
        };
        let anchor = position
            .filter(|position| *position != item.position)
            .map(|position| make_anchor(&self.engine, &self.body, &self.projected_text, position))
            .transpose()?;
        let alignment = alignment.filter(|value| value != previous);
        let visual = visual.filter(|value| Some(value) != item.visual.as_ref());
        if visual.as_ref().is_some_and(|value| !value.validate()) {
            return Err(InvalidDelta);
        }
        if anchor.is_none() && alignment.is_none() && visual.is_none() {
            return Ok(());
        }
        let entry = item.id.clone();
        if let Some(anchor) = anchor {
            self.engine
                .put(&entry, "anchor", anchor.to_bytes())
                .map_err(|_| InvalidDelta)?;
        }
        if let Some(alignment) = alignment {
            self.engine
                .put(&entry, "alignment", alignment.name())
                .map_err(|_| InvalidDelta)?;
        }
        if let Some(visual) = visual {
            self.engine
                .put(
                    &entry,
                    "visual",
                    serde_json::to_string(&visual).map_err(|_| InvalidDelta)?,
                )
                .map_err(|_| InvalidDelta)?;
        }
        self.commit_academic();
        Ok(())
    }

    pub fn figure_visual(&self, index: usize) -> Option<crate::FigureVisual> {
        let item = self.academic.get(index)?;
        let AcademicBlock::Figure {
            format, caption, ..
        } = &item.block
        else {
            return None;
        };
        Some(item.visual.clone().unwrap_or_else(|| crate::FigureVisual {
            width_percent: format.as_ref().map_or(65, |format| format.width_percent),
            caption: !caption.is_empty() || format.is_none(),
            ..crate::FigureVisual::default()
        }))
    }

    pub fn group_visual_nodes(
        &mut self,
        assets: &[usize],
        style: Option<crate::VisualGroupStyle>,
    ) -> Result<(), InvalidDelta> {
        use std::collections::BTreeSet;
        let mut selected: BTreeSet<_> = assets.iter().copied().collect();
        if selected.is_empty()
            || selected
                .iter()
                .any(|&index| self.figure_visual(index).is_none())
        {
            return Err(InvalidDelta);
        }
        let groups: BTreeSet<_> = selected
            .iter()
            .filter_map(|&index| {
                self.academic[index]
                    .visual
                    .as_ref()?
                    .group
                    .as_ref()
                    .map(|group| &group.id)
            })
            .collect();
        selected.extend(
            self.academic
                .iter()
                .enumerate()
                .filter_map(|(index, item)| {
                    item.visual
                        .as_ref()?
                        .group
                        .as_ref()
                        .filter(|group| groups.contains(&group.id))
                        .map(|_| index)
                }),
        );
        if style.is_some() && selected.len() < 2 {
            return Err(InvalidDelta);
        }
        let group = style.map(|style| crate::VisualGroup {
            id: self.academic[*selected.first().expect("validated selection")].node_id(),
            style,
        });
        let target = if style.is_some() {
            let position = selected
                .iter()
                .map(|&i| self.academic[i].position)
                .min()
                .ok_or(InvalidDelta)?;
            Some(make_anchor(&self.engine, &self.body, &self.projected_text, position)?.to_bytes())
        } else {
            None
        };
        let mut changes = Vec::new();
        for index in selected {
            let mut visual = self.figure_visual(index).ok_or(InvalidDelta)?;
            visual.group.clone_from(&group);
            if !visual.validate() {
                return Err(InvalidDelta);
            }
            changes.push((
                self.academic[index].id.clone(),
                serde_json::to_string(&visual).map_err(|_| InvalidDelta)?,
            ));
        }
        for (id, value) in changes {
            self.engine
                .put(&id, "visual", value)
                .map_err(|_| InvalidDelta)?;
            if let Some(anchor) = &target {
                self.engine
                    .put(&id, "anchor", anchor.clone())
                    .map_err(|_| InvalidDelta)?;
            }
        }
        self.commit_academic();
        Ok(())
    }

    pub fn document_theme(&self) -> crate::DocumentTheme {
        self.engine
            .get(automerge::ROOT, "document_theme")
            .ok()
            .flatten()
            .and_then(|(value, _)| serde_json::from_str(value.as_str()?).ok())
            .unwrap_or_default()
    }

    pub fn apply_document_theme(
        &mut self,
        theme: crate::DocumentTheme,
    ) -> Result<(), InvalidDelta> {
        if theme == self.document_theme() {
            return Ok(());
        }
        self.engine
            .put(
                automerge::ROOT,
                "document_theme",
                serde_json::to_string(&theme).map_err(|_| InvalidDelta)?,
            )
            .map_err(|_| InvalidDelta)?;
        self.commit_academic();
        Ok(())
    }

    pub fn replace_figure(&mut self, index: usize, bytes: Vec<u8>) -> Result<(), InvalidDelta> {
        let Some(AcademicItem {
            block: AcademicBlock::Figure {
                bytes: previous, ..
            },
            ..
        }) = self.academic.get(index)
        else {
            return Err(InvalidDelta);
        };
        let total: usize = self
            .academic
            .iter()
            .filter_map(|item| match &item.block {
                AcademicBlock::Figure { bytes, .. } => Some(bytes.len()),
                AcademicBlock::Equation(_)
                | AcademicBlock::Table(_)
                | AcademicBlock::Citation { .. } => None,
            })
            .sum();
        if bytes.len() > MAX_IMAGE_BYTES
            || total - previous.len() + bytes.len() > MAX_MEDIA_BYTES
            || AcademicBlock::image_format(&bytes).is_none()
        {
            return Err(InvalidDelta);
        }
        let entry = self
            .engine
            .get(&self.academic_list, index)
            .map_err(|_| InvalidDelta)?
            .ok_or(InvalidDelta)?
            .1;
        self.engine
            .put(&entry, "bytes", bytes)
            .map_err(|_| InvalidDelta)?;
        self.commit_academic();
        Ok(())
    }

    pub fn remove_academic(&mut self, index: usize) -> Result<(), InvalidDelta> {
        if index >= self.academic.len() {
            return Err(InvalidDelta);
        }
        self.engine
            .delete(&self.academic_list, index)
            .expect("academic entry must exist");
        self.commit_academic();
        Ok(())
    }

    pub(super) fn commit_academic(&mut self) {
        self.engine.commit();
        self.refresh_academic();
        self.revision += 1;
    }

    pub(super) fn refresh_anchors(&mut self) {
        for item in &mut self.academic {
            item.position =
                resolve_anchor(&self.engine, &self.body, &item.anchor, &self.projected_text)
                    .expect("academic anchor must belong to the document body");
        }
    }

    fn refresh_academic(&mut self) {
        self.academic = read_academic(
            &self.engine,
            &self.body,
            &self.academic_list,
            &self.projected_text,
        )
        .expect("local edits preserve academic content");
    }
}

pub(super) fn read_academic(
    engine: &AutoCommit,
    body: &ObjId,
    list: &ObjId,
    text: &str,
) -> Result<Vec<AcademicItem>, InvalidDelta> {
    let roots = engine
        .get_all(automerge::ROOT, CONTENT)
        .map_err(|_| InvalidDelta)?;
    if !matches!(&roots[..], [(Value::Object(ObjType::List), id)] if id == list)
        || engine.length(list) > MAX_ITEMS
    {
        return Err(InvalidDelta);
    }
    let mut result = Vec::new();
    let mut total_bytes = 0;
    for index in 0..engine.length(list) {
        let entries = engine.get_all(list, index).map_err(|_| InvalidDelta)?;
        let [(Value::Object(ObjType::Map), entry)] = &entries[..] else {
            return Err(InvalidDelta);
        };
        let anchor = Cursor::try_from(bytes(engine, entry, "anchor")?).map_err(|_| InvalidDelta)?;
        let position = resolve_anchor(engine, body, &anchor, text)?;
        let field = |key| string(engine, entry, key);
        let block = match field("kind")?.as_str() {
            "figure" => {
                let bytes = bytes(engine, entry, "bytes")?;
                total_bytes += bytes.len();
                if total_bytes > MAX_MEDIA_BYTES {
                    return Err(InvalidDelta);
                }
                AcademicBlock::Figure {
                    caption: field("caption")?,
                    bytes,
                    format: match optional_string(engine, entry, "format")?.as_str() {
                        "" => None,
                        value => Some(serde_json::from_str(value).map_err(|_| InvalidDelta)?),
                    },
                    alignment: match optional_string(engine, entry, "alignment")?.as_str() {
                        "left" => FigureAlignment::Left,
                        "" | "center" => FigureAlignment::Center,
                        "right" => FigureAlignment::Right,
                        _ => return Err(InvalidDelta),
                    },
                }
            }
            "expression" => {
                AcademicBlock::Equation(read_expression(engine, entry, field("expression")?)?)
            }
            "fraction" => AcademicBlock::Equation(Formula::Fraction {
                numerator: field("expression")?,
                denominator: field("denominator")?,
            }),
            "root" => AcademicBlock::Equation(Formula::SquareRoot(field("expression")?)),
            "table" => {
                let json = field("cells")?;
                if json.len() > 800 * 1024 {
                    return Err(InvalidDelta);
                }
                AcademicBlock::Table(serde_json::from_str(&json).map_err(|_| InvalidDelta)?)
            }
            "citation" => AcademicBlock::Citation {
                author: field("author")?,
                title: field("title")?,
                year: field("year")?,
                publication: optional_string(engine, entry, "publication")?,
                identifier: optional_string(engine, entry, "identifier")?,
            },
            _ => return Err(InvalidDelta),
        };
        block.validate()?;
        let visual = match optional_string(engine, entry, "visual")?.as_str() {
            "" => None,
            value if matches!(block, AcademicBlock::Figure { .. }) => {
                let visual: crate::FigureVisual =
                    serde_json::from_str(value).map_err(|_| InvalidDelta)?;
                if !visual.validate() {
                    return Err(InvalidDelta);
                }
                Some(visual)
            }
            _ => return Err(InvalidDelta),
        };
        let citation_key = match optional_string(engine, entry, "citation_key")? {
            value if value.is_empty() => None,
            value
                if matches!(block, AcademicBlock::Citation { .. })
                    && crate::BibliographyEntry::valid_key(&value) =>
            {
                Some(value)
            }
            _ => return Err(InvalidDelta),
        };
        result.push(AcademicItem {
            id: entry.clone(),
            anchor,
            position,
            block,
            visual,
            citation_key,
        });
    }
    Ok(result)
}

fn optional_string(engine: &AutoCommit, entry: &ObjId, key: &str) -> Result<String, InvalidDelta> {
    if engine.get(entry, key).map_err(|_| InvalidDelta)?.is_none() {
        return Ok(String::new());
    }
    string(engine, entry, key)
}

pub(super) fn resolve_anchor(
    engine: &AutoCommit,
    body: &ObjId,
    anchor: &Cursor,
    text: &str,
) -> Result<usize, InvalidDelta> {
    match anchor {
        Cursor::Start => Ok(0),
        Cursor::End => Err(InvalidDelta),
        Cursor::Op(_) => {
            let left = engine
                .get_cursor_position(body, anchor, None)
                .map_err(|_| InvalidDelta)?;
            let suffix = text.get(left..).ok_or(InvalidDelta)?;
            let Some(first) = suffix.chars().next() else {
                return Ok(left);
            };
            if left == 0 {
                let visible = engine
                    .get_cursor_moving(body, left, None, MoveCursor::Before)
                    .map_err(|_| InvalidDelta)?;
                if visible != *anchor {
                    // Before resolves to zero both for a surviving first character and for a
                    // deletion with no predecessor. After distinguishes the original boundary.
                    let encoded = anchor.to_string();
                    if let Some(operation) = encoded.strip_prefix('-') {
                        let after = Cursor::try_from(operation).map_err(|_| InvalidDelta)?;
                        let boundary = engine
                            .get_cursor_position(body, &after, None)
                            .map_err(|_| InvalidDelta)?;
                        if boundary == 0 {
                            return Ok(0);
                        }
                    }
                }
            }
            Ok(left + first.len_utf8())
        }
    }
}

pub(super) fn make_anchor(
    engine: &AutoCommit,
    body: &ObjId,
    text: &str,
    position: usize,
) -> Result<Cursor, InvalidDelta> {
    match text
        .get(..position)
        .ok_or(InvalidDelta)?
        .char_indices()
        .next_back()
    {
        Some((left, _)) => engine
            .get_cursor_moving(body, left, None, MoveCursor::Before)
            .map_err(|_| InvalidDelta),
        None => Ok(Cursor::Start),
    }
}

fn formula_fields(formula: Formula) -> (&'static str, Vec<(&'static str, String)>) {
    match formula {
        Formula::Expression(expression) => ("expression", vec![("expression", expression)]),
        Formula::Composition(atoms) => (
            "expression",
            vec![
                ("expression", compatibility_label(&atoms)),
                (
                    "math",
                    serde_json::to_string(&atoms).expect("math atoms serialize to JSON"),
                ),
            ],
        ),
        Formula::Fraction {
            numerator,
            denominator,
        } => (
            "fraction",
            vec![("expression", numerator), ("denominator", denominator)],
        ),
        Formula::SquareRoot(radicand) => ("root", vec![("expression", radicand)]),
    }
}

fn compatibility_label(atoms: &[MathAtom]) -> String {
    format_math_label(atoms, false)
        .chars()
        .map(|c| match c {
            'ₚ' => 'p',
            'ᵢ' => 'i',
            '√' => 'R',
            _ => c,
        })
        .collect()
}

fn read_expression(
    engine: &AutoCommit,
    entry: &ObjId,
    expression: String,
) -> Result<Formula, InvalidDelta> {
    let values = engine.get_all(entry, "math").map_err(|_| InvalidDelta)?;
    if values.is_empty() {
        return Ok(Formula::Expression(expression));
    }
    let [(Value::Scalar(value), _)] = &values[..] else {
        return Err(InvalidDelta);
    };
    let ScalarValue::Str(data) = value.as_ref() else {
        return Err(InvalidDelta);
    };
    if data.len() > 24 * 1024 {
        return Err(InvalidDelta);
    }
    let atoms: Vec<MathAtom> = serde_json::from_str(data).map_err(|_| InvalidDelta)?;
    if !valid_math_tree(&atoms) {
        return Err(InvalidDelta);
    }
    // Older editors can still replace the linear expression without knowing this field.
    if compatibility_label(&atoms) != expression {
        return Ok(Formula::Expression(expression));
    }
    Ok(Formula::Composition(atoms))
}

fn string(engine: &AutoCommit, entry: &ObjId, key: &str) -> Result<String, InvalidDelta> {
    let fields = engine.get_all(entry, key).map_err(|_| InvalidDelta)?;
    match &fields[..] {
        [(Value::Scalar(value), _)] if let ScalarValue::Str(text) = value.as_ref() => {
            Ok(text.to_string())
        }
        _ => Err(InvalidDelta),
    }
}

fn bytes(engine: &AutoCommit, entry: &ObjId, key: &str) -> Result<Vec<u8>, InvalidDelta> {
    let fields = engine.get_all(entry, key).map_err(|_| InvalidDelta)?;
    match &fields[..] {
        [(Value::Scalar(value), _)] if let ScalarValue::Bytes(bytes) = value.as_ref() => {
            Ok(bytes.clone())
        }
        _ => Err(InvalidDelta),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn anchor_distinguishes_a_live_first_character_from_its_deleted_boundary() {
        let mut document = Document::default();
        document.set_text("áβC");
        let position = "á".len();
        let anchor =
            make_anchor(&document.engine, &document.body, document.text(), position).unwrap();
        assert_eq!(
            resolve_anchor(&document.engine, &document.body, &anchor, document.text()),
            Ok(position)
        );

        assert!(document.replace_text(0..position, "").is_some());
        assert_eq!(document.text(), "βC");
        assert_eq!(
            resolve_anchor(&document.engine, &document.body, &anchor, document.text()),
            Ok(0)
        );
    }
}
