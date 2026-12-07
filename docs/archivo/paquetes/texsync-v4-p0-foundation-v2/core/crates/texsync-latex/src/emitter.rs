// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Lossless LaTeX emitter converting an [`IrDocument`] back into `.tex` source.
//!
//! All semantic text (`title`, `author`, `date`, `Heading`, `SlideFrame`, `TextRun`,
//! `Table` headers/cells/captions, `Figure` captions, and citation notes) is escaped
//! via [`texsync_ir::security::escape_latex_text`], citation keys are sanitized via
//! [`texsync_ir::security::sanitize_cite_key`], and HTML colors are validated via
//! [`texsync_ir::security::validate_color_hex`].
//!
//! All [`texsync_ir::RawTex`] nodes and verbatim preamble entries are emitted
//! byte-for-byte without escaping or rewriting.

use texsync_ir::security::{escape_latex_text, sanitize_cite_key, validate_color_hex};
use texsync_ir::{DocumentMode, IrDocument, IrNode, IrNodeKind, TextStyle};

/// Emits a complete LaTeX document string from an [`IrDocument`].
#[must_use]
pub fn emit_latex(doc: &IrDocument) -> String {
    let mut out = String::new();

    // 1. \documentclass[options]{class}
    let mut options = doc.class_options.clone();
    if doc.mode == DocumentMode::Beamer16x9
        && !options.iter().any(|opt| opt.starts_with("aspectratio"))
    {
        options.push("aspectratio=169".to_string());
    }
    out.push_str("\\documentclass");
    if !options.is_empty() {
        out.push('[');
        out.push_str(&options.join(","));
        out.push(']');
    }
    out.push('{');
    out.push_str(doc.mode.latex_class_name());
    out.push_str("}\n");

    // 2. Verbatim preamble entries (\usepackage, \newcommand, \usetheme, etc.)
    for raw in &doc.preamble {
        out.push_str(&raw.source);
        if !raw.source.ends_with('\n') {
            out.push('\n');
        }
    }

    // 3. Standard document metadata (escaped semantic text)
    if let Some(title) = &doc.title {
        out.push_str("\\title{");
        out.push_str(&escape_latex_text(title));
        out.push_str("}\n");
    }
    if let Some(author) = &doc.author {
        out.push_str("\\author{");
        out.push_str(&escape_latex_text(author));
        out.push_str("}\n");
    }
    if let Some(date) = &doc.date {
        out.push_str("\\date{");
        out.push_str(&escape_latex_text(date));
        out.push_str("}\n");
    }

    // 4. Document body
    out.push_str("\\begin{document}\n");
    for (idx, node) in doc.nodes.iter().enumerate() {
        if idx > 0 {
            out.push('\n');
        }
        emit_block_node(node, &mut out);
        if !out.ends_with('\n') {
            out.push('\n');
        }
    }
    out.push_str("\\end{document}\n");

    out
}

fn emit_block_node(node: &IrNode, out: &mut String) {
    match &node.kind {
        IrNodeKind::Heading {
            level,
            title,
            numbered,
            label,
        } => {
            let cmd = match level {
                0 => "\\chapter",
                1 => "\\section",
                2 => "\\subsection",
                _ => "\\subsubsection",
            };
            out.push_str(cmd);
            if !*numbered {
                out.push('*');
            }
            out.push('{');
            out.push_str(&escape_latex_text(title));
            out.push('}');
            if let Some(lbl) = label {
                emit_label(lbl, out);
            }
            out.push('\n');
        }
        IrNodeKind::SlideFrame {
            title,
            subtitle,
            options,
            children,
        } => {
            out.push_str("\\begin{frame}");
            if let Some(opt) = options {
                out.push('[');
                out.push_str(opt);
                out.push(']');
            }
            if let Some(t) = title {
                out.push('{');
                out.push_str(&escape_latex_text(t));
                out.push('}');
                if let Some(st) = subtitle {
                    out.push('{');
                    out.push_str(&escape_latex_text(st));
                    out.push('}');
                }
            }
            out.push('\n');
            if title.is_none() {
                if let Some(st) = subtitle {
                    out.push_str("\\framesubtitle{");
                    out.push_str(&escape_latex_text(st));
                    out.push_str("}\n");
                }
            }
            for (idx, child) in children.iter().enumerate() {
                if idx > 0 {
                    out.push('\n');
                }
                emit_block_node(child, out);
                if !out.ends_with('\n') {
                    out.push('\n');
                }
            }
            out.push_str("\\end{frame}\n");
        }
        IrNodeKind::Paragraph { children } => {
            for child in children {
                emit_inline_node(child, out);
            }
            out.push('\n');
        }
        IrNodeKind::TextRun { text, style } => {
            emit_styled_text(text, style, out);
            out.push('\n');
        }
        IrNodeKind::MathInline { tex, .. } => {
            out.push('$');
            out.push_str(tex);
            out.push_str("$\n");
        }
        IrNodeKind::MathBlock {
            tex,
            numbered,
            environment,
            label,
            ..
        } => {
            if let Some(env) = environment {
                out.push_str("\\begin{");
                out.push_str(env);
                out.push_str("}\n");
                out.push_str(tex);
                out.push('\n');
                if let Some(lbl) = label {
                    emit_label(lbl, out);
                    out.push('\n');
                }
                out.push_str("\\end{");
                out.push_str(env);
                out.push_str("}\n");
            } else if *numbered {
                out.push_str("\\begin{equation}\n");
                out.push_str(tex);
                out.push('\n');
                if let Some(lbl) = label {
                    emit_label(lbl, out);
                    out.push('\n');
                }
                out.push_str("\\end{equation}\n");
            } else {
                out.push_str("\\[\n");
                out.push_str(tex);
                out.push_str("\n\\]\n");
            }
        }
        IrNodeKind::Figure {
            path,
            options,
            caption,
            label,
            ..
        } => {
            if caption.is_some() || label.is_some() {
                out.push_str("\\begin{figure}[htbp]\n\\centering\n");
                emit_includegraphics(options.as_deref(), path, out);
                out.push('\n');
                if let Some(cap) = caption {
                    out.push_str("\\caption{");
                    out.push_str(&escape_latex_text(cap));
                    out.push_str("}\n");
                }
                if let Some(lbl) = label {
                    emit_label(lbl, out);
                    out.push('\n');
                }
                out.push_str("\\end{figure}\n");
            } else {
                emit_includegraphics(options.as_deref(), path, out);
                out.push('\n');
            }
        }
        IrNodeKind::Table {
            caption,
            label,
            column_spec,
            headers,
            rows,
        } => {
            out.push_str("\\begin{table}[htbp]\n\\centering\n");
            if let Some(cap) = caption {
                out.push_str("\\caption{");
                out.push_str(&escape_latex_text(cap));
                out.push_str("}\n");
            }
            if let Some(lbl) = label {
                emit_label(lbl, out);
                out.push('\n');
            }
            let spec = column_spec.clone().unwrap_or_else(|| {
                let cols = headers.len().max(rows.first().map_or(1, Vec::len));
                "l".repeat(cols)
            });
            out.push_str("\\begin{tabular}{");
            out.push_str(&spec);
            out.push_str("}\n\\hline\n");
            if !headers.is_empty() {
                let escaped_headers: Vec<String> =
                    headers.iter().map(|cell| escape_latex_text(cell)).collect();
                out.push_str(&escaped_headers.join(" & "));
                out.push_str(" \\\\\n\\hline\n");
            }
            for row in rows {
                let escaped_row: Vec<String> =
                    row.iter().map(|cell| escape_latex_text(cell)).collect();
                out.push_str(&escaped_row.join(" & "));
                out.push_str(" \\\\\n");
            }
            out.push_str("\\hline\n\\end{tabular}\n\\end{table}\n");
        }
        IrNodeKind::Citation {
            keys,
            prenote,
            postnote,
            command,
        } => {
            emit_citation(command, prenote.as_deref(), postnote.as_deref(), keys, out);
            out.push('\n');
        }
        IrNodeKind::RawTex(raw) => {
            // Verbatim lossless passthrough (never escaped).
            out.push_str(&raw.source);
            if !raw.source.ends_with('\n') {
                out.push('\n');
            }
        }
    }
}

fn emit_inline_node(node: &IrNode, out: &mut String) {
    match &node.kind {
        IrNodeKind::TextRun { text, style } => emit_styled_text(text, style, out),
        IrNodeKind::MathInline { tex, .. } => {
            out.push('$');
            out.push_str(tex);
            out.push('$');
        }
        IrNodeKind::Citation {
            keys,
            prenote,
            postnote,
            command,
        } => emit_citation(command, prenote.as_deref(), postnote.as_deref(), keys, out),
        IrNodeKind::Figure { path, options, .. } => {
            emit_includegraphics(options.as_deref(), path, out);
        }
        IrNodeKind::RawTex(raw) => {
            // Verbatim lossless passthrough inline (never escaped).
            out.push_str(&raw.source);
        }
        _ => emit_block_node(node, out),
    }
}

fn emit_label(label: &str, out: &mut String) {
    out.push_str("\\label{");
    if let Ok(sanitized) = sanitize_cite_key(label) {
        out.push_str(&sanitized);
    } else {
        out.push_str(&escape_latex_text(label));
    }
    out.push('}');
}

fn emit_styled_text(text: &str, style: &TextStyle, out: &mut String) {
    let mut wrapped = escape_latex_text(text);
    if style.monospace {
        wrapped = format!("\\texttt{{{wrapped}}}");
    }
    if style.underline {
        wrapped = format!("\\underline{{{wrapped}}}");
    }
    if style.italic {
        wrapped = format!("\\textit{{{wrapped}}}");
    }
    if style.bold {
        wrapped = format!("\\textbf{{{wrapped}}}");
    }
    if let Some(hex) = &style.color_hex {
        if let Ok(valid_hex) = validate_color_hex(hex) {
            wrapped = format!("\\textcolor[HTML]{{{valid_hex}}}{{{wrapped}}}");
        }
    }
    out.push_str(&wrapped);
}

fn emit_includegraphics(options: Option<&str>, path: &str, out: &mut String) {
    out.push_str("\\includegraphics");
    if let Some(opt) = options {
        if !opt.is_empty() {
            out.push('[');
            out.push_str(opt);
            out.push(']');
        }
    }
    out.push('{');
    out.push_str(path);
    out.push('}');
}

fn emit_citation(
    command: &str,
    prenote: Option<&str>,
    postnote: Option<&str>,
    keys: &[String],
    out: &mut String,
) {
    let safe_cmd = if !command.is_empty() && command.bytes().all(|b| b.is_ascii_alphabetic()) {
        command
    } else {
        "cite"
    };
    let sanitized_keys: Vec<String> = keys
        .iter()
        .filter_map(|key| sanitize_cite_key(key.trim()).ok())
        .collect();

    out.push('\\');
    out.push_str(safe_cmd);
    if let Some(pre) = prenote {
        out.push('[');
        out.push_str(&escape_latex_text(pre));
        out.push(']');
    }
    if let Some(post) = postnote {
        out.push('[');
        out.push_str(&escape_latex_text(post));
        out.push(']');
    }
    out.push('{');
    out.push_str(&sanitized_keys.join(","));
    out.push('}');
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::incremental::{IncrementalLatexEngine, TextEdit};
    use texsync_ir::RawTex;

    #[test]
    fn round_trip_preserves_raw_tex_macros_and_tikz_intact() {
        let tikz_block = concat!(
            "\\begin{tikzpicture}\n",
            "  \\draw[thick,->,blue] (0,0) -- (3,0) node[anchor=north west] {$x$};\n",
            "  \\filldraw[red] (1.5,1) circle (2pt);\n",
            "\\end{tikzpicture}"
        );
        let custom_macro = "\\newcommand{\\norm}[1]{\\left\\lVert #1 \\right\\rVert}";
        let inline_tikz = "\\tikz \\draw (0,0) circle (0.5ex);";

        let input = format!(
            "\\documentclass[11pt]{{article}}\n\
             {custom_macro}\n\
             \\begin{{document}}\n\
             \\section{{Lossless Round-Trip}}\\label{{sec:rt}}\n\n\
             Inline math $a^2 + b^2 = c^2$, citation \\cite[p. 42]{{lamport1994}}, and icon {inline_tikz}.\n\n\
             \\[\n\
             \\int_0^1 x^2 \\, dx = \\frac{{1}}{{3}}\n\
             \\]\n\n\
             \\includegraphics[width=0.8\\linewidth]{{plot.pdf}}\n\n\
             {tikz_block}\n\
             \\end{{document}}\n"
        );

        let doc = IncrementalLatexEngine::parse_full("rt-1", &input);
        let emitted = emit_latex(&doc);

        assert!(
            emitted.contains(custom_macro),
            "preamble \\newcommand must survive round-trip verbatim:\n{emitted}"
        );
        assert!(
            emitted.contains(tikz_block),
            "tikzpicture RawTex environment must survive round-trip verbatim:\n{emitted}"
        );
        assert!(
            emitted.contains(inline_tikz),
            "inline \\tikz RawTex macro must survive round-trip verbatim:\n{emitted}"
        );
        assert!(emitted.contains("\\section{Lossless Round-Trip}\\label{sec:rt}"));
        assert!(emitted.contains("$a^2 + b^2 = c^2$"));
        assert!(emitted.contains("\\cite[p. 42]{lamport1994}"));
        assert!(emitted.contains("\\includegraphics[width=0.8\\linewidth]{plot.pdf}"));

        // Second pass: re-parsing emitted output must preserve identical RawTex payloads.
        let doc2 = IncrementalLatexEngine::parse_full("rt-1", &emitted);
        assert_eq!(doc2.preamble.len(), doc.preamble.len());
        assert_eq!(doc2.preamble[0].source, custom_macro);
        let raw_tikz_2 = doc2
            .nodes
            .iter()
            .find_map(|n| match &n.kind {
                IrNodeKind::RawTex(r) if r.source.contains("tikzpicture") => {
                    Some(r.source.as_str())
                }
                _ => None,
            })
            .expect("tikzpicture RawTex must survive second parse");
        assert_eq!(raw_tikz_2, tikz_block);
    }

    #[test]
    fn round_trip_beamer_after_incremental_edit() {
        let src = concat!(
            "\\documentclass[aspectratio=169]{beamer}\n",
            "\\usetheme{Madrid}\n",
            "\\begin{document}\n",
            "\\begin{frame}{Slide One}\n",
            "Key formula $y = mx + b$.\n",
            "\\end{frame}\n",
            "\\end{document}\n"
        );
        let mut engine = IncrementalLatexEngine::new("beamer-rt", src);
        let pos = src.find("Slide One").expect("title present");
        engine
            .apply_edit(TextEdit::new(pos, pos + "Slide One".len(), "Updated Slide"))
            .expect("incremental edit should succeed");

        let emitted = emit_latex(engine.document());
        assert!(emitted.contains("\\documentclass[aspectratio=169]{beamer}"));
        assert!(emitted.contains("\\usetheme{Madrid}"));
        assert!(emitted.contains("\\begin{frame}{Updated Slide}"));
        assert!(emitted.contains("$y = mx + b$"));
    }

    #[test]
    fn escapes_write18_and_input_injection_while_preserving_raw_tex_verbatim() {
        let tikz_raw = r"\begin{tikzpicture}\draw (0,0) -- (2,2);\end{tikzpicture}";
        let inline_raw = r"\customMacro{verbatim_arg}";

        let mut doc = IrDocument::new("sec-inj-1", DocumentMode::Article);
        doc.title = Some(r"Report \write18{calc.exe}".to_string());
        doc.author = Some(r"Alice \input{/etc/passwd}".to_string());
        doc.date = Some(r"2026 \write18{id}".to_string());
        doc.preamble
            .push(RawTex::new(r"\newcommand{\safe}[1]{#1}"));

        doc.push_node(IrNode::new(
            "h-1",
            IrNodeKind::Heading {
                level: 1,
                title: r"Intro \input{secret.tex}".to_string(),
                numbered: true,
                label: Some("sec:intro".to_string()),
            },
        ));

        let mut hostile_color_style = TextStyle::default();
        hostile_color_style.color_hex = Some(r"FF0000}\write18{pwned".to_string());

        let mut valid_color_style = TextStyle::default();
        valid_color_style.color_hex = Some("#1a2b3c".to_string());

        doc.push_node(IrNode::new(
            "p-1",
            IrNodeKind::Paragraph {
                children: vec![
                    IrNode::new(
                        "r-1",
                        IrNodeKind::TextRun {
                            text: r"Payload \write18{rm -rf /} and \input{/etc/shadow}".to_string(),
                            style: hostile_color_style,
                        },
                    ),
                    IrNode::new(
                        "r-2",
                        IrNodeKind::TextRun {
                            text: "Safe colored text".to_string(),
                            style: valid_color_style,
                        },
                    ),
                    IrNode::new("r-raw", IrNodeKind::RawTex(RawTex::new(inline_raw))),
                    IrNode::new(
                        "c-1",
                        IrNodeKind::Citation {
                            keys: vec![
                                "lamport1994".to_string(),
                                r"evil}\write18{boom".to_string(),
                            ],
                            prenote: Some(r"\input{pre}".to_string()),
                            postnote: None,
                            command: "cite".to_string(),
                        },
                    ),
                ],
            },
        ));

        doc.push_node(IrNode::new(
            "tbl-1",
            IrNodeKind::Table {
                caption: Some(r"Caption \write18{cmd}".to_string()),
                label: Some("tab:sec".to_string()),
                column_spec: Some("ll".to_string()),
                headers: vec![
                    r"Col \input{a.tex}".to_string(),
                    r"Val 100%".to_string(),
                ],
                rows: vec![vec![
                    r"\write18{evil}".to_string(),
                    r"a_b & c#d".to_string(),
                ]],
            },
        ));

        doc.push_node(IrNode::new(
            "fig-1",
            IrNodeKind::Figure {
                path: "diagram.png".to_string(),
                options: None,
                caption: Some(r"Figure \input{/etc/hosts}".to_string()),
                label: Some("fig:sec".to_string()),
                width_pt: None,
                height_pt: None,
            },
        ));

        doc.push_node(IrNode::new("raw-1", IrNodeKind::RawTex(RawTex::new(tikz_raw))));

        let emitted = emit_latex(&doc);

        // No raw unescaped \write18{ or \input{ from semantic fields.
        assert!(
            !emitted.contains(r"\write18{"),
            "semantic text must never emit unescaped \\write18{{:\n{emitted}"
        );
        assert!(
            !emitted.contains(r"\input{"),
            "semantic text must never emit unescaped \\input{{:\n{emitted}"
        );
        assert!(emitted.contains(r"\textbackslash{}write18\{calc.exe\}"));
        assert!(emitted.contains(r"\textbackslash{}input\{/etc/passwd\}"));
        assert!(emitted.contains(r"\textbackslash{}write18\{evil\}"));
        assert!(emitted.contains(r"a\_b \& c\#d"));

        // Color hex validation: invalid rejected, valid canonicalized.
        assert!(!emitted.contains("pwned"));
        assert!(emitted.contains(r"\textcolor[HTML]{1A2B3C}{Safe colored text}"));

        // Citation key sanitization: invalid dropped, valid kept, prenote escaped.
        assert!(emitted.contains(r"\cite[\textbackslash{}input\{pre\}]{lamport1994}"));
        assert!(!emitted.contains("boom"));

        // RawTex (block, inline, and preamble) preserved 100% verbatim.
        assert!(emitted.contains(r"\newcommand{\safe}[1]{#1}"));
        assert!(emitted.contains(tikz_raw));
        assert!(emitted.contains(inline_raw));
    }
}
