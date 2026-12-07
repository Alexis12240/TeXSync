// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-ffi` exposes a single-source-of-truth, panic-safe,
//! `flutter_rust_bridge` 2.13-ready API surface over the TeXSync v4 Rust core
//! crates (`texsync-ir`, `texsync-latex`, `texsync-math`, `texsync-ooxml`,
//! `texsync-bib`, `texsync-layout`, `texsync-sync`, `texsync-pkg`).
//!
//! # Zero Split-Brain Guarantee
//! Each active editing session owns **exactly one** mutable
//! `texsync_ir::IrDocument` inside [`texsync_sync::CanonicalSyncEngine`].
//! Layout/hit-testing, OOXML `.docx`/`.pptx` codecs, LaTeX emission, atomic
//! disk persistence, TinyTeX compilation, SyncTeX, and CRDT state all read
//! directly from or delegate to that canonical IR without parallel document
//! copies or inline translation layers.

#![forbid(unsafe_code)]

pub mod api;

pub use api::{
    BibEntryDto, CompileResultDto, ExportArtifact, FfiError, HitTestResult, LatencyStats,
    MAX_INPUT_BYTES, MAX_SESSIONS, OfficeComApp, PdfBackendRequest, ResourceLimits, SaveResultDto,
    SessionManager, SessionSummary, TargetFormat, TextEditRequest, apply_text_edit, close_session,
    compile_latex, crdt_heads, crdt_merge, crdt_snapshot, emit_latex, export_docx, export_pdf,
    export_pptx, get_latency_stats, hit_test, import_docx, import_pptx, load_synctex, open_latex,
    open_user_file, parse_bibtex_entries, redo, render_display_list, save_document_atomic,
    synctex_forward, synctex_reverse, undo, validate_safe_rel_path,
};
