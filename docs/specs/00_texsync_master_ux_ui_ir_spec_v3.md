# Especificación Maestra de UX/UI y Arquitectura WinUI 3 + Rust IR — TeXSync v3

**Stack obligatorio:** .NET 10 · WinUI 3 (`Microsoft.UI.Xaml.Controls`) · Win2D (`Microsoft.Graphics.Canvas`) · Rust (`texsync_core.dll`, 6 crates + `texsync-synctex`) · FFI v1 C ABI + FlatBuffers (`ADR-0001`).  
**Reglas del repositorio:** Licencia **Apache-2.0** · Cero scripts `.ps1` (todo tooling local como subcomandos C# en `tools/TeXSync.Tools` ejecutados con `dotnet`) · Cero GitHub Actions · Cero librerías UI ajenas a WinUI 3 / Win2D.

---

## 1. Filosofía del Producto y Estrategia Visor por Visor

TeXSync ofrece cuatro visores acoplados a una única fuente de verdad (`texsync-ir`), construidos y pulidos **uno por uno** hasta alcanzar paridad nativa con las herramientas profesionales de referencia:

| Módulo / Archivo de especificación | Rol en TeXSync | Estándar objetivo |
| :--- | :--- | :--- |
| `01_Spec_Visor_LaTeX.md` | Editor de código LaTeX universal | Soporte total de clases, paquetes, lenguajes (`listings`/`minted`), TikZ/PGFPlots, multilingüe, `chktex`, autoformateo, autocompletado y Quick-Fixes en 1 clic. |
| `02_Spec_Visor_PDF.md` | Visualizador de alta precisión + resaltado cruzado | Renderizado HiDPI sin parpadeo (double-buffer) + selección/resaltado interactivo que ilumina y enfoca el elemento exacto en LaTeX, Word o PowerPoint vía SyncTeX ↔ IR. |
| `03_Spec_Visor_Word.md` | Editor visual de documentos tipo Microsoft Word | Fluent Ribbon completo de **7 pestañas** (`Inicio`, `Insertar`, `Diseño`, `Disposición`, `Referencias`, `Revisar`, `Vista`) + **3 pestañas contextuales** (`Formato de imagen`, `Formato de forma`, `Diseño/Disposición de tabla`) con íconos duotono, galerías visuales, movimiento libre, recorte directo en lienzo, agrupación, autoformateo y corrector. |
| `04_Spec_Visor_PowerPoint.md` | Editor visual de presentaciones Beamer 16:9 | Fluent Ribbon completo de **5 pestañas** (`Inicio`, `Insertar`, `Diseño`, `Revisar`, `Vista`) + contextuales (`Formato de imagen`, `Formato de forma`), galería visual de temas Beamer, dibujo/formas TikZ, recorte, agrupación, guías inteligentes y detección de `Overfull \vbox`. |

---

## 2. Shell Global Invariante y Sistema Visual Fluent Duotono

### 2.1 Chrome global invariante (`MainWindow`)
Ningún visor modifica la estructura externa de la aplicación:
- **Barra superior global (Fila 0):** `Inicio` · `Guardar` (con estado dirty) · `Panel` (toggle sidebar) · `Título` · selector `1 Panel | Dividida | Vista final` · `Configuración` · `Comentarios` · `Exportar ▾`.
- **Panel lateral izquierdo (Columna 0):** 4 pestañas (`Archivos | Esquema | Citas | Flujos`) + acordeón inferior colapsable `Esquema ^`.
- **Contenedor de visores (`ViewerPaneControl`):** Cabecera `Izquierda:` / `Derecha:` + selector de visor (`Word | LaTeX | PDF | PowerPoint`) + **`ViewerRibbonHost`** (cinta o barra del visor activo) + superficie del visor.

### 2.2 Sistema compartido de íconos vectoriales duotono (WinUI 3 nativo)
Para lograr la claridad visual de Office moderno sin controles de terceros, toda la aplicación comparte `src/TeXSync.App/Themes/DuotoneIcons.xaml`:
- Cada ícono es un `Viewbox` (`16×16` o `20×20`) con un `Canvas` de `24×24` y dos `Path`:
  - **Capa de relleno (`SecondaryGeometry`):** tintada con opacidad `0.25–0.35` según familia semántica (Azul `#2B7CD3` páginas/alineación/formas, Verde `#107C41` tablas/gráficos, Ámbar `#D97706` resaltado/notas/organizar, Violeta `#7C3AED` citas/ecuaciones/revisión, Rojo `#D13438` alertas/errores).
  - **Capa de trazo (`PrimaryGeometry`):** `StrokeThickness="1.75"`, `Round` caps/joins, adaptable automáticamente a los 5 temas (`Claro`, `Sepia`, `Carbón cálido`, `Pizarra mate`, `Noche cálida`).

### 2.3 Control de sincronización bidireccional (`DocumentSyncCoordinator`)
- **Anti-eco estricto:** Toda mutación lleva `(document_id, origin_pane_id, revision: u64)`. Un visor descarta eventos cuyo `origin_pane_id == self.PaneId && revision <= self.AppliedRevision`.
- **Parcheo quirúrgico:** Las mutaciones visuales modifican únicamente el `SourceSpan` del nodo en `.tex`, preservando comentarios `%`, macros personalizadas y formato manual del usuario.
- **Staging de figuras con nombre real:** Toda imagen insertada en Word, PowerPoint o LaTeX se copia a `.texsync/staging/assets/<nombre_real_saneado>` (desambiguación `-2` solo ante colisión SHA-256 diferente; nunca `figura-1.png`), con ancho inicial `0.65\textwidth`, alineación `center` y pie `\caption{}` **opcional** (`None` por defecto).
- **Reactividad de `\documentclass`:** Cambiar entre `article`/`report`/`book` y `\documentclass[aspectratio=169]{beamer}` actualiza el perfil del visor visual y sugiere/ejecuta la conmutación Word ↔ PowerPoint de forma reversible.

---

## 3. Contratos FFI v1 y FlatBuffers Unificados (`ADR-0001`)

Todos los esquemas por visor (`latex_viewer.fbs`, `pdf_sync.fbs`, `word_visual_ir.fbs`, `beamer_ir.fbs`) convergen en el envelope común de `texsync_core.dll`. En particular, **`MoveFigure` y `ReanchorFigure` quedan unificados** en la mutación canónica `UpdateFigurePlacement`.

| Función C ABI (`texsync_core.dll`) | Esquema FlatBuffers | Propósito |
| :--- | :--- | :--- |
| `texsync_ir_apply_mutation` | `word_visual_ir.fbs` / `beamer_ir.fbs` | Aplica `UpdateFigurePlacement`, `CropFigure`, `GroupVisualNodes`, `SetDocumentClass`, `UpsertSlideFrame`, `ApplyBeamerTheme`, etc. |
| `texsync_ir_sync_from_latex` | `latex_viewer.fbs` | Parsea cambios incrementales del editor LaTeX (debounce 100 ms) y difunde deltas al IR y otros visores. |
| `texsync_ir_format_latex` | `latex_viewer.fbs` | Ejecuta el autoformateador incremental (indentación, alineación de `&`, protección de verbatim). |
| `texsync_ir_complete` | `latex_viewer.fbs` | Devuelve ítems contextuales (comandos, entornos, paquetes, `\ref`, `\cite`, `assets/`). |
| `texsync_synctex_load` / `_unload` | — | Carga/libera índice inmutable `.synctex.gz` o `.synctex` en Rust. |
| `texsync_synctex_forward` | `pdf_sync.fbs` | Resuelve `(archivo, línea, col) → Vec<PdfRectPt>` para pulso de resaltado en PDF. |
| `texsync_synctex_reverse` | `pdf_sync.fbs` | Resuelve `(página, x_pt, y_pt, rect_opt) → (NodeId, SourceSpan, archivo, línea)` para resaltar en LaTeX/Word/PowerPoint. |
| `texsync_ir_parse_bibtex` | `citations.fbs` | Parsea bloques BibTeX pegados y detecta duplicados. |
| `texsync_ir_format_citation_preview` | `citations.fbs` | Genera vista previa en vivo (`inline` + `bibliografía`) para `APA`, `IEEE` y `BibTeX`. |
| `texsync_ir_query_citation_usages` | `citations.fbs` | Lista usos exactos de una clave antes de renombrar o eliminar. |
| `texsync_buffer_free` | — | Libera cualquier `FfiByteBuffer` asignado en Rust. |

---

## 4. Rediseño del Menú y Diálogo de Citas

### 4.1 Puntos de entrada
- **Inserción rápida en contexto (`QuickCitationFlyout`):** Atajo `Ctrl+Shift+K`, trigger `@` en Word/PowerPoint o botón `Insertar cita` en `Referencias`. Incluye `AutoSuggestBox` instantáneo (clave, autor, título, año, DOI), lista de hasta 6 coincidencias, inserción con `Enter` y enlaces rápidos `+ Nueva cita…` / `Importar DOI o BibTeX…`.
- **Panel lateral `Citas`:** Filtro instantáneo, selector de estilo activo (`APA` / `IEEE` / `BibTeX`), conteo de usos por entrada (`3 usos` / `Sin usar`), botón de inserción directa y botón `Administrar fuentes`.

### 4.2 Diálogo `CitationManagerDialog` (`ContentDialog`, ancho máx. 860 px)
Usa `SelectorBar` superior con 3 vistas + barra inferior persistente de **Vista previa en vivo**:
1. **Biblioteca del proyecto:** Búsqueda instantánea, filtro por tipo (`Artículo`, `Libro`, `Conferencia`, `Web`, `Sin usar`) y acciones por fila (`Insertar`, `Editar`, `Duplicar`, `Eliminar`).
2. **Alta / Edición manual estructurada:** Selector de tipo (`@article`, `@book`, `@inproceedings`, `@online`/`@misc`), generación automática de `cite_key` limpio y único (`diaz2026texsync`), campos dinámicos validados.
3. **Importar (BibTeX o DOI):**
   - **Pegar BibTeX:** Parseo inmediato en Rust (`texsync_ir_parse_bibtex`) con detección de duplicados por clave/DOI.
   - **Resolver DOI:** `DoiResolverService` en C# consulta `https://doi.org/{doi}` (`Accept: application/x-bibtex`, fallback Crossref JSON) y precarga el formulario editable.
- **Vista previa en vivo (pie persistente):** Conmutador `APA | IEEE | BibTeX` mostrando simultáneamente la cita en texto (`(Díaz, 2026)` / `[1]` / `\cite{...}`) y la entrada bibliográfica formateada.

### 4.3 Integridad referencial (cero `\cite{...}` rotos)
- **Renombrado de clave:** `RenameCitationKey(old_key, new_key)` actualiza atómicamente el `.bib` y todas las apariciones `\cite*` en el proyecto.
- **Eliminación segura:** Si `texsync_ir_query_citation_usages` devuelve `N > 0`, muestra un diálogo de impacto listando secciones/líneas con 3 opciones: **1) Reemplazar por otra clave existente**, **2) Eliminar entrada y limpiar solo esa clave de `\cite{...}`** (eliminando el comando si queda vacío), **3) Cancelar**.

---

## 5. Rediseño del Menú de Configuración (`SettingsWindow`)

Ventana modal/no-modal WinUI 3 (`MicaBackdrop`, `920×680 px`) con `NavigationView` (`PaneDisplayMode="Left"`) y **5 secciones**:

| Sección | Controles clave WinUI 3 | Comportamiento y persistencia |
| :--- | :--- | :--- |
| **1. Apariencia** | `GridView` de los **5 temas** (`Claro`, `Sepia`, `Carbón cálido`, `Pizarra mate`, `Noche cálida`), `ToggleSwitch` **`keep-white-paper`** ("Mantener papel blanco en temas oscuros"), `ComboBox` densidad UI. | Aplicación en caliente sobre `MainWindow`, `WordPageCanvas`, `PdfViewerControl` y `PowerPointCanvas`. |
| **2. Tipografía y Fuentes** | 3 `ComboBox` con vista previa (UI, Edición visual, Código LaTeX), `NumberBox` tamaño/interlineado, `ListView` **Catálogo descargable** (`Inter`, `JetBrains Mono`, `Fira Code`, `Latin Modern`, `Libertinus`, `STIX Two`) con `ProgressBar`. | Descarga e instala en `%LOCALAPPDATA%\TeXSync\Fonts` sin UAC; disponible en Win2D y XeLaTeX/LuaLaTeX. |
| **3. Motor LaTeX y Paquetes** | Tarjeta de estado en vivo (`TinyTeX administrado`, `TeX Live local`, `MiKTeX`, versión, ruta raíz + `Abrir carpeta`), botones **`Instalar` / `Reparar` / `Reinstalar TinyTeX`** (100% C#, cero `.ps1`, con `ProgressBar` y `Expander` de log), `ComboBox` motor (`pdfLaTeX` / `XeLaTeX` / `LuaLaTeX`), `ToggleSwitch` + `InfoBar` **Consentimiento LuaLaTeX**, gestor `tlmgr` (`Instalados` / `Faltantes del proyecto` / `Todos` + `Instalar faltantes`), tarjeta de estado y toggle de **`chktex`**. | `LatexDistributionService` gestiona descargas, `fmtutil-user` y cola secuencial de `tlmgr`; `lua_latex_consent_granted` protege contra scripts Lua no autorizados. |
| **4. Editor y Visores** | `ToggleSwitch` Autocompilación + `NumberBox` retardo ms (`450 ms`), `ToggleSwitch` Regla en Word, `ToggleSwitch` Sincronización SyncTeX, **Formato de figuras por defecto** (`0.65\textwidth`, alineación `Centro`, pie opcional `Off`, colocación `htbp`), switches de autoformateo y corrector ortográfico. | Sincroniza preferencias al vuelo con todos los visores abiertos. |
| **5. Proyecto y Guardado** | `ToggleSwitch` Autoguardado + intervalo en segundos, carpeta staging (`.texsync/staging/assets/`) con limpieza de archivos huérfanos, estado y botón **Asociar `.tsync`** (escribe en `HKCU\Software\Classes\.tsync` sin UAC + `SHChangeNotify`). | Persiste globales en `%APPDATA%\TeXSync\settings.json` y overrides en `.texsync/project.json`. |

---

## 6. Hoja de Ruta Maestra para Codex (Ejecución Visor por Visor)

Cada fase se valida localmente con `cargo test --workspace` y `dotnet build` / `dotnet test` (y `dotnet run --project tools/TeXSync.Tools -- verify`).

| Fase | Entregable y Spec de referencia | Criterio de cierre |
| :--- | :--- | :--- |
| **Fase 0 — Cimientos compartidos** | `DuotoneIcons.xaml`, `DocumentSyncCoordinator` (anti-eco `origin_pane_id` + `revision`), `AssetStagingService` (nombre real + SHA-256), `SettingsWindow` (5 secciones + `LatexDistributionService` sin `.ps1`). | Compilación verde; detección de TinyTeX/TeX Live y `chktex` operativa; los 5 temas + `keep-white-paper` aplican en caliente. |
| **Fase 1 — Visor LaTeX** | Implementar según `01_Spec_Visor_LaTeX.md`. | Soporte universal de paquetes/entornos, `chktex` + Quick-Fixes (`tlmgr`), autoformateo incremental, autocompletado contextual y parcheo quirúrgico sin perder comentarios. |
| **Fase 2 — Visor PDF** | Implementar según `02_Spec_Visor_PDF.md`. | Renderizado double-buffer sin parpadeo, `keep-white-paper`, resaltado/selección interactiva PDF → LaTeX/Word/PowerPoint y pulso ForwardSync. |
| **Fase 3 — Visor Word** | Implementar según `03_Spec_Visor_Word.md` + `CitationManagerDialog`. | 7 pestañas + 3 contextuales con íconos duotono, galerías de Estilos/Temas, movimiento libre, recorte `trim`/`clip`, agrupación `subfigure`/`tikzpicture`, autoformateo y citas seguras. |
| **Fase 4 — Visor PowerPoint (Beamer 16:9)** | Implementar según `04_Spec_Visor_PowerPoint.md`. | Ribbon completo de diapositivas + contextuales, galería de temas Beamer, formas TikZ, recorte, agrupación, guías inteligentes, notas `\note{}` y sugerencias ante `Overfull \vbox`. |
