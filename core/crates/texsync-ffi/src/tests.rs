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

fn make_viewport(width: f32) -> Buffer {
    let mut builder = FlatBufferBuilder::new();
    let viewport = wire::Viewport::create(
        &mut builder,
        &wire::ViewportArgs {
            width,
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

    let viewport = make_viewport(500.0);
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
    let wrong_payload = make_viewport(500.0);
    let invalid_width = make_viewport(f32::NAN);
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
fn export_returns_office_packages_for_the_current_document() {
    let doc = DocumentHandle::new();
    let edit = make_edit("Contenido de Word");
    let mut event = Buffer(TsByteSlice::EMPTY);
    assert_eq!(
        unsafe { ts_doc_dispatch(doc.0, edit.0.ptr, edit.0.len, &mut event.0) },
        TsResultCode::Ok
    );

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
        assert_eq!(bytes, format.export(&unsafe { &*doc.0 }.0).unwrap());
    }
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
