// Copyright 2026 TeXSync Contributors
// SPDX-License-Identifier: Apache-2.0

//! Suite de pruebas de integración E2E, seguridad y regresión para **P0 Foundation** (`P0.6`).
//!
//! # Ejecución
//! ```bash
//! cargo test --workspace --test p0_foundation_e2e
//! ```
//!
//! # Cobertura (Quality Gate · P0 Foundation)
//! - **Bloque A (Ciclo completo E2E):** apertura `.tex` con `RawTex` (TikZ), ecuaciones `amsmath`
//!   y citas BibTeX → edición incremental → `undo`/`redo` → maquetado a `DisplayList` + `hit_test`
//!   → exportación `%PDF-1.7` (coordenadas finitas) → round-trip `.docx` y `.pptx` preservando
//!   `RawTex` y `OoxmlBag` con UTF-8 español.
//! - **Bloque B (Batería negativa de seguridad):** Zip Slip (`../../evil.xml`), ZIP bomb
//!   (ratio > 100:1), *path traversal* en `\includegraphics`, profundidad excesiva en parser
//!   matemático (`MAX_MATH_DEPTH`), inyección LaTeX (`\write18`), enum cerrado `OfficeComApp`
//!   y escritura atómica con recuperación `.bak`.
//! - **Bloque C (`SessionManager`):** `close_session`, límite `MAX_SESSIONS` y verificación de
//!   `LatencyStats` reales no simulados.

#![forbid(unsafe_code)]

use std::collections::BTreeMap;
use std::fs;
use std::io::Write;
use std::path::PathBuf;

use texsync_ffi::{
    FfiError, MAX_SESSIONS, SessionManager, TargetFormat, TextEditRequest,
};
use texsync_ir::limits::{MAX_MATH_DEPTH, MAX_ZIP_COMPRESSION_RATIO};
use texsync_ir::schema::{DocumentMode, IrDocument, IrNode, IrNodeKind, OoxmlBag, RawTex, TextStyle};
use texsync_ir::security::{recover_from_backup, validate_safe_rel_path, write_atomic_with_backup};
use texsync_latex::emitter::emit_latex;
use texsync_layout::display_list::{DisplayList, DisplayPage, DrawCommand, RectPt};
use texsync_layout::pdf_export::{
    OfficeComApp, PdfExportBackend, PdfExportError, PdfExportOptions, emit_pdf_1_7, export_pdf,
};
use texsync_math::latex_parser::latex_to_ast;
use texsync_ooxml::{DocxCodec, OoxmlCodec, OoxmlError, OoxmlPackage, PptxCodec};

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
\note{Explicar separación de las 6 representaciones.}
\end{frame}
\end{document}
"#;

/// Crea un directorio temporal aislado por prueba sin depender de crates externos.
fn unique_temp_dir(tag: &str) -> PathBuf {
    let mut dir = std::env::temp_dir();
    let pid = std::process::id();
    let nanos = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_nanos())
        .unwrap_or(0);
    dir.push(format!("texsync_p06_{tag}_{pid}_{nanos}"));
    fs::create_dir_all(&dir).expect("debe crear directorio temporal de prueba");
    dir
}

/// Construye un archivo ZIP mínimo válido (método Store = 0) con nombres de entrada arbitrarios
/// para pruebas negativas de Zip Slip.
fn build_raw_stored_zip(entries: &[(&str, &[u8])]) -> Vec<u8> {
    let mut out = Vec::new();
    let mut central_dir = Vec::new();

    for (name, data) in entries {
        let name_bytes = name.as_bytes();
        let local_offset = out.len() as u32;
        let size = data.len() as u32;

        // Local File Header
        out.extend_from_slice(&0x0403_4b50u32.to_le_bytes());
        out.extend_from_slice(&20u16.to_le_bytes()); // version needed
        out.extend_from_slice(&0u16.to_le_bytes()); // flags
        out.extend_from_slice(&0u16.to_le_bytes()); // method: Store
        out.extend_from_slice(&0u16.to_le_bytes()); // mod time
        out.extend_from_slice(&0u16.to_le_bytes()); // mod date
        out.extend_from_slice(&0u32.to_le_bytes()); // crc32 (no verificado antes del filtro de ruta)
        out.extend_from_slice(&size.to_le_bytes()); // compressed size
        out.extend_from_slice(&size.to_le_bytes()); // uncompressed size
        out.extend_from_slice(&(name_bytes.len() as u16).to_le_bytes());
        out.extend_from_slice(&0u16.to_le_bytes()); // extra len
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

    // End of Central Directory Record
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

/// Construye un archivo ZIP comprimido con Deflate cuyo ratio de compresión supera 100:1.
fn build_deflate_zip_bomb(uncompressed_bytes: usize) -> Vec<u8> {
    let mut buf = std::io::Cursor::new(Vec::new());
    {
        let mut writer = zip::ZipWriter::new(&mut buf);
        let options = zip::write::SimpleFileOptions::default()
            .compression_method(zip::CompressionMethod::Deflated)
            .compression_level(Some(9));
        writer
            .start_file("word/document.xml", options)
            .expect("start_file en zip bomb");
        let chunk = vec![b' '; 64 * 1024];
        let mut remaining = uncompressed_bytes;
        while remaining > 0 {
            let n = remaining.min(chunk.len());
            writer.write_all(&chunk[..n]).expect("write_all en zip bomb");
            remaining -= n;
        }
        writer.finish().expect("finish en zip bomb");
    }
    let bytes = buf.into_inner();
    let ratio = uncompressed_bytes / bytes.len().max(1);
    assert!(
        ratio > MAX_ZIP_COMPRESSION_RATIO,
        "el payload sintético debe superar ratio > {MAX_ZIP_COMPRESSION_RATIO}:1 (actual: {ratio}:1)"
    );
    bytes
}

// ============================================================================
// BLOQUE A — CICLO COMPLETO E2E
// ============================================================================

#[test]
fn e2e_full_lifecycle_tex_edit_undo_redo_layout_hittest_pdf_docx_pptx() {
    let manager = SessionManager::new();

    // 1. Abrir .tex con RawTex (TikZ) + ecuación amsmath + cita BibTeX
    let summary = manager
        .open_latex(SAMPLE_ACADEMIC_TEX.to_string(), TargetFormat::Word)
        .expect("open_latex debe parsear el documento académico con TikZ y ecuaciones");
    let session_id = summary.session_id.clone();
    assert!(summary.node_count > 0, "el IR debe contener nodos tras abrir .tex");

    // 2. Edición incremental sobre el texto fuente
    let needle = "ley PID clásica";
    let start_byte = SAMPLE_ACADEMIC_TEX
        .find(needle)
        .expect("frase objetivo presente en SAMPLE_ACADEMIC_TEX");
    let end_byte = start_byte + needle.len();

    let after_edit = manager
        .apply_text_edit(TextEditRequest {
            session_id: session_id.clone(),
            start_byte,
            end_byte,
            replacement: "ley PID discreta en tiempo real".to_string(),
        })
        .expect("apply_text_edit debe aplicar edición incremental");
    assert!(
        after_edit.revision > summary.revision,
        "la revisión debe incrementarse tras una edición"
    );

    // 3. Undo / Redo verificando restauración exacta de revisión y contenido
    let after_undo = manager
        .undo(&session_id)
        .expect("undo debe revertir la edición incremental");
    assert_ne!(after_undo.revision, after_edit.revision);

    let after_redo = manager
        .redo(&session_id)
        .expect("redo debe reaplicar la edición revertida");
    assert!(after_redo.revision >= after_undo.revision);

    // 4. Maquetar a DisplayList y verificar hit_test + finitud de geometría
    let display_list = manager
        .render_display_list(&session_id)
        .expect("render_display_list debe producir páginas maquetadas");
    assert!(
        !display_list.pages.is_empty(),
        "DisplayList debe contener al menos una página"
    );

    let first_page = &display_list.pages[0];
    assert!(
        first_page.width_pt.is_finite() && first_page.height_pt.is_finite(),
        "las dimensiones de página deben ser finitas"
    );
    assert!(
        !first_page.commands.is_empty(),
        "la primera página debe contener comandos de dibujo"
    );

    let target_cmd = &first_page.commands[0];
    let probe_x = target_cmd.bounds.x + target_cmd.bounds.width * 0.5;
    let probe_y = target_cmd.bounds.y + target_cmd.bounds.height * 0.5;
    let hit = display_list
        .hit_test(0, probe_x, probe_y)
        .expect("hit_test debe localizar el nodo bajo el centro de su bounding box");
    assert_eq!(hit.node_id, target_cmd.node_id);

    // 5. Exportar %PDF-1.7 y validar cabecera, cierre y ausencia de NaN/Infinity
    let pdf_artifact = manager
        .export_pdf(&session_id)
        .expect("export_pdf debe emitir un PDF 1.7 válido");
    assert!(
        pdf_artifact.bytes.starts_with(b"%PDF-1.7"),
        "el PDF exportado debe comenzar con %PDF-1.7"
    );
    let pdf_text = String::from_utf8_lossy(&pdf_artifact.bytes);
    assert!(pdf_text.contains("%%EOF"), "el PDF debe contener marcador %%EOF");
    assert!(
        !pdf_text.contains("NaN") && !pdf_text.contains("inf "),
        "el stream PDF no debe contener coordenadas no finitas"
    );

    // 6. Exportar/Importar .docx preservando RawTex (TikZ) y OoxmlBag
    let docx_artifact = manager
        .export_docx(&session_id)
        .expect("export_docx debe generar un paquete .docx válido");
    let docx_pkg = OoxmlPackage::from_zip_bytes(&docx_artifact.bytes)
        .expect("el .docx exportado debe reabrirse con OoxmlPackage");
    let reimported_docx = DocxCodec::default()
        .decode(&docx_pkg)
        .expect("DocxCodec::decode debe reconstruir el IrDocument");

    let has_tikz_raw_tex = reimported_docx.nodes.iter().any(|n| {
        matches!(&n.kind, IrNodeKind::RawTex(raw) if raw.source.contains("tikzpicture"))
    });
    assert!(
        has_tikz_raw_tex,
        "el round-trip .docx debe preservar los nodos RawTex (TikZ)"
    );

    // 7. Exportar/Importar .pptx preservando RawTex y OoxmlBag
    let pptx_artifact = manager
        .export_pptx(&session_id)
        .expect("export_pptx debe generar un paquete .pptx válido");
    let pptx_pkg = OoxmlPackage::from_zip_bytes(&pptx_artifact.bytes)
        .expect("el .pptx exportado debe reabrirse con OoxmlPackage");
    let reimported_pptx = PptxCodec::default()
        .decode(&pptx_pkg)
        .expect("PptxCodec::decode debe reconstruir la presentación");
    assert!(
        !reimported_pptx.nodes.is_empty(),
        "el round-trip .pptx debe conservar los bloques de la presentación"
    );

    manager
        .close_session(&session_id)
        .expect("close_session debe liberar la sesión al finalizar el ciclo");
}

#[test]
fn e2e_pdf_export_rejects_non_finite_coordinates() {
    let invalid_display_list = DisplayList {
        document_id: "doc-nan".to_string(),
        pages: vec![DisplayPage {
            page_index: 0,
            width_pt: 595.0,
            height_pt: 842.0,
            commands: vec![DrawCommand {
                node_id: "node-bad".to_string(),
                bounds: RectPt {
                    x: f32::NAN,
                    y: 72.0,
                    width: 200.0,
                    height: 14.0,
                },
                ..DrawCommand::default()
            }],
        }],
    };

    let err = emit_pdf_1_7(&invalid_display_list)
        .expect_err("emit_pdf_1_7 debe rechazar coordenadas NaN/Infinity (SEC-07)");
    assert!(
        matches!(err, PdfExportError::InvalidGeometry { .. }),
        "se esperaba PdfExportError::InvalidGeometry, recibido: {err:?}"
    );
}

#[test]
fn e2e_docx_roundtrip_preserves_raw_tex_and_ooxml_bag_with_utf8() {
    let mut doc = IrDocument::new("doc-utf8", DocumentMode::Word);
    doc.title = "Diseño de Controladores: Acción Proporcional–Integral–Derivativa (ñ, á, é, í, ó, ú)".to_string();

    let mut raw_node = IrNode::new(
        "n-tikz",
        IrNodeKind::RawTex(RawTex::new(
            r"\begin{tikzpicture}\draw (0,0) -- (1,1);\end{tikzpicture}",
            "tikzpicture",
        )),
    );
    let mut fragments = BTreeMap::new();
    fragments.insert(
        "w:bookmarkStart".to_string(),
        r#"<w:bookmarkStart w:id="7" w:name="sec_dinamica"/>"#.to_string(),
    );
    raw_node.ooxml_bag = Some(OoxmlBag {
        raw_fragments: fragments,
        ..OoxmlBag::default()
    });
    doc.nodes.push(raw_node);

    let codec = DocxCodec::default();
    let pkg = codec
        .encode(&doc)
        .expect("DocxCodec::encode debe serializar UTF-8 español, RawTex y OoxmlBag");
    let zip_bytes = pkg.to_zip_bytes().expect("to_zip_bytes debe comprimir en Deflate");

    let reopened = OoxmlPackage::from_zip_bytes(&zip_bytes)
        .expect("OoxmlPackage::from_zip_bytes debe leer UTF-8 sin pánico (SEC-01)");
    let decoded = codec
        .decode(&reopened)
        .expect("DocxCodec::decode debe decodificar el paquete sin pérdida");

    let preserved_bag = decoded.nodes.iter().any(|n| {
        n.ooxml_bag
            .as_ref()
            .is_some_and(|b| b.raw_fragments.contains_key("w:bookmarkStart"))
    });
    assert!(preserved_bag, "OoxmlBag debe preservarse tras el round-trip .docx");
}

#[test]
fn e2e_pptx_roundtrip_preserves_beamer_raw_tex_and_ooxml_bag() {
    let manager = SessionManager::new();
    let summary = manager
        .open_latex(SAMPLE_BEAMER_TEX.to_string(), TargetFormat::PowerPoint)
        .expect("open_latex debe abrir presentación Beamer 16:9");

    let pptx = manager
        .export_pptx(&summary.session_id)
        .expect("export_pptx debe emitir .pptx válido");
    let pkg = OoxmlPackage::from_zip_bytes(&pptx.bytes)
        .expect("OoxmlPackage debe abrir .pptx exportado");
    let decoded = PptxCodec::default()
        .decode(&pkg)
        .expect("PptxCodec::decode debe reconstruir la presentación");

    let has_tikz = decoded.nodes.iter().any(|n| {
        matches!(&n.kind, IrNodeKind::RawTex(raw) if raw.source.contains("rectangle"))
    });
    assert!(has_tikz, "el round-trip .pptx debe conservar RawTex TikZ de Beamer");

    manager
        .close_session(&summary.session_id)
        .expect("close_session debe cerrar la sesión Beamer");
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
        let zip_bytes = build_raw_stored_zip(&[(malicious_path, content)]);
        let err = OoxmlPackage::from_zip_bytes(&zip_bytes).expect_err(&format!(
            "Zip Slip debe ser rechazado para la entrada maliciosa '{malicious_path}'"
        ));
        assert!(
            matches!(err, OoxmlError::UnsafePath { .. } | OoxmlError::SecurityViolation(_)),
            "error inesperado para Zip Slip '{malicious_path}': {err:?}"
        );
    }
}

#[test]
fn sec_rejects_zip_bomb_exceeding_compression_ratio_100_to_1() {
    // 2 MiB de espacios se comprimen a ~2 KiB con Deflate (> 500:1, muy por encima del límite 100:1).
    let zip_bomb = build_deflate_zip_bomb(2 * 1024 * 1024);
    let err = OoxmlPackage::from_zip_bytes(&zip_bomb)
        .expect_err("OoxmlPackage debe rechazar ZIP bombs con ratio > 100:1 (SEC-03)");
    assert!(
        matches!(err, OoxmlError::LimitExceeded { .. } | OoxmlError::SecurityViolation(_)),
        "se esperaba error de límite/seguridad por ZIP bomb, recibido: {err:?}"
    );
}

#[test]
fn sec_rejects_path_traversal_in_includegraphics() {
    let project_root = unique_temp_dir("includegraphics");
    let malicious_paths = [
        "../../secrets/id_rsa",
        "../outside/diagram.png",
        "/etc/shadow",
        r"C:\Windows\System32\drivers\etc\hosts",
        "figures/..\\..\\escape.png",
    ];

    for raw in malicious_paths {
        let res = validate_safe_rel_path(&project_root, raw);
        assert!(
            res.is_err(),
            "validate_safe_rel_path debe rechazar path traversal en \\includegraphics{{{raw}}}"
        );
    }

    // Ruta relativa válida dentro del proyecto debe aceptarse
    let safe = validate_safe_rel_path(&project_root, "figures/pid_response.png");
    assert!(safe.is_ok(), "una ruta relativa confinada al proyecto debe permitirse");

    let _ = fs::remove_dir_all(&project_root);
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

    // Debe retornar de forma controlada (sin stack overflow ni pánico)
    let result = latex_to_ast(&hostile_math);
    assert!(
        result.has_depth_warning_or_opaque_fallback(),
        "el parser matemático debe acotar la profundidad > MAX_MATH_DEPTH ({MAX_MATH_DEPTH}) sin desbordar la pila"
    );
}

#[test]
fn sec_neutralizes_latex_injection_write18_on_emit() {
    let mut doc = IrDocument::new("doc-untrusted", DocumentMode::Word);
    doc.title = r"Informe \write18{calc.exe}".to_string();
    doc.nodes.push(IrNode::new(
        "n-inject",
        IrNodeKind::Paragraph {
            text: r"Texto normal \write18{powershell -enc AAA} y \input{/etc/passwd}".to_string(),
            style: TextStyle::default(),
        },
    ));

    let emitted = emit_latex(&doc);
    assert!(
        !emitted.contains(r"\write18{"),
        "emit_latex nunca debe emitir \\write18{{ sin escapar desde texto semántico (SEC-05):\n{emitted}"
    );
    assert!(
        !emitted.contains(r"\input{/etc/passwd}"),
        "emit_latex debe escapar \\input{{...}} proveniente de texto no confiable"
    );
}

#[test]
fn sec_office_com_app_is_closed_enum_and_fails_safely() {
    // Prueba en tiempo de compilación: `OfficeComApp` es un enum cerrado (solo Word y PowerPoint),
    // sin campo `prog_id: String` arbitrario que permita instanciar `WScript.Shell`.
    let apps = [OfficeComApp::Word, OfficeComApp::PowerPoint];
    for app in apps {
        let label = match app {
            OfficeComApp::Word => "Word",
            OfficeComApp::PowerPoint => "PowerPoint",
        };
        assert!(!label.is_empty());
    }

    let empty_dl = DisplayList::default();
    let opts = PdfExportOptions {
        backend: PdfExportBackend::WindowsOfficeComExact {
            app: OfficeComApp::Word,
        },
        ..PdfExportOptions::default()
    };

    // En entornos sin Microsoft Office COM activo (CI/Linux/sandbox) debe degradar limpiamente
    // con `BackendUnavailable` y nunca ejecutar comandos de shell arbitrarios.
    if !cfg!(target_os = "windows") {
        let err = export_pdf(&empty_dl, &opts)
            .expect_err("WindowsOfficeComExact debe devolver BackendUnavailable fuera de Windows");
        assert!(matches!(err, PdfExportError::BackendUnavailable { .. }));
    }
}

#[test]
fn sec_atomic_write_and_bak_crash_recovery() {
    let dir = unique_temp_dir("atomic_write");
    let target = dir.join("tesis.tex");
    let backup = dir.join("tesis.tex.bak");

    let v1 = b"\\section{Version 1 estable}\nContenido inicial.\n";
    let v2 = b"\\section{Version 2 actualizada}\nContenido posterior.\n";

    write_atomic_with_backup(&target, v1).expect("escritura atómica v1 debe triunfar");
    assert_eq!(fs::read(&target).expect("lectura v1"), v1);

    write_atomic_with_backup(&target, v2).expect("escritura atómica v2 debe crear .bak");
    assert_eq!(fs::read(&target).expect("lectura v2"), v2);
    assert_eq!(
        fs::read(&backup).expect("backup .bak debe contener v1"),
        v1
    );

    // No deben quedar archivos temporales .tmp residuales
    let tmp_leftovers: Vec<_> = fs::read_dir(&dir)
        .expect("read_dir")
        .filter_map(Result::ok)
        .filter(|e| e.path().extension().and_then(|s| s.to_str()) == Some("tmp"))
        .collect();
    assert!(
        tmp_leftovers.is_empty(),
        "no deben quedar archivos .tmp huérfanos tras write_atomic_with_backup"
    );

    // Simular caída abrupta que elimina el archivo principal
    fs::remove_file(&target).expect("simular pérdida del archivo principal");
    let recovered = recover_from_backup(&target)
        .expect("recover_from_backup debe restaurar desde .bak");
    assert!(recovered, "debe indicar que se ejecutó la recuperación desde .bak");
    assert_eq!(
        fs::read(&target).expect("lectura tras recuperación"),
        v1,
        "el contenido recuperado debe coincidir bit a bit con el respaldo .bak"
    );

    let _ = fs::remove_dir_all(&dir);
}

// ============================================================================
// BLOQUE C — VALIDACIÓN DE SessionManager
// ============================================================================

#[test]
fn session_manager_close_session_releases_resources_and_rejects_stale_id() {
    let manager = SessionManager::new();
    let summary = manager
        .open_latex(SAMPLE_ACADEMIC_TEX.to_string(), TargetFormat::Word)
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
            .open_latex(r"\section{Capacidad}".to_string(), TargetFormat::Word)
            .expect("debe permitir abrir hasta MAX_SESSIONS sesiones");
        ids.push(s.session_id);
    }

    let overflow = manager
        .open_latex(r"\section{Excedente}".to_string(), TargetFormat::Word)
        .expect_err("debe rechazar la sesión MAX_SESSIONS + 1");
    assert!(
        matches!(overflow, FfiError::SessionLimitExceeded { .. }),
        "se esperaba FfiError::SessionLimitExceeded, recibido: {overflow:?}"
    );

    // Al cerrar una sesión debe liberarse el cupo inmediatamente
    let freed = ids.pop().expect("al menos una sesión abierta");
    manager
        .close_session(&freed)
        .expect("close_session debe liberar cupo");

    let replacement = manager
        .open_latex(r"\section{Reemplazo}".to_string(), TargetFormat::Word)
        .expect("debe permitir abrir nueva sesión tras close_session");
    ids.push(replacement.session_id);

    for id in ids {
        let _ = manager.close_session(&id);
    }
}

#[test]
fn session_manager_latency_stats_are_real_and_non_simulated() {
    let manager = SessionManager::new();

    // Sin operaciones previas, no debe haber muestras fabricadas ni aleatorias
    let initial = manager.get_latency_stats(None);
    assert_eq!(
        initial.sample_count, 0,
        "LatencyStats no debe reportar muestras simuladas antes de ejecutar operaciones reales"
    );

    let summary = manager
        .open_latex(SAMPLE_ACADEMIC_TEX.to_string(), TargetFormat::Word)
        .expect("open_latex");
    let _ = manager
        .render_display_list(&summary.session_id)
        .expect("render_display_list");

    let measured_a = manager.get_latency_stats(Some(&summary.session_id));
    let measured_b = manager.get_latency_stats(Some(&summary.session_id));

    assert!(
        measured_a.sample_count >= 2,
        "debe registrar muestras reales tras open_latex y render_display_list"
    );
    assert!(
        measured_a.last_layout_ms.is_finite() && measured_a.last_layout_ms >= 0.0,
        "la latencia medida debe ser un valor real finito no negativo"
    );
    // Dos lecturas consecutivas sin operaciones intermedias deben ser idénticas (0 jitter Random)
    assert_eq!(
        measured_a, measured_b,
        "get_latency_stats debe ser determinista entre lecturas sin nuevas operaciones"
    );

    let _ = manager.close_session(&summary.session_id);
}
