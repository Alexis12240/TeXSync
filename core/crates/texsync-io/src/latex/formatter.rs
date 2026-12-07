// SPDX-License-Identifier: Apache-2.0
use std::ops::Range;

use texsync_ir::latex::SourceEdit;

use super::syntax::{LITERAL_ENVS, commands, environment};

const COLUMNS: &[&str] = &[
    "tabular", "tabularx", "align", "align*", "cases", "matrix", "pmatrix", "bmatrix", "array",
];

pub fn format_latex_span(
    source: &str,
    target: Range<usize>,
    indent_spaces: usize,
    align: bool,
) -> Vec<SourceEdit> {
    if target.start > target.end
        || target.end > source.len()
        || !source.is_char_boundary(target.start)
        || !source.is_char_boundary(target.end)
    {
        return Vec::new();
    }
    let target = if target.is_empty() {
        0..source.len()
    } else {
        target
    };
    let all = commands(source);
    let mut events = all
        .iter()
        .filter_map(|command| {
            environment(source, command).map(|name| (command.span.start, command.name, name))
        })
        .peekable();
    let mut stack = Vec::new();
    let mut candidates: Vec<(Range<usize>, String, Option<usize>)> = Vec::new();
    let mut offset = 0;
    for segment in source.split_inclusive('\n') {
        let line = segment.strip_suffix('\n').unwrap_or(segment);
        let line = line.strip_suffix('\r').unwrap_or(line);
        let tail = offset + line.len();
        let leading = line.len() - line.trim_start_matches([' ', '\t']).len();
        let mut protected = stack.iter().any(|(_, name)| LITERAL_ENVS.contains(name));
        let closing = events.peek().is_some_and(|&(at, kind, name)| {
            at == offset + leading
                && kind == "end"
                && stack.last().is_some_and(|&(_, open)| open == name)
        });
        let indent = stack
            .iter()
            .filter(|(_, name)| *name != "document")
            .count()
            .saturating_sub(usize::from(closing))
            .min(64);
        let column_block = stack
            .last()
            .filter(|(_, name)| COLUMNS.contains(name))
            .map(|(at, _)| *at);
        let mut boundary = false;
        while let Some(&(at, kind, name)) = events.peek() {
            if at >= offset + segment.len() {
                break;
            }
            events.next();
            boundary = true;
            protected |= LITERAL_ENVS.contains(&name);
            if kind == "begin" {
                stack.push((at, name));
            } else if stack.last().is_some_and(|&(_, open)| open == name) {
                stack.pop();
            }
        }
        if !protected && leading < line.len() && offset >= target.start && tail <= target.end {
            let suffix = &line[leading..];
            let formatted = format!("{}{suffix}", " ".repeat(indent * indent_spaces.clamp(1, 8)));
            candidates.push((
                offset..tail,
                formatted,
                if align && !boundary {
                    column_block
                } else {
                    None
                },
            ));
        }
        offset += segment.len();
    }

    if align {
        let columns: Vec<_> = candidates
            .iter()
            .map(|(_, line, group)| group.map_or_else(Vec::new, |_| column_positions(line)))
            .collect();
        let mut max_columns = std::collections::BTreeMap::<usize, Vec<usize>>::new();
        for ((_, line, group), positions) in candidates.iter().zip(&columns) {
            let Some(group) = group else { continue };
            if positions.is_empty() {
                continue;
            }
            let widths = max_columns.entry(*group).or_default();
            widths.resize(widths.len().max(positions.len()), 0);
            let mut start = 0;
            for (&at, width) in positions.iter().zip(widths) {
                let cell = line[start..at].trim_end();
                let cell = if start == 0 { cell } else { cell.trim_start() };
                *width = (*width).max(cell.chars().count());
                start = at + 1;
            }
        }
        for ((_, line, group), positions) in candidates.iter_mut().zip(columns) {
            let Some(widths) = group
                .and_then(|key| max_columns.get(&key))
                .filter(|_| !positions.is_empty())
            else {
                continue;
            };
            let mut result = String::new();
            let mut start = 0;
            for (at, width) in positions.into_iter().zip(widths) {
                let cell = line[start..at].trim_end();
                let cell = if start == 0 { cell } else { cell.trim_start() };
                result.push_str(cell);
                result.push_str(&" ".repeat(width - cell.chars().count() + 1));
                result.push_str("& ");
                start = at + 1;
            }
            result.push_str(line[start..].trim_start_matches([' ', '\t']));
            *line = result;
        }
    }

    candidates
        .into_iter()
        .filter(|(span, text, _)| source[span.clone()] != *text)
        .map(|(span, replacement, _)| SourceEdit { span, replacement })
        .collect()
}

fn column_positions(line: &str) -> Vec<usize> {
    if commands(line)
        .iter()
        .any(|command| matches!(command.name, "verb" | "verb*"))
    {
        return Vec::new();
    }
    let mut escaped = false;
    let mut depth = 0usize;
    let mut columns = Vec::new();
    for (index, character) in line.char_indices() {
        if escaped {
            escaped = false;
            continue;
        }
        match character {
            '\\' => escaped = true,
            '%' => break,
            '{' => depth += 1,
            '}' => depth = depth.saturating_sub(1),
            '&' if depth == 0 => columns.push(index),
            _ => {}
        }
    }
    columns
}

#[cfg(test)]
mod tests {
    use super::*;
    use texsync_ir::latex::apply_surgical_edits;

    #[test]
    fn aligns_columns_and_preserves_literal_regions_and_comments() {
        let source = "\\begin{document}\r\n\\begin{tabular}{cc}\r\na&λ \\\\ % & comment\r\néé&y \\\\\r\n\\end{tabular}\r\n\\begin{align}\r\na&=b\r\nbbb&=a\r\n\\end{align}\r\n\\begin{minted}{rust}\r\n let &x = \"%\";\r\n\\end{minted}\r\n\\begin{lstlisting}\r\n x & y\r\n\\end{lstlisting}\r\n\\begin{verbatim}\r\n  \\end{document}\r\n\\end{verbatim}\r\n\\end{document}";
        let edits = format_latex_span(source, 0..0, 2, true);
        let formatted = apply_surgical_edits(source, &edits).unwrap();
        assert!(formatted.contains("  a  & λ \\\\ % & comment\r\n  éé & y"));
        assert!(formatted.contains("  a   & =b\r\n  bbb & =a"));
        assert_eq!(
            source.split("\\begin{minted}").nth(1),
            formatted.split("\\begin{minted}").nth(1)
        );
        assert!(format_latex_span(&formatted, 0..0, 2, true).is_empty());
    }

    #[test]
    fn a_selection_inside_verbatim_keeps_original_indentation() {
        let source = "\\begin{Verbatim}\n      raw\n\\end{Verbatim}";
        let start = source.find("raw").unwrap();
        assert!(format_latex_span(source, start..start + 3, 2, true).is_empty());
    }
}
