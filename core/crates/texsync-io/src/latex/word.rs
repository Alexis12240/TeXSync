// SPDX-License-Identifier: Apache-2.0
use std::fmt::Write;

use texsync_ir::{
    AcademicBlock, Document, DocumentTheme, FigureAlignment, FigureFormat, FigureVisual,
    FigureWrap, VisualGroupStyle, VisualShape,
};

use super::{PREAMBLE, escape, figure_alignment, figure_name};

const THEME_START: &str = "% TeXSync document theme\n";
const THEME_END: &str = "% End TeXSync document theme\n";

pub fn apply_theme_to_source(source: &str, theme: DocumentTheme) -> Option<String> {
    let begin = super::syntax::commands(source)
        .into_iter()
        .find(|command| {
            command.name == "begin"
                && super::syntax::environment(source, command) == Some("document")
        })?;
    let block = match theme {
        DocumentTheme::Academic => "",
        DocumentTheme::Ieee => "\\AtBeginDocument{\\twocolumn}\n",
        DocumentTheme::ModernSans => "\\renewcommand{\\familydefault}{\\sfdefault}\n",
        DocumentTheme::Thesis => "\\setlength{\\parindent}{2em}\n\\setlength{\\parskip}{.4em}\n",
        DocumentTheme::Executive => "\\setlength{\\parindent}{0pt}\n\\setlength{\\parskip}{.8em}\n",
    };
    let patch = if block.is_empty() {
        String::new()
    } else {
        format!("{THEME_START}{block}{THEME_END}")
    };
    let start = source[..begin.span.start].find(THEME_START);
    let mut edited = source.to_owned();
    if let Some(at) = start {
        let end = at + source[at..begin.span.start].find(THEME_END)? + THEME_END.len();
        edited.replace_range(at..end, &patch);
    } else if !patch.is_empty() {
        edited.insert_str(begin.span.start, &patch);
    }
    Some(edited)
}

pub(super) fn preamble(document: &Document) -> String {
    let mut source = match document.document_theme() {
        DocumentTheme::Thesis => PREAMBLE.replacen("{article}", "{report}", 1),
        _ => PREAMBLE.to_owned(),
    };
    let visual = document
        .academic()
        .iter()
        .filter_map(|item| item.visual.as_ref())
        .collect::<Vec<_>>();
    for (package, present) in [
        (
            "wrapfig",
            visual
                .iter()
                .any(|v| matches!(v.wrap, FigureWrap::Square | FigureWrap::Tight)),
        ),
        (
            "caption",
            visual
                .iter()
                .any(|v| v.caption && v.wrap != FigureWrap::TopAndBottom),
        ),
        (
            "subcaption",
            visual.iter().any(|v| {
                v.group
                    .as_ref()
                    .is_some_and(|g| g.style == VisualGroupStyle::Subfigure)
            }),
        ),
        (
            "tikz",
            visual.iter().any(|v| {
                matches!(v.wrap, FigureWrap::BehindText | FigureWrap::InFrontOfText)
                    || v.shape != VisualShape::None
                    || v.group
                        .as_ref()
                        .is_some_and(|g| g.style == VisualGroupStyle::Overlay)
            }),
        ),
    ] {
        if present {
            let at = source
                .find(r"\begin{document}")
                .expect("generated begin document");
            source.insert_str(at, &format!("\\usepackage{{{package}}}\n"));
        }
    }
    let settings = document.word_page_settings();
    if settings != texsync_ir::WordPageSettings::default() {
        let paper = if settings.letter {
            "letterpaper"
        } else {
            "a4paper"
        };
        let orientation = if settings.landscape {
            "landscape"
        } else {
            "portrait"
        };
        let geometry = format!(
            "\\usepackage[{paper},{orientation},margin={}pt]{{geometry}}",
            settings.margin_pt
        );
        source = source.replacen(r"\usepackage[margin=2.5cm]{geometry}", &geometry, 1);
        let mut settings_source = String::new();
        if settings.columns > 1 {
            let _ = writeln!(
                settings_source,
                "\\usepackage{{multicol}}\\AtBeginDocument{{\\begin{{multicols}}{{{}}}}}\\AtEndDocument{{\\end{{multicols}}}}",
                settings.columns
            );
        }
        if !settings.language.is_empty() {
            let language = if settings.language.starts_with("es") {
                "spanish"
            } else {
                "english"
            };
            let _ = writeln!(settings_source, "\\usepackage[{language}]{{babel}}");
        }
        if !settings.header.is_empty() || !settings.footer.is_empty() || settings.number_pages {
            settings_source
                .push_str("\\usepackage{fancyhdr}\\pagestyle{fancy}\\fancyhf{}\n\\fancyhead[C]{");
            escape(&mut settings_source, &settings.header);
            settings_source.push_str("}\\fancyfoot[C]{");
            escape(&mut settings_source, &settings.footer);
            if settings.number_pages {
                settings_source.push_str("\\quad\\thepage");
            }
            settings_source.push_str("}\n");
        }
        if !settings.watermark.is_empty() {
            settings_source.push_str("\\usepackage{draftwatermark}\\SetWatermarkText{");
            escape(&mut settings_source, &settings.watermark);
            settings_source.push_str("}\n");
        }
        if !settings.color.is_empty() {
            let _ = writeln!(
                settings_source,
                "\\usepackage{{xcolor}}\\definecolor{{texsyncpaper}}{{HTML}}{{{}}}\\pagecolor{{texsyncpaper}}",
                settings.color
            );
        }
        if settings.number_lines {
            settings_source.push_str("\\usepackage{lineno}\\AtBeginDocument{\\linenumbers}\n");
        }
        let at = source
            .find(r"\begin{document}")
            .expect("generated begin document");
        source.insert_str(at, &settings_source);
    }
    let mut authoring = String::new();
    super::word_authoring::Authoring::new(document).preamble(&mut authoring);
    if !authoring.is_empty() {
        let at = source
            .find(r"\begin{document}")
            .expect("generated begin document");
        source.insert_str(at, &authoring);
    }
    apply_theme_to_source(&source, document.document_theme()).unwrap_or(source)
}

pub(super) fn write_figure(
    out: &mut String,
    name: &str,
    caption: &str,
    align: FigureAlignment,
    visual: &FigureVisual,
    format: Option<&FigureFormat>,
) {
    let width = format!("{:.2}\\textwidth", f32::from(visual.width_percent) / 100.);
    match visual.wrap {
        FigureWrap::TopAndBottom => {
            let placement = format.map_or_else(
                || "htbp".to_owned(),
                |format| {
                    let mut placement = if format.relax_layout_limits {
                        "!".to_owned()
                    } else {
                        String::new()
                    };
                    use texsync_ir::FigurePlacement::{Bottom, FloatPage, Here, Top};
                    placement.extend(format.placement.iter().map(|value| match value {
                        Here => 'h',
                        Top => 't',
                        Bottom => 'b',
                        FloatPage => 'p',
                    }));
                    placement
                },
            );
            let _ = writeln!(
                out,
                "\n\n\\begin{{figure}}[{placement}]\n{}",
                figure_alignment(align)
            );
            image(out, name, &width, visual);
            write_caption(out, caption, visual.caption, "caption");
            out.push_str("\\end{figure}\n\n");
        }
        FigureWrap::Square | FigureWrap::Tight => {
            let side = if align == FigureAlignment::Right {
                'r'
            } else {
                'l'
            };
            let _ = writeln!(
                out,
                "\n\\begin{{wrapfigure}}{{{side}}}{{{width}}}\\centering"
            );
            if visual.wrap == FigureWrap::Tight {
                out.push_str("\\setlength{\\intextsep}{0pt}\n");
            }
            image(out, name, r"\linewidth", visual);
            write_caption(out, caption, visual.caption, "caption");
            out.push_str("\\end{wrapfigure}\n");
        }
        FigureWrap::Inline => {
            let _ = writeln!(
                out,
                "\\begin{{minipage}}{{{width}}}\n{}",
                figure_alignment(align)
            );
            image(out, name, r"\linewidth", visual);
            write_caption(out, caption, visual.caption, "captionof{figure}");
            out.push_str("\\end{minipage}\n");
        }
        FigureWrap::BehindText | FigureWrap::InFrontOfText => {
            if visual.wrap == FigureWrap::BehindText {
                out.push_str("\\AddToHookNext{shipout/background}{");
            }
            out.push_str("\\begin{tikzpicture}[remember picture,overlay]\n");
            overlay_image(out, name, &width, visual);
            out.push_str("\\end{tikzpicture}");
            if visual.wrap == FigureWrap::BehindText {
                out.push('}');
            }
            out.push('\n');
            write_caption(out, caption, visual.caption, "captionof{figure}");
        }
    }
}

fn image(out: &mut String, name: &str, width: &str, visual: &FigureVisual) {
    if visual.shape != VisualShape::None {
        write_shape(out, width, visual.shape, visual.rotation);
        return;
    }
    let _ = write!(out, "\\includegraphics[width={width}");
    if let Some(crop) = visual.crop {
        let _ = write!(
            out,
            ",trim={{{}bp {}bp {}bp {}bp}},clip",
            crop.left, crop.bottom, crop.right, crop.top
        );
    }
    if visual.rotation != 0 {
        let _ = write!(out, ",angle={}", visual.rotation);
    }
    let _ = write!(out, "]{{{name}}}");
}

fn write_shape(out: &mut String, width: &str, shape: VisualShape, rotation: i16) {
    let geometry = match shape {
        VisualShape::None => return,
        VisualShape::Rectangle => "(0,0) rectangle (1,.57)",
        VisualShape::Ellipse => "(.5,.285) ellipse (.5 and .285)",
        VisualShape::Triangle => "(0,0) -- (1,0) -- (.5,.57) -- cycle",
    };
    let _ = write!(
        out,
        "\\resizebox{{{width}}}{{!}}{{\\tikz[rotate={rotation}]\\fill[blue!67] {geometry};}}"
    );
}

fn write_caption(out: &mut String, caption: &str, enabled: bool, command: &str) {
    out.push('\n');
    if enabled {
        let _ = write!(out, "\\{command}{{");
        escape(out, caption);
        out.push_str("}\n");
    }
}

fn overlay_image(out: &mut String, name: &str, width: &str, visual: &FigureVisual) {
    let _ = write!(
        out,
        "\\node[anchor=north west,inner sep=0pt] at ([xshift={}pt,yshift={}pt]current page.north west){{",
        visual.x_pt,
        -i32::from(visual.y_pt)
    );
    image(out, name, width, visual);
    out.push_str("};\n");
}

pub(super) fn write_group(
    document: &Document,
    members: &[usize],
    out: &mut String,
    style: VisualGroupStyle,
    visit: &mut impl FnMut(usize, std::ops::Range<usize>),
) {
    open_group(out, style);
    let max_width = (98 / members.len()).max(1) as u8;
    for &member in members {
        let start = out.len();
        write_group_member(document, member, out, style, max_width);
        visit(member, start..out.len());
    }
    close_group(out, style);
}

fn open_group(out: &mut String, style: VisualGroupStyle) {
    out.push_str(match style {
        VisualGroupStyle::Subfigure => "\n\\begin{figure}[htbp]\\centering\n",
        VisualGroupStyle::Minipage => "\n\\par\\noindent\n",
        VisualGroupStyle::Overlay => "\n\\begin{tikzpicture}[remember picture,overlay]\n",
    });
}

fn close_group(out: &mut String, style: VisualGroupStyle) {
    out.push_str(match style {
        VisualGroupStyle::Subfigure => "\\end{figure}\n\n",
        VisualGroupStyle::Minipage => "\\par\n\n",
        VisualGroupStyle::Overlay => "\\end{tikzpicture}\n\n",
    });
}

fn write_group_member(
    document: &Document,
    index: usize,
    out: &mut String,
    style: VisualGroupStyle,
    max_width: u8,
) {
    if let AcademicBlock::Figure {
        bytes,
        format,
        caption,
        ..
    } = &document.academic()[index].block
        && let Some(visual) = document.figure_visual(index)
    {
        let name = figure_name(index, bytes, format.as_ref());
        let width = format!(
            "{:.2}\\textwidth",
            f32::from(visual.width_percent.min(max_width)) / 100.
        );
        if style == VisualGroupStyle::Overlay {
            overlay_image(out, &name, &width, &visual);
        } else {
            let env = if style == VisualGroupStyle::Subfigure {
                "subfigure"
            } else {
                "minipage"
            };
            let _ = writeln!(out, "\\begin{{{env}}}{{{width}}}\\centering");
            image(out, &name, r"\linewidth", &visual);
            write_caption(
                out,
                caption,
                visual.caption,
                if style == VisualGroupStyle::Subfigure {
                    "caption"
                } else {
                    "captionof{figure}"
                },
            );
            let _ = writeln!(out, "\\end{{{env}}}\\hfill");
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use texsync_ir::{BibliographyEntry, BibliographyKind, FigureCrop, FigurePlacement};

    #[test]
    fn placement_crop_caption_and_group_survive_snapshot_and_source_round_trip() {
        let mut document = Document::default();
        document.set_text("Un párrafo.\n\nOtro párrafo.");
        let bytes = crate::render_word_shape(VisualShape::Rectangle).unwrap();
        for name in ["Esquema real.png", "Icono real.png"] {
            document
                .insert_academic(
                    0,
                    AcademicBlock::Figure {
                        caption: String::new(),
                        bytes: bytes.clone(),
                        alignment: FigureAlignment::Center,
                        format: Some(FigureFormat {
                            filename: name.into(),
                            width_percent: 65,
                            placement: vec![FigurePlacement::Here],
                            relax_layout_limits: false,
                            preserve_filename: true,
                        }),
                    },
                )
                .unwrap();
        }
        let visual = FigureVisual {
            wrap: FigureWrap::Square,
            crop: Some(FigureCrop {
                left: 4,
                top: 5,
                right: 8,
                bottom: 9,
            }),
            caption: true,
            ..FigureVisual::default()
        };
        document
            .update_figure_placement(
                0,
                Some(12),
                Some(FigureAlignment::Right),
                Some(visual.clone()),
            )
            .unwrap();
        let source = super::super::latex_source(&document);
        assert!(source.contains("\\begin{wrapfigure}{r}{0.65\\textwidth}"));
        assert!(source.contains("trim={4bp 9bp 8bp 5bp},clip]{figuras/Esquema real.png}"));
        assert!(source.contains("\\caption{}"));
        super::super::apply_latex(&mut document, &source).unwrap();
        document
            .group_visual_nodes(&[0, 1], Some(VisualGroupStyle::Subfigure))
            .unwrap();
        let grouped = super::super::latex_source(&document);
        assert_eq!(grouped.matches("\\begin{subfigure}").count(), 2);
        super::super::apply_latex(&mut document, &grouped).unwrap();
        let mut restored = Document::default();
        restored.restore(&document.snapshot()).unwrap();
        assert_eq!(super::super::latex_source(&restored), grouped);
        restored.group_visual_nodes(&[0, 1], None).unwrap();
        restored
            .update_figure_placement(
                0,
                None,
                None,
                Some(FigureVisual {
                    crop: None,
                    ..visual
                }),
            )
            .unwrap();
        assert!(!super::super::latex_source(&restored).contains("trim={"));
    }

    #[test]
    fn citation_renames_and_replaces_native_references_after_reload() {
        let mut document = Document::default();
        let first = BibliographyEntry {
            key: "old".into(),
            kind: BibliographyKind::Article,
            author: "Díaz, Ana".into(),
            title: "Un resultado".into(),
            year: "2026".into(),
            publication: String::new(),
            doi: String::new(),
            url: String::new(),
        };
        let replacement = BibliographyEntry {
            key: "alternate".into(),
            ..first.clone()
        };
        document.save_bibliography_entry(first).unwrap();
        document.save_bibliography_entry(replacement).unwrap();
        document.insert_citation_reference(0, "old").unwrap();
        document.rename_citation_key("old", "new").unwrap();
        assert!(super::super::latex_source(&document).contains("\\cite{new}"));
        let mut restored = Document::default();
        restored.restore(&document.snapshot()).unwrap();
        restored
            .delete_or_replace_citation("new", Some("alternate"))
            .unwrap();
        assert!(super::super::latex_source(&restored).contains("\\cite{alternate}"));
        restored
            .delete_or_replace_citation("alternate", None)
            .unwrap();
        assert!(restored.academic().is_empty());
        assert!(restored.bibliography().is_empty());
    }
}
