# Revisión Arquitectónica — TeXSync v4 (`v4/modular-core`)

Cubre **Arquitectura, Rust Core, Flutter, FFI y estructura GitHub** bajo inspección estática de solo lectura.

## 1. Coherencia y Compilabilidad Cruzada entre Crates (CRÍTICO)

### 1.1 Matriz de Dependencias Internas Reales

| Crate | Versión (`Cargo.toml`) | Hereda `workspace.lints` | Depende realmente de (crates internos) | Crates que lo importan en `.rs` |
|---|---|---|---|---|
| `texsync-ir` | `"0.4.0"` (hardcoded) | **NO** | *(ninguno)* | `texsync-latex` |
| `texsync-latex` | `"0.4.0"` (hardcoded) | **NO** | `texsync-ir` | *(ninguno)* |
| `texsync-math` | `"4.0.0-alpha.1"` (hardcoded) | **NO** | *(ninguno)* | `texsync-ooxml` |
| `texsync-ooxml` | `"4.0.0-alpha.1"` (hardcoded) | **NO** | `texsync-math` | *(ninguno)* |
| `texsync-bib` | `workspace = true` | SÍ | *(ninguno)* | *(ninguno — huérfano)* |
| `texsync-layout` | `workspace = true` | SÍ | `texsync-ir` *(opcional, feature `workspace-ir` **sin uso**)* | `texsync-sync`, `texsync-ffi` |
| `texsync-sync` | `workspace = true` | SÍ | `texsync-layout` | `texsync-ffi` |
| `texsync-ffi` | `workspace = true` | SÍ | `texsync-layout`, `texsync-sync`, `texsync-bib` *(sin uso)* | *(ninguno — fachada)* |

### 1.2 Tipos Duplicados e Incompatibilidades Estructurales (Split-Brain IR)

Existen **6 tipos públicos con el mismo nombre** definidos de forma incompatible en distintos crates, imposibilitando conectar los crates sin una reescritura de adaptadores o consolidación de esquema:

| Tipo | Definición A | Definición B | Incompatibilidades exactas |
|---|---|---|---|
| `IrDocument` | `crates/texsync-ir/src/schema.rs:727` | `crates/texsync-layout/src/page_engine.rs:108` | **A:** `id: String`, `mode: DocumentMode`, `class_options`, `title: Option<String>`, `author`, `date`, `preamble: Vec<RawTex>`, `nodes`, `ooxml_bag`, `manifest`.<br>**B:** `title: String`, `geometry: PageGeometry`, `nodes`, `revision: u64`, `next_node_id: u64` (privado). Sin `mode`, sin `preamble`, sin `ooxml_bag`, sin `manifest`. |
| `IrNode` | `crates/texsync-ir/src/schema.rs:383` | `crates/texsync-layout/src/page_engine.rs:99` | **A:** `id: String`, `kind`, `span: Option<SpanAnchor>`, `ooxml_bag: OoxmlBag`, `raw_fallback: Option<RawTex>`.<br>**B:** `id: NodeId(u64)`, `kind`, `span: SourceSpan { start, end }` (no opcional). Sin `ooxml_bag` ni `raw_fallback`. |
| `IrNodeKind` | `crates/texsync-ir/src/schema.rs:282` | `crates/texsync-layout/src/page_engine.rs:59` | **A (10 variantes):** `Heading { level, title, numbered, label }`, `SlideFrame { title, subtitle, options, children }`, `Paragraph { children }`, `TextRun { text, style }`, `MathInline { tex, omml }`, `MathBlock { tex, numbered, environment, label, omml }`, `Figure { path, options, caption, label, width_emu, height_emu }`, `Table { caption, label, column_spec, headers, rows }`, `Citation { keys: Vec<String>, prenote, postnote, command }`, `RawTex(RawTex)`.<br>**B (9 variantes):** `Heading { level, text }`, `Paragraph { text, style }`, `MathBlock { latex, display_mode }`, `Figure { asset_uri, caption, width_pt, height_pt, anchor }`, `SvgGraphic`, `HorizontalRule`, `SlideBreak`, `Citation { key: String, formatted }`, `Table { headers, rows }`. **Faltan `SlideFrame`, `TextRun`, `MathInline`, `RawTex`**; unidades mezcladas (`width_emu: Option<u64>` vs `width_pt: f32`). |
| `TextStyle` | `crates/texsync-ir/src/schema.rs:245` | `crates/texsync-layout/src/page_engine.rs:24` | **A:** `bold`, `italic`, `underline`, `monospace`, `strikethrough`, `color_hex: Option<String>`, `font_family: Option<String>`, `font_size_tenths_pt: Option<u16>` (deriva `Eq`, `Hash`).<br>**B:** `font_family: String`, `font_size_pt: f32`, `bold`, `italic`, `color: ColorRgba` (solo `PartialEq`; faltan `underline`, `monospace`, `strikethrough`). |
| `OoxmlBag` | `crates/texsync-ir/src/schema.rs:199` | `crates/texsync-ooxml/src/lib.rs:84` | **A:** `part_uri: Option<String>`, `xml_fragments: Vec<String>`, `properties: BTreeMap<String, String>`, `relationships: BTreeMap<String, String>`.<br>**B:** `raw_fragments: Vec<String>`, `preserved_parts: BTreeMap<String, Vec<u8>>`. Campos completamente distintos. |
| `EmbeddedIrManifest` | `crates/texsync-ir/src/schema.rs:616` | `crates/texsync-ooxml/src/manifest.rs:32` | **A:** `schema_version`, `document_id`, `revision`, `source_hash`, `mode: DocumentMode`, `node_fingerprints: BTreeMap<String, String>`, `automerge_heads: Vec<String>`.<br>**B:** `schema_version`, `format: OoxmlFormat`, `ir_revision`, `document_hash`, `nodes: Vec<NodeFingerprint>`, `preserved_bag_parts: Vec<String>`. Sin `document_id` ni `automerge_heads`; distinto formato JSON. |

Adicionalmente, `texsync-ooxml/src/lib.rs` introduce un **tercer modelo IR completo** (`DocumentIr`, `PresentationIr`, `BlockNode`, `InlineNode`, `TableIr`, `FigureIr`, `SlideIr`) desconectado tanto de `texsync-ir` como de `texsync-layout`.

### 1.3 Errores Reales de Compilación, Features Rotas y Lint Violations

1. **ERROR DE COMPILACIÓN GARANTIZADO bajo `--features harfrust-shaping` (`E0599`):**
   - **Archivo:** `crates/texsync-layout/src/page_engine.rs:278-288`
   - **Evidencia:**
     ```rust
     if let Ok(font_ref) = read_fonts::FontRef::from_index(bytes, self.font_index) {
         ...
         let upem = f32::from(font_ref.head().map(|h| h.units_per_em()).unwrap_or(1000));
     ```
   - **Causa:** El método `.head()` en `read_fonts::FontRef` pertenece al trait `read_fonts::TableProvider`, que **no está importado** en `page_engine.rs`. Fallará con `no method named 'head' found for struct 'FontRef'`.
   - **Riesgo adicional en la misma línea (L281-283):** `harfrust::ShaperData::new(&font_ref)` espera `&harfrust::FontRef`. Si `harfrust = "0.1"` reexporta una versión de `read-fonts` distinta a `read-fonts = "0.27"` (declarada en root `Cargo.toml:42-43`), se producirá un error de tipo incompatible (`E0308`) entre dos versiones distintas de `read_fonts::FontRef`.

2. **ALTO RIESGO DE FALLO DE COMPILACIÓN bajo `--features tree-sitter`:**
   - **Archivo:** `crates/texsync-latex/src/incremental.rs:174`
   - **Evidencia:** `let _ = parser.set_language(&tree_sitter_latex::LANGUAGE.into());`
   - **Causa:** `crates/texsync-latex/Cargo.toml:15-16` combina `tree-sitter = "0.24"` con `tree-sitter-latex = "0.3"`. La constante `LANGUAGE` (`LanguageFn`) fue introducida en el ecosistema `tree-sitter >= 0.23/0.24`; las versiones `0.3.x` de `tree-sitter-latex` en crates.io históricamente exponen `fn language() -> Language` o enlazan a una ABI distinta.

3. **VIOLACIÓN DE LINT (`missing_debug_implementations`) oculta por inconsistencia de `Cargo.toml`:**
   - **Archivo:** `crates/texsync-math/src/lib.rs:58`
   - **Evidencia:** `pub struct Tex2WordMathAdapter<B: Tex2WordMathBackend = BuiltinTex2WordFallback>` (bajo `#[cfg(feature = "tex2word-math")]`) no implementa ni deriva `Debug`. No dispara el lint `missing_debug_implementations = "warn"` del workspace solo porque `crates/texsync-math/Cargo.toml` omite `[lints] workspace = true`.

4. **Verificación intra-silo bajo features por defecto (`cargo check --workspace`):**
   - `texsync-latex` → `texsync-ir`: Las 10 variantes de `IrNodeKind`, 2 de 4 variantes de `DocumentMode` (`Article`, `Beamer16x9`), `RawTex`, `SpanAnchor`, `TextStyle` y métodos (`IrDocument::new`, `refresh_manifest`, `SpanAnchor::with_position`, `shifted`) coinciden exactamente.
   - `texsync-ooxml` → `texsync-math`: `MathAst`, `MathError`, `latex_to_ast`, `ast_to_latex`, `ast_to_omml_fragment`, `omml_to_ast` coinciden exactamente.
   - `texsync-sync` → `texsync-layout`: Las 9 variantes de `IrNodeKind`, `FigureAnchor`, `IrDocument`, `IrNode`, `NodeId`, `PageGeometry`, `SourceSpan`, `TextStyle` coinciden exactamente.
   - `texsync-ffi` → `texsync-layout` y `texsync-sync`: Todos los símbolos importados coinciden. Sin embargo, `texsync-ffi/Cargo.toml:23` declara `texsync-bib` sin usarlo jamás.
   - **Compatibilidad con Rust 2024:** No se detectaron usos de la palabra reservada `gen` como identificador en ningún archivo `.rs`.

---

## 2. Arquitectura y Acoplamiento

### 2.1 Diagnóstico de Modularidad y Responsabilidades

La estructura de 8 crates refleja el diseño modular previsto en papel, pero la implementación evidencia desarrollo aislado en paralelo sin integración:

- **Falsa fachada en `texsync-ffi` (`crates/texsync-ffi/src/api.rs`):**
  - `open_latex` (L207) invoca `parse_basic_latex_to_ir` (L494–614), un parser lineal de ~120 líneas que solo reconoce `\title`, `\section`, `\subsection`, `\subsubsection`, `\begin{frame}`, `\includegraphics` y `\[...\]`. Ignora tablas, citas, formato inline (`\textbf`/`\textit`), preámbulo, macros desconocidas (`RawTex`) y matemáticas inline (`$...$`).
  - `export_docx` (L349–380) invoca `build_minimal_docx` (L662–734), que **ignora `texsync-ooxml` y `texsync-math`**: emite `<m:oMath><m:r><m:t>{latex}</m:t></m:r></m:oMath>` (OMML semánticamente inválido; Word no interpreta código LaTeX dentro de `<m:t>`), convierte figuras en texto literal `[Figure: uri — caption]` (L694), descarta `Table`, `SvgGraphic` y `HorizontalRule` en `_ => {}` (L706), y omite `customXml/texsync-ir.json`.
  - `export_pptx` (L382–410) invoca `build_minimal_pptx` (L736–829), que descarta figuras, tablas, citas y fórmulas (las aplana a texto plano) en lugar de delegar a `texsync-ooxml::PptxCodec`.
  - No existe ningún endpoint FFI para importar `.docx`/`.pptx`, emitir `.tex`, gestionar bibliografía (`texsync-bib`), hacer `undo`/`redo` (aunque `SyncEngine` los implementa), ni consultar `hit_test`.

### 2.2 Duplicación Masiva de Código entre Crates

| Funcionalidad duplicada | Ubicación 1 | Ubicación 2 |
|---|---|---|
| Parser de LaTeX | `crates/texsync-latex/src/incremental.rs:417` (`PureLatexParser`) | `crates/texsync-ffi/src/api.rs:494` (`parse_basic_latex_to_ir`) |
| Generador `.docx` | `crates/texsync-ooxml/src/docx_codec.rs:26` (`DocxCodec`) | `crates/texsync-ffi/src/api.rs:662` (`build_minimal_docx`) |
| Generador `.pptx` | `crates/texsync-ooxml/src/pptx_codec.rs:33` (`PptxCodec`) | `crates/texsync-ffi/src/api.rs:736` (`build_minimal_pptx`) |
| Escritor ZIP (Store) + CRC32 | `crates/texsync-ooxml/src/lib.rs:331` (`write_stored_zip`, `crc32`) | `crates/texsync-ffi/src/api.rs:831, 895` (`write_zip_store`, `crc32_ieee`) |
| Hash FNV-1a 64-bit | `crates/texsync-ir/src/schema.rs:650` (`EmbeddedIrManifest::fnv1a_hex`) | `crates/texsync-ooxml/src/manifest.rs:52` (`fnv1a_hex`) |
| Escape XML | `crates/texsync-ooxml/src/lib.rs:459` (`xml_escape`) | `crates/texsync-ffi/src/api.rs:643` (`xml_escape`) |
| Escape JSON | `crates/texsync-ir/src/schema.rs:708` (`escape_json`) | `crates/texsync-ooxml/src/manifest.rs:272` (`json_escape`) y `crates/texsync-bib/src/lib.rs:735` (`escape_json`) |

### 2.3 Limitaciones Funcionales Críticas Ocultas

- **`texsync-ooxml` no puede abrir archivos `.docx`/`.pptx` reales:** `crates/texsync-ooxml/src/lib.rs:414-419` rechaza explícitamente cualquier método de compresión ZIP distinto de `0` (`Store`):
  ```rust
  if method != 0 {
      return Err(OoxmlError::InvalidZip(format!(
          "unsupported ZIP compression method {method} (offline std reader supports method 0)"
      )));
  }
  ```
  Todos los archivos `.docx` y `.pptx` producidos por Microsoft Office, LibreOffice y Google Docs utilizan DEFLATE (método 8) y frecuentemente *data descriptors* (flag bit 3), que tampoco están soportados.
- **PDF 1.7 sin Unicode ni matemáticas reales:** `crates/texsync-layout/src/pdf_export.rs:188-207` solo registra 4 fuentes Base-14 Type1 (`Helvetica`, `Helvetica-Bold`, `Helvetica-Oblique`, `Courier`) con `/WinAnsiEncoding`. No embebe fuentes TrueType/OpenType ni mapea UTF-8 a WinAnsi, por lo que caracteres acentuados en español (`á, é, í, ó, ú, ñ`) y símbolos matemáticos Unicode (`α, ∑, ∫, ±`) se corrompen al emitirse. Además, `WindowsOfficeComExact` y `LatexTinyTex` son stubs que siempre devuelven `Err(PdfExportError::BackendUnavailable)`.
- **CRDT `automerge` simulado:** `crates/texsync-ir/src/automerge_bridge.rs` implementa lógica local en memoria sobre `IrDocument` y `Vec<IrNode>`. El único bloque `#[cfg(feature = "automerge")]` (L518–532) es una función `const fn to_automerge_expand` de 10 líneas. No existe `automerge::AutoCommit`, sincronización binaria de cambios, ni persistencia de *heads* reales.

---

---

## 3. Rust Core, Seguridad de Memoria y Complejidad Algorítmica

### 3.1 Conteo Exacto de Primitivas de Riesgo y Panics

| Patrón | Producción | Tests (`#[cfg(test)]`) | Total | Ubicaciones en producción |
|---|---:|---:|---:|---|
| `unsafe` | **0** | **0** | **0** | *(ninguna)* |
| `.unwrap()` | **4** | **2** | **6** | `crates/texsync-math/src/latex_parser.rs`: L609, L617, L651, L654 |
| `.expect()` | **0** | **51** | **51** | *(ninguna)* |
| `panic!` | **0** | **8** | **8** | *(ninguna)* |
| `todo!` | **0** | **0** | **0** | *(ninguna)* |
| `unimplemented!` | **0** | **0** | **0** | *(ninguna)* |
| `unreachable!` | **0** | **0** | **0** | *(ninguna)* |

**Evaluación de seguridad de memoria y pánicos:**
- **Cero `unsafe`:** Excelente base, pero `unsafe_code = "forbid"` solo está activo en 4 de los 8 crates (`bib`, `layout`, `sync`, `ffi`). `ir`, `latex`, `math` y `ooxml` no heredan `[lints] workspace = true`.
- **Los 4 `.unwrap()` en producción** (`crates/texsync-math/src/latex_parser.rs:609, 617, 651, 654`) están protegidos por guardas `_ if func(name).is_some() => { ... func(name).unwrap() ... }`, por lo que **no pueden entrar en pánico en tiempo de ejecución**, pero duplican innecesariamente el lookup y violan buenas prácticas idiomáticas (deberían reescribirse con `if let Some(x) = ...`).
- **Bug de consistencia en `undo()` (`crates/texsync-sync/src/lib.rs:204-208`):** `let record = self.undo_stack.pop().ok_or(...)?;` extrae la transacción de la pila *antes* de ejecutar `apply_single(&mut staged, inv_cmd)?`. Si `apply_single` falla, la transacción se descarta permanentemente de `undo_stack` en lugar de restaurarse.
- **Riesgo de Stack Overflow en parsers recursivos:** Ni `texsync-math/src/latex_parser.rs`, ni `texsync-math/src/omml.rs`, ni `texsync-ooxml/src/manifest.rs` (`parse_value` JSON), ni `texsync-latex/src/incremental.rs` imponen un límite máximo de profundidad de recursión (`MAX_DEPTH`). Una entrada maliciosa o corrupta con llaves o etiquetas profundamente anidadas (`{{{{...` o `<m:f><m:num>...`) puede provocar un *stack overflow* y abortar el proceso host de Flutter.

### 3.2 Complejidad Algorítmica de Parsers y Reconciliadores

| Componente | Archivo y Líneas | Complejidad Temporal / Espacial | Problemas Detectados |
|---|---|---|---|
| **Incremental LaTeX Engine (`apply_edit`)** | `crates/texsync-latex/src/incremental.rs:217-374` | **O(L + N²·S)** tiempo / **O(L + N)** espacio | **Falso incrementalismo:** incluso con `feature = "tree-sitter"`, tras actualizar `self.ts_tree` (L264–268), **lo ignora por completo** y ejecuta `Self::parse_full` sobre todo el documento (L277). Luego `preserve_unchanged_node_ids` (L302–333) hace un doble bucle `for old_node` × `new_nodes.iter_mut().find(...)` comparando igualdad estructural profunda (`n.kind == old_node.kind`), resultando en **O(N²·S)**, y además **no es recursivo** (pierde IDs de hijos dentro de `SlideFrame`/`Paragraph`). `diff_documents` (L335–374) hace un diff posicional índice por índice (`0..common_len`), no Myers/LCS: insertar 1 nodo al principio genera `N` operaciones `Replace`. |
| **SyncEngine (`apply_transaction` / `undo`)** | `crates/texsync-sync/src/lib.rs:157-215` | **O(N + K·N + H)** tiempo / **O(N)** espacio por transacción | Clona el `IrDocument` **completo** (`self.document.clone()`, L166 y L205) en cada comando individual (ej. cada pulsación de tecla desde `texsync-ffi`). `apply_single` busca nodos por escaneo lineal `O(N)`. El recorte de historial usa `self.undo_stack.remove(0)` (`O(H)` en `Vec` en lugar de `VecDeque`). |
| **FFI `apply_text_edit`** | `crates/texsync-ffi/src/api.rs:245-283` | **O(N + P·W)** bajo `Mutex` global | Mantiene un único `Mutex<SessionStore>` global bloqueado mientras ejecuta `apply_command` (clon completo) **y** re-maqueta todo el documento con `self.layout_engine.layout(...)` (L268) en cada tecla, sin layout incremental ni invalidación por página. |
| **OOXML Codecs (`docx_codec`, `pptx_codec`)** | `crates/texsync-ooxml/src/{docx,pptx}_codec.rs` | **O(L)** nominal, parsing XML ad-hoc | Parsers XML construidos con búsquedas de substrings (`find`, `strip_prefix`) sin manejo de namespaces arbitrarios, CDATA, comentarios XML o atributos con orden variable. `EmbeddedIrManifest::reconcile` (`manifest.rs:225`) sí es limpio: **O(N log N)** usando `BTreeMap`. |
| **Math Parser & OMML** | `crates/texsync-math/src/{latex_parser,omml}.rs` | **O(L)** lineal (sin cota de pila) | Implementación sólida en descenso recursivo; falta cota de profundidad y soporte de entornos multi-línea complejos (`align`, `gather`, `\newcommand` locales). |
| **BibTeX Parser** | `crates/texsync-bib/src/lib.rs:192-496` | **O(L)** lineal | Lexer/parser limpio byte a byte con `@string` y concatenación `#`. Único detalle: no desescapa acentos LaTeX (`{\'e}`, `\"o`). |

---

---

## 4. Arquitectura de la Interfaz Flutter y Frontera FFI

## 2. Estado, FFI y Acoplamiento Flutter ↔ Rust

### Resultado de la Verificación
**El 100% de la UI opera completamente desconectada de Rust.**

- **Directorio `lib/bridge/`:** **INEXISTENTE.** No existe ningún archivo generado por `flutter_rust_bridge_codegen`, ni `flutter_rust_bridge.yaml`, ni carpeta `rust_builder/`.
- **Importaciones FFI / IPC / IO en los 11 archivos `.dart`:**
  - `flutter_rust_bridge`: **0 importaciones** (solo aparece mencionado en un texto demo de diapositiva en `display_list.dart:756`).
  - `dart:ffi`, `package:ffi`, `MethodChannel`, `EventChannel`, `dart:io`, `dart:isolate`, `Process`, `File`: **0 ocurrencias en todo `lib/`.**
- **Modelo de datos (`lib/models/display_list.dart`):**
  - Los DTOs (`DisplayListDto`, `DisplayPageDto`, `DrawCommandDto`, `LatencyMetricsDto`) son clases Dart manuales e inmutables sin métodos `fromJson`/`toJson`, sin decodificación binaria (`Uint8List`/`ByteData`) y sin correspondencia generada con los crates Rust en `../core/`.
- **Gestión de estado:**
  - Basada exclusivamente en `StatefulWidget` + `setState` + callbacks prop-drilled desde `TeXSyncApp` → `TeXSyncShell` → visores.
  - No existe ningún gestor de estado reactivo/escalable (`Riverpod`, `Bloc`, `ChangeNotifier`/`Provider`, `Signals`) ni separación de capa de dominio/repositorios. Conectar streams asíncronos desde Rust (p. ej., eventos `tree-sitter`, `Automerge` CRDT, progreso de compilación TinyTeX y diagnósticos `chktex`) requerirá refactorizar el estado de `TeXSyncShell`.

---

---

## 5. Estructura de GitHub, Ramas y Gobernanza

- **`main` (`bf505a3`):** Base consolidada con Apache-2.0, `docs/specs/00..04`, `texsync-pkg` y pruebas de interoperabilidad.
- **`feat/ux-ui-v3` (`f48b169`):** 9 commits por delante de `main`, sobrecargada con el prototipo paralelo Win32/C++ (`TeXSync.NativePreview`, +10,198 líneas); conservar solo como referencia de lectura para rescatar módulos puntuales.
- **`v4/modular-core`:** Rama limpia nacida desde `main`. **Regla crítica:** NO abrir ni desarrollar en las subramas `v4/viewer-*` hasta eliminar el Split-Brain IR, cablear `texsync-ffi` a los crates reales y generar `lib/bridge/` + runners desktop (`windows/`, `linux/`, `macos/`).
- **Ramas obsoletas recomendadas para limpieza:** `fix/auditoria-y-opensource` (0 adelante / 2 atrás de `main`) y `desarrollo` (0 adelante / 15 atrás de `main`).
