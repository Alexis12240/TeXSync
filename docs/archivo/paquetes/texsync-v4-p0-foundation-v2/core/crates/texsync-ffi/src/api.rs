// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! High-level FFI API ready for `flutter_rust_bridge` 2.13 code generation.
//!
//! # Architectural Guarantees (Stages C & D — Zero Split-Brain)
//! - **Single mutable source of truth:** [`SessionEntry`] stores **only**
//!   `sync_engine: CanonicalSyncEngine` (which owns the sole mutable
//!   `texsync_ir::IrDocument`), alongside derived/auxiliary engines:
//!   `latex_engine: IncrementalLatexEngine` (CST), `crdt_store: InMemoryCrdtStore`,
//!   `synctex: Option<SyncTexIndex>`, and `source_path: Option<AuthorizedUserPath>`.
//!   There are **zero** duplicated mutable document models and **zero** inline
//!   IR translation helpers.
//! - **Direct adapter delegation:**
//!   - `render_display_list` and `hit_test` delegate directly to
//!     [`texsync_layout::ir_adapter::CanonicalLayoutAdapter`].
//!   - `export_docx`, `import_docx`, `export_pptx`, and `import_pptx` delegate
//!     directly to [`texsync_ooxml::ir_adapter::CanonicalOoxmlAdapter`].
//!   - `open_user_file` validates user-selected absolute paths (including Windows
//!     drive letters and Unicode) via
//!     [`texsync_ir::security::validate_user_selected_path`] (`UserPathOp::OpenExisting`).
//!   - `save_document_atomic` validates paths via
//!     `validate_user_selected_path(..., UserPathOp::CreateOrOverwrite)`, checks
//!     `expected_revision`, and persists via
//!     [`texsync_ir::atomic_io::atomic_write_checked`] with revision-conflict
//!     detection.
//!   - `compile_latex` delegates to [`texsync_pkg::compiler::LatexCompiler`] and
//!     loads any emitted `.synctex` into `synctex` for [`synctex_forward`] and
//!     [`synctex_reverse`].
//! - **Per-session locking & panic safety:** [`SessionManager`] uses
//!   `RwLock<HashMap<String, Arc<Mutex<SessionEntry>>>>`, enforces
//!   [`ResourceLimits`], supports [`close_session`], and wraps every top-level
//!   FFI entrypoint in `std::panic::catch_unwind`.

use std::collections::HashMap;
use std::fmt;
use std::fs;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::{Arc, Mutex, OnceLock, RwLock};
use std::time::Instant;

use texsync_bib::{
    CitationStyle, format_apa, format_ieee, generate_word_citation_field, parse_bibtex,
};
use texsync_ir::atomic_io::{
    SavePrecondition, atomic_write_checked, content_hash_bytes,
};
use texsync_ir::error::CoreError;
use texsync_ir::security::{
    AuthorizedUserPath, UserPathOp, validate_safe_rel_path_lexical, validate_user_selected_path,
};
use texsync_ir::{DocumentMode, IrDocument};
pub use texsync_ir::{
    MAX_INPUT_BYTES, MAX_SESSIONS, OfficeComApp, ResourceLimits, validate_safe_rel_path,
};
use texsync_latex::{IncrementalLatexEngine, emit_latex as latex_emit_document};
use texsync_layout::ir_adapter::{CanonicalLayoutAdapter, CanonicalLayoutOutput, PaperPreference};
use texsync_layout::synctex::{SyncTexIndex, SyncTexPdfTarget, SyncTexSourceTarget};
use texsync_layout::{
    DisplayList, LatexEngine as LayoutLatexEngine, PdfExportBackend, PdfExportOptions,
    export_pdf as layout_export_pdf,
};
use texsync_ooxml::ir_adapter::CanonicalOoxmlAdapter;
use texsync_pkg::compiler::{
    CancelToken, CompileDiagnostic, CompileRequest, LatexCompiler, LatexEngine,
};
use texsync_pkg::installer::{InstalledToolchain, TinyTexConfig, TinyTexInstaller};
use texsync_sync::automerge_store::{CrdtDocumentStore, CrdtHead, CrdtSnapshot, InMemoryCrdtStore};
use texsync_sync::canonical_engine::{CanonicalCommand, CanonicalSyncEngine};

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

fn validate_input_size(
    limits: &ResourceLimits,
    len: usize,
    field_name: &str,
) -> Result<(), FfiError> {
    limits
        .validate_input_bytes(len)
        .map_err(|_| FfiError::InputTooLarge {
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
        engine: LayoutLatexEngine,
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
                let safe_dir = validate_safe_rel_path_lexical(working_dir)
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
    pub const fn paper_preference(self) -> PaperPreference {
        match self {
            Self::WordLetter => PaperPreference::Letter,
            Self::WordA4 | Self::PowerPoint16x9Wide | Self::PowerPoint16x9Standard => {
                PaperPreference::A4
            }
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
    pub source_path: Option<String>,
    pub content_hash: Option<String>,
}

/// FFI-friendly text edit payload mapped directly to [`CanonicalCommand::UpdateNodeText`].
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct TextEditRequest {
    /// Canonical `texsync_ir::IrNode::id` string (e.g. `"p1-tr0"` or `"h1"`).
    pub node_id: String,
    pub byte_start: usize,
    pub byte_end: usize,
    pub replacement: String,
}

/// Result of hit-testing a point `(x_pt, y_pt)` on a rendered page via [`CanonicalLayoutAdapter`].
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct HitTestResult {
    pub page: usize,
    /// Canonical `texsync_ir::IrNode::id` resolved from `NodeIdRegistry`.
    pub node_id: String,
    /// Underlying numeric layout `NodeId` from the [`DisplayList`].
    pub layout_node_id: u64,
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

/// Result returned after [`save_document_atomic`] completes cleanly.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct SaveResultDto {
    pub session_id: String,
    pub path: String,
    pub revision: u64,
    pub bytes_written: usize,
    pub content_hash: String,
}

/// Result returned after [`compile_latex`] completes via `texsync-pkg`.
#[derive(Debug, Clone, PartialEq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct CompileResultDto {
    pub exit_code: i32,
    pub succeeded: bool,
    pub stdout: String,
    pub stderr: String,
    pub stdout_truncated: bool,
    pub stderr_truncated: bool,
    pub diagnostics: Vec<CompileDiagnostic>,
    pub synctex_loaded: bool,
    pub elapsed_ms: f64,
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
    pub compile_latex_avg_ms: f64,
    pub save_atomic_avg_ms: f64,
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
    RevisionConflict {
        expected_revision: Option<u64>,
        actual_revision: u64,
        reason: String,
    },
    IoFailed(String),
    SyncFailed(String),
    LayoutFailed(String),
    OoxmlFailed(String),
    BibParseFailed(String),
    ExportFailed(String),
    CompileFailed(String),
    SyncTexUnavailable(String),
    CrdtFailed(String),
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
            Self::InvalidPath(reason) => write!(f, "invalid path: {reason}"),
            Self::RevisionConflict {
                expected_revision,
                actual_revision,
                reason,
            } => write!(
                f,
                "revision conflict (expected={expected_revision:?}, actual={actual_revision}): {reason}"
            ),
            Self::IoFailed(msg) => write!(f, "I/O error: {msg}"),
            Self::SyncFailed(msg) => write!(f, "sync error: {msg}"),
            Self::LayoutFailed(msg) => write!(f, "layout error: {msg}"),
            Self::OoxmlFailed(msg) => write!(f, "OOXML codec error: {msg}"),
            Self::BibParseFailed(msg) => write!(f, "BibTeX parse error: {msg}"),
            Self::ExportFailed(msg) => write!(f, "export error: {msg}"),
            Self::CompileFailed(msg) => write!(f, "LaTeX compile error: {msg}"),
            Self::SyncTexUnavailable(msg) => write!(f, "SyncTeX unavailable: {msg}"),
            Self::CrdtFailed(msg) => write!(f, "CRDT store error: {msg}"),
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
    compile_latex: OpMetric,
    save_atomic: OpMetric,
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
            compile_latex_avg_ms: self.compile_latex.avg(),
            save_atomic_avg_ms: self.save_atomic.avg(),
            last_render_ms: self.render_display_list.last_ms,
            total_operations: self.open_latex.count
                + self.apply_text_edit.count
                + self.emit_latex.count
                + self.render_display_list.count
                + self.export_pdf.count
                + self.export_docx.count
                + self.import_docx.count
                + self.export_pptx.count
                + self.import_pptx.count
                + self.compile_latex.count
                + self.save_atomic.count,
        }
    }
}

/// Single-source-of-truth session state (zero Split-Brain).
///
/// `sync_engine` owns the **only** mutable [`texsync_ir::IrDocument`].
/// `latex_engine` (CST), `crdt_store`, `synctex`, and `cached_layout` are strictly
/// synchronized/derived companions.
#[derive(Debug)]
struct SessionEntry {
    sync_engine: CanonicalSyncEngine,
    latex_engine: IncrementalLatexEngine,
    crdt_store: InMemoryCrdtStore,
    synctex: Option<SyncTexIndex>,
    source_path: Option<AuthorizedUserPath>,
    paper_preference: PaperPreference,
    cached_layout: Option<CanonicalLayoutOutput>,
    last_saved_hash: Option<String>,
    telemetry: TelemetryBook,
}

impl SessionEntry {
    fn doc_title(&self) -> String {
        let doc = self.sync_engine.document();
        doc.title
            .as_deref()
            .filter(|t| !t.trim().is_empty())
            .unwrap_or(&doc.id)
            .to_owned()
    }

    fn summary(&self, session_id: &str, page_count: usize) -> SessionSummary {
        SessionSummary {
            session_id: session_id.to_owned(),
            title: self.doc_title(),
            node_count: self.sync_engine.document().nodes.len(),
            revision: self.sync_engine.revision(),
            page_count,
            can_undo: self.sync_engine.can_undo(),
            can_redo: self.sync_engine.can_redo(),
            source_path: self
                .source_path
                .as_ref()
                .map(|p| p.as_path().display().to_string()),
            content_hash: self.last_saved_hash.clone(),
        }
    }

    /// Re-synchronizes derived CST (`latex_engine`), CRDT state, and cached
    /// [`CanonicalLayoutOutput`] directly from the single canonical `IrDocument`
    /// owned by `self.sync_engine`.
    fn refresh_derived_views(
        &mut self,
        layout_adapter: &CanonicalLayoutAdapter,
    ) -> Result<usize, FfiError> {
        let doc = self.sync_engine.document();
        let emitted_latex = latex_emit_document(doc);
        let doc_id = doc.id.clone();

        self.latex_engine = IncrementalLatexEngine::new(doc_id.clone(), emitted_latex.clone());
        let _ = self
            .crdt_store
            .apply_put(&doc_id, "local", "latex", &emitted_latex);

        let output = layout_adapter
            .layout_with_registry(doc)
            .map_err(|e| FfiError::LayoutFailed(e.to_string()))?;
        let page_count = output.display_list.page_count();
        self.cached_layout = Some(output);
        Ok(page_count)
    }

    fn ensure_layout(
        &mut self,
        layout_adapter: &CanonicalLayoutAdapter,
    ) -> Result<&CanonicalLayoutOutput, FfiError> {
        let current_rev = self.sync_engine.revision();
        let needs_rebuild = match &self.cached_layout {
            Some(cached) => cached.display_list.revision != current_rev,
            None => true,
        };
        if needs_rebuild {
            let fresh = layout_adapter
                .layout_with_registry(self.sync_engine.document())
                .map_err(|e| FfiError::LayoutFailed(e.to_string()))?;
            self.cached_layout = Some(fresh);
        }
        self.cached_layout
            .as_ref()
            .ok_or_else(|| FfiError::LayoutFailed("layout cache unavailable".to_owned()))
    }
}

/// Thread-safe manager owning active editing sessions with per-session locking.
///
/// Uses `RwLock<HashMap<String, Arc<Mutex<SessionEntry>>>>` so expensive layout,
/// OOXML export/import, atomic disk I/O, and TinyTeX compilation never hold the
/// global session table lock.
#[derive(Debug)]
pub struct SessionManager {
    sessions: RwLock<HashMap<String, Arc<Mutex<SessionEntry>>>>,
    next_id: AtomicU64,
    global_telemetry: Mutex<TelemetryBook>,
    ooxml_adapter: CanonicalOoxmlAdapter,
    limits: ResourceLimits,
    toolchain: RwLock<Option<InstalledToolchain>>,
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
            ooxml_adapter: CanonicalOoxmlAdapter::with_limits(limits),
            limits,
            toolchain: RwLock::new(None),
        }
    }

    /// Configures an explicit [`InstalledToolchain`] for [`Self::compile_latex`].
    ///
    /// # Errors
    /// Returns [`FfiError::LockPoisoned`] if the toolchain lock is poisoned.
    pub fn set_toolchain(&self, toolchain: InstalledToolchain) -> Result<(), FfiError> {
        let mut guard = self.toolchain.write().map_err(|_| FfiError::LockPoisoned)?;
        *guard = Some(toolchain);
        Ok(())
    }

    /// Returns the number of currently active sessions.
    #[must_use]
    pub fn active_session_count(&self) -> usize {
        self.sessions.read().map_or(0, |map| map.len())
    }

    fn layout_adapter_for(&self, paper_preference: PaperPreference) -> CanonicalLayoutAdapter {
        let mut adapter = CanonicalLayoutAdapter::default();
        adapter.paper_preference = paper_preference;
        adapter
    }

    fn resolve_toolchain(&self) -> Result<InstalledToolchain, FfiError> {
        let guard = self.toolchain.read().map_err(|_| FfiError::LockPoisoned)?;
        if let Some(tc) = guard.as_ref() {
            return Ok(tc.clone());
        }
        drop(guard);

        let installer = TinyTexInstaller::new(TinyTexConfig::default());
        Ok(installer.detect_installed())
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

    #[allow(clippy::too_many_arguments)]
    fn insert_new_session(
        &self,
        mut ir_doc: IrDocument,
        latex_engine: IncrementalLatexEngine,
        paper_preference: PaperPreference,
        source_path: Option<AuthorizedUserPath>,
        last_saved_hash: Option<String>,
        telemetry: TelemetryBook,
    ) -> Result<SessionSummary, FfiError> {
        ir_doc.refresh_manifest();
        let initial_latex = latex_emit_document(&ir_doc);
        let doc_id = ir_doc.id.clone();

        let mut crdt_store = InMemoryCrdtStore::new();
        let _ = crdt_store.apply_put(&doc_id, "local", "latex", &initial_latex);

        let sync_engine = CanonicalSyncEngine::new(ir_doc);
        let layout_adapter = self.layout_adapter_for(paper_preference);
        let layout_output = layout_adapter
            .layout_with_registry(sync_engine.document())
            .map_err(|e| FfiError::LayoutFailed(e.to_string()))?;
        let page_count = layout_output.display_list.page_count();

        let mut sessions = self.sessions.write().map_err(|_| FfiError::LockPoisoned)?;
        if sessions.len() >= self.limits.max_sessions {
            return Err(FfiError::SessionLimitExceeded {
                max: self.limits.max_sessions,
            });
        }

        let seq = self.next_id.fetch_add(1, Ordering::Relaxed);
        let session_id = format!("sess-{seq}");
        let entry = SessionEntry {
            sync_engine,
            latex_engine,
            crdt_store,
            synctex: None,
            source_path,
            paper_preference,
            cached_layout: Some(layout_output),
            last_saved_hash,
            telemetry,
        };
        let summary = entry.summary(&session_id, page_count);
        sessions.insert(session_id, Arc::new(Mutex::new(entry)));
        Ok(summary)
    }

    /// Parses LaTeX via `texsync-latex`, initializes the single [`CanonicalSyncEngine`],
    /// and computes the initial layout via [`CanonicalLayoutAdapter`].
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::LayoutFailed`],
    /// [`FfiError::SessionLimitExceeded`], or [`FfiError::LockPoisoned`].
    pub fn open_latex(
        &self,
        latex_source: &str,
        format: TargetFormat,
    ) -> Result<SessionSummary, FfiError> {
        validate_input_size(&self.limits, latex_source.len(), "latex_source")?;
        let started = Instant::now();

        let seq_hint = self.next_id.load(Ordering::Relaxed);
        let latex_engine = IncrementalLatexEngine::new(format!("doc-{seq_hint}"), latex_source);
        let mut ir_doc = latex_engine.document().clone();
        if ir_doc.mode == DocumentMode::Article && format.default_mode().is_presentation() {
            ir_doc.mode = format.default_mode();
        }

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.open_latex.record(elapsed_ms);

        let summary = self.insert_new_session(
            ir_doc,
            latex_engine,
            format.paper_preference(),
            None,
            None,
            telemetry,
        )?;
        self.record_global(|g| g.open_latex.record(elapsed_ms));
        Ok(summary)
    }

    /// Opens a user-selected file (supporting absolute Windows/Unicode paths from
    /// `file_selector`) after validating with
    /// [`validate_user_selected_path`] (`UserPathOp::OpenExisting`).
    ///
    /// Dispatches `.docx` and `.pptx` files through [`CanonicalOoxmlAdapter`] and
    /// `.tex` / text files through [`IncrementalLatexEngine`].
    ///
    /// # Errors
    /// Returns [`FfiError::InvalidPath`], [`FfiError::IoFailed`],
    /// [`FfiError::InputTooLarge`], [`FfiError::OoxmlFailed`], or
    /// [`FfiError::SessionLimitExceeded`].
    pub fn open_user_file(
        &self,
        absolute_path: &str,
        format: TargetFormat,
    ) -> Result<SessionSummary, FfiError> {
        let authorized = validate_user_selected_path(absolute_path, UserPathOp::OpenExisting)
            .map_err(|e| FfiError::InvalidPath(e.to_string()))?;
        let started = Instant::now();

        let bytes = fs::read(authorized.as_path())
            .map_err(|e| FfiError::IoFailed(format!("failed to read '{}': {e}", authorized.as_path().display())))?;
        validate_input_size(&self.limits, bytes.len(), "user_file")?;
        let content_hash = content_hash_bytes(&bytes);

        let ext = authorized
            .as_path()
            .extension()
            .and_then(|e| e.to_str())
            .map(str::to_ascii_lowercase);

        let (ir_doc, latex_engine, paper_pref) = match ext.as_deref() {
            Some("docx") => {
                let doc = self
                    .ooxml_adapter
                    .decode_from_zip_bytes(&bytes)
                    .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
                let emitted = latex_emit_document(&doc);
                let engine = IncrementalLatexEngine::new(doc.id.clone(), emitted);
                (doc, engine, PaperPreference::A4)
            }
            Some("pptx") => {
                let doc = self
                    .ooxml_adapter
                    .decode_from_zip_bytes(&bytes)
                    .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
                let emitted = latex_emit_document(&doc);
                let engine = IncrementalLatexEngine::new(doc.id.clone(), emitted);
                (doc, engine, PaperPreference::A4)
            }
            _ => {
                let source = String::from_utf8(bytes).map_err(|e| {
                    FfiError::IoFailed(format!("user file is not valid UTF-8 LaTeX: {e}"))
                })?;
                let doc_id = authorized
                    .as_path()
                    .file_stem()
                    .and_then(|s| s.to_str())
                    .filter(|s| !s.trim().is_empty())
                    .unwrap_or("user-doc")
                    .to_owned();
                let engine = IncrementalLatexEngine::new(doc_id, &source);
                let mut doc = engine.document().clone();
                if doc.mode == DocumentMode::Article && format.default_mode().is_presentation() {
                    doc.mode = format.default_mode();
                }
                (doc, engine, format.paper_preference())
            }
        };

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.open_latex.record(elapsed_ms);

        let summary = self.insert_new_session(
            ir_doc,
            latex_engine,
            paper_pref,
            Some(authorized),
            Some(content_hash),
            telemetry,
        )?;
        self.record_global(|g| g.open_latex.record(elapsed_ms));
        Ok(summary)
    }

    /// Saves the session atomically to `absolute_path` via
    /// [`validate_user_selected_path`] (`UserPathOp::CreateOrOverwrite`) and
    /// [`texsync_ir::atomic_io::atomic_write_checked`], enforcing optimistic
    /// revision and content-hash conflict detection.
    ///
    /// # Errors
    /// Returns [`FfiError::InvalidPath`], [`FfiError::SessionNotFound`],
    /// [`FfiError::RevisionConflict`], [`FfiError::OoxmlFailed`], or
    /// [`FfiError::IoFailed`].
    pub fn save_document_atomic(
        &self,
        session_id: &str,
        absolute_path: &str,
        expected_revision: Option<u64>,
        expected_hash: Option<&str>,
    ) -> Result<SaveResultDto, FfiError> {
        let authorized =
            validate_user_selected_path(absolute_path, UserPathOp::CreateOrOverwrite)
                .map_err(|e| FfiError::InvalidPath(e.to_string()))?;
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let current_rev = entry.sync_engine.revision();
        if let Some(exp_rev) = expected_revision
            && exp_rev != current_rev
        {
            return Err(FfiError::RevisionConflict {
                expected_revision: Some(exp_rev),
                actual_revision: current_rev,
                reason: format!(
                    "session revision mismatch: expected {exp_rev}, current is {current_rev}"
                ),
            });
        }

        let ext = authorized
            .as_path()
            .extension()
            .and_then(|e| e.to_str())
            .map(str::to_ascii_lowercase);

        let payload_bytes = match ext.as_deref() {
            Some("docx") => self.encode_ooxml_with_mode(entry.sync_engine.document(), false)?,
            Some("pptx") => self.encode_ooxml_with_mode(entry.sync_engine.document(), true)?,
            _ => latex_emit_document(entry.sync_engine.document()).into_bytes(),
        };

        let effective_expected_hash = expected_hash
            .map(ToOwned::to_owned)
            .or_else(|| entry.last_saved_hash.clone());

        let precondition = if expected_revision.is_some() || effective_expected_hash.is_some() {
            Some(SavePrecondition {
                expected_revision: expected_revision.unwrap_or(current_rev),
                expected_hash: effective_expected_hash,
            })
        } else {
            None
        };

        let receipt = atomic_write_checked(&authorized, &payload_bytes, precondition.as_ref())
            .map_err(|err| map_atomic_io_error(err, expected_revision, current_rev))?;

        let saved_path_str = receipt.path.display().to_string();
        entry.source_path = Some(authorized);
        entry.last_saved_hash = Some(receipt.content_hash.clone());

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.save_atomic.record(elapsed_ms);
        drop(entry);

        self.record_global(|g| g.save_atomic.record(elapsed_ms));

        Ok(SaveResultDto {
            session_id: session_id.to_owned(),
            path: saved_path_str,
            revision: current_rev,
            bytes_written: receipt.bytes_written,
            content_hash: receipt.content_hash,
        })
    }

    /// Applies an atomic text edit directly to the session's sole [`CanonicalSyncEngine`]
    /// and refreshes derived CST, CRDT, and [`DisplayList`] views.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::SessionNotFound`],
    /// [`FfiError::SyncFailed`], [`FfiError::LayoutFailed`], or [`FfiError::LockPoisoned`].
    pub fn apply_text_edit(
        &self,
        session_id: &str,
        edit: TextEditRequest,
    ) -> Result<SessionSummary, FfiError> {
        validate_input_size(&self.limits, edit.replacement.len(), "replacement")?;
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let cmd = CanonicalCommand::UpdateNodeText {
            node_id: edit.node_id,
            byte_start: edit.byte_start,
            byte_end: edit.byte_end,
            replacement: edit.replacement,
        };
        entry
            .sync_engine
            .apply_command(cmd)
            .map_err(|e| FfiError::SyncFailed(e.to_string()))?;

        let layout_adapter = self.layout_adapter_for(entry.paper_preference);
        let page_count = entry.refresh_derived_views(&layout_adapter)?;

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.apply_text_edit.record(elapsed_ms);
        let summary = entry.summary(session_id, page_count);
        drop(entry);

        self.record_global(|g| g.apply_text_edit.record(elapsed_ms));
        Ok(summary)
    }

    /// Applies an arbitrary [`CanonicalCommand`] directly on the session's sole
    /// [`CanonicalSyncEngine`] and refreshes derived views.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::SyncFailed`],
    /// [`FfiError::LayoutFailed`], or [`FfiError::LockPoisoned`].
    pub fn apply_canonical_command(
        &self,
        session_id: &str,
        command: CanonicalCommand,
    ) -> Result<SessionSummary, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        entry
            .sync_engine
            .apply_command(command)
            .map_err(|e| FfiError::SyncFailed(e.to_string()))?;

        let layout_adapter = self.layout_adapter_for(entry.paper_preference);
        let page_count = entry.refresh_derived_views(&layout_adapter)?;

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.apply_text_edit.record(elapsed_ms);
        let summary = entry.summary(session_id, page_count);
        drop(entry);

        self.record_global(|g| g.apply_text_edit.record(elapsed_ms));
        Ok(summary)
    }

    /// Emits canonical LaTeX source directly from `sync_engine.document()`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::LockPoisoned`].
    pub fn emit_latex(&self, session_id: &str) -> Result<String, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let latex = latex_emit_document(entry.sync_engine.document());
        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.emit_latex.record(elapsed_ms);
        drop(entry);

        self.record_global(|g| g.emit_latex.record(elapsed_ms));
        Ok(latex)
    }

    /// Undoes the latest transaction on [`CanonicalSyncEngine`] and synchronizes
    /// both `DisplayList` and `emit_latex`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::SyncFailed`],
    /// [`FfiError::LayoutFailed`], or [`FfiError::LockPoisoned`].
    pub fn undo(&self, session_id: &str) -> Result<SessionSummary, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        entry
            .sync_engine
            .undo()
            .map_err(|e| FfiError::SyncFailed(e.to_string()))?;
        let layout_adapter = self.layout_adapter_for(entry.paper_preference);
        let page_count = entry.refresh_derived_views(&layout_adapter)?;
        Ok(entry.summary(session_id, page_count))
    }

    /// Re-applies the most recently undone transaction on [`CanonicalSyncEngine`]
    /// and synchronizes both `DisplayList` and `emit_latex`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::SyncFailed`],
    /// [`FfiError::LayoutFailed`], or [`FfiError::LockPoisoned`].
    pub fn redo(&self, session_id: &str) -> Result<SessionSummary, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        entry
            .sync_engine
            .redo()
            .map_err(|e| FfiError::SyncFailed(e.to_string()))?;
        let layout_adapter = self.layout_adapter_for(entry.paper_preference);
        let page_count = entry.refresh_derived_views(&layout_adapter)?;
        Ok(entry.summary(session_id, page_count))
    }

    /// Renders (or returns the revision-matched cached) [`DisplayList`] by delegating
    /// directly to [`CanonicalLayoutAdapter`].
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::LayoutFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn render_display_list(&self, session_id: &str) -> Result<DisplayList, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let layout_adapter = self.layout_adapter_for(entry.paper_preference);
        let dl = entry.ensure_layout(&layout_adapter)?.display_list.clone();

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.render_display_list.record(elapsed_ms);
        drop(entry);

        self.record_global(|g| g.render_display_list.record(elapsed_ms));
        Ok(dl)
    }

    /// Hit-tests `(x_pt, y_pt)` on `page` by delegating directly to
    /// [`CanonicalLayoutAdapter`] and its [`texsync_layout::ir_adapter::NodeIdRegistry`],
    /// returning the canonical `texsync_ir::IrNode::id`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::LayoutFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn hit_test(
        &self,
        session_id: &str,
        page: usize,
        x_pt: f32,
        y_pt: f32,
    ) -> Result<Option<HitTestResult>, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;

        let layout_adapter = self.layout_adapter_for(entry.paper_preference);
        let output = entry.ensure_layout(&layout_adapter)?;
        let hit = output.display_list.hit_test(page, x_pt, y_pt).and_then(|layout_id| {
            output
                .node_registry
                .resolve_ir_id(layout_id)
                .map(|ir_id| HitTestResult {
                    page,
                    node_id: ir_id.to_owned(),
                    layout_node_id: layout_id.0,
                    x_pt,
                    y_pt,
                })
        });
        Ok(hit)
    }

    /// Exports the session's [`DisplayList`] to PDF via `texsync-layout::export_pdf`.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::InvalidPath`],
    /// [`FfiError::ExportFailed`], [`FfiError::LayoutFailed`], or [`FfiError::LockPoisoned`].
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

    fn encode_ooxml_with_mode(
        &self,
        doc: &IrDocument,
        presentation: bool,
    ) -> Result<Vec<u8>, FfiError> {
        if doc.mode.is_presentation() == presentation {
            self.ooxml_adapter
                .encode_to_zip_bytes(doc)
                .map_err(|e| FfiError::OoxmlFailed(e.to_string()))
        } else {
            let mut snapshot = doc.clone();
            snapshot.mode = if presentation {
                DocumentMode::Beamer16x9
            } else {
                DocumentMode::Article
            };
            self.ooxml_adapter
                .encode_to_zip_bytes(&snapshot)
                .map_err(|e| FfiError::OoxmlFailed(e.to_string()))
        }
    }

    /// Exports the session to OOXML `.docx` by delegating directly to
    /// [`CanonicalOoxmlAdapter`].
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::OoxmlFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn export_docx(&self, session_id: &str) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let (bytes, title) = {
            let entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
            let bytes = self.encode_ooxml_with_mode(entry.sync_engine.document(), false)?;
            (bytes, entry.doc_title())
        };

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

    /// Imports an OOXML `.docx` archive directly via [`CanonicalOoxmlAdapter`].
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
            .map(|p| validate_safe_rel_path_lexical(p).map_err(|e| FfiError::InvalidPath(e.to_string())))
            .transpose()?;
        let started = Instant::now();

        let mut ir_doc = self
            .ooxml_adapter
            .decode_from_zip_bytes(docx_bytes)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
        if let Some(rel) = safe_path {
            ir_doc.id = rel;
        }

        let emitted = latex_emit_document(&ir_doc);
        let latex_engine = IncrementalLatexEngine::new(ir_doc.id.clone(), emitted);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.import_docx.record(elapsed_ms);

        let summary = self.insert_new_session(
            ir_doc,
            latex_engine,
            PaperPreference::A4,
            None,
            None,
            telemetry,
        )?;
        self.record_global(|g| g.import_docx.record(elapsed_ms));
        Ok(summary)
    }

    /// Exports the session to OOXML `.pptx` by delegating directly to
    /// [`CanonicalOoxmlAdapter`].
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::OoxmlFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn export_pptx(&self, session_id: &str) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;
        let (bytes, title) = {
            let entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
            let bytes = self.encode_ooxml_with_mode(entry.sync_engine.document(), true)?;
            (bytes, entry.doc_title())
        };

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

    /// Imports an OOXML `.pptx` archive directly via [`CanonicalOoxmlAdapter`].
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
            .map(|p| validate_safe_rel_path_lexical(p).map_err(|e| FfiError::InvalidPath(e.to_string())))
            .transpose()?;
        let started = Instant::now();

        let mut ir_doc = self
            .ooxml_adapter
            .decode_from_zip_bytes(pptx_bytes)
            .map_err(|e| FfiError::OoxmlFailed(e.to_string()))?;
        if let Some(rel) = safe_path {
            ir_doc.id = rel;
        }

        let emitted = latex_emit_document(&ir_doc);
        let latex_engine = IncrementalLatexEngine::new(ir_doc.id.clone(), emitted);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.import_pptx.record(elapsed_ms);

        let summary = self.insert_new_session(
            ir_doc,
            latex_engine,
            PaperPreference::A4,
            None,
            None,
            telemetry,
        )?;
        self.record_global(|g| g.import_pptx.record(elapsed_ms));
        Ok(summary)
    }

    /// Compiles the session's canonical LaTeX source via [`texsync_pkg::compiler::LatexCompiler`]
    /// and automatically loads any emitted `.synctex` index into the session for
    /// [`Self::synctex_forward`] and [`Self::synctex_reverse`].
    ///
    /// Releases the per-session mutex before spawning the TeX subprocess so
    /// concurrent cancellation and other sessions remain unblocked.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::IoFailed`],
    /// [`FfiError::CompileFailed`], or [`FfiError::LockPoisoned`].
    pub fn compile_latex(
        &self,
        session_id: &str,
        engine: LatexEngine,
        cancel_token: Option<CancelToken>,
    ) -> Result<CompileResultDto, FfiError> {
        let started = Instant::now();
        let handle = self.get_session_handle(session_id)?;

        // Snapshot canonical LaTeX and optional source path under the session lock, then drop lock.
        let (latex_src, source_path_opt) = {
            let entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
            let src = latex_emit_document(entry.sync_engine.document());
            let path = entry
                .source_path
                .as_ref()
                .map(|p| p.as_path().to_path_buf());
            (src, path)
        };

        let (work_dir, input_file, synctex_path) =
            prepare_compile_workspace(session_id, source_path_opt.as_deref(), &latex_src)?;

        let toolchain = self.resolve_toolchain()?;
        let compiler = LatexCompiler::new(toolchain);
        let mut req = CompileRequest::new(engine, &work_dir, &input_file);
        req.enable_synctex = engine.is_tex_engine();
        req.cancel_token = cancel_token.unwrap_or_default();

        let output = compiler
            .run(&req)
            .map_err(|e| FfiError::CompileFailed(e.to_string()))?;

        // Load `.synctex` if produced by the TeX engine.
        let parsed_synctex = if engine.is_tex_engine() && synctex_path.is_file() {
            fs::read_to_string(&synctex_path)
                .ok()
                .and_then(|raw| SyncTexIndex::parse(&raw).ok())
        } else {
            None
        };
        let synctex_loaded = parsed_synctex.is_some();

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        if let Ok(mut entry) = handle.lock() {
            if let Some(index) = parsed_synctex {
                entry.synctex = Some(index);
            }
            entry.telemetry.compile_latex.record(elapsed_ms);
        }
        self.record_global(|g| g.compile_latex.record(elapsed_ms));

        Ok(CompileResultDto {
            exit_code: output.exit_code,
            succeeded: output.succeeded(),
            stdout: output.stdout,
            stderr: output.stderr,
            stdout_truncated: output.stdout_truncated,
            stderr_truncated: output.stderr_truncated,
            diagnostics: output.diagnostics,
            synctex_loaded,
            elapsed_ms,
        })
    }

    /// Parses and attaches a `.synctex` text stream directly to an active session.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::SessionNotFound`],
    /// [`FfiError::SyncTexUnavailable`], or [`FfiError::LockPoisoned`].
    pub fn load_synctex(
        &self,
        session_id: &str,
        synctex_content: &str,
    ) -> Result<usize, FfiError> {
        validate_input_size(&self.limits, synctex_content.len(), "synctex_content")?;
        let index = SyncTexIndex::parse(synctex_content)
            .map_err(|e| FfiError::SyncTexUnavailable(e.to_string()))?;
        let node_count = index.node_count();

        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
        entry.synctex = Some(index);
        Ok(node_count)
    }

    /// Performs SyncTeX forward search (`(file, line) -> PDF box`) on the session's
    /// loaded [`SyncTexIndex`].
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::SyncTexUnavailable`], or
    /// [`FfiError::LockPoisoned`].
    pub fn synctex_forward(
        &self,
        session_id: &str,
        file: &str,
        line: u32,
    ) -> Result<Option<SyncTexPdfTarget>, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
        let index = entry.synctex.as_ref().ok_or_else(|| {
            FfiError::SyncTexUnavailable(
                "no SyncTeX index loaded for session; run compile_latex first".to_owned(),
            )
        })?;
        Ok(index.forward_search(file, line))
    }

    /// Performs SyncTeX reverse search (`(page, x_pt, y_pt) -> source file/line`)
    /// on the session's loaded [`SyncTexIndex`].
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::SyncTexUnavailable`], or
    /// [`FfiError::LockPoisoned`].
    pub fn synctex_reverse(
        &self,
        session_id: &str,
        page: u32,
        x_pt: f64,
        y_pt: f64,
    ) -> Result<Option<SyncTexSourceTarget>, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
        let index = entry.synctex.as_ref().ok_or_else(|| {
            FfiError::SyncTexUnavailable(
                "no SyncTeX index loaded for session; run compile_latex first".to_owned(),
            )
        })?;
        Ok(index.reverse_search(page, x_pt, y_pt))
    }

    /// Exports a serialized CRDT snapshot from the session's [`InMemoryCrdtStore`].
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::CrdtFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn crdt_snapshot(&self, session_id: &str) -> Result<CrdtSnapshot, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
        let doc_id = entry.sync_engine.document().id.clone();
        entry
            .crdt_store
            .save(&doc_id)
            .map_err(|e| FfiError::CrdtFailed(e.to_string()))
    }

    /// Merges a remote CRDT snapshot into the session's [`InMemoryCrdtStore`] and
    /// returns the converged causal frontier heads.
    ///
    /// # Errors
    /// Returns [`FfiError::InputTooLarge`], [`FfiError::SessionNotFound`],
    /// [`FfiError::CrdtFailed`], or [`FfiError::LockPoisoned`].
    pub fn crdt_merge(
        &self,
        session_id: &str,
        remote_bytes: &[u8],
    ) -> Result<Vec<CrdtHead>, FfiError> {
        validate_input_size(&self.limits, remote_bytes.len(), "remote_bytes")?;
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
        let doc_id = entry.sync_engine.document().id.clone();
        entry
            .crdt_store
            .merge(&doc_id, remote_bytes)
            .map_err(|e| FfiError::CrdtFailed(e.to_string()))
    }

    /// Returns the current sorted CRDT causal frontier heads for the session.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`], [`FfiError::CrdtFailed`], or
    /// [`FfiError::LockPoisoned`].
    pub fn crdt_heads(&self, session_id: &str) -> Result<Vec<CrdtHead>, FfiError> {
        let handle = self.get_session_handle(session_id)?;
        let mut entry = handle.lock().map_err(|_| FfiError::LockPoisoned)?;
        let doc_id = entry.sync_engine.document().id.clone();
        entry
            .crdt_store
            .get_heads(&doc_id)
            .map_err(|e| FfiError::CrdtFailed(e.to_string()))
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

fn map_atomic_io_error(
    err: CoreError,
    expected_revision: Option<u64>,
    actual_revision: u64,
) -> FfiError {
    match err {
        CoreError::RevisionConflict {
            expected_revision: core_exp,
            actual_hash,
        } => FfiError::RevisionConflict {
            expected_revision: expected_revision.or(Some(core_exp)),
            actual_revision,
            reason: format!("on-disk content hash mismatch (observed `{actual_hash}`)"),
        },
        CoreError::PathTraversal { reason, .. } => FfiError::InvalidPath(reason),
        other => FfiError::IoFailed(other.to_string()),
    }
}

fn prepare_compile_workspace(
    session_id: &str,
    source_path: Option<&Path>,
    latex_src: &str,
) -> Result<(PathBuf, PathBuf, PathBuf), FfiError> {
    if let Some(path) = source_path
        && let Some(parent) = path.parent()
        && parent.is_dir()
        && let Some(file_name) = path.file_name()
    {
        let input_rel = PathBuf::from(file_name);
        let stem = path
            .file_stem()
            .and_then(|s| s.to_str())
            .unwrap_or("main");
        let synctex_path = parent.join(format!("{stem}.synctex"));
        if !path.exists() {
            fs::write(path, latex_src.as_bytes()).map_err(|e| {
                FfiError::IoFailed(format!("failed to stage '{}': {e}", path.display()))
            })?;
        }
        return Ok((parent.to_path_buf(), input_rel, synctex_path));
    }

    let work_dir = std::env::temp_dir().join(format!(
        "texsync_compile_{}_{}",
        std::process::id(),
        slugify(session_id)
    ));
    fs::create_dir_all(&work_dir).map_err(|e| {
        FfiError::IoFailed(format!(
            "failed to create compile workspace '{}': {e}",
            work_dir.display()
        ))
    })?;
    let tex_path = work_dir.join("main.tex");
    fs::write(&tex_path, latex_src.as_bytes()).map_err(|e| {
        FfiError::IoFailed(format!("failed to write '{}': {e}", tex_path.display()))
    })?;
    let synctex_path = work_dir.join("main.synctex");
    Ok((work_dir, PathBuf::from("main.tex"), synctex_path))
}

fn slugify(raw: &str) -> String {
    let mut out = String::with_capacity(raw.len());
    for ch in raw.chars() {
        if ch.is_ascii_alphanumeric() {
            out.push(ch.to_ascii_lowercase());
        } else if (ch.is_whitespace() || ch == '-' || ch == '_') && !out.ends_with('_') {
            out.push('_');
        }
    }
    let trimmed = out.trim_matches('_');
    if trimmed.is_empty() {
        "document".to_owned()
    } else {
        trimmed.to_owned()
    }
}

// ---------------------------------------------------------------------------
// Panic-safe FFI boundary helper + global flutter_rust_bridge 2.13 entrypoints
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

/// Top-level `flutter_rust_bridge` entrypoint: opens a user-selected file path
/// (supporting Windows/Unicode absolute paths via `validate_user_selected_path`).
///
/// # Errors
/// Returns [`FfiError`] on invalid path, I/O error, codec failure, or intercepted panic.
pub fn open_user_file(
    absolute_path: String,
    format: TargetFormat,
) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().open_user_file(&absolute_path, format))
}

/// Top-level `flutter_rust_bridge` entrypoint: persists a session atomically with
/// revision and content-hash conflict detection via `texsync_ir::atomic_io::atomic_write_checked`.
///
/// # Errors
/// Returns [`FfiError`] on invalid path, revision/hash conflict, I/O error, or intercepted panic.
pub fn save_document_atomic(
    session_id: String,
    absolute_path: String,
    expected_revision: Option<u64>,
    expected_hash: Option<String>,
) -> Result<SaveResultDto, FfiError> {
    catch_unwind_ffi(|| {
        global_manager().save_document_atomic(
            &session_id,
            &absolute_path,
            expected_revision,
            expected_hash.as_deref(),
        )
    })
}

/// Top-level `flutter_rust_bridge` entrypoint: applies an atomic text edit to an open session.
///
/// # Errors
/// Returns [`FfiError`] if the session, canonical node ID, or byte range is invalid.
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

/// Top-level `flutter_rust_bridge` entrypoint: renders the current [`DisplayList`]
/// via [`CanonicalLayoutAdapter`].
///
/// # Errors
/// Returns [`FfiError`] if the session does not exist or layout validation fails.
pub fn render_display_list(session_id: String) -> Result<DisplayList, FfiError> {
    catch_unwind_ffi(|| global_manager().render_display_list(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: hit-tests a coordinate on a rendered page
/// via [`CanonicalLayoutAdapter`] and resolves the canonical IR node ID.
///
/// # Errors
/// Returns [`FfiError`] if the session does not exist or layout validation fails.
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

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to OOXML `.docx`
/// via [`CanonicalOoxmlAdapter`].
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or OOXML encoding fails.
pub fn export_docx(session_id: String) -> Result<ExportArtifact, FfiError> {
    catch_unwind_ffi(|| global_manager().export_docx(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: imports an OOXML `.docx` binary into a session
/// via [`CanonicalOoxmlAdapter`].
///
/// # Errors
/// Returns [`FfiError`] on size/path validation failure, invalid OOXML, or session limit.
pub fn import_docx(
    docx_bytes: Vec<u8>,
    source_rel_path: Option<String>,
) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().import_docx(&docx_bytes, source_rel_path.as_deref()))
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to OOXML `.pptx`
/// via [`CanonicalOoxmlAdapter`].
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or OOXML encoding fails.
pub fn export_pptx(session_id: String) -> Result<ExportArtifact, FfiError> {
    catch_unwind_ffi(|| global_manager().export_pptx(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: imports an OOXML `.pptx` binary into a session
/// via [`CanonicalOoxmlAdapter`].
///
/// # Errors
/// Returns [`FfiError`] on size/path validation failure, invalid OOXML, or session limit.
pub fn import_pptx(
    pptx_bytes: Vec<u8>,
    source_rel_path: Option<String>,
) -> Result<SessionSummary, FfiError> {
    catch_unwind_ffi(|| global_manager().import_pptx(&pptx_bytes, source_rel_path.as_deref()))
}

/// Top-level `flutter_rust_bridge` entrypoint: compiles LaTeX via `texsync-pkg` and
/// loads any emitted `.synctex` index into the session.
///
/// # Errors
/// Returns [`FfiError`] on missing session, compiler/policy failure, cancellation, or panic.
pub fn compile_latex(
    session_id: String,
    engine: LatexEngine,
    cancel_token: Option<CancelToken>,
) -> Result<CompileResultDto, FfiError> {
    catch_unwind_ffi(|| global_manager().compile_latex(&session_id, engine, cancel_token))
}

/// Top-level `flutter_rust_bridge` entrypoint: loads a `.synctex` text stream into a session.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or the SyncTeX stream is invalid.
pub fn load_synctex(session_id: String, synctex_content: String) -> Result<usize, FfiError> {
    catch_unwind_ffi(|| global_manager().load_synctex(&session_id, &synctex_content))
}

/// Top-level `flutter_rust_bridge` entrypoint: performs SyncTeX forward search.
///
/// # Errors
/// Returns [`FfiError`] if the session or SyncTeX index is unavailable.
pub fn synctex_forward(
    session_id: String,
    file: String,
    line: u32,
) -> Result<Option<SyncTexPdfTarget>, FfiError> {
    catch_unwind_ffi(|| global_manager().synctex_forward(&session_id, &file, line))
}

/// Top-level `flutter_rust_bridge` entrypoint: performs SyncTeX reverse search.
///
/// # Errors
/// Returns [`FfiError`] if the session or SyncTeX index is unavailable.
pub fn synctex_reverse(
    session_id: String,
    page: u32,
    x_pt: f64,
    y_pt: f64,
) -> Result<Option<SyncTexSourceTarget>, FfiError> {
    catch_unwind_ffi(|| global_manager().synctex_reverse(&session_id, page, x_pt, y_pt))
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session's CRDT snapshot.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or CRDT serialization fails.
pub fn crdt_snapshot(session_id: String) -> Result<CrdtSnapshot, FfiError> {
    catch_unwind_ffi(|| global_manager().crdt_snapshot(&session_id))
}

/// Top-level `flutter_rust_bridge` entrypoint: merges a remote CRDT snapshot into a session.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing, payload exceeds limits, or snapshot is corrupt.
pub fn crdt_merge(
    session_id: String,
    remote_bytes: Vec<u8>,
) -> Result<Vec<CrdtHead>, FfiError> {
    catch_unwind_ffi(|| global_manager().crdt_merge(&session_id, &remote_bytes))
}

/// Top-level `flutter_rust_bridge` entrypoint: returns the session's CRDT causal frontier heads.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or CRDT lookup fails.
pub fn crdt_heads(session_id: String) -> Result<Vec<CrdtHead>, FfiError> {
    catch_unwind_ffi(|| global_manager().crdt_heads(&session_id))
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

#[cfg(test)]
mod tests {
    use super::*;
    use texsync_ir::IrNodeKind;
    use texsync_layout::DrawCommand;

    const SAMPLE_LATEX: &str = r#"\documentclass[12pt,a4paper]{article}
\usepackage{amsmath}
\usepackage{tikz}
\title{TeXSync Single Source of Truth}
\begin{document}
\section{Arquitectura}
Hola mundo desde TeXSync.
\begin{tikzpicture}
\draw (0,0) -- (1,1);
\end{tikzpicture}
\end{document}
"#;

    const SAMPLE_SYNCTEX: &str = "\
SyncTeX Version:1
Input:1:/proj/main.tex
Output:main.pdf
Magnification:1000
Unit:1
X Offset:0
Y Offset:0
Content:
{1
h1,7:4718592,6553600:13107200,786432,196608
}1
Postamble:
Count:1
";

    fn unique_temp_dir(label: &str) -> PathBuf {
        static SEQ: AtomicU64 = AtomicU64::new(0);
        let n = SEQ.fetch_add(1, Ordering::Relaxed);
        let dir = std::env::temp_dir().join(format!(
            "texsync_ffi_v2_{label}_{}_{n}",
            std::process::id()
        ));
        fs::create_dir_all(&dir).expect("create temp test dir");
        dir
    }

    fn collect_glyph_text(dl: &DisplayList) -> String {
        let mut out = String::new();
        for page in &dl.pages {
            for cmd in &page.commands {
                if let DrawCommand::GlyphRun { text, .. } = cmd {
                    out.push_str(text);
                    out.push('\n');
                }
            }
        }
        out
    }

    fn first_editable_text_node(manager: &SessionManager, session_id: &str) -> (String, String) {
        let handle = manager.get_session_handle(session_id).expect("session handle");
        let entry = handle.lock().expect("lock session");
        let doc = entry.sync_engine.document();
        for node in &doc.nodes {
            match &node.kind {
                IrNodeKind::Heading { title, .. } => return (node.id.clone(), title.clone()),
                IrNodeKind::Paragraph { children } => {
                    for child in children {
                        if let IrNodeKind::TextRun { text, .. } = &child.kind {
                            return (child.id.clone(), text.clone());
                        }
                    }
                }
                IrNodeKind::TextRun { text, .. } => return (node.id.clone(), text.clone()),
                _ => {}
            }
        }
        panic!("expected at least one editable text node in canonical IrDocument");
    }

    #[test]
    fn edit_mutates_single_canonical_sync_engine_with_zero_split_brain() {
        let manager = SessionManager::new();
        let opened = manager
            .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect("open_latex");
        let (target_id, original_text) = first_editable_text_node(&manager, &opened.session_id);

        let edited_summary = manager
            .apply_text_edit(
                &opened.session_id,
                TextEditRequest {
                    node_id: target_id.clone(),
                    byte_start: 0,
                    byte_end: original_text.len(),
                    replacement: "Arquitectura Unificada Sin SplitBrain".to_owned(),
                },
            )
            .expect("apply_text_edit");

        assert_eq!(edited_summary.revision, opened.revision + 1);
        assert!(edited_summary.can_undo);
        assert!(!edited_summary.can_redo);

        // Verify the sole CanonicalSyncEngine owns the updated text, and both
        // emit_latex and render_display_list reflect it directly.
        let emitted = manager.emit_latex(&opened.session_id).expect("emit_latex");
        assert!(emitted.contains("Arquitectura Unificada Sin SplitBrain"));
        assert!(emitted.contains(r"\begin{tikzpicture}"));

        let dl = manager
            .render_display_list(&opened.session_id)
            .expect("render_display_list");
        assert_eq!(dl.revision, edited_summary.revision);
        let rendered_text = collect_glyph_text(&dl);
        assert!(rendered_text.contains("Arquitectura Unificada Sin SplitBrain"));
    }

    #[test]
    fn undo_and_redo_synchronize_display_list_and_emit_latex() {
        let manager = SessionManager::new();
        let opened = manager
            .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect("open_latex");
        let (target_id, original_text) = first_editable_text_node(&manager, &opened.session_id);
        let initial_latex = manager.emit_latex(&opened.session_id).expect("initial latex");
        let initial_dl = manager
            .render_display_list(&opened.session_id)
            .expect("initial dl");
        let initial_rendered = collect_glyph_text(&initial_dl);

        // Edit
        let edited = manager
            .apply_text_edit(
                &opened.session_id,
                TextEditRequest {
                    node_id: target_id,
                    byte_start: 0,
                    byte_end: original_text.len(),
                    replacement: "Cambio Temporal".to_owned(),
                },
            )
            .expect("apply_text_edit");
        let edited_latex = manager.emit_latex(&opened.session_id).expect("edited latex");
        let edited_dl = manager
            .render_display_list(&opened.session_id)
            .expect("edited dl");
        assert!(edited_latex.contains("Cambio Temporal"));
        assert!(collect_glyph_text(&edited_dl).contains("Cambio Temporal"));
        assert_eq!(edited_dl.revision, edited.revision);

        // Undo must restore both emit_latex and DisplayList simultaneously
        let undone = manager.undo(&opened.session_id).expect("undo");
        assert!(!undone.can_undo);
        assert!(undone.can_redo);
        let undone_latex = manager.emit_latex(&opened.session_id).expect("undone latex");
        let undone_dl = manager
            .render_display_list(&opened.session_id)
            .expect("undone dl");
        assert_eq!(undone_latex, initial_latex);
        assert_eq!(collect_glyph_text(&undone_dl), initial_rendered);
        assert_eq!(undone_dl.revision, undone.revision);

        // Redo must re-apply the edit to both emit_latex and DisplayList simultaneously
        let redone = manager.redo(&opened.session_id).expect("redo");
        assert!(redone.can_undo);
        assert!(!redone.can_redo);
        let redone_latex = manager.emit_latex(&opened.session_id).expect("redone latex");
        let redone_dl = manager
            .render_display_list(&opened.session_id)
            .expect("redone dl");
        assert_eq!(redone_latex, edited_latex);
        assert!(collect_glyph_text(&redone_dl).contains("Cambio Temporal"));
        assert_eq!(redone_dl.revision, redone.revision);
    }

    #[test]
    fn save_document_atomic_detects_revision_and_disk_hash_conflicts() {
        let dir = unique_temp_dir("atomic_conflict");
        let target = dir.join("tesis_ñ_2026.tex");
        let target_str = target.to_string_lossy().to_string();

        let manager = SessionManager::new();
        let opened = manager
            .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect("open_latex");

        // 1. Initial atomic save succeeds with matching expected_revision.
        let saved = manager
            .save_document_atomic(&opened.session_id, &target_str, Some(opened.revision), None)
            .expect("initial atomic save must succeed");
        assert_eq!(saved.revision, opened.revision);
        assert!(target.is_file());

        // 2. Stale expected_revision must be rejected with FfiError::RevisionConflict.
        let stale_err = manager
            .save_document_atomic(
                &opened.session_id,
                &target_str,
                Some(opened.revision + 99),
                Some(&saved.content_hash),
            )
            .expect_err("stale revision must fail");
        assert!(matches!(stale_err, FfiError::RevisionConflict { .. }));

        // 3. Simulate external concurrent modification on disk -> atomic_write_checked
        //    must detect the hash mismatch and refuse to silently overwrite.
        fs::write(&target, b"% external concurrent edit\n").expect("simulate external edit");
        let disk_conflict = manager
            .save_document_atomic(
                &opened.session_id,
                &target_str,
                Some(opened.revision),
                Some(&saved.content_hash),
            )
            .expect_err("concurrent external disk edit must trigger conflict");
        assert!(matches!(disk_conflict, FfiError::RevisionConflict { .. }));
        assert_eq!(
            fs::read_to_string(&target).expect("read external edit"),
            "% external concurrent edit\n"
        );

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn open_user_file_and_hit_test_and_synctex_and_ooxml_adapters_work_end_to_end() {
        let dir = unique_temp_dir("user_file_e2e");
        let file_path = dir.join("artículo_cancún.tex");
        fs::write(&file_path, SAMPLE_LATEX).expect("write unicode tex file");

        let manager = SessionManager::new();
        let opened = manager
            .open_user_file(&file_path.to_string_lossy(), TargetFormat::WordA4)
            .expect("open_user_file");
        assert!(opened.source_path.is_some());
        assert!(opened.content_hash.is_some());

        // Hit-test via CanonicalLayoutAdapter resolves canonical String node_id.
        let dl = manager
            .render_display_list(&opened.session_id)
            .expect("render_display_list");
        let first_cmd = dl.pages[0]
            .commands
            .iter()
            .find(|c| c.node_id().0 > 0)
            .expect("at least one non-chrome draw command");
        let b = first_cmd.bounds();
        let hit = manager
            .hit_test(
                &opened.session_id,
                0,
                b.x + b.width * 0.5,
                b.y + b.height * 0.5,
            )
            .expect("hit_test")
            .expect("hit result");
        assert!(!hit.node_id.is_empty());

        // OOXML delegation via CanonicalOoxmlAdapter (.docx & .pptx round-trips).
        let docx = manager.export_docx(&opened.session_id).expect("export_docx");
        assert!(docx.bytes.starts_with(b"PK\x03\x04"));
        let reimported_docx = manager
            .import_docx(&docx.bytes, Some("imported/paper.docx"))
            .expect("import_docx");
        assert!(reimported_docx.node_count > 0);

        let pptx = manager.export_pptx(&opened.session_id).expect("export_pptx");
        assert!(pptx.bytes.starts_with(b"PK\x03\x04"));
        let reimported_pptx = manager
            .import_pptx(&pptx.bytes, Some("imported/slides.pptx"))
            .expect("import_pptx");
        assert!(reimported_pptx.node_count > 0);

        // SyncTeX forward & reverse search.
        let count = manager
            .load_synctex(&opened.session_id, SAMPLE_SYNCTEX)
            .expect("load_synctex");
        assert_eq!(count, 1);
        let fwd = manager
            .synctex_forward(&opened.session_id, "main.tex", 7)
            .expect("synctex_forward")
            .expect("forward target");
        assert_eq!(fwd.page, 1);
        let rev = manager
            .synctex_reverse(&opened.session_id, 1, 80.0, 95.0)
            .expect("synctex_reverse")
            .expect("reverse target");
        assert_eq!(rev.line, 7);

        // compile_latex respects cooperative CancelToken.
        let cancelled = CancelToken::new();
        cancelled.cancel();
        let compile_err = manager
            .compile_latex(&opened.session_id, LatexEngine::PdfLatex, Some(cancelled))
            .expect_err("cancelled compile must fail cleanly");
        assert!(matches!(compile_err, FfiError::CompileFailed(_)));

        // CRDT snapshot + heads work cleanly.
        let heads = manager.crdt_heads(&opened.session_id).expect("crdt_heads");
        assert_eq!(heads.len(), 1);
        let snap = manager
            .crdt_snapshot(&opened.session_id)
            .expect("crdt_snapshot");
        assert!(!snap.payload.is_empty());

        // close_session releases slot.
        manager
            .close_session(&opened.session_id)
            .expect("close_session");
        assert!(matches!(
            manager.emit_latex(&opened.session_id),
            Err(FfiError::SessionNotFound(_))
        ));

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn enforces_session_limits_and_catch_unwind_boundary() {
        let mut limits = ResourceLimits::new();
        limits.max_sessions = 1;
        let manager = SessionManager::with_limits(limits);

        let s1 = manager
            .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect("first session");
        let err = manager
            .open_latex(SAMPLE_LATEX, TargetFormat::WordA4)
            .expect_err("second session must exceed limit");
        assert_eq!(err, FfiError::SessionLimitExceeded { max: 1 });

        manager.close_session(&s1.session_id).expect("close s1");
        assert_eq!(manager.active_session_count(), 0);

        let panicked: Result<(), FfiError> = catch_unwind_ffi(|| panic!("simulated FFI panic"));
        assert!(matches!(panicked, Err(FfiError::InternalPanic(_))));
    }
}
