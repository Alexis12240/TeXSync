use std::collections::HashMap;

use texsync_ir::{
    AcademicBlock, Document, FigureAlignment, Formula, MathAtom, PAGE_BREAK, ProjectionEdit,
    SUBSCRIPTS, SUPERSCRIPTS,
};

use super::{
    EQUATION_END, EQUATION_START, FIGURE_IMAGE, FIGURE_START, MATH_COMMANDS, block_order,
    block_source, block_source_with_alignment, figure_alignment, figure_name, source_tail,
};

const MAX_SOURCE_BYTES: usize = 8 * 1024 * 1024;
const TEXT_SYNTAX: &str = "Usa los escapes LaTeX del editor para caracteres especiales. Los comandos adicionales aún no son compatibles.";
const FIGURE_SYNTAX: &str = "Mueve cada bloque de figura completo y conserva su ruta y su pie.";
const MATH_SYNTAX: &str = "Revisa la ecuación. Se admiten símbolos, subíndices, superíndices, fracciones y raíces compatibles.";
const EQUATION_OPEN: &str = "\\begin{equation}";
const EQUATION_CLOSE: &str = "\\end{equation}";

fn find_equation(source: &str) -> Option<(usize, usize)> {
    let index = source.find(EQUATION_OPEN)?;
    let start = source[..index].strip_suffix("\n\n").map_or(index, str::len);
    Some((start, index + EQUATION_OPEN.len()))
}

fn take_equation(source: &str, after_open: usize) -> Result<(&str, &str), &'static str> {
    let (formula, rest) = source[after_open..]
        .split_once(EQUATION_CLOSE)
        .ok_or("Falta el cierre de una ecuación.")?;
    Ok((formula.trim(), rest.strip_prefix("\n\n").unwrap_or(rest)))
}

pub fn apply_latex(document: &mut Document, source: &str) -> Result<(), &'static str> {
    if source.len() > MAX_SOURCE_BYTES {
        return Err("El código supera el tamaño máximo de edición.");
    }
    let source = source.replace("\r\n", "\n").replace('\r', "\n");
    let order = block_order(document);
    let tail = source_tail(document, &order);
    let preamble = super::word::preamble(document);
    let body = source
        .trim_end_matches('\n')
        .strip_prefix(&preamble)
        .ok_or("Conserva el preámbulo generado. Edita a partir de la primera línea del cuerpo.")?
        .strip_suffix(tail.trim_end_matches('\n'))
        .ok_or("Conserva el cierre del documento y la bibliografía generada.")?;

    let mut text = String::new();
    let mut equations = Vec::new();
    let mut entries = Vec::with_capacity(order.len());
    entries.resize_with(order.len(), || (0, None));
    let mut remaining = body;
    let mut visual_blocks: Vec<(String, Vec<usize>)> = Vec::new();
    let mut seen_groups = std::collections::BTreeSet::new();
    let figure_paths: HashMap<_, _> = order
        .iter()
        .filter_map(|&index| {
            let item = &document.academic()[index];
            let AcademicBlock::Figure { bytes, format, .. } = &item.block else {
                return None;
            };
            if let Some(group) = item
                .visual
                .as_ref()
                .and_then(|visual| visual.group.as_ref())
            {
                if seen_groups.insert(&group.id) {
                    let members: Vec<_> = order
                        .iter()
                        .copied()
                        .filter(|&index| {
                            document.academic()[index]
                                .visual
                                .as_ref()
                                .and_then(|visual| visual.group.as_ref())
                                == Some(group)
                        })
                        .collect();
                    let mut markup = String::new();
                    super::word::write_group(
                        document,
                        &members,
                        &mut markup,
                        group.style,
                        &mut |_, _| {},
                    );
                    visual_blocks.push((markup, members));
                }
                return None;
            }
            if item.visual.is_some()
                || format
                    .as_ref()
                    .is_some_and(|format| format.preserve_filename)
            {
                visual_blocks.push((block_source(document, index), vec![index]));
                return None;
            }
            Some((figure_name(index, bytes, format.as_ref()), index))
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
                return find_equation(remaining).map(|(start, _)| start);
            } else if matches!(item.block, AcademicBlock::Table(_))
                && document.word_cell_spans(index).is_empty()
            {
                "\n\n\\begin{tabular}"
            } else {
                expected.as_str()
            };
            remaining.find(marker)
        });
        if let Some((start, block)) = visual_blocks
            .iter()
            .enumerate()
            .filter_map(|(index, (markup, _))| remaining.find(markup).map(|at| (at, index)))
            .min()
            .filter(|(start, _)| {
                next_figure.is_none_or(|other| *start <= other)
                    && next_block.is_none_or(|other| *start < other)
            })
        {
            let (markup, members) = visual_blocks.remove(block);
            read_body(&mut text, &remaining[..start], &mut equations)?;
            for member in members {
                entries[member] = (text.len(), None);
            }
            remaining = &remaining[start + markup.len()..];
            continue;
        }
        if let Some(start) =
            next_figure.filter(|start| next_block.is_none_or(|other| *start < other))
        {
            read_body(&mut text, &remaining[..start], &mut equations)?;
            let markup = &remaining[start..];
            let (alignment, rest) = markup
                .strip_prefix(FIGURE_START)
                .and_then(|rest| rest.split_once("]\n"))
                .and_then(|(_, rest)| rest.split_once('\n'))
                .ok_or(FIGURE_SYNTAX)?;
            let alignment = [
                FigureAlignment::Left,
                FigureAlignment::Center,
                FigureAlignment::Right,
            ]
            .into_iter()
            .find(|&value| figure_alignment(value) == alignment)
            .ok_or(FIGURE_SYNTAX)?;
            let path = rest
                .strip_prefix(FIGURE_IMAGE)
                .and_then(|rest| rest.split_once("]{"))
                .and_then(|(_, rest)| rest.split_once('}'))
                .map(|(path, _)| path)
                .ok_or(FIGURE_SYNTAX)?;
            let index = *figure_paths.get(path).ok_or(FIGURE_SYNTAX)?;
            if placed_figures[index] {
                return Err(FIGURE_SYNTAX);
            }
            remaining = markup
                .strip_prefix(&block_source_with_alignment(
                    document,
                    index,
                    Some(alignment),
                ))
                .ok_or(FIGURE_SYNTAX)?;
            placed_figures[index] = true;
            seen_figures += 1;
            entries[index] = (text.len(), Some(ProjectionEdit::Figure(alignment)));
            continue;
        }
        let Some(index) = non_figures.next() else {
            break;
        };
        let expected = block_source(document, index);
        if matches!(document.academic()[index].block, AcademicBlock::Equation(_)) {
            let (start, after_open) = find_equation(remaining)
                .ok_or("Conserva el bloque de ecuación y edita la expresión en su interior.")?;
            let (math, next) = take_equation(remaining, after_open)?;
            read_body(&mut text, &remaining[..start], &mut equations)?;
            let original = &expected[EQUATION_START.len()..expected.len() - EQUATION_END.len()];
            let formula = (math != original).then(|| read_formula(math)).transpose()?;
            entries[index] = (text.len(), formula.map(ProjectionEdit::Equation));
            remaining = next;
        } else if let AcademicBlock::Table(rows) = &document.academic()[index].block
            && document.word_cell_spans(index).is_empty()
        {
            let (prose, table) = remaining
                .split_once("\n\n\\begin{tabular}{")
                .ok_or("Conserva el bloque de tabla y edita sus celdas.")?;
            let (spec, table) = table
                .split_once("}\n")
                .ok_or("Revisa el encabezado de la tabla.")?;
            let (cells, next) = table
                .split_once("\\end{tabular}\n\n")
                .ok_or("Falta el cierre de la tabla.")?;
            if spec != "l".repeat(rows[0].len()) {
                return Err("Conserva el número de columnas de la tabla.");
            }
            read_body(&mut text, prose, &mut equations)?;
            let mut parsed = Vec::new();
            for row in cells.lines() {
                let row = row
                    .strip_suffix(" \\\\")
                    .ok_or("Falta el cierre de una fila.")?;
                let mut values = Vec::new();
                for cell in row.split(" & ") {
                    let mut value = String::new();
                    if let Some(multiline) = cell
                        .strip_prefix(r"\shortstack[l]{")
                        .and_then(|line| line.strip_suffix('}'))
                    {
                        for (index, line) in multiline.split(r"\\").enumerate() {
                            if index > 0 {
                                value.push('\n');
                            }
                            read_text(&mut value, line)?;
                        }
                    } else {
                        read_text(&mut value, cell)?;
                    }
                    values.push(value);
                }
                parsed.push(values);
            }
            entries[index] = (text.len(), Some(ProjectionEdit::Table(parsed)));
            remaining = next;
        } else {
            let (prose, next) = remaining.split_once(expected.as_str())
                .ok_or("Conserva el bloque de figura o cita. Usa Insertar en la vista visual para administrar esos elementos.")?;
            read_body(&mut text, prose, &mut equations)?;
            entries[index] = (text.len(), None);
            remaining = next;
        }
    }
    if seen_figures != figure_paths.len()
        || !visual_blocks.is_empty()
        || non_figures.next().is_some()
    {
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
    loop {
        let display = source
            .match_indices(r"\[")
            .find(|(index, _)| !source[..*index].ends_with('\\'));
        let environment = find_equation(source);
        let (start, formula, rest) = match (display, environment) {
            (Some((index, _)), env) if env.is_none_or(|(start, _)| index < start) => {
                let (formula, rest) = source[index + 2..]
                    .split_once(r"\]")
                    .ok_or("Falta el cierre de una ecuación.")?;
                (index, formula, rest)
            }
            (_, Some((start, after_open))) => {
                let (formula, rest) = take_equation(source, after_open)?;
                (start, formula, rest)
            }
            _ => break,
        };
        read_text(text, &source[..start])?;
        equations.push((text.len(), read_formula(formula)?));
        source = rest;
    }
    read_text(text, source)
}

fn read_text(text: &mut String, mut source: &str) -> Result<(), &'static str> {
    while let Some(c) = source.chars().next() {
        source = &source[c.len_utf8()..];
        if c == '\\' {
            if let Some((body, rest)) = super::word_authoring::read_marker(source) {
                if let Some(body) = body {
                    read_text(text, body)?;
                }
                source = rest;
                continue;
            }
            if let Some(rest) = source
                .strip_prefix("newpage")
                .filter(|rest| !rest.starts_with(|c: char| c.is_ascii_alphabetic()))
            {
                text.push(PAGE_BREAK);
                source = rest.strip_prefix("{}").unwrap_or(rest);
                continue;
            }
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
    if let Ok(formula) = read_simple_formula(source) {
        return Ok(formula);
    }
    let mut input = source.trim();
    let atoms = read_atoms(&mut input, 0)?;
    if atoms.is_empty() || !input.is_empty() {
        return Err(MATH_SYNTAX);
    }
    Ok(Formula::Composition(atoms))
}

fn read_atoms(input: &mut &str, depth: usize) -> Result<Vec<MathAtom>, &'static str> {
    let mut atoms = Vec::new();
    loop {
        *input = input.trim_start();
        let Some(c) = input.chars().next() else { break };
        if c == '}' {
            break;
        }
        if c == '_' || c == '^' {
            *input = &input[1..];
            *input = input.trim_start();
            let script = if input.starts_with('{') {
                read_group(input, depth)?
            } else {
                vec![read_atom(input, depth)?]
            };
            let base = atoms.pop().ok_or(MATH_SYNTAX)?;
            let (base, mut lower, mut upper) = match base {
                MathAtom::Script { base, lower, upper } => (base, lower, upper),
                other => (Box::new(other), None, None),
            };
            let slot = if c == '_' { &mut lower } else { &mut upper };
            if slot.replace(script).is_some() {
                return Err(MATH_SYNTAX);
            }
            atoms.push(MathAtom::Script { base, lower, upper });
        } else if let Some(rest) = input.strip_prefix(r"\,") {
            *input = rest;
            atoms.push(MathAtom::Symbol(' '));
        } else {
            atoms.push(read_atom(input, depth)?);
        }
        if atoms.len() > 176 {
            return Err(MATH_SYNTAX);
        }
    }
    Ok(atoms)
}

fn read_group(input: &mut &str, depth: usize) -> Result<Vec<MathAtom>, &'static str> {
    if depth >= 24 {
        return Err(MATH_SYNTAX);
    }
    *input = input.trim_start().strip_prefix('{').ok_or(MATH_SYNTAX)?;
    let atoms = read_atoms(input, depth + 1)?;
    *input = input.strip_prefix('}').ok_or(MATH_SYNTAX)?;
    if atoms.is_empty() {
        return Err(MATH_SYNTAX);
    }
    Ok(atoms)
}

fn read_atom(input: &mut &str, depth: usize) -> Result<MathAtom, &'static str> {
    let c = input.chars().next().ok_or(MATH_SYNTAX)?;
    if c == '{' {
        return Ok(MathAtom::Group(read_group(input, depth)?));
    }
    *input = &input[c.len_utf8()..];
    if c == '\\' {
        let end = input.bytes().take_while(u8::is_ascii_alphabetic).count();
        let (command, rest) = input.split_at(end);
        *input = rest;
        return match command {
            "frac" => Ok(MathAtom::Fraction(
                read_group(input, depth)?,
                read_group(input, depth)?,
            )),
            "sqrt" => Ok(MathAtom::Root(read_group(input, depth)?)),
            _ => MATH_COMMANDS
                .iter()
                .find(|(_, name)| *name == command)
                .map(|(symbol, _)| MathAtom::Symbol(*symbol))
                .ok_or(MATH_SYNTAX),
        };
    }
    if c.is_ascii_alphanumeric() || "+-=()[]/.,:!<>".contains(c) {
        Ok(MathAtom::Symbol(c))
    } else {
        Err(MATH_SYNTAX)
    }
}

fn read_simple_formula(source: &str) -> Result<Formula, &'static str> {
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
