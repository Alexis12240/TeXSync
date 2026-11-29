//! C ABI for the TeXSync document core.

use std::panic::{AssertUnwindSafe, catch_unwind};
use std::{ptr, slice};

use flatbuffers::FlatBufferBuilder;
use texsync_ir::Document;

#[allow(warnings, clippy::all, unsafe_op_in_unsafe_fn)]
#[path = "generated/contract_generated.rs"]
mod generated;

use generated::te_xsync::protocol as wire;

pub struct TsDocHandle(Document);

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

    fn from_buffer(buffer: &[u8]) -> Self {
        let bytes = Box::into_raw(Box::<[u8]>::from(buffer));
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
}

#[unsafe(no_mangle)]
pub extern "C" fn ts_doc_new() -> *mut TsDocHandle {
    catch_unwind(|| Box::into_raw(Box::new(TsDocHandle(Document::default()))))
        .unwrap_or(ptr::null_mut())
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

/// Applies an edit. An error leaves the output slice empty.
///
/// # Safety
/// A non-null document must be a live handle with exclusive access for the call.
/// A non-null command must point to `command_len` readable bytes. A non-null output
/// must be aligned, writable and disjoint from the handle and command.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_dispatch(
    doc: *mut TsDocHandle,
    command: *const u8,
    command_len: usize,
    out: *mut TsByteSlice,
) -> TsResultCode {
    let operation = || {
        let doc = unsafe { doc.as_mut() }.ok_or(TsResultCode::InvalidArg)?;
        if command.is_null() || command_len > isize::MAX as usize {
            return Err(TsResultCode::InvalidArg);
        }

        let bytes = unsafe { slice::from_raw_parts(command, command_len) };
        let edit = read_message(bytes)?
            .payload_as_edit_command()
            .ok_or(TsResultCode::InvalidArg)?;
        let revision = doc.0.set_text(edit.text());

        let mut builder = FlatBufferBuilder::new();
        let event = wire::ChangeEvent::create(&mut builder, &wire::ChangeEventArgs { revision });
        Ok(finish_message(
            builder,
            wire::Payload::ChangeEvent,
            event.as_union_value(),
        ))
    };
    unsafe { respond(out, operation) }
}

/// Projects the current document for the supplied viewport. An error leaves the output empty.
///
/// # Safety
/// Non-null pointers must refer to a live, readable handle, readable viewport slice
/// and bytes, and aligned writable output storage disjoint from the inputs.
/// The handle may not be mutated or freed during the call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_render(
    doc: *const TsDocHandle,
    viewport: *const TsByteSlice,
    out: *mut TsByteSlice,
) -> TsResultCode {
    let operation = || {
        let doc = unsafe { doc.as_ref() }.ok_or(TsResultCode::InvalidArg)?;
        let viewport = unsafe { viewport.as_ref() }.ok_or(TsResultCode::InvalidArg)?;
        if viewport.ptr.is_null() || viewport.len > isize::MAX as usize {
            return Err(TsResultCode::InvalidArg);
        }

        let request = unsafe { slice::from_raw_parts(viewport.ptr, viewport.len) };
        let width = read_message(request)?
            .payload_as_viewport()
            .ok_or(TsResultCode::InvalidArg)?
            .width();
        if !width.is_finite() || width <= 0.0 {
            return Err(TsResultCode::InvalidArg);
        }

        let run = texsync_layout::layout_document(&doc.0, width);
        let mut builder = FlatBufferBuilder::new();
        let text = builder.create_string(run.text);
        let frame = wire::DisplayList::create(
            &mut builder,
            &wire::DisplayListArgs {
                revision: doc.0.revision(),
                text: Some(text),
                x: run.x,
                y: run.y,
                width: run.width,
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

/// Reserves the export entry point for the format adapters. Output is empty in this phase.
///
/// # Safety
/// A non-null handle must be live. A non-null output must be aligned, writable
/// and disjoint from the handle.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_export(
    doc: *const TsDocHandle,
    _format_id: u32,
    out: *mut TsByteSlice,
) -> TsResultCode {
    if out.is_null() {
        return TsResultCode::InvalidArg;
    }
    unsafe { out.write(TsByteSlice::EMPTY) };
    if doc.is_null() {
        TsResultCode::InvalidArg
    } else {
        TsResultCode::NotImplemented
    }
}

/// Releases a buffer returned by this library.
///
/// # Safety
/// A nonempty slice must be the original, still-live output of an ABI call.
/// Callers must stop using the bytes before releasing the buffer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_buffer_free(buffer: TsByteSlice) {
    if !buffer.ptr.is_null() {
        let bytes = ptr::slice_from_raw_parts_mut(buffer.ptr, buffer.len);
        unsafe { drop(Box::from_raw(bytes)) };
    }
}

/// Releases a document.
///
/// # Safety
/// A non-null pointer must be a live handle with no outstanding calls.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn ts_doc_free(doc: *mut TsDocHandle) {
    if !doc.is_null() {
        unsafe { drop(Box::from_raw(doc)) };
    }
}

#[cfg(test)]
mod tests;
