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
    let page = document.word_page_settings();
    for (asset, item) in document.academic().iter().enumerate() {
        if let AcademicBlock::Figure {
            caption,
            bytes,
            alignment,
            format,
        } = &item.block
        {
            let cropped = item
                .visual
                .as_ref()
                .and_then(|v| v.crop)
                .map(|crop| {
                    texsync_io::crop_figure(bytes, [crop.left, crop.top, crop.right, crop.bottom])
                })
                .transpose()
                .map_err(format_error)?;
            let raster =
                PdfRaster::from_bytes(cropped.as_deref().unwrap_or(bytes)).map_err(format_error)?;
            let (pixel_width, pixel_height) = raster.size();
            blocks.push((
                item.position,
                PageBlock::Figure(Figure {
                    asset,
                    pixel_width,
                    pixel_height,
                    caption: if item.visual.as_ref().is_some_and(|visual| !visual.caption) {
                        ""
                    } else {
                        caption
                    },
                    alignment: *alignment,
                    width_percent: item
                        .visual
                        .as_ref()
                        .map(|v| v.width_percent)
                        .or_else(|| format.as_ref().map(|f| f.width_percent)),
                    layer: item.visual.as_ref().map_or(0, |visual| visual.layer),
                    text_width: if item.visual.is_some()
                        || format.as_ref().is_some_and(|f| f.preserve_filename)
                    {
                        PAGE_WIDTH - 2.0 * f32::from(page.margin_pt)
                    } else {
                        PAGE_WIDTH - 96.0
                    },
                    in_front: item
                        .visual
                        .as_ref()
                        .is_some_and(|v| v.wrap == texsync_ir::FigureWrap::InFrontOfText),
                    overlay: item
                        .visual
                        .as_ref()
                        .filter(|v| {
                            matches!(
                                v.wrap,
                                texsync_ir::FigureWrap::BehindText
                                    | texsync_ir::FigureWrap::InFrontOfText
                            )
                        })
                        .map(|v| (v.x_pt, v.y_pt)),
                }),
            ));
            images.push(Some(raster));
        } else {
            match &item.block {
                AcademicBlock::Equation(formula) => {
                    blocks.push((item.position, PageBlock::Equation(formula)))
                }
                AcademicBlock::Table(rows) => blocks.push((
                    item.position,
                    PageBlock::Table {
                        asset,
                        rows,
                        width_percent: document
                            .word_table_format(asset)
                            .map_or(100, |format| format.width_percent),
                    },
                )),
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
    let position = figure_drop_anchor(doc, movement.page(), movement.x(), movement.y())?;
    doc.document
        .move_figure(movement.asset() as usize, position)
        .map_err(|_| TsResultCode::InvalidArg)
}

pub(super) fn figure_drop_anchor(
    doc: &mut DocumentState,
    page: u32,
    x: f32,
    y: f32,
) -> Result<usize, TsResultCode> {
    let scene = current_scene(&doc.document, &mut doc.pdf)?;
    scene
        .layout
        .drop_anchor(page as usize, x, y)
        .ok_or(TsResultCode::InvalidArg)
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

use texsync_io::synctex::{
    Match, NodeKind, PdfHighlightRect, SyncTexIndex, matches_input, source_block,
};

/// Immutable index owned by the caller until unloaded.
pub struct SyncTexHandle {
    index: SyncTexIndex,
    source: String,
    input: String,
    anchors: Vec<(std::ops::Range<usize>, String)>,
}

/// Loads an in-memory SyncTeX snapshot and its active source.
///
/// # Safety
/// Slices must be readable for their lengths. The optional document must be live.
/// The output must be writable.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_synctex_load(
    sync: TsByteSlice,
    source: TsByteSlice,
    input: TsByteSlice,
    doc: *mut super::TsDocHandle,
    out: *mut *mut SyncTexHandle,
) -> TsResultCode {
    use super::{AssertUnwindSafe, catch_unwind};
    if out.is_null() {
        return TsResultCode::InvalidArg;
    }
    unsafe { out.write(std::ptr::null_mut()) };
    let parsed = catch_unwind(AssertUnwindSafe(|| {
        let sync = borrowed(&sync, 16 * 1024 * 1024).ok_or(TsResultCode::InvalidArg)?;
        let source = text(&source, 4 * 1024 * 1024).ok_or(TsResultCode::InvalidArg)?;
        let input = text(&input, 8192)
            .filter(|name| !name.is_empty())
            .ok_or(TsResultCode::InvalidArg)?;
        let index = SyncTexIndex::parse(sync).map_err(super::format_error)?;
        let anchors = if let Some(doc) = unsafe { doc.as_ref() } {
            let state = doc.state.lock().map_err(|_| TsResultCode::InternalError)?;
            texsync_io::latex_node_ranges(&state.document, source)
        } else {
            Vec::new()
        };
        Ok(Box::new(SyncTexHandle {
            index,
            source: source.into(),
            input: input.into(),
            anchors,
        }))
    }));
    match parsed {
        Ok(Ok(handle)) => {
            unsafe { out.write(Box::into_raw(handle)) };
            TsResultCode::Ok
        }
        Ok(Err(code)) => code,
        Err(_) => TsResultCode::InternalError,
    }
}

fn borrowed(bytes: &TsByteSlice, maximum: usize) -> Option<&[u8]> {
    if bytes.len == 0 {
        return Some(&[]);
    }
    (!bytes.ptr.is_null() && bytes.len <= maximum)
        .then(|| unsafe { std::slice::from_raw_parts(bytes.ptr, bytes.len) })
}

fn text(bytes: &TsByteSlice, maximum: usize) -> Option<&str> {
    std::str::from_utf8(borrowed(bytes, maximum)?).ok()
}

/// Releases a SyncTeX index.
///
/// # Safety
/// The pointer must be null or returned by load. No queries may be active when releasing it.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_synctex_unload(handle: *mut SyncTexHandle) {
    if !handle.is_null() {
        drop(unsafe { Box::from_raw(handle) });
    }
}

/// Resolves source coordinates to PDF rectangles.
///
/// # Safety
/// The handle and input must be valid for this call. Free the output with ts_buffer_free.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_synctex_forward(
    handle: *const SyncTexHandle,
    file: TsByteSlice,
    line: u32,
    column: u32,
    out: *mut TsByteSlice,
) -> TsResultCode {
    unsafe {
        super::respond(out, || {
            let handle = handle.as_ref().ok_or(TsResultCode::InvalidArg)?;
            if line == 0 {
                return Err(TsResultCode::InvalidArg);
            }
            let name = text(&file, 8192).ok_or(TsResultCode::InvalidArg)?;
            let file = if name.is_empty() { &handle.input } else { name };
            let source_range = matches_input(file, &handle.input)
                .then(|| source_block(&handle.source, line, column, line))
                .flatten()
                .map(|(span, _)| {
                    (
                        line_column(&handle.source, span.start).0,
                        line_column(&handle.source, span.end).0,
                    )
                });
            let hit = handle
                .index
                .forward_sync_in_block(file, line, column, source_range);
            let mut builder = FlatBufferBuilder::new();
            let (node_id, node_kind, _) = describe(handle, hit.as_ref());
            let node_id = node_id.map(|id| builder.create_string(id));
            let resolved_file = hit.as_ref().map(|hit| builder.create_string(hit.file));
            let rects = hit.as_ref().map(|hit| builder.create_vector(&rects(hit)));
            let response = wire::ForwardSyncResponse::create(
                &mut builder,
                &wire::ForwardSyncResponseArgs {
                    quality: if hit.as_ref().is_some_and(|hit| {
                        !hit.exact
                            && source_range
                                .is_some_and(|(start, end)| (start..=end).contains(&hit.line))
                    }) {
                        wire::SyncMatchQuality::FallbackBlock
                    } else {
                        quality(hit.as_ref())
                    },
                    node_id,
                    node_kind,
                    rects,
                    resolved_file,
                    resolved_line: hit.as_ref().map_or(0, |hit| hit.line),
                },
            );
            Ok(finish_message(
                builder,
                wire::Payload::ForwardSyncResponse,
                response.as_union_value(),
            ))
        })
    }
}

/// Resolves a PDF point and an optional selection to source coordinates.
///
/// # Safety
/// A non-null selection must point to a readable wire rectangle. The handle must be live.
/// Free the output with ts_buffer_free.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_synctex_reverse(
    handle: *const SyncTexHandle,
    page: u32,
    x: f32,
    y: f32,
    selection: *const wire::PdfRectPt,
    out: *mut TsByteSlice,
) -> TsResultCode {
    unsafe {
        super::respond(out, || {
            let handle = handle.as_ref().ok_or(TsResultCode::InvalidArg)?;
            let selection = selection.as_ref().map(|r| PdfHighlightRect {
                page: r.page(),
                x: r.x(),
                y: r.y(),
                width: r.width(),
                height: r.height(),
            });
            if page == 0
                || !x.is_finite()
                || !y.is_finite()
                || selection.is_some_and(|r| {
                    r.page != page
                        || r.width <= 0.
                        || r.height <= 0.
                        || ![r.x, r.y, r.width, r.height].iter().all(|v| v.is_finite())
                })
            {
                return Err(TsResultCode::InvalidArg);
            }
            let hit = handle.index.reverse_sync(page, x, y, selection);
            let mut builder = FlatBufferBuilder::new();
            let (node_id, node_kind, span) = describe(handle, hit.as_ref());
            let node_id = node_id.map(|id| builder.create_string(id));
            let source_file = hit.as_ref().map(|hit| {
                builder.create_string(if matches_input(hit.file, &handle.input) {
                    &handle.input
                } else {
                    hit.file
                })
            });
            let matched_rects = hit.as_ref().map(|hit| builder.create_vector(&rects(hit)));
            let response = wire::ReverseSyncResponse::create(
                &mut builder,
                &wire::ReverseSyncResponseArgs {
                    quality: quality(hit.as_ref()),
                    node_id,
                    node_kind,
                    span: span.as_ref(),
                    source_file,
                    line: hit.as_ref().map_or(0, |hit| hit.line),
                    column: hit.as_ref().map_or(0, |hit| hit.column),
                    matched_rects,
                },
            );
            Ok(finish_message(
                builder,
                wire::Payload::ReverseSyncResponse,
                response.as_union_value(),
            ))
        })
    }
}

fn quality(hit: Option<&Match<'_>>) -> wire::SyncMatchQuality {
    match hit {
        Some(hit) if hit.exact => wire::SyncMatchQuality::Exact,
        Some(_) => wire::SyncMatchQuality::NearestLine,
        None => wire::SyncMatchQuality::NotFound,
    }
}

fn rects(hit: &Match<'_>) -> Vec<wire::PdfRectPt> {
    hit.rects
        .iter()
        .map(|r| wire::PdfRectPt::new(r.page, r.x, r.y, r.width, r.height))
        .collect()
}

fn describe<'a>(
    handle: &'a SyncTexHandle,
    hit: Option<&Match<'_>>,
) -> (Option<&'a str>, wire::IrNodeKind, Option<wire::SourceSpan>) {
    let Some((span, kind)) = hit
        .filter(|hit| matches_input(hit.file, &handle.input))
        .and_then(|hit| source_block(&handle.source, hit.line, hit.column, hit.last_line))
    else {
        return (None, wire::IrNodeKind::Unknown, None);
    };
    let node_id = handle
        .anchors
        .iter()
        .find(|(range, _)| range.start <= span.start && range.end >= span.end)
        .map(|(_, id)| id.as_str());
    let (first, first_column) = line_column(&handle.source, span.start);
    let (last, last_column) = line_column(&handle.source, span.end);
    let kind = match kind {
        NodeKind::Paragraph => wire::IrNodeKind::Paragraph,
        NodeKind::Heading => wire::IrNodeKind::Heading,
        NodeKind::MathInline => wire::IrNodeKind::MathInline,
        NodeKind::MathBlock => wire::IrNodeKind::MathBlock,
        NodeKind::Figure => wire::IrNodeKind::Figure,
        NodeKind::Table => wire::IrNodeKind::Table,
        NodeKind::Citation => wire::IrNodeKind::Citation,
        NodeKind::ListItem => wire::IrNodeKind::ListItem,
        NodeKind::Footnote => wire::IrNodeKind::Footnote,
        NodeKind::SlideFrame => wire::IrNodeKind::SlideFrame,
    };
    (
        node_id,
        kind,
        Some(wire::SourceSpan::new(
            span.start as u32,
            span.end as u32,
            first,
            first_column,
            last,
            last_column,
        )),
    )
}

fn line_column(source: &str, offset: usize) -> (u32, u32) {
    let prefix = &source[..offset];
    let line = prefix.bytes().filter(|&value| value == b'\n').count() as u32 + 1;
    let column = prefix
        .rsplit('\n')
        .next()
        .unwrap_or_default()
        .chars()
        .count() as u32
        + 1;
    (line, column)
}
