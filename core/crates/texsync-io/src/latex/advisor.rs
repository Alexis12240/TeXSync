// SPDX-License-Identifier: Apache-2.0
use std::ops::Range;

use texsync_ir::latex::{ProjectSymbolTable, SourceEdit, TypesettingEngine};

use super::symbols::comma_values;
use super::syntax::{argument, commands, environment, group};

#[derive(Clone, Copy)]
pub enum LatexSeverity {
    Info,
    Warning,
    Error,
}

#[derive(Clone)]
pub struct LatexAdvice {
    pub code: &'static str,
    pub span: Range<usize>,
    pub severity: LatexSeverity,
    pub message: String,
    pub fix: Option<LatexFix>,
}

#[derive(Clone)]
pub enum LatexFix {
    Edit {
        title: &'static str,
        edit: SourceEdit,
    },
    Install {
        file: String,
    },
}

pub fn advise(
    source: &str,
    symbols: &ProjectSymbolTable,
    missing: Option<&str>,
    compiler_error: Option<(usize, &str)>,
) -> Vec<LatexAdvice> {
    let words = commands(source);
    let mut stack = Vec::new();
    let mut result = Vec::new();
    let preamble_anchor = words
        .iter()
        .find(|word| word.name == "documentclass")
        .and_then(|word| argument(source, word.span.end))
        .map(|span| span.end + 1);
    let mut suggested_booktabs = false;
    let mut suggested_engine = false;
    for word in &words {
        let span = word.span.clone();
        if let Some(name) = environment(source, word) {
            if word.name == "begin" {
                stack.push((name, span.clone()));
                if name == "minted" {
                    result.push(LatexAdvice {
                        code: "TSX006",
                        span: span.clone(),
                        severity: LatexSeverity::Info,
                        message: "minted puede necesitar que TeX ejecute un programa externo."
                            .into(),
                        fix: None,
                    });
                }
            } else if stack.last().is_some_and(|entry| entry.0 == name) {
                stack.pop();
            } else {
                result.push(issue(
                    "TSX005",
                    span.clone(),
                    format!("Cierre de entorno inesperado: {name}."),
                ));
            }
            continue;
        }
        match word.name.trim_end_matches('*') {
            "hline"
                if !suggested_booktabs
                    && !symbols.packages.contains("booktabs")
                    && stack
                        .iter()
                        .any(|(name, _)| matches!(*name, "tabular" | "tabularx")) =>
            {
                suggested_booktabs = true;
                result.push(LatexAdvice {
                    code: "TSX001",
                    span,
                    severity: LatexSeverity::Info,
                    message: "booktabs ofrece reglas tipográficas para esta tabla.".into(),
                    fix: preamble_anchor.map(|at| {
                        change(
                            "Insertar booktabs",
                            at..at,
                            "\n\\usepackage{booktabs}".into(),
                        )
                    }),
                });
            }
            "includegraphics" if argument(source, word.span.end).is_some() => {
                let options = group(source, word.span.end, b'[', b']');
                if !options.clone().is_some_and(|range| {
                    comma_values(&source[range]).any(|option| {
                        option
                            .split_once('=')
                            .is_some_and(|(key, _)| matches!(key.trim(), "width" | "scale"))
                    })
                }) {
                    let fix = if let Some(range) = options {
                        let prefix = if source[range.clone()].trim().is_empty() {
                            ""
                        } else {
                            ","
                        };
                        change(
                            "Usar un ancho proporcional",
                            range.end..range.end,
                            format!("{prefix}width=0.65\\textwidth"),
                        )
                    } else {
                        change(
                            "Usar un ancho proporcional",
                            span.end..span.end,
                            "[width=0.65\\textwidth]".into(),
                        )
                    };
                    result.push(LatexAdvice {
                        code: "TSX002",
                        span,
                        severity: LatexSeverity::Warning,
                        message: "La figura usa su tamaño natural. Define un ancho proporcional."
                            .into(),
                        fix: Some(fix),
                    });
                }
            }
            "usepackage" | "RequirePackage"
                if symbols.engine == TypesettingEngine::Pdf && !suggested_engine =>
            {
                if let Some(packages) = argument(source, word.span.end)
                    && comma_values(&source[packages])
                        .any(|name| matches!(name, "fontspec" | "polyglossia"))
                {
                    suggested_engine = true;
                    let existing = engine_comment(source);
                    result.push(LatexAdvice {
                        code: "TSX003",
                        span,
                        severity: LatexSeverity::Warning,
                        message: "Este paquete requiere XeLaTeX o LuaLaTeX.".into(),
                        fix: Some(change(
                            "Usar XeLaTeX",
                            existing.clone().unwrap_or(0..0),
                            if existing.is_some() {
                                "% !TeX program = xelatex".into()
                            } else {
                                "% !TeX program = xelatex\n".into()
                            },
                        )),
                    });
                }
            }
            command if is_citation(command) && symbols.has_bibliography => {
                if let Some(range) = cite_argument(source, word.span.end) {
                    for key in comma_values(&source[range.clone()]) {
                        if !symbols.citations.contains(key) {
                            let start = key.as_ptr() as usize - source.as_ptr() as usize;
                            result.push(issue(
                                "TSX005",
                                start..start + key.len(),
                                format!("Clave bibliográfica desconocida: {key}."),
                            ));
                        }
                    }
                }
            }
            _ => {}
        }
        if result.len() >= 100 {
            break;
        }
    }
    for (name, span) in stack
        .into_iter()
        .take(100usize.saturating_sub(result.len()))
    {
        result.push(issue(
            "TSX005",
            span,
            format!("Falta el cierre del entorno {name}."),
        ));
    }
    if let Some(file) = missing.filter(|file| valid_package_file(file)) {
        let package = file.rsplit_once('.').map_or(file, |(package, _)| package);
        let span = words
            .iter()
            .find(|word| {
                matches!(word.name, "usepackage" | "RequirePackage" | "documentclass")
                    && argument(source, word.span.end).is_some_and(|range| {
                        comma_values(&source[range]).any(|name| name == package)
                    })
            })
            .map(|word| word.span.clone())
            .or_else(|| compiler_error.map(|(line, _)| line_span(source, line)))
            .unwrap_or(0..0);
        result.insert(
            0,
            LatexAdvice {
                code: "TSX004",
                span,
                severity: LatexSeverity::Error,
                message: format!("El compilador no encontró {file}."),
                fix: Some(LatexFix::Install { file: file.into() }),
            },
        );
    }
    if let Some((line, message)) = compiler_error {
        result.push(issue("TeX", line_span(source, line), message.to_owned()));
    }
    result
}

pub(super) fn valid_package_file(file: &str) -> bool {
    file.len() <= 128
        && file
            .as_bytes()
            .first()
            .is_some_and(u8::is_ascii_alphanumeric)
        && file
            .bytes()
            .all(|ch| ch.is_ascii_alphanumeric() || b".-+_".contains(&ch))
        && (file.ends_with(".sty") || file.ends_with(".cls"))
}

pub(super) fn cite_argument(source: &str, offset: usize) -> Option<Range<usize>> {
    let mut at = offset;
    for _ in 0..2 {
        if let Some(options) = group(source, at, b'[', b']') {
            at = options.end + 1;
        } else {
            break;
        }
    }
    argument(source, at)
}

pub(super) fn is_citation(command: &str) -> bool {
    matches!(
        command.trim_end_matches('*'),
        "cite"
            | "citep"
            | "citet"
            | "parencite"
            | "textcite"
            | "autocite"
            | "footcite"
            | "smartcite"
            | "nocite"
            | "citeauthor"
            | "citeyear"
            | "fullcite"
    )
}

fn line_span(source: &str, number: usize) -> Range<usize> {
    let mut at = 0;
    for line in source.split_inclusive('\n').take(number.saturating_sub(1)) {
        at += line.len();
    }
    let length = source[at..].find('\n').unwrap_or(source.len() - at);
    at..at + length
}

fn issue(code: &'static str, span: Range<usize>, message: String) -> LatexAdvice {
    LatexAdvice {
        code,
        span,
        severity: LatexSeverity::Error,
        message,
        fix: None,
    }
}

fn change(title: &'static str, span: Range<usize>, replacement: String) -> LatexFix {
    LatexFix::Edit {
        title,
        edit: SourceEdit { span, replacement },
    }
}

fn engine_comment(source: &str) -> Option<Range<usize>> {
    let mut offset = 0;
    for line in source.split_inclusive('\n').take(32) {
        let trimmed = line.trim();
        if !trimmed.is_empty() && !trimmed.starts_with('%') {
            break;
        }
        if trimmed
            .strip_prefix('%')
            .and_then(|line| line.trim_start().strip_prefix('!'))
            .and_then(|line| line.split_once('='))
            .is_some_and(|(key, _)| {
                key.split_whitespace()
                    .collect::<Vec<_>>()
                    .join(" ")
                    .eq_ignore_ascii_case("tex program")
            })
        {
            return Some(offset..offset + line.trim_end_matches(['\r', '\n']).len());
        }
        offset += line.len();
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;
    use texsync_ir::latex::apply_surgical_edits;

    #[test]
    fn reports_each_supported_advisor_rule_and_ignores_literal_commands() {
        let source = "% comentario\n\\documentclass{local}\n\\usepackage{fontspec}\n\\begin{tabular}{l}\n\\hline\n\\end{tabular}\n\\includegraphics[angle=10]{gráfico.png}\n\\begin{verbatim}\n\\includegraphics{literal}\n\\end{verbatim}\n\\begin{figure}\n\\cite{inexistente}";
        let symbols = ProjectSymbolTable {
            has_bibliography: true,
            ..ProjectSymbolTable::default()
        };
        let notices = advise(source, &symbols, Some("fontspec.sty"), None);
        for expected in ["TSX001", "TSX002", "TSX003", "TSX004", "TSX005"] {
            assert!(
                notices.iter().any(|item| item.code == expected),
                "{expected}"
            );
        }
        assert_eq!(
            notices.iter().filter(|item| item.code == "TSX002").count(),
            1
        );
        let fixes = notices
            .into_iter()
            .filter_map(|item| match item.fix {
                Some(LatexFix::Edit { edit, .. }) => Some(edit),
                Some(LatexFix::Install { .. }) | None => None,
            })
            .collect::<Vec<_>>();
        let fixed = apply_surgical_edits(source, &fixes).unwrap();
        assert!(fixed.contains("% comentario"));
        assert!(fixed.contains("[angle=10,width=0.65\\textwidth]"));
        assert!(fixed.starts_with("% !TeX program = xelatex\n"));
    }
}
