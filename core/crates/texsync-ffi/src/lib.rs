//! C ABI for the TeXSync document core.

use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::Path;
use std::sync::Mutex;
use std::{io, ptr, slice};

use flatbuffers::FlatBufferBuilder;
use texsync_io::OfficeFormat;
use texsync_ir::{AcademicBlock, Document};

mod academic;
#[allow(warnings, clippy::all, unsafe_op_in_unsafe_fn)]
#[path = "generated/contract_generated.rs"]
mod generated;
mod latex_editor;
mod pdf;
mod word;
mod word_authoring;

pub use pdf::{
    texsync_synctex_forward, texsync_synctex_load, texsync_synctex_reverse, texsync_synctex_unload,
};

pub use latex_editor::{texsync_ir_complete, texsync_ir_format_latex, texsync_ir_sync_from_latex};

use generated::te_xsync::protocol as wire;

#[derive(Default)]
pub struct TsDocHandle {
    state: Mutex<DocumentState>,
}

#[derive(Default)]
struct DocumentState {
    document: Document,
    pdf: Option<pdf::CachedPdf>,
    latex_editor: latex_editor::EditorState,
}

#[repr(C)]
pub struct TsByteSlice {
    pub ptr: *mut u8,
    pub len: usize,
}

impl TsByteSlice {
    const EMPTY: Self = Self {
        ptr: ptr::null_mut(),
        len: 0,
    };

    fn from_buffer(buffer: impl Into<Box<[u8]>>) -> Self {
        let bytes = Box::into_raw(buffer.into());
        Self {
            len: bytes.len(),
            ptr: bytes.cast(),
        }
    }
}

#[derive(Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum TsResultCode {
    Ok = 0,
    InvalidArg = 1,
    InternalError = 2,
    NotImplemented = 3,
    IoError = 4,
    InvalidDocument = 5,
    UnsupportedGlyph = 6,
    StaleRevision = 7,
    InvalidAcademicContent = 8,
    AcademicExportRequiresLatex = 9,
}

#[unsafe(no_mangle)]
pub extern "C" fn ts_doc_new() -> *mut TsDocHandle {
    catch_unwind(|| Box::into_raw(Box::new(TsDocHandle::default()))).unwrap_or(ptr::null_mut())
}

unsafe fn respond(
    out: *mut TsByteSlice,
    operation: impl FnOnce() -> Result<TsByteSlice, TsResultCode>,
) -> TsResultCode {
    if out.is_null() {
        return TsResultCode::InvalidArg;
    }
    // Foreign callers may provide uninitialized output storage.
    unsafe { out.write(TsByteSlice::EMPTY) };
    match catch_unwind(AssertUnwindSafe(operation)) {
        Ok(Ok(buffer)) => {
            unsafe { out.write(buffer) };
            TsResultCode::Ok
        }
        Ok(Err(code)) => code,
        Err(_) => TsResultCode::InternalError,
    }
}

fn read_message(bytes: &[u8]) -> Result<wire::Message<'_>, TsResultCode> {
    if bytes.len() < 8 || !wire::message_buffer_has_identifier(bytes) {
        return Err(TsResultCode::InvalidArg);
    }
    wire::root_as_message(bytes).map_err(|_| TsResultCode::InvalidArg)
}

fn finish_message(
    mut builder: FlatBufferBuilder<'_>,
    payload_type: wire::Payload,
    payload: flatbuffers::WIPOffset<flatbuffers::UnionWIPOffset>,
) -> TsByteSlice {
    let message = wire::Message::create(
        &mut builder,
        &wire::MessageArgs {
            payload_type,
            payload: Some(payload),
        },
    );
    wire::finish_message_buffer(&mut builder, message);
    TsByteSlice::from_buffer(builder.finished_data())
}

fn change_event(document: &Document, include_text: bool) -> TsByteSlice {
    change_response(document, include_text.then(|| document.text()), None, None)
}

fn change_response(
    document: &Document,
    text: Option<&str>,
    title: Option<&str>,
    diagnostic: Option<&str>,
) -> TsByteSlice {
    let mut builder = FlatBufferBuilder::new();
    let document_text = text.map(|text| builder.create_string(text));
    let project_title = title.map(|title| builder.create_string(title));
    let diagnostic = diagnostic.map(|message| builder.create_string(message));
    let event = wire::ChangeEvent::create(
        &mut builder,
        &wire::ChangeEventArgs {
            revision: document.revision(),
            document_text,
            project_title,
            diagnostic,
            project_source: None,
        },
    );
    finish_message(builder, wire::Payload::ChangeEvent, event.as_union_value())
}

fn format_error(error: io::Error) -> TsResultCode {
    match error.kind() {
        io::ErrorKind::InvalidData | io::ErrorKind::UnexpectedEof => TsResultCode::InvalidDocument,
        _ => TsResultCode::IoError,
    }
}

fn office_format(value: wire::DocumentFormat) -> Result<OfficeFormat, TsResultCode> {
    match value {
        wire::DocumentFormat::Docx => Ok(OfficeFormat::Word),
        wire::DocumentFormat::Pptx => Ok(OfficeFormat::PowerPoint),
        _ => Err(TsResultCode::NotImplemented),
    }
}

/// Applies an edit. An error leaves the output slice empty.
///
fn latex_review(request: wire::ReviewLatex<'_>) -> Result<TsByteSlice, TsResultCode> {
    let executable = request.executable().map(Path::new);
    let tool = match request.tool() {
        wire::LatexReviewTool::ChkTex => texsync_io::LatexReviewer::ChkTex { executable },
        wire::LatexReviewTool::Textidote => texsync_io::LatexReviewer::Textidote {
            java: executable,
            jar: Path::new(request.jar().ok_or(TsResultCode::InvalidArg)?),
            language: request.language().ok_or(TsResultCode::InvalidArg)?,
        },
        _ => return Err(TsResultCode::InvalidArg),
    };
    let mut builder = FlatBufferBuilder::new();
    let (notices, error) = match texsync_io::review_latex(request.source(), tool) {
        Ok(notices) => (notices, None),
        Err(error) => (Vec::new(), Some(builder.create_string(&error.to_string()))),
    };
    let notices: Vec<_> = notices
        .iter()
        .map(|notice| {
            let rule = builder.create_string(&notice.rule);
            let message = builder.create_string(&notice.message);
            wire::LatexReviewNotice::create(
                &mut builder,
                &wire::LatexReviewNoticeArgs {
                    line: notice.line,
                    column: notice.column,
                    rule: Some(rule),
                    message: Some(message),
                },
            )
        })
        .collect();
    let notices = builder.create_vector(&notices);
    let report = wire::LatexReviewReport::create(
        &mut builder,
        &wire::LatexReviewReportArgs {
            notices: Some(notices),
            error,
        },
    );
    Ok(finish_message(
        builder,
        wire::Payload::LatexReviewReport,
        report.as_union_value(),
    ))
}

/// # Safety
/// A non-null document must remain live throughout the call.
/// A non-null command must point to `command_len` readable bytes. A non-null output
/// must be aligned, writable and disjoint from the handle and command.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_dispatch(
    doc: *mut TsDocHandle,
    command: *const u8,
    command_len: usize,
    out: *mut TsByteSlice,
) -> TsResultCode {
    unsafe { dispatch(doc, command, command_len, out, None) }
}

unsafe fn dispatch(
    doc: *mut TsDocHandle,
    command: *const u8,
    command_len: usize,
    out: *mut TsByteSlice,
    expected: Option<wire::Payload>,
) -> TsResultCode {
    let operation = || {
        let handle = unsafe { doc.as_ref() }.ok_or(TsResultCode::InvalidArg)?;
        if command.is_null() || command_len > isize::MAX as usize {
            return Err(TsResultCode::InvalidArg);
        }

        let bytes = unsafe { slice::from_raw_parts(command, command_len) };
        let message = read_message(bytes)?;
        if expected.is_some_and(|kind| kind != message.payload_type()) {
            return Err(TsResultCode::InvalidArg);
        }
        let mut state = handle
            .state
            .lock()
            .map_err(|_| TsResultCode::InternalError)?;
        let doc = &mut *state;
        if let Some(edit) = message.payload_as_edit_command() {
            doc.document.set_text(edit.text());
        } else if let Some(import) = message.payload_as_import_document() {
            let imported =
                texsync_io::import_office(Path::new(import.path())).map_err(format_error)?;
            doc.document.replace_with_import(imported);
            doc.latex_editor = Default::default();
            doc.pdf = None;
            return Ok(change_event(&doc.document, true));
        } else if let Some(save) = message.payload_as_save_document() {
            let destination = Path::new(save.path());
            if save.format() == wire::DocumentFormat::LatexProject {
                texsync_io::save_latex(&doc.document, destination).map_err(format_error)?;
            } else if save.format() == wire::DocumentFormat::Pdf {
                texsync_io::save_pdf(destination, &pdf::export(doc)?).map_err(format_error)?;
            } else if !office_export_supports(&doc.document, save.format()) {
                return Err(TsResultCode::AcademicExportRequiresLatex);
            } else {
                office_format(save.format())?
                    .save(&doc.document, destination)
                    .map_err(format_error)?;
            }
        } else if let Some(cell) = message.payload_as_edit_table_cell() {
            if cell.revision() != doc.document.revision() {
                return Err(TsResultCode::StaleRevision);
            }
            doc.document
                .replace_table_cell(
                    cell.asset() as usize,
                    cell.row() as usize,
                    cell.column() as usize,
                    cell.text().to_owned(),
                )
                .map_err(|_| TsResultCode::InvalidAcademicContent)?;
            return Ok(change_event(&doc.document, true));
        } else if let Some(edit) = message.payload_as_replace_source_line() {
            let (updated, diagnostic) = match texsync_io::replace_source_line(
                edit.source(),
                edit.line() as usize,
                edit.text(),
            ) {
                Ok(updated) => (Some(updated), None),
                Err(message) => (None, Some(message)),
            };
            return Ok(change_response(
                &doc.document,
                updated.as_deref(),
                None,
                diagnostic,
            ));
        } else if let Some(edit) = message.payload_as_insert_source_block() {
            let mut item = texsync_ir::Document::default();
            academic::insert(&mut item, edit.item())?;
            let (updated, diagnostic) =
                match texsync_io::insert_source_block(edit.source(), edit.offset() as usize, &item)
                {
                    Ok(updated) => (Some(updated), None),
                    Err(message) => (None, Some(message)),
                };
            return Ok(change_response(
                &doc.document,
                updated.as_deref(),
                None,
                diagnostic,
            ));
        } else if let Some(query) = message.payload_as_locate_source() {
            if query.revision() != doc.document.revision() {
                return Err(TsResultCode::StaleRevision);
            }
            let target = if query.asset() == u32::MAX {
                texsync_io::SourceTarget::Text(query.start() as usize..query.end() as usize)
            } else if query.row() == u32::MAX {
                texsync_io::SourceTarget::Figure(query.asset() as usize)
            } else {
                texsync_io::SourceTarget::Cell {
                    asset: query.asset() as usize,
                    row: query.row() as usize,
                    column: query.column() as usize,
                }
            };
            let location = texsync_io::source_range(&doc.document, target);
            let mut builder = FlatBufferBuilder::new();
            let response = wire::SourceLocation::create(
                &mut builder,
                &wire::SourceLocationArgs {
                    start: location.as_ref().map_or(0, |range| range.start as u32),
                    length: location.as_ref().map_or(0, |range| range.len() as u32),
                    found: location.is_some(),
                },
            );
            return Ok(finish_message(
                builder,
                wire::Payload::SourceLocation,
                response.as_union_value(),
            ));
        } else if let Some(response) = word_authoring::dispatch(&mut doc.document, message)? {
            return Ok(response);
        } else if let Some(response) = word::dispatch(doc, message)? {
            return Ok(response);
        } else if let Some(align) = message.payload_as_align_figure() {
            if align.revision() != doc.document.revision() {
                return Err(TsResultCode::StaleRevision);
            }
            let alignment = match align.alignment() {
                wire::FigureAlignment::Left => texsync_ir::FigureAlignment::Left,
                wire::FigureAlignment::Center => texsync_ir::FigureAlignment::Center,
                wire::FigureAlignment::Right => texsync_ir::FigureAlignment::Right,
                _ => return Err(TsResultCode::InvalidArg),
            };
            doc.document
                .align_figure(align.asset() as usize, alignment)
                .map_err(|_| TsResultCode::InvalidAcademicContent)?;
        } else if let Some(move_to_text) = message.payload_as_reanchor_figure() {
            if move_to_text.revision() != doc.document.revision() {
                return Err(TsResultCode::StaleRevision);
            }
            doc.document
                .move_figure(
                    move_to_text.asset() as usize,
                    move_to_text.position() as usize,
                )
                .map_err(|_| TsResultCode::InvalidAcademicContent)?;
        } else if let Some(movement) = message.payload_as_move_figure() {
            pdf::move_figure(doc, movement)?;
        } else if let Some(hit) = message.payload_as_hit_test_pdf() {
            return pdf::hit_test(doc, hit);
        } else if let Some(replace) = message.payload_as_replace_text() {
            if replace.revision() != doc.document.revision() {
                return Err(TsResultCode::StaleRevision);
            }
            let range = replace.start() as usize..replace.end() as usize;
            doc.document
                .replace_text(range, replace.text())
                .ok_or(TsResultCode::InvalidArg)?;
            return Ok(change_event(&doc.document, true));
        } else if let Some(insert) = message.payload_as_insert_academic() {
            academic::insert(&mut doc.document, insert)?;
        } else if let Some(remove) = message.payload_as_remove_academic() {
            doc.document
                .remove_academic(remove.index() as usize)
                .map_err(|_| TsResultCode::InvalidArg)?;
        } else if message.payload_as_read_academic().is_some() {
            return Ok(academic::read(&doc.document));
        } else if message.payload_as_read_latex().is_some() {
            let source = texsync_io::latex_source(&doc.document);
            return Ok(change_response(&doc.document, Some(&source), None, None));
        } else if let Some(review) = message.payload_as_review_latex() {
            return latex_review(review);
        } else if let Some(request) = message.payload_as_sync_latex() {
            return latex_editor::sync(doc, request);
        } else if let Some(request) = message.payload_as_format_latex() {
            return latex_editor::format(request);
        } else if let Some(request) = message.payload_as_complete_latex() {
            return latex_editor::complete(request);
        } else if let Some(edit) = message.payload_as_apply_latex() {
            if edit.revision() != doc.document.revision() {
                return Err(TsResultCode::StaleRevision);
            }
            return Ok(
                match texsync_io::apply_latex(&mut doc.document, edit.source()) {
                    Ok(()) => change_event(&doc.document, true),
                    Err(message) => change_response(&doc.document, None, None, Some(message)),
                },
            );
        } else if let Some(open) = message.payload_as_open_project() {
            let path = Path::new(open.path());
            let source = texsync_io::project_source(path).map_err(format_error)?;
            let title = texsync_io::open_project(&mut doc.document, path).map_err(format_error)?;
            doc.latex_editor = Default::default();
            let mut builder = FlatBufferBuilder::new();
            let text = builder.create_string(doc.document.text());
            let title = builder.create_string(&title);
            let source = source.as_ref().map(|value| builder.create_string(value));
            let frame = wire::ChangeEvent::create(
                &mut builder,
                &wire::ChangeEventArgs {
                    revision: doc.document.revision(),
                    document_text: Some(text),
                    project_title: Some(title),
                    project_source: source,
                    ..Default::default()
                },
            );
            return Ok(finish_message(
                builder,
                wire::Payload::ChangeEvent,
                frame.as_union_value(),
            ));
        } else if let Some(save) = message.payload_as_save_project() {
            let save_project = if save.create_workspace() {
                texsync_io::create_workspace
            } else {
                texsync_io::save_project
            };
            let path = Path::new(save.path());
            save_project(
                &mut doc.document,
                path,
                save.title(),
                save.source(),
                save.resources().map(Path::new),
            )
            .map_err(format_error)?;
        } else if let Some(file) = message.payload_as_read_source_file() {
            let source = texsync_io::read_source(Path::new(file.path())).map_err(format_error)?;
            return Ok(change_response(&doc.document, Some(&source), None, None));
        } else if let Some(crop) = message.payload_as_crop_figure() {
            academic::crop(&mut doc.document, crop)?;
        } else if let Some(request) = message.payload_as_project_recents() {
            let index = Path::new(request.index());
            if let Some(entry) = request.project() {
                let project = texsync_io::RecentProject {
                    path: entry.path().into(),
                    title: entry.title().chars().take(140).collect(),
                    preview: entry.preview().chars().take(850).collect(),
                };
                texsync_io::remember_project(index, project).map_err(format_error)?;
            }
            let mut builder = FlatBufferBuilder::new();
            let entries = texsync_io::recent_projects(index)
                .map_err(format_error)?
                .into_iter()
                .map(|entry| {
                    let path = builder.create_string(&entry.path);
                    let title = builder.create_string(&entry.title);
                    let preview = builder.create_string(&entry.preview);
                    wire::RecentProject::create(
                        &mut builder,
                        &wire::RecentProjectArgs {
                            path: Some(path),
                            title: Some(title),
                            preview: Some(preview),
                        },
                    )
                })
                .collect::<Vec<_>>();
            let entries = builder.create_vector(&entries);
            let response = wire::RecentList::create(
                &mut builder,
                &wire::RecentListArgs {
                    entries: Some(entries),
                },
            );
            return Ok(finish_message(
                builder,
                wire::Payload::RecentList,
                response.as_union_value(),
            ));
        } else if let Some(compile) = message.payload_as_compile_latex() {
            let compiled = texsync_io::compile_latex(
                compile.source(),
                compile.resources().map(Path::new),
                compile.output().map(Path::new),
                texsync_io::CompileOptions {
                    allow_lua: compile.allow_lua(),
                    fast_preview: compile.fast_preview(),
                    default_engine: compile.default_engine(),
                    disable_synctex: compile.disable_synctex(),
                    allow_default_lua: compile.allow_default_lua(),
                    source_file: compile.source_file(),
                },
            )
            .map_err(format_error)?;
            let mut builder = FlatBufferBuilder::new();
            let pdf = compiled.pdf.as_ref().map(|pdf| builder.create_vector(pdf));
            let detail = builder.create_string(&compiled.detail);
            let package_file = compiled
                .package_file
                .as_deref()
                .map(|file| builder.create_string(file));
            let positions = compiled
                .positions
                .iter()
                .map(|position| {
                    wire::CompiledPosition::create(
                        &mut builder,
                        &wire::CompiledPositionArgs {
                            page: position.page,
                            line: position.line,
                            x: position.x,
                            y: position.y,
                        },
                    )
                })
                .collect::<Vec<_>>();
            let positions = builder.create_vector(&positions);
            let synctex = compiled
                .synctex
                .as_deref()
                .map(|bytes| builder.create_vector(bytes));
            let sync_input = compiled
                .sync_input
                .as_deref()
                .map(|input| builder.create_string(input));
            let log = (!compiled.log.is_empty()).then(|| builder.create_string(&compiled.log));
            let frame = wire::CompiledLatex::create(
                &mut builder,
                &wire::CompiledLatexArgs {
                    pdf,
                    detail: Some(detail),
                    positions: Some(positions),
                    synctex,
                    sync_input,
                    log,
                    package_file,
                    needs_lua_consent: compiled.needs_lua_consent,
                    error_line: compiled.error_line,
                    auto_prepare_package: compiled
                        .package_file
                        .as_deref()
                        .and_then(texsync_io::package_for_missing_file)
                        .is_some(),
                },
            );
            return Ok(finish_message(
                builder,
                wire::Payload::CompiledLatex,
                frame.as_union_value(),
            ));
        } else if let Some(request) = message.payload_as_manage_latex_engine() {
            let operation = match request.operation() {
                wire::LatexEngineOperation::Check => Ok(()),
                wire::LatexEngineOperation::Install => texsync_io::install_engine().map(|_| ()),
                wire::LatexEngineOperation::AddPackage => texsync_io::install_package(
                    request.package_file().ok_or(TsResultCode::InvalidArg)?,
                ),
                _ => return Err(TsResultCode::InvalidArg),
            };
            let kind = match texsync_io::engine_status() {
                texsync_io::EngineStatus::Missing => wire::LatexEngineKind::Missing,
                texsync_io::EngineStatus::Existing => wire::LatexEngineKind::Existing,
                texsync_io::EngineStatus::Managed => wire::LatexEngineKind::Managed,
            };
            let mut builder = FlatBufferBuilder::new();
            let error = operation
                .err()
                .map(|error| builder.create_string(&error.to_string()));
            let result = wire::LatexEngineResult::create(
                &mut builder,
                &wire::LatexEngineResultArgs {
                    kind,
                    error,
                    can_install_packages: texsync_io::can_install_latex_packages(),
                },
            );
            return Ok(finish_message(
                builder,
                wire::Payload::LatexEngineResult,
                result.as_union_value(),
            ));
        } else if let Some(font) = message.payload_as_download_font() {
            texsync_io::download_font(font.family(), Path::new(font.cache()))
                .map_err(format_error)?;
        } else if message.payload_as_read_slides().is_some() {
            let mut builder = FlatBufferBuilder::new();
            let ranges = texsync_io::slide_ranges(doc.document.text()).map_err(format_error)?;
            let starts = ranges
                .iter()
                .map(|range| range.start as u32)
                .collect::<Vec<_>>();
            let ends = ranges
                .iter()
                .map(|range| range.end as u32)
                .collect::<Vec<_>>();
            let starts = builder.create_vector(&starts);
            let ends = builder.create_vector(&ends);
            let slides = ranges
                .into_iter()
                .map(|range| builder.create_string(&doc.document.text()[range]))
                .collect::<Vec<_>>();
            let slides = builder.create_vector(&slides);
            let response = wire::SlideList::create(
                &mut builder,
                &wire::SlideListArgs {
                    revision: doc.document.revision(),
                    slides: Some(slides),
                    starts: Some(starts),
                    ends: Some(ends),
                },
            );
            return Ok(finish_message(
                builder,
                wire::Payload::SlideList,
                response.as_union_value(),
            ));
        } else if let Some(edit) = message.payload_as_edit_slide() {
            if edit.revision() != doc.document.revision() {
                return Err(TsResultCode::StaleRevision);
            }
            let slides = texsync_io::slide_ranges(doc.document.text()).map_err(format_error)?;
            let range = slides
                .get(edit.index() as usize)
                .ok_or(TsResultCode::InvalidArg)?;
            let text = edit.text().replace("\r\n", "\n").replace('\r', "\n");
            if !texsync_io::is_slide_text(&text, edit.index() as usize + 1 < slides.len()) {
                return Ok(change_response(
                    &doc.document,
                    None,
                    None,
                    Some(
                        "Una diapositiva admite líneas individuales. Las líneas en blanco separan diapositivas en el editor visual.",
                    ),
                ));
            }
            doc.document
                .replace_text(range.clone(), &text)
                .ok_or(TsResultCode::InvalidArg)?;
            return Ok(change_event(&doc.document, true));
        } else {
            return Err(TsResultCode::InvalidArg);
        }
        Ok(change_event(&doc.document, false))
    };
    unsafe { respond(out, operation) }
}

/// Projects the current document for the supplied viewport. An error leaves the output empty.
///
/// # Safety
/// Non-null pointers must refer to a live, readable handle, readable viewport slice
/// and bytes, and aligned writable output storage disjoint from the inputs.
/// Other document operations may overlap this call, but the handle must remain live.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_render(
    doc: *const TsDocHandle,
    viewport: *const TsByteSlice,
    out: *mut TsByteSlice,
) -> TsResultCode {
    let operation = || {
        let handle = unsafe { doc.as_ref() }.ok_or(TsResultCode::InvalidArg)?;
        let viewport = unsafe { viewport.as_ref() }.ok_or(TsResultCode::InvalidArg)?;
        if viewport.ptr.is_null() || viewport.len > isize::MAX as usize {
            return Err(TsResultCode::InvalidArg);
        }

        let request = unsafe { slice::from_raw_parts(viewport.ptr, viewport.len) };
        let viewport = read_message(request)?
            .payload_as_viewport()
            .ok_or(TsResultCode::InvalidArg)?;
        let mut state = handle
            .state
            .lock()
            .map_err(|_| TsResultCode::InternalError)?;
        let doc = &mut *state;
        if viewport.paginated() {
            return pdf::render_page(doc, viewport.page());
        }
        let width = viewport.width();
        if !width.is_finite() || width <= 0.0 {
            return Err(TsResultCode::InvalidArg);
        }

        let run = texsync_layout::layout_document(&doc.document, width);
        let mut builder = FlatBufferBuilder::new();
        let text = builder.create_string(run.text);
        let frame = wire::DisplayList::create(
            &mut builder,
            &wire::DisplayListArgs {
                revision: doc.document.revision(),
                text: Some(text),
                x: run.x,
                y: run.y,
                width: run.width,
                pdf_page: None,
            },
        );
        Ok(finish_message(
            builder,
            wire::Payload::DisplayList,
            frame.as_union_value(),
        ))
    };
    unsafe { respond(out, operation) }
}

fn office_export_supports(document: &Document, format: wire::DocumentFormat) -> bool {
    if format == wire::DocumentFormat::Docx {
        return true;
    }
    if format == wire::DocumentFormat::Pptx {
        return document.academic().iter().all(|item| match item.block {
            AcademicBlock::Figure { .. } | AcademicBlock::Table(_) => true,
            AcademicBlock::Equation(_) | AcademicBlock::Citation { .. } => false,
        });
    }
    document.academic().is_empty()
}

/// Exports the document to a buffer of format bytes. An error leaves the output empty.
///
/// # Safety
/// A non-null handle must remain live throughout the call. A non-null output must be aligned, writable
/// and disjoint from the handle.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_export(
    doc: *const TsDocHandle,
    format_id: u32,
    out: *mut TsByteSlice,
) -> TsResultCode {
    let operation = || {
        let handle = unsafe { doc.as_ref() }.ok_or(TsResultCode::InvalidArg)?;
        let mut state = handle
            .state
            .lock()
            .map_err(|_| TsResultCode::InternalError)?;
        let doc = &mut *state;
        let format = wire::DocumentFormat(format_id);
        let bytes = if format == wire::DocumentFormat::LatexProject {
            texsync_io::export_latex(&doc.document).map_err(format_error)?
        } else if format == wire::DocumentFormat::Pdf {
            pdf::export(doc)?
        } else if !office_export_supports(&doc.document, format) {
            return Err(TsResultCode::AcademicExportRequiresLatex);
        } else {
            office_format(format)?
                .export(&doc.document)
                .map_err(format_error)?
        };
        Ok(TsByteSlice::from_buffer(bytes))
    };
    unsafe { respond(out, operation) }
}

/// Releases a buffer returned by this library.
///
/// # Safety
/// A nonempty slice must be the original, still-live output of an ABI call.
/// Callers must stop using the bytes before releasing the buffer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_buffer_free(buffer: TsByteSlice) {
    let _ = catch_unwind(|| {
        if !buffer.ptr.is_null() {
            let bytes = ptr::slice_from_raw_parts_mut(buffer.ptr, buffer.len);
            unsafe { drop(Box::from_raw(bytes)) };
        }
    });
}

/// Releases a document.
///
/// # Safety
/// A non-null pointer must be a live handle with no outstanding calls.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_free(doc: *mut TsDocHandle) {
    let _ = catch_unwind(|| {
        if !doc.is_null() {
            unsafe { drop(Box::from_raw(doc)) };
        }
    });
}

#[cfg(test)]
mod tests;
