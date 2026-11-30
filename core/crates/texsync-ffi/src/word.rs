// SPDX-License-Identifier: Apache-2.0
use flatbuffers::{FlatBufferBuilder, WIPOffset};
use texsync_ir::{
    AcademicBlock, BibliographyEntry, BibliographyKind, CitationStyle, Document, DocumentTheme,
    FigureAlignment, FigureCrop, FigureVisual, FigureWrap, InvalidDelta, VisualGroup,
    VisualGroupStyle, VisualShape,
};

use super::{
    DocumentState, TsByteSlice, TsResultCode, change_response, finish_message, format_error, pdf,
    wire,
};

pub(super) fn dispatch(
    doc: &mut DocumentState,
    message: wire::Message<'_>,
) -> Result<Option<TsByteSlice>, TsResultCode> {
    let mut source = None;
    let document = &mut doc.document;
    if let Some(request) = message.payload_as_update_figure_placement() {
        revision(document, request.revision())?;
        let position = if request.use_page() {
            Some(pdf::figure_drop_anchor(
                doc,
                request.page(),
                request.x(),
                request.y(),
            )?)
        } else {
            (request.position() != u32::MAX).then_some(request.position() as usize)
        };
        let alignment = request
            .set_alignment()
            .then(|| match request.alignment() {
                wire::FigureAlignment::Left => Ok(FigureAlignment::Left),
                wire::FigureAlignment::Center => Ok(FigureAlignment::Center),
                wire::FigureAlignment::Right => Ok(FigureAlignment::Right),
                _ => Err(TsResultCode::InvalidArg),
            })
            .transpose()?;
        let asset = request.asset() as usize;
        let visual = request.visual().map(read_visual).transpose()?;
        update_visual(&mut doc.document, asset, position, alignment, visual)?;
    } else if let Some(request) = message.payload_as_group_visual_nodes() {
        revision(document, request.revision())?;
        let assets: Vec<_> = request
            .assets()
            .iter()
            .map(|index| index as usize)
            .collect();
        let style = (!request.ungroup())
            .then(|| group_style(request.style()))
            .transpose()?;
        document
            .group_visual_nodes(&assets, style)
            .map_err(invalid)?;
    } else if message.payload_as_read_word_page_settings().is_some() {
        let settings = document.word_page_settings();
        let mut builder = FlatBufferBuilder::new();
        let language = builder.create_string(&settings.language);
        let header = builder.create_string(&settings.header);
        let footer = builder.create_string(&settings.footer);
        let watermark = builder.create_string(&settings.watermark);
        let color = builder.create_string(&settings.color);
        let response = wire::WordPageSettings::create(
            &mut builder,
            &wire::WordPageSettingsArgs {
                landscape: settings.landscape,
                letter: settings.letter,
                margin_pt: settings.margin_pt,
                columns: settings.columns,
                language: Some(language),
                header: Some(header),
                footer: Some(footer),
                watermark: Some(watermark),
                color: Some(color),
                number_pages: settings.number_pages,
                number_lines: settings.number_lines,
            },
        );
        return Ok(Some(finish_message(
            builder,
            wire::Payload::WordPageSettings,
            response.as_union_value(),
        )));
    } else if let Some(request) = message.payload_as_update_word_page_settings() {
        revision(document, request.revision())?;
        let settings = request.settings();
        document
            .set_word_page_settings(texsync_ir::WordPageSettings {
                landscape: settings.landscape(),
                letter: settings.letter(),
                margin_pt: settings.margin_pt(),
                columns: settings.columns(),
                language: settings.language().unwrap_or_default().into(),
                header: settings.header().unwrap_or_default().into(),
                footer: settings.footer().unwrap_or_default().into(),
                watermark: settings.watermark().unwrap_or_default().into(),
                color: settings.color().unwrap_or_default().into(),
                number_pages: settings.number_pages(),
                number_lines: settings.number_lines(),
            })
            .map_err(invalid)?;
    } else if let Some(request) = message.payload_as_insert_word_shape() {
        revision(document, request.revision())?;
        let shape = read_shape(request.shape())?;
        let image = texsync_io::render_word_shape(shape).map_err(super::format_error)?;
        document
            .insert_word_shape(request.position() as usize, image, shape)
            .map_err(invalid)?;
    } else if let Some(request) = message.payload_as_update_word_table() {
        revision(document, request.revision())?;
        if request.rows().len() > 256 || request.rows().iter().any(|row| row.cells().len() > 16) {
            return Err(TsResultCode::InvalidArg);
        }
        let rows: Vec<Vec<String>> = request
            .rows()
            .iter()
            .map(|row| row.cells().iter().map(str::to_owned).collect())
            .collect();
        if request.asset() == u32::MAX {
            document
                .insert_academic(request.position() as usize, AcademicBlock::Table(rows))
                .map_err(invalid)?;
        } else {
            document
                .replace_word_table(request.asset() as usize, rows)
                .map_err(invalid)?;
        }
    } else if let Some(request) = message.payload_as_toggle_figure_caption() {
        revision(document, request.revision())?;
        let asset = request.asset() as usize;
        let mut visual = document
            .figure_visual(asset)
            .ok_or(TsResultCode::InvalidArg)?;
        visual.caption = request.enabled();
        update_visual(document, asset, None, None, Some(visual))?;
    } else if let Some(request) = message.payload_as_apply_document_theme() {
        revision(document, request.revision())?;
        let theme = match request.theme() {
            wire::DocumentTheme::Academic => DocumentTheme::Academic,
            wire::DocumentTheme::Ieee => DocumentTheme::Ieee,
            wire::DocumentTheme::ModernSans => DocumentTheme::ModernSans,
            wire::DocumentTheme::Thesis => DocumentTheme::Thesis,
            wire::DocumentTheme::Executive => DocumentTheme::Executive,
            _ => return Err(TsResultCode::InvalidArg),
        };
        source = request
            .source()
            .map(|source| {
                texsync_io::apply_theme_to_source(source, theme).ok_or(TsResultCode::InvalidArg)
            })
            .transpose()?;
        document.apply_document_theme(theme).map_err(invalid)?;
    } else if let Some(request) = message.payload_as_read_bibliography() {
        let mut entries = document.bibliography();
        if let Some(project) = citation_project(
            request.source(),
            request.project_root(),
            request.source_file(),
        ) {
            let mut keys: std::collections::BTreeSet<_> =
                entries.iter().map(|entry| entry.key.clone()).collect();
            entries.extend(
                project
                    .bibliography()
                    .into_iter()
                    .filter(|entry| keys.insert(entry.key.clone())),
            );
        }
        return Ok(Some(write_entries(
            entries,
            document.citation_style(),
            None,
        )));
    } else if let Some(request) = message.payload_as_parse_bibtex() {
        let (entries, error) = match texsync_io::parse_bibtex(request.text()) {
            Ok(entries) => (entries, None),
            Err(error) => (Vec::new(), Some(error)),
        };
        return Ok(Some(write_entries(
            entries,
            document.citation_style(),
            error,
        )));
    } else if let Some(request) = message.payload_as_save_citation_entry() {
        revision(document, request.revision())?;
        let entry = read_entry(request.entry())?;
        if let Some(project) = citation_project(
            request.source(),
            request.project_root(),
            request.source_file(),
        ) && project
            .bibliography()
            .iter()
            .any(|item| item.key == entry.key)
        {
            source = Some(
                project
                    .rewrite(&entry.key, Some(&entry.key), true, Some(&entry))
                    .map_err(format_error)?,
            );
        } else {
            document.save_bibliography_entry(entry).map_err(invalid)?;
        }
    } else if let Some(request) = message.payload_as_rename_citation_key() {
        revision(document, request.revision())?;
        let details = request.details().map(read_entry).transpose()?;
        if let Some(project) = citation_project(
            request.source(),
            request.project_root(),
            request.source_file(),
        ) {
            let old = request.old_key();
            let new = request.new_key();
            let library = project.bibliography();
            if old == new
                || !BibliographyEntry::valid_key(new)
                || library.iter().any(|entry| entry.key == new)
                || document.bibliography_entry(new).is_some()
            {
                return Err(TsResultCode::InvalidArg);
            }
            let mut next = document.fork();
            if document.bibliography_entry(old).is_some() {
                next.rename_citation_entry(old, new, details.clone())
                    .map_err(invalid)?;
            } else if !library.iter().any(|entry| entry.key == old) {
                return Err(TsResultCode::InvalidArg);
            }
            source = Some(
                project
                    .rewrite(old, Some(new), true, details.as_ref())
                    .map_err(format_error)?,
            );
            *document = next;
        } else {
            document
                .rename_citation_entry(request.old_key(), request.new_key(), details)
                .map_err(invalid)?;
        }
    } else if let Some(request) = message.payload_as_delete_citation_entry() {
        revision(document, request.revision())?;
        if let Some(project) = citation_project(
            request.source(),
            request.project_root(),
            request.source_file(),
        ) {
            let key = request.key();
            let replacement = request.replacement();
            let library = project.bibliography();
            let contains = |key| library.iter().any(|entry| entry.key == key);
            if replacement.is_some_and(|new| {
                new == key || (!contains(new) && document.bibliography_entry(new).is_none())
            }) {
                return Err(TsResultCode::InvalidArg);
            }
            let mut next = document.fork();
            if document.bibliography_entry(key).is_some() {
                if let Some(entry) =
                    replacement.and_then(|new| library.iter().find(|entry| entry.key == new))
                    && next.bibliography_entry(&entry.key).is_none()
                {
                    next.save_bibliography_entry(entry.clone())
                        .map_err(invalid)?;
                }
                next.delete_or_replace_citation(key, replacement)
                    .map_err(invalid)?;
            } else if !contains(key) {
                return Err(TsResultCode::InvalidArg);
            }
            source = Some(
                project
                    .rewrite(key, replacement, false, None)
                    .map_err(format_error)?,
            );
            *document = next;
        } else {
            document
                .delete_or_replace_citation(request.key(), request.replacement())
                .map_err(invalid)?;
        }
    } else if let Some(request) = message.payload_as_insert_citation_reference() {
        revision(document, request.revision())?;
        let key = request.key();
        if let Some(text) = request.source() {
            let external =
                citation_project(Some(text), request.project_root(), request.source_file())
                    .is_some_and(|project| {
                        project
                            .bibliography()
                            .into_iter()
                            .any(|entry| entry.key == key)
                    });
            source = Some(
                if external {
                    texsync_io::insert_external_citation(text, request.position() as usize, key)
                } else {
                    let entry = document
                        .bibliography_entry(key)
                        .ok_or(TsResultCode::InvalidArg)?;
                    texsync_io::insert_citation_reference(
                        text,
                        request.position() as usize,
                        &entry,
                        document.citation_style(),
                    )
                }
                .ok_or(TsResultCode::InvalidArg)?,
            );
        } else {
            document
                .insert_citation_reference(request.position() as usize, key)
                .map_err(invalid)?;
        }
    } else if let Some(request) = message.payload_as_query_citation_usages() {
        let generated;
        let project = if let Some(source) = request.source() {
            citation_project(Some(source), request.project_root(), request.source_file()).unwrap()
        } else {
            generated = texsync_io::latex_source(document);
            texsync_io::CitationProject::read(&generated, None, None)
        };
        let mut builder = FlatBufferBuilder::new();
        let usages: Vec<_> = project
            .usages(request.key())
            .into_iter()
            .map(|(file, span, line)| {
                let file = builder.create_string(&file);
                wire::CitationUsage::create(
                    &mut builder,
                    &wire::CitationUsageArgs {
                        start: span.start as u32,
                        end: span.end as u32,
                        line,
                        file: Some(file),
                    },
                )
            })
            .collect();
        let usages = builder.create_vector(&usages);
        let response = wire::CitationUsages::create(
            &mut builder,
            &wire::CitationUsagesArgs {
                usages: Some(usages),
            },
        );
        return Ok(Some(finish_message(
            builder,
            wire::Payload::CitationUsages,
            response.as_union_value(),
        )));
    } else if let Some(request) = message.payload_as_format_citation_preview() {
        let entry = read_entry(request.entry())?;
        let (inline, bibliography) = texsync_io::citation_preview(
            &entry,
            citation_style(request.style())?,
            request.number() as usize,
        );
        let mut builder = FlatBufferBuilder::new();
        let inline_text = builder.create_string(&inline);
        let bibliography = builder.create_string(&bibliography);
        let response = wire::CitationPreview::create(
            &mut builder,
            &wire::CitationPreviewArgs {
                inline_text: Some(inline_text),
                bibliography: Some(bibliography),
            },
        );
        return Ok(Some(finish_message(
            builder,
            wire::Payload::CitationPreview,
            response.as_union_value(),
        )));
    } else if let Some(request) = message.payload_as_set_citation_style() {
        revision(document, request.revision())?;
        document
            .set_citation_style(citation_style(request.style())?)
            .map_err(invalid)?;
    } else {
        return Ok(None);
    }
    Ok(Some(change_response(
        &doc.document,
        source.as_deref(),
        None,
        None,
    )))
}

fn citation_project(
    source: Option<&str>,
    root: Option<&str>,
    file: Option<&str>,
) -> Option<texsync_io::CitationProject> {
    source.map(|source| {
        texsync_io::CitationProject::read(
            source,
            root.map(std::path::Path::new),
            file.map(std::path::Path::new),
        )
    })
}

pub(super) fn update_visual(
    document: &mut Document,
    index: usize,
    position: Option<usize>,
    alignment: Option<FigureAlignment>,
    visual: Option<FigureVisual>,
) -> Result<(), TsResultCode> {
    if let Some(crop) = visual.as_ref().and_then(|visual| visual.crop) {
        let Some(AcademicBlock::Figure { bytes, .. }) =
            document.academic().get(index).map(|item| &item.block)
        else {
            return Err(TsResultCode::InvalidArg);
        };
        if !texsync_io::valid_trim(bytes, crop) {
            return Err(TsResultCode::InvalidArg);
        }
    }
    document
        .update_figure_placement(index, position, alignment, visual)
        .map_err(invalid)
}

fn revision(document: &Document, revision: u64) -> Result<(), TsResultCode> {
    if revision == document.revision() {
        Ok(())
    } else {
        Err(TsResultCode::StaleRevision)
    }
}
fn invalid(_: InvalidDelta) -> TsResultCode {
    TsResultCode::InvalidAcademicContent
}

fn read_shape(value: wire::WordShape) -> Result<VisualShape, TsResultCode> {
    match value {
        wire::WordShape::None => Ok(VisualShape::None),
        wire::WordShape::Rectangle => Ok(VisualShape::Rectangle),
        wire::WordShape::Ellipse => Ok(VisualShape::Ellipse),
        wire::WordShape::Triangle => Ok(VisualShape::Triangle),
        _ => Err(TsResultCode::InvalidArg),
    }
}

fn read_visual(entry: wire::FigureVisual<'_>) -> Result<FigureVisual, TsResultCode> {
    let wrap = match entry.wrap() {
        wire::FigureWrap::Inline => FigureWrap::Inline,
        wire::FigureWrap::Square => FigureWrap::Square,
        wire::FigureWrap::Tight => FigureWrap::Tight,
        wire::FigureWrap::TopAndBottom => FigureWrap::TopAndBottom,
        wire::FigureWrap::BehindText => FigureWrap::BehindText,
        wire::FigureWrap::InFrontOfText => FigureWrap::InFrontOfText,
        _ => return Err(TsResultCode::InvalidArg),
    };
    let crop = entry.crop().map(|rect| FigureCrop {
        left: rect.left(),
        top: rect.top(),
        right: rect.right(),
        bottom: rect.bottom(),
    });
    let group = entry
        .group_id()
        .map(|id| {
            Ok(VisualGroup {
                id: id.into(),
                style: group_style(entry.group_style())?,
            })
        })
        .transpose()?;
    Ok(FigureVisual {
        wrap,
        width_percent: entry.width_percent(),
        crop,
        caption: entry.caption(),
        rotation: entry.rotation(),
        layer: entry.layer(),
        frame: entry.frame(),
        x_pt: entry.x_pt(),
        y_pt: entry.y_pt(),
        group,
        shape: read_shape(entry.shape())?,
    })
}

pub(super) fn write_visual<'a>(
    builder: &mut FlatBufferBuilder<'a>,
    value: &FigureVisual,
) -> WIPOffset<wire::FigureVisual<'a>> {
    let wrap = match value.wrap {
        FigureWrap::Inline => wire::FigureWrap::Inline,
        FigureWrap::Square => wire::FigureWrap::Square,
        FigureWrap::Tight => wire::FigureWrap::Tight,
        FigureWrap::TopAndBottom => wire::FigureWrap::TopAndBottom,
        FigureWrap::BehindText => wire::FigureWrap::BehindText,
        FigureWrap::InFrontOfText => wire::FigureWrap::InFrontOfText,
    };
    let group_id = value
        .group
        .as_ref()
        .map(|group| builder.create_string(&group.id));
    let group_style = match value
        .group
        .as_ref()
        .map(|group| group.style)
        .unwrap_or_default()
    {
        VisualGroupStyle::Subfigure => wire::VisualGroupStyle::Subfigure,
        VisualGroupStyle::Minipage => wire::VisualGroupStyle::Minipage,
        VisualGroupStyle::Overlay => wire::VisualGroupStyle::Overlay,
    };
    let crop = value
        .crop
        .map(|rect| wire::CropRect::new(rect.left, rect.top, rect.right, rect.bottom));
    let shape = match value.shape {
        VisualShape::None => wire::WordShape::None,
        VisualShape::Rectangle => wire::WordShape::Rectangle,
        VisualShape::Ellipse => wire::WordShape::Ellipse,
        VisualShape::Triangle => wire::WordShape::Triangle,
    };
    wire::FigureVisual::create(
        builder,
        &wire::FigureVisualArgs {
            wrap,
            width_percent: value.width_percent,
            crop: crop.as_ref(),
            caption: value.caption,
            rotation: value.rotation,
            layer: value.layer,
            frame: value.frame,
            x_pt: value.x_pt,
            y_pt: value.y_pt,
            group_id,
            group_style,
            shape,
        },
    )
}

fn group_style(value: wire::VisualGroupStyle) -> Result<VisualGroupStyle, TsResultCode> {
    match value {
        wire::VisualGroupStyle::Subfigure => Ok(VisualGroupStyle::Subfigure),
        wire::VisualGroupStyle::Minipage => Ok(VisualGroupStyle::Minipage),
        wire::VisualGroupStyle::Overlay => Ok(VisualGroupStyle::Overlay),
        _ => Err(TsResultCode::InvalidArg),
    }
}

fn citation_style(value: wire::CitationStyle) -> Result<CitationStyle, TsResultCode> {
    match value {
        wire::CitationStyle::Apa => Ok(CitationStyle::Apa),
        wire::CitationStyle::Ieee => Ok(CitationStyle::Ieee),
        wire::CitationStyle::Bibtex => Ok(CitationStyle::Bibtex),
        _ => Err(TsResultCode::InvalidArg),
    }
}

fn read_entry(entry: wire::BibliographyEntry<'_>) -> Result<BibliographyEntry, TsResultCode> {
    let kind = match entry.kind() {
        wire::BibliographyKind::Article => BibliographyKind::Article,
        wire::BibliographyKind::Book => BibliographyKind::Book,
        wire::BibliographyKind::Conference => BibliographyKind::Conference,
        wire::BibliographyKind::Online => BibliographyKind::Online,
        _ => return Err(TsResultCode::InvalidArg),
    };
    Ok(BibliographyEntry {
        kind,
        key: entry.key().into(),
        title: entry.title().into(),
        author: entry.author().unwrap_or_default().into(),
        year: entry.year().unwrap_or_default().into(),
        publication: entry.publication().unwrap_or_default().into(),
        doi: entry.doi().unwrap_or_default().into(),
        url: entry.url().unwrap_or_default().into(),
    })
}

fn write_entries(
    entries: Vec<BibliographyEntry>,
    style: CitationStyle,
    error: Option<&str>,
) -> TsByteSlice {
    let mut builder = FlatBufferBuilder::new();
    let entries: Vec<_> = entries
        .into_iter()
        .map(|entry| {
            let key = builder.create_string(&entry.key);
            let title = builder.create_string(&entry.title);
            let author = builder.create_string(&entry.author);
            let year = builder.create_string(&entry.year);
            let publication = builder.create_string(&entry.publication);
            let doi = builder.create_string(&entry.doi);
            let url = builder.create_string(&entry.url);
            let kind = match entry.kind {
                BibliographyKind::Article => wire::BibliographyKind::Article,
                BibliographyKind::Book => wire::BibliographyKind::Book,
                BibliographyKind::Conference => wire::BibliographyKind::Conference,
                BibliographyKind::Online => wire::BibliographyKind::Online,
            };
            wire::BibliographyEntry::create(
                &mut builder,
                &wire::BibliographyEntryArgs {
                    key: Some(key),
                    title: Some(title),
                    author: Some(author),
                    year: Some(year),
                    publication: Some(publication),
                    doi: Some(doi),
                    url: Some(url),
                    kind,
                },
            )
        })
        .collect();
    let style = match style {
        CitationStyle::Apa => wire::CitationStyle::Apa,
        CitationStyle::Ieee => wire::CitationStyle::Ieee,
        CitationStyle::Bibtex => wire::CitationStyle::Bibtex,
    };
    let entries = builder.create_vector(&entries);
    let error = error.map(|text| builder.create_string(text));
    let response = wire::BibliographyList::create(
        &mut builder,
        &wire::BibliographyListArgs {
            entries: Some(entries),
            style,
            error,
        },
    );
    finish_message(
        builder,
        wire::Payload::BibliographyList,
        response.as_union_value(),
    )
}
