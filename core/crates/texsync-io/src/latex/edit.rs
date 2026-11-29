use texsync_ir::{AcademicBlock, Document, Formula, SUBSCRIPTS, SUPERSCRIPTS};

use super::{
    EQUATION_END, EQUATION_START, MATH_COMMANDS, PREAMBLE, block_order, block_source, source_tail,
};

const MAX_SOURCE_BYTES: usize = 8 * 1024 * 1024;
const TEXT_SYNTAX: &str = "Usa los escapes LaTeX del editor para caracteres especiales. Los comandos adicionales aún no son compatibles.";
const MATH_SYNTAX: &str = "Revisa la ecuación. Se admiten expresiones simples, símbolos disponibles, superíndices y subíndices numéricos, fracciones y raíces cuadradas.";

pub fn apply_latex(document: &mut Document, source: &str) -> Result<(), &'static str> {
    if source.len() > MAX_SOURCE_BYTES {
        return Err("El código supera el tamaño máximo de edición.");
    }
    let source = source.replace("\r\n", "\n").replace('\r', "\n");
    let order = block_order(document);
    let tail = source_tail(document, &order);
    let mut remaining = source
        .trim_end_matches('\n')
        .strip_prefix(PREAMBLE)
        .ok_or("Conserva el preámbulo generado. Edita a partir de la primera línea del cuerpo.")?
        .strip_suffix(tail.trim_end_matches('\n'))
        .ok_or("Conserva el cierre del documento y la bibliografía generada.")?;

    let mut text = String::new();
    let mut entries = vec![(0, None); order.len()];
    for index in order {
        let expected = block_source(document, index);
        let item = &document.academic()[index];
        if matches!(item.block, AcademicBlock::Equation(_)) {
            let (prose, next) = remaining
                .split_once(EQUATION_START)
                .ok_or("Conserva el bloque de ecuación y edita la expresión en su interior.")?;
            let (math, next) = next
                .split_once(EQUATION_END)
                .ok_or("Falta el cierre de una ecuación.")?;
            read_text(&mut text, prose)?;
            let original = &expected[EQUATION_START.len()..expected.len() - EQUATION_END.len()];
            let formula = (math != original).then(|| read_formula(math)).transpose()?;
            entries[index] = (text.len(), formula);
            remaining = next;
        } else {
            let (prose, next) = remaining.split_once(expected.as_str())
                .ok_or("Conserva el bloque de figura o cita. Usa Insertar en la vista visual para administrar esos elementos.")?;
            read_text(&mut text, prose)?;
            entries[index] = (text.len(), None);
            remaining = next;
        }
    }
    read_text(&mut text, remaining)?;
    document.apply_projection(text, entries)
        .map_err(|_| "El contenido editado supera los límites del documento o contiene una expresión no compatible.")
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
