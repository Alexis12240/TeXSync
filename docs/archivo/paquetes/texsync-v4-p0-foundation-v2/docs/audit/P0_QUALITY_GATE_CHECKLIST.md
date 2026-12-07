# Quality Gate Checklist — TeXSync v4 · P0 Foundation (`P0.0`–`P0.6`)

Este documento define los **13 criterios obligatorios del Quality Gate · P0 Foundation** que deben verificarse en verde antes de fusionar la rama de integración `v4/p0-foundation` y abrir las subramas de visores (`v4/viewer-latex`, `v4/viewer-pdf`, `v4/viewer-word`, `v4/viewer-powerpoint`).

**Gobernanza de validación:**
- **Codex:** implementación, compilación, ejecución de suites automatizadas (`cargo test`, `flutter test`).
- **Gemini:** auditoría independiente, revisión de seguridad/regresiones y verificación crítica de evidencia.
- **Alexis:** validación funcional y ejecución de benchmarks nativos en Windows (`tools/benchmarks/README_BENCHMARKS.md`, sin scripts `.ps1`).

---

## Los 13 Criterios del Quality Gate · P0 Foundation

| ID | Criterio de Calidad | Fase | Evidencia / Comando de Verificación (sin `.ps1`) | Estado |
|---|---|---|---|:---:|
| **QG-01** | **Compilación limpia y `unsafe_code = "forbid"` en todo el workspace Rust:** todos los crates heredan `[lints] workspace = true` y compilan sin errores ni advertencias críticas de Clippy. | P0.1 | `cargo clippy --workspace --all-targets` y verificación de `[lints] workspace = true` en cada `Cargo.toml`. | [ ] |
| **QG-02** | **IR unificado sin Split-Brain y 6 representaciones explícitas:** `texsync-layout` y `texsync-ooxml` consumen `texsync-ir::IrDocument` mediante adaptadores sin pérdida (sin duplicar structs de IR). | P0.2 | `cargo test --workspace` + inspección de dependencias en `core/crates/*/Cargo.toml`. | [ ] |
| **QG-03** | **Preservación de `RawTex` y `OoxmlBag` en round-trip:** abrir `.tex` con TikZ + ecuaciones + citas, exportar/importar `.docx` y `.pptx` conserva `RawTex` y fragmentos `OoxmlBag` intactos. | P0.2 / P0.6 | `cargo test --workspace --test p0_foundation_e2e e2e_full_lifecycle` y `e2e_docx_roundtrip` / `e2e_pptx_roundtrip`. | [ ] |
| **QG-04** | **Compatibilidad UTF-8 español y ZIP Deflate en OOXML (`SEC-01`):** `OoxmlPackage`, `DocxCodec` y `PptxCodec` procesan compresión Deflate (método 8) y caracteres multibyte (`á, é, í, ó, ú, ñ`) sin pánicos. | P0.1 / P0.2 | `cargo test --workspace --test p0_foundation_e2e e2e_docx_roundtrip_preserves_raw_tex_and_ooxml_bag_with_utf8`. | [ ] |
| **QG-05** | **Defensa contra Path Traversal y Zip Slip (`SEC-02`):** rechazo determinista de `../../evil.xml`, rutas absolutas y `\` en paquetes ZIP y en `\includegraphics{...}`. | P0.1 / P0.6 | `cargo test --workspace --test p0_foundation_e2e sec_rejects_zip_slip` y `sec_rejects_path_traversal_in_includegraphics`. | [ ] |
| **QG-06** | **Límites contra ZIP bombs, XML/BibTeX bombs y desbordamiento de pila (`SEC-03`, `SEC-04`):** constantes `MAX_*` centralizadas, ratio ZIP ≤ 100:1 y profundidad acotada `MAX_MATH_DEPTH`. | P0.1 / P0.6 | `cargo test --workspace --test p0_foundation_e2e sec_rejects_zip_bomb` y `sec_rejects_excessive_recursion_depth`. | [ ] |
| **QG-07** | **Prevención de Inyección LaTeX, XML y COM arbitrario (`SEC-05`, `SEC-06`, COM):** `emit_latex` escapa `\write18`/`\input` desde texto semántico; `OfficeComApp` es un enum cerrado (`Word`/`PowerPoint`). | P0.1 / P0.6 | `cargo test --workspace --test p0_foundation_e2e sec_neutralizes_latex_injection` y `sec_office_com_app_is_closed_enum`. | [ ] |
| **QG-08** | **Validación de geometría finita en `%PDF-1.7` (`SEC-07`):** `emit_pdf_1_7` rechaza `NaN`/`Infinity` con `PdfExportError::InvalidGeometry` y emite PDFs válidos con cabecera `%PDF-1.7` y `%%EOF`. | P0.1 / P0.6 | `cargo test --workspace --test p0_foundation_e2e e2e_pdf_export_rejects_non_finite_coordinates`. | [ ] |
| **QG-09** | **Escritura atómica y recuperación ante fallos `.bak`:** guardado mediante staging temporal + `fsync` + respaldo `.bak` + renombrado atómico, sin `.tmp` residuales y con restauración verificada. | P0.1 / P0.6 | `cargo test --workspace --test p0_foundation_e2e sec_atomic_write_and_bak_crash_recovery`. | [ ] |
| **QG-10** | **Frontera FFI endurecida (`SessionManager` real):** `texsync-ffi` delega a los crates reales, expone `close_session`, aplica `MAX_SESSIONS`, envuelve llamadas críticas con `catch_unwind` y reporta `LatencyStats` reales. | P0.3 / P0.6 | `cargo test --workspace --test p0_foundation_e2e session_manager_`. | [ ] |
| **QG-11** | **Recuperación sin regresiones desde `main` (`bf505a3`):** `texsync-pkg` (TinyTeX + SHA-256 + `pdfLaTeX` con `-no-shell-escape`), `SyncTeX`, `automerge` real sin duplicación y `tools/TeXSync.Tools` restaurados. | P0.4 | `dotnet run --project tools/TeXSync.Tools -- verify` y `cargo test --workspace`. | [ ] |
| **QG-12** | **UI Flutter honesta y sin fugas de memoria:** `TeXSyncShellV2` elimina 100 % de `demo*()` y `Random(42)`, muestra estado explícito cuando el puente está desconectado, soporta `SegmentedButton` + atajos y `DisplayListPainterV2` libera su caché de `TextPainter` en `dispose()`. | P0.5 / P0.6 | `cd ui && flutter analyze && flutter test test/p0_foundation_widget_test.dart`. | [ ] |
| **QG-13** | **Línea base de benchmarks Windows registrada (`main` vs `v4/p0-foundation`):** métricas reales de tamaño Release, Cold Start, RAM y latencia `criterion` sobre `benchmarks/corpus/thesis_sample.tex` documentadas sin cifras estimadas. | P0.6 | Seguir `tools/benchmarks/README_BENCHMARKS.md` y completar la tabla comparativa con datos medidos en Windows. | [ ] |

---

## Criterio de Salida (*Go / No-Go*) para Abrir Subramas `v4/viewer-*`

- **GO:** Los 13 criterios (`QG-01`..`QG-13`) están marcados en `[x]` con evidencia verificada en consola (0 fallos en `cargo test --workspace`, 0 fallos en `flutter test`, 0 hallazgos críticos/altos abiertos en seguridad y tabla de benchmarks Windows completa).
- **NO-GO:** Cualquier fallo en `QG-01`..`QG-12`, presencia de datos demo/telemetría simulada en UI o ausencia de evidencia en `QG-13` bloquea la apertura de `v4/viewer-latex`, `v4/viewer-pdf`, `v4/viewer-word` y `v4/viewer-powerpoint`.

---

## Registro de Aprobación

| Rol | Responsable | Fecha | Dictamen | Notas |
|---|---|---|---|---|
| Implementación y Tests | Codex | *Pendiente* | [ ] Aprobado | Commit SHA y resumen de `cargo test` / `flutter test` |
| Auditoría Independiente | Gemini | *Pendiente* | [ ] Aprobado | Revisión de seguridad, regresión y cumplimiento de los 13 criterios |
| Validación Windows y Producto | Alexis | *Pendiente* | [ ] Aprobado | Confirmación funcional y benchmarks reales en Windows |
