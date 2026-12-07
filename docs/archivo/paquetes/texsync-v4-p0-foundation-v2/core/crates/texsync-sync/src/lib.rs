// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-sync`: Canonical atomic transaction engine (`CanonicalSyncEngine`)
//! operating directly on `texsync_ir::schema::IrDocument` plus CRDT persistence
//! and causal head tracking (`CrdtDocumentStore`, `InMemoryCrdtStore`, and
//! `AutomergeCrdtStore` behind `feature = "automerge-crdt"`).

#![forbid(unsafe_code)]

pub mod automerge_store;
pub mod canonical_engine;

pub use automerge_store::{
    CrdtDocumentStore, CrdtHead, CrdtSnapshot, CrdtStoreError, InMemoryCrdtStore,
};
#[cfg(feature = "automerge-crdt")]
pub use automerge_store::AutomergeCrdtStore;

pub use canonical_engine::{
    CanonicalCommand, CanonicalSyncEngine, CanonicalSyncError, CanonicalTransaction,
};
