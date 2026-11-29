use std::fmt::Write as _;
use std::io::{self, Cursor, Write};
use std::path::Path;

use texsync_ir::{
    AcademicBlock, Document, FigureAlignment, Formula, ImageFormat, MathAtom, PAGE_BREAK,
    SUBSCRIPTS, SUPERSCRIPTS,
};
use zip::{ZipWriter, write::SimpleFileOptions};

use crate::{office, storage};

mod compile;
pub use compile::compile_latex;
pub(super) use compile::copy_source_graphics;
mod edit;
pub use edit::apply_latex;

const PREAMBLE: &str = concat!(
    "\\documentclass[a4paper,11pt]{article}\n",
    "\\usepackage[T1]{fontenc}\n",
    "\\usepackage{amsmath,graphicx}\n",
    "\\usepackage[margin=2.5cm]{geometry}\n",
    "\\begin{document}\n",
    "\\renewcommand{\\figurename}{Figura}\n"
);
const FIGURE_START: &str = "\n\n\\begin{figure}[htbp]\n";
const FIGURE_IMAGE: &str = "\\includegraphics[width=.85\\linewidth]{";
const EQUATION_START: &str = "\n\n\\begin{equation}\n";
const EQUATION_END: &str = "\n\\end{equation}\n\n";

pub enum SourceTarget {
    Text(std::ops::Range<usize>),
    Cell {
        asset: usize,
        row: usize,
        column: usize,
    },
    Figure(usize),
}

pub fn source_range(document: &Document, target: SourceTarget) -> Option<std::ops::Range<usize>> {
    let mut prefix = String::from(PREAMBLE);
    let mut offset = 0;
    let mut start = None;
    let mut end = None;
    let order = block_order(document);
    for index in order.into_iter().map(Some).chain(std::iter::once(None)) {
        let limit = index.map_or(document.text().len(), |index| {
            document.academic()[index].position
        });
        let part = &document.text()[offset..limit];
        if let SourceTarget::Text(range) = &target {
            let position = |value: usize| {
                let part = part.get(..value.checked_sub(offset)?)?;
                let mut escaped = String::new();
                escape(&mut escaped, part);
                Some(prefix.encode_utf16().count() + escaped.encode_utf16().count())
            };
            if offset < limit || index.is_none() {
                if range.start < limit || index.is_none() {
                    start = start.or_else(|| position(range.start));
                }
                end = end.or_else(|| position(range.end));
            }
        }
        escape(&mut prefix, part);
        offset = limit;
        let Some(index) = index else {
            break;
        };
        match target {
            SourceTarget::Figure(asset) if index == asset => {
                let begin = prefix.encode_utf16().count();
                let markup = block_source(document, index);
                let skip = markup.len() - markup.trim_start().len();
                return Some(begin + skip..begin + markup.trim_end().encode_utf16().count());
            }
            SourceTarget::Cell { asset, row, column } if index == asset => {
                let AcademicBlock::Table(rows) = &document.academic()[index].block else {
                    return None;
                };
                prefix.push_str(&table_header(rows));
                for (r, values) in rows.iter().enumerate() {
                    for (c, value) in values.iter().enumerate() {
                        if c > 0 {
                            prefix.push_str(" & ");
                        }
                        let begin = prefix.encode_utf16().count();
                        write_cell(&mut prefix, value);
                        if (r, c) == (row, column) {
                            return Some(begin..prefix.encode_utf16().count());
                        }
                    }
                    prefix.push_str(TABLE_ROW_END);
                }
                return None;
            }
            _ => {}
        }
        prefix.push_str(&block_source(document, index));
    }
    let (start, end) = (start?, end?);
    (start <= end).then_some(start..end)
}

pub fn latex_source(document: &Document) -> String {
    let mut tex = String::from(PREAMBLE);
    let mut offset = 0;
    let order = block_order(document);
    for &index in &order {
        let item = &document.academic()[index];
        escape(&mut tex, &document.text()[offset..item.position]);
        offset = item.position;
        tex.push_str(&block_source(document, index));
    }
    escape(&mut tex, &document.text()[offset..]);
    tex.push_str(&source_tail(document, &order));
    tex
}

fn block_order(document: &Document) -> Vec<usize> {
    let mut indices: Vec<_> = (0..document.academic().len()).collect();
    indices.sort_by_key(|&index| document.academic()[index].position);
    indices
}

fn block_source(document: &Document, index: usize) -> String {
    block_source_with_alignment(document, index, None)
}

fn block_source_with_alignment(
    document: &Document,
    index: usize,
    align: Option<FigureAlignment>,
) -> String {
    let item = &document.academic()[index];
    let mut tex = String::new();
    match &item.block {
        AcademicBlock::Figure {
            caption,
            bytes,
            alignment,
        } => {
            let name = figure_name(index, bytes);
            tex.push_str(FIGURE_START);
            tex.push_str(figure_alignment(align.unwrap_or(*alignment)));
            tex.push('\n');
            tex.push_str(FIGURE_IMAGE);
            write!(tex, "{name}}}\n\\caption{{").expect("writing to a string cannot fail");
            escape(&mut tex, caption);
            tex.push_str("}\n\\end{figure}\n\n");
        }
        AcademicBlock::Equation(formula) => {
            tex.push_str(EQUATION_START);
            match formula {
                Formula::Expression(expression) => write_math(&mut tex, expression),
                Formula::Composition(atoms) => write_atoms(&mut tex, atoms),
                Formula::Fraction {
                    numerator,
                    denominator,
                } => {
                    tex.push_str("\\frac{");
                    write_math(&mut tex, numerator);
                    tex.push_str("}{");
                    write_math(&mut tex, denominator);
                    tex.push('}');
                }
                Formula::SquareRoot(radicand) => {
                    tex.push_str("\\sqrt{");
                    write_math(&mut tex, radicand);
                    tex.push('}');
                }
            }
            tex.push_str(EQUATION_END);
        }
        AcademicBlock::Table(rows) => {
            tex.push_str(&table_header(rows));
            for row in rows {
                for (index, cell) in row.iter().enumerate() {
                    if index > 0 {
                        tex.push_str(" & ");
                    }
                    write_cell(&mut tex, cell);
                }
                tex.push_str(TABLE_ROW_END);
            }
            tex.push_str("\\end{tabular}\n\n");
        }
        AcademicBlock::Citation { .. } => {
            if document.text()[..item.position].ends_with(|c: char| !c.is_whitespace()) {
                tex.push('~');
            }
            write!(tex, "\\cite{{ref-{}}}", index + 1).expect("writing to a string cannot fail");
        }
    }
    tex
}

fn figure_alignment(alignment: FigureAlignment) -> &'static str {
    match alignment {
        FigureAlignment::Left => r"\raggedright",
        FigureAlignment::Center => r"\centering",
        FigureAlignment::Right => r"\raggedleft",
    }
}

const TABLE_ROW_END: &str = " \\\\\n";

fn table_header(rows: &[Vec<String>]) -> String {
    format!("\n\n\\begin{{tabular}}{{{}}}\n", "l".repeat(rows[0].len()))
}

fn write_cell(tex: &mut String, cell: &str) {
    if !cell.contains('\n') {
        escape(tex, cell);
        return;
    }
    tex.push_str("\\shortstack[l]{");
    for (index, line) in cell.split('\n').enumerate() {
        if index > 0 {
            tex.push_str(r"\\");
        }
        escape(tex, line);
    }
    tex.push('}');
}

pub fn replace_source_line(
    source: &str,
    line: usize,
    replacement: &str,
) -> Result<String, &'static str> {
    let index = line
        .checked_sub(1)
        .ok_or("Selecciona una línea del documento.")?;
    let (offset, original) = source
        .split_inclusive('\n')
        .scan(0, |offset, line| {
            let start = *offset;
            *offset += line.len();
            Some((start, line.trim_end_matches('\n')))
        })
        .nth(index)
        .ok_or("Selecciona una línea del documento.")?;
    let begin = source
        .find(r"\begin{document}")
        .ok_or("Falta el inicio del documento.")?;
    let end = source
        .rfind(r"\end{document}")
        .ok_or("Falta el cierre del documento.")?;
    let prose = original.trim();
    if offset <= begin
        || offset >= end
        || prose.is_empty()
        || !prose.chars().any(char::is_alphabetic)
        || prose.contains(['\\', '{', '}', '$', '#', '%', '&', '_', '^', '~'])
        || replacement.len() > 4096
        || replacement.chars().any(char::is_control)
        || replacement.trim().is_empty()
    {
        return Err("Esta línea incluye formato LaTeX. Edítala en el código.");
    }
    let prefix = &source[begin..offset];
    if [
        (r"\[", r"\]"),
        (r"\begin{equation", r"\end{equation"),
        (r"\begin{align", r"\end{align"),
        (r"\begin{gather", r"\end{gather"),
        (r"\begin{tabular", r"\end{tabular"),
        (r"\begin{verbatim", r"\end{verbatim"),
        (r"\begin{tikz", r"\end{tikz"),
    ]
    .into_iter()
    .any(|(open, close)| {
        prefix
            .rfind(open)
            .is_some_and(|start| prefix.rfind(close).is_none_or(|finish| finish < start))
    }) {
        return Err("Esta línea pertenece a una construcción de LaTeX. Edítala en el código.");
    }
    let indent = original.len() - original.trim_start().len();
    let mut updated = String::with_capacity(source.len() + replacement.len());
    updated.push_str(&source[..offset + indent]);
    escape(&mut updated, replacement.trim());
    updated.push_str(&source[offset + original.trim_end().len()..]);
    Ok(updated)
}

pub fn insert_source_block(
    source: &str,
    offset: usize,
    item: &Document,
) -> Result<String, &'static str> {
    let begin = source
        .find(r"\begin{document}")
        .ok_or("Falta el inicio del documento.")?
        + r"\begin{document}".len();
    let end = source
        .rfind(r"\end{document}")
        .filter(|&end| end >= begin)
        .ok_or("Falta el cierre del documento.")?;
    let bibliography = source[begin..end]
        .find(r"\begin{thebibliography}")
        .map(|at| at + begin);
    let last_text = bibliography.unwrap_or(end);
    let point = if (begin..=last_text).contains(&offset) && source.is_char_boundary(offset) {
        offset
    } else {
        last_text
    };
    let mut updated = String::with_capacity(source.len() + 512);
    updated.push_str(&source[..point]);
    match &item
        .academic()
        .first()
        .ok_or("Faltan los datos para insertar.")?
        .block
    {
        AcademicBlock::Equation(_) => {
            updated.push_str(&block_source(item, 0));
            updated.push_str(&source[point..]);
        }
        AcademicBlock::Citation { .. } => {
            let key = (1..)
                .map(|number| format!("texsync-ref-{number}"))
                .find(|key| !source.contains(&format!("{{{key}}}")))
                .expect("the finite source cannot contain all keys");
            let reference =
                bibliography_item(item, 0, &key).ok_or("Faltan los datos de la referencia.")?;
            let _ = write!(updated, r"~\cite{{{key}}}");
            if let Some(bibliography) = bibliography {
                let close = source[bibliography..end]
                    .find(r"\end{thebibliography}")
                    .map(|offset| bibliography + offset)
                    .ok_or("Falta el cierre de la bibliografía.")?;
                updated.push_str(&source[point..close]);
                updated.push('\n');
                updated.push_str(&reference);
                updated.push_str(&source[close..]);
            } else {
                updated.push_str(&source[point..end]);
                updated.push_str("\n\n\\begin{thebibliography}{999}\n");
                updated.push_str(&reference);
                updated.push_str("\\end{thebibliography}\n");
                updated.push_str(&source[end..]);
            }
        }
        AcademicBlock::Figure { .. } | AcademicBlock::Table(_) => {
            return Err("Este elemento se edita directamente en la fuente LaTeX.");
        }
    }
    Ok(updated)
}

const BIBLIOGRAPHY_START: &str =
    "\n\n\\renewcommand{\\refname}{Referencias}\n\\begin{thebibliography}{999}\n";

fn bibliography_item(document: &Document, index: usize, key: &str) -> Option<String> {
    let AcademicBlock::Citation {
        author,
        title,
        year,
        publication,
        identifier,
    } = &document.academic()[index].block
    else {
        return None;
    };
    let mut tex = String::new();
    write!(tex, "\\bibitem{{{key}}} ").expect("writing to a string cannot fail");
    escape(&mut tex, author);
    if !author.ends_with('.') {
        tex.push('.');
    }
    tex.push_str(" \\textit{");
    escape(&mut tex, title);
    write!(tex, "}} ({year}).").expect("writing to a string cannot fail");
    for detail in [publication, identifier]
        .into_iter()
        .filter(|detail| !detail.is_empty())
    {
        tex.push(' ');
        escape(&mut tex, detail);
        tex.push('.');
    }
    tex.push('\n');
    Some(tex)
}

fn source_tail(document: &Document, order: &[usize]) -> String {
    let mut tex = String::new();
    for &index in order {
        if let Some(reference) = bibliography_item(document, index, &format!("ref-{}", index + 1)) {
            if tex.is_empty() {
                tex.push_str(BIBLIOGRAPHY_START);
            }
            tex.push_str(&reference);
        }
    }
    if !tex.is_empty() {
        tex.push_str("\\end{thebibliography}\n");
    }
    tex.push_str("\n\\end{document}\n");
    tex
}

pub fn export_latex(document: &Document) -> io::Result<Vec<u8>> {
    Ok(write_project(document, Cursor::new(Vec::new()))?.into_inner())
}

pub fn save_latex(document: &Document, path: &Path) -> io::Result<()> {
    if !path.is_absolute()
        || !path
            .extension()
            .and_then(|ext| ext.to_str())
            .is_some_and(|ext| ext.eq_ignore_ascii_case("zip"))
    {
        return Err(storage::invalid("expected an absolute .zip file path"));
    }
    storage::save_atomic(path, |file| write_project(document, file).map(|_| ()))
}

fn write_project<W: Write + io::Seek>(document: &Document, output: W) -> io::Result<W> {
    let mut archive = ZipWriter::new(output);
    office::write_part(&mut archive, "documento.tex", &latex_source(document))?;
    for (index, item) in document.academic().iter().enumerate() {
        if let AcademicBlock::Figure { bytes, .. } = &item.block {
            archive
                .start_file(figure_name(index, bytes), SimpleFileOptions::default())
                .map_err(office::zip_error)?;
            archive.write_all(bytes)?;
        }
    }
    archive.finish().map_err(office::zip_error)
}

pub fn figure_name(index: usize, bytes: &[u8]) -> String {
    let ext = match AcademicBlock::image_format(bytes).expect("IR validates figure formats") {
        ImageFormat::Png => "png",
        ImageFormat::Jpeg => "jpg",
    };
    format!("figuras/figura-{}.{ext}", index + 1)
}

fn escape(tex: &mut String, text: &str) {
    for c in text.chars() {
        match c {
            '\\' => tex.push_str("\\textbackslash{}"),
            '{' | '}' | '$' | '&' | '#' | '_' | '%' => {
                tex.push('\\');
                tex.push(c);
            }
            PAGE_BREAK => tex.push_str(r"\newpage{}"),
            '~' => tex.push_str("\\textasciitilde{}"),
            '^' => tex.push_str("\\textasciicircum{}"),
            c => tex.push(c),
        }
    }
}

fn write_atoms(tex: &mut String, atoms: &[MathAtom]) {
    for atom in atoms {
        match atom {
            MathAtom::Symbol(' ') => tex.push_str(r"\,"),
            MathAtom::Symbol(c) => write_math(tex, &c.to_string()),
            MathAtom::Group(atoms) => {
                tex.push('{');
                write_atoms(tex, atoms);
                tex.push('}');
            }
            MathAtom::Fraction(top, bottom) => {
                tex.push_str(r"\frac{");
                write_atoms(tex, top);
                tex.push_str("}{");
                write_atoms(tex, bottom);
                tex.push('}');
            }
            MathAtom::Root(items) => {
                tex.push_str(r"\sqrt{");
                write_atoms(tex, items);
                tex.push('}');
            }
            MathAtom::Script { base, lower, upper } => {
                write_atoms(tex, std::slice::from_ref(base.as_ref()));
                for (mark, items) in [('_', lower), ('^', upper)] {
                    if let Some(items) = items {
                        tex.push(mark);
                        tex.push('{');
                        write_atoms(tex, items);
                        tex.push('}');
                    }
                }
            }
        }
    }
}

fn write_math(tex: &mut String, expression: &str) {
    let mut chars = expression.chars().peekable();
    let mut scripts = [false; 2];
    let mut has_base = false;
    while let Some(c) = chars.next() {
        let script = if SUPERSCRIPTS.contains(c) {
            Some((0, '^', SUPERSCRIPTS))
        } else if SUBSCRIPTS.contains(c) {
            Some((1, '_', SUBSCRIPTS))
        } else {
            None
        };
        if let Some((index, marker, digits)) = script {
            if !has_base || scripts[index] {
                tex.push_str("{}");
                scripts = [false; 2];
            }
            has_base = true;
            scripts[index] = true;
            tex.push(marker);
            tex.push('{');
            tex.push(script_digit(digits, c));
            while chars.peek().is_some_and(|next| digits.contains(*next)) {
                tex.push(script_digit(
                    digits,
                    chars.next().expect("checked with peek"),
                ));
            }
            tex.push('}');
        } else if c != ' ' {
            scripts = [false; 2];
            has_base = true;
            if let Some(command) = math_command(c) {
                tex.push('\\');
                tex.push_str(command);
                tex.push(' ');
            } else {
                tex.push(if c == '−' { '-' } else { c });
            }
        }
    }
}

fn script_digit(digits: &str, c: char) -> char {
    let index = digits
        .chars()
        .position(|digit| digit == c)
        .expect("known script digit");
    char::from(b'0' + index as u8)
}

const MATH_COMMANDS: &[(char, &str)] = &[
    ('α', "alpha"),
    ('β', "beta"),
    ('γ', "gamma"),
    ('δ', "delta"),
    ('ε', "epsilon"),
    ('θ', "theta"),
    ('λ', "lambda"),
    ('μ', "mu"),
    ('π', "pi"),
    ('σ', "sigma"),
    ('φ', "phi"),
    ('ω', "omega"),
    ('Δ', "Delta"),
    ('Σ', "Sigma"),
    ('Ω', "Omega"),
    ('∑', "sum"),
    ('∫', "int"),
    ('∞', "infty"),
    ('×', "times"),
    ('·', "cdot"),
    ('÷', "div"),
    ('≤', "leq"),
    ('≥', "geq"),
    ('≠', "neq"),
    ('±', "pm"),
    ('→', "to"),
    ('∂', "partial"),
    ('≃', "simeq"),
];

fn math_command(c: char) -> Option<&'static str> {
    MATH_COMMANDS
        .iter()
        .find(|(symbol, _)| *symbol == c)
        .map(|(_, command)| *command)
}
