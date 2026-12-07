// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! High-level FFI API ready for `flutter_rust_bridge` 2.9 code generation.
//!
//! Key architectural guarantees (P0.3):
//! - **Zero duplicated engines:** delegates LaTeX parsing/emission to `texsync-latex`,
//!   OOXML `.docx`/`.pptx` encoding/decoding to `texsync-ooxml`, math AST/OMML to
//!   `texsync-math`, bibliography parsing/formatting to `texsync-bib`, layout/PDF to
//!   `texsync-layout`, atomic undo/redo transactions to `texsync-sync`, and security
//!   invariants (`ResourceLimits`, `OfficeComApp`, `validate_safe_rel_path`) to `texsync-ir`.
//! - **Per-session locking:** [`SessionManager`] stores sessions in
//!   `RwLock<HashMap<String, Arc<Mutex<SessionEntry>>>>` so layout and export never hold
//!   a global lock across concurrent sessions.
//! - **Panic & boundary safety:** every top-level FFI entrypoint is wrapped in
//!   `std::panic::catch_unwind` and enforces [`MAX_INPUT_BYTES`], [`MAX_SESSIONS`], and
//!   [`validate_safe_rel_path`].
//! - **Honest telemetry:** every latency metric is measured with [`std::time::Instant`].

use std::collections::HashMap;
use std::fmt;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex, OnceLock, RwLock};
use std::time::Instant;

use texsync_bib::{
    CitationStyle, format_apa, format_ieee, generate_word_citation_field, parse_bibtex,
};
use texsync_ir::{
    DocumentMode, IrDocument as CanonicalIrDocument, IrNode as CanonicalIrNode,
    IrNodeKind as CanonicalIrNodeKind, RawTex, TextStyle as CanonicalTextStyle,
};
pub use texsync_ir::{
    MAX_INPUT_BYTES, MAX_SESSIONS, OfficeComApp, ResourceLimits, validate_safe_rel_path,
};
use texsync_latex::{IncrementalLatexEngine, emit_latex as latex_emit_document};
use texsync_layout::{
    DisplayList, FigureAnchor, IrDocument as LayoutIrDocument, IrNodeKind as LayoutIrNodeKind,
    LatexEngine, NodeId, PageGeometry, PageLayoutEngine, PdfExportBackend, PdfExportOptions,
    TextStyle as LayoutTextStyle, export_pdf as layout_export_pdf,
};
use texsync_math::latex_to_ast;
use texsync_ooxml::{
    BlockNode, DocumentIr, DocxCodec, FigureIr, InlineNode, OoxmlCodec, OoxmlPackage, PptxCodec,
    PresentationIr, SlideIr, SlideLayoutKind, TableCellIr, TableIr,
};
use texsync_sync::{IrCommand, SyncEngine};

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

fn validate_input_size(limits: &ResourceLimits, len: usize, field_name: &str) -> Result<(), FfiError> {
    limits.validate_input_bytes(len).map_err(|_| FfiError::InputTooLarge {
        field: field_name.to_owned(),
        actual_bytes: len,
        max_bytes: limits.max_input_bytes,
    })
}

/// FFI-safe PDF export backend selector using the closed [`OfficeComApp`] enum from `texsync-ir`.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum PdfBackendRequest {
    /// Native `%PDF-1.7` vector stream emitted directly from [`DisplayList`].
    #[default]
    OfficeDisplayListVector,
    /// Windows Microsoft Office COM automation restricted to [`OfficeComApp`].
    WindowsOfficeComExact {
        app: OfficeComApp,
        preserve_bookmarks: bool,
    },
    /// Local TinyTeX compilation with a validated relative working directory.
    LatexTinyTex {
        engine: LatexEngine,
        working_dir: String,
    },
}

impl PdfBackendRequest {
    fn to_layout_backend(&self) -> Result<PdfExportBackend, FfiError> {
        match self {
            Self::OfficeDisplayListVector => Ok(PdfExportBackend::OfficeDisplayListVector),
            Self::WindowsOfficeComExact {
                app,
                preserve_bookmarks,
            } => Ok(PdfExportBackend::WindowsOfficeComExact {
                prog_id: app.prog_id().to_owned(),
                preserve_bookmarks: *preserve_bookmarks,
            }),
            Self::LatexTinyTex {
                engine,
                working_dir,
            } => {
                let safe_dir = validate_safe_rel_path(working_dir)
                    .map_err(|e| FfiError::InvalidPath(e.to_string()))?;
                Ok(PdfExportBackend::LatexTinyTex {
                    engine: *engine,
                    working_dir: safe_dir,
                })
            }
        }
    }
}

/// Target page or slide geometry selected when opening a LaTeX document.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum TargetFormat {
    WordA4,
    WordLetter,
    PowerPoint16x9Wide,
    PowerPoint16x9Standard,
}

impl TargetFormat {
    #[must_use]
    pub const fn to_geometry(self) -> PageGeometry {
        match self {
            Self::WordA4 => PageGeometry::word_a4(),
            Self::WordLetter => PageGeometry::word_letter(),
            Self::PowerPoint16x9Wide => PageGeometry::powerpoint_16_9_960(),
            Self::PowerPoint16x9Standard => PageGeometry::powerpoint_16_9_720(),
        }
    }

    #[must_use]
    pub const fn default_mode(self) -> DocumentMode {
        match self {
            Self::WordA4 | Self::WordLetter => DocumentMode::Article,
            Self::PowerPoint16x9Wide | Self::PowerPoint16x9Standard => DocumentMode::Beamer16x9,
        }
    }
}

/// Lightweight summary returned after opening, importing, or mutating a session.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct SessionSummary {
    pub session_id: String,
    pub title: String,
    pub node_count: usize,
    pub revision: u64,
    pub page_count: usize,
    pub can_undo: bool,
    pub can_redo: bool,
}

/// FFI-friendly text edit payload mapped to [`IrCommand::ApplyTextEdit`].
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct TextEditRequest {
    pub node_id: u64,
    pub byte_start: usize,
    pub byte_end: usize,
    pub replacement: String,
}

/// Result of hit-testing a point `(x_pt, y_pt)` on a rendered page.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct HitTestResult {
    pub page: usize,
    pub node_id: u64,
    pub x_pt: f32,
    pub y_pt: f32,
}

/// Binary export artifact returned to Flutter (PDF, DOCX, or PPTX).
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct ExportArtifact {
    pub mime_type: String,
    pub suggested_filename: String,
    pub bytes: Vec<u8>,
    pub warnings: Vec<String>,
}

/// FFI-safe parsed bibliography entry with formatted citations.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct BibEntryDto {
    pub cite_key: String,
    pub entry_type: String,
    pub title: String,
    pub year: String,
    pub authors: Vec<String>,
    pub formatted_reference: String,
    pub in_text_citation: String,
    pub word_instr_text: String,
    pub zotero_field_code: String,
}

/// Aggregated latency telemetry across FFI operations in milliseconds.
///
/// Every value is measured directly with [`std::time::Instant`]; untouched operations
/// report `0.0` ms and `total_operations == 0`.
#[derive(Debug, Clone, PartialEq, Default)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct LatencyStats {
    pub open_latex_avg_ms: f64,
    pub apply_text_edit_avg_ms: f64,
    pub emit_latex_avg_ms: f64,
    pub render_display_list_avg_ms: f64,
    pub export_pdf_avg_ms: f64,
    pub export_docx_avg_ms: f64,
    pub import_docx_avg_ms: f64,
    pub export_pptx_avg_ms: f64,
    pub import_pptx_avg_ms: f64,
    pub last_render_ms: f64,
    pub total_operations: u64,
}

/// FFI error type serialized cleanly across the Dart/Rust boundary.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum FfiError {
    SessionNotFound(String),
    SessionLimitExceeded {
        max: usize,
    },
    InputTooLarge {
        field: String,
        actual_bytes: usize,
        max_bytes: usize,
    },
    InvalidPath(String),
    SyncFailed(String),
    OoxmlFailed(String),
    BibParseFailed(String),
    ExportFailed(String),
    LockPoisoned,
    InternalPanic(String),
}

impl fmt::Display for FfiError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::SessionNotFound(id) => write!(f, "session '{id}' not found"),
            Self::SessionLimitExceeded { max } => {
                write!(f, "maximum concurrent session limit ({max}) reached")
            }
            Self::InputTooLarge {
                field,
                actual_bytes,
                max_bytes,
            } => write!(
                f,
                "input '{field}' ({actual_bytes} bytes) exceeds maximum allowed {max_bytes} bytes"
            ),
            Self::InvalidPath(reason) => write!(f, "invalid relative path: {reason}"),
            Self::SyncFailed(msg) => write!(f, "sync error: {msg}"),
            Self::OoxmlFailed(msg) => write!(f, "OOXML codec error: {msg}"),
            Self::BibParseFailed(msg) => write!(f, "BibTeX parse error: {msg}"),
            Self::ExportFailed(msg) => write!(f, "export error: {msg}"),
            Self::LockPoisoned => write!(f, "internal synchronization lock poisoned"),
            Self::InternalPanic(msg) => {
                write!(f, "internal panic intercepted at FFI boundary: {msg}")
            }
        }
    }
}

impl std::error::Error for FfiError {}

#[derive(Debug, Default, Clone)]
struct OpMetric {
    count: u64,
    total_ms: f64,
    last_ms: f64,
}

impl OpMetric {
    fn record(&mut self, elapsed_ms: f64) {
        self.count += 1;
        self.total_ms += elapsed_ms;
        self.last_ms = elapsed_ms;
    }

    fn avg(&self) -> f64 {
        if self.count == 0 {
            0.0
        } else {
            self.total_ms / self.count as f64
        }
    }
}

#[derive(Debug, Default, Clone)]
struct TelemetryBook {
    open_latex: OpMetric,
    apply_text_edit: OpMetric,
    emit_latex: OpMetric,
    render_display_list: OpMetric,
    export_pdf: OpMetric,
    export_docx: OpMetric,
    import_docx: OpMetric,
    export_pptx: OpMetric,
    import_pptx: OpMetric,
}

impl TelemetryBook {
    fn snapshot(&self) -> LatencyStats {
        LatencyStats {
            open_latex_avg_ms: self.open_latex.avg(),
            apply_text_edit_avg_ms: self.apply_text_edit.avg(),
            emit_latex_avg_ms: self.emit_latex.avg(),
            render_display_list_avg_ms: self.render_display_list.avg(),
            export_pdf_avg_ms: self.export_pdf.avg(),
            export_docx_avg_ms: self.export_docx.avg(),
            import_docx_avg_ms: self.import_docx.avg(),
            export_pptx_avg_ms: self.export_pptx.avg(),
            import_pptx_avg_ms: self.import_pptx.avg(),
            last_render_ms: self.render_display_list.last_ms,
            total_operations: self.open_latex.count
                + self.apply_text_edit.count
                + self.emit_latex.count
                + self.render_display_list.count
                + self.export_pdf.count
                + self.export_docx.count
                + self.import_docx.count
                + self.export_pptx.count
                + self.import_pptx.count,
        }
    }
}

#[derive(Debug)]
struct SessionEntry {
    canonical_ir: CanonicalIrDocument,
    sync: SyncEngine,
    cached_display_list: Option<DisplayList>,
    telemetry: TelemetryBook,
}

impl SessionEntry {
    fn summary(&self, session_id: &str, page_count: usize) -> SessionSummary {
        SessionSummary {
            session_id: session_id.to_owned(),
            title: self.sync.document().title.clone(),
            node_count: self.sync.document().nodes.len(),
            revision: self.sync.revision(),
            page_count,
            can_undo: self.sync.can_undo(),
            can_redo: self.sync.can_redo(),
        }
    }

    fn sync_canonical_from_layout(&mut self) {
        let updated = layout_to_canonical_ir(self.sync.document(), &self.canonical_ir);
        self.canonical_ir = updated;
    }
}

/// Thread-safe manager owning active editing sessions with per-session locking.
///
/// Uses `RwLock<HashMap<String, Arc<Mutex<SessionEntry>>>>` so expensive layout,
/// export, and import operations never hold the global session table lock.
#[derive(Debug)]
pub struct SessionManager {
    sessions: RwLock<HashMap<String, Arc<Mutex<SessionEntry>>>>,
    next_id: AtomicU64,
    global_telemetry: Mutex<TelemetryBook>,
    layout_engine: PageLayoutEngine,
    limits: ResourceLimits,
}

impl Default for SessionManager {
    fn default() -> Self {
        Self::new()
    }
}

impl SessionManager {
    /// Creates a new [`SessionManager`] enforcing default [`ResourceLimits`] (`MAX_SESSIONS`).
    #[must_use]
    pub fn new() -> Self {
        Self::with_limits(ResourceLimits::new())
    }

    /// Creates a [`SessionManager`] with explicit [`ResourceLimits`].
    #[must_use]
    pub fn with_limits(mut limits: ResourceLimits) -> Self {
        limits.max_sessions = limits.max_sessions.max(1);
        Self {
            sessions: RwLock::new(HashMap::new()),
            next_id: AtomicU64::new(1),
            global_telemetry: Mutex::new(TelemetryBook::default()),
            layout_engine: PageLayoutEngine::default(),
            limits,
        }
    }

    /// Returns the number of currently active sessions.
    #[must_use]
    pub fn active_session_count(&self) -> usize {
        self.sessions.read().map_or(0, |map| map.len())
    }

    fn get_session_handle(&self, session_id: &str) -> Result<Arc<Mutex<SessionEntry>>, FfiError> {
        let sessions = self.sessions.read().map_err(|_| FfiError::LockPoisoned)?;
        sessions
            .get(session_id)
            .cloned()
            .ok_or_else(|| FfiError::SessionNotFound(session_id.to_owned()))
    }

    fn record_global<F>(&self, update: F)
    where
        F: FnOnce(&mut TelemetryBook),
    {
        if let Ok(mut book) = self.global_telemetry.lock() {
            update(&mut book);
        }
    }

    fn insert_new_session(
        &self,
        canonical_ir: CanonicalIrDocument,
        layout_doc: LayoutIrDocument,
        display_list: DisplayList,
        telemetry: TelemetryBook,
    ) -> Result<SessionSummary, FfiError> {
        let mut sessions = self.sessions.write().map_err(|_| FfiError::LockPoisoned)?;
        if sessions.len() >= self.limits.max_sessions {
            return Err(FfiError::SessionLimitExceeded {
                max: self.limits.max_sessions,
            });
        }

        let seq = self.next_id.fetch_add(1, Ordering::Relaxed);
        let session_id = format!("sess-{seq}");
        let page_count = display_list.page_count();
        let entry = SessionEntry {
            canonical_ir,
            sync: SyncEngine::new(layout_doc),
            cached_display_list: Some(display_list),
            telemetry,
        };
        let summary = entry.summary(&session_id, page_count);
        sessions.insert(session_id, Arc::new(Mutex::new(entry)));
        Ok(summary)
    }

    /// Parses LaTeX via `texsync-latex`, creates a session, and computes the initial layout.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::SessionLimitExceeded`], or
    /// [`FfiError::LockPoisoned`].
    pub fn open_latex(
        &self,
        latex_source: &str,
        format: TargetFormat,
    ) -> Result<SessionSummary, FfiError> {
        validate_input_size(&self.limits, latex_source.len(), "latex_source")?;
        let started = Instant::now();

        let seq_hint = self.next_id.load(Ordering::Relaxed);
        let engine = IncrementalLatexEngine::new(format!("doc-{seq_hint}"), latex_source);
        let mut canonical_ir = engine.document().clone();
        if canonical_ir.mode == DocumentMode::Article && format.default_mode().is_presentation() {
            canonical_ir.mode = format.default_mode();
        }

        let layout_doc = canonical_to_layout_ir(&canonical_ir, format.to_geometry());
        let display_list = self.layout_engine.layout(&layout_doc);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.open_latex.record(elapsed_ms);

        let summary = self.insert_new_session(canonical_ir, layout_doc, display_list, telemetry)?;
        self.record_global(|g| g.open_latex.record(elapsed_ms));
        Ok(summary)
    }

    /// Applies an atomic text edit via `texsync-sync` and refreshes layout under the session lock.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::SessionNotFound`],
    /// [`FfiError::SyncFailed`], or [`FfiError::LockPoisoned`].
    pub fn apply_text_edit(
        &self,
        session_id: &str,
        edit: TextEditRequest,
    ) -> Result<SessionSummary, FfiError> {
        validate_input_size(&self.limits, edit.replacement.len(), "replacement")?;
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let cmd = IrCommand::ApplyTextEdit {
            node_id: NodeId(edit.node_id),
            byte_start: edit.byte_start,
            byte_end: edit.byte_end,
            replacement: edit.replacement,
        };
        entry
            .sync
            .apply_command(cmd)
            .map_err(|e| FfiError::SyncFailed(e.to_string()))?;

        entry.sync_canonical_from_layout();
        let dl = self.layout_engine.layout(entry.sync.document());
        let page_count = dl.page_count();
        entry.cached_display_list = Some(dl);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.apply_text_edit.record(elapsed_ms);
        let summary = entry.summary(session_id, page_count);
        drop(entry);

        self.record_global(|g| g.apply_text_edit.record(elapsed_ms));
        Ok(summary)
    }

    /// Emits canonical LaTeX source from the session's IR via `texsync-latex::emit_latex`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::LockPoisoned`].
    pub fn emit_latex(&self, session_id: &str) -> Result<String, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let latex = latex_emit_document(&entry.canonical_ir);
        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.emit_latex.record(elapsed_ms);
        drop(entry);

        self.record_global(|g| g.emit_latex.record(elapsed_ms));
        Ok(latex)
    }

    /// Undoes the latest transaction via `texsync-sync` and updates layout.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::SyncFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn undo(&self, session_id: &str) -> Result<SessionSummary, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        entry
            .sync
            .undo()
            .map_err(|e| FfiError::SyncFailed(e.to_string()))?;
        entry.sync_canonical_from_layout();
        let dl = self.layout_engine.layout(entry.sync.document());
        let page_count = dl.page_count();
        entry.cached_display_list = Some(dl);
        Ok(entry.summary(session_id, page_count))
    }

    /// Re-applies the most recently undone transaction via `texsync-sync`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::SyncFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn redo(&self, session_id: &str) -> Result<SessionSummary, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        entry
            .sync
            .redo()
            .map_err(|e| FfiError::SyncFailed(e.to_string()))?;
        entry.sync_canonical_from_layout();
        let dl = self.layout_engine.layout(entry.sync.document());
        let page_count = dl.page_count();
        entry.cached_display_list = Some(dl);
        Ok(entry.summary(session_id, page_count))
    }

    /// Renders (or returns the up-to-date cached) [`DisplayList`] under the per-session lock.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::LockPoisoned`].
    pub fn render_display_list(&self, session_id: &str) -> Result<DisplayList, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let current_rev = entry.sync.revision();
        let dl = match &entry.cached_display_list {
            Some(cached) if cached.revision == current_rev => cached.clone(),
            _ => {
                let fresh = self.layout_engine.layout(entry.sync.document());
                entry.cached_display_list = Some(fresh.clone());
                fresh
            }
        };

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.render_display_list.record(elapsed_ms);
        drop(entry);

        self.record_global(|g| g.render_display_list.record(elapsed_ms));
        Ok(dl)
    }

    /// Hit-tests `(x_pt, y_pt)` on `page` against the session's [`DisplayList`].
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::LockPoisoned`].
    pub fn hit_test(
        &self,
        session_id: &str,
        page: usize,
        x_pt: f32,
        y_pt: f32,
    ) -> Result<Option<HitTestResult>, FfiError> {
        let dl = self.render_display_list(session_id)?;
        Ok(dl.hit_test(page, x_pt, y_pt).map(|node_id| HitTestResult {
            page,
            node_id: node_id.0,
            x_pt,
            y_pt,
        }))
    }

    /// Exports the session's [`DisplayList`] to PDF via `texsync-layout::export_pdf`.
    ///
    /// Uses closed [`OfficeComApp`] variants for Windows Office COM automation.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::InvalidPath`],
    /// [`FfiError::ExportFailed`], or [`FfiError::LockPoisoned`].
    pub fn export_pdf(
        &self,
        session_id: &str,
        backend: &PdfBackendRequest,
    ) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let layout_backend = backend.to_layout_backend()?;
        let dl = self.render_display_list(session_id)?;

        let result = layout_export_pdf(&dl, &layout_backend, &PdfExportOptions::default())
            .map_err(|e| FfiError::ExportFailed(e.to_string()))?;

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        if let Ok(handle) = self.get_session_handle(session_id)
            && let Ok(mut entry) = handle.lock()
        {
            entry.telemetry.export_pdf.record(elapsed_ms);
        }
        self.record_global(|g| g.export_pdf.record(elapsed_ms));

        let filename = format!("{}.pdf", slugify(&dl.document_title));
        Ok(ExportArtifact {
            mime_type: "application/pdf".to_owned(),
            suggested_filename: filename,
            bytes: result.bytes,
            warnings: result.warnings,
        })
    }

    /// Exports the session to OOXML `.docx` by delegating to `texsync_ooxml::DocxCodec`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::OoxmlFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn export_docx(&self, session_id: &str) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let (canonical_ir, title) = {
            let entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
            (
                entry.canonical_ir.clone(),
                entry.sync.document().title.clone(),
            )
        };

        let docx_ir = canonical_to_docx_ir(&canonical_ir);
        let package = DocxCodec
            .encode(&docx_ir)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
        let bytes = package.to_zip_bytes();

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        if let Ok(mut entry) = handle.lock() {
            entry.telemetry.export_docx.record(elapsed_ms);
        }
        self.record_global(|g| g.export_docx.record(elapsed_ms));

        Ok(ExportArtifact {
            mime_type: "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
                .to_owned(),
            suggested_filename: format!("{}.docx", slugify(&title)),
            bytes,
            warnings: Vec::new(),
        })
    }

    /// Imports an OOXML `.docx` archive via `texsync_ooxml::DocxCodec` into a new session.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::InvalidPath`],
    /// [`FfiError::OoxmlFailed`], [`FfiError::SessionLimitExceeded`], or
    /// [`FfiError::LockPoisoned`].
    pub fn import_docx(
        &self,
        docx_bytes: &[u8],
        source_rel_path: Option<&str>,
    ) -> Result<SessionSummary, FfiError> {
        validate_input_size(&self.limits, docx_bytes.len(), "docx_bytes")?;
        let safe_path = source_rel_path
            .map(|p| validate_safe_rel_path(p).map_err(|e| FfiError::InvalidPath(e.to_string())))
            .transpose()?;
        let started = Instant::now();

        let package = OoxmlPackage::from_zip_bytes(docx_bytes)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
        let docx_ir = DocxCodec
            .decode(&package)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;

        let doc_id = safe_path.unwrap_or_else(|| {
            format!("docx-{}", self.next_id.load(Ordering::Relaxed))
        });
        let canonical_ir = docx_to_canonical_ir(&doc_id, &docx_ir);
        let layout_doc = canonical_to_layout_ir(&canonical_ir, PageGeometry::word_a4());
        let display_list = self.layout_engine.layout(&layout_doc);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.import_docx.record(elapsed_ms);

        let summary = self.insert_new_session(canonical_ir, layout_doc, display_list, telemetry)?;
        self.record_global(|g| g.import_docx.record(elapsed_ms));
        Ok(summary)
    }

    /// Exports the session to OOXML `.pptx` by delegating to `texsync_ooxml::PptxCodec`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::OoxmlFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn export_pptx(&self, session_id: &str) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let (canonical_ir, title) = {
            let entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
            (
                entry.canonical_ir.clone(),
                entry.sync.document().title.clone(),
            )
        };

        let pptx_ir = canonical_to_pptx_ir(&canonical_ir);
        let package = PptxCodec
            .encode(&pptx_ir)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
        let bytes = package.to_zip_bytes();

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        if let Ok(mut entry) = handle.lock() {
            entry.telemetry.export_pptx.record(elapsed_ms);
        }
        self.record_global(|g| g.export_pptx.record(elapsed_ms));

        Ok(ExportArtifact {
            mime_type: "application/vnd.openxmlformats-officedocument.presentationml.presentation"
                .to_owned(),
            suggested_filename: format!("{}.pptx", slugify(&title)),
            bytes,
            warnings: Vec::new(),
        })
    }

    /// Imports an OOXML `.pptx` archive via `texsync_ooxml::PptxCodec` into a new session.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::InvalidPath`],
    /// [`FfiError::OoxmlFailed`], [`FfiError::SessionLimitExceeded`], or
    /// [`FfiError::LockPoisoned`].
    pub fn import_pptx(
        &self,
        pptx_bytes: &[u8],
        source_rel_path: Option<&str>,
    ) -> Result<SessionSummary, FfiError> {
        validate_input_size(&self.limits, pptx_bytes.len(), "pptx_bytes")?;
        let safe_path = source_rel_path
            .map(|p| validate_safe_rel_path(p).map_err(|e| FfiError::InvalidPath(e.to_string())))
            .transpose()?;
        let started = Instant::now();

        let package = OoxmlPackage::from_zip_bytes(pptx_bytes)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
        let pptx_ir = PptxCodec
            .decode(&package)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;

        let doc_id = safe_path.unwrap_or_else(|| {
            format!("pptx-{}", self.next_id.load(Ordering::Relaxed))
        });
        let canonical_ir = pptx_to_canonical_ir(&doc_id, &pptx_ir);
        let layout_doc = canonical_to_layout_ir(&canonical_ir, PageGeometry::powerpoint_16_9_960());
        let display_list = self.layout_engine.layout(&layout_doc);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.import_pptx.record(elapsed_ms);

        let summary = self.insert_new_session(canonical_ir, layout_doc, display_list, telemetry)?;
        self.record_global(|g| g.import_pptx.record(elapsed_ms));
        Ok(summary)
    }

    /// Parses a BibTeX string via `texsync-bib` and formats each entry in APA 7 or IEEE.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`] or [`FfiError::BibParseFailed`].
    pub fn parse_bibtex_entries(
        &self,
        bibtex_source: &str,
        style: CitationStyle,
    ) -> Result<Vec<BibEntryDto>, FfiError> {
        validate_input_size(&self.limits, bibtex_source.len(), "bibtex_source")?;
        let db = parse_bibtex(bibtex_source)
            .map_err(|e| FfiError::BibParseFailed(e.to_string()))?;

        let entries = db
            .entries
            .iter()
            .enumerate()
            .map(|(idx, entry)| {
                let citation_num = idx + 1;
                let formatted_reference = match style {
                    CitationStyle::Apa7 => format_apa(entry),
                    CitationStyle::Ieee => format_ieee(entry, citation_num),
                };
                let word_field = generate_word_citation_field(entry, style, citation_num);
                let authors = entry
                    .authors()
                    .into_iter()
                    .map(|a| {
                        if a.given.is_empty() {
                            a.family
                        } else {
                            format!("{}, {}", a.family, a.given)
                        }
                    })
                    .collect();

                BibEntryDto {
                    cite_key: entry.cite_key.clone(),
                    entry_type: entry.entry_type.csl_type().to_owned(),
                    title: entry.title().to_owned(),
                    year: entry.year().to_owned(),
                    authors,
                    formatted_reference,
                    in_text_citation: word_field.display_text,
                    word_instr_text: word_field.word_instr_text,
                    zotero_field_code: word_field.zotero_field_code,
                }
            })
            .collect();

        Ok(entries)
    }

    /// Closes an active session and releases its memory slot.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] if the session does not exist, or
    /// [`FfiError::LockPoisoned`].
    pub fn close_session(&self, session_id: &str) -> Result<(), FfiError> {
        let mut sessions = self.sessions.write().map_err(|_| FfiError::LockPoisoned)?;
        sessions
            .remove(session_id)
            .map(|_| ())
            .ok_or_else(|| FfiError::SessionNotFound(session_id.to_owned()))
    }

    /// Returns measured latency statistics for a specific session, or global aggregates when `None`.
    #[must_use]
    pub fn get_latency_stats(&self, session_id: Option<&str>) -> LatencyStats {
        if let Some(id) = session_id {
            let Ok(handle) = self.get_session_handle(id) else {
                return LatencyStats::default();
            };
            let Ok(entry) = handle.lock() else {
                return LatencyStats::default();
            };
            entry.telemetry.snapshot()
        } else {
            self.global_telemetry
                .lock()
                .map_or_else(|_| LatencyStats::default(), |g| g.snapshot())
        }
    }
}

// ---------------------------------------------------------------------------
// Panic-safe FFI boundary helper + global flutter_rust_bridge entrypoints
// ---------------------------------------------------------------------------

fn panic_payload_to_string(payload: Box<dyn std::any::Any + Send>) -> String {
    if let Some(s) = payload.downcast_ref::<&str>() {
        (*s).to_owned()
    } else if let Some(s) = payload.downcast_ref::<String>() {
        s.clone()
    } else {
        "unknown panic payload".to_owned()
    }
}

/// Executes an FFI closure inside `std::panic::catch_unwind`, preventing UB across FFI.
fn catch_unwind_ffi<T, F>(f: F) -> Result<T, FfiError>
where
    F: FnOnce() -> Result<T, FfiError>,
{
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(res) => res,
        Err(payload) => Err(FfiError::InternalPanic(panic_payload_to_string(payload))),
    }
}

fn global_manager() -> &'static SessionManager {
    static INSTANCE: OnceLock<SessionManager> = OnceLock::new();
    INSTANCE.get_or_init(SessionManager::new)
}

/// Top-level `flutter_rust_bridge` entrypoint: opens a LaTeX source document.
///
/// # Errors
/// Returns [`FfiError`] on validation failure, session limit exhaustion, or intercepted panic.
pub fn open_latex(latex_source: String, format: TargetFormat) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().open_latex(&latex_source, format))
}

/// Top-level `flutter_rust_bridge` entrypoint: applies an atomic text edit to an open session.
///
/// # Errors
/// Returns [`FfiError`] if the session or byte range is invalid.
pub fn apply_text_edit(
    session_id: String,
    edit: TextEditRequest,
) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().apply_text_edit(&session_id, edit))
}

/// Top-level `flutter_rust_bridge` entrypoint: emits canonical LaTeX from an open session.
///
/// # Errors
/// Returns [`FfiError`] if the session does not exist.
pub fn emit_latex(session_id: String) -> Result<String, FfiError> {
    catch_unwind_ffi(|| global_manager().emit_latex(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: undoes the last transaction in a session.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or the undo stack is empty.
pub fn undo(session_id: String) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().undo(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: redoes the last undone transaction in a session.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or the redo stack is empty.
pub fn redo(session_id: String) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().redo(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: renders the current [`DisplayList`].
///
/// # Errors
/// Returns [`FfiError`] if the session does not exist.
pub fn render_display_list(session_id: String) -> Result<DisplayList, FfiError> {
    catch_unwind_ffi(|| global_manager().render_display_list(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: hit-tests a coordinate on a rendered page.
///
/// # Errors
/// Returns [`FfiError`] if the session does not exist.
pub fn hit_test(
    session_id: String,
    page: usize,
    x_pt: f32,
    y_pt: f32,
) -> Result<Option<HitTestResult>, FfiError> {
    catch_unwind_ffi(|| global_manager().hit_test(&session_id, page, x_pt, y_pt))
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to PDF.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing, path validation fails, or export fails.
pub fn export_pdf(
    session_id: String,
    backend: PdfBackendRequest,
) -> Result<ExportArtifact, FfiError> {
    catch_unwind_ffi(|| global_manager().export_pdf(&session_id, &backend))
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to OOXML `.docx`.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or OOXML encoding fails.
pub fn export_docx(session_id: String) -> Result<ExportArtifact, FfiError> {
    catch_unwind_ffi(|| global_manager().export_docx(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: imports an OOXML `.docx` binary into a session.
///
/// # Errors
/// Returns [`FfiError`] on size/path validation failure, invalid OOXML, or session limit.
pub fn import_docx(
    docx_bytes: Vec<u8>,
    source_rel_path: Option<String>,
) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().import_docx(&docx_bytes, source_rel_path.as_deref()))
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to OOXML `.pptx`.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or OOXML encoding fails.
pub fn export_pptx(session_id: String) -> Result<ExportArtifact, FfiError> {
    catch_unwind_ffi(|| global_manager().export_pptx(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: imports an OOXML `.pptx` binary into a session.
///
/// # Errors
/// Returns [`FfiError`] on size/path validation failure, invalid OOXML, or session limit.
pub fn import_pptx(
    pptx_bytes: Vec<u8>,
    source_rel_path: Option<String>,
) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().import_pptx(&pptx_bytes, source_rel_path.as_deref()))
}

/// Top-level `flutter_rust_bridge` entrypoint: parses BibTeX entries via `texsync-bib`.
///
/// # Errors
/// Returns [`FfiError`] if input size exceeds [`MAX_INPUT_BYTES`] or BibTeX syntax is invalid.
pub fn parse_bibtex_entries(
    bibtex_source: String,
    style: CitationStyle,
) -> Result<Vec<BibEntryDto>, FfiError> {
    catch_unwind_ffi(|| global_manager().parse_bibtex_entries(&bibtex_source, style))
}

/// Top-level `flutter_rust_bridge` entrypoint: closes an active session and frees resources.
///
/// # Errors
/// Returns [`FfiError::SessionNotFound`] if the session does not exist.
pub fn close_session(session_id: String) -> Result<(), FfiError> {
    catch_unwind_ffi(|| global_manager().close_session(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: retrieves real measured latency telemetry.
#[must_use]
pub fn get_latency_stats(session_id: Option<String>) -> LatencyStats {
    catch_unwind(AssertUnwindSafe(|| {
        global_manager().get_latency_stats(session_id.as_deref())
    }))
    .unwrap_or_default()
}

// ---------------------------------------------------------------------------
// Thin representation adapters between canonical IR, layout IR, and OOXML IR
// (zero duplicated parsers, ZIP writers, or XML builders)
// ---------------------------------------------------------------------------

fn canonical_to_layout_ir(
    canonical: &CanonicalIrDocument,
    geometry: PageGeometry,
) -> LayoutIrDocument {
    let title = canonical
        .title
        .clone()
        .unwrap_or_else(|| "Untitled Document".to_owned());
    let mut doc = LayoutIrDocument::new(title, geometry);
    for node in &canonical.nodes {
        push_canonical_node_to_layout(&mut doc, node);
    }
    doc
}

fn push_canonical_node_to_layout(doc: &mut LayoutIrDocument, node: &CanonicalIrNode) {
    match &node.kind {
        CanonicalIrNodeKind::Heading { level, title, .. } => {
            doc.push_node(LayoutIrNodeKind::Heading {
                level: (*level).max(1),
                text: title.clone(),
            });
        }
        CanonicalIrNodeKind::SlideFrame {
            title, children, ..
        } => {
            if !doc.nodes.is_empty() {
                doc.push_node(LayoutIrNodeKind::SlideBreak);
            }
            if let Some(frame_title) = title {
                doc.push_node(LayoutIrNodeKind::Heading {
                    level: 1,
                    text: frame_title.clone(),
                });
            }
            for child in children {
                push_canonical_node_to_layout(doc, child);
            }
        }
        CanonicalIrNodeKind::Paragraph { children } => {
            let text = flatten_inline_children(children);
            if !text.is_empty() {
                doc.push_node(LayoutIrNodeKind::Paragraph {
                    text,
                    style: LayoutTextStyle::default(),
                });
            }
        }
        CanonicalIrNodeKind::TextRun { text, style } => {
            doc.push_node(LayoutIrNodeKind::Paragraph {
                text: text.clone(),
                style: canonical_style_to_layout(style),
            });
        }
        CanonicalIrNodeKind::MathInline { tex, .. } => {
            doc.push_node(LayoutIrNodeKind::MathBlock {
                latex: tex.clone(),
                display_mode: false,
            });
        }
        CanonicalIrNodeKind::MathBlock { tex, .. } => {
            doc.push_node(LayoutIrNodeKind::MathBlock {
                latex: tex.clone(),
                display_mode: true,
            });
        }
        CanonicalIrNodeKind::Figure {
            path,
            caption,
            width_emu,
            height_emu,
            ..
        } => {
            let width_pt = width_emu.map_or(280.0, |e| (e as f32) / 12_700.0);
            let height_pt = height_emu.map_or(160.0, |e| (e as f32) / 12_700.0);
            doc.push_node(LayoutIrNodeKind::Figure {
                asset_uri: path.clone(),
                caption: caption.clone().unwrap_or_default(),
                width_pt: width_pt.max(16.0),
                height_pt: height_pt.max(16.0),
                anchor: FigureAnchor::Inline,
            });
        }
        CanonicalIrNodeKind::Table { headers, rows, .. } => {
            let mut all_rows = Vec::with_capacity(rows.len() + usize::from(!headers.is_empty()));
            if !headers.is_empty() {
                all_rows.push(headers.clone());
            }
            all_rows.extend(rows.iter().cloned());
            doc.push_node(LayoutIrNodeKind::Table { rows: all_rows });
        }
        CanonicalIrNodeKind::Citation { keys, .. } => {
            let formatted = format!("[{}]", keys.join(", "));
            doc.push_node(LayoutIrNodeKind::Citation {
                keys: keys.clone(),
                formatted,
            });
        }
        CanonicalIrNodeKind::RawTex(raw) => {
            if !raw.source.trim().is_empty() {
                doc.push_node(LayoutIrNodeKind::Paragraph {
                    text: raw.source.clone(),
                    style: LayoutTextStyle::default(),
                });
            }
        }
    }
}

fn canonical_style_to_layout(style: &CanonicalTextStyle) -> LayoutTextStyle {
    let mut out = LayoutTextStyle::default();
    out.bold = style.bold;
    out.italic = style.italic;
    if let Some(sz) = style.font_size_tenths_pt {
        out.font_size_pt = f32::from(sz) / 10.0;
    }
    if let Some(family) = &style.font_family {
        out.font_family = family.clone();
    }
    out
}

fn flatten_inline_children(children: &[CanonicalIrNode]) -> String {
    let mut out = String::new();
    for child in children {
        match &child.kind {
            CanonicalIrNodeKind::TextRun { text, .. } => out.push_str(text),
            CanonicalIrNodeKind::MathInline { tex, .. } => {
                out.push('$');
                out.push_str(tex);
                out.push('$');
            }
            CanonicalIrNodeKind::Citation { keys, .. } => {
                out.push('[');
                out.push_str(&keys.join(", "));
                out.push(']');
            }
            CanonicalIrNodeKind::RawTex(raw) => out.push_str(&raw.source),
            _ => {}
        }
    }
    out
}

fn layout_to_canonical_ir(
    layout: &LayoutIrDocument,
    previous: &CanonicalIrDocument,
) -> CanonicalIrDocument {
    let mut doc = CanonicalIrDocument::new(previous.id.clone(), previous.mode);
    doc.class_options.clone_from(&previous.class_options);
    doc.title = Some(layout.title.clone());
    doc.author.clone_from(&previous.author);
    doc.date.clone_from(&previous.date);
    doc.preamble.clone_from(&previous.preamble);
    doc.ooxml_bag.clone_from(&previous.ooxml_bag);

    for node in &layout.nodes {
        let id = format!("n-{}", node.id.0);
        let canonical_node = match &node.kind {
            LayoutIrNodeKind::Heading { level, text } => CanonicalIrNode::new(
                id,
                CanonicalIrNodeKind::Heading {
                    level: *level,
                    title: text.clone(),
                    numbered: true,
                    label: None,
                },
            ),
            LayoutIrNodeKind::Paragraph { text, style } => CanonicalIrNode::new(
                id.clone(),
                CanonicalIrNodeKind::Paragraph {
                    children: vec![CanonicalIrNode::new(
                        format!("{id}-r0"),
                        CanonicalIrNodeKind::TextRun {
                            text: text.clone(),
                            style: CanonicalTextStyle {
                                bold: style.bold,
                                italic: style.italic,
                                ..CanonicalTextStyle::default()
                            },
                        },
                    )],
                },
            ),
            LayoutIrNodeKind::MathBlock {
                latex,
                display_mode,
            } => {
                if *display_mode {
                    CanonicalIrNode::new(
                        id,
                        CanonicalIrNodeKind::MathBlock {
                            tex: latex.clone(),
                            numbered: true,
                            environment: Some("equation".to_owned()),
                            label: None,
                            omml: None,
                        },
                    )
                } else {
                    CanonicalIrNode::new(
                        id,
                        CanonicalIrNodeKind::MathInline {
                            tex: latex.clone(),
                            omml: None,
                        },
                    )
                }
            }
            LayoutIrNodeKind::Figure {
                asset_uri,
                caption,
                width_pt,
                height_pt,
                ..
            } => CanonicalIrNode::new(
                id,
                CanonicalIrNodeKind::Figure {
                    path: asset_uri.clone(),
                    options: None,
                    caption: (!caption.is_empty()).then(|| caption.clone()),
                    label: None,
                    width_emu: Some((*width_pt * 12_700.0) as u64),
                    height_emu: Some((*height_pt * 12_700.0) as u64),
                },
            ),
            LayoutIrNodeKind::Table { rows } => {
                let (headers, body_rows) = match rows.split_first() {
                    Some((first, rest)) => (first.clone(), rest.to_vec()),
                    None => (Vec::new(), Vec::new()),
                };
                CanonicalIrNode::new(
                    id,
                    CanonicalIrNodeKind::Table {
                        caption: None,
                        label: None,
                        column_spec: None,
                        headers,
                        rows: body_rows,
                    },
                )
            }
            LayoutIrNodeKind::Citation { keys, .. } => CanonicalIrNode::new(
                id,
                CanonicalIrNodeKind::Citation {
                    keys: keys.clone(),
                    prenote: None,
                    postnote: None,
                    command: "cite".to_owned(),
                },
            ),
            LayoutIrNodeKind::SlideBreak => {
                CanonicalIrNode::new(id, CanonicalIrNodeKind::RawTex(RawTex::new(r"\newpage")))
            }
            LayoutIrNodeKind::HorizontalRule => {
                CanonicalIrNode::new(id, CanonicalIrNodeKind::RawTex(RawTex::new(r"\hrule")))
            }
            LayoutIrNodeKind::SvgGraphic { svg_data, .. } => {
                CanonicalIrNode::new(id, CanonicalIrNodeKind::RawTex(RawTex::new(svg_data)))
            }
        };
        doc.push_node(canonical_node);
    }

    doc.manifest.revision = layout.revision;
    doc.refresh_manifest();
    doc
}

fn canonical_to_docx_ir(canonical: &CanonicalIrDocument) -> DocumentIr {
    let mut blocks = Vec::new();
    for node in &canonical.nodes {
        push_canonical_node_to_ooxml_blocks(&mut blocks, node);
    }
    DocumentIr {
        title: canonical.title.clone(),
        blocks,
        bag: texsync_ooxml::OoxmlBag::default(),
    }
}

fn push_canonical_node_to_ooxml_blocks(blocks: &mut Vec<BlockNode>, node: &CanonicalIrNode) {
    match &node.kind {
        CanonicalIrNodeKind::Heading { level, title, .. } => {
            blocks.push(BlockNode::Heading {
                id: node.id.clone(),
                level: (*level).clamp(1, 3),
                inlines: vec![InlineNode::plain(title)],
            });
        }
        CanonicalIrNodeKind::SlideFrame {
            title, children, ..
        } => {
            if let Some(frame_title) = title {
                blocks.push(BlockNode::Heading {
                    id: format!("{}-title", node.id),
                    level: 1,
                    inlines: vec![InlineNode::plain(frame_title)],
                });
            }
            for child in children {
                push_canonical_node_to_ooxml_blocks(blocks, child);
            }
        }
        CanonicalIrNodeKind::Paragraph { children } => {
            let inlines = children
                .iter()
                .map(canonical_inline_to_ooxml)
                .collect::<Vec<_>>();
            if !inlines.is_empty() {
                blocks.push(BlockNode::Paragraph {
                    id: node.id.clone(),
                    inlines,
                });
            }
        }
        CanonicalIrNodeKind::TextRun { text, style } => {
            blocks.push(BlockNode::Paragraph {
                id: node.id.clone(),
                inlines: vec![InlineNode::Text {
                    text: text.clone(),
                    bold: style.bold,
                    italic: style.italic,
                    code: style.monospace,
                }],
            });
        }
        CanonicalIrNodeKind::MathInline { tex, .. } | CanonicalIrNodeKind::MathBlock { tex, .. } => {
            blocks.push(BlockNode::DisplayMath {
                id: node.id.clone(),
                latex: tex.clone(),
                ast: latex_to_ast(tex),
            });
        }
        CanonicalIrNodeKind::Table { headers, rows, .. } => {
            blocks.push(BlockNode::Table(TableIr {
                id: node.id.clone(),
                headers: headers
                    .iter()
                    .map(|h| TableCellIr {
                        inlines: vec![InlineNode::plain(h)],
                    })
                    .collect(),
                rows: rows
                    .iter()
                    .map(|row| {
                        row.iter()
                            .map(|cell| TableCellIr {
                                inlines: vec![InlineNode::plain(cell)],
                            })
                            .collect()
                    })
                    .collect(),
            }));
        }
        CanonicalIrNodeKind::Figure {
            path,
            caption,
            width_emu,
            height_emu,
            ..
        } => {
            blocks.push(BlockNode::Figure(FigureIr {
                id: node.id.clone(),
                rel_id: format!("rId_{}", node.id),
                target: path.clone(),
                alt_text: caption.clone().unwrap_or_else(|| path.clone()),
                caption: caption.clone(),
                width_emu: width_emu.unwrap_or(3_556_000),
                height_emu: height_emu.unwrap_or(2_032_000),
                media_bytes: None,
            }));
        }
        CanonicalIrNodeKind::Citation { keys, .. } => {
            blocks.push(BlockNode::Paragraph {
                id: node.id.clone(),
                inlines: vec![InlineNode::plain(format!("[{}]", keys.join(", ")))],
            });
        }
        CanonicalIrNodeKind::RawTex(raw) => {
            if !raw.source.trim().is_empty() {
                blocks.push(BlockNode::Paragraph {
                    id: node.id.clone(),
                    inlines: vec![InlineNode::plain(&raw.source)],
                });
            }
        }
    }
}

fn canonical_inline_to_ooxml(node: &CanonicalIrNode) -> InlineNode {
    match &node.kind {
        CanonicalIrNodeKind::TextRun { text, style } => InlineNode::Text {
            text: text.clone(),
            bold: style.bold,
            italic: style.italic,
            code: style.monospace,
        },
        CanonicalIrNodeKind::MathInline { tex, .. } => InlineNode::math_inline(tex),
        CanonicalIrNodeKind::Citation { keys, .. } => {
            InlineNode::plain(format!("[{}]", keys.join(", ")))
        }
        CanonicalIrNodeKind::RawTex(raw) => InlineNode::plain(&raw.source),
        _ => InlineNode::plain(""),
    }
}

fn docx_to_canonical_ir(doc_id: &str, docx: &DocumentIr) -> CanonicalIrDocument {
    let mut doc = CanonicalIrDocument::new(doc_id, DocumentMode::Article);
    doc.title.clone_from(&docx.title);
    for (idx, block) in docx.blocks.iter().enumerate() {
        doc.push_node(ooxml_block_to_canonical(block, idx));
    }
    doc.refresh_manifest();
    doc
}

fn ooxml_block_to_canonical(block: &BlockNode, idx: usize) -> CanonicalIrNode {
    match block {
        BlockNode::Heading { id, level, inlines } => CanonicalIrNode::new(
            id.clone(),
            CanonicalIrNodeKind::Heading {
                level: *level,
                title: flatten_ooxml_inlines(inlines),
                numbered: true,
                label: None,
            },
        ),
        BlockNode::Paragraph { id, inlines } => {
            let children = inlines
                .iter()
                .enumerate()
                .map(|(i, inl)| ooxml_inline_to_canonical(inl, format!("{id}-r{i}")))
                .collect();
            CanonicalIrNode::new(id.clone(), CanonicalIrNodeKind::Paragraph { children })
        }
        BlockNode::DisplayMath { id, latex, .. } => CanonicalIrNode::new(
            id.clone(),
            CanonicalIrNodeKind::MathBlock {
                tex: latex.clone(),
                numbered: true,
                environment: Some("equation".to_owned()),
                label: None,
                omml: None,
            },
        ),
        BlockNode::Table(tbl) => CanonicalIrNode::new(
            tbl.id.clone(),
            CanonicalIrNodeKind::Table {
                caption: None,
                label: None,
                column_spec: None,
                headers: tbl
                    .headers
                    .iter()
                    .map(|c| flatten_ooxml_inlines(&c.inlines))
                    .collect(),
                rows: tbl
                    .rows
                    .iter()
                    .map(|r| r.iter().map(|c| flatten_ooxml_inlines(&c.inlines)).collect())
                    .collect(),
            },
        ),
        BlockNode::Figure(fig) => CanonicalIrNode::new(
            fig.id.clone(),
            CanonicalIrNodeKind::Figure {
                path: fig.target.clone(),
                options: None,
                caption: fig.caption.clone(),
                label: None,
                width_emu: Some(fig.width_emu),
                height_emu: Some(fig.height_emu),
            },
        ),
        BlockNode::OpaqueBlock { id, raw_xml } => CanonicalIrNode::new(
            if id.is_empty() {
                format!("opaque-{idx}")
            } else {
                id.clone()
            },
            CanonicalIrNodeKind::RawTex(RawTex::new(raw_xml)),
        ),
    }
}

fn ooxml_inline_to_canonical(inline: &InlineNode, id: String) -> CanonicalIrNode {
    match inline {
        InlineNode::Text {
            text,
            bold,
            italic,
            code,
        } => CanonicalIrNode::new(
            id,
            CanonicalIrNodeKind::TextRun {
                text: text.clone(),
                style: CanonicalTextStyle {
                    bold: *bold,
                    italic: *italic,
                    monospace: *code,
                    ..CanonicalTextStyle::default()
                },
            },
        ),
        InlineNode::MathInline { latex, .. } => CanonicalIrNode::new(
            id,
            CanonicalIrNodeKind::MathInline {
                tex: latex.clone(),
                omml: None,
            },
        ),
        InlineNode::Hyperlink { text, .. } => CanonicalIrNode::new(
            id,
            CanonicalIrNodeKind::TextRun {
                text: text.clone(),
                style: CanonicalTextStyle::default(),
            },
        ),
        InlineNode::OpaqueXml(xml) => {
            CanonicalIrNode::new(id, CanonicalIrNodeKind::RawTex(RawTex::new(xml)))
        }
    }
}

fn flatten_ooxml_inlines(inlines: &[InlineNode]) -> String {
    let mut out = String::new();
    for inl in inlines {
        match inl {
            InlineNode::Text { text, .. } | InlineNode::Hyperlink { text, .. } => {
                out.push_str(text);
            }
            InlineNode::MathInline { latex, .. } => {
                out.push('$');
                out.push_str(latex);
                out.push('$');
            }
            InlineNode::OpaqueXml(xml) => out.push_str(xml),
        }
    }
    out
}

fn canonical_to_pptx_ir(canonical: &CanonicalIrDocument) -> PresentationIr {
    let title = canonical
        .title
        .clone()
        .unwrap_or_else(|| "Untitled Presentation".to_owned());
    let mut pres = PresentationIr::new_beamer_16_9(title);

    let mut loose_blocks = Vec::new();
    for node in &canonical.nodes {
        if let CanonicalIrNodeKind::SlideFrame {
            title,
            subtitle,
            children,
            ..
        } = &node.kind
        {
            if !loose_blocks.is_empty() {
                let idx = pres.slides.len();
                pres.slides.push(SlideIr {
                    id: format!("slide-{}", idx + 1),
                    index: idx,
                    layout: SlideLayoutKind::Content,
                    title: pres.title.clone(),
                    subtitle: None,
                    body_blocks: std::mem::take(&mut loose_blocks),
                    figures: Vec::new(),
                    notes: None,
                    bag: texsync_ooxml::OoxmlBag::default(),
                });
            }
            let mut body_blocks = Vec::new();
            for child in children {
                push_canonical_node_to_ooxml_blocks(&mut body_blocks, child);
            }
            let idx = pres.slides.len();
            pres.slides.push(SlideIr {
                id: node.id.clone(),
                index: idx,
                layout: if idx == 0 {
                    SlideLayoutKind::Title
                } else {
                    SlideLayoutKind::Content
                },
                title: title.clone().unwrap_or_else(|| format!("Slide {}", idx + 1)),
                subtitle: subtitle.clone(),
                body_blocks,
                figures: Vec::new(),
                notes: None,
                bag: texsync_ooxml::OoxmlBag::default(),
            });
        } else {
            push_canonical_node_to_ooxml_blocks(&mut loose_blocks, node);
        }
    }

    if !loose_blocks.is_empty() || pres.slides.is_empty() {
        let idx = pres.slides.len();
        pres.slides.push(SlideIr {
            id: format!("slide-{}", idx + 1),
            index: idx,
            layout: SlideLayoutKind::Content,
            title: pres.title.clone(),
            subtitle: None,
            body_blocks: loose_blocks,
            figures: Vec::new(),
            notes: None,
            bag: texsync_ooxml::OoxmlBag::default(),
        });
    }

    pres
}

fn pptx_to_canonical_ir(doc_id: &str, pptx: &PresentationIr) -> CanonicalIrDocument {
    let mut doc = CanonicalIrDocument::new(doc_id, DocumentMode::Beamer16x9);
    doc.title = Some(pptx.title.clone());
    for slide in &pptx.slides {
        let children = slide
            .body_blocks
            .iter()
            .enumerate()
            .map(|(i, b)| ooxml_block_to_canonical(b, i))
            .collect();
        doc.push_node(CanonicalIrNode::new(
            slide.id.clone(),
            CanonicalIrNodeKind::SlideFrame {
                title: Some(slide.title.clone()),
                subtitle: slide.subtitle.clone(),
                options: None,
                children,
            },
        ));
    }
    doc.refresh_manifest();
    doc
}

fn slugify(input: &str) -> String {
    let slug: String = input
        .chars()
        .map(|c| {
            if c.is_ascii_alphanumeric() {
                c.to_ascii_lowercase()
            } else {
                '_'
            }
        })
        .collect();
    let trimmed = slug.trim_matches('_');
    if trimmed.is_empty() {
        "texsync_document".to_owned()
    } else {
        trimmed.to_owned()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const SAMPLE_LATEX: &str = r#"\documentclass{article}
\title{TeXSync P0.3 Validation}
\begin{document}
\section{Overview}
TeXSync delegates every engine to its dedicated Rust crate.
\begin{equation}
E = mc^2
\end{equation}
\end{document}
"#;

    const SAMPLE_BEAMER: &str = r#"\documentclass[aspectratio=169]{beamer}
\title{TeXSync Deck}
\begin{document}
\begin{frame}{Architecture}
Zero duplicated engines in texsync-ffi.
\end{frame}
\end{document}
"#;

    const SAMPLE_BIBTEX: &str = r#"
@article{diaz2026texsync,
  author = {Diaz Perez, Oliver Alexis},
  title = {TeXSync v4 Modular Core},
  journal = {Journal of Typesetting Systems},
  year = 2026
}
"#;

    #[test]
    fn full_session_lifecycle_edit_undo_redo_emit_and_exports() {
        let mgr = SessionManager::new();
        let opened = mgr
            .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect("open_latex should succeed");
        assert_eq!(opened.title, "TeXSync P0.3 Validation");
        assert!(opened.node_count >= 2);
        assert!(!opened.can_undo);
        assert!(!opened.can_redo);

        // Render and hit-test first command
        let dl = mgr
            .render_display_list(&opened.session_id)
            .expect("render_display_list");
        assert!(dl.page_count() >= 1);
        let first_cmd = dl.pages[0]
            .commands
            .first()
            .expect("at least one draw command");
        let b = first_cmd.bounds();
        let hit = mgr
            .hit_test(&opened.session_id, 0, b.x + b.width * 0.5, b.y + b.height * 0.5)
            .expect("hit_test");
        assert_eq!(hit.map(|h| h.node_id), Some(first_cmd.node_id().0));

        // Apply atomic text edit, emit LaTeX, undo, redo
        let edited = mgr
            .apply_text_edit(
                &opened.session_id,
                TextEditRequest {
                    node_id: first_cmd.node_id().0,
                    byte_start: 0,
                    byte_end: 8,
                    replacement: "Summary".to_owned(),
                },
            )
            .expect("apply_text_edit");
        assert!(edited.can_undo);
        assert!(!edited.can_redo);

        let emitted = mgr.emit_latex(&opened.session_id).expect("emit_latex");
        assert!(emitted.contains("Summary"));

        let undone = mgr.undo(&opened.session_id).expect("undo");
        assert!(!undone.can_undo);
        assert!(undone.can_redo);

        let redone = mgr.redo(&opened.session_id).expect("redo");
        assert!(redone.can_undo);

        // Export PDF via closed backend enum
        let pdf = mgr
            .export_pdf(&opened.session_id, &PdfBackendRequest::OfficeDisplayListVector)
            .expect("export_pdf");
        assert!(pdf.bytes.starts_with(b"%PDF-1.7\n"));

        // Export DOCX and re-import via real DocxCodec
        let docx = mgr.export_docx(&opened.session_id).expect("export_docx");
        assert!(docx.bytes.starts_with(b"PK\x03\x04"));
        let imported_docx = mgr
            .import_docx(&docx.bytes, Some("imports/roundtrip.docx"))
            .expect("import_docx");
        assert_ne!(imported_docx.session_id, opened.session_id);

        // Export PPTX and re-import via real PptxCodec
        let deck = mgr
            .open_latex(SAMPLE_BEAMER, TargetFormat::PowerPoint16x9Wide)
            .expect("open_latex beamer");
        let pptx = mgr.export_pptx(&deck.session_id).expect("export_pptx");
        assert!(pptx.bytes.starts_with(b"PK\x03\x04"));
        let imported_pptx = mgr
            .import_pptx(&pptx.bytes, Some("decks/roundtrip.pptx"))
            .expect("import_pptx");
        assert!(imported_pptx.page_count >= 1);

        // Parse BibTeX via real texsync-bib
        let bib = mgr
            .parse_bibtex_entries(SAMPLE_BIBTEX, CitationStyle::Apa7)
            .expect("parse_bibtex_entries");
        assert_eq!(bib.len(), 1);
        assert_eq!(bib[0].cite_key, "diaz2026texsync");
        assert!(bib[0].formatted_reference.contains("2026"));

        // Close session and confirm subsequent access fails
        mgr.close_session(&opened.session_id).expect("close_session");
        assert_eq!(
            mgr.render_display_list(&opened.session_id),
            Err(FfiError::SessionNotFound(opened.session_id))
        );
    }

    #[test]
    fn enforces_max_sessions_and_frees_slots_on_close() {
        let mgr = SessionManager::new();
        let mut ids = Vec::with_capacity(MAX_SESSIONS);
        for _ in 0..MAX_SESSIONS {
            let summary = mgr
                .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
                .expect("session within limit");
            ids.push(summary.session_id);
        }
        assert_eq!(mgr.active_session_count(), MAX_SESSIONS);

        let overflow = mgr.open_latex(SAMPLE_LATEX, TargetFormat::WordA4);
        assert_eq!(
            overflow,
            Err(FfiError::SessionLimitExceeded { max: MAX_SESSIONS })
        );

        let closed_id = ids.pop().expect("at least one id");
        mgr.close_session(&closed_id).expect("close_session");
        assert_eq!(mgr.active_session_count(), MAX_SESSIONS - 1);

        // Closing again returns SessionNotFound
        assert_eq!(
            mgr.close_session(&closed_id),
            Err(FfiError::SessionNotFound(closed_id))
        );

        // Slot is now available again
        mgr.open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect("session should open after close");
        assert_eq!(mgr.active_session_count(), MAX_SESSIONS);
    }

    #[test]
    fn validates_input_size_safe_rel_paths_and_closed_office_com_enum() {
        let mgr = SessionManager::new();
        let oversized = "a".repeat(MAX_INPUT_BYTES + 1);
        assert!(matches!(
            mgr.open_latex(&oversized, TargetFormat::WordA4),
            Err(FfiError::InputTooLarge { .. })
        ));

        assert_eq!(
            validate_safe_rel_path("chapters/intro.tex").expect("valid path"),
            "chapters/intro.tex"
        );
        assert!(validate_safe_rel_path("../secret.tex").is_err());
        assert!(validate_safe_rel_path("/etc/passwd").is_err());
        assert!(validate_safe_rel_path(r"C:\Windows\System32").is_err());
        assert!(validate_safe_rel_path("doc\0.tex").is_err());
        assert!(validate_safe_rel_path("   ").is_err());

        assert_eq!(OfficeComApp::Word.prog_id(), "Word.Application");
        assert_eq!(OfficeComApp::PowerPoint.prog_id(), "PowerPoint.Application");
    }

    #[test]
    fn catch_unwind_converts_panics_into_ffi_error() {
        let res: Result<(), FfiError> = catch_unwind_ffi(|| {
            panic!("simulated internal invariant failure");
        });
        assert_eq!(
            res,
            Err(FfiError::InternalPanic(
                "simulated internal invariant failure".to_owned()
            ))
        );
    }

    #[test]
    fn latency_stats_are_measured_with_instant_and_never_fabricated() {
        let mgr = SessionManager::new();
        let initial = mgr.get_latency_stats(None);
        assert_eq!(initial.total_operations, 0);
        assert_eq!(initial.open_latex_avg_ms, 0.0);
        assert_eq!(initial.render_display_list_avg_ms, 0.0);

        let opened = mgr
            .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect("open");
        let _ = mgr
            .render_display_list(&opened.session_id)
            .expect("render");
        let _ = mgr.emit_latex(&opened.session_id).expect("emit");

        let per_session = mgr.get_latency_stats(Some(&opened.session_id));
        assert_eq!(per_session.total_operations, 3);
        assert!(per_session.open_latex_avg_ms >= 0.0 && per_session.open_latex_avg_ms.is_finite());
        assert!(
            per_session.render_display_list_avg_ms >= 0.0
                && per_session.render_display_list_avg_ms.is_finite()
        );
        assert!(per_session.emit_latex_avg_ms >= 0.0 && per_session.emit_latex_avg_ms.is_finite());
        assert!(per_session.last_render_ms >= 0.0 && per_session.last_render_ms.is_finite());

        let global = mgr.get_latency_stats(None);
        assert_eq!(global.total_operations, 3);
    }
}
