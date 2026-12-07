// SPDX-License-Identifier: Apache-2.0
use std::collections::BTreeMap;
use std::ops::Range;
use std::path::Path;

use texsync_ir::latex::ProjectSymbolTable;

use super::advisor::is_citation;
use super::symbols::{asset_paths, project};
use super::syntax::{LITERAL_ENVS, commands, environment, group, skip_trivia};
use texsync_ir::latex::TypesettingEngine;

#[derive(Clone, Copy)]
pub enum CompletionKind {
    Command,
    Environment,
    Package,
    Label,
    Citation,
    Asset,
    Macro,
}

pub struct Completion {
    pub label: String,
    pub insertion: String,
    pub span: Range<usize>,
    pub kind: CompletionKind,
}

const COMMANDS: &[&str] = &[
    "begin",
    "end",
    "documentclass",
    "usepackage",
    "section",
    "subsection",
    "chapter",
    "title",
    "author",
    "textbf",
    "emph",
    "frac",
    "sqrt",
    "mathbf",
    "text",
    "label",
    "ref",
    "eqref",
    "pageref",
    "cite",
    "parencite",
    "includegraphics",
    "include",
    "input",
    "subfile",
    "addbibresource",
    "bibliography",
    "newcommand",
    "DeclareMathOperator",
    "setmainfont",
    "item",
    "url",
];
const ENVS: &[&str] = &[
    "document",
    "equation",
    "align",
    "align*",
    "cases",
    "tabular",
    "tabularx",
    "array",
    "bmatrix",
    "pmatrix",
    "enumerate",
    "itemize",
    "figure",
    "table",
    "verbatim",
    "lstlisting",
    "minted",
    "Verbatim",
    "tikzpicture",
    "axis",
    "frame",
];
const PACKAGES: &[&str] = &[
    "amsmath",
    "amssymb",
    "babel",
    "biblatex",
    "booktabs",
    "cleveref",
    "fontspec",
    "geometry",
    "graphicx",
    "hyperref",
    "listings",
    "mathtools",
    "minted",
    "natbib",
    "pgfplots",
    "polyglossia",
    "siunitx",
    "tikz",
    "xcolor",
];

pub fn complete_latex(
    source: &str,
    cursor: usize,
    root: Option<&Path>,
    file: Option<&Path>,
    installed: &[&str],
) -> Vec<Completion> {
    if cursor > source.len() || !source.is_char_boundary(cursor) {
        return Vec::new();
    }
    let prefix = &source[..cursor];
    let tokens = commands(prefix);
    let mut stack = Vec::new();
    for token in &tokens {
        if let Some(name) = environment(prefix, token) {
            if token.name == "begin" {
                stack.push(name);
            } else if stack.last() == Some(&name) {
                stack.pop();
            }
        }
    }
    if stack.iter().any(|name| LITERAL_ENVS.contains(name)) || in_comment(prefix) {
        return Vec::new();
    }
    let context = tokens.iter().rev().find_map(|token| {
        let kind = match token.name.trim_end_matches('*') {
            "begin" | "end" => CompletionKind::Environment,
            "usepackage" | "RequirePackage" => CompletionKind::Package,
            "ref" | "eqref" | "pageref" | "autoref" | "cref" | "Cref" => CompletionKind::Label,
            "includegraphics" => CompletionKind::Asset,
            name if is_citation(name) => CompletionKind::Citation,
            _ => return None,
        };
        let mut at = token.span.end;
        for _ in 0..2 {
            if let Some(options) = group(prefix, at, b'[', b']') {
                at = options.end + 1;
            } else {
                break;
            }
        }
        at = skip_trivia(prefix, at);
        let entered = prefix.get(at..)?.strip_prefix('{')?;
        if entered.contains(['{', '}', '\\', '\n', '%']) {
            return None;
        }
        let text = entered.rsplit(',').next()?.trim_start();
        let start = cursor - text.len();
        let end = source[cursor..]
            .find(['}', ',', '\r', '\n', '{', '\\', '%'])
            .map_or(source.len(), |i| cursor + i);
        let end = cursor + source[cursor..end].trim_end().len();
        Some((kind, start..end, text, token.name))
    });

    let ProjectSymbolTable {
        packages,
        macros,
        environments,
        labels,
        citations,
        ..
    } = project(source, root, file, TypesettingEngine::Pdf).symbols;
    let mut candidates = BTreeMap::new();
    let span = if let Some((kind, span, typed, command)) = context {
        let mut add = |name: &str| {
            if !name.is_empty() && name.starts_with(typed) {
                candidates.insert(name.to_owned(), kind);
            }
        };
        match kind {
            CompletionKind::Environment if command == "end" => {
                for name in stack.into_iter().rev().take(1) {
                    add(name);
                }
            }
            CompletionKind::Environment => {
                for name in ENVS
                    .iter()
                    .copied()
                    .chain(environments.keys().map(String::as_str))
                {
                    add(name);
                }
            }
            CompletionKind::Package => {
                for name in installed
                    .iter()
                    .copied()
                    .chain(PACKAGES.iter().copied())
                    .chain(packages.iter().map(String::as_str))
                {
                    add(name);
                }
            }
            CompletionKind::Label => {
                for name in labels {
                    add(&name);
                }
            }
            CompletionKind::Citation => {
                for name in citations {
                    add(&name);
                }
            }
            CompletionKind::Asset => {
                for name in asset_paths(root) {
                    add(&name);
                }
            }
            CompletionKind::Command | CompletionKind::Macro => {}
        }
        span
    } else {
        let start = prefix.rfind('\\').filter(|&index| {
            prefix[index + 1..]
                .bytes()
                .all(|ch| ch.is_ascii_alphabetic())
        });
        let typed = start.map_or("", |at| &prefix[at + 1..]);
        if start.is_none()
            && !prefix.is_empty()
            && cursor < source.len()
            && source.as_bytes()[cursor].is_ascii_alphabetic()
        {
            return Vec::new();
        }
        for &name in COMMANDS {
            if name.starts_with(typed) {
                candidates.insert(format!("\\{name}"), CompletionKind::Command);
            }
        }
        for name in macros.keys() {
            if name.starts_with(typed) {
                candidates.insert(format!("\\{name}"), CompletionKind::Macro);
            }
        }
        let end = if start.is_some() {
            cursor
                + source[cursor..]
                    .bytes()
                    .take_while(u8::is_ascii_alphabetic)
                    .count()
        } else {
            cursor
        };
        start.unwrap_or(cursor)..end
    };
    candidates
        .into_iter()
        .take(80)
        .map(|(label, kind)| Completion {
            insertion: label.clone(),
            label,
            span: span.clone(),
            kind,
        })
        .collect()
}

fn in_comment(source: &str) -> bool {
    let line = source.rsplit('\n').next().unwrap_or_default();
    let mut escaped = false;
    for character in line.chars() {
        if escaped {
            escaped = false;
        } else if character == '\\' {
            escaped = true;
        } else if character == '%' {
            return true;
        }
    }
    false
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn completes_multifile_symbols_and_real_asset_paths() {
        let folder = tempfile::tempdir().unwrap();
        std::fs::create_dir(folder.path().join("assets")).unwrap();
        std::fs::write(folder.path().join("assets/figura real.png"), b"image").unwrap();
        std::fs::write(
            folder.path().join("chapter.tex"),
            r"\label{ch:main}\newcommand{\miMacro}[1]{#1}",
        )
        .unwrap();
        std::fs::write(
            folder.path().join("sources.bib"),
            "@article{diaz2026,\n title={Tesis}\n}",
        )
        .unwrap();
        for (query, label) in [
            (r"\ref{ch:", "ch:main"),
            (r"\cite[ver][p. 1]{dia", "diaz2026"),
            (r"\mi", r"\miMacro"),
            (r"\includegraphics{assets/f", "assets/figura real.png"),
            (r"\usepackage{tes", "testpackage"),
        ] {
            let source = format!(
                "\\documentclass{{local}}\n\\input{{chapter}}\n\\bibliography{{sources}}\n{query}"
            );
            let result = complete_latex(
                &source,
                source.len(),
                Some(folder.path()),
                None,
                &["testpackage"],
            );
            assert!(result.iter().any(|item| item.label == label), "{query}");
        }
    }
}
