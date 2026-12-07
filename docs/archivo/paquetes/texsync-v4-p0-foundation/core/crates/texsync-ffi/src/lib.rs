// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-ffi` exposes a panic-safe, `flutter_rust_bridge`-ready API surface over the
//! real TeXSync v4 Rust core crates (`texsync-ir`, `texsync-latex`, `texsync-math`,
//! `texsync-ooxml`, `texsync-bib`, `texsync-layout`, `texsync-sync`).
//!
//! All parsing, OOXML packaging, layout, bibliography, security limits, and
//! synchronization logic is delegated directly to the specialized workspace crates—zero
//! duplicated engines.

pub mod api;

pub use api::{
    BibEntryDto, ExportArtifact, FfiError, HitTestResult, LatencyStats, MAX_INPUT_BYTES,
    MAX_SESSIONS, OfficeComApp, PdfBackendRequest, ResourceLimits, SessionManager, SessionSummary,
    TargetFormat, TextEditRequest, apply_text_edit, close_session, emit_latex, export_docx,
    export_pdf, export_pptx, get_latency_stats, hit_test, import_docx, import_pptx, open_latex,
    parse_bibtex_entries, redo, render_display_list, undo, validate_safe_rel_path,
};
