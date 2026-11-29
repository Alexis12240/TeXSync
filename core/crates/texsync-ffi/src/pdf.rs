use std::sync::Arc;

use flatbuffers::FlatBufferBuilder;
use texsync_layout::{FONT_SIZE, PAGE_HEIGHT, PAGE_WIDTH, PdfLayout, layout_pdf};

use super::{TsByteSlice, TsDocHandle, TsResultCode, finish_message, format_error, wire};

pub(super) struct CachedPdf {
    revision: u64,
    layout: Arc<PdfLayout>,
}

fn current_layout(doc: &TsDocHandle) -> Result<Arc<PdfLayout>, TsResultCode> {
    let mut cache = doc.1.lock().map_err(|_| TsResultCode::InternalError)?;
    let revision = doc.0.revision();
    if let Some(cached) = cache.as_ref().filter(|cached| cached.revision == revision) {
        return Ok(cached.layout.clone());
    }

    let layout = Arc::new(layout_pdf(doc.0.text()).map_err(format_error)?);
    *cache = Some(CachedPdf {
        revision,
        layout: layout.clone(),
    });
    Ok(layout)
}

pub(super) fn render_page(doc: &TsDocHandle, requested: u32) -> Result<TsByteSlice, TsResultCode> {
    let layout = current_layout(doc)?;
    let count = layout.pages().len();
    let number = (requested as usize).min(count - 1);
    let lines = layout.page(number).ok_or(TsResultCode::InternalError)?;
    let mut builder = FlatBufferBuilder::new();
    let offsets = lines
        .iter()
        .map(|line| {
            let text = builder.create_string(&line.text);
            wire::PdfTextLine::create(
                &mut builder,
                &wire::PdfTextLineArgs {
                    text: Some(text),
                    x: line.x,
                    baseline: line.baseline,
                },
            )
        })
        .collect::<Vec<_>>();
    let offsets = builder.create_vector(&offsets);
    let page = wire::PdfPage::create(
        &mut builder,
        &wire::PdfPageArgs {
            number: number as u32,
            count: count as u32,
            width: PAGE_WIDTH,
            height: PAGE_HEIGHT,
            font_size: FONT_SIZE,
            lines: Some(offsets),
        },
    );
    let text = builder.create_string("");
    let frame = wire::DisplayList::create(
        &mut builder,
        &wire::DisplayListArgs {
            revision: doc.0.revision(),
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

pub(super) fn hit_test(
    doc: &TsDocHandle,
    hit: wire::HitTestPdf<'_>,
) -> Result<TsByteSlice, TsResultCode> {
    if hit.revision() != doc.0.revision() {
        return Err(TsResultCode::StaleRevision);
    }
    let layout = current_layout(doc)?;
    let mut builder = FlatBufferBuilder::new();
    let mut values = wire::PdfHitArgs {
        revision: doc.0.revision(),
        ..Default::default()
    };
    if let Some(line) = layout.hit(hit.page() as usize, hit.x(), hit.y()) {
        values.start = line.source.start as u32;
        values.end = line.source.end as u32;
        values.text = Some(builder.create_string(&doc.0.text()[line.source.clone()]));
    }
    let result = wire::PdfHit::create(&mut builder, &values);
    Ok(finish_message(
        builder,
        wire::Payload::PdfHit,
        result.as_union_value(),
    ))
}

pub(super) fn export(doc: &TsDocHandle) -> Result<Vec<u8>, TsResultCode> {
    let layout = current_layout(doc)?;
    if layout.missing_glyphs {
        return Err(TsResultCode::UnsupportedGlyph);
    }
    texsync_io::export_pdf(
        layout.font.clone(),
        PAGE_WIDTH,
        PAGE_HEIGHT,
        FONT_SIZE,
        layout.pages().map(|page| {
            page.iter().map(|line| texsync_io::PdfLine {
                text: &line.text,
                x: line.x,
                baseline: line.baseline,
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
            })
        }),
    )
    .map_err(format_error)
}
