# TeXSync v4 — Informe Ejecutivo de Auditoría Técnica, Arquitectónica y Funcional

- **Fecha:** 2026-12-01
- **Rama auditada:** `v4/modular-core` (45 archivos, 17,942 líneas, 612.2 KB en código fuente)
- **Referencia comparativa:** `main` (`bf505a3`, Apache-2.0) y `feat/ux-ui-v3` (`f48b169`)
- **Modalidad:** Auditoría integral de **solo lectura** (ningún archivo fuente ni rama fue modificado).
- **Compilación nativa de referencia:** Se recomienda conservar la compilación nativa funcional existente de `main` como línea base de comparación hasta cerrar las fases de refactorización e integración FFI.

---

## 1. Veredicto Ejecutivo

`v4/modular-core` valida la dirección modular deseada (8 crates Rust 2024 + interfaz Flutter Material Design 3 con `0` bloques `unsafe`), **pero todavía no es un producto superior ni equivalente a `main`**. La auditoría línea por línea demostró tres realidades críticas que deben corregirse antes de abrir las subramas por visor:

1. **Fractura de IR ("Split-Brain IR") en Rust:** Existen **3 modelos de IR incompatibles** dentro del mismo workspace (`texsync-ir`, `texsync-layout` y `texsync-ooxml`). Además, `texsync-ffi` no enlaza `texsync-ir`, `texsync-latex`, `texsync-math`, `texsync-ooxml` ni usa `texsync-bib`; en su lugar ejecuta parsers y exportadores mínimos inline de juguete.
2. **Interfaz Flutter 100 % desconectada de Rust (modo demo):** De los **109 controles** auditados en `ui/lib/`, solo **1 (0.9 %)** interactúa con el SO (`Clipboard.setData`), **63 (57.8 %)** mutan estado local en RAM y **45 (41.3 %)** son simulados o estado muerto (incluyendo telemetría fabricada con `math.Random(42)` y DOI falso). Faltan `lib/bridge/` (FRB) y los runners `windows/`, `linux/`, `macos/`.
3. **Regresiones reales frente a `main` (`bf505a3`):** Aún faltan por recuperar desde `main`: `texsync-pkg` (instalador TinyTeX + SHA-256 + `pdfLaTeX`), `SyncTeX`, `automerge` real (`word_authoring.rs`), `harfrust` + `read_fonts` activos por defecto (`pdf.rs`), soporte ZIP **Deflate (método 8)** + `roxmltree` para abrir `.docx`/`.pptx` reales, `catch_unwind`, `tools/TeXSync.Tools` y `docs/specs/00..04`.

### Qué SÍ aporta valor real en `v4/modular-core` y debe conservarse
- **`texsync-math` (Funcional, 9 tests):** 14 variantes `MathAst`, `OpaqueTex` sin pérdida y conversión bidireccional `LaTeX <-> OMML` (supera ampliamente al `math.rs` de 5 variantes de `main`).
- **Esquema canónico `texsync-ir`:** `RawTex`, `OoxmlBag`, `SpanAnchor` y `EmbeddedIrManifest`.
- **Emisor lossless `texsync-latex`:** Round-trip preservando `tikzpicture`, macros de preámbulo y Beamer.
- **`texsync-bib`:** Parser BibTeX puro, APA/IEEE y campos Word/Zotero CSL.
- **`texsync-sync`:** Transacciones atómicas con rollback y pilas `undo()`/`redo()`.
- **Diseño visual Material Design 3 (`ui/lib/`):** Estructura de carcasa, 4 pestañas laterales (`Archivos | Esquema | Citas | Flujos`), `DisplayListPainter` y diálogos listos para conectar una vez depurados los estados simulados.

---

## 2. Resumen de las 14 Áreas Auditadas

| Área | Estado Global | Hallazgo Principal | Documento Detallado |
|---|---|---|---|
| **Arquitectura** | Crítico (P0) | 3 IR incompatibles (`texsync-ir`, `texsync-layout`, `texsync-ooxml`); `texsync-ffi` aislado de 5 crates. | [`ARCHITECTURE_REVIEW.md`](ARCHITECTURE_REVIEW.md) |
| **Rust Core** | Parcial / Mixto | `0` bloques `unsafe`; 4 `.unwrap()` en `latex_parser.rs`; error de compilación `E0599` bajo `--features harfrust-shaping`. | [`ARCHITECTURE_REVIEW.md`](ARCHITECTURE_REVIEW.md) |
| **Flutter** | Simulada | 100 % en modo demo (`DisplayListDto.demo*`), sin runners desktop (`windows/`/`linux/`/`macos/`), APIs de Flutter 3.35+ con `pubspec` en `>=3.24.0`. | [`ARCHITECTURE_REVIEW.md`](ARCHITECTURE_REVIEW.md) |
| **FFI** | Defectuosa | Sin `frb_generated.*`, desfase FRB `2.9` (Rust) vs `^2.6.0` (Dart), sin `catch_unwind` ni `close_session`. | [`ARCHITECTURE_REVIEW.md`](ARCHITECTURE_REVIEW.md) |
| **Funcionalidad** | Parcial / Regresión | Solo `texsync-math` es **Funcional** completo; DOCX/PPTX/FFI son **Defectuosas**; los 4 visores UI son **Simulados**. | [`FEATURE_MATRIX.md`](FEATURE_MATRIX.md) |
| **Dependencias** | Crítico (P0) | 0 dependencias externas activas por defecto; `ooxmlsdk` y `tex2word-math` son features vacías; falta `zip` (Deflate) y `flutter_localizations`. | [`DEPENDENCY_AUDIT.md`](DEPENDENCY_AUDIT.md) |
| **Rendimiento** | Alto riesgo (P1) | `incremental.rs` re-parsea todo ($O(N + M^2)$); `wrap_text` es $O(W^2 \cdot L)$; `TextPainter` sin caché ni `.dispose()`. | [`PERFORMANCE_BASELINE.md`](PERFORMANCE_BASELINE.md) |
| **Almacenamiento** | Medido (código) / Pendiente (Release) | Código fuente `v4_build`: **612.2 KB** (17,942 L). Binarios Release y RAM requieren medición nativa en Windows. | [`PERFORMANCE_BASELINE.md`](PERFORMANCE_BASELINE.md) |
| **Compatibilidad** | Bloqueado en Office | Lector ZIP Store-only rechaza `.docx`/`.pptx` reales (Deflate método 8); PDF Base-14 corrompe Unicode (`á`, `ñ`, `∑`). | [`PERFORMANCE_BASELINE.md`](PERFORMANCE_BASELINE.md) |
| **Seguridad** | Crítico (P0) | Pánico determinista UTF-8 (`scan += 1`) en `texsync-ooxml`; 0 límites `MAX_*`/profundidad; Zip Slip; inyección LaTeX/XML. | [`SECURITY_REVIEW.md`](SECURITY_REVIEW.md) |
| **Pruebas** | Insuficiente | 38 `#[test]` en Rust (varios intra-silo buenos, 0 E2E completos, 0 con Office real); **0 pruebas** en Flutter (`test/` inexistente). | [`TECHNICAL_DEBT.md`](TECHNICAL_DEBT.md) |
| **GitHub** | Ordenable | `main` (`bf505a3`) estable; `feat/ux-ui-v3` sobrecargada (+10k L de `NativePreview`); `v4/modular-core` lista para refactor antes de subramas. | [`ARCHITECTURE_REVIEW.md`](ARCHITECTURE_REVIEW.md) |
| **Internacionalización** | No implementada | 0 % i18n: **226 cadenas UI hardcodeadas** en español (+49 textos demo) y 23 mezclas español/inglés; sin `l10n.yaml` ni `.arb`. | [`TECHNICAL_DEBT.md`](TECHNICAL_DEBT.md) |
| **Experiencia de usuario** | Simulada / Parcial | 0 `Shortcuts` (aunque tooltips prometen `Ctrl+B/I/U`), 0 `Semantics`, 0 `FocusNode`, riesgos de overflow <1024 px. | [`TECHNICAL_DEBT.md`](TECHNICAL_DEBT.md) |

---

## 3. Comparación Directa: `main` vs `v4/modular-core`

| Criterio | `main` (`bf505a3`) | `v4/modular-core` (actual) | Diagnóstico |
|---|---|---|---|
| **Funciones disponibles** | TinyTeX `.exe` + SHA-256, `pdfLaTeX`, `harfrust`/`read_fonts`, `automerge` real, `SyncTeX`, `ZipArchive` (Deflate) + `roxmltree`, FFI C ABI + FlatBuffers, app WinUI 3 compilable. | `texsync-math` completo (14 nodos + OMML), esquema `RawTex`/`OoxmlBag`, emisor LaTeX lossless, `texsync-bib` APA/IEEE/Zotero, `SyncEngine` undo/redo, prototipo visual Flutter M3. | Complementarios: v4 no supera aún a `main` hasta recuperar 5 módulos clave y unificar el IR. |
| **Funciones perdidas** | Referencia | `texsync-pkg`, `SyncTeX`, `automerge` real, `harfrust` activo, ZIP Deflate, `catch_unwind`, `tools/TeXSync.Tools`, app desktop compilable. | **8 regresiones confirmadas** que deben recuperarse antes de cualquier merge. |
| **Funciones nuevas** | Referencia | `texsync-math` bidireccional, `RawTex`/`OoxmlBag`/`EmbeddedIrManifest`, `texsync-bib` Zotero/APA/IEEE, `DisplayList` + PDF 1.7 base, UI Material 3 multiplataforma. | Alto valor estratégico una vez integradas. |
| **Dependencias directas/transitivas** | Workspace Rust (6 crates con `automerge`, `harfrust`, `read-fonts`, `zip`, `roxmltree`) + .NET 10 WinUI 3 / Win2D. | Rust: 0 externas activas por defecto (opcionales incompletas). Flutter: 2 directas (`material_symbols_icons`, `flutter_rust_bridge` muerta). | Ver [`DEPENDENCY_AUDIT.md`](DEPENDENCY_AUDIT.md). |
| **Tamaño compilación Release** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* (código fuente: 612.2 KB) | Ejecutar protocolo de [`PERFORMANCE_BASELINE.md`](PERFORMANCE_BASELINE.md). |
| **Consumo de memoria / Rendimiento** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* (cuellos de botella $O(M^2)$ y $O(W^2 \cdot L)$ detectados estáticamente) | Corregir complejidad antes del benchmark comparativo. |
| **Mantenibilidad** | Media (acoplado a Windows/WinUI 3 + deuda en `feat/ux-ui-v3`). | Alta potencialmente (2 lenguajes: Rust + Dart), pero **baja hoy** mientras exista el Split-Brain IR. | Mejorará drásticamente tras Fase 4 (refactorización). |

---

## 4. Índice de Entregables en `docs/audit/`

1. [`AUDIT_REPORT.md`](AUDIT_REPORT.md) — Resumen ejecutivo y veredicto comparativo.
2. [`ARCHITECTURE_REVIEW.md`](ARCHITECTURE_REVIEW.md) — Arquitectura Rust Core, Flutter, FFI, Split-Brain IR y GitHub.
3. [`FEATURE_MATRIX.md`](FEATURE_MATRIX.md) — Inventario funcional en 5 niveles, regresiones y plan de recuperación desde `main`.
4. [`DEPENDENCY_AUDIT.md`](DEPENDENCY_AUDIT.md) — Auditoría de `Cargo.toml` y `pubspec.yaml`, versiones y licencias Apache-2.0.
5. [`PERFORMANCE_BASELINE.md`](PERFORMANCE_BASELINE.md) — Complejidad algorítmica, tamaños medidos, compatibilidad y protocolo reproducible en Windows.
6. [`SECURITY_REVIEW.md`](SECURITY_REVIEW.md) — Hallazgos `SEC-01`..`SEC-07`, ejecución externa (TinyTeX/COM/`chktex`) y seguridad FFI.
7. [`TECHNICAL_DEBT.md`](TECHNICAL_DEBT.md) — Registro P0/P1/P2, duplicación, auditoría de los 38 tests, UX, accesibilidad e i18n.
8. [`DEVELOPMENT_ROADMAP.md`](DEVELOPMENT_ROADMAP.md) — Plan secuencial en 8 pasos hasta MVP LaTeX, expansión Office y distribución.
