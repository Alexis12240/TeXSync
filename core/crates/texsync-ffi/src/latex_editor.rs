// SPDX-License-Identifier: Apache-2.0
use std::collections::BTreeMap;
use std::path::Path;

use flatbuffers::{FlatBufferBuilder, WIPOffset};
use texsync_io::{CompletionKind, LatexFix, LatexSeverity};
use texsync_ir::latex::{SourceEdit, SyncRevisionGuard, TypesettingEngine, apply_surgical_edits};

use super::{
    DocumentState, TsByteSlice, TsDocHandle, TsResultCode, dispatch, finish_message, wire,
};

const MAX_SOURCE: usize = 4 * 1024 * 1024;

#[derive(Default)]
pub(super) struct EditorState {
    revisions: BTreeMap<String, SyncRevisionGuard>,
}

pub(super) fn sync(
    doc: &mut DocumentState,
    request: wire::SyncLatex<'_>,
) -> Result<TsByteSlice, TsResultCode> {
    let source = source(request.source())?;
    let (id, origin) = (request.document_id(), request.origin_pane_id());
    if id.is_empty()
        || origin.is_empty()
        || id.len() > 128
        || origin.len() > 128
        || (!doc.latex_editor.revisions.contains_key(id) && doc.latex_editor.revisions.len() >= 32)
    {
        return Err(TsResultCode::InvalidArg);
    }
    let engine = match request.engine() {
        wire::LatexTypesettingEngine::Pdf => TypesettingEngine::Pdf,
        wire::LatexTypesettingEngine::Xe => TypesettingEngine::Xe,
        wire::LatexTypesettingEngine::Lua => TypesettingEngine::Lua,
        _ => return Err(TsResultCode::InvalidArg),
    };
    if request.apply_projection() && request.native_revision() != doc.document.revision()
        || !doc
            .latex_editor
            .revisions
            .entry(id.into())
            .or_default()
            .accept(origin, request.revision())
    {
        return Err(TsResultCode::StaleRevision);
    }
    let (symbols, diagnostics) = texsync_io::analyze_latex(
        source,
        request.project_root().map(Path::new),
        request.file_id().map(Path::new),
        engine,
        request.missing_package_file(),
        request
            .compiler_error()
            .zip(Some(request.compiler_error_line() as usize))
            .map(|(message, line)| (line, message)),
    );
    let applied = request
        .apply_projection()
        .then(|| texsync_io::apply_latex(&mut doc.document, source));
    let mut builder = FlatBufferBuilder::new();
    let document_class = symbols
        .document_class
        .as_deref()
        .map(|value| builder.create_string(value));
    let diagnostics: Vec<_> = diagnostics
        .iter()
        .map(|item| {
            let code = builder.create_string(item.code);
            let message = builder.create_string(&item.message);
            let severity = match item.severity {
                LatexSeverity::Info => wire::LatexAdviceSeverity::Info,
                LatexSeverity::Warning => wire::LatexAdviceSeverity::Warning,
                LatexSeverity::Error => wire::LatexAdviceSeverity::Error,
            };
            let fix = item.fix.as_ref().map(|fix| {
                let (kind, title, edit, package_file) = match fix {
                    LatexFix::Edit { title, edit } => (
                        wire::LatexActionKind::ReplaceSource,
                        *title,
                        Some(write_edit(
                            &mut builder,
                            edit.span.clone(),
                            &edit.replacement,
                        )),
                        None,
                    ),
                    LatexFix::Install { file } => (
                        wire::LatexActionKind::InstallPackage,
                        "Instalar paquete con tlmgr",
                        None,
                        Some(builder.create_string(file)),
                    ),
                };
                let title = builder.create_string(title);
                wire::LatexQuickFix::create(
                    &mut builder,
                    &wire::LatexQuickFixArgs {
                        kind,
                        title: Some(title),
                        edit,
                        package_file,
                    },
                )
            });
            wire::LatexAdviceItem::create(
                &mut builder,
                &wire::LatexAdviceItemArgs {
                    start: item.span.start as u32,
                    end: item.span.end as u32,
                    code: Some(code),
                    message: Some(message),
                    severity,
                    fix,
                },
            )
        })
        .collect();
    let diagnostics = builder.create_vector(&diagnostics);
    let languages = strings(&mut builder, symbols.languages.iter());
    let packages = strings(&mut builder, symbols.packages.iter());
    let labels = strings(&mut builder, symbols.labels.iter());
    let citations = strings(&mut builder, symbols.citations.iter());
    let macros = named_symbols(&mut builder, &symbols.macros);
    let environments = named_symbols(&mut builder, &symbols.environments);
    let mut links = Vec::new();
    for (source, targets) in &symbols.dependencies {
        let source = builder.create_string(source);
        for target in targets {
            let target = builder.create_string(target);
            links.push(wire::LatexDependency::create(
                &mut builder,
                &wire::LatexDependencyArgs {
                    source: Some(source),
                    target: Some(target),
                },
            ));
        }
    }
    let dependencies = builder.create_vector(&links);
    let (applied_text, projection_error) = match applied {
        Some(Ok(())) => (Some(builder.create_string(doc.document.text())), None),
        Some(Err(error)) => (None, Some(builder.create_string(error))),
        None => (None, None),
    };
    let response = wire::SyncedLatex::create(
        &mut builder,
        &wire::SyncedLatexArgs {
            revision: request.revision(),
            document_class,
            engine: match symbols.engine {
                TypesettingEngine::Pdf => wire::LatexTypesettingEngine::Pdf,
                TypesettingEngine::Xe => wire::LatexTypesettingEngine::Xe,
                TypesettingEngine::Lua => wire::LatexTypesettingEngine::Lua,
            },
            diagnostics: Some(diagnostics),
            languages: Some(languages),
            packages: Some(packages),
            labels: Some(labels),
            citations: Some(citations),
            macros: Some(macros),
            environments: Some(environments),
            dependencies: Some(dependencies),
            applied_text,
            projection_error,
        },
    );
    Ok(finish_message(
        builder,
        wire::Payload::SyncedLatex,
        response.as_union_value(),
    ))
}

fn strings<'a, 's>(
    builder: &mut FlatBufferBuilder<'a>,
    values: impl Iterator<Item = &'s String>,
) -> WIPOffset<flatbuffers::Vector<'a, flatbuffers::ForwardsUOffset<&'a str>>> {
    let values: Vec<_> = values.map(|value| builder.create_string(value)).collect();
    builder.create_vector(&values)
}

fn named_symbols<'a>(
    builder: &mut FlatBufferBuilder<'a>,
    symbols: &BTreeMap<String, u8>,
) -> WIPOffset<flatbuffers::Vector<'a, flatbuffers::ForwardsUOffset<wire::LatexNamedSymbol<'a>>>> {
    let values: Vec<_> = symbols
        .iter()
        .map(|(name, arity)| {
            let name = builder.create_string(name);
            wire::LatexNamedSymbol::create(
                builder,
                &wire::LatexNamedSymbolArgs {
                    name: Some(name),
                    arity: *arity,
                },
            )
        })
        .collect();
    builder.create_vector(&values)
}

pub(super) fn format(request: wire::FormatLatex<'_>) -> Result<TsByteSlice, TsResultCode> {
    let source = source(request.source())?;
    let (start, end) = (request.start() as usize, request.end() as usize);
    if start > end || !source.is_char_boundary(start) || !source.is_char_boundary(end) {
        return Err(TsResultCode::InvalidArg);
    }
    let edits = texsync_io::format_latex_span(
        source,
        start..end,
        request.indent_spaces() as usize,
        request.align_ampersands(),
    );
    let text = apply_surgical_edits(source, &edits).ok_or(TsResultCode::InternalError)?;
    let mut builder = FlatBufferBuilder::new();
    let text = builder.create_string(&text);
    let edits: Vec<_> = edits
        .iter()
        .map(|SourceEdit { span, replacement }| write_edit(&mut builder, span.clone(), replacement))
        .collect();
    let edits = builder.create_vector(&edits);
    let response = wire::FormattedLatex::create(
        &mut builder,
        &wire::FormattedLatexArgs {
            edits: Some(edits),
            text: Some(text),
        },
    );
    Ok(finish_message(
        builder,
        wire::Payload::FormattedLatex,
        response.as_union_value(),
    ))
}

pub(super) fn complete(request: wire::CompleteLatex<'_>) -> Result<TsByteSlice, TsResultCode> {
    let source = source(request.source())?;
    let cursor = request.cursor() as usize;
    if !source.is_char_boundary(cursor) {
        return Err(TsResultCode::InvalidArg);
    }
    let installed: Vec<_> = request
        .installed_packages()
        .into_iter()
        .flatten()
        .take(12_000)
        .filter(|package| package.len() <= 128)
        .collect();
    let candidates = texsync_io::complete_latex(
        source,
        cursor,
        request.project_root().map(Path::new),
        request.file_id().map(Path::new),
        &installed,
    );
    let mut builder = FlatBufferBuilder::new();
    let items: Vec<_> = candidates
        .iter()
        .map(|item| {
            let label = builder.create_string(&item.label);
            let edit = write_edit(&mut builder, item.span.clone(), &item.insertion);
            let kind = match item.kind {
                CompletionKind::Command => wire::LatexCompletionKind::Command,
                CompletionKind::Environment => wire::LatexCompletionKind::Environment,
                CompletionKind::Package => wire::LatexCompletionKind::Package,
                CompletionKind::Label => wire::LatexCompletionKind::Label,
                CompletionKind::Citation => wire::LatexCompletionKind::Citation,
                CompletionKind::Asset => wire::LatexCompletionKind::Asset,
                CompletionKind::Macro => wire::LatexCompletionKind::Macro,
            };
            wire::LatexCompletionItem::create(
                &mut builder,
                &wire::LatexCompletionItemArgs {
                    label: Some(label),
                    kind,
                    edit: Some(edit),
                },
            )
        })
        .collect();
    let items = builder.create_vector(&items);
    let response = wire::LatexCompletions::create(
        &mut builder,
        &wire::LatexCompletionsArgs { items: Some(items) },
    );
    Ok(finish_message(
        builder,
        wire::Payload::LatexCompletions,
        response.as_union_value(),
    ))
}

fn source(value: &str) -> Result<&str, TsResultCode> {
    (value.len() <= MAX_SOURCE)
        .then_some(value)
        .ok_or(TsResultCode::InvalidArg)
}

fn write_edit<'a>(
    builder: &mut FlatBufferBuilder<'a>,
    span: std::ops::Range<usize>,
    replacement: &str,
) -> WIPOffset<wire::LatexSourceEdit<'a>> {
    let replacement = builder.create_string(replacement);
    wire::LatexSourceEdit::create(
        builder,
        &wire::LatexSourceEditArgs {
            start: span.start as u32,
            end: span.end as u32,
            replacement: Some(replacement),
        },
    )
}

/// Dispatches a SyncLatex message using the TSV1 ABI.
///
/// # Safety
/// The handle, input and output follow the requirements of [super::ts_doc_dispatch].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_ir_sync_from_latex(
    doc: *mut TsDocHandle,
    command: *const u8,
    len: usize,
    out: *mut TsByteSlice,
) -> TsResultCode {
    unsafe { dispatch(doc, command, len, out, Some(wire::Payload::SyncLatex)) }
}

/// Dispatches a FormatLatex message using the TSV1 ABI.
///
/// # Safety
/// The handle, input and output follow the requirements of [super::ts_doc_dispatch].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_ir_format_latex(
    doc: *mut TsDocHandle,
    command: *const u8,
    len: usize,
    out: *mut TsByteSlice,
) -> TsResultCode {
    unsafe { dispatch(doc, command, len, out, Some(wire::Payload::FormatLatex)) }
}

/// Dispatches a CompleteLatex message using the TSV1 ABI.
///
/// # Safety
/// The handle, input and output follow the requirements of [super::ts_doc_dispatch].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_ir_complete(
    doc: *mut TsDocHandle,
    command: *const u8,
    len: usize,
    out: *mut TsByteSlice,
) -> TsResultCode {
    unsafe { dispatch(doc, command, len, out, Some(wire::Payload::CompleteLatex)) }
}

/// Releases a TSV1 response buffer.
///
/// # Safety
/// The buffer follows the allocation and ownership rules of [super::ts_buffer_free].
#[unsafe(no_mangle)]
pub unsafe extern "C" fn texsync_buffer_free(buffer: TsByteSlice) {
    unsafe { super::ts_buffer_free(buffer) }
}
