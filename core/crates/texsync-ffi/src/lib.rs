// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! `texsync-ffi` exposes a clean, `flutter_rust_bridge`-ready API surface over the
//! TeXSync v4 Rust core (`texsync-layout`, `texsync-bib`, `texsync-sync`).

pub mod api;

pub use api::{
    ExportArtifact, FfiError, LatencyStats, SessionManager, SessionSummary, TargetFormat,
    TextEditRequest, apply_text_edit, export_docx, export_pdf, export_pptx, get_latency_stats,
    open_latex, render_display_list,
};
