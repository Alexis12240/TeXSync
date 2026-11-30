// SPDX-License-Identifier: Apache-2.0
use std::{fmt::Write, ops::Range};

use texsync_ir::{Document, WordField, WordMark, plot_coordinates};

pub(super) struct Authoring {
    marks: Vec<WordMark>,
    fields: Vec<WordField>,
}

impl Authoring {
    pub fn new(doc: &Document) -> Self {
        Self {
            marks: doc.word_marks(),
            fields: doc.word_fields(),
        }
    }

    pub fn preamble(&self, out: &mut String) {
        if !self.marks.is_empty() {
            out.push_str("\\DeclareRobustCommand{\\texsyncinline}[2]{#1{#2}}\n\\DeclareRobustCommand{\\texsyncstyle}[2]{{#1#2}}\n");
            if self
                .marks
                .iter()
                .any(|mark| matches!(mark.kind.as_str(), "Highlight" | "Color"))
            {
                out.push_str("\\usepackage{xcolor}\n");
            }
            if self.marks.iter().any(|mark| mark.kind == "Strike") {
                out.push_str("\\usepackage[normalem]{ulem}\n");
            }
            if self.marks.iter().any(|mark| mark.kind == "Link") {
                out.push_str("\\usepackage{hyperref}\n");
            }
            if self.marks.iter().any(|mark| mark.kind == "Spacing") {
                out.push_str("\\usepackage{setspace}\n");
            }
        }
        if self.fields.is_empty() {
            return;
        }
        out.push_str("\\newcommand{\\texsyncfield}[1]{#1}\n");
        if self.fields.iter().any(|f| f.kind == "Plot") {
            out.push_str("\\usepackage{pgfplots}\n");
        }
        if self.fields.iter().any(|f| f.kind == "Endnote") {
            out.push_str("\\usepackage{endnotes}\\AtEndDocument{\\theendnotes}\n");
        }
    }

    pub fn write(
        &self,
        out: &mut String,
        text: &str,
        range: Range<usize>,
        include_end: bool,
        selection: Option<&Range<usize>>,
        map: &mut impl FnMut(bool, usize),
    ) {
        let active = self
            .marks
            .iter()
            .filter(|m| m.range.start < range.end && m.range.end > range.start)
            .collect::<Vec<_>>();
        let fields = self
            .fields
            .iter()
            .enumerate()
            .filter(|(_, f)| range.contains(&f.position) || include_end && f.position == range.end)
            .collect::<Vec<_>>();
        let mut structural = active
            .iter()
            .copied()
            .filter(|mark| is_structural(mark))
            .collect::<Vec<_>>();
        structural.sort_by_key(|m| {
            (
                m.range.start,
                std::cmp::Reverse(m.range.end),
                m.kind == "Heading",
            )
        });
        let mut emitted = Vec::new();
        let mut boundaries = vec![range.start, range.end];
        if !active.is_empty() {
            boundaries.extend(
                text[range.clone()]
                    .match_indices('\n')
                    .flat_map(|(i, _)| [range.start + i, range.start + i + 1]),
            );
        }
        for mark in &active {
            boundaries.extend([
                mark.range.start.max(range.start),
                mark.range.end.min(range.end),
            ]);
        }
        boundaries.extend(fields.iter().map(|(_, f)| f.position));
        boundaries.sort_unstable();
        boundaries.dedup();
        for (i, &at) in boundaries.iter().enumerate() {
            while emitted
                .last()
                .is_some_and(|mark: &&WordMark| mark.range.end <= at || at == range.end)
            {
                let mark = emitted.pop().expect("open format");
                if mark.kind == "Heading" {
                    out.push('}');
                } else {
                    out.push_str("\\par}");
                }
            }
            for (index, field) in fields
                .iter()
                .copied()
                .filter(|(_, field)| field.position == at)
            {
                write_field(out, field, index, &self.fields);
            }
            let Some(&next) = boundaries.get(i + 1) else {
                if include_end && selection.is_some_and(|s| s.start == at) {
                    map(false, out.len());
                }
                break;
            };
            for mark in structural
                .iter()
                .copied()
                .filter(|m| m.range.start.max(range.start) == at)
            {
                if let Some(decorator) = command(mark) {
                    if mark.kind == "Heading" {
                        let _ = write!(out, "\\texsyncinline{{{decorator}}}{{");
                    } else {
                        let _ = write!(out, "\\texsyncstyle{{{decorator}}}{{");
                    }
                    emitted.push(mark);
                }
            }
            let mut levels = 0;
            for mark in &active {
                if is_structural(mark) || !mark.range.contains(&at) || &text[at..next] == "\n" {
                    continue;
                }
                let Some(command) = command(mark) else {
                    continue;
                };
                let wrapper = if mark.kind == "Size" {
                    "texsyncstyle"
                } else {
                    "texsyncinline"
                };
                let _ = write!(out, "\\{wrapper}{{{command}}}{{");
                levels += 1;
            }
            if let Some(selection) = selection {
                for (is_end, value) in [(false, selection.start), (true, selection.end)] {
                    let matches = if is_end {
                        at < value && value <= next
                    } else {
                        at <= value && value < next
                    };
                    if matches && text.is_char_boundary(value) {
                        let mut escaped = String::new();
                        super::escape(&mut escaped, &text[at..value]);
                        map(is_end, out.len() + escaped.len());
                    }
                }
            }
            super::escape(out, &text[at..next]);
            out.extend(std::iter::repeat_n('}', levels));
        }
    }
}

fn is_structural(mark: &WordMark) -> bool {
    matches!(mark.kind.as_str(), "Heading" | "Alignment" | "Spacing")
}

fn command(mark: &WordMark) -> Option<String> {
    let v = &mark.value;
    Some(match mark.kind.as_str() {
        "Bold" => r"\textbf".into(),
        "Italic" => r"\textit".into(),
        "Underline" => r"\underline".into(),
        "Strike" => r"\sout".into(),
        "Subscript" => r"\textsubscript".into(),
        "Superscript" => r"\textsuperscript".into(),
        "Highlight" => r"\colorbox{yellow}".into(),
        "Color" => format!("\\textcolor[HTML]{{{v}}}"),
        "Link" => {
            let url = v.replace('%', "\\%").replace('#', "\\#");
            format!("\\href{{{url}}}")
        }
        "Size" => format!(
            "\\fontsize{{{v}}}{{{}}}\\selectfont ",
            v.parse::<u8>().ok()?.saturating_add(3)
        ),
        "Font" => match v.as_str() {
            "Sans" => r"\textsf",
            "Monospace" => r"\texttt",
            _ => r"\textrm",
        }
        .into(),
        "Alignment" => match v.as_str() {
            "Center" => r"\centering ",
            "Right" => r"\raggedleft ",
            "Left" => r"\raggedright ",
            _ => r"\relax ",
        }
        .into(),
        "Spacing" => format!("\\setstretch{{{v}}}"),
        "Heading" => match v.as_str() {
            "1" => r"\section",
            "2" => r"\subsection",
            "title" => r"\section*",
            _ => r"\paragraph",
        }
        .into(),
        _ => return None,
    })
}

fn write_field(out: &mut String, field: &WordField, index: usize, fields: &[WordField]) {
    out.push_str(r"\texsyncfield{");
    let command = match field.kind.as_str() {
        "Footnote" => Some("footnote"),
        "Endnote" => Some("endnote"),
        "Bookmark" => Some("label"),
        "CrossReference" => Some("ref"),
        "TextBox" => Some("fbox"),
        _ => None,
    };
    if let Some(command) = command {
        let _ = write!(out, "\\{command}{{");
        if matches!(field.kind.as_str(), "Bookmark" | "CrossReference") {
            out.push_str(&field.value);
        } else {
            super::escape(out, &field.value);
        }
        out.push('}');
    } else if field.kind == "IndexEntry" {
        let _ = write!(out, "\\label{{texsyncidx{index}}}");
    } else if field.kind == "PrintIndex" {
        let mut entries: Vec<_> = fields
            .iter()
            .enumerate()
            .filter(|(_, field)| field.kind == "IndexEntry")
            .collect();
        entries.sort_by_key(|(_, field)| field.value.to_lowercase());
        out.push_str("\\begin{theindex}\n");
        for (id, term) in entries {
            out.push_str(r"\item ");
            super::escape(out, &term.value);
            let _ = writeln!(out, ", \\pageref{{texsyncidx{id}}}");
        }
        out.push_str(r"\end{theindex}");
    } else if field.kind == "Plot" {
        if let Some(points) = plot_coordinates(&field.value) {
            out.push_str(r"\par\begin{tikzpicture}\begin{axis}[xlabel={$x$},ylabel={$y$}]\addplot coordinates {");
            for (x, y) in points {
                let _ = write!(out, " ({x},{y})");
            }
            out.push_str(r"};\end{axis}\end{tikzpicture}\par");
        }
    } else {
        out.push_str(match field.kind.as_str() {
            "Contents" => r"\tableofcontents{}",
            "ListOfFigures" => r"\listoffigures{}",
            _ => "",
        });
    }
    out.push('}');
}

pub(super) fn read_marker(input: &str) -> Option<(Option<&str>, &str)> {
    let (prefix, inline) = if input.starts_with("texsyncinline{") {
        ("texsyncinline", true)
    } else if input.starts_with("texsyncstyle{") {
        ("texsyncstyle", true)
    } else if input.starts_with("texsyncfield{") {
        ("texsyncfield", false)
    } else {
        return None;
    };
    let first = super::syntax::group(input, prefix.len(), b'{', b'}')?;
    let rest = first.end + 1;
    if inline {
        let body = super::syntax::group(input, rest, b'{', b'}')?;
        let after = &input[body.end + 1..];
        let body = &input[body];
        let body = if prefix == "texsyncstyle" {
            body.strip_suffix(r"\par").unwrap_or(body)
        } else {
            body
        };
        Some((Some(body), after))
    } else {
        Some((None, &input[rest..]))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn formatting_and_fields_survive_a_latex_text_edit() {
        let mut doc = Document::default();
        doc.set_text("Café\nTexto");
        doc.format_word(0..5, "Heading", "1", false).unwrap();
        doc.format_word(2..5, "Bold", "", false).unwrap();
        doc.insert_word_field(11, "Plot", "0,0; 1,3; 2,5").unwrap();
        doc.insert_word_field(11, "Footnote", "20%").unwrap();
        doc.insert_word_field(5, "IndexEntry", "café").unwrap();
        doc.insert_word_field(11, "PrintIndex", "").unwrap();
        let source = crate::latex_source(&doc);
        assert!(source.contains(r"\begin{theindex}"));
        assert!(source.contains(r"\item café, \pageref{texsyncidx"));
        assert_eq!(source.matches(r"\texsyncinline{\section}").count(), 1);
        assert!(source.contains(r"\footnote{20\%}"));
        assert!(source.contains(r"\addplot coordinates { (0,0) (1,3) (2,5)};"));
        crate::apply_latex(&mut doc, &source.replace("Texto", "Párrafo")).unwrap();
        assert_eq!(doc.text(), "Café\nPárrafo");
        assert_eq!(doc.word_fields().len(), 4);
    }
}
