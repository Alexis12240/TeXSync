use std::collections::HashMap;

use texsync_ir::{AcademicBlock, Document, Formula, SUBSCRIPTS, SUPERSCRIPTS};

use super::{
    EQUATION_END, EQUATION_START, FIGURE_IMAGE, FIGURE_START, MATH_COMMANDS, PREAMBLE, block_order,
    block_source, figure_name, source_tail,
};

const MAX_SOURCE_BYTES: usize = 8 * 1024 * 1024;
const TEXT_SYNTAX: &str = "Usa los escapes LaTeX del editor para caracteres especiales. Los comandos adicionales aún no son compatibles.";
const FIGURE_SYNTAX: &str = "Mueve cada bloque de figura completo y conserva su ruta y su pie.";
const MATH_SYNTAX: &str = "Revisa la ecuación. Se admiten expresiones simples, símbolos disponibles, superíndices y subíndices numéricos, fracciones y raíces cuadradas.";

pub fn apply_latex(document: &mut Document, source: &str) -> Result<(), &'static str> {
    if source.len() > MAX_SOURCE_BYTES {
        return Err("El código supera el tamaño máximo de edición.");
    }
    let source = source.replace("\r\n", "\n").replace('\r', "\n");
    let order = block_order(document);
    let tail = source_tail(document, &order);
    let body = source
        .trim_end_matches('\n')
        .strip_prefix(PREAMBLE)
        .ok_or("Conserva el preámbulo generado. Edita a partir de la primera línea del cuerpo.")?
        .strip_suffix(tail.trim_end_matches('\n'))
        .ok_or("Conserva el cierre del documento y la bibliografía generada.")?;

    let mut text = String::new();
    let mut equations = Vec::new();
    let mut entries = vec![(0, None); order.len()];
    let mut remaining = body;
    let figure_paths: HashMap<_, _> = order
        .iter()
        .filter_map(|&index| {
            if let AcademicBlock::Figure { bytes, .. } = &document.academic()[index].block {
                Some((figure_name(index, bytes), index))
            } else {
                None
            }
        })
        .collect();
    let mut seen_figures = 0;
    let mut non_figures = order
        .into_iter()
        .filter(|&index| {
            !matches!(
                document.academic()[index].block,
                AcademicBlock::Figure { .. }
            )
        })
        .peekable();
    let mut placed_figures = vec![false; entries.len()];
    while !remaining.is_empty() {
        let next_figure = remaining.find(FIGURE_START);
        let next_block = non_figures.peek().and_then(|&index| {
            let item = &document.academic()[index];
            let expected = block_source(document, index);
            let marker = if matches!(item.block, AcademicBlock::Equation(_)) {
                EQUATION_START
            } else {
                expected.as_str()
            };
            remaining.find(marker)
        });
        if let Some(start) =
            next_figure.filter(|start| next_block.is_none_or(|other| *start < other))
        {
            read_body(&mut text, &remaining[..start], &mut equations)?;
            let markup = &remaining[start..];
            let path = markup
                .strip_prefix(FIGURE_START)
                .and_then(|rest| rest.strip_prefix(FIGURE_IMAGE))
                .and_then(|rest| rest.split_once('}'))
                .map(|(path, _)| path)
                .ok_or(FIGURE_SYNTAX)?;
            let index = *figure_paths.get(path).ok_or(FIGURE_SYNTAX)?;
            if placed_figures[index] {
                return Err(FIGURE_SYNTAX);
            }
            remaining = markup
                .strip_prefix(&block_source(document, index))
                .ok_or(FIGURE_SYNTAX)?;
            placed_figures[index] = true;
            seen_figures += 1;
            entries[index] = (text.len(), None);
            continue;
        }
        let Some(index) = non_figures.next() else {
            break;
        };
        let expected = block_source(document, index);
        if matches!(document.academic()[index].block, AcademicBlock::Equation(_)) {
            let (prose, next) = remaining
                .split_once(EQUATION_START)
                .ok_or("Conserva el bloque de ecuación y edita la expresión en su interior.")?;
            let (math, next) = next
                .split_once(EQUATION_END)
                .ok_or("Falta el cierre de una ecuación.")?;
            read_body(&mut text, prose, &mut equations)?;
            let original = &expected[EQUATION_START.len()..expected.len() - EQUATION_END.len()];
            let formula = (math != original).then(|| read_formula(math)).transpose()?;
            entries[index] = (text.len(), formula);
            remaining = next;
        } else {
            let (prose, next) = remaining.split_once(expected.as_str())
                .ok_or("Conserva el bloque de figura o cita. Usa Insertar en la vista visual para administrar esos elementos.")?;
            read_body(&mut text, prose, &mut equations)?;
            entries[index] = (text.len(), None);
            remaining = next;
        }
    }
    if seen_figures != figure_paths.len() || non_figures.next().is_some() {
        return Err("Conserva todos los bloques de figura, ecuación y cita.");
    }
    read_body(&mut text, remaining, &mut equations)?;
    document.apply_projection(text, entries, equations)
        .map_err(|_| "El contenido editado supera los límites del documento o contiene una expresión no compatible.")
}

fn read_body(
    text: &mut String,
    mut source: &str,
    equations: &mut Vec<(usize, Formula)>,
) -> Result<(), &'static str> {
    while let Some((start, open, close)) = [(r"\[", r"\]"), (EQUATION_START, EQUATION_END)]
        .into_iter()
        .filter_map(|(open, close)| {
            source
                .match_indices(open)
                .find(|(index, _)| !source[..*index].ends_with('\\'))
                .map(|(index, _)| (index, open, close))
        })
        .min_by_key(|(index, _, _)| *index)
    {
        read_text(text, &source[..start])?;
        let (formula, rest) = source[start + open.len()..]
            .split_once(close)
            .ok_or("Falta el cierre de una ecuación.")?;
        equations.push((text.len(), read_formula(formula)?));
        source = rest;
    }
    read_text(text, source)
}

fn read_text(text: &mut String, mut source: &str) -> Result<(), &'static str> {
    while let Some(c) = source.chars().next() {
        source = &source[c.len_utf8()..];
        if c == '\\' {
            if let Some((token, symbol)) = [
                ("textbackslash{}", '\\'),
                ("textasciitilde{}", '~'),
                ("textasciicircum{}", '^'),
            ]
            .into_iter()
            .find(|(token, _)| source.starts_with(token))
            {
                text.push(symbol);
                source = &source[token.len()..];
            } else if let Some(symbol) = source.chars().next().filter(|c| "{}$&#_%".contains(*c)) {
                text.push(symbol);
                source = &source[symbol.len_utf8()..];
            } else {
                return Err(TEXT_SYNTAX);
            }
        } else if "{}$&#_%~^".contains(c) || (c.is_control() && c != '\n' && c != '\t') {
            return Err(TEXT_SYNTAX);
        } else {
            text.push(c);
        }
    }
    Ok(())
}

fn read_formula(source: &str) -> Result<Formula, &'static str> {
    let source = source.trim();
    if let Some(rest) = source.strip_prefix("\\frac") {
        let (numerator, rest) = group(rest.trim_start())?;
        let (denominator, rest) = group(rest.trim_start())?;
        if rest.trim().is_empty() {
            return Ok(Formula::Fraction {
                numerator: read_math(numerator)?,
                denominator: read_math(denominator)?,
            });
        }
    } else if let Some(rest) = source.strip_prefix("\\sqrt") {
        let (radicand, rest) = group(rest.trim_start())?;
        if rest.trim().is_empty() {
            return Ok(Formula::SquareRoot(read_math(radicand)?));
        }
    } else {
        return Ok(Formula::Expression(read_math(source)?));
    }
    Err(MATH_SYNTAX)
}

fn group(source: &str) -> Result<(&str, &str), &'static str> {
    let source = source.strip_prefix('{').ok_or(MATH_SYNTAX)?;
    let mut depth = 0;
    for (index, c) in source.char_indices() {
        match c {
            '{' => depth += 1,
            '}' if depth == 0 => return Ok((&source[..index], &source[index + 1..])),
            '}' => depth -= 1,
            _ => {}
        }
    }
    Err(MATH_SYNTAX)
}

fn read_math(mut source: &str) -> Result<String, &'static str> {
    let mut math = String::new();
    while let Some(c) = source.chars().next() {
        source = &source[c.len_utf8()..];
        match c {
            '\\' => {
                let end = source.bytes().take_while(u8::is_ascii_alphabetic).count();
                let command = &source[..end];
                let (symbol, _) = MATH_COMMANDS
                    .iter()
                    .find(|(_, name)| *name == command)
                    .ok_or(MATH_SYNTAX)?;
                math.push(*symbol);
                source = &source[end..];
            }
            '^' | '_' => {
                let symbols = if c == '^' { SUPERSCRIPTS } else { SUBSCRIPTS };
                source = source.trim_start();
                let (digits, rest) = if source.starts_with('{') {
                    group(source)?
                } else {
                    let end = source
                        .bytes()
                        .next()
                        .filter(u8::is_ascii_digit)
                        .map_or(0, |_| 1);
                    source.split_at(end)
                };
                if digits.is_empty() || !digits.bytes().all(|b| b.is_ascii_digit()) {
                    return Err(MATH_SYNTAX);
                }
                math.extend(digits.bytes().map(|b| {
                    symbols
                        .chars()
                        .nth((b - b'0') as usize)
                        .expect("script mapping includes all ten digits")
                }));
                source = rest;
            }
            '{' if source.starts_with("}^") || source.starts_with("}_") => source = &source[1..],
            c if c.is_ascii_alphanumeric() || "+-=()[]/.,:!<>".contains(c) => math.push(c),
            c if c.is_ascii_whitespace() => {}
            _ => return Err(MATH_SYNTAX),
        }
    }
    if math.is_empty() {
        Err(MATH_SYNTAX)
    } else {
        Ok(math)
    }
}
