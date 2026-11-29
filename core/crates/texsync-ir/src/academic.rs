use automerge::transaction::Transactable;
use automerge::{AutoCommit, Cursor, MoveCursor, ObjId, ObjType, ReadDoc, ScalarValue, Value};

use crate::math::valid_math_tree;
use crate::{Document, InvalidDelta, MathAtom, math_label};

pub(super) const CONTENT: &str = "academic_content";
const MAX_ITEMS: usize = 128;
pub const MAX_IMAGE_BYTES: usize = 8 * 1024 * 1024;
const MAX_MEDIA_BYTES: usize = 24 * 1024 * 1024;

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

#[derive(Clone, Debug, PartialEq, Eq)]
pub enum AcademicBlock {
    Figure {
        caption: String,
        bytes: Vec<u8>,
    },
    Equation(Formula),
    Citation {
        author: String,
        title: String,
        year: String,
    },
}

#[derive(Clone, Copy)]
pub enum ImageFormat {
    Png,
    Jpeg,
}

impl AcademicBlock {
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
            Self::Figure { caption, bytes } => {
                valid_text(caption)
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
            Self::Citation {
                author,
                title,
                year,
            } => {
                valid_text(author)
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
    anchor: Cursor,
    pub position: usize,
    pub block: AcademicBlock,
}

impl Document {
    pub fn insert_academic(
        &mut self,
        position: usize,
        block: AcademicBlock,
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
                    AcademicBlock::Equation(_) | AcademicBlock::Citation { .. } => None,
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
            AcademicBlock::Figure { caption, bytes } => {
                engine
                    .put(&entry, "bytes", bytes)
                    .expect("academic entry must be writable");
                ("figure", vec![("caption", caption)])
            }
            AcademicBlock::Equation(formula) => formula_fields(formula),
            AcademicBlock::Citation {
                author,
                title,
                year,
            } => (
                "citation",
                vec![("author", author), ("title", title), ("year", year)],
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
        entries: Vec<(usize, Option<Formula>)>,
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
        for (index, (position, formula)) in entries.into_iter().enumerate() {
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
            if let Some(formula) = formula {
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

    pub fn move_figure(&mut self, index: usize, position: usize) -> Result<(), InvalidDelta> {
        let item = self.academic.get(index).ok_or(InvalidDelta)?;
        if !matches!(item.block, AcademicBlock::Figure { .. })
            || !self.projected_text.is_char_boundary(position)
        {
            return Err(InvalidDelta);
        }
        if position == item.position {
            return Ok(());
        }
        let anchor = make_anchor(&self.engine, &self.body, &self.projected_text, position)?;
        let entry = self
            .engine
            .get(&self.academic_list, index)
            .map_err(|_| InvalidDelta)?
            .ok_or(InvalidDelta)?
            .1;
        self.engine
            .put(&entry, "anchor", anchor.to_bytes())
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
                AcademicBlock::Equation(_) | AcademicBlock::Citation { .. } => None,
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

    pub fn import_text(&mut self, text: &str) {
        if !self.academic.is_empty() {
            self.engine
                .splice(
                    &self.academic_list,
                    0,
                    self.academic.len() as isize,
                    std::iter::empty::<ScalarValue>(),
                )
                .expect("academic list must be writable");
            self.commit_academic();
        }
        self.set_text(text);
    }

    fn commit_academic(&mut self) {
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
            "citation" => AcademicBlock::Citation {
                author: field("author")?,
                title: field("title")?,
                year: field("year")?,
            },
            _ => return Err(InvalidDelta),
        };
        block.validate()?;
        result.push(AcademicItem {
            anchor,
            position,
            block,
        });
    }
    Ok(result)
}

fn resolve_anchor(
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
            Ok(left + suffix.chars().next().map_or(0, char::len_utf8))
        }
    }
}

fn make_anchor(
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
    math_label(atoms)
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
