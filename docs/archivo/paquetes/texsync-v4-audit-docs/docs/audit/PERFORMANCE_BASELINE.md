# Línea Base de Rendimiento, Almacenamiento y Compatibilidad — TeXSync v4

## 2. Rendimiento y Almacenamiento (Línea Base)

### 2.1 Análisis de Complejidad Algorítmica Real

| Archivo | Función / Ruta Crítica | Complejidad Real | Clones, Re-parseos y Copias Detectadas | Impacto en Documento Grande (50–100 págs.) |
|---|---|---|---|---|
| `texsync-latex/src/incremental.rs` | `apply_edit` (L217–299)<br>`preserve_unchanged_node_ids` (L302–333)<br>`diff_documents` (L335–374) | **$O(N + M^2)$** por pulsación de tecla ($N$ = bytes del `.tex`, $M$ = nodos raíz) | 1. **Re-parseo completo oculto:** L277 ejecuta `Self::parse_full(&self.document.id, &self.source)` en **cada** edición, descartando el árbol incremental de `tree-sitter` incluso cuando la feature está habilitada.<br>2. `LineIndex::new` recorre todo el archivo **3 veces** por edición (L237, L251, L429).<br>3. `self.source.replace_range` hace `memmove` $O(N)$ sobre `String` plano.<br>4. `preserve_unchanged_node_ids` hace búsqueda lineal anidada `old_nodes × new_nodes` con comparación estructural profunda (`n.kind == old_node.kind`) → $O(M^2)$.<br>5. `diff_documents` compara por índice posicional: insertar 1 nodo al inicio provoca $O(M)$ `PatchOp::Replace` con `.clone()` de cada nodo. | Latencia degradada a decenas/cientos de ms por tecla; bloquea edición fluida a 60 Hz. |
| `texsync-math/src/latex_parser.rs` | `parse_row_until` (L356)<br>`parse_command` (L530) | **$O(N)$** tiempo, **$O(D)$** pila (sin cota) | Asigna un `String` en heap por cada identificador de 1 carácter (`c.to_string()`, L513) y operador (`ch.to_string()`, L517, L521). Sin límite de profundidad $D$. | Moderado en ecuaciones normales; riesgo de *stack overflow* en entrada patológica. |
| `texsync-math/src/omml.rs` | `omml_to_ast` (L50)<br>`XmlParser::parse_element` (L408) | **$O(N)$** tiempo, **$O(N)$** memoria doble, **$O(D)$** pila | Construye un DOM completo (`XmlElement` con `String` por etiqueta/atributo y `Vec<XmlNode>`) y luego lo recorre de nuevo para construir `MathAst` (doble asignación). `text_content()` (L343) crea nuevo `String` siempre. | Duplica presión de heap en documentos con cientos de ecuaciones OMML. |
| `texsync-layout/src/page_engine.rs` | `layout` (L365)<br>`wrap_text` (L721–754)<br>`HarfRustShaperAdapter::shape_line` (L271–316) | **$O(P \cdot W^2 \cdot L)$** ($W$ = palabras/línea, $L$ = longitud de línea) | 1. **`wrap_text` cuadrático:** por cada palabra concatena `format!("{current} {word}")` y llama `shape_line(&candidate, ...)` completo desde el inicio de la línea (creando `Vec<PositionedGlyph>` cada vez y descartándolo).<br>2. **Re-shaping duplicado:** tras envolver, L405 y L440 vuelven a llamar `shape_line(&line, ...)`.<br>3. **`ShaperData` sin caché:** con `harfrust-shaping`, L280–284 parsea `FontRef::from_index` y reconstruye `harfrust::ShaperData::new` en **cada llamada** a `shape_line`.<br>4. Sin layout incremental: re-maqueta todo el documento en cada edición.<br>5. Clona `style.font_family` (`String`) en cada línea emitida; `IrDocument::get_node` (L148) es $O(M)$ lineal. | **Cuello de botella principal del núcleo.** Con `harfrust` activo en un documento de 50 páginas puede superar varios segundos por tecla si no se cachea `ShaperData` y se cambia `wrap_text` a medición incremental por palabra/glifo $O(W)$. |
| `texsync-sync/src/lib.rs` | `apply_transaction` (L157)<br>`undo` / `redo` (L203, L220) | **$O(M)$** copia completa de documento + $O(H)$ en recorte de historial | L166, L205 y L222 hacen `let mut staged = self.document.clone();` (copia profunda de todos los nodos y textos en cada pulsación). L192 usa `self.undo_stack.remove(0)` sobre `Vec` en lugar de `VecDeque::pop_front()`. | Alto consumo de memoria transitoria y CPU en documentos extensos. |
| `texsync-layout/src/pdf_export.rs` | `emit_pdf_1_7` (L151)<br>`build_page_content_stream` (L278) | **$O(P \cdot C)$** lineal | Sin compresión FlateDecode (streams de texto plano sin comprimir -> archivos PDF más grandes). `Vec::with_capacity(4096)` provoca múltiples realocaciones en PDFs medianos; mantiene todos los objetos duplicados en `objects` antes de escribir `out`. | Aceptable en CPU; tamaño de archivo PDF subóptimo (~3×–5× mayor que comprimido). |
| `ui/lib/canvas/display_list_painter.dart` | `paint` (L55)<br>`_paintText` (L326)<br>`hitTestNode` (L42) | **$O(K)$** por frame + layout Skia/Impeller completo por frame | 1. `_paintText` (L348–367) crea un `TextPainter` nuevo, ejecuta `.layout()` y **nunca llama `.dispose()`** en cada `paint()`.<br>2. `hoveredNodeId` está acoplado a `shouldRepaint` (L417): mover el ratón entre nodos dispara un repintado completo de toda la página y re-layout de todos los textos.<br>3. Instancia >15 objetos `Paint()` y `Path()` dentro de `paint()`.<br>4. `hitTestNode` hace escaneo lineal $O(K)$ en cada evento `onHover`. | Caída de FPS (<60 fps) y presión de GC/memoria nativa Skia en páginas densas o al hacer hover/zoom. |

### 2.2 Tamaños Reales Medidos en `v4_build/`

Medición directa sobre el árbol de código fuente en disco (excluyendo artefactos de compilación, que no existen en `v4_build/`):

| Módulo / Crate | Archivos | Líneas de Código | Tamaño Exacto (Bytes) | Tamaño (KB) |
|---|---:|---:|---:|---:|
| `core` (workspace `Cargo.toml`) | 1 | 57 | 1,708 | 1.7 KB |
| `core/crates/texsync-ir` | 4 | 1,683 | 58,850 | 57.5 KB |
| `core/crates/texsync-latex` | 4 | 1,971 | 70,059 | 68.4 KB |
| `core/crates/texsync-math` | 5 | 2,401 | 81,332 | 79.4 KB |
| `core/crates/texsync-ooxml` | 5 | 2,847 | 103,386 | 101.0 KB |
| `core/crates/texsync-bib` | 2 | 845 | 26,767 | 26.1 KB |
| `core/crates/texsync-layout` | 5 | 1,899 | 66,529 | 65.0 KB |
| `core/crates/texsync-sync` | 2 | 534 | 17,486 | 17.1 KB |
| `core/crates/texsync-ffi` | 3 | 1,013 | 35,904 | 35.1 KB |
| `ui` (Flutter / Dart) | 12 | 4,639 | 161,184 | 157.4 KB |
| `docs` y raíz (`README_V4.md`, `ADR-0024`) | 2 | 53 | 3,639 | 3.6 KB |
| **TOTAL (`v4_build/`)** | **45** | **17,942** | **626,844** | **612.2 KB** *(728 KB en bloques de disco)* |

### 2.3 Tabla de Línea Base de Rendimiento y Almacenamiento (`main` vs `v4/modular-core`)

> **Regla de rigor:** Las métricas nativas de ejecución dependen del compilador MSVC/LLVM, del motor Skia/Impeller en Windows y del hardware local. Ninguna cifra de ejecución nativa ha sido estimada ni inventada.

| Métrica | Rama `main` (Baseline actual) | Rama `v4/modular-core` (Objetivo v4) | Objetivo de Ingeniería v4 |
|---|---|---|---|
| **Tamaño de código fuente (`v4_build`)** | *Pendiente de medición en Windows* | **612.2 KB** (17,942 líneas, 45 archivos) | Modular, <15% duplicación |
| **Tamaño binario `Release` (`.exe` + `.dll` + Flutter engine)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 35 MB descomprimido (sin TinyTeX) |
| **Tamaño instalador / paquete distribuible** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 18 MB (sin TinyTeX) |
| **Tiempo de arranque en frío (*Cold Start* hasta primer frame)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 600 ms |
| **RAM en reposo (*Working Set* / *Private Bytes*)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 120 MB |
| **RAM bajo carga (doc. 50 págs., 100 ecuaciones, 20 figuras)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 300 MB |
| **CPU en reposo (%)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 0.5 % |
| **Latencia tecla → `DisplayList` (p50 / p95 / p99 en ms)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | p50 ≤ 4 ms / p95 ≤ 12 ms / p99 ≤ 16 ms |
| **Latencia exportación PDF vectorial (50 págs., ms)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 250 ms |
| **Latencia round-trip `.docx` / `.pptx` (50 págs. / 30 slides, ms)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≤ 150 ms |
| **FPS en scroll y hover sobre lienzo (60/120 Hz)** | *Pendiente de medición en Windows* | *Pendiente de medición en Windows* | ≥ 60 FPS constantes (0 *jank frames*) |

### 2.4 Protocolo Exacto de Benchmark Reproducible en Windows (`main` vs `v4/modular-core`)

Ejecutar en el mismo equipo Windows 11 (plan de energía *Alto rendimiento*, sin apps pesadas en segundo plano, anotando CPU, RAM, GPU, versión de `rustc`, `flutter` y commit SHA):

1. **Corpus de pruebas estandarizado (versionado en `benchmarks/corpus/`):**
   - `small_article.tex`: 3 páginas, 10 ecuaciones, 2 figuras, 10 citas `.bib`.
   - `thesis_50p.tex`: 50 páginas (~20,000 palabras), 100 ecuaciones (fracciones, matrices, integrales), 20 figuras, 10 tablas, 80 citas `.bib`.
   - `beamer_30s.tex`: 30 diapositivas 16:9 con `notes`, bloques matemáticos y figuras.
   - `sample_word.docx` y `sample_deck.pptx`: generados por Microsoft Office real (compresión Deflate, temas y `styles.xml` completos).
2. **Medición de tamaño `Release` (PowerShell):**
   ```powershell
   # En rama main y luego en rama v4/modular-core
   cd core
   cargo build --release --workspace
   cd ..\ui
   flutter build windows --release
   $out = "build\windows\x64\runner\Release"
   Get-ChildItem -Recurse $out | Measure-Object -Property Length -Sum |
     Select-Object @{N='TotalMB';E={[math]::Round($_.Sum/1MB,2)}}
   Get-ChildItem $out -Filter *.exe,*.dll | Select-Object Name, @{N='MB';E={[math]::Round($_.Length/1MB,2)}}
   ```
3. **Micro-benchmarks del núcleo Rust (`criterion`):**
   - Añadir `core/benches/pipeline_bench.rs` midiendo `open_latex`, `apply_text_edit` (inserción al inicio, medio y final del documento), `render_display_list`, `export_pdf`, `DocxCodec::reconcile_encode` y `PptxCodec::reconcile_encode` sobre el corpus anterior.
   - Ejecutar en ambas ramas:
     ```powershell
     cargo bench --workspace -- --save-baseline v4_modular_core
     ```
4. **Cold Start, RAM y CPU (PowerShell + `Get-Process`):**
   ```powershell
   # Repetir 5 veces y tomar mediana (descartando 1a ejecución por caché de disco si se mide warm start; para cold start limpiar standby list o reiniciar)
   $sw = [System.Diagnostics.Stopwatch]::StartNew()
   $p = Start-Process -FilePath ".\ui\build\windows\x64\runner\Release\texsync_ui.exe" -PassThru
   # Instrumentar el primer frame en main.dart (WidgetsBinding.instance.addPostFrameCallback) escribiendo timestamp a stdout/log
   Start-Sleep -Seconds 5
   Get-Process -Id $p.Id | Select-Object ProcessName,
     @{N='WorkingSetMB';E={[math]::Round($_.WorkingSet64/1MB,2)}},
     @{N='PrivateMB';E={[math]::Round($_.PrivateMemorySize64/1MB,2)}},
     CPU
   ```
5. **Latencia UI / FPS en Flutter:**
   - Ejecutar `flutter run -d windows --profile` y abrir DevTools Performance Overlay durante: (a) 100 pulsaciones rápidas en `thesis_50p.tex`, (b) barrido continuo de ratón (hover) sobre 50 comandos de página, (c) scroll completo de 50 páginas. Registrar p50/p95/p99 de *UI thread* y *Raster thread* (objetivo `< 16.6 ms`).

---

## 3. Auditoría de Compatibilidad

### 3.1 LaTeX y Beamer
- **`texsync-latex` vs `texsync-ffi`:** `texsync-latex` soporta preámbulo `RawTex`, `\section`/`\subsection`/`\subsubsection` (con `*` y `\label`), `frame` de Beamer (`\frametitle`/`\framesubtitle`), entornos `equation`/`align`, figuras, tablas y citas. Sin embargo, **`texsync-ffi/src/api.rs` no lo usa**: ejecuta `parse_basic_latex_to_ir` (L494–614), que ignora `\subsection*`, tablas, citas, matemáticas inline `$...$`, macros personalizadas y `RawTex`.
- **Pérdida de fidelidad al emitir:** `emitter.rs` no escapa caracteres especiales de texto plano ni reconstruye `\usepackage` faltantes cuando se introducen estilos (`\textcolor[HTML]` requiere `xcolor`, tablas complejas requieren `booktabs`).
- **Ecuaciones (`texsync-math`):** Cubre fracciones, raíces, sub/superíndices, n-arios, delimitadores, matrices (`pmatrix`, `bmatrix`, `Bmatrix`, `vmatrix`, `Vmatrix`), `cases`, acentos y 45+ símbolos griegos/operadores con fallback `OpaqueTex`. Aún no enlaza `tex2word-math` (feature vacía en `Cargo.toml:12`) ni entornos multilínea `align`/`aligned`/`gather` como AST estructurado.

### 3.2 PDF
- `pdf_export.rs` emite un `%PDF-1.7` válido con tabla `xref` exacta, pero limitado a **4 fuentes Base-14 Type1** (`/Helvetica`, `/Helvetica-Bold`, `/Helvetica-Oblique`, `/Courier`) con `/WinAnsiEncoding`:
  - Todo carácter fuera de Latin-1 (`> 0xFF`, incluyendo símbolos griegos, matemáticos, comillas tipográficas y CJK) se reemplaza por `?`.
  - `DrawCommand::Image`, `SvgPayload` y `MathBox` se renderizan como **cajas placeholder** (`[IMG: ...]`, `[SVG Vector]` y texto LaTeX crudo en Courier), no como imágenes/vectores/fórmulas reales.
  - Los backends `LatexTinyTex` y `WindowsOfficeComExact` devuelven `BackendUnavailable`.

### 3.3 DOCX (WordprocessingML)
- **Bloqueador crítico de compatibilidad:** `OoxmlPackage::from_zip_bytes` (`texsync-ooxml/src/lib.rs:415-419`) **rechaza cualquier ZIP con método ≠ 0 (Store)**. Prácticamente el 100 % de los `.docx` creados por Microsoft Word, LibreOffice Writer o Google Docs usan compresión **Deflate (método 8)** y/o *Data Descriptors* (bit 3 de flags), por lo que fallarán al abrirse.
- **Pánico con español/Unicode:** `scan_top_level_body_elements` y `extract_tag_blocks` crashean en cualquier `.docx` con tildes (`á`, `é`, `í`, `ó`, `ú`, `ñ`) o símbolos matemáticos UTF-8.
- **Cobertura OOXML parcial:** `ooxmlsdk` está declarado como feature vacía (`ooxmlsdk = []`). Faltan listas numeradas/viñetas (`word/numbering.xml`), estilos heredados (`word/styles.xml`), encabezados/pies de página, notas al pie, hipervínculos nativos (`w:hyperlink` con relación `TargetMode="External"` actualmente se degradan a texto plano `"texto (url)"` en `docx_codec.rs:337-344`), y campos de cita reales (`w:fldSimple`/`w:instrText` de `texsync-bib` aún no conectados).

### 3.4 PPTX (PresentationML / Beamer 16:9)
- Mismo bloqueador de **ZIP Deflate (método 8)** y **pánico UTF-8** que DOCX.
- `pptx_codec.rs:317` **descarta silenciosamente** `BlockNode::Table(_)` y `BlockNode::Figure(_)` dentro de `slide.body_blocks` (solo emite figuras que estén en `slide.figures`).
- `build_pptx_content_types` solo declara `image/png` (omite `jpg`/`jpeg`/`svg`), y las diapositivas generadas no referencian `slideLayout` ni `slideMaster` (PowerPoint puede mostrar advertencia de reparación al abrir `.pptx` sin relación a `slideLayout`).

### 3.5 Sistemas Operativos (Windows / macOS / Linux) e Impacto de COM
- **Núcleo Rust:** 100 % portable en Windows, macOS y Linux (pure Rust `std`), sin dependencias específicas de plataforma aún.
- **Impacto de Microsoft Office COM:** `WindowsOfficeComExact` (`ExportAsFixedFormat`) es **exclusivo de Windows** con Microsoft Office de escritorio instalado. En macOS y Linux debe degradarse limpiamente a `OfficeDisplayListVector` (para Office) o `LatexTinyTex` (para LaTeX), ocultando o marcando la opción COM en `settings_dialog.dart` según `Platform.isWindows`.
- **Fuentes y Runners Flutter:**
  - `ui/lib/models/display_list.dart` y `docx_codec.rs` fijan fuentes de Windows (`Segoe UI`, `Consolas`) y `page_engine.rs` fija `Helvetica` (sin empaquetar fuentes abiertas como Inter/STIX Two/JetBrains Mono para paridad multiplataforma).
  - `ui/` contiene solo `lib/` y `pubspec.yaml`; faltan los proyectos runner de plataforma (`windows/`, `macos/`, `linux/`), que deben generarse con `flutter create --platforms=windows,macos,linux .`.

---
