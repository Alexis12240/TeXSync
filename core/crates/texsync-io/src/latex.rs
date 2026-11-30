use std::fmt::Write as _;
use std::io::{self, Cursor, Write};
use std::path::Path;

use texsync_ir::{
    AcademicBlock, Document, FigureAlignment, Formula, ImageFormat, MathAtom, PAGE_BREAK,
    SUBSCRIPTS, SUPERSCRIPTS,
};
use zip::{ZipWriter, write::SimpleFileOptions};

use crate::{office, storage};

mod advisor;
mod citation_project;
pub use citation_project::CitationProject;
mod citations;
mod compile;
pub use citations::{
    citation_preview, citation_usages, insert_citation_reference, insert_external_citation,
    parse_bibtex, rewrite_citation_source,
};
mod word;
mod word_authoring;
pub use word::apply_theme_to_source;
mod completion;
mod formatter;
mod symbols;
pub mod synctex;
mod syntax;
pub use advisor::{LatexAdvice, LatexFix, LatexSeverity};
pub use completion::{Completion, CompletionKind, complete_latex};
pub use formatter::format_latex_span;

pub fn analyze_latex(
    source: &str,
    root: Option<&Path>,
    file: Option<&Path>,
    engine: texsync_ir::latex::TypesettingEngine,
    missing: Option<&str>,
    compiler_error: Option<(usize, &str)>,
) -> (texsync_ir::latex::ProjectSymbolTable, Vec<LatexAdvice>) {
    let project = symbols::project(source, root, file, engine);
    let notices = advisor::advise(source, &project.symbols, missing, compiler_error);
    (project.symbols, notices)
}

pub(super) use compile::copy_source_resources;
pub use compile::{CompileOptions, compile_latex};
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
const FIGURE_START: &str = "\n\n\\begin{figure}[";
const FIGURE_IMAGE: &str = "\\includegraphics[width=";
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
    if let SourceTarget::Figure(asset) = target {
        let mut span = None;
        let source = source_with_blocks(
            document,
            |index, range| {
                if index == asset {
                    span = Some(range);
                }
            },
            None,
            &mut |_, _| {},
        );
        let span = span?;
        let markup = &source[span.clone()];
        let start = span.start + markup.len() - markup.trim_start().len();
        let end = span.start + markup.trim_end().len();
        return Some(source[..start].encode_utf16().count()..source[..end].encode_utf16().count());
    }
    if let SourceTarget::Text(range) = target {
        let (mut start, mut end) = (None, None);
        let source =
            source_with_blocks(document, |_, _| {}, Some(&range), &mut |is_end, offset| {
                if is_end {
                    end = Some(offset);
                } else {
                    start = Some(offset);
                }
            });
        let start = start?;
        let end = if range.is_empty() { start } else { end? };
        return (start <= end)
            .then(|| source[..start].encode_utf16().count()..source[..end].encode_utf16().count());
    }
    let SourceTarget::Cell { asset, row, column } = target else {
        return None;
    };
    let AcademicBlock::Table(rows) = &document.academic().get(asset)?.block else {
        return None;
    };
    let mut block = None;
    let source = source_with_blocks(
        document,
        |index, range| {
            if index == asset {
                block = Some(range);
            }
        },
        None,
        &mut |_, _| {},
    );
    let mut preceding = block?.start + table_header(rows).len();
    let spans = document.word_cell_spans(asset);
    for (r, values) in rows.iter().enumerate() {
        let mut c = 0;
        while c < values.len() {
            if c > 0 {
                preceding += " & ".len();
            }
            let mut rendered = String::new();
            let width = write_table_cells(&mut rendered, values, r, c, &spans);
            if r == row && (c..c + width).contains(&column) {
                let local = if width > 1 {
                    rendered.find("{l}{")? + 4..rendered.len() - 1
                } else {
                    0..rendered.len()
                };
                let start = preceding + local.start;
                let end = preceding + local.end;
                return Some(
                    source[..start].encode_utf16().count()..source[..end].encode_utf16().count(),
                );
            }
            preceding += rendered.len();
            c += width;
        }
        preceding += TABLE_ROW_END.len();
    }
    None
}

pub fn latex_source(document: &Document) -> String {
    source_with_blocks(document, |_, _| {}, None, &mut |_, _| {})
}

pub fn latex_node_ranges(
    document: &Document,
    source: &str,
) -> Vec<(std::ops::Range<usize>, String)> {
    let mut blocks = Vec::new();
    let projected = source_with_blocks(
        document,
        |index, range| {
            blocks.push((range, document.academic()[index].node_id()));
        },
        None,
        &mut |_, _| {},
    );
    if projected == source {
        blocks
    } else {
        Vec::new()
    }
}

fn source_with_blocks(
    document: &Document,
    mut visit: impl FnMut(usize, std::ops::Range<usize>),
    selection: Option<&std::ops::Range<usize>>,
    map: &mut impl FnMut(bool, usize),
) -> String {
    let mut tex = word::preamble(document);
    let authoring = word_authoring::Authoring::new(document);
    let mut offset = 0;
    let order = block_order(document);
    let mut emitted = std::collections::BTreeSet::new();
    for &index in &order {
        if !emitted.insert(index) {
            continue;
        }
        let item = &document.academic()[index];
        authoring.write(
            &mut tex,
            document.text(),
            offset..item.position,
            false,
            selection,
            map,
        );
        offset = item.position;
        let group = item
            .visual
            .as_ref()
            .and_then(|visual| visual.group.as_ref());
        if let Some(group) = group {
            let members: Vec<_> = order
                .iter()
                .copied()
                .filter(|&member| {
                    member == index
                        || (document.academic()[member]
                            .visual
                            .as_ref()
                            .and_then(|visual| visual.group.as_ref())
                            == Some(group)
                            && emitted.insert(member))
                })
                .collect();
            word::write_group(document, &members, &mut tex, group.style, &mut visit);
        } else {
            let start = tex.len();
            tex.push_str(&block_source(document, index));
            visit(index, start..tex.len());
        }
    }
    authoring.write(
        &mut tex,
        document.text(),
        offset..document.text().len(),
        true,
        selection,
        map,
    );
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
            format,
        } => {
            let name = figure_name(index, bytes, format.as_ref());
            if let Some(visual) = &item.visual {
                word::write_figure(
                    &mut tex,
                    &name,
                    caption,
                    align.unwrap_or(*alignment),
                    visual,
                    format.as_ref(),
                );
                return tex;
            }
            write_figure(
                &mut tex,
                &name,
                caption,
                align.unwrap_or(*alignment),
                format.as_ref(),
            );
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
            let spans = document.word_cell_spans(index);
            for (row_index, row) in rows.iter().enumerate() {
                let mut column = 0;
                while column < row.len() {
                    if column > 0 {
                        tex.push_str(" & ");
                    }
                    column += write_table_cells(&mut tex, row, row_index, column, &spans);
                }
                tex.push_str(TABLE_ROW_END);
            }
            tex.push_str("\\end{tabular}\n\n");
        }
        AcademicBlock::Citation { .. } => {
            if document.text()[..item.position].ends_with(|c: char| !c.is_whitespace()) {
                tex.push('~');
            }
            let key = item
                .citation_key
                .clone()
                .unwrap_or_else(|| format!("ref-{}", index + 1));
            let _ = write!(tex, "\\cite{{{key}}}");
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

fn write_table_cells(
    out: &mut String,
    values: &[String],
    row: usize,
    column: usize,
    spans: &[texsync_ir::CellSpan],
) -> usize {
    if let Some(span) = spans
        .iter()
        .find(|span| span.row == row && span.column == column)
    {
        let _ = write!(out, "\\multicolumn{{{}}}{{l}}{{", span.columns);
        let joined = values[column..column + span.columns]
            .iter()
            .filter(|value| !value.is_empty())
            .map(String::as_str)
            .collect::<Vec<_>>()
            .join(" ");
        write_cell(out, &joined);
        out.push('}');
        span.columns
    } else {
        write_cell(out, &values[column]);
        1
    }
}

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
        AcademicBlock::Figure {
            caption,
            alignment,
            format: Some(format),
            ..
        } => {
            let name = format!(".texsync/staging/assets/{}", format.filename);
            write_figure(&mut updated, &name, caption, *alignment, Some(format));
            updated.push_str(&source[point..]);
            if !source[..begin].contains("{graphicx}") {
                updated.insert_str(
                    begin - r"\begin{document}".len(),
                    "\\usepackage{graphicx}\n",
                );
            }
        }
        AcademicBlock::Figure { format: None, .. } | AcademicBlock::Table(_) => {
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
    let mut used = std::collections::BTreeSet::new();
    for &index in order {
        let item = &document.academic()[index];
        let reference = if let Some(key) = &item.citation_key {
            if !used.insert(key) {
                continue;
            }
            document.bibliography_entry(key).map(|entry| {
                let mut tex = format!("\\bibitem{{{key}}} ");
                let (_, preview) = citation_preview(&entry, document.citation_style(), used.len());
                escape(&mut tex, &preview);
                tex.push('\n');
                tex
            })
        } else {
            bibliography_item(document, index, &format!("ref-{}", index + 1))
        };
        if let Some(reference) = reference {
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
    let bibliography = document.bibliography();
    if !bibliography.is_empty() {
        let bibtex = bibliography
            .iter()
            .map(|entry| citation_preview(entry, texsync_ir::CitationStyle::Bibtex, 1).1)
            .collect::<Vec<_>>()
            .join("\n\n");
        office::write_part(&mut archive, "referencias.bib", &bibtex)?;
    }
    let mut written = std::collections::BTreeMap::<String, &[u8]>::new();
    for (index, item) in document.academic().iter().enumerate() {
        if let AcademicBlock::Figure { bytes, format, .. } = &item.block {
            let path = figure_name(index, bytes, format.as_ref());
            if let Some(previous) = written.insert(path.clone(), bytes) {
                if previous != bytes {
                    return Err(storage::invalid(
                        "Dos figuras tienen el mismo nombre de staging.",
                    ));
                }
                continue;
            }
            archive
                .start_file(path, SimpleFileOptions::default())
                .map_err(office::zip_error)?;
            archive.write_all(bytes)?;
        }
    }
    archive.finish().map_err(office::zip_error)
}

fn write_figure(
    tex: &mut String,
    name: &str,
    caption: &str,
    align: FigureAlignment,
    format: Option<&texsync_ir::FigureFormat>,
) {
    tex.push_str(FIGURE_START);
    if let Some(format) = format {
        if format.relax_layout_limits {
            tex.push('!');
        }
        for placement in &format.placement {
            tex.push(match placement {
                texsync_ir::FigurePlacement::Here => 'h',
                texsync_ir::FigurePlacement::Top => 't',
                texsync_ir::FigurePlacement::Bottom => 'b',
                texsync_ir::FigurePlacement::FloatPage => 'p',
            });
        }
    } else {
        tex.push_str("htbp");
    }
    let width = format.map_or_else(
        || r".85\linewidth".to_owned(),
        |f| format!(r"{:.2}\textwidth", f64::from(f.width_percent) / 100.0),
    );
    let _ = write!(
        tex,
        "]\n{}\n{FIGURE_IMAGE}{width}]{{{name}}}\n",
        figure_alignment(align)
    );
    if !caption.is_empty() || format.is_none() {
        tex.push_str(r"\caption{");
        escape(tex, caption);
        tex.push_str("}\n");
    }
    tex.push_str("\\end{figure}\n\n");
}

pub fn figure_name(
    index: usize,
    bytes: &[u8],
    format: Option<&texsync_ir::FigureFormat>,
) -> String {
    let ext = match AcademicBlock::image_format(bytes).expect("IR validates figure formats") {
        ImageFormat::Png => "png",
        ImageFormat::Jpeg => "jpg",
    };
    if let Some(format) = format {
        let (stem, original_ext) = format
            .filename
            .rsplit_once('.')
            .unwrap_or((&format.filename, ""));
        let name = if original_ext.eq_ignore_ascii_case(ext)
            || ext == "jpg" && original_ext.eq_ignore_ascii_case("jpeg")
        {
            format.filename.clone()
        } else {
            format!("{stem}.{ext}")
        };
        if format.preserve_filename {
            format!("figuras/{name}")
        } else {
            format!("figuras/{}-{name}", index + 1)
        }
    } else {
        format!("figuras/figura-{}.{ext}", index + 1)
    }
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
