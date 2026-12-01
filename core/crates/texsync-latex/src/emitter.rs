// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

//! Lossless LaTeX emitter converting an [`IrDocument`] back into `.tex` source.
//!
//! All [`texsync_ir::RawTex`] nodes and verbatim preamble entries are emitted
//! byte-for-byte without escaping or rewriting.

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

    // 3. Standard document metadata
    if let Some(title) = &doc.title {
        out.push_str("\\title{");
        out.push_str(title);
        out.push_str("}\n");
    }
    if let Some(author) = &doc.author {
        out.push_str("\\author{");
        out.push_str(author);
        out.push_str("}\n");
    }
    if let Some(date) = &doc.date {
        out.push_str("\\date{");
        out.push_str(date);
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
            out.push_str(title);
            out.push('}');
            if let Some(lbl) = label {
                out.push_str("\\label{");
                out.push_str(lbl);
                out.push('}');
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
                out.push_str(t);
                out.push('}');
                if let Some(st) = subtitle {
                    out.push('{');
                    out.push_str(st);
                    out.push('}');
                }
            }
            out.push('\n');
            if title.is_none() {
                if let Some(st) = subtitle {
                    out.push_str("\\framesubtitle{");
                    out.push_str(st);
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
                    out.push_str("\\label{");
                    out.push_str(lbl);
                    out.push_str("}\n");
                }
                out.push_str("\\end{");
                out.push_str(env);
                out.push_str("}\n");
            } else if *numbered {
                out.push_str("\\begin{equation}\n");
                out.push_str(tex);
                out.push('\n');
                if let Some(lbl) = label {
                    out.push_str("\\label{");
                    out.push_str(lbl);
                    out.push_str("}\n");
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
                    out.push_str(cap);
                    out.push_str("}\n");
                }
                if let Some(lbl) = label {
                    out.push_str("\\label{");
                    out.push_str(lbl);
                    out.push_str("}\n");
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
                out.push_str(cap);
                out.push_str("}\n");
            }
            if let Some(lbl) = label {
                out.push_str("\\label{");
                out.push_str(lbl);
                out.push_str("}\n");
            }
            let spec = column_spec.clone().unwrap_or_else(|| {
                let cols = headers
                    .len()
                    .max(rows.first().map_or(1, Vec::len));
                "l".repeat(cols)
            });
            out.push_str("\\begin{tabular}{");
            out.push_str(&spec);
            out.push_str("}\n\\hline\n");
            if !headers.is_empty() {
                out.push_str(&headers.join(" & "));
                out.push_str(" \\\\\n\\hline\n");
            }
            for row in rows {
                out.push_str(&row.join(" & "));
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
            // Verbatim lossless passthrough.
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
            // Verbatim lossless passthrough inline.
            out.push_str(&raw.source);
        }
        _ => emit_block_node(node, out),
    }
}

fn emit_styled_text(text: &str, style: &TextStyle, out: &mut String) {
    let mut wrapped = text.to_string();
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
        wrapped = format!("\\textcolor[HTML]{{{hex}}}{{{wrapped}}}");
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
    out.push('\\');
    out.push_str(if command.is_empty() { "cite" } else { command });
    if let Some(pre) = prenote {
        out.push('[');
        out.push_str(pre);
        out.push(']');
    }
    if let Some(post) = postnote {
        out.push('[');
        out.push_str(post);
        out.push(']');
    }
    out.push('{');
    out.push_str(&keys.join(","));
    out.push('}');
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::incremental::{IncrementalLatexEngine, TextEdit};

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
                IrNodeKind::RawTex(r) if r.source.contains("tikzpicture") => Some(r.source.as_str()),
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
}
