# Auditoría de Inventario Funcional y Comparativa de Regresiones: `v4/modular-core` vs `main` (`bf505a3`) / `feat/ux-ui-v3` (`f48b169`)

- **Fecha de auditoría:** 2026-12-01
- **Alcance (solo lectura):** `/working_dir/c_be5b3259e77bff5f/artifacts/file_generation/ttl=63d/intermediate/v4_build/`
- **Referencia base:** `main` (`bf505a3`, Apache-2.0) y `feat/ux-ui-v3` (`f48b169`)
- **Volumen auditado en `v4_build/`:** 8 crates Rust (`core/crates/*`, ~9,264 líneas de código y 38 pruebas unitarias declaradas) + 11 archivos Dart (`ui/lib/*`, ~4,613 líneas) + manifiestos (`Cargo.toml`, `pubspec.yaml`, `README_V4.md`, `ADR-0024`).

---

## 1. Resumen Ejecutivo de Hallazgos Críticos

La inspección línea por línea de `v4_build/` revela una **fractura arquitectónica severa** entre lo declarado en `README_V4.md` / `docs/adr/ADR-0024-arquitectura-v4-flutter-rust.md` y lo realmente implementado en el código:

1. **Tres representaciones IR incompatibles dentro del mismo workspace Rust:** `texsync-ir` (`IrDocument` con IDs `String`), `texsync-ooxml` (`DocumentIr` / `PresentationIr` propios sin dependencia a `texsync-ir`) y `texsync-layout` (`IrDocument` con `NodeId(u64)` propio). Ninguno se integra con los demás.
2. **Cinco de los ocho crates del núcleo están desconectados de `texsync-ffi`:** `core/crates/texsync-ffi/Cargo.toml` no depende de `texsync-ir`, `texsync-latex`, `texsync-math` ni `texsync-ooxml` (e importa `texsync-bib` sin usarlo). En su lugar, `texsync-ffi/src/api.rs` duplica parsers y escritores mínimos (`parse_basic_latex_to_ir`, `build_minimal_docx`, `build_minimal_pptx`) que ignoran todo el trabajo de los otros crates.
3. **Interfaz Flutter 100 % desconectada de Rust y sin runners nativos:** `ui/lib/` no tiene una sola importación de `flutter_rust_bridge` ni bindings generados (`frb_generated.dart`). `texsync_shell.dart:63` opera explícitamente en `"modo demo sin FFI compilado"` con datos hardcoded (`DisplayListDto.demoWord()`, `demoPowerPoint()`, `demoPdf()`) y telemetría fabricada con `math.Random(42)`. Además, `ui/` carece de carpetas `windows/`, `linux/` y `macos/`, por lo que `flutter run -d windows` falla de inmediato.
4. **Regresiones funcionales reales respecto a `main` (`bf505a3`):** desaparecieron por completo `texsync-pkg` (instalador TinyTeX + SHA-256 + `pdfLaTeX`), `SyncTeX`, `automerge` real, `harfrust`/`read_fonts` activos por defecto, `ZipArchive` con soporte Deflate (el lector ZIP de v4 rechaza cualquier `.docx`/`.pptx` real de Microsoft Office), `roxmltree`, el ABI C con `catch_unwind` + FlatBuffers, `tools/TeXSync.Tools` (`verify`, `install-hooks`), `docs/specs/00..04` y la aplicación de escritorio compilable.

---

## 2. Inventario Funcional de `v4_build/` (Clasificación Estricta de 5 Etiquetas)

Etiquetas permitidas: **Funcional**, **Parcial**, **Simulada**, **No implementada**, **Defectuosa**.

| # | Funcionalidad | Ruta(s) auditada(s) | Clasificación | Justificación basada en evidencia directa del código |
|---|---|---|---|---|
| 1 | **Núcleo IR (`texsync-ir`)** | `core/crates/texsync-ir/src/{lib.rs, schema.rs, automerge_bridge.rs}` | **Parcial** | Define un esquema limpio (`IrDocument`, `IrNode`, 10 variantes `IrNodeKind`, `RawTex`, `OoxmlBag`, `SpanAnchor`, `EmbeddedIrManifest` con FNV-1a y JSON manual) y 7 tests. Sin embargo: **(a)** el puente `automerge` (`automerge_bridge.rs:518-532`) solo contiene una función trivial `to_automerge_expand` de 8 líneas detrás de `#[cfg(feature = "automerge")]` (OFF por defecto), sin `AutoCommit`, sin texto CRDT y con `reconcile_manifest` sobrescribiendo mapas locales con remotos (LWW destructivo); **(b)** faltan nodos académicos esenciales (listas `itemize`/`enumerate`, notas al pie, `\ref`/`\eqref`, hipervínculos, comentarios/control de cambios); **(c)** está completamente desconectado de `texsync-ooxml`, `texsync-layout`, `texsync-sync` y `texsync-ffi`. |
| 2 | **LaTeX incremental (`texsync-latex`)** | `core/crates/texsync-latex/src/{lib.rs, incremental.rs, emitter.rs}` | **Parcial** | `PureLatexParser` y `emit_latex` realizan parseo y emisión round-trip preservando `RawTex` (TikZ, macros de preámbulo) y Beamer (4 tests). Sin embargo, el parseo **no es realmente incremental**: en `incremental.rs:253-277`, incluso con `#[cfg(feature = "tree-sitter")]`, actualiza `self.ts_tree` y acto seguido **descarta el CST** para ejecutar `Self::parse_full(&self.document.id, &self.source)` ($O(N)$ completo en cada edición). Además, `texsync-latex` no está conectado a `texsync-ffi`. |
| 3 | **MathAST ↔ OMML (`texsync-math`)** | `core/crates/texsync-math/src/{lib.rs, ast.rs, latex_parser.rs, omml.rs}` | **Funcional** | Es el módulo más completo y verificado de `v4_build`: 14 variantes `MathAst` (`Frac`, `Sqrt`, `Script`, `Nary`, `Delimited`, `Matrix`, `Cases`, `Accent`, `Text`, `OpaqueTex`, etc.), parser LaTeX infalible que preserva macros desconocidas en `OpaqueTex` vía comentarios `texsync:opaque`, y conversión bidireccional `LaTeX <-> MathAst <-> OMML` con 9 pruebas unitarias round-trip. *Observaciones:* el feature `tex2word-math = []` en `Cargo.toml:14` es un adaptador vacío sin dependencia real a `tex2word-math`, y `texsync-ffi` no invoca este crate. |
| 4 | **DOCX (lectura/escritura OOXML)** | `core/crates/texsync-ooxml/src/{lib.rs, docx_codec.rs, manifest.rs}`, `texsync-ffi/src/api.rs` | **Defectuosa** | Presenta fallos bloqueantes en producción: **(a)** `OoxmlPackage::from_zip_bytes` (`texsync-ooxml/src/lib.rs:414-419`) solo soporta compresión ZIP método 0 (*Store*) y **falla explícitamente** con `unsupported ZIP compression method 8` ante cualquier `.docx` real generado por Word, LibreOffice o Google Docs (todos usan Deflate método 8); **(b)** el parseo XML usa búsqueda manual de subcadenas (`extract_tag_blocks`/`extract_attr`, `lib.rs:482-545`), frágil ante namespaces/CDATA/comentarios; **(c)** el feature `ooxmlsdk = []` (`Cargo.toml:14`) no depende de `ooxmlsdk` y hereda la limitación Store-only; **(d)** define su propio `DocumentIr` y `MANIFEST_SCHEMA_VERSION = 1` incompatibles con `texsync-ir` (`IR_SCHEMA_VERSION = 4`); **(e)** `texsync-ffi::export_docx` (`api.rs:662-734`) ni siquiera llama a `texsync-ooxml`, emitiendo `<m:t>{latex}</m:t>` crudo en vez de OMML y texto plano `[Figure: ...]`. |
| 5 | **PPTX / Beamer** | `core/crates/texsync-ooxml/src/{lib.rs, pptx_codec.rs}`, `texsync-ffi/src/api.rs` | **Defectuosa** | Comparte los mismos fallos críticos de ZIP Store-only (incapaz de leer `.pptx` reales con Deflate), parseo XML ad-hoc, feature `ooxmlsdk = []` vacío y `PresentationIr` desconectado de `texsync-ir`. Además, `build_minimal_pptx` en `texsync-ffi/src/api.rs:736-828` ignora `texsync-ooxml` y genera `ppt/slides/slideN.xml` sin `slideMaster`, `slideLayout`, `theme` ni nodos `p:nvGrpSpPr`/`p:grpSpPr` requeridos por PowerPoint, produciendo archivos que Office marca como dañados. |
| 6a | **PDF: Motor DisplayList (`OfficeDisplayListVector`)** | `core/crates/texsync-layout/src/{display_list.rs, page_engine.rs, pdf_export.rs}` | **Parcial** | `PageLayoutEngine` pagina sobre su propio `IrDocument` y `emit_pdf_1_7` (`pdf_export.rs:151-430`) genera PDF 1.7 estructuralmente válido con tabla `xref` y 4 fuentes Base-14 (`Helvetica`, `Courier`). Sin embargo: **(a)** `HarfRustShaperAdapter` (`page_engine.rs:232-317`) está detrás de `#[cfg(feature = "harfrust-shaping")]` (OFF por defecto) y `PageLayoutEngine::default()` instancia `font_bytes: None`, cayendo siempre en `FallbackMetricsShaper` (anchos heurísticos fijos); **(b)** `emit_pdf_1_7` sustituye `DrawCommand::Image` por un rectángulo `[IMG: ...]` (`pdf_export.rs:361-386`), `SvgPayload` por `[SVG Vector]` (`387-401`) y `MathBox` por texto LaTeX crudo en Courier (`402-425`); **(c)** `escape_pdf_string` (`444-448`) corrompe caracteres Unicode $> \text{U+00FF}$ (griegos, símbolos matemáticos) reemplazándolos por `?`. |
| 6b | **PDF: Motor Windows Office COM (`WindowsOfficeComExact`)** | `core/crates/texsync-layout/src/pdf_export.rs:42-45, 127-133` | **No implementada** | Solo existe la variante de enum `PdfExportBackend::WindowsOfficeComExact`. Al invocar `export_pdf`, retorna incondicionalmente `Err(PdfExportError::BackendUnavailable)`. No existe ninguna llamada Win32/COM ni automatización de Word/PowerPoint. |
| 6c | **PDF: Motor TinyTeX (`LatexTinyTex`)** | `core/crates/texsync-layout/src/pdf_export.rs:47-50, 134-143` | **No implementada** | Solo existe la variante de enum `PdfExportBackend::LatexTinyTex`. Al invocar `export_pdf`, retorna incondicionalmente `Err(PdfExportError::BackendUnavailable)` sin ejecutar `pdflatex`/`xelatex`/`lualatex`. |
| 7 | **BibTeX / Citas** | `core/crates/texsync-bib/src/lib.rs`, `ui/lib/dialogs/citation_dialog.dart` | **Parcial** | El crate Rust `texsync-bib` implementa un parser BibTeX puro, formateadores APA/IEEE, citas en texto y generador de campos OOXML/Zotero (`ADDIN ZOTERO_ITEM CSL_CITATION`) con 3 tests. Sin embargo: **(a)** no está cableado a `texsync-ffi` ni a Flutter; **(b)** no soporta resolución real de DOI (HTTP/CrossRef), ni gestión multifichero ni campos Mendeley; **(c)** en Flutter (`citation_dialog.dart:121-169`), la importación BibTeX usa regex locales triviales y la importación por DOI es **Simulada** (fabrica `"Resuelto por DOI"`, año `2026`, `"CrossRef / DOI Metadata"` sin consultar ninguna API). |
| 8 | **Sync / Undo-Redo** | `core/crates/texsync-sync/src/lib.rs` | **Parcial** | `SyncEngine` implementa transacciones atómicas con rollback y pilas `undo()`/`redo()` sobre 5 variantes de `IrCommand` (2 tests). Sin embargo: **(a)** opera exclusivamente sobre el `IrDocument` local de `texsync-layout`, no sobre `texsync-ir`; **(b)** `Cargo.toml:17` declara el feature `automerge-crdt = ["dep:automerge"]` que **nunca se usa** en `src/lib.rs` (código muerto); **(c)** `undo()` y `redo()` ni siquiera están expuestos en `texsync-ffi/src/api.rs`. |
| 9 | **FFI (`texsync-ffi` + puente Flutter)** | `core/crates/texsync-ffi/{Cargo.toml, src/lib.rs, src/api.rs}`, `ui/pubspec.yaml` | **Defectuosa** | **(a)** No existe puente activo con Flutter: el feature `frb` en `texsync-ffi/Cargo.toml` no se usa en `api.rs`, no hay macros `#[frb]` ni código generado `frb_generated.dart` en `ui/lib/`; **(b)** discrepancia de versiones de `flutter_rust_bridge` (`2.9` en `core/Cargo.toml` vs `^2.6.0` en `ui/pubspec.yaml`); **(c)** carece de `extern "C"` y `catch_unwind` (regresión respecto a `main`); **(d)** ignora 5 crates reales (`texsync-ir`, `texsync-latex`, `texsync-math`, `texsync-ooxml`, `texsync-bib`) y solo expone 7 funciones sobre parsers/escritores juguete. |
| 10a | **UI: Visor LaTeX** | `ui/lib/viewers/latex/latex_viewer.dart`, `ui/lib/shell/texsync_shell.dart` | **Simulada** | `TextField` multilínea con numeración de líneas, sin resaltado sintáctico ni `chktex`. El botón "Sincronizar" (`texsync_shell.dart:485-487`) solo cambia un texto en la barra de estado y no actualiza `previewList` (que siempre pinta `DisplayListDto.demoWord()`). Además contiene defectos de UI: el botón "Entorno" (`latex_viewer.dart:131`) inserta `\begin{section}...\end{section}` (sintaxis LaTeX inválida) y el chip `_wordWrap` (`164-168`) nunca se conecta al `TextField`. |
| 10b | **UI: Visor Word** | `ui/lib/viewers/word/word_viewer.dart`, `ui/lib/canvas/display_list_painter.dart` | **Simulada** | Dibuja páginas de muestra con `DisplayListPainter` y permite `hitTest` visual sobre `demoWord()`. Sin embargo, todos los botones de la cinta contextual (*Inicio, Insertar, Disposición, Referencias* — `word_viewer.dart:181-308`) solo alternan flags locales o llaman a `_notify(...)` sin editar el documento, sin generar comandos IR y sin comunicarse con Rust. No existe edición de texto en el lienzo. |
| 10c | **UI: Visor PowerPoint** | `ui/lib/viewers/powerpoint/powerpoint_viewer.dart` | **Simulada** | Tira de miniaturas, zoom, cuadrícula 16:9, adición de diapositivas, inserción de callouts/diagramas/ecuaciones y edición de `\note{}` mutan únicamente el DTO en memoria `DisplayListDto.demoPowerPoint()` dentro de Dart (`powerpoint_viewer.dart:85-157`). No existe sincronización hacia `_latexSource`, ni generación de Beamer, ni lectura/escritura `.pptx`. |
| 10d | **UI: Visor PDF** | `ui/lib/viewers/pdf/pdf_viewer.dart` | **Simulada** | No decodifica ni renderiza ningún archivo PDF real. Reutiliza `DisplayListDto.demoPdf()` en `DisplayPageCanvas`. El selector de motor (`Office Fiel`, `Office COM`, `TinyTeX`) solo reemplaza un string en `_pdfList.metrics.syncEngine` (`texsync_shell.dart:504-512`). *Nota de compatibilidad:* `pdf_viewer.dart:68` y `settings_dialog.dart:159` usan `DropdownButtonFormField(initialValue: ...)` (API introducida en Flutter 3.33+), incompatible con la restricción `flutter: '>=3.24.0'` de `ui/pubspec.yaml`. |
| 11 | **Configuración** | `ui/lib/dialogs/settings_dialog.dart`, `ui/lib/main.dart` | **Simulada** | El diálogo Material 3 actualiza `TeXSyncSettings` solo en memoria RAM (`_TeXSyncAppState`). No persiste a disco, no verifica rutas de TinyTeX/TeX Live, añadir o eliminar chips en "Paquetes CTAN activos" (`settings_dialog.dart:97-115`) solo muta una `List<String>` en Dart sin ejecutar `tlmgr`, y los interruptores `chktex`, `autoInstallPackages` y `syncTexEnabled` no están conectados a ningún proceso. |
| 12 | **Paquetes TinyTeX (`texsync-pkg`)** | Ausente en `core/Cargo.toml` y `core/crates/` | **No implementada** | Aunque `docs/adr/ADR-0024-arquitectura-v4-flutter-rust.md:27` menciona `texsync-pkg`, el crate no existe en `v4_build/core/`. No hay descarga de `TinyTeX`, verificación SHA-256, gestión `tlmgr` ni invocación de `pdfLaTeX`. |
| 13 | **SyncTeX** | Ausente en `core/`; simulado en `ui/lib/shell/texsync_shell.dart:135-141` y `pdf_viewer.dart:150-213` | **Simulada** *(UI)* / **No implementada** *(Core)* | En `core/` no existe ni una línea de soporte SyncTeX (ni parser `.synctex`/`.synctex.gz` ni FFI). En `ui/`, el "salto SyncTeX" únicamente lee un campo `sourceLine` hardcoded en los comandos demo y cambia la pestaña activa a LaTeX. |
| 14 | **Colaboración P2P** | Ausente en `core/` y `ui/` | **No implementada** | No existe transporte de red, descubrimiento de pares, intercambio de mensajes `automerge::sync` ni backend CRDT real. `texsync-sync` solo maneja Undo/Redo local en memoria y `texsync-ir/src/automerge_bridge.rs` solo mapea un enum de expansión. |

---

## 3. Tabla Comparativa: `main` (`bf505a3`) / `feat/ux-ui-v3` (`f48b169`) vs `v4/modular-core` (`v4_build/`)

### 3.1. Resumen Comparativo por Capacidad

| Dimensión / Capacidad | Estado en `main` (`bf505a3`) / `feat/ux-ui-v3` (`f48b169`) | Estado en `v4/modular-core` (`v4_build/`) | Clasificación Comparativa |
|---|---|---|---|
| **Motor de texto y fuentes (`harfrust` + `read_fonts`)** | Activo en `texsync-layout/src/pdf.rs` (633 L) con `hit`/`drop_anchor` reales. | Opcional (`default = []`), sin carga de fuentes en `PageLayoutEngine::default()`; usa `FallbackMetricsShaper` heurístico. | **Función perdida (regresión real)** |
| **CRDT `automerge` real** | Activo en `texsync-ir/src/word_authoring.rs` (469 L) sobre `automerge` real. | Simulado en `automerge_bridge.rs` (solo 1 función `to_automerge_expand` behind feature) y feature muerto en `texsync-sync`. | **Función perdida (regresión real)** |
| **Instalador y gestión TinyTeX (`texsync-pkg`)** | Instalador real `TinyTeX-1-windows-v2026.11.exe` + verificación SHA-256 + ejecución `pdfLaTeX`. | Crate completamente ausente; `PdfExportBackend::LatexTinyTex` devuelve siempre `BackendUnavailable`. | **Función perdida (regresión real)** |
| **SyncTeX real** | Integrado en `texsync-ffi` (804 L). | Ausente en Rust; en Flutter solo lee `sourceLine` hardcoded en datos demo. | **Función perdida (regresión real)** |
| **Lectura/escritura ZIP/XML para DOCX y PPTX reales** | `texsync-io` (`docx.rs` 604 L + `pptx.rs` 281 L) sobre `ZipArchive` (soporta Deflate) + `roxmltree`. | `texsync-ooxml` con lector ZIP Store-only (rechaza Deflate método 8 de Word/PowerPoint) y regex/subcadenas XML; `ooxmlsdk` vacío. | **Función perdida (regresión real)** |
| **FFI seguro y operativo** | `texsync-ffi` (804 L) con C ABI + FlatBuffers + `catch_unwind` conectado a la app real. | Sin C ABI, sin `catch_unwind`, sin bindings `flutter_rust_bridge` generados, desconectado de 5 crates y de la UI. | **Función perdida (regresión real)** |
| **Aplicación desktop compilable y operativa** | `desktop/TeXSync.App` (WinUI 3 .NET 10 + Win2D) conectada al núcleo Rust. | `ui/` en Flutter M3 solo contiene `lib/` y `pubspec.yaml` (sin `windows/`/`linux/`/`macos/`, sin FFI, 100 % modo demo). | **Función perdida (regresión real)** |
| **Herramientas de ingeniería y CI local** | `tools/TeXSync.Tools` (`verify`, `install-hooks`) + `docs/specs/00..04`. | Ausentes en `v4_build/` (solo `README_V4.md` y `ADR-0024`). | **Función perdida (regresión real)** |
| **Modelado académico en IR** | `texsync-ir/src/{academic.rs, bibliography.rs, word_authoring.rs}`. | `texsync-ir/src/schema.rs` con 10 nodos básicos (sin listas, footnotes, refs ni `academic.rs`). | **Parcialmente disponible / regresión parcial** |
| **AST Matemático y OMML bidireccional** | `texsync-ir/src/math.rs` (141 L, 5 variantes limitadas). | `texsync-math` (2,382 L, 14 variantes `MathAst`, `OpaqueTex`, round-trip `LaTeX <-> OMML` completo con 9 tests). | **Función nueva (mejora sustancial en v4)** |
| **Contenedores sin pérdidas en IR** | No existían `RawTex`/`OoxmlBag`/`EmbeddedIrManifest`. | `texsync-ir` añade `RawTex`, `OoxmlBag`, `SpanAnchor`, `EmbeddedIrManifest` (aún falta unificarlo como único IR). | **Función nueva en v4** |
| **Parser y emisor LaTeX dedicado** | Acoplado sin emisor round-trip lossless dedicado. | `texsync-latex` con `PureLatexParser` + `emit_latex` preservando TikZ/macros/Beamer (falta usar CST real de `tree-sitter`). | **Función nueva en v4** |
| **Bibliografía APA/IEEE + campos Word/Zotero** | `texsync-ir/src/bibliography.rs` básico. | `texsync-bib` (824 L): parser BibTeX, APA, IEEE, citas en texto y `ADDIN ZOTERO_ITEM CSL_CITATION` (falta conectar a FFI/DOI). | **Función nueva en v4** |
| **Exportación PDF 1.7 directa desde `DisplayList`** | Motor `texsync-layout/src/pdf.rs` orientado a layout/hit-test. | `texsync-layout/src/pdf_export.rs` con emisor `%PDF-1.7` puro + `DisplayList` multi-comando (falta fuentes embebidas, imágenes, math). | **Función nueva en v4** *(en estado parcial)* |
| **Motor de transacciones atómicas + Undo/Redo** | `texsync-sync` básico. | `texsync-sync` (510 L) con `IrCommand`, rollback atómico y pilas `undo()`/`redo()` (falta migrarlo al `IrDocument` canónico y exponerlo en FFI). | **Función disponible / nueva en v4** |
| **Prototipo UI multiplataforma Flutter Material 3** | Solo Windows (WinUI 3 + Win2D; C++/Win32 en v3). | Carcasa M3 (`TeXSyncShell`), `DisplayListPainter`, 4 visores y diálogos de Citas/Configuración listos como capa visual base (falta cableado real). | **Función nueva en v4** *(solo capa visual simulada)* |

### 3.2. Clasificación Explícita de Regresiones vs Nuevas Capacidades

- **Funciones disponibles (operativas en pruebas unitarias de `v4_build/`):**
  - Conversión bidireccional `LaTeX <-> MathAst <-> OMML` (`texsync-math`).
  - Parseo y emisión LaTeX con preservación `RawTex` (`texsync-latex`, en modo `parse_full`).
  - Parser BibTeX y formateo APA/IEEE + campos Word/Zotero (`texsync-bib`).
  - Paginación básica a `DisplayList`, `hit_test` por caja y emisión `%PDF-1.7` básica con fuentes Base-14 (`texsync-layout`).
  - Transacciones atómicas y pilas `undo()`/`redo()` locales en memoria (`texsync-sync`).
- **Funciones perdidas (regresiones reales respecto a `main` `bf505a3`):**
  1. `texsync-pkg` (instalador TinyTeX `TinyTeX-1-windows-v2026.11.exe`, verificación SHA-256, compilación `pdfLaTeX`).
  2. Shaping tipográfico real con `harfrust` + `read_fonts` y `hit`/`drop_anchor` reales (`texsync-layout/src/pdf.rs`).
  3. Persistencia y edición colaborativa sobre `automerge` real (`texsync-ir/src/word_authoring.rs`).
  4. Soporte real de `SyncTeX` (`texsync-ffi`).
  5. Lectura/escritura de `.docx` y `.pptx` reales comprimidos con Deflate vía `ZipArchive` y parseo XML robusto con `roxmltree` (`texsync-io/src/{docx.rs, pptx.rs}`).
  6. Capa FFI robusta con C ABI + FlatBuffers + `catch_unwind` (`texsync-ffi`).
  7. Aplicación de escritorio compilable y conectada al backend (`desktop/TeXSync.App` en WinUI 3 .NET 10 + Win2D).
  8. Automatización de verificación y hooks (`tools/TeXSync.Tools`: `verify`, `install-hooks`) y especificaciones (`docs/specs/00..04`).
- **Funciones nuevas en `v4/modular-core`:**
  1. Motor matemático `texsync-math` (14 variantes `MathAst` + `OpaqueTex` + OMML bidireccional completo).
  2. Esquema IR sin pérdidas (`RawTex`, `OoxmlBag`, `SpanAnchor`, `EmbeddedIrManifest`) en `texsync-ir`.
  3. Emisor LaTeX lossless con soporte Beamer (`texsync-latex/src/emitter.rs`).
  4. Generador de campos de cita Word/Zotero CSL + APA/IEEE (`texsync-bib`).
  5. Modelo `DisplayList` + `DisplayListPainter` en Flutter Material Design 3 y diseño de los 4 visores (`ui/lib/`).
  6. Transacciones con rollback y Undo/Redo explícito (`texsync-sync`).

---

## 4. Plan de Recuperación Exacto desde `main` (`bf505a3`) y `feat/ux-ui-v3` (`f48b169`)

Para evitar reescribir código ya probado en producción y eliminar las regresiones detectadas, deben recuperarse e integrarse los siguientes módulos exactos de `main` / `feat/ux-ui-v3` dentro de `v4/modular-core`:

| Prioridad | Módulo de origen en `main` (`bf505a3`) / `feat/ux-ui-v3` | Destino en `v4/modular-core` | Qué aporta exactamente y cómo integrarlo |
|---|---|---|---|
| **P0 (Crítico)** | `crates/texsync-pkg/` (completo: instalador `TinyTeX-1-windows-v2026.11.exe`, verificador SHA-256, invocador `pdfLaTeX`) | `core/crates/texsync-pkg/` (añadir a `core/Cargo.toml`) | Restaura la instalación verificada y compilación real de TinyTeX. Conectar `texsync-layout/src/pdf_export.rs` (`PdfExportBackend::LatexTinyTex`) y `texsync-ffi` directamente a este crate. |
| **P0 (Crítico)** | `crates/texsync-io/src/docx.rs` (604 L) y `crates/texsync-io/src/pptx.rs` (281 L) — capa `ZipArchive` (Deflate) + `roxmltree` | `core/crates/texsync-ooxml/src/{lib.rs, docx_codec.rs, pptx_codec.rs}` | Reemplazar inmediatamente `index_stored_zip`/`write_stored_zip` (Store-only) y el parser XML por subcadenas con `zip::ZipArchive`/`ZipWriter` (Deflate) y `roxmltree` de `main`, conservando de v4 la integración con `texsync-math` (OMML) y `customXml/texsync-ir.json` —y unificando el IR hacia `texsync-ir::IrDocument`—. |
| **P0 (Crítico)** | `crates/texsync-ffi/src/lib.rs` (804 L: `catch_unwind`, gestión de SyncTeX y seguridad FFI) | `core/crates/texsync-ffi/src/` | Recuperar la implementación real de **SyncTeX** y el aislamiento de pánicos (`catch_unwind`). Cablear `texsync-ffi` a los crates reales (`texsync-ir`, `texsync-latex`, `texsync-math`, `texsync-ooxml`, `texsync-bib`, `texsync-layout`, `texsync-sync`, `texsync-pkg`), eliminando `parse_basic_latex_to_ir`, `build_minimal_docx` y `build_minimal_pptx`, y generar los bindings reales de `flutter_rust_bridge` (alineando versión `2.9` en Rust y Dart). |
| **P1 (Alto)** | `crates/texsync-ir/src/word_authoring.rs` (469 L, `automerge` real) + `academic.rs` + `bibliography.rs` | `core/crates/texsync-ir/src/` | Recuperar el almacenamiento real sobre `automerge` (reemplazando el stub `automerge_bridge.rs` y el feature muerto `automerge-crdt` de `texsync-sync`) y portar las estructuras académicas (`academic.rs`: listas, notas al pie, referencias cruzadas) al `IrDocument` canónico único. |
| **P1 (Alto)** | `crates/texsync-layout/src/pdf.rs` (633 L: `harfrust` + `read_fonts` + `hit`/`drop_anchor`) | `core/crates/texsync-layout/src/page_engine.rs` | Recuperar la carga real de fuentes del sistema/embebidas, métricas reales de `harfrust`/`read_fonts` (habilitadas por defecto, no detrás de feature apagado) y la lógica probada de `hit`/`drop_anchor` para eliminar la dependencia del `FallbackMetricsShaper`. |
| **P1 (Alto)** | `tools/TeXSync.Tools/` (`verify`, `install-hooks`) y `docs/specs/00..04` | `tools/TeXSync.Tools/` y `docs/specs/` en la raíz de `v4/modular-core` | Restaurar la puerta de calidad automatizada (`verify`), hooks de repositorio y las especificaciones normativas `00..04` actualizándolas para cubrir también `core/` (Rust 2024) y `ui/` (Flutter). |
| **P2 (Referencia UI)** | `desktop/TeXSync.App/` (WinUI 3 .NET 10 + Win2D, incluyendo mejoras UX de `feat/ux-ui-v3` `f48b169`) | Mantener como referencia funcional (o branch archivado) mientras se completan runners y FFI en `ui/` | No descartar `desktop/TeXSync.App` hasta que `ui/` tenga runners nativos (`flutter create --platforms=windows,linux,macos .`), puente `flutter_rust_bridge` operativo y los 4 visores conectados al núcleo Rust real (reemplazando los `demoWord()`/`demoPowerPoint()`/`demoPdf()`). |

---

## 5. Lista de Bloqueadores Previos a Mergear `v4/modular-core`

1. **Unificación del IR:** Eliminar `texsync_layout::IrDocument` y `texsync_ooxml::{DocumentIr, PresentationIr}` para que los 8 crates operen sobre un único `texsync_ir::IrDocument`.
2. **Soporte Deflate en OOXML:** Sustituir el lector ZIP Store-only de `texsync-ooxml` por `zip::ZipArchive` + `roxmltree` de `main` antes de abrir cualquier `.docx`/`.pptx` real.
3. **Recuperación de `texsync-pkg` y `SyncTeX`:** Reincorporar ambos módulos desde `main` (`bf505a3`).
4. **Cableado FFI real y runners Flutter:** Alinear `flutter_rust_bridge` (`Cargo.toml` y `pubspec.yaml`), generar `frb_generated.dart`, conectar los 4 visores + diálogos de `ui/` a `texsync-ffi`, corregir `DropdownButtonFormField(initialValue:)` para Flutter >=3.24 y generar las plataformas desktop en `ui/`.


---

## 6. Desglose Cuantitativo de Controles en la Interfaz Flutter (`ui/lib/`)

### Resumen Cuantitativo por Archivo

| Archivo | Controles Evaluados | Lógica Real (Rust/Disco/Red/SO) | Estado Local Funcional (RAM) | Simulado / Estado Muerto / Datos Demo | Callbacks Vacíos `() {}` | Usa `DisplayListDto.demo*` / Datos Demo |
| :--- | :---: | :---: | :---: | :---: | :---: | :--- |
| `texsync_shell.dart` | 26 *(8 fijos + 18 ítems lista)* | **0** | 8 | 18 *(5 archivos, 7 esquema, 3 citas rápidas, 3 flujos falsos)* | 0 | Sí (`demoWord`, `demoPowerPoint`, `demoPdf`, `Random(42)`, `_defaultLatexSource`) |
| `display_list_painter.dart` | 2 *(MouseRegion, GestureDetector)* | **0** | 2 *(hover + hitTest tap)* | 0 *(pero el pintado de math/image/handles es mockup)* | 0 | Recibe `DisplayPageDto` demo |
| `latex_viewer.dart` | 8 | **0** | 6 *(snippets, cita, split, TextField, hitTest)* | 2 *(`_wordWrap` muerto, botón `Sincronizar` solo aviso)* | 0 | Sí (`previewList` = `_wordList` demo congelado) |
| `word_viewer.dart` | 25 | **0** | 11 *(tabs, zoom, márgenes, reset zoom, cita, canvas, card)* | 14 *(6 formato/alineación muertos + 8 botones solo `_notify`)* | 0 | Sí (`displayList` = `demoWord()`) |
| `powerpoint_viewer.dart` | 18 | **0** | 18 *(tabs, zoom, slides/formas/ecuación/notas en RAM)* | 0 *(aunque sin persistencia, edición ni sync Beamer)* | 0 | Sí (`displayList` = `demoPowerPoint()`) |
| `pdf_viewer.dart` | 9 | **0** | 8 *(paginación, zoom, SyncTeX chip, ir a fuente, canvas)* | 1 *(selector `Motor PDF` puramente cosmético)* | 0 | Sí (`demoPdf()` = copia exacta de `demoWord()`) |
| `citation_dialog.dart` | 8 | **1** *(`Clipboard.setData`, SO)* | 5 *(búsqueda, selección, formato APA/IEEE/BibTeX, cancelar, insertar)* | 2 *(campo + botón Importar DOI/BibTeX efímero y DOI falso)* | 0 | Sí (4 `CitationEntry` fijas en RAM) |
| `settings_dialog.dart` | 13 | **0** | 5 *(TabBar, tema, densidad, cancelar, guardar en RAM)* | 8 *(motor, ruta, chktex, autoInstall, CTAN add/del, SyncTeX desconectado)* | 0 | Sí (rutas y 6 paquetes CTAN fijos) |
| **TOTAL** | **109** | **1 (0.9%)** | **63 (57.8%)** | **45 (41.3%)** | **0 (0%)** | **8 / 8 operan 100% sobre datos demo en RAM** |

> **Nota crítica sobre «0 callbacks vacíos `() {}`»:** Aunque ningún botón usa literalmente `onPressed: () {}`, **45 controles (41.3%) son funcionalmente huecos** porque enmascaran la ausencia de lógica detrás de llamadas a `_setNotice(...)`, `_notify(...)`, o mutaciones de variables de estado que jamás se consumen. Esto es más engañoso en auditoría que un `() {}` explícito porque simula éxito ante el usuario.

---
