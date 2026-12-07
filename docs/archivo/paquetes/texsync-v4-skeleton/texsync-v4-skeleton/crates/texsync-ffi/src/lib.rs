//! Frontera única FFI desacoplada de la UI (WinUI 3, Uno Material o Flutter + FRB).

use std::sync::Mutex;
use texsync_ir::{DocumentMode, IrDocument};

pub struct SessionHandle {
    pub doc: Mutex<IrDocument>,
}

impl SessionHandle {
    pub fn new(mode: DocumentMode) -> Self {
        Self {
            doc: Mutex::new(IrDocument {
                mode,
                preamble_raw: String::new(),
                nodes: Vec::new(),
            }),
        }
    }
}
