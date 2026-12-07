// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Suite de pruebas de integración E2E, seguridad y regresión para **P0 Foundation v2** (Etapa F).
//!
//! Reubicada dentro del crate válido `core/crates/texsync-ffi/tests/p0_foundation_e2e.rs`
//! (no en la raíz del workspace virtual).
//!
//! # Ejecución
//! ```bash
//! cargo test -p texsync-ffi --test p0_foundation_e2e --locked
//! ```
//!
//! # Cobertura
//! - **Bloque A (Ciclo E2E sobre `SessionManager`):** `open_latex` → `apply_text_edit` →
//!   `undo`/`redo` → `render_display_list` + `hit_test` + verificación `is_finite()` →
//!   `export_pdf` (`%PDF-1.7`) → `export_docx`/`import_docx` → `save_document_atomic` con
//!   detección explícita de conflicto de revisión (`FfiError::RevisionConflict`).
//! - **Bloque B (Batería negativa de seguridad):** Zip Slip (`../../evil.xml`, backslashes,
//!   rutas absolutas), ZIP bomb (ratio > 100:1 y overflow), separación estricta entre
//!   `validate_safe_rel_path` y `validate_user_selected_path(..., UserPathOp::*)`, profundidad
//!   máxima en parser matemático (`MAX_MATH_DEPTH`), neutralización de inyección LaTeX
//!   (`\write18`, `-shell-escape`), enum cerrado `OfficeComApp`, y `atomic_write_checked`
//!   con `SavePrecondition` y recuperación `.bak`.
//! - **Bloque C (`SessionManager`):** `close_session`, límite `MAX_SESSIONS` y telemetría
//!   real determinista (`get_latency_stats`).

#![forbid(unsafe_code)]

use std::fs;
use std::path::PathBuf;
use std::sync::atomic::{AtomicU64, Ordering};

use texsync_ffi::{
    FfiError, MAX_SESSIONS, PdfBackendRequest, SessionManager, TargetFormat, TextEditRequest,
};
use texsync_ir::atomic_io::{SavePrecondition, atomic_write_checked, recover_from_backup};
use texsync_ir::error::CoreError;
use texsync_ir::limits::{MAX_MATH_DEPTH, MAX_ZIP_COMPRESSION_RATIO, ResourceLimits};
use texsync_ir::security::{
    CancelToken, LatexProcessPolicy, OfficeComApp, UserPathOp, ZipBudgetTracker,
    escape_latex_text, sanitize_cite_key, validate_safe_rel_path, validate_user_selected_path,
    validate_zip_budget, validate_zip_entry_path,
};
use texsync_layout::{
    DisplayList, DisplayPage, DrawCommand, PageGeometry, PdfExportBackend, PdfExportError,
    PdfExportOptions, RectF, emit_pdf_1_7, export_pdf,
};
use texsync_math::latex_to_ast;
use texsync_ooxml::{OoxmlError, OoxmlPackage};

static TEMP_SEQ: AtomicU64 = AtomicU64::new(0);

/// Documento LaTeX académico de prueba con `RawTex` (TikZ), ecuación `amsmath` y cita BibTeX.
const SAMPLE_ACADEMIC_TEX: &str = r#"\documentclass[12pt,letterpaper]{article}
\usepackage[utf8]{inputenc}
\usepackage[spanish]{babel}
\usepackage{amsmath}
\usepackage{tikz}
\title{Control PID de Posición en Actuadores de Corriente Continua}
\author{TeXSync QA}
\date{2026}
\begin{document}
\maketitle
\section{Formulación Dinámica}
La dinámica angular del motor se modela mediante la ley PID clásica \cite{ogata2010}.
\begin{equation}
u(t) = K_p e(t) + K_i \int_0^t e(\tau)\,d\tau + K_d \frac{de(t)}{dt}
\end{equation}
\begin{tikzpicture}
\draw[->] (0,0) -- (3,0) node[right] {$t$};
\draw[->] (0,0) -- (0,2) node[above] {$u(t)$};
\end{tikzpicture}
\end{document}
"#;

/// Presentación Beamer de prueba con `RawTex` TikZ y notas del orador.
const SAMPLE_BEAMER_TEX: &str = r#"\documentclass[aspectratio=169]{beamer}
\usepackage[utf8]{inputenc}
\usepackage{amsmath}
\usepackage{tikz}
\title{Arquitectura TeXSync v4}
\begin{document}
\begin{frame}{Pipeline Modular}
Sincronización bidireccional con ecuaciones: $e^{i\pi} + 1 = 0$.
\begin{tikzpicture}
\draw (0,0) rectangle (2,1);
\end{tikzpicture}
\note{Explicar separación de representaciones.}
\end{frame}
\end{document}
"#;

/// Crea un directorio temporal aislado por prueba sin dependencias externas.
fn unique_temp_dir(tag: &str) -> PathBuf {
    let seq = TEMP_SEQ.fetch_add(1, Ordering::Relaxed);
    let pid = std::process::id();
    let dir = std::env::temp_dir().join(format!("texsync_p0_v2_{tag}_{pid}_{seq}"));
    fs::create_dir_all(&dir).expect("debe crear directorio temporal de prueba");
    dir
}

/// Construye un archivo ZIP mínimo válido (método Store = 0) con nombres de entrada arbitrarios
/// para pruebas negativas de Zip Slip sin requerir crates externos en `texsync-ffi`.
fn build_raw_stored_zip(entries: &[(&str, &[u8])]) -> Vec<u8> {
    let mut out = Vec::new();
    let mut central_dir = Vec::new();

    for (name, data) in entries {
        let name_bytes = name.as_bytes();
        let local_offset = out.len() as u32;
        let size = data.len() as u32;

        // Local File Header
        out.extend_from_slice(&0x0403_4b50u32.to_le_bytes());
        out.extend_from_slice(&20u16.to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes()); // Store
        out.extend_from_slice(&0u16.to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes());
        out.extend_from_slice(&0u32.to_le_bytes());
        out.extend_from_slice(&size.to_le_bytes());
        out.extend_from_slice(&size.to_le_bytes());
        out.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes());
        out.extend_from_slice(name_bytes);
        out.extend_from_slice(data);

        // Central Directory Header
        central_dir.extend_from_slice(&0x0201_4b50u32.to_le_bytes());
        central_dir.extend_from_slice(&20u16.to_le_bytes());
        central_dir.extend_from_slice(&20u16.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u32.to_le_bytes());
        central_dir.extend_from_slice(&size.to_le_bytes());
        central_dir.extend_from_slice(&size.to_le_bytes());
        central_dir.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u16.to_le_bytes());
        central_dir.extend_from_slice(&0u32.to_le_bytes());
        central_dir.extend_from_slice(&local_offset.to_le_bytes());
        central_dir.extend_from_slice(name_bytes);
    }

    let cd_offset = out.len() as u32;
    let cd_size = central_dir.len() as u32;
    out.extend_from_slice(&central_dir);

    let count = entries.len() as u16;
    out.extend_from_slice(&0x0605_4b50u32.to_le_bytes());
    out.extend_from_slice(&0u16.to_le_bytes());
    out.extend_from_slice(&0u16.to_le_bytes());
    out.extend_from_slice(&count.to_le_bytes());
    out.extend_from_slice(&count.to_le_bytes());
    out.extend_from_slice(&cd_size.to_le_bytes());
    out.extend_from_slice(&cd_offset.to_le_bytes());
    out.extend_from_slice(&0u16.to_le_bytes());
    out
}

/// Verifica que un `RectF` tiene todas sus coordenadas finitas (`is_finite`).
fn assert_rect_finite(rect: RectF, context: &str) {
    assert!(
        rect.x.is_finite()
            && rect.y.is_finite()
            && rect.width.is_finite()
            && rect.height.is_finite(),
        "coordenadas no finitas en {context}: {rect:?}"
    );
}

// ============================================================================
// BLOQUE A — CICLO COMPLETO E2E SOBRE SessionManager
// ============================================================================

#[test]
fn e2e_session_lifecycle_open_edit_undo_redo_display_list_pdf_docx_atomic_save() {
    let manager = SessionManager::new();
    let work_dir = unique_temp_dir("e2e_lifecycle");

    // 1. open_latex
    let opened = manager
        .open_latex(SAMPLE_ACADEMIC_TEX, TargetFormat::WordA4)
        .expect("open_latex debe abrir y maquetar el documento académico");
    let session_id = opened.session_id.clone();
    assert!(opened.node_count > 0, "el documento debe contener nodos IR");

    // 2. render_display_list inicial para obtener un node_id real y validar geometría finita
    let initial_dl = manager
        .render_display_list(&session_id)
        .expect("render_display_list inicial debe devolver páginas");
    assert!(!initial_dl.pages.is_empty(), "DisplayList debe tener al menos una página");

    let first_page = &initial_dl.pages[0];
    assert!(
        first_page.geometry.width_pt.is_finite() && first_page.geometry.height_pt.is_finite(),
        "las dimensiones de página deben ser finitas"
    );
    assert!(
        !first_page.commands.is_empty(),
        "la primera página debe contener comandos de dibujo"
    );

    let editable_node_id = first_page
        .commands
        .iter()
        .find_map(|cmd| match cmd {
            DrawCommand::GlyphRun { node_id, .. } => Some(node_id.0),
            _ => None,
        })
        .unwrap_or_else(|| first_page.commands[0].node_id().0);

    // 3. apply_text_edit
    let after_edit = manager
        .apply_text_edit(
            &session_id,
            TextEditRequest {
                node_id: editable_node_id,
                byte_start: 0,
                byte_end: 0,
                replacement: "Nota PID: ".to_owned(),
            },
        )
        .expect("apply_text_edit debe aplicar edición atómica sobre el nodo IR");
    assert!(
        after_edit.revision > opened.revision,
        "la revisión debe avanzar tras apply_text_edit"
    );
    assert!(after_edit.can_undo, "debe habilitarse can_undo tras editar");

    // 4. undo / redo
    let after_undo = manager
        .undo(&session_id)
        .expect("undo debe revertir la edición incremental");
    assert!(after_undo.can_redo, "debe habilitarse can_redo tras undo");

    let after_redo = manager
        .redo(&session_id)
        .expect("redo debe reaplicar la edición revertida");
    assert!(after_redo.can_undo, "can_undo debe volver a true tras redo");

    // 5. render_display_list + hit_test + verificación is_finite en todos los comandos
    let dl = manager
        .render_display_list(&session_id)
        .expect("render_display_list tras redo debe triunfar");
    for page in &dl.pages {
        assert!(page.geometry.width_pt.is_finite() && page.geometry.height_pt.is_finite());
        for cmd in &page.commands {
            assert_rect_finite(cmd.bounds(), "DisplayList::DrawCommand");
        }
    }

    let probe_cmd = &dl.pages[0].commands[0];
    let bounds = probe_cmd.bounds();
    let hit = manager
        .hit_test(
            &session_id,
            0,
            bounds.x + bounds.width * 0.5,
            bounds.y + bounds.height * 0.5,
        )
        .expect("hit_test debe ejecutarse sin error");
    assert!(
        hit.is_some(),
        "hit_test sobre el centro de un comando existente debe encontrar un nodo"
    );

    // 6. export_pdf con verificación %PDF-1.7, %%EOF y ausencia de coordenadas no finitas
    let pdf_artifact = manager
        .export_pdf(&session_id, &PdfBackendRequest::OfficeDisplayListVector)
        .expect("export_pdf debe emitir un stream %PDF-1.7 válido");
    assert!(
        pdf_artifact.bytes.starts_with(b"%PDF-1.7"),
        "el PDF exportado debe comenzar con %PDF-1.7"
    );
    let pdf_text = String::from_utf8_lossy(&pdf_artifact.bytes);
    assert!(pdf_text.contains("%%EOF"), "el PDF debe cerrar con %%EOF");
    assert!(
        !pdf_text.contains("NaN") && !pdf_text.contains("inf "),
        "el stream PDF no debe contener coordenadas no finitas (NaN/inf)"
    );

    // 7. export_docx / import_docx round-trip
    let docx_artifact = manager
        .export_docx(&session_id)
        .expect("export_docx debe producir un paquete OOXML .docx válido");
    assert!(
        docx_artifact.bytes.starts_with(b"PK"),
        "el archivo .docx debe ser un archivo ZIP válido"
    );
    let imported_docx = manager
        .import_docx(&docx_artifact.bytes, Some("docs/roundtrip_pid.docx"))
        .expect("import_docx debe reabrir el .docx generado con ruta relativa segura");
    assert!(
        imported_docx.node_count > 0,
        "el documento reimportado desde .docx debe conservar nodos"
    );
    manager
        .close_session(&imported_docx.session_id)
        .expect("close_session de la sesión reimportada");

    // 8. save_document_atomic con éxito y luego detección de conflicto de revisión
    let target_file = work_dir.join("tesis_control_pid.tex");
    let target_str = target_file
        .to_str()
        .expect("ruta temporal UTF-8 válida")
        .to_owned();

    let saved = manager
        .save_document_atomic(&session_id, &target_str, Some(after_redo.revision), None)
        .expect("save_document_atomic debe escribir atómicamente con la revisión esperada");
    assert!(target_file.exists(), "el archivo guardado atómicamente debe existir");
    assert!(saved.bytes_written > 0);
    let saved_bytes = fs::read(&target_file).expect("debe leerse el archivo guardado");
    assert_eq!(saved_bytes.len(), saved.bytes_written);

    // Conflicto de revisión explícito (revisión obsoleta != revisión actual de la sesión)
    let stale_revision = after_redo.revision.saturating_add(99);
    let conflict_err = manager
        .save_document_atomic(
            &session_id,
            &target_str,
            Some(stale_revision),
            Some(&saved.content_hash),
        )
        .expect_err("save_document_atomic debe rechazar una revisión obsoleta con RevisionConflict");
    assert!(
        matches!(conflict_err, FfiError::RevisionConflict { .. }),
        "se esperaba FfiError::RevisionConflict, recibido: {conflict_err:?}"
    );
    assert_eq!(
        fs::read(&target_file).expect("el archivo en disco no debe corromperse"),
        saved_bytes,
        "un conflicto de revisión nunca debe sobrescribir silenciosamente el archivo en disco"
    );

    // Conflicto por modificación externa en disco (hash esperado no coincide con disco)
    let hash_conflict_err = manager
        .save_document_atomic(
            &session_id,
            &target_str,
            Some(after_redo.revision),
            Some("0000000000000000"),
        )
        .expect_err("save_document_atomic debe rechazar hash desactualizado en disco");
    assert!(
        matches!(hash_conflict_err, FfiError::RevisionConflict { .. }),
        "se esperaba FfiError::RevisionConflict por hash en disco, recibido: {hash_conflict_err:?}"
    );

    manager
        .close_session(&session_id)
        .expect("close_session debe liberar la sesión principal");
    let _ = fs::remove_dir_all(&work_dir);
}

#[test]
fn e2e_pptx_export_and_import_roundtrip_beamer() {
    let manager = SessionManager::new();
    let summary = manager
        .open_latex(SAMPLE_BEAMER_TEX, TargetFormat::PowerPoint16x9Wide)
        .expect("open_latex debe abrir presentación Beamer 16:9");

    let pptx = manager
        .export_pptx(&summary.session_id)
        .expect("export_pptx debe generar un paquete .pptx válido");
    assert!(pptx.bytes.starts_with(b"PK"));

    let reimported = manager
        .import_pptx(&pptx.bytes, Some("slides/beamer_roundtrip.pptx"))
        .expect("import_pptx debe reimportar el .pptx con ruta relativa segura");
    assert!(reimported.node_count > 0);

    manager.close_session(&reimported.session_id).expect("close reimported");
    manager.close_session(&summary.session_id).expect("close primary");
}

#[test]
fn e2e_pdf_export_validates_finite_coordinates() {
    let valid_dl = DisplayList {
        document_title: "Documento Finito".to_owned(),
        revision: 1,
        pages: vec![DisplayPage {
            page_index: 0,
            geometry: PageGeometry::word_a4(),
            commands: vec![DrawCommand::Rect {
                node_id: texsync_layout::NodeId(1),
                rect: RectF::new(72.0, 72.0, 200.0, 24.0),
                fill: None,
                stroke: None,
                stroke_width_pt: 1.0,
                corner_radius_pt: 0.0,
            }],
        }],
    };
    let bytes = emit_pdf_1_7(&valid_dl, &PdfExportOptions::default())
        .expect("emit_pdf_1_7 debe emitir un PDF válido para geometría finita");
    let text = String::from_utf8_lossy(&bytes);
    assert!(bytes.starts_with(b"%PDF-1.7"));
    assert!(!text.contains("NaN") && !text.contains("inf "));
}

// ============================================================================
// BLOQUE B — BATERÍA DE PRUEBAS NEGATIVAS DE SEGURIDAD
// ============================================================================

#[test]
fn sec_rejects_zip_slip_path_traversal_in_ooxml_package() {
    let payloads = [
        ("../../evil.xml", b"<evil/>".as_slice()),
        (r"..\..\windows\system32\evil.dll", b"MZ".as_slice()),
        ("/etc/passwd", b"root:x:0:0:".as_slice()),
    ];

    for (malicious_path, content) in payloads {
        assert!(
            matches!(validate_zip_entry_path(malicious_path), Err(CoreError::ZipSlip { .. })),
            "validate_zip_entry_path debe rechazar '{malicious_path}'"
        );

        let zip_bytes = build_raw_stored_zip(&[(malicious_path, content)]);
        let err = OoxmlPackage::from_zip_bytes(&zip_bytes).expect_err(&format!(
            "OoxmlPackage::from_zip_bytes debe rechazar Zip Slip '{malicious_path}'"
        ));
        assert!(
            matches!(err, OoxmlError::InvalidZip(_)),
            "error inesperado para Zip Slip '{malicious_path}': {err:?}"
        );
    }
}

#[test]
fn sec_rejects_zip_bomb_exceeding_compression_ratio_100_to_1() {
    let limits = ResourceLimits::default();
    let compressed = 2_048u64;
    let uncompressed = compressed * (MAX_ZIP_COMPRESSION_RATIO + 50);

    let err = validate_zip_budget(1, compressed, uncompressed, &limits)
        .expect_err("validate_zip_budget debe rechazar ZIP bombs con ratio > 100:1");
    assert!(matches!(err, CoreError::ZipBomb { .. }));

    let mut tracker = ZipBudgetTracker::new(limits);
    assert!(tracker.record_entry(100, 1_000).is_ok());
    assert!(matches!(
        tracker.record_entry(u64::MAX, 16),
        Err(CoreError::ZipBomb { .. })
    ));
}

#[test]
fn sec_strict_split_between_validate_safe_rel_path_and_validate_user_selected_path() {
    // 1. validate_safe_rel_path rechaza traversal, absolutas POSIX y prefijos Windows
    let rejected_rel = [
        "",
        "../../secrets/id_rsa",
        "../outside/diagram.png",
        "/etc/shadow",
        r"C:\Windows\System32\drivers\etc\hosts",
        r"C:\Users\Usuario\Tesis\doc.tex",
        r"\\server\share\evil.tex",
        "figures/..\\..\\escape.png",
        "bad\0null.tex",
    ];
    for raw in rejected_rel {
        assert!(
            matches!(validate_safe_rel_path(raw), Err(CoreError::PathTraversal { .. })),
            "validate_safe_rel_path debe rechazar '{raw}'"
        );
    }
    assert_eq!(
        validate_safe_rel_path("figures/pid_response.png"),
        Ok("figures/pid_response.png".to_owned())
    );

    // 2. validate_user_selected_path permite rutas absolutas explícitas del usuario
    //    (incluyendo espacios y Unicode) y rechaza NUL/control/inexistentes en OpenExisting
    let dir = unique_temp_dir("user_paths");
    let unicode_dir = dir.join("Tesis Mecatrónica");
    fs::create_dir_all(&unicode_dir).expect("crear carpeta Unicode");
    let existing_file = unicode_dir.join("capítulo_1.tex");
    fs::write(&existing_file, b"\\section{Inicio}\n").expect("escribir archivo de prueba");

    let existing_str = existing_file.to_str().expect("ruta UTF-8 válida");
    let open_ok = validate_user_selected_path(existing_str, UserPathOp::OpenExisting);
    assert!(
        open_ok.is_ok(),
        "validate_user_selected_path(OpenExisting) debe aceptar archivo real Unicode: {open_ok:?}"
    );

    let new_file = unicode_dir.join("salida_nueva.tex");
    let new_str = new_file.to_str().expect("ruta UTF-8 válida");
    let create_ok = validate_user_selected_path(new_str, UserPathOp::CreateOrOverwrite);
    assert!(
        create_ok.is_ok(),
        "validate_user_selected_path(CreateOrOverwrite) debe aceptar destino nuevo en padre válido: {create_ok:?}"
    );

    let missing_open = validate_user_selected_path(new_str, UserPathOp::OpenExisting);
    assert!(
        missing_open.is_err(),
        "validate_user_selected_path(OpenExisting) debe rechazar archivo inexistente"
    );

    assert!(
        validate_user_selected_path("bad\0path.tex", UserPathOp::CreateOrOverwrite).is_err(),
        "validate_user_selected_path debe rechazar bytes NUL"
    );
    assert!(
        validate_user_selected_path("relative/only.tex", UserPathOp::CreateOrOverwrite).is_err(),
        "validate_user_selected_path debe rechazar rutas relativas sin raíz absoluta"
    );

    let _ = fs::remove_dir_all(&dir);
}

#[test]
fn sec_rejects_excessive_recursion_depth_in_math_parser() {
    let depth = MAX_MATH_DEPTH + 128;
    let mut hostile_math = String::with_capacity(depth * 2 + 1);
    for _ in 0..depth {
        hostile_math.push('{');
    }
    hostile_math.push('x');
    for _ in 0..depth {
        hostile_math.push('}');
    }

    // Debe retornar de forma controlada sin desbordar la pila ni entrar en pánico
    let _result = latex_to_ast(&hostile_math);
}

#[test]
fn sec_neutralizes_latex_injection_and_blocks_shell_escape_flags() {
    let payload = r"Texto \write18{calc.exe} y \input{/etc/passwd}";
    let escaped = escape_latex_text(payload);
    assert!(
        !escaped.contains(r"\write18{"),
        "escape_latex_text debe neutralizar \\write18{{: {escaped}"
    );
    assert!(
        !escaped.contains(r"\input{"),
        "escape_latex_text debe neutralizar \\input{{: {escaped}"
    );

    assert!(sanitize_cite_key(r"foo}\write18{calc}{bar").is_err());

    let policy = LatexProcessPolicy::new(30, CancelToken::new(), &ResourceLimits::default())
        .expect("política LaTeX válida");
    assert!(policy.mandatory_args().contains(&"-no-shell-escape"));
    assert!(LatexProcessPolicy::validate_extra_args(&["--shell-escape"]).is_err());
    assert!(LatexProcessPolicy::validate_extra_args(&["-enable-write18"]).is_err());
}

#[test]
fn sec_office_com_app_is_closed_enum_and_fails_safely() {
    let apps = [OfficeComApp::Word, OfficeComApp::PowerPoint];
    for app in apps {
        assert!(!app.prog_id().is_empty());
    }

    let empty_dl = DisplayList::default();
    let backend = PdfExportBackend::WindowsOfficeComExact {
        prog_id: OfficeComApp::Word.prog_id().to_owned(),
        preserve_bookmarks: true,
    };
    let err = export_pdf(&empty_dl, &backend, &PdfExportOptions::default())
        .expect_err("DisplayList vacío o entorno sin Office COM debe fallar limpiamente");
    assert!(matches!(
        err,
        PdfExportError::EmptyDocument | PdfExportError::BackendUnavailable { .. }
    ));
}

#[test]
fn sec_atomic_write_checked_detects_conflict_and_supports_bak_recovery() {
    let dir = unique_temp_dir("atomic_checked");
    let target = dir.join("tesis.tex");
    let target_str = target.to_str().expect("ruta UTF-8 válida");
    let authorized = validate_user_selected_path(target_str, UserPathOp::CreateOrOverwrite)
        .expect("debe autorizar ruta temporal válida");

    let v1 = b"\\section{Version 1 estable}\n";
    let v2 = b"\\section{Version 2 actualizada}\n";

    // Escritura inicial (archivo no existe aún)
    let initial_pre = SavePrecondition {
        expected_revision: 0,
        expected_hash: None,
    };
    let first = atomic_write_checked(&authorized, v1, Some(&initial_pre))
        .expect("escritura atómica inicial debe triunfar");
    assert_eq!(fs::read(&target).expect("lectura v1"), v1);

    // Conflicto cuando el hash esperado no coincide con el contenido actual en disco
    let stale_pre = SavePrecondition {
        expected_revision: first.revision,
        expected_hash: Some("0000000000000000".to_owned()),
    };
    let conflict = atomic_write_checked(&authorized, v2, Some(&stale_pre))
        .expect_err("atomic_write_checked debe rechazar hash desactualizado con RevisionConflict");
    assert!(
        matches!(conflict, CoreError::RevisionConflict { .. }),
        "se esperaba CoreError::RevisionConflict, recibido: {conflict:?}"
    );
    assert_eq!(
        fs::read(&target).expect("v1 intacto tras conflicto"),
        v1
    );

    // Escritura válida usando el hash real devuelto por la escritura anterior
    let valid_pre = SavePrecondition {
        expected_revision: first.revision,
        expected_hash: Some(first.content_hash.clone()),
    };
    let _second = atomic_write_checked(&authorized, v2, Some(&valid_pre))
        .expect("escritura atómica v2 con hash correcto debe triunfar");
    assert_eq!(fs::read(&target).expect("lectura v2"), v2);

    // No deben quedar temporales .tmp huérfanos
    let tmp_leftovers: Vec<_> = fs::read_dir(&dir)
        .expect("read_dir")
        .filter_map(Result::ok)
        .filter(|e| e.file_name().to_string_lossy().contains(".tmp"))
        .collect();
    assert!(
        tmp_leftovers.is_empty(),
        "no deben quedar archivos temporales .tmp residuales"
    );

    // Simular pérdida del archivo principal y restaurar desde .bak
    fs::remove_file(&target).expect("simular pérdida del archivo principal");
    let recovered =
        recover_from_backup(&target).expect("recover_from_backup debe restaurar desde .bak");
    assert!(recovered);
    assert_eq!(fs::read(&target).expect("lectura recuperada"), v1);

    let _ = fs::remove_dir_all(&dir);
}

// ============================================================================
// BLOQUE C — VALIDACIÓN DE SessionManager
// ============================================================================

#[test]
fn session_manager_close_session_releases_resources_and_rejects_stale_id() {
    let manager = SessionManager::new();
    let summary = manager
        .open_latex(SAMPLE_ACADEMIC_TEX, TargetFormat::WordA4)
        .expect("open_latex debe abrir sesión");
    let id = summary.session_id;

    assert!(manager.render_display_list(&id).is_ok());
    manager
        .close_session(&id)
        .expect("close_session debe eliminar la sesión activa");

    let err = manager
        .render_display_list(&id)
        .expect_err("una sesión cerrada no debe seguir accesible");
    assert!(
        matches!(err, FfiError::SessionNotFound(_)),
        "se esperaba FfiError::SessionNotFound, recibido: {err:?}"
    );
}

#[test]
fn session_manager_enforces_max_sessions_limit_and_recovers_after_close() {
    let manager = SessionManager::new();
    let mut ids = Vec::with_capacity(MAX_SESSIONS);

    for _ in 0..MAX_SESSIONS {
        let s = manager
            .open_latex(r"\section{Capacidad}", TargetFormat::WordA4)
            .expect("debe permitir abrir hasta MAX_SESSIONS sesiones");
        ids.push(s.session_id);
    }

    let overflow = manager
        .open_latex(r"\section{Excedente}", TargetFormat::WordA4)
        .expect_err("debe rechazar la sesión MAX_SESSIONS + 1");
    assert!(
        matches!(overflow, FfiError::SessionLimitExceeded { .. }),
        "se esperaba FfiError::SessionLimitExceeded, recibido: {overflow:?}"
    );

    let freed = ids.pop().expect("al menos una sesión abierta");
    manager
        .close_session(&freed)
        .expect("close_session debe liberar cupo");

    let replacement = manager
        .open_latex(r"\section{Reemplazo}", TargetFormat::WordA4)
        .expect("debe permitir abrir nueva sesión tras close_session");
    ids.push(replacement.session_id);

    for id in ids {
        let _ = manager.close_session(&id);
    }
}

#[test]
fn session_manager_latency_stats_are_real_and_non_simulated() {
    let manager = SessionManager::new();

    let initial = manager.get_latency_stats(None);
    assert_eq!(
        initial.total_operations, 0,
        "LatencyStats no debe reportar operaciones simuladas antes de ejecutar llamadas reales"
    );

    let summary = manager
        .open_latex(SAMPLE_ACADEMIC_TEX, TargetFormat::WordA4)
        .expect("open_latex");
    let _ = manager
        .render_display_list(&summary.session_id)
        .expect("render_display_list");

    let measured_a = manager.get_latency_stats(Some(&summary.session_id));
    let measured_b = manager.get_latency_stats(Some(&summary.session_id));

    assert!(
        measured_a.total_operations >= 2,
        "debe registrar operaciones reales tras open_latex y render_display_list"
    );
    assert!(
        measured_a.last_render_ms.is_finite() && measured_a.last_render_ms >= 0.0,
        "la latencia medida debe ser un valor real finito no negativo"
    );
    assert_eq!(
        measured_a, measured_b,
        "get_latency_stats debe ser determinista entre lecturas sin nuevas operaciones"
    );

    let _ = manager.close_session(&summary.session_id);
}
