use std::fs::File;
use std::io::Read;

use flatbuffers::FlatBufferBuilder;
use texsync_ir::{AcademicBlock, Document, Formula, MAX_IMAGE_BYTES};

use super::{Path, TsByteSlice, TsResultCode, finish_message, format_error, wire};

pub(super) fn insert(
    document: &mut Document,
    input: wire::InsertAcademic<'_>,
) -> Result<(), TsResultCode> {
    let primary = input.primary().trim().to_owned();
    let block = match input.kind() {
        wire::AcademicKind::Figure => {
            let bytes = if let Some(image) = input.image() {
                if input.path().is_some() || image.len() > MAX_IMAGE_BYTES {
                    return Err(TsResultCode::InvalidArg);
                }
                image.bytes().to_vec()
            } else {
                let path = Path::new(input.path().ok_or(TsResultCode::InvalidArg)?);
                if !path.is_absolute() {
                    return Err(TsResultCode::InvalidArg);
                }
                let file = File::open(path).map_err(format_error)?;
                let mut bytes = Vec::new();
                file.take((MAX_IMAGE_BYTES + 1) as u64)
                    .read_to_end(&mut bytes)
                    .map_err(format_error)?;
                bytes
            };
            AcademicBlock::Figure {
                caption: primary,
                bytes,
                alignment: match input.figure_alignment() {
                    wire::FigureAlignment::Left => texsync_ir::FigureAlignment::Left,
                    wire::FigureAlignment::Center => texsync_ir::FigureAlignment::Center,
                    wire::FigureAlignment::Right => texsync_ir::FigureAlignment::Right,
                    _ => return Err(TsResultCode::InvalidArg),
                },
                format: if let Some(filename) = input.figure_filename() {
                    let placement = input.figure_placement().ok_or(TsResultCode::InvalidArg)?;
                    Some(texsync_ir::FigureFormat {
                        filename: filename.to_owned(),
                        width_percent: input.figure_width_percent(),
                        placement: placement
                            .trim_start_matches('!')
                            .chars()
                            .map(|symbol| match symbol {
                                'h' => Ok(texsync_ir::FigurePlacement::Here),
                                't' => Ok(texsync_ir::FigurePlacement::Top),
                                'b' => Ok(texsync_ir::FigurePlacement::Bottom),
                                'p' => Ok(texsync_ir::FigurePlacement::FloatPage),
                                _ => Err(TsResultCode::InvalidArg),
                            })
                            .collect::<Result<_, _>>()?,
                        relax_layout_limits: placement.starts_with('!'),
                        preserve_filename: input.preserve_figure_filename(),
                    })
                } else {
                    None
                },
            }
        }
        wire::AcademicKind::Equation => AcademicBlock::Equation(Formula::Expression(primary)),
        wire::AcademicKind::Fraction => AcademicBlock::Equation(Formula::Fraction {
            numerator: primary,
            denominator: input
                .secondary()
                .ok_or(TsResultCode::InvalidArg)?
                .trim()
                .to_owned(),
        }),
        wire::AcademicKind::SquareRoot => AcademicBlock::Equation(Formula::SquareRoot(primary)),
        wire::AcademicKind::Citation => AcademicBlock::Citation {
            author: primary,
            title: input
                .secondary()
                .ok_or(TsResultCode::InvalidArg)?
                .trim()
                .to_owned(),
            year: input
                .year()
                .ok_or(TsResultCode::InvalidArg)?
                .trim()
                .to_owned(),
            publication: input.publication().unwrap_or_default().trim().to_owned(),
            identifier: input.identifier().unwrap_or_default().trim().to_owned(),
        },
        _ => return Err(TsResultCode::InvalidArg),
    };
    document
        .insert_academic(input.position() as usize, block)
        .map_err(|_| TsResultCode::InvalidAcademicContent)
}

pub(super) fn crop(
    document: &mut Document,
    crop: wire::CropFigure<'_>,
) -> Result<(), TsResultCode> {
    if crop.revision() != document.revision() {
        return Err(TsResultCode::StaleRevision);
    }
    if crop.reset_crop() || crop.rect().is_some() {
        let asset = crop.asset() as usize;
        let mut visual = document
            .figure_visual(asset)
            .ok_or(TsResultCode::InvalidArg)?;
        visual.crop = if crop.reset_crop() {
            None
        } else {
            crop.rect().map(|rect| texsync_ir::FigureCrop {
                left: rect.left(),
                top: rect.top(),
                right: rect.right(),
                bottom: rect.bottom(),
            })
        };
        return super::word::update_visual(document, asset, None, None, Some(visual));
    }
    let index = crop.asset() as usize;
    let Some(AcademicBlock::Figure { bytes, .. }) =
        document.academic().get(index).map(|item| &item.block)
    else {
        return Err(TsResultCode::InvalidArg);
    };
    let cropped = texsync_io::crop_figure(
        bytes,
        [crop.left(), crop.top(), crop.right(), crop.bottom()],
    )
    .map_err(format_error)?;
    document
        .replace_figure(index, cropped)
        .map_err(|_| TsResultCode::InvalidAcademicContent)
}

pub(super) fn read(document: &Document) -> TsByteSlice {
    let mut builder = FlatBufferBuilder::new();
    let entries = document
        .academic()
        .iter()
        .enumerate()
        .map(|(index, item)| {
            let latex_path = if let AcademicBlock::Figure { bytes, format, .. } = &item.block {
                let path = texsync_io::figure_name(index, bytes, format.as_ref());
                Some(builder.create_string(&path))
            } else {
                None
            };
            let math_display = if let AcademicBlock::Equation(formula) = &item.block {
                texsync_layout::preview_formula(formula)
                    .ok()
                    .map(|display| {
                        let runs = display
                            .runs
                            .iter()
                            .map(|run| {
                                let text = builder.create_string(&run.text);
                                wire::PdfTextLine::create(
                                    &mut builder,
                                    &wire::PdfTextLineArgs {
                                        text: Some(text),
                                        x: run.x,
                                        baseline: run.baseline,
                                        font_size: run.size,
                                    },
                                )
                            })
                            .collect::<Vec<_>>();
                        let runs = builder.create_vector(&runs);
                        wire::MathDisplay::create(
                            &mut builder,
                            &wire::MathDisplayArgs {
                                width: display.width,
                                ascent: display.ascent,
                                descent: display.descent,
                                runs: Some(runs),
                            },
                        )
                    })
            } else {
                None
            };
            let (kind, primary, secondary, year, image) = match &item.block {
                AcademicBlock::Figure { caption, bytes, .. } => (
                    wire::AcademicKind::Figure,
                    caption,
                    None,
                    None,
                    Some(builder.create_vector(bytes)),
                ),
                AcademicBlock::Equation(formula) => match formula {
                    Formula::Composition(atoms) => {
                        let label = texsync_ir::math_label(atoms);
                        let primary = builder.create_string(&label);
                        return wire::AcademicEntry::create(
                            &mut builder,
                            &wire::AcademicEntryArgs {
                                kind: wire::AcademicKind::Equation,
                                primary: Some(primary),
                                position: item.position as u32,
                                math_display,
                                ..Default::default()
                            },
                        );
                    }
                    Formula::Expression(expression) => {
                        (wire::AcademicKind::Equation, expression, None, None, None)
                    }
                    Formula::Fraction {
                        numerator,
                        denominator,
                    } => (
                        wire::AcademicKind::Fraction,
                        numerator,
                        Some(builder.create_string(denominator)),
                        None,
                        None,
                    ),
                    Formula::SquareRoot(radicand) => {
                        (wire::AcademicKind::SquareRoot, radicand, None, None, None)
                    }
                },
                AcademicBlock::Table(rows) => {
                    let rows = rows
                        .iter()
                        .map(|row| {
                            let cells = row
                                .iter()
                                .map(|cell| builder.create_string(cell))
                                .collect::<Vec<_>>();
                            let cells = builder.create_vector(&cells);
                            wire::TableRow::create(
                                &mut builder,
                                &wire::TableRowArgs { cells: Some(cells) },
                            )
                        })
                        .collect::<Vec<_>>();
                    let rows = builder.create_vector(&rows);
                    let primary = builder.create_string("");
                    return wire::AcademicEntry::create(
                        &mut builder,
                        &wire::AcademicEntryArgs {
                            kind: wire::AcademicKind::Table,
                            primary: Some(primary),
                            position: item.position as u32,
                            rows: Some(rows),
                            ..Default::default()
                        },
                    );
                }
                AcademicBlock::Citation {
                    author,
                    title,
                    year,
                    ..
                } => (
                    wire::AcademicKind::Citation,
                    author,
                    Some(builder.create_string(title)),
                    Some(builder.create_string(year)),
                    None,
                ),
            };
            let primary = builder.create_string(primary);
            let (publication, identifier) = if let AcademicBlock::Citation {
                publication,
                identifier,
                ..
            } = &item.block
            {
                (
                    Some(builder.create_string(publication)),
                    Some(builder.create_string(identifier)),
                )
            } else {
                (None, None)
            };
            let figure_alignment = match &item.block {
                AcademicBlock::Figure { alignment, .. } => match alignment {
                    texsync_ir::FigureAlignment::Left => wire::FigureAlignment::Left,
                    texsync_ir::FigureAlignment::Center => wire::FigureAlignment::Center,
                    texsync_ir::FigureAlignment::Right => wire::FigureAlignment::Right,
                },
                _ => wire::FigureAlignment::Center,
            };
            let visual = document
                .figure_visual(index)
                .map(|visual| super::word::write_visual(&mut builder, &visual));
            let citation_key = item
                .citation_key
                .as_ref()
                .map(|key| builder.create_string(key));
            wire::AcademicEntry::create(
                &mut builder,
                &wire::AcademicEntryArgs {
                    kind,
                    figure_alignment,
                    visual,
                    citation_key,
                    primary: Some(primary),
                    secondary,
                    year,
                    image,
                    latex_path,
                    position: item.position as u32,
                    math_display,
                    publication,
                    identifier,
                    ..Default::default()
                },
            )
        })
        .collect::<Vec<_>>();
    let entries = builder.create_vector(&entries);
    let response = wire::AcademicContent::create(
        &mut builder,
        &wire::AcademicContentArgs {
            entries: Some(entries),
        },
    );
    finish_message(
        builder,
        wire::Payload::AcademicContent,
        response.as_union_value(),
    )
}
