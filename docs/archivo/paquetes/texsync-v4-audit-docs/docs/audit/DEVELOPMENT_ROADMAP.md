# Hoja de Ruta de Desarrollo — TeXSync v4 (Orden de Trabajo de 8 Pasos)

Esta hoja de ruta traduce directamente los hallazgos de la auditoría de solo lectura en un plan ejecutable, secuencial y verificable que protege la compilación nativa de referencia de `main` mientras elimina regresiones y construye v4 sobre bases sólidas.

---

## Paso 1 — Auditoría Completa del Repositorio *(Completado en código estático; pendiente benchmark Windows)*
- **Estado:** Los 8 informes de `docs/audit/` documentan las 14 áreas técnicas con evidencia archivo:línea.
- **Acción pendiente en Windows:** Ejecutar el protocolo de [`PERFORMANCE_BASELINE.md`](PERFORMANCE_BASELINE.md) sobre `main` (`bf505a3`) y conservar la compilación nativa Release actual como línea base de referencia.

## Paso 2 — Inventario Funcional *(Completado)*
- **Estado:** Todas las capacidades y los 109 controles Flutter están clasificados en [`FEATURE_MATRIX.md`](FEATURE_MATRIX.md) (`Funcional`, `Parcial`, `Simulada`, `No implementada`, `Defectuosa`).
- **Regla de gobernanza:** Ningún control visual puede emitir avisos de éxito falsos (`_setNotice`/`_notify`) sin ejecutar una operación real en Rust; todo control pendiente debe marcarse explícitamente deshabilitado o detrás de bandera de desarrollo.

## Paso 3 — Comparación con Versiones Anteriores y Recuperación desde `main`
- **Objetivo:** Eliminar las 8 regresiones detectadas recuperando código probado de `main` (`bf505a3`) sin reescribirlo:
  1. Traer `core/crates/texsync-pkg/` (instalador `TinyTeX-1-windows-v2026.11.exe` + SHA-256 + `pdfLaTeX`).
  2. Portar `harfrust` + `read_fonts` reales y `hit`/`drop_anchor` desde `texsync-layout/src/pdf.rs` (corrigiendo `use read_fonts::TableProvider;`).
  3. Portar el almacenamiento `automerge` real de `word_authoring.rs` y estructuras de `academic.rs`.
  4. Restaurar `SyncTeX` y `catch_unwind` desde `texsync-ffi/src/lib.rs` (804 L).
  5. Restaurar `tools/TeXSync.Tools` (`verify`, `install-hooks`) y `docs/specs/00..04`.

## Paso 4 — Plan de Refactorización en `v4/modular-core` *(Bloqueador P0 antes de subramas)*
- **Eliminar el Split-Brain IR:** Borrar los IR duplicados de `texsync-layout` y `texsync-ooxml`; todos los crates consumen exclusivamente `texsync-ir::IrDocument`.
- **Conectar `texsync-ffi` al núcleo real:** Eliminar `parse_basic_latex_to_ir`, `build_minimal_docx`, `build_minimal_pptx` y `write_zip_store` en `texsync-ffi/src/api.rs`; delegar a `texsync-latex`, `texsync-math`, `texsync-ooxml`, `texsync-bib` y `texsync-pkg`.
- **Seguridad base (`SEC-01`..`SEC-07`):** Corregir pánico UTF-8 (`scan += 1`), integrar `zip` (Deflate) + `roxmltree`/`quick-xml`, añadir límites centralizados `MAX_*` + profundidad máxima + `validate_safe_rel_path`, eliminar los 4 `.unwrap()`, añadir `close_session` y propagar `[lints] workspace = true` (`unsafe_code = "forbid"`) a los 8 crates.
- **Scaffolding Flutter:** Correr `flutter create --platforms=windows,linux,macos .` en `ui/`, alinear `flutter_rust_bridge` (`2.9` en Rust y Dart), corregir `environment.flutter` en `pubspec.yaml`, añadir `analysis_options.yaml` y crear `ui/test/`.

## Paso 5 — Integración Real Rust ↔ Flutter
- Generar bindings con `flutter_rust_bridge_codegen` (`ui/lib/bridge/`).
- Reemplazar `DisplayListDto.demo*()` y la telemetría falsa `math.Random(42)` por llamadas reales a `SessionManager`.
- Refactorizar `display_list_painter.dart` (caché LRU de `TextPainter` con `.dispose()`, capa separada para hover/selección) y adoptar un gestor de estado reactivo (`Riverpod` / `ChangeNotifier`) + `file_selector` para abrir/guardar archivos reales.

## Paso 6 — Primer MVP Funcional (`v4/viewer-latex` + `v4/viewer-pdf`)
- **Meta verificable:** Abrir, editar, guardar, compilar con TinyTeX (`-no-shell-escape`, `openout_any=p`, Job Objects/timeout) y visualizar un proyecto LaTeX real con SyncTeX bidireccional.
- Convertir `texsync-latex/src/incremental.rs` en incremental real (Rope/PieceTable + `tree-sitter-latex` aprovechando rangos sucios + diff $O(\Delta)$) y escapar texto en `emitter.rs` (`SEC-05`).
- Añadir atajos de teclado (`Shortcuts`: `Ctrl+S`, `Ctrl+Z`, `Ctrl+Y`, `Ctrl+B/I/U`), `Semantics` básicos y manejo de errores con `SnackBar`/banners.

## Paso 7 — Expansión Funcional (`v4/viewer-word`, `v4/viewer-powerpoint`, Sync e i18n)
- **Word (`.docx`):** Integrar `ooxmlsdk` real (Deflate + carga perezosa de partes ZIP intactas), `tex2word-math`, campos `texsync-bib` sanitizados, edición real sobre `DisplayList` y exportación PDF fiel (fuentes TrueType Unicode + FlateDecode + backend opcional `OfficeComApp::Word` con enum cerrado y macros deshabilitadas en Windows).
- **PowerPoint / Beamer (`.pptx`):** Completar `PptxCodec` (`slideLayout`/`slideMaster`, tablas/figuras en `body_blocks`, `a14:m` OMML, notas `
ote{}` ↔ `notesSlideN.xml`) y sincronización bidireccional con `powerpoint_viewer.dart`.
- **Colaboración e i18n:** Conectar `automerge` real en `texsync-sync` (sin clon completo por tecla) y migrar las 226 cadenas UI hardcodeadas a `flutter_localizations` (`app_es.arb` / `app_en.arb`).

## Paso 8 — Optimización, Benchmarks y Distribución
- Ejecutar el protocolo completo de [`PERFORMANCE_BASELINE.md`](PERFORMANCE_BASELINE.md) comparando `main` vs `v4/modular-core` en Windows (demostrando objetivamente RAM, Cold Start, tamaño Release y p99 < 16 ms).
- Activar fuzzing (`cargo-fuzz`) sobre parsers `.tex`/`.bib`/OMML/OOXML y verificación de licencias (`cargo-deny`).
- Empaquetado nativo firmado (`--tree-shake-icons` en Flutter, MSIX/InnoSetup Windows, DMG macOS, AppImage Linux) e instalador TinyTeX verificado por SHA-256.
