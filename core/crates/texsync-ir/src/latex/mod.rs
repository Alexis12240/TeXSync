// SPDX-License-Identifier: Apache-2.0
mod model;
mod surgical_sync;

pub use model::{ProjectSymbolTable, SourceEdit, TypesettingEngine};
pub use surgical_sync::{SyncRevisionGuard, apply_surgical_edits};
