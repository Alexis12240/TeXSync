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
            let path = Path::new(input.path().ok_or(TsResultCode::InvalidArg)?);
            if !path.is_absolute() {
                return Err(TsResultCode::InvalidArg);
            }
            let file = File::open(path).map_err(format_error)?;
            let mut bytes = Vec::new();
            file.take((MAX_IMAGE_BYTES + 1) as u64)
                .read_to_end(&mut bytes)
                .map_err(format_error)?;
            AcademicBlock::Figure {
                caption: primary,
                bytes,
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
        },
        _ => return Err(TsResultCode::InvalidArg),
    };
    document
        .insert_academic(input.position() as usize, block)
        .map_err(|_| TsResultCode::InvalidAcademicContent)
}

pub(super) fn read(document: &Document) -> TsByteSlice {
    let mut builder = FlatBufferBuilder::new();
    let entries = document
        .academic()
        .iter()
        .map(|item| {
            let (kind, primary, secondary, year, image) = match &item.block {
                AcademicBlock::Figure { caption, bytes } => (
                    wire::AcademicKind::Figure,
                    caption,
                    None,
                    None,
                    Some(builder.create_vector(bytes)),
                ),
                AcademicBlock::Equation(formula) => match formula {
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
                AcademicBlock::Citation {
                    author,
                    title,
                    year,
                } => (
                    wire::AcademicKind::Citation,
                    author,
                    Some(builder.create_string(title)),
                    Some(builder.create_string(year)),
                    None,
                ),
            };
            let primary = builder.create_string(primary);
            wire::AcademicEntry::create(
                &mut builder,
                &wire::AcademicEntryArgs {
                    kind,
                    primary: Some(primary),
                    secondary,
                    year,
                    image,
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

pub(super) fn source(document: &Document) -> TsByteSlice {
    let mut builder = FlatBufferBuilder::new();
    let source = builder.create_string(&texsync_io::latex_source(document));
    let event = wire::ChangeEvent::create(
        &mut builder,
        &wire::ChangeEventArgs {
            revision: document.revision(),
            document_text: Some(source),
        },
    );
    finish_message(builder, wire::Payload::ChangeEvent, event.as_union_value())
}
