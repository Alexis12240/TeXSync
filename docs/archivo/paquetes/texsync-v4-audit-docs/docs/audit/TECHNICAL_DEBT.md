# Registro de Deuda Técnica, Pruebas, UX e Internacionalización — TeXSync v4

## 1. Deuda Técnica Priorizada (P0 / P1 / P2)

### 4.1 Inventario Priorizado de Deuda Técnica

| Prioridad | Categoría | Descripción Exacta de la Deuda | Archivos Afectados |
|---|---|---|---|
| **P0** | Arquitectura | **3 modelos de IR incompatibles:** `texsync-ir::IrDocument`, `texsync-layout::IrDocument` y `texsync-ooxml::{DocumentIr, PresentationIr}` duplican tipos incompatibles sin adaptadores unificados. | `texsync-ir/src/schema.rs`, `texsync-layout/src/page_engine.rs`, `texsync-ooxml/src/lib.rs` |
| **P0** | Integración | **`texsync-ffi` aislado del núcleo real:** no depende de `texsync-ir`, `texsync-latex`, `texsync-math` ni `texsync-ooxml`; reimplementa parsers LaTeX y escritores `.docx`/`.pptx`/ZIP mínimos. | `texsync-ffi/Cargo.toml`, `texsync-ffi/src/api.rs` |
| **P0** | Seguridad/Bug | **Pánico UTF-8 (`scan += 1`) y ZIP Store-only** en `texsync-ooxml`; ausencia total de límites `MAX_*` y validación path traversal. | `texsync-ooxml/src/{lib,docx_codec,pptx_codec}.rs`, `texsync-math/src/{latex_parser,omml}.rs`, `texsync-bib/src/lib.rs` |
| **P0** | Integración UI | **UI Flutter desconectada de Rust FFI:** los 4 visores consumen `DisplayListDto.demo*()` locales; no existen bindings FRB ni runners `windows/`/`macos/`/`linux/`; desfase FRB `2.9` vs `^2.6.0`. | `ui/pubspec.yaml`, `core/Cargo.toml`, `ui/lib/**` |
| **P1** | Rendimiento | **Cuellos de botella cuadráticos y sin caché:** `incremental.rs` ($O(N + M^2)$ + full re-parse), `page_engine.rs` ($O(W^2 \cdot L)$ + `ShaperData` sin caché), `texsync-sync` (clonado completo por edición), `display_list_painter.dart` (`TextPainter` sin caché/dispose + hover acoplado). | `incremental.rs`, `page_engine.rs`, `texsync-sync/src/lib.rs`, `display_list_painter.dart` |
| **P1** | Duplicación | **3 escapers XML y 2 escritores ZIP duplicados** con comportamientos divergentes; 2 implementaciones de `fnv1a_hex` y `EmbeddedIrManifest` (`texsync-ir` vs `texsync-ooxml`). | `texsync-ffi/src/api.rs`, `texsync-ooxml/src/{lib,manifest}.rs`, `texsync-math/src/omml.rs`, `texsync-ir/src/schema.rs` |
| **P2** | Gobernanza | **Lints y versiones inconsistentes:** 4 crates no heredan `[lints] workspace = true` ni `version.workspace = true`; features `ooxmlsdk` y `tex2word-math` son etiquetas vacías; `texsync-pkg` mencionado en `ADR-0024` aún no existe. | `core/crates/{texsync-ir,texsync-latex,texsync-math,texsync-ooxml}/Cargo.toml` |

---

---

## 2. Auditoría de Pruebas Existentes (38 Rust / 0 Flutter)

## 5. Auditoría de los 38 `#[test]` Existentes

El workspace contiene exactamente **38 funciones `#[test]`**: **36 activas** con features por defecto y **2 condicionadas a features** (`tex2word-math` y `ooxmlsdk`).

### 5.1 Clasificación por Calidad y Profundidad

| Crate | Archivo | Test | Líneas / Asserts | Clasificación | Evaluación Técnica |
|---|---|---|---:|---|---|
| `texsync-bib` | `src/lib.rs:777` | `parses_bibtex_with_macros_concatenation_and_braces` | 19L / 7 | **Real (unit)** | Prueba `@string`, `#`, llaves anidadas y limpieza de texto. |
| `texsync-bib` | `src/lib.rs:797` | `formats_apa_and_ieee_references` | 15L / 6 | **Real (unit)** | Verifica salidas APA e IEEE con varios autores y DOI. |
| `texsync-bib` | `src/lib.rs:813` | `generates_word_and_zotero_citation_fields` | 11L / 4 | **Real (unit)** | Valida campos `CITATION` de Word y JSON CSL de Zotero. |
| `texsync-ffi` | `src/api.rs:924` | `full_ffi_session_lifecycle_and_exports` | 47L / 11 | **Insuficiente (engañoso)** | Solo comprueba magic bytes `%PDF-1.7\n` y `PK\x03\x04` para DOCX/PPTX; **nunca valida el contenido XML/OMML** ni ejerce `texsync-latex`, `texsync-math`, `texsync-ooxml` ni `texsync-bib`. |
| `texsync-ir` | `src/automerge_bridge.rs:558` | `apply_format_mark_splits_text_run_into_three_segments` | 38L / 9 | **Real (unit)** | Verifica partición de `TextRun` en 3 segmentos con estilos. |
| `texsync-ir` | `src/automerge_bridge.rs:597` | `apply_format_mark_works_inside_slide_frame_and_coalesces_runs` | 51L / 3 | **Real (unit)** | Valida recursión en `SlideFrame` y coalescencia de runs. |
| `texsync-ir` | `src/automerge_bridge.rs:649` | `apply_format_mark_rejects_invalid_ranges_and_missing_nodes` | 20L / 2 | **Real (unit)** | Verifica errores de rango inválido y nodo inexistente. |
| `texsync-ir` | `src/automerge_bridge.rs:670` | `cursor_anchor_remaps_across_insertions_and_deletions` | 20L / 5 | **Real (unit)** | Valida remapeo de cursores con bias `Before`/`After`. |
| `texsync-ir` | `src/automerge_bridge.rs:691` | `reconcile_manifest_tracks_added_modified_removed_and_heads` | 39L / 9 | **Real (unit)** | Prueba diff de manifiesto (agregado/modificado/eliminado/heads). |
| `texsync-ir` | `src/lib.rs:36` | `document_manifest_json_contains_core_metadata` | 15L / 4 | **Trivial** | Solo busca substrings en JSON manual; no parsea el JSON. |
| `texsync-ir` | `src/lib.rs:52` | `ooxml_bag_preserves_properties_and_relationships` | 17L / 4 | **Trivial** | Prueba getters/setters básicos de `BTreeMap` en `OoxmlBag`. |
| `texsync-latex` | `src/emitter.rs:375` | `round_trip_preserves_raw_tex_macros_and_tikz_intact` | 59L / 10 | **Real (E2E intra-silo)** | Excelente test: parsea TikZ/macros custom, emite y re-parsea sin pérdida. |
| `texsync-latex` | `src/emitter.rs:435` | `round_trip_beamer_after_incremental_edit` | 23L / 4 | **Real (E2E intra-silo)** | Valida edición + re-emisión en documento Beamer. |
| `texsync-latex` | `src/incremental.rs:1411` | `parses_beamer_frames_math_figures_citations_and_raw_tex` | 40L / 10 | **Real (unit)** | Cubre frames, math, figuras, citas y `RawTex`. |
| `texsync-latex` | `src/incremental.rs:1452` | `incremental_edit_updates_only_changed_section_and_preserves_untouched_id` | 20L / 4 | **Parcial** | Solo verifica que una edición de 1 sección conserva el ID de otra; no prueba inserciones al inicio (donde `diff_documents` falla) ni hijos anidados. |
| `texsync-layout` | `src/display_list.rs:412` | `page_geometries_match_standard_dimensions` | 21L / 11 | **Trivial** | Verifica constantes de dimensiones A4/Letter/16:9. |
| `texsync-layout` | `src/display_list.rs:434` | `hit_test_respects_z_order_and_bounds` | 32L / 4 | **Real (unit)** | Verifica hit-testing y orden Z entre 2 rectángulos. |
| `texsync-layout` | `src/lib.rs:29` | `end_to_end_layout_hit_test_and_pdf_export` | 46L / 6 | **Real (E2E intra-silo)** | Ejecuta `IrDocument` (de layout) → `DisplayList` → `hit_test` → PDF 1.7. |
| `texsync-layout` | `src/page_engine.rs:761` | `paginates_long_word_document_automatically` | 16L / 1 | **Parcial** | Solo aserta `page_count() >= 2`; no verifica que no haya desbordamiento ni pérdida de texto. |
| `texsync-layout` | `src/page_engine.rs:778` | `handles_powerpoint_slide_breaks_and_geometry` | 21L / 5 | **Real (unit)** | Verifica `SlideBreak` y geometría 16:9. |
| `texsync-layout` | `src/page_engine.rs:800` | `harfrust_adapter_shapes_deterministically_offline` | 7L / 2 | **Trivial** | Solo ejercita el fallback de métricas falsas (`FallbackMetricsShaper`), nunca `harfrust` real. |
| `texsync-layout` | `src/pdf_export.rs:460` | `emits_valid_pdf_1_7_structure_and_xref` | 29L / 6 | **Real (unit)** | Verifica encabezado, escape de paréntesis, tabla `xref` y `%%EOF` (solo ASCII). |
| `texsync-layout` | `src/pdf_export.rs:490` | `rejects_empty_display_list_and_reports_host_backends` | 35L / 3 | **Trivial** | Confirma que documento vacío y los 2 backends stub retornan `Err`. |
| `texsync-math` | `src/lib.rs:113` | `round_trip_quadratic_formula` | 11L / 6 | **Real (E2E math)** | LaTeX → AST → OMML → AST → LaTeX en fórmula cuadrática. |
| `texsync-math` | `src/lib.rs:125` | `round_trip_nth_root_and_sub_sup` | 9L / 4 | **Real (E2E math)** | Round-trip de raíces enésimas y sub/superíndices. |
| `texsync-math` | `src/lib.rs:135` | `round_trip_nary_sum_and_integral` | 16L / 8 | **Real (E2E math)** | Round-trip de sumatorias e integrales con límites. |
| `texsync-math` | `src/lib.rs:152` | `round_trip_delimited_and_matrix` | 10L / 5 | **Real (E2E math)** | Round-trip de delimitadores y matrices (`pmatrix`). |
| `texsync-math` | `src/lib.rs:163` | `round_trip_cases_and_text` | 9L / 4 | **Real (E2E math)** | Round-trip de `\begin{cases}` y `\text{...}`. |
| `texsync-math` | `src/lib.rs:173` | `round_trip_accents_and_greek` | 10L / 5 | **Real (E2E math)** | Round-trip de acentos (`\hat`, `\vec`) y letras griegas. |
| `texsync-math` | `src/lib.rs:184` | `preserves_unknown_macros_in_opaque_tex_without_failing` | 11L / 6 | **Real (E2E math)** | Verifica preservación sin pérdida en `OpaqueTex` vía `texsync:opaque`. |
| `texsync-math` | `src/lib.rs:196` | `omml_para_round_trip` | 8L / 2 | **Real (unit)** | Round-trip de `<m:oMathPara>`. |
| `texsync-math` | `src/lib.rs:206` | `tex2word_adapter_round_trip` *(solo `--features tex2word-math`)* | 9L / 1 | **Trivial** | Solo prueba `BuiltinTex2WordFallback` contra sí mismo. |
| `texsync-ooxml` | `src/docx_codec.rs:682` | `docx_round_trip_and_reconciliation` | 94L / 11 | **Real (E2E intra-silo)** | Encode → ZIP (Store) → Decode → Reconcile preservando partes intactas y OMML. |
| `texsync-ooxml` | `src/lib.rs:675` | `lazy_package_reuses_untouched_parts_without_loading` *(solo `--features ooxmlsdk`)* | 24L / 6 | **Real (unit)** | Verifica carga perezosa y reúso byte-a-byte en ZIP Store. |
| `texsync-ooxml` | `src/manifest.rs:520` | `manifest_json_round_trip_and_reconcile` | 63L / 6 | **Real (unit)** | Round-trip del parser JSON manual y reconciliación de nodos. |
| `texsync-ooxml` | `src/pptx_codec.rs:684` | `pptx_beamer_16_9_round_trip_and_reconciliation` | 86L / 14 | **Real (E2E intra-silo)** | Encode → ZIP → Decode → Reconcile de presentación Beamer 16:9 con notas y math. |
| `texsync-sync` | `src/lib.rs:383` | `supports_undo_and_redo_across_all_command_variants` | 98L / 9 | **Real (unit)** | Cubre las 5 variantes de `IrCommand`, undo completo y redo completo. |
| `texsync-sync` | `src/lib.rs:482` | `rolls_back_entire_transaction_when_later_command_fails` | 28L / 4 | **Real (unit)** | Verifica atomicidad ante fallo parcial en lote de comandos. |

### 5.2 Resumen de Brechas de Pruebas

- **Cero pruebas E2E reales del pipeline completo:** Ningún test toma un `.tex` real, lo parsea con `texsync-latex`, lo edita con `texsync-sync`, lo maqueta con `texsync-layout`, exporta `.docx`/`.pptx` con `texsync-ooxml` + `texsync-math` + `texsync-bib` y lo vuelve a importar.
- **Cero pruebas de interoperabilidad real OOXML:** Todos los tests de `texsync-ooxml` leen únicamente ZIPs sin comprimir (método 0) generados por el propio crate.
- **Cero pruebas de UTF-8 multi-byte en PDF / límites de texto / fuzzing de recursión.**
- **Cero pruebas que compilen o ejerciten `harfrust`, `automerge`, `tree-sitter` o `flutter_rust_bridge` reales.**

---

- **Pruebas en Flutter (`ui/test/`):** **0 pruebas** (la carpeta `test/` no existe). Se requieren pruebas de widgets para `TeXSyncShell`, `DisplayListPainter`, `CitationDialog` y pruebas de integración FFI.

---

## 3. Deuda de Experiencia de Usuario (UX) y Accesibilidad (a11y)

## 3. Experiencia de Usuario (UX) y Accesibilidad (a11y)

| Dimensión | Conteo Real en Código | Evidencia y Hallazgos Críticos |
| :--- | :---: | :--- |
| **Atajos de teclado (`Shortcuts`, `CallbackShortcuts`, `SingleActivator`, `LogicalKeyboardKey`)** | **0** | Ningún atajo implementado en toda la app. Crítico: `word_viewer.dart` (L185, L194, L203) anuncia `Ctrl+B`, `Ctrl+I`, `Ctrl+U` en sus tooltips, pero **no funcionan**. Tampoco hay `Ctrl+S`, `Ctrl+Z`, `Ctrl+Y`, `Ctrl++`/`Ctrl+-` ni cambio de visor por teclado. |
| **Gestión de foco (`Focus`, `FocusNode`, `FocusScope`, `KeyboardListener`)** | **0** | Sin manejo explícito de foco para navegación por teclado en escritorio, ni captura de `Tab` en el editor LaTeX (pulsar `Tab` en el `TextField` saca el foco del editor en lugar de indentar). |
| **Accesibilidad (`Semantics`, `MergeSemantics`, `ExcludeSemantics`, `semanticsLabel`)** | **0** | El lienzo `DisplayPageCanvas` (`CustomPaint`) es completamente opaco para lectores de pantalla. El botón `InkWell` de Configuración en la barra de estado (`texsync_shell.dart:551`) y las miniaturas de PowerPoint (`powerpoint_viewer.dart:270`) carecen de etiquetas semánticas y roles explícitos. |
| **Tooltips (`Tooltip` / `tooltip:`)** | **24** | Distribuidos en: `word_viewer.dart` (10), `pdf_viewer.dart` (5), `texsync_shell.dart` (4), `powerpoint_viewer.dart` (3), `latex_viewer.dart` (2). **0 tooltips** en `citation_dialog.dart` y `settings_dialog.dart`. |
| **Responsive / Adaptabilidad en escritorio (`LayoutBuilder`, `MediaQuery`, `Wrap`)** | **1 (`Wrap`)** | **0 usos de `LayoutBuilder` o `MediaQuery`** en todo el proyecto. Riesgos concretos de `RenderFlex overflow` en ventanas medianas/pequeñas (< 1024 px):<br>• `texsync_shell.dart` L209: `Row` superior con título + chip + `SegmentedButton` de 4 visores + 3 botones sin scroll ni colapso.<br>• `latex_viewer.dart` L125: barra superior `Row` con 6 botones/chips + contador sin `SingleChildScrollView`.<br>• `pdf_viewer.dart` L61: barra superior `Row` con `Dropdown` de 230 px + paginación + zoom + chips sin scroll.<br>• `citation_dialog.dart` L188 (`width: 720, height: 480`) y `settings_dialog.dart` L130 (`width: 660, height: 440`): tamaños fijos absolutos que desbordan en pantallas compactas o escalado DPI alto.<br>• `word_viewer.dart` L110 y `powerpoint_viewer.dart` L215 sí envuelven la barra de herramientas de la cinta en `SingleChildScrollView(scrollDirection: Axis.horizontal)`, pero **no** la fila de pestañas/zoom superior. |
| **Manejo de errores (`try`/`catch`, `FlutterError`, `ErrorWidget`, `SnackBar`)** | **0** | No existe ni un solo bloque `try/catch`, ni manejo de errores de inicialización, ni `SnackBar` de retroalimentación (p. ej., al copiar cita al portapapeles o al intentar importar un BibTeX malformado), ni estados de carga/error/vacío para operaciones FFI o de archivo. |

**Defectos adicionales de UX en escritorio:**
- En `latex_viewer.dart` (L202–241), la altura fija de línea del gutter (`height: 13.0 * 1.5`) asume que ninguna línea se envuelve; en cuanto una línea larga hace wrap en el `TextField`, **la numeración de líneas se desincroniza por completo**.
- En `word_viewer.dart` (L129) y `pdf_viewer.dart` (L193), el lienzo solo tiene `SingleChildScrollView` vertical; al hacer zoom al 200%, el contenido horizontal se recorta sin scroll horizontal (a diferencia de `powerpoint_viewer.dart` L339–342 que sí anida scroll horizontal).
- No hay zoom con `Ctrl + Rueda del ratón` ni paneo con ratón en ningún visor.

---

---

## 4. Deuda de Internacionalización (i18n)

## 4. Internacionalización (i18n)

### Estado Actual
**Soporte de internacionalización: 0% (inexistente).**

- `pubspec.yaml` no incluye `flutter_localizations` (`sdk: flutter`) ni `intl`, ni `generate: true`.
- No existe `l10n.yaml` ni ningún archivo `.arb` en el proyecto.
- `lib/main.dart` no configura `localizationsDelegates` ni `supportedLocales` en `MaterialApp` (L45–57).

### Conteo de Cadenas Hardcodeadas por Archivo

| Archivo | Cadenas UI Hardcodeadas (visibles al usuario) | Literales totales con letras (incl. IDs/fuentes/demo) |
| :--- | ---: | ---: |
| `lib/shell/texsync_shell.dart` | 55 *(excl. `_defaultLatexSource`)* | 74 |
| `lib/dialogs/citation_dialog.dart` | 40 | 58 |
| `lib/viewers/word/word_viewer.dart` | 40 | 47 |
| `lib/viewers/powerpoint/powerpoint_viewer.dart` | 36 | 44 |
| `lib/dialogs/settings_dialog.dart` | 25 | 34 |
| `lib/viewers/pdf/pdf_viewer.dart` | 15 | 17 |
| `lib/viewers/latex/latex_viewer.dart` | 14 | 14 |
| `lib/canvas/display_list_painter.dart` | 1 (`'Figura'`) | 5 |
| `lib/main.dart` | 0 *(solo título `'TeXSync v4'`)* | 1 |
| `lib/theme/m3_theme.dart` | 0 *(solo nombres de fuente)* | 5 |
| `lib/models/display_list.dart` | 49 *(campos `text`, `title`, `speakerNotes` demo)* | 167 |
| **Total** | **226 cadenas UI (+ 49 textos demo)** | **466** |

### Mezcla de Idiomas Detectada
El idioma base hardcodeado es **español**, pero existen **23 cadenas con mezcla español/inglés o anglicismos directos en la UI visible**:
- **Mezcla en etiquetas de interfaz:** `'Carta (US Letter)'` (`word_viewer.dart:277`), `'Tarjeta / Callout'` (`powerpoint_viewer.dart:480`), `'Office Fiel (DisplayList)'` (`pdf_viewer.dart:10`), `'Vista previa DisplayList en vivo'` (`latex_viewer.dart:299`), `'CrossRef / DOI Metadata'` (`citation_dialog.dart:157`).
- **Términos técnicos de arquitectura expuestos al usuario final:** `'DisplayList actualizado...'` (`texsync_shell.dart:486`), `'Tabla 3×3 añadida al DisplayList.'` (`word_viewer.dart:247`), `'Formato Negrita actualizado en IR OOXML.'` (`word_viewer.dart:189`).
- **Títulos y editoriales bibliográficas en inglés hardcodeadas:** 8 cadenas en `citation_dialog.dart:72–97` y 3 en `texsync_shell.dart:92–94`.
- Además, al no declarar `flutter_localizations`, los widgets nativos de Material (menús contextuales de copiar/pegar en `TextField`, botones por defecto de accesibilidad) se renderizan en **inglés**, chocando con el resto de la UI en español.

---
