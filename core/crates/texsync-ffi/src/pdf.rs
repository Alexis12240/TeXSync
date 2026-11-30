use flatbuffers::FlatBufferBuilder;
use texsync_io::PdfRaster;
use texsync_ir::{AcademicBlock, Document};
use texsync_layout::{
    FONT_SIZE, Figure, PAGE_HEIGHT, PAGE_WIDTH, PageBlock, PdfLayout, layout_pdf,
};

use super::{DocumentState, TsByteSlice, TsResultCode, finish_message, format_error, wire};

pub(super) struct CachedPdf {
    revision: u64,
    layout: PdfLayout,
    images: Vec<Option<PdfRaster>>,
}

fn current_scene<'cache>(
    document: &Document,
    cache: &'cache mut Option<CachedPdf>,
) -> Result<&'cache CachedPdf, TsResultCode> {
    if cache
        .as_ref()
        .is_none_or(|cached| cached.revision != document.revision())
    {
        *cache = Some(build_scene(document)?);
    }
    Ok(cache.as_ref().expect("the current scene is cached"))
}

fn build_scene(document: &Document) -> Result<CachedPdf, TsResultCode> {
    let mut blocks = Vec::new();
    let mut images = Vec::new();
    let mut citations = Vec::new();
    let mut references = Vec::new();
    for (index, item) in document.academic().iter().enumerate() {
        if let Some(reference) = item.block.citation_reference() {
            citations.push((item.position, format!("[{}]", index + 1)));
            references.push(format!("[{}] {reference}", index + 1));
        }
    }
    for (asset, item) in document.academic().iter().enumerate() {
        if let AcademicBlock::Figure {
            caption,
            bytes,
            alignment,
            format,
        } = &item.block
        {
            let raster = PdfRaster::from_bytes(bytes).map_err(format_error)?;
            let (pixel_width, pixel_height) = raster.size();
            blocks.push((
                item.position,
                PageBlock::Figure(Figure {
                    asset,
                    pixel_width,
                    pixel_height,
                    caption,
                    alignment: *alignment,
                    width_percent: format.as_ref().map(|f| f.width_percent),
                }),
            ));
            images.push(Some(raster));
        } else {
            match &item.block {
                AcademicBlock::Equation(formula) => {
                    blocks.push((item.position, PageBlock::Equation(formula)))
                }
                AcademicBlock::Table(rows) => {
                    blocks.push((item.position, PageBlock::Table { asset, rows }))
                }
                AcademicBlock::Citation { .. } | AcademicBlock::Figure { .. } => {}
            }
            images.push(None);
        }
    }
    blocks.extend(
        citations
            .iter()
            .map(|(position, marker)| (*position, PageBlock::Reference(marker))),
    );
    if !references.is_empty() {
        let end = document.text().len();
        blocks.push((end, PageBlock::Reference("Referencias")));
        blocks.extend(
            references
                .iter()
                .map(|reference| (end, PageBlock::Reference(reference))),
        );
    }
    blocks.sort_by_key(|(position, _)| *position);
    let layout = layout_pdf(document.text(), &blocks).map_err(format_error)?;
    Ok(CachedPdf {
        revision: document.revision(),
        layout,
        images,
    })
}

pub(super) fn render_page(
    doc: &mut DocumentState,
    requested: u32,
) -> Result<TsByteSlice, TsResultCode> {
    let scene = current_scene(&doc.document, &mut doc.pdf)?;
    let layout = &scene.layout;
    let count = layout.pages().len();
    let number = (requested as usize).min(count - 1);
    let lines = layout.draw_lines(number);
    let mut builder = FlatBufferBuilder::new();
    let offsets = lines
        .map(|line| {
            let text = builder.create_string(&line.text);
            wire::PdfTextLine::create(
                &mut builder,
                &wire::PdfTextLineArgs {
                    text: Some(text),
                    x: line.x,
                    baseline: line.baseline,
                    font_size: line.font_size,
                },
            )
        })
        .collect::<Vec<_>>();
    let offsets = builder.create_vector(&offsets);
    let figures = layout
        .pictures(number)
        .map(|picture| {
            wire::PdfFigure::create(
                &mut builder,
                &wire::PdfFigureArgs {
                    asset: picture.asset as u32,
                    x: picture.x,
                    y: picture.y,
                    width: picture.width,
                    height: picture.height,
                },
            )
        })
        .collect::<Vec<_>>();
    let figures = builder.create_vector(&figures);
    let cells = layout
        .cells(number)
        .map(|cell| {
            wire::PdfCell::create(
                &mut builder,
                &wire::PdfCellArgs {
                    asset: cell.asset as u32,
                    row: cell.row as u32,
                    column: cell.column as u32,
                    x: cell.x,
                    y: cell.y,
                    width: cell.width,
                    height: cell.height,
                },
            )
        })
        .collect::<Vec<_>>();
    let cells = builder.create_vector(&cells);
    let page = wire::PdfPage::create(
        &mut builder,
        &wire::PdfPageArgs {
            number: number as u32,
            count: count as u32,
            width: PAGE_WIDTH,
            height: PAGE_HEIGHT,
            font_size: FONT_SIZE,
            lines: Some(offsets),
            figures: Some(figures),
            cells: Some(cells),
        },
    );
    let text = builder.create_string("");
    let frame = wire::DisplayList::create(
        &mut builder,
        &wire::DisplayListArgs {
            revision: scene.revision,
            text: Some(text),
            pdf_page: Some(page),
            ..Default::default()
        },
    );
    Ok(finish_message(
        builder,
        wire::Payload::DisplayList,
        frame.as_union_value(),
    ))
}

pub(super) fn move_figure(
    doc: &mut DocumentState,
    movement: wire::MoveFigure<'_>,
) -> Result<(), TsResultCode> {
    if movement.revision() != doc.document.revision() {
        return Err(TsResultCode::StaleRevision);
    }
    let scene = current_scene(&doc.document, &mut doc.pdf)?;
    let position = scene
        .layout
        .drop_anchor(movement.page() as usize, movement.x(), movement.y())
        .ok_or(TsResultCode::InvalidArg)?;
    doc.document
        .move_figure(movement.asset() as usize, position)
        .map_err(|_| TsResultCode::InvalidArg)
}

pub(super) fn hit_test(
    doc: &mut DocumentState,
    hit: wire::HitTestPdf<'_>,
) -> Result<TsByteSlice, TsResultCode> {
    if hit.revision() != doc.document.revision() {
        return Err(TsResultCode::StaleRevision);
    }
    let scene = current_scene(&doc.document, &mut doc.pdf)?;
    let mut builder = FlatBufferBuilder::new();
    let mut values = wire::PdfHitArgs {
        revision: scene.revision,
        ..Default::default()
    };
    if let Some(line) = scene.layout.hit(hit.page() as usize, hit.x(), hit.y()) {
        values.start = line.source.start as u32;
        values.end = line.source.end as u32;
        values.text = Some(builder.create_string(&doc.document.text()[line.source.clone()]));
    }
    let result = wire::PdfHit::create(&mut builder, &values);
    Ok(finish_message(
        builder,
        wire::Payload::PdfHit,
        result.as_union_value(),
    ))
}

pub(super) fn export(doc: &mut DocumentState) -> Result<Vec<u8>, TsResultCode> {
    let scene = current_scene(&doc.document, &mut doc.pdf)?;
    let layout = &scene.layout;
    if layout.missing_glyphs {
        return Err(TsResultCode::UnsupportedGlyph);
    }
    texsync_io::export_pdf(
        layout.font.clone(),
        PAGE_WIDTH,
        PAGE_HEIGHT,
        layout.pages().enumerate().map(|(number, _)| {
            let lines = layout.draw_lines(number).map(|line| texsync_io::PdfLine {
                text: &line.text,
                x: line.x,
                baseline: line.baseline,
                font_size: line.font_size,
                glyphs: line
                    .glyphs
                    .iter()
                    .map(|glyph| texsync_io::PdfGlyph {
                        id: glyph.id,
                        text: glyph.text.clone(),
                        advance: glyph.advance,
                        offset_x: glyph.offset_x,
                        offset_y: glyph.offset_y,
                    })
                    .collect(),
            });
            let pictures = layout
                .pictures(number)
                .map(|picture| texsync_io::PdfPicture {
                    image: scene.images[picture.asset]
                        .as_ref()
                        .expect("the layout uses known images"),
                    x: picture.x,
                    y: picture.y,
                    width: picture.width,
                    height: picture.height,
                });
            let cells = layout
                .cells(number)
                .map(|cell| [cell.x, cell.y, cell.width, cell.height]);
            (lines, pictures, cells)
        }),
    )
    .map_err(format_error)
}
