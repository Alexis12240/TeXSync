// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! High-level FFI API ready for `flutter_rust_bridge` code generation.
//!
//! All public structs use owned, FFI-safe types (`String`, `Vec`, primitives) and all
//! top-level functions delegate to a thread-safe [`SessionManager`].

use std::collections::HashMap;
use std::fmt;
use std::fmt::Write as _;
use std::sync::{Mutex, OnceLock};
use std::time::Instant;

use texsync_layout::{
    DisplayList, FigureAnchor, IrDocument, IrNodeKind, NodeId, PageGeometry, PageLayoutEngine,
    PdfExportBackend, PdfExportOptions, TextStyle, export_pdf as layout_export_pdf,
};
use texsync_sync::{IrCommand, SyncEngine};

#[cfg(feature = "serde")]
use serde::{Deserialize, Serialize};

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
}

/// Lightweight summary returned after opening or mutating a session.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct SessionSummary {
    pub session_id: String,
    pub title: String,
    pub node_count: usize,
    pub revision: u64,
    pub page_count: usize,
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

/// Binary export artifact returned to Flutter (PDF, DOCX, or PPTX).
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct ExportArtifact {
    pub mime_type: String,
    pub suggested_filename: String,
    pub bytes: Vec<u8>,
    pub warnings: Vec<String>,
}

/// Aggregated latency telemetry across FFI operations in milliseconds.
#[derive(Debug, Clone, PartialEq, Default)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub struct LatencyStats {
    pub open_latex_avg_ms: f64,
    pub apply_text_edit_avg_ms: f64,
    pub render_display_list_avg_ms: f64,
    pub export_pdf_avg_ms: f64,
    pub export_docx_avg_ms: f64,
    pub export_pptx_avg_ms: f64,
    pub last_render_ms: f64,
    pub total_operations: u64,
}

/// FFI error type serialized cleanly across the Dart/Rust boundary.
#[derive(Debug, Clone, PartialEq, Eq)]
#[cfg_attr(feature = "serde", derive(Serialize, Deserialize))]
pub enum FfiError {
    SessionNotFound(String),
    SyncFailed(String),
    ExportFailed(String),
    LockPoisoned,
}

impl fmt::Display for FfiError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::SessionNotFound(id) => write!(f, "session '{id}' not found"),
            Self::SyncFailed(msg) => write!(f, "sync error: {msg}"),
            Self::ExportFailed(msg) => write!(f, "export error: {msg}"),
            Self::LockPoisoned => write!(f, "internal session lock poisoned"),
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
    render_display_list: OpMetric,
    export_pdf: OpMetric,
    export_docx: OpMetric,
    export_pptx: OpMetric,
}

impl TelemetryBook {
    fn snapshot(&self) -> LatencyStats {
        LatencyStats {
            open_latex_avg_ms: self.open_latex.avg(),
            apply_text_edit_avg_ms: self.apply_text_edit.avg(),
            render_display_list_avg_ms: self.render_display_list.avg(),
            export_pdf_avg_ms: self.export_pdf.avg(),
            export_docx_avg_ms: self.export_docx.avg(),
            export_pptx_avg_ms: self.export_pptx.avg(),
            last_render_ms: self.render_display_list.last_ms,
            total_operations: self.open_latex.count
                + self.apply_text_edit.count
                + self.render_display_list.count
                + self.export_pdf.count
                + self.export_docx.count
                + self.export_pptx.count,
        }
    }
}

#[derive(Debug)]
struct SessionEntry {
    sync: SyncEngine,
    cached_display_list: Option<DisplayList>,
    telemetry: TelemetryBook,
}

#[derive(Debug, Default)]
struct SessionStore {
    next_id: u64,
    sessions: HashMap<String, SessionEntry>,
    global_telemetry: TelemetryBook,
}

/// Thread-safe manager owning active editing sessions, layout caching, and latency metrics.
#[derive(Debug, Default)]
pub struct SessionManager {
    store: Mutex<SessionStore>,
    layout_engine: PageLayoutEngine,
}

impl SessionManager {
    #[must_use]
    pub fn new() -> Self {
        Self {
            store: Mutex::new(SessionStore::default()),
            layout_engine: PageLayoutEngine::default(),
        }
    }

    /// Parses LaTeX source into an [`IrDocument`], creates a new session, and computes initial layout.
    ///
    /// # Errors
    /// Returns [`FfiError::LockPoisoned`] if the internal mutex is poisoned.
    pub fn open_latex(
        &self,
        latex_source: &str,
        format: TargetFormat,
    ) -> Result<SessionSummary, FfiError> {
        let started = Instant::now();
        let doc = parse_basic_latex_to_ir(latex_source, format.to_geometry());
        let display_list = self.layout_engine.layout(&doc);
        let title = doc.title.clone();
        let node_count = doc.nodes.len();
        let revision = doc.revision;
        let page_count = display_list.page_count();

        let mut store = self.store.lock().map_err(|_| FfiError::LockPoisoned)?;
        store.next_id += 1;
        let session_id = format!("sess-{}", store.next_id);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        let mut telemetry = TelemetryBook::default();
        telemetry.open_latex.record(elapsed_ms);
        store.global_telemetry.open_latex.record(elapsed_ms);

        store.sessions.insert(
            session_id.clone(),
            SessionEntry {
                sync: SyncEngine::new(doc),
                cached_display_list: Some(display_list),
                telemetry,
            },
        );

        Ok(SessionSummary {
            session_id,
            title,
            node_count,
            revision,
            page_count,
        })
    }

    /// Applies an atomic text edit to a node in the given session and invalidates layout cache.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::SyncFailed`].
    pub fn apply_text_edit(
        &self,
        session_id: &str,
        edit: TextEditRequest,
    ) -> Result<SessionSummary, FfiError> {
        let started = Instant::now();
        let mut store = self.store.lock().map_err(|_| FfiError::LockPoisoned)?;
        let entry = store
            .sessions
            .get_mut(session_id)
            .ok_or_else(|| FfiError::SessionNotFound(session_id.to_owned()))?;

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

        let dl = self.layout_engine.layout(entry.sync.document());
        let summary = SessionSummary {
            session_id: session_id.to_owned(),
            title: entry.sync.document().title.clone(),
            node_count: entry.sync.document().nodes.len(),
            revision: entry.sync.revision(),
            page_count: dl.page_count(),
        };
        entry.cached_display_list = Some(dl);

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        entry.telemetry.apply_text_edit.record(elapsed_ms);
        store.global_telemetry.apply_text_edit.record(elapsed_ms);

        Ok(summary)
    }

    /// Renders (or returns the up-to-date cached) [`DisplayList`] for the session.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] if the session does not exist.
    pub fn render_display_list(&self, session_id: &str) -> Result<DisplayList, FfiError> {
        let started = Instant::now();
        let mut store = self.store.lock().map_err(|_| FfiError::LockPoisoned)?;
        let entry = store
            .sessions
            .get_mut(session_id)
            .ok_or_else(|| FfiError::SessionNotFound(session_id.to_owned()))?;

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
        store.global_telemetry.render_display_list.record(elapsed_ms);

        Ok(dl)
    }

    /// Exports the session's [`DisplayList`] to a PDF 1.7 binary artifact.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::ExportFailed`].
    pub fn export_pdf(&self, session_id: &str) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let dl = self.render_display_list(session_id)?;
        let result = layout_export_pdf(
            &dl,
            &PdfExportBackend::OfficeDisplayListVector,
            &PdfExportOptions::default(),
        )
        .map_err(|e| FfiError::ExportFailed(e.to_string()))?;

        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        if let Ok(mut store) = self.store.lock() {
            if let Some(entry) = store.sessions.get_mut(session_id) {
                entry.telemetry.export_pdf.record(elapsed_ms);
            }
            store.global_telemetry.export_pdf.record(elapsed_ms);
        }

        let filename = format!("{}.pdf", slugify(&dl.document_title));
        Ok(ExportArtifact {
            mime_type: "application/pdf".to_owned(),
            suggested_filename: filename,
            bytes: result.bytes,
            warnings: result.warnings,
        })
    }

    /// Exports the session's IR into a minimal valid OOXML `.docx` ZIP package.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::LockPoisoned`].
    pub fn export_docx(&self, session_id: &str) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let doc = {
            let store = self.store.lock().map_err(|_| FfiError::LockPoisoned)?;
            let entry = store
                .sessions
                .get(session_id)
                .ok_or_else(|| FfiError::SessionNotFound(session_id.to_owned()))?;
            entry.sync.document().clone()
        };

        let bytes = build_minimal_docx(&doc);
        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        if let Ok(mut store) = self.store.lock() {
            if let Some(entry) = store.sessions.get_mut(session_id) {
                entry.telemetry.export_docx.record(elapsed_ms);
            }
            store.global_telemetry.export_docx.record(elapsed_ms);
        }

        Ok(ExportArtifact {
            mime_type: "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
                .to_owned(),
            suggested_filename: format!("{}.docx", slugify(&doc.title)),
            bytes,
            warnings: Vec::new(),
        })
    }

    /// Exports the session's IR into a minimal valid OOXML `.pptx` ZIP package.
    ///
    /// # Errors
    /// Returns [`FfiError::SessionNotFound`] or [`FfiError::LockPoisoned`].
    pub fn export_pptx(&self, session_id: &str) -> Result<ExportArtifact, FfiError> {
        let started = Instant::now();
        let doc = {
            let store = self.store.lock().map_err(|_| FfiError::LockPoisoned)?;
            let entry = store
                .sessions
                .get(session_id)
                .ok_or_else(|| FfiError::SessionNotFound(session_id.to_owned()))?;
            entry.sync.document().clone()
        };

        let bytes = build_minimal_pptx(&doc);
        let elapsed_ms = started.elapsed().as_secs_f64() * 1000.0;
        if let Ok(mut store) = self.store.lock() {
            if let Some(entry) = store.sessions.get_mut(session_id) {
                entry.telemetry.export_pptx.record(elapsed_ms);
            }
            store.global_telemetry.export_pptx.record(elapsed_ms);
        }

        Ok(ExportArtifact {
            mime_type: "application/vnd.openxmlformats-officedocument.presentationml.presentation"
                .to_owned(),
            suggested_filename: format!("{}.pptx", slugify(&doc.title)),
            bytes,
            warnings: Vec::new(),
        })
    }

    /// Returns latency statistics for a specific session, or global aggregates when `None`.
    #[must_use]
    pub fn get_latency_stats(&self, session_id: Option<&str>) -> LatencyStats {
        let Ok(store) = self.store.lock() else {
            return LatencyStats::default();
        };
        if let Some(id) = session_id {
            store
                .sessions
                .get(id)
                .map_or_else(LatencyStats::default, |e| e.telemetry.snapshot())
        } else {
            store.global_telemetry.snapshot()
        }
    }
}

fn global_manager() -> &'static SessionManager {
    static INSTANCE: OnceLock<SessionManager> = OnceLock::new();
    INSTANCE.get_or_init(SessionManager::new)
}

/// Top-level `flutter_rust_bridge` entrypoint: opens a LaTeX source document.
///
/// # Errors
/// Returns [`FfiError`] if session creation fails.
pub fn open_latex(latex_source: String, format: TargetFormat) -> Result<SessionSummary, FfiError> {
    global_manager().open_latex(&latex_source, format)
}

/// Top-level `flutter_rust_bridge` entrypoint: applies a text edit to an open session.
///
/// # Errors
/// Returns [`FfiError`] if the session or edit range is invalid.
pub fn apply_text_edit(
    session_id: String,
    edit: TextEditRequest,
) -> Result<SessionSummary, FfiError> {
    global_manager().apply_text_edit(&session_id, edit)
}

/// Top-level `flutter_rust_bridge` entrypoint: renders the current [`DisplayList`].
///
/// # Errors
/// Returns [`FfiError`] if the session does not exist.
pub fn render_display_list(session_id: String) -> Result<DisplayList, FfiError> {
    global_manager().render_display_list(&session_id)
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to PDF 1.7.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing or PDF generation fails.
pub fn export_pdf(session_id: String) -> Result<ExportArtifact, FfiError> {
    global_manager().export_pdf(&session_id)
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to OOXML `.docx`.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing.
pub fn export_docx(session_id: String) -> Result<ExportArtifact, FfiError> {
    global_manager().export_docx(&session_id)
}

/// Top-level `flutter_rust_bridge` entrypoint: exports the session to OOXML `.pptx`.
///
/// # Errors
/// Returns [`FfiError`] if the session is missing.
pub fn export_pptx(session_id: String) -> Result<ExportArtifact, FfiError> {
    global_manager().export_pptx(&session_id)
}

/// Top-level `flutter_rust_bridge` entrypoint: retrieves latency telemetry.
#[must_use]
pub fn get_latency_stats(session_id: Option<String>) -> LatencyStats {
    global_manager().get_latency_stats(session_id.as_deref())
}

// ---------------------------------------------------------------------------
// Minimal LaTeX -> IR parser (offline fallback before texsync-latex wiring)
// ---------------------------------------------------------------------------

fn parse_basic_latex_to_ir(source: &str, geometry: PageGeometry) -> IrDocument {
    let mut title = "Untitled Document".to_owned();
    let mut doc = IrDocument::new(&title, geometry);
    let mut in_equation = false;
    let mut eq_buf = String::new();
    let mut para_buf = String::new();

    let flush_para = |doc: &mut IrDocument, buf: &mut String| {
        let trimmed = buf.trim();
        if !trimmed.is_empty() {
            doc.push_node(IrNodeKind::Paragraph {
                text: trimmed.to_owned(),
                style: TextStyle::default(),
            });
        }
        buf.clear();
    };

    for raw_line in source.lines() {
        let line = raw_line.trim();
        if line.starts_with('%')
            || line.starts_with(r"\documentclass")
            || line.starts_with(r"\usepackage")
            || line == r"\begin{document}"
            || line == r"\end{document}"
            || line == r"\maketitle"
        {
            continue;
        }

        if let Some(arg) = extract_brace_arg(line, r"\title") {
            title = arg.to_owned();
            doc.title.clone_from(&title);
            continue;
        }

        if line == r"\begin{equation}" || line == r"\[" {
            flush_para(&mut doc, &mut para_buf);
            in_equation = true;
            eq_buf.clear();
            continue;
        }
        if line == r"\end{equation}" || line == r"\]" {
            in_equation = false;
            doc.push_node(IrNodeKind::MathBlock {
                latex: eq_buf.trim().to_owned(),
                display_mode: true,
            });
            eq_buf.clear();
            continue;
        }
        if in_equation {
            if !eq_buf.is_empty() {
                eq_buf.push(' ');
            }
            eq_buf.push_str(line);
            continue;
        }

        if line.starts_with(r"\begin{frame}") {
            flush_para(&mut doc, &mut para_buf);
            if !doc.nodes.is_empty() {
                doc.push_node(IrNodeKind::SlideBreak);
            }
            if let Some(frame_title) = extract_brace_arg(line, r"\begin{frame}") {
                doc.push_node(IrNodeKind::Heading {
                    level: 1,
                    text: frame_title.to_owned(),
                });
            }
            continue;
        }
        if line == r"\end{frame}" || line == r"\newpage" {
            flush_para(&mut doc, &mut para_buf);
            if line == r"\newpage" {
                doc.push_node(IrNodeKind::SlideBreak);
            }
            continue;
        }

        if let Some(sec) = extract_brace_arg(line, r"\section") {
            flush_para(&mut doc, &mut para_buf);
            doc.push_node(IrNodeKind::Heading {
                level: 1,
                text: sec.to_owned(),
            });
            continue;
        }
        if let Some(sub) = extract_brace_arg(line, r"\subsection") {
            flush_para(&mut doc, &mut para_buf);
            doc.push_node(IrNodeKind::Heading {
                level: 2,
                text: sub.to_owned(),
            });
            continue;
        }
        if let Some(img) = extract_brace_arg(line, r"\includegraphics") {
            flush_para(&mut doc, &mut para_buf);
            doc.push_node(IrNodeKind::Figure {
                asset_uri: img.to_owned(),
                caption: String::new(),
                width_pt: 280.0,
                height_pt: 160.0,
                anchor: FigureAnchor::Inline,
            });
            continue;
        }

        if line.is_empty() {
            flush_para(&mut doc, &mut para_buf);
        } else {
            if !para_buf.is_empty() {
                para_buf.push(' ');
            }
            para_buf.push_str(line);
        }
    }

    flush_para(&mut doc, &mut para_buf);
    doc
}

fn extract_brace_arg<'a>(line: &'a str, prefix: &str) -> Option<&'a str> {
    let rest = line.strip_prefix(prefix)?;
    let open = rest.find('{')?;
    let after_open = &rest[open + 1..];
    let close = after_open.rfind('}')?;
    Some(&after_open[..close])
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

fn xml_escape(input: &str) -> String {
    let mut out = String::with_capacity(input.len());
    for ch in input.chars() {
        match ch {
            '&' => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\'' => out.push_str("&apos;"),
            c => out.push(c),
        }
    }
    out
}

// ---------------------------------------------------------------------------
// Pure-Rust minimal OOXML (.docx / .pptx) ZIP emitters (Store method 0)
// ---------------------------------------------------------------------------

fn build_minimal_docx(doc: &IrDocument) -> Vec<u8> {
    let mut body = String::new();
    for node in &doc.nodes {
        match &node.kind {
            IrNodeKind::Heading { level, text } => {
                let style = format!("Heading{}", (*level).clamp(1, 3));
                let _ = write!(
                    body,
                    "<w:p><w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>\
                     <w:r><w:t>{}</w:t></w:r></w:p>",
                    xml_escape(text)
                );
            }
            IrNodeKind::Paragraph { text, .. } => {
                let _ = write!(
                    body,
                    "<w:p><w:r><w:t xml:space=\"preserve\">{}</w:t></w:r></w:p>",
                    xml_escape(text)
                );
            }
            IrNodeKind::MathBlock { latex, .. } => {
                let _ = write!(
                    body,
                    "<w:p><m:oMathPara><m:oMath><m:r><m:t>{}</m:t></m:r></m:oMath></m:oMathPara></w:p>",
                    xml_escape(latex)
                );
            }
            IrNodeKind::Figure {
                asset_uri, caption, ..
            } => {
                let _ = write!(
                    body,
                    "<w:p><w:r><w:t>[Figure: {} — {}]</w:t></w:r></w:p>",
                    xml_escape(asset_uri),
                    xml_escape(caption)
                );
            }
            IrNodeKind::Citation { formatted, .. } => {
                let _ = write!(
                    body,
                    "<w:p><w:r><w:t>{}</w:t></w:r></w:p>",
                    xml_escape(formatted)
                );
            }
            _ => {}
        }
    }

    let content_types = r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
  <Default Extension="xml" ContentType="application/xml"/>
  <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
</Types>"#;

    let rels = r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
</Relationships>"#;

    let document_xml = format!(
        r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:m="http://schemas.openxmlformats.org/officeDocument/2006/math">
  <w:body>{body}<w:sectPr/></w:body>
</w:document>"#
    );

    write_zip_store(&[
        ("[Content_Types].xml", content_types.as_bytes()),
        ("_rels/.rels", rels.as_bytes()),
        ("word/document.xml", document_xml.as_bytes()),
    ])
}

fn build_minimal_pptx(doc: &IrDocument) -> Vec<u8> {
    let mut slide_texts = Vec::new();
    let mut current = Vec::new();
    for node in &doc.nodes {
        match &node.kind {
            IrNodeKind::SlideBreak => {
                slide_texts.push(std::mem::take(&mut current));
            }
            IrNodeKind::Heading { text, .. } | IrNodeKind::Paragraph { text, .. } => {
                current.push(text.clone());
            }
            IrNodeKind::MathBlock { latex, .. } => {
                current.push(latex.clone());
            }
            _ => {}
        }
    }
    if !current.is_empty() || slide_texts.is_empty() {
        slide_texts.push(current);
    }

    let mut content_types = String::from(
        r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
  <Default Extension="xml" ContentType="application/xml"/>
  <Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/>"#,
    );
    let mut sld_id_lst = String::new();
    let mut pres_rels = String::from(
        r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">"#,
    );

    let mut slide_files: Vec<(String, Vec<u8>)> = Vec::with_capacity(slide_texts.len());
    for (idx, lines) in slide_texts.iter().enumerate() {
        let num = idx + 1;
        let _ = write!(
            content_types,
            "\n  <Override PartName=\"/ppt/slides/slide{num}.xml\" \
             ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>"
        );
        let _ = write!(
            sld_id_lst,
            "<p:sldId id=\"{}\" r:id=\"rId{num}\"/>",
            255 + num
        );
        let _ = write!(
            pres_rels,
            "\n  <Relationship Id=\"rId{num}\" \
             Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" \
             Target=\"slides/slide{num}.xml\"/>"
        );

        let body_paragraphs: String = lines
            .iter()
            .map(|l| format!("<a:p><a:r><a:t>{}</a:t></a:r></a:p>", xml_escape(l)))
            .collect();
        let slide_xml = format!(
            r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<p:sld xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
  <p:cSld><p:spTree><p:sp><p:txBody><a:bodyPr/>{body_paragraphs}</p:txBody></p:sp></p:spTree></p:cSld>
</p:sld>"#
        );
        slide_files.push((format!("ppt/slides/slide{num}.xml"), slide_xml.into_bytes()));
    }
    content_types.push_str("\n</Types>");
    pres_rels.push_str("\n</Relationships>");

    let root_rels = r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="ppt/presentation.xml"/>
</Relationships>"#;

    let presentation_xml = format!(
        r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<p:presentation xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main">
  <p:sldIdLst>{sld_id_lst}</p:sldIdLst>
  <p:sldSz cx="12192000" cy="6858000"/>
</p:presentation>"#
    );

    let mut entries: Vec<(&str, &[u8])> = vec![
        ("[Content_Types].xml", content_types.as_bytes()),
        ("_rels/.rels", root_rels.as_bytes()),
        ("ppt/presentation.xml", presentation_xml.as_bytes()),
        ("ppt/_rels/presentation.xml.rels", pres_rels.as_bytes()),
    ];
    for (name, bytes) in &slide_files {
        entries.push((name.as_str(), bytes.as_slice()));
    }
    write_zip_store(&entries)
}

/// Minimal pure-Rust ZIP (Method 0 / Store) writer with standard IEEE 802.3 CRC-32.
fn write_zip_store(files: &[(&str, &[u8])]) -> Vec<u8> {
    let mut out = Vec::new();
    let mut central_dir = Vec::new();

    for (name, data) in files {
        let name_bytes = name.as_bytes();
        let crc = crc32_ieee(data);
        let size = data.len() as u32;
        let local_offset = out.len() as u32;

        // Local file header
        out.extend_from_slice(&0x0403_4b50_u32.to_le_bytes());
        out.extend_from_slice(&20_u16.to_le_bytes()); // version needed
        out.extend_from_slice(&0_u16.to_le_bytes()); // flags
        out.extend_from_slice(&0_u16.to_le_bytes()); // method: store
        out.extend_from_slice(&0_u16.to_le_bytes()); // mod time
        out.extend_from_slice(&0_u16.to_le_bytes()); // mod date
        out.extend_from_slice(&crc.to_le_bytes());
        out.extend_from_slice(&size.to_le_bytes());
        out.extend_from_slice(&size.to_le_bytes());
        out.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        out.extend_from_slice(&0_u16.to_le_bytes()); // extra len
        out.extend_from_slice(name_bytes);
        out.extend_from_slice(data);

        // Central directory header
        central_dir.extend_from_slice(&0x0201_4b50_u32.to_le_bytes());
        central_dir.extend_from_slice(&20_u16.to_le_bytes()); // version made by
        central_dir.extend_from_slice(&20_u16.to_le_bytes()); // version needed
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // flags
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // method
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // mod time
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // mod date
        central_dir.extend_from_slice(&crc.to_le_bytes());
        central_dir.extend_from_slice(&size.to_le_bytes());
        central_dir.extend_from_slice(&size.to_le_bytes());
        central_dir.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // extra len
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // comment len
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // disk number
        central_dir.extend_from_slice(&0_u16.to_le_bytes()); // internal attrs
        central_dir.extend_from_slice(&0_u32.to_le_bytes()); // external attrs
        central_dir.extend_from_slice(&local_offset.to_le_bytes());
        central_dir.extend_from_slice(name_bytes);
    }

    let cd_offset = out.len() as u32;
    let cd_size = central_dir.len() as u32;
    out.extend_from_slice(&central_dir);

    // End of central directory record
    let count = files.len() as u16;
    out.extend_from_slice(&0x0605_4b50_u32.to_le_bytes());
    out.extend_from_slice(&0_u16.to_le_bytes());
    out.extend_from_slice(&0_u16.to_le_bytes());
    out.extend_from_slice(&count.to_le_bytes());
    out.extend_from_slice(&count.to_le_bytes());
    out.extend_from_slice(&cd_size.to_le_bytes());
    out.extend_from_slice(&cd_offset.to_le_bytes());
    out.extend_from_slice(&0_u16.to_le_bytes());

    out
}

fn crc32_ieee(bytes: &[u8]) -> u32 {
    let mut crc = 0xFFFF_FFFF_u32;
    for &b in bytes {
        crc ^= u32::from(b);
        for _ in 0..8 {
            let mask = (crc & 1).wrapping_neg();
            crc = (crc >> 1) ^ (0xEDB8_8320 & mask);
        }
    }
    !crc
}

#[cfg(test)]
mod tests {
    use super::*;

    const SAMPLE_TEX: &str = r#"
\documentclass{article}
\title{TeXSync FFI Demo}
\begin{document}
\section{Overview}
Live bidirectional editing between LaTeX and Office.

\[
E = mc^2
\]
\end{document}
"#;

    #[test]
    fn full_ffi_session_lifecycle_and_exports() {
        let manager = SessionManager::new();
        let opened = manager
            .open_latex(SAMPLE_TEX, TargetFormat::WordA4)
            .expect("open_latex");
        assert_eq!(opened.title, "TeXSync FFI Demo");
        assert!(opened.node_count >= 3);

        let dl = manager
            .render_display_list(&opened.session_id)
            .expect("render");
        assert_eq!(dl.page_count(), 1);

        // Edit the first heading node (NodeId(1) = "Overview")
        let edited = manager
            .apply_text_edit(
                &opened.session_id,
                TextEditRequest {
                    node_id: 1,
                    byte_start: 0,
                    byte_end: 8,
                    replacement: "Architecture".to_owned(),
                },
            )
            .expect("apply_text_edit");
        assert_eq!(edited.revision, opened.revision + 1);

        let pdf = manager.export_pdf(&opened.session_id).expect("export_pdf");
        assert!(pdf.bytes.starts_with(b"%PDF-1.7\n"));
        assert_eq!(pdf.mime_type, "application/pdf");

        let docx = manager
            .export_docx(&opened.session_id)
            .expect("export_docx");
        assert!(docx.bytes.starts_with(b"PK\x03\x04"));
        assert!(docx.suggested_filename.ends_with(".docx"));

        let pptx = manager
            .export_pptx(&opened.session_id)
            .expect("export_pptx");
        assert!(pptx.bytes.starts_with(b"PK\x03\x04"));
        assert!(pptx.suggested_filename.ends_with(".pptx"));

        let stats = manager.get_latency_stats(Some(&opened.session_id));
        assert!(stats.total_operations >= 6);
    }
}
