use super::*;

struct DocumentHandle(*mut TsDocHandle);

impl DocumentHandle {
    fn new() -> Self {
        let doc = ts_doc_new();
        assert!(!doc.is_null());
        Self(doc)
    }
}

impl Drop for DocumentHandle {
    fn drop(&mut self) {
        unsafe { ts_doc_free(self.0) };
    }
}

struct Buffer(TsByteSlice);

impl Buffer {
    fn message(&self) -> wire::Message<'_> {
        assert!(!self.0.ptr.is_null());
        let data = unsafe { slice::from_raw_parts(self.0.ptr, self.0.len) };
        read_message(data).unwrap()
    }
}

impl Drop for Buffer {
    fn drop(&mut self) {
        unsafe { ts_buffer_free(std::mem::replace(&mut self.0, TsByteSlice::EMPTY)) };
    }
}

fn make_edit(text: &str) -> Buffer {
    let mut builder = FlatBufferBuilder::new();
    let text = builder.create_string(text);
    let edit = wire::EditCommand::create(&mut builder, &wire::EditCommandArgs { text: Some(text) });
    Buffer(finish_message(
        builder,
        wire::Payload::EditCommand,
        edit.as_union_value(),
    ))
}

fn make_viewport(width: f32, paginated: bool) -> Buffer {
    let mut builder = FlatBufferBuilder::new();
    let viewport = wire::Viewport::create(
        &mut builder,
        &wire::ViewportArgs {
            width,
            paginated,
            ..Default::default()
        },
    );
    Buffer(finish_message(
        builder,
        wire::Payload::Viewport,
        viewport.as_union_value(),
    ))
}

#[test]
fn dispatch_and_render_round_trip() {
    let doc = DocumentHandle::new();
    let edit = make_edit("Fórmula 🐢\nSegunda línea");
    let mut event = Buffer(TsByteSlice::EMPTY);
    let result = unsafe { ts_doc_dispatch(doc.0, edit.0.ptr, edit.0.len, &mut event.0) };
    assert_eq!(result, TsResultCode::Ok);
    assert_eq!(
        event
            .message()
            .payload_as_change_event()
            .unwrap()
            .revision(),
        1
    );

    let viewport = make_viewport(500.0, false);
    let mut buffer = Buffer(TsByteSlice::EMPTY);
    assert_eq!(
        unsafe { ts_doc_render(doc.0, &viewport.0, &mut buffer.0) },
        TsResultCode::Ok
    );
    let display_list = buffer.message().payload_as_display_list().unwrap();
    assert_eq!(display_list.revision(), 1);
    assert_eq!(display_list.text(), "Fórmula 🐢\nSegunda línea");
    assert_eq!(
        (display_list.x(), display_list.y(), display_list.width()),
        (24.0, 24.0, 452.0)
    );
}

#[test]
fn invalid_calls_clear_the_output_and_leave_the_document_unchanged() {
    let doc = DocumentHandle::new();
    let wrong_payload = make_viewport(500.0, false);
    let invalid_width = make_viewport(f32::NAN, false);
    let invalid_bytes = [0; 8];
    let mut output = TsByteSlice::EMPTY;

    assert_eq!(
        unsafe {
            ts_doc_dispatch(
                doc.0,
                invalid_bytes.as_ptr(),
                invalid_bytes.len(),
                &mut output,
            )
        },
        TsResultCode::InvalidArg
    );
    assert_eq!(
        unsafe { ts_doc_dispatch(doc.0, wrong_payload.0.ptr, wrong_payload.0.len, &mut output) },
        TsResultCode::InvalidArg
    );
    assert_eq!(
        unsafe { ts_doc_render(doc.0, &invalid_width.0, &mut output) },
        TsResultCode::InvalidArg
    );
    assert_eq!(
        unsafe { ts_doc_render(ptr::null(), &wrong_payload.0, &mut output) },
        TsResultCode::InvalidArg
    );
    assert_eq!(
        unsafe { ts_doc_export(doc.0, 0, &mut output) },
        TsResultCode::NotImplemented
    );
    assert!(output.ptr.is_null());
    assert_eq!(output.len, 0);

    let mut frame = Buffer(TsByteSlice::EMPTY);
    assert_eq!(
        unsafe { ts_doc_render(doc.0, &wrong_payload.0, &mut frame.0) },
        TsResultCode::Ok
    );
    assert_eq!(
        frame
            .message()
            .payload_as_display_list()
            .unwrap()
            .revision(),
        0
    );
}

#[test]
fn panic_becomes_an_internal_error() {
    let mut output = TsByteSlice::EMPTY;
    assert_eq!(
        unsafe { respond(&mut output, || panic!("test panic")) },
        TsResultCode::InternalError
    );
    assert!(output.ptr.is_null());
}

#[test]
fn document_operations_report_a_poisoned_handle() {
    let doc = DocumentHandle::new();
    let handle = unsafe { &*doc.0 };
    let edit = make_edit("Edición");
    let viewport = make_viewport(500.0, false);
    let mut output = TsByteSlice::EMPTY;
    assert_eq!(
        unsafe {
            respond(&mut output, || {
                let _state = handle.state.lock().unwrap();
                panic!("panic while changing document state");
            })
        },
        TsResultCode::InternalError
    );
    for result in [
        unsafe { ts_doc_dispatch(doc.0, edit.0.ptr, edit.0.len, &mut output) },
        unsafe { ts_doc_render(doc.0, &viewport.0, &mut output) },
        unsafe { ts_doc_export(doc.0, wire::DocumentFormat::Docx.0, &mut output) },
    ] {
        assert_eq!(result, TsResultCode::InternalError);
        assert!(output.ptr.is_null());
        assert_eq!(output.len, 0);
    }
}

#[test]
fn shared_handle_keeps_native_edits_renders_and_exports_consistent() {
    use std::{sync::Barrier, thread};

    fn edit_revision(handle: &TsDocHandle, revision: u64) {
        let edit = make_edit(&format!("Revision {revision}"));
        let mut event = Buffer(TsByteSlice::EMPTY);
        let result = unsafe {
            ts_doc_dispatch(
                ptr::from_ref(handle).cast_mut(),
                edit.0.ptr,
                edit.0.len,
                &mut event.0,
            )
        };
        assert_eq!(result, TsResultCode::Ok);
        let change = event.message().payload_as_change_event().unwrap();
        assert_eq!(change.revision(), revision);
    }

    let doc = DocumentHandle::new();
    let handle = unsafe { &*doc.0 };
    let start = Barrier::new(4);
    edit_revision(handle, 1);
    thread::scope(|scope| {
        scope.spawn(|| {
            start.wait();
            for revision in 2..=64 {
                edit_revision(handle, revision);
                thread::yield_now();
            }
        });
        for paginated in [false, true] {
            let start = &start;
            scope.spawn(move || {
                start.wait();
                let viewport = make_viewport(500.0, paginated);
                let mut previous_revision = 0;
                for _ in 0..64 {
                    let mut result = Buffer(TsByteSlice::EMPTY);
                    let code =
                        unsafe { ts_doc_render(ptr::from_ref(handle), &viewport.0, &mut result.0) };
                    assert_eq!(code, TsResultCode::Ok);
                    let frame = result.message().payload_as_display_list().unwrap();
                    assert!((previous_revision.max(1)..=64).contains(&frame.revision()));
                    previous_revision = frame.revision();
                    let text = if paginated {
                        let lines = frame.pdf_page().unwrap().lines();
                        assert_eq!(lines.len(), 1);
                        lines.get(0).text()
                    } else {
                        frame.text()
                    };
                    assert_eq!(text, format!("Revision {previous_revision}"));
                    thread::yield_now();
                }
            });
        }
        scope.spawn(|| {
            start.wait();
            for _ in 0..8 {
                let mut result = Buffer(TsByteSlice::EMPTY);
                let code = unsafe {
                    ts_doc_export(
                        ptr::from_ref(handle),
                        wire::DocumentFormat::Pdf.0,
                        &mut result.0,
                    )
                };
                assert_eq!(code, TsResultCode::Ok);
                let bytes = unsafe { slice::from_raw_parts(result.0.ptr, result.0.len) };
                assert!(bytes.starts_with(b"%PDF-"));
                thread::yield_now();
            }
        });
    });
}

#[test]
fn export_returns_office_packages_for_the_current_document() {
    let doc = DocumentHandle::new();
    let text = "Contenido de Word";
    let edit = make_edit(text);
    let mut event = Buffer(TsByteSlice::EMPTY);
    assert_eq!(
        unsafe { ts_doc_dispatch(doc.0, edit.0.ptr, edit.0.len, &mut event.0) },
        TsResultCode::Ok
    );

    let mut expected = Document::default();
    expected.set_text(text);
    for (value, format) in [
        (wire::DocumentFormat::Docx, OfficeFormat::Word),
        (wire::DocumentFormat::Pptx, OfficeFormat::PowerPoint),
    ] {
        let mut buffer = Buffer(TsByteSlice::EMPTY);
        assert_eq!(
            unsafe { ts_doc_export(doc.0, value.0, &mut buffer.0) },
            TsResultCode::Ok
        );
        let bytes = unsafe { slice::from_raw_parts(buffer.0.ptr, buffer.0.len) };
        assert!(bytes.starts_with(b"PK\x03\x04"));
        assert_eq!(bytes, format.export(&expected).unwrap());
    }
}

#[test]
fn native_powerpoint_export_preserves_tables_and_rejects_unsupported_blocks() {
    let doc = DocumentHandle::new();
    let handle = unsafe { &*doc.0 };
    let expected = {
        let mut state = handle.state.lock().unwrap();
        state.document.set_text("Primera\n\nSegunda");
        state
            .document
            .insert_academic(9, AcademicBlock::Table(vec![vec!["Dato".to_owned()]]))
            .unwrap();
        OfficeFormat::PowerPoint.export(&state.document).unwrap()
    };

    let format = wire::DocumentFormat::Pptx.0;
    {
        let mut result = Buffer(TsByteSlice::EMPTY);
        assert_eq!(
            unsafe { ts_doc_export(doc.0, format, &mut result.0) },
            TsResultCode::Ok
        );
        let bytes = unsafe { slice::from_raw_parts(result.0.ptr, result.0.len) };
        assert_eq!(bytes, expected);
    }

    handle
        .state
        .lock()
        .unwrap()
        .document
        .insert_academic(
            0,
            AcademicBlock::Citation {
                author: "Autor".to_owned(),
                title: "Título".to_owned(),
                year: "2026".to_owned(),
                publication: String::new(),
                identifier: String::new(),
            },
        )
        .unwrap();
    let mut result = Buffer(TsByteSlice::EMPTY);
    assert_eq!(
        unsafe { ts_doc_export(doc.0, format, &mut result.0) },
        TsResultCode::AcademicExportRequiresLatex
    );
    assert!(result.0.ptr.is_null());
    assert_eq!(result.0.len, 0);
}

#[test]
fn native_pdf_export_returns_selectable_document_stream() {
    let doc = DocumentHandle::new();
    let edit = make_edit("Medición, acústica y conclusión.");
    let mut event = Buffer(TsByteSlice::EMPTY);
    assert_eq!(
        unsafe { ts_doc_dispatch(doc.0, edit.0.ptr, edit.0.len, &mut event.0) },
        TsResultCode::Ok
    );
    let mut result = Buffer(TsByteSlice::EMPTY);
    assert_eq!(
        unsafe { ts_doc_export(doc.0, wire::DocumentFormat::Pdf.0, &mut result.0) },
        TsResultCode::Ok
    );
    let bytes = unsafe { slice::from_raw_parts(result.0.ptr, result.0.len) };
    assert!(bytes.starts_with(b"%PDF-"));
    assert!(
        bytes
            .windows(b"/ToUnicode".len())
            .any(|marker| marker == b"/ToUnicode")
    );
}
