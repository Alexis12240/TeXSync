use std::fmt::Write as _;
use std::io::{self, Cursor, Write};
use std::path::Path;

use texsync_ir::{
    AcademicBlock, Document, Formula, ImageFormat, MathAtom, PAGE_BREAK, SUBSCRIPTS, SUPERSCRIPTS,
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
const FIGURE_START: &str = "\n\n\\begin{figure}[htbp]\n\\centering\n";
const FIGURE_IMAGE: &str = "\\includegraphics[width=.85\\linewidth]{";
const EQUATION_START: &str = "\n\n\\begin{equation}\n";
const EQUATION_END: &str = "\n\\end{equation}\n\n";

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
    let item = &document.academic()[index];
    let mut tex = String::new();
    match &item.block {
        AcademicBlock::Figure { caption, bytes } => {
            let name = figure_name(index, bytes);
            tex.push_str(FIGURE_START);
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
            let spec = "l".repeat(rows[0].len());
            writeln!(tex, "\n\n\\begin{{tabular}}{{{spec}}}")
                .expect("writing to a string cannot fail");
            for row in rows {
                for (index, cell) in row.iter().enumerate() {
                    if index > 0 {
                        tex.push_str(" & ");
                    }
                    if cell.contains('\n') {
                        tex.push_str("\\shortstack[l]{");
                        for (index, line) in cell.split('\n').enumerate() {
                            if index > 0 {
                                tex.push_str(r"\\");
                            }
                            escape(&mut tex, line);
                        }
                        tex.push('}');
                    } else {
                        escape(&mut tex, cell);
                    }
                }
                tex.push_str(" \\\\\n");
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

fn source_tail(document: &Document, order: &[usize]) -> String {
    let mut tex = String::new();
    for &index in order {
        if let AcademicBlock::Citation {
            author,
            title,
            year,
            publication,
            identifier,
        } = &document.academic()[index].block
        {
            if tex.is_empty() {
                tex.push_str(
                    "\n\n\\renewcommand{\\refname}{Referencias}\n\\begin{thebibliography}{999}\n",
                );
            }
            write!(tex, "\\bibitem{{ref-{}}} ", index + 1)
                .expect("writing to a string cannot fail");
            escape(&mut tex, author);
            tex.push_str(". \\textit{");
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
