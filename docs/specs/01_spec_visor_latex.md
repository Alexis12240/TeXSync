# Especificación Técnica: Visor LaTeX de TeXSync

**Stack:** .NET 10 · WinUI 3 (`Microsoft.UI.Xaml.Controls`) · Win2D (`Microsoft.Graphics.Canvas`) · Rust (`texsync_core.dll` + `texsync-ir`) · FFI v1 C ABI + FlatBuffers (`ADR-0001`).  
**Restricciones:** Licencia **Apache-2.0** · Cero scripts `.ps1` (tooling en `tools/TeXSync.Tools`) · Cero GitHub Actions · Controles 100% nativos WinUI 3/Win2D · Chrome global y panel lateral (`Archivos | Esquema | Citas | Flujos` + acordeón `Esquema ^`) intactos.

---

## 1. Arquitectura y Flujo de Datos del Visor LaTeX

### 1.1 Capas y responsabilidades

| Capa | Ruta | Tecnología | Responsabilidad |
| :--- | :--- | :--- | :--- |
| Superficie UI y barra | `src/TeXSync.App/Views/LatexViewerControl.xaml` | WinUI 3 (`RichEditBox`, `CommandBar`, `Popup`, `TeachingTip`) | Edición nativa UTF-8/IME, barra limpia de 38 px con íconos vectoriales duotono, popups de autocompletado y Quick-Fixes. |
| Capa gráfica superpuesta | `src/TeXSync.App/Controls/LatexOverlayCanvas.cs` | Win2D (`CanvasControl`) | Subrayados ondulados de diagnósticos (`chktex`/compilador), numeración de líneas/plegado, guías de indentación y bandas de resaltado cruzado SyncTeX/IR. |
| ViewModel y servicios C# | `src/TeXSync.App/Services/Latex/` | .NET 10, C# | Debounce 100 ms, control anti-eco (`origin_pane_id` + `revision`), ejecución asíncrona de `chktex` y `tlmgr`. |
| Contrato FFI v1 | `core/schemas/latex_viewer.fbs`, `core/crates/texsync-ffi` | C ABI + FlatBuffers (`ADR-0001`) | Serialización de AST, diagnósticos, ediciones quirúrgicas, autocompletado y resaltados cruzados. |
| Motor Universal LaTeX e IR | `core/crates/texsync-ir/src/latex/` | Rust | Grafo multifichero, tabla de símbolos, autoformateador incremental, analizador proactivo y parcheo quirúrgico. |

### 1.2 Soporte universal del ecosistema LaTeX

| Capacidad | Implementación en `texsync-ir` y `texsync-pkg` |
| :--- | :--- |
| Cualquier `\documentclass` | Parser agnóstico (`article`, `report`, `book`, `beamer`, `memoir`, `IEEEtran`, `revtex4-2`, `elsarticle`, `standalone` y `.cls` locales); emite `DocumentClassProfile` para reactividad en Word/PowerPoint. |
| Multilingüe y motores | Detecta `% !TeX program = pdflatex|xelatex|lualatex`, `babel`, `polyglossia`, `fontspec`; valida UTF-8 y propone cambio automático a XeLaTeX/LuaLaTeX si se usa `fontspec`. |
| Bloques de código | Reconoce entornos verbatim (`verbatim`, `lstlisting`, `minted`, `Verbatim`) para no alterar su formato interno y advierte si `minted` requiere `-shell-escape`. |
| Gráficos y matemáticas | Reglas para `tikz`, `pgfplots`, `graphicx`, `amsmath`, `mathtools`, `siunitx`; alinea `&` en `tabular`, `align`, `cases`, matrices. |
| Bibliografía | Escanea `\addbibresource{...}` (`biblatex`) y `\bibliography{...}` (`bibtex`/`natbib`) para autocompletar `\cite*` y marcar claves inexistentes. |
| Macros personalizadas | Indexa `\newcommand`, `\renewcommand`, `\providecommand`, `\DeclareMathOperator` y `\newenvironment` con aridad `[n]` en `ProjectSymbolTable`. |
| Proyectos multifichero | Construye `ProjectGraph` desde el archivo raíz (`\documentclass` o `% !TeX root = ...`) siguiendo `\input`, `\include`, `\subfile` e `\import`. |

### 1.3 Flujo bidireccional y anti-bucle de eco

1. El usuario escribe en `RichEditBox` → `LatexEditorViewModel` aplica debounce de **100 ms** y envía `SyncDocumentRequest` con `origin_pane_id = "pane_latex"` y `revision = ++localRevision`.
2. `texsync-ir` actualiza `ProjectGraph`, `ProjectSymbolTable` y el IR canónico conservando los `SourceSpan` UTF-8 exactos, y difunde deltas a PDF, Word y PowerPoint.
3. Cuando Word o PowerPoint modifica un nodo, `DefaultSurgicalPatcher` produce un `SurgicalPatchBatch` con los rangos mínimos a reemplazar. El Visor LaTeX aplica las ediciones de atrás hacia adelante sin tocar comentarios `%` ni macros externas, suprime temporalmente el debounce y actualiza `appliedRevision`.
4. Cuando el usuario resalta un fragmento en el **Visor PDF** (SyncTeX reverse) o selecciona un nodo en **Word/PowerPoint**, llega `CrossPaneHighlightEvent` y `LatexOverlayCanvas` dibuja una banda translúcida sobre el rango exacto y hace scroll suave hacia él.

---

## 2. Contrato FlatBuffers (`core/schemas/latex_viewer.fbs`)

```fbs
// SPDX-License-Identifier: Apache-2.0
namespace TeXSync.Ipc.Latex;

enum TexEngine : ubyte { Auto = 0, PdfLatex = 1, XeLatex = 2, LuaLatex = 3 }
enum DiagnosticSeverity : ubyte { Error = 0, Warning = 1, Info = 2, Hint = 3 }
enum DiagnosticSource : ubyte { Parser = 0, Chktex = 1, Compiler = 2, ProactiveAdvisor = 3 }
enum QuickFixKind : ubyte { TextReplace = 0, InstallPackage = 1, SwitchEngine = 2, InsertUsePackage = 3 }
enum CompletionKind : ubyte { Command = 0, Environment = 1, Package = 2, Label = 3, Citation = 4, AssetPath = 5, CustomMacro = 6 }
enum PaneKind : ubyte { Latex = 0, Pdf = 1, Word = 2, PowerPoint = 3 }

struct ByteSpan { start: uint32; end: uint32; }
struct LineCol { line: uint32; column: uint32; }

table TextEdit {
  file_id: string (required);
  span: ByteSpan;
  replacement: string (required);
}

table QuickFix {
  id: string (required);
  title: string (required);
  kind: QuickFixKind;
  edits: [TextEdit];
  package_name: string;
  target_engine: TexEngine = Auto;
  is_preferred: bool = false;
}

table Diagnostic {
  id: string (required);
  file_id: string (required);
  span: ByteSpan;
  range_start: LineCol;
  range_end: LineCol;
  severity: DiagnosticSeverity;
  source: DiagnosticSource;
  code: string;
  message: string (required);
  quick_fixes: [QuickFix];
}

table CompletionItem {
  label: string (required);
  insert_text: string (required);
  detail: string;
  documentation: string;
  kind: CompletionKind;
  replace_span: ByteSpan;
  sort_priority: uint16 = 100;
}

table SyncDocumentRequest {
  document_id: string (required);
  file_id: string (required);
  origin_pane_id: string (required);
  revision: uint64;
  utf8_content: string (required);
  preferred_engine: TexEngine = Auto;
}

table SurgicalPatchBatch {
  document_id: string (required);
  origin_pane_id: string (required);
  revision: uint64;
  edits: [TextEdit];
  highlight_spans: [ByteSpan];
}

table CrossPaneHighlightEvent {
  document_id: string (required);
  file_id: string (required);
  source_pane: PaneKind;
  ir_node_id: string;
  span: ByteSpan;
  line_start: uint32;
  line_end: uint32;
  persist: bool = false;
}

table FormatRequest {
  document_id: string (required);
  file_id: string (required);
  utf8_content: string (required);
  target_span: ByteSpan;
  indent_spaces: uint8 = 2;
  align_ampersands: bool = true;
}

table FormatResponse { edits: [TextEdit]; }

union LatexMessagePayload {
  SyncDocumentRequest,
  SurgicalPatchBatch,
  CrossPaneHighlightEvent,
  FormatRequest,
  FormatResponse
}

table LatexEnvelope {
  schema_version: uint16 = 1;
  payload: LatexMessagePayload;
}

root_type LatexEnvelope;
```

---

## 3. Núcleo Rust (`core/crates/texsync-ir/src/latex/`)

### 3.1 Control anti-eco y parcheo quirúrgico (`surgical_sync.rs`)

```rust
// SPDX-License-Identifier: Apache-2.0
use std::collections::{BTreeMap, HashMap};

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct SourceSpan {
    pub start: usize,
    pub end: usize,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TextEdit {
    pub file_id: String,
    pub span: SourceSpan,
    pub replacement: String,
}

#[derive(Debug, Default)]
pub struct SyncRevisionGuard {
    last_revision_by_doc: HashMap<String, (u64, String)>,
}

impl SyncRevisionGuard {
    pub fn should_accept(&mut self, doc_id: &str, origin_pane_id: &str, revision: u64) -> bool {
        if let Some((last_rev, last_origin)) = self.last_revision_by_doc.get(doc_id) {
            if revision < *last_rev || (revision == *last_rev && last_origin == origin_pane_id) {
                return false;
            }
        }
        self.last_revision_by_doc
            .insert(doc_id.to_owned(), (revision, origin_pane_id.to_owned()));
        true
    }
}

pub fn apply_surgical_edits(source: &str, edits: &[TextEdit]) -> Result<String, String> {
    let mut sorted: Vec<&TextEdit> = edits.iter().collect();
    sorted.sort_by(|a, b| b.span.start.cmp(&a.span.start));

    for pair in sorted.windows(2) {
        if pair[1].span.end > pair[0].span.start {
            return Err("Ediciones quirúrgicas solapadas".into());
        }
    }

    let mut out = source.to_owned();
    for edit in sorted {
        let (s, e) = (edit.span.start, edit.span.end);
        if s > e || e > out.len() || !out.is_char_boundary(s) || !out.is_char_boundary(e) {
            return Err(format!("Span inválido [{s}..{e})"));
        }
        out.replace_range(s..e, &edit.replacement);
    }
    Ok(out)
}

pub fn map_node_to_edit(
    ir_spans: &BTreeMap<String, (String, SourceSpan)>,
    node_id: &str,
    new_latex: &str,
) -> Option<TextEdit> {
    ir_spans.get(node_id).map(|(file_id, span)| TextEdit {
        file_id: file_id.clone(),
        span: *span,
        replacement: new_latex.to_owned(),
    })
}
```

### 3.2 Autoformateador incremental (`formatter.rs`)

Respeta entornos verbatim (`verbatim`, `lstlisting`, `minted`, `Verbatim`), indenta bloques `\begin{...}`/`\end{...}` y alinea columnas `&` en `tabular`, `tabularx`, `align`, `cases` y matrices:

```rust
// SPDX-License-Identifier: Apache-2.0
use super::surgical_sync::{SourceSpan, TextEdit};

const VERBATIM_ENVS: &[&str] = &["verbatim", "lstlisting", "minted", "Verbatim"];
const ALIGN_ENVS: &[&str] = &["tabular", "tabularx", "align", "align*", "bmatrix", "pmatrix", "cases"];

pub fn format_latex_span(
    file_id: &str,
    source: &str,
    target: Option<SourceSpan>,
    indent_spaces: u8,
    align_ampersands: bool,
) -> Vec<TextEdit> {
    let range = target.unwrap_or(SourceSpan { start: 0, end: source.len() });
    if range.end > source.len() || !source.is_char_boundary(range.start) || !source.is_char_boundary(range.end) {
        return Vec::new();
    }

    let slice = &source[range.start..range.end];
    let mut indent = 0usize;
    let mut in_verbatim = false;
    let mut in_align = false;
    let mut align_buf: Vec<String> = Vec::new();
    let mut out_lines: Vec<String> = Vec::new();

    for raw in slice.lines() {
        let trimmed = raw.trim();
        if VERBATIM_ENVS.iter().any(|e| trimmed.starts_with(&format!("\\end{{{e}}}"))) {
            in_verbatim = false;
        }
        if in_verbatim {
            out_lines.push(raw.to_owned());
            continue;
        }
        if trimmed.starts_with("\\end{") && indent > 0 {
            indent -= 1;
        }
        if in_align && ALIGN_ENVS.iter().any(|e| trimmed.starts_with(&format!("\\end{{{e}}}"))) {
            if align_ampersands {
                out_lines.extend(align_ampersand_block(&align_buf));
            } else {
                out_lines.extend(align_buf.drain(..));
            }
            align_buf.clear();
            in_align = false;
        }

        let line = if trimmed.is_empty() {
            String::new()
        } else {
            format!("{}{}", " ".repeat(indent * indent_spaces as usize), trimmed)
        };

        if in_align { align_buf.push(line); } else { out_lines.push(line); }

        if trimmed.starts_with("\\begin{") {
            if VERBATIM_ENVS.iter().any(|e| trimmed.starts_with(&format!("\\begin{{{e}}}"))) {
                in_verbatim = true;
            } else {
                if ALIGN_ENVS.iter().any(|e| trimmed.starts_with(&format!("\\begin{{{e}}}"))) {
                    in_align = true;
                }
                indent += 1;
            }
        }
    }
    out_lines.extend(align_buf);

    let mut replacement = out_lines.join("\n");
    if slice.ends_with('\n') { replacement.push('\n'); }
    if replacement == slice {
        Vec::new()
    } else {
        vec![TextEdit { file_id: file_id.to_owned(), span: range, replacement }]
    }
}

fn align_ampersand_block(lines: &[String]) -> Vec<String> {
    let split: Vec<Vec<&str>> = lines.iter().map(|l| l.split('&').map(|c| c.trim_end()).collect()).collect();
    let max_cols = split.iter().map(|r| r.len()).max().unwrap_or(0);
    if max_cols <= 1 { return lines.to_vec(); }

    let mut widths = vec![0usize; max_cols];
    for row in &split {
        if row.len() <= 1 { continue; }
        for (i, cell) in row.iter().enumerate().take(row.len() - 1) {
            widths[i] = widths[i].max(cell.chars().count());
        }
    }

    split.into_iter().map(|row| {
        if row.len() <= 1 { return row.join(""); }
        let mut s = String::new();
        for (i, cell) in row.iter().enumerate() {
            if i == 0 {
                s.push_str(cell);
                let pad = widths[i].saturating_sub(cell.chars().count());
                s.push_str(&" ".repeat(pad));
            } else if i + 1 == row.len() {
                s.push_str(" & ");
                s.push_str(cell.trim_start());
            } else {
                let c = cell.trim();
                s.push_str(" & ");
                s.push_str(c);
                let pad = widths[i].saturating_sub(c.chars().count());
                s.push_str(&" ".repeat(pad));
            }
        }
        s
    }).collect()
}
```

### 3.3 Analizador proactivo y Quick-Fixes (`analyzer.rs`)
- `TSX001`: Recomienda `\usepackage{booktabs}` ante `\begin{tabular}` con `\hline` (Quick-Fix inserta el paquete en preámbulo).
- `TSX002`: Detecta `\includegraphics` sin `width=`/`scale=` y ofrece insertar `[width=0.65\textwidth]`.
- `TSX003`: Detecta `fontspec`/`polyglossia` bajo `pdfLaTeX` y ofrece cambiar motor a `XeLaTeX` o `LuaLaTeX`.
- `TSX004`: Detecta `File '<pkg>.sty' not found` del compilador y genera Quick-Fix `InstallPackage(<pkg>)` conectado a `tlmgr`.
- `TSX005`: Detecta entornos `\begin{X}` sin cierre `\end{X}` o claves `\cite{...}` inexistentes en `.bib`.

---

## 4. Servicios C# (.NET 10) y XAML WinUI 3

### 4.1 Servicios principales (`src/TeXSync.App/Services/Latex/`)

```csharp
// SPDX-License-Identifier: Apache-2.0
namespace TeXSync.App.Services.Latex;

public sealed record LatexDiagnosticItem(
    string Id, string FileId, uint StartByte, uint EndByte,
    uint Line, uint Column, string Severity, string Source,
    string Code, string Message, IReadOnlyList<LatexQuickFixItem> QuickFixes);

public sealed record LatexQuickFixItem(
    string Id, string Title, string Kind, string? PackageName, bool IsPreferred);

public sealed record LatexCompletionCandidate(
    string Label, string InsertText, string Detail, string Kind, ushort Priority);

public interface ILatexCompletionService
{
    Task<IReadOnlyList<LatexCompletionCandidate>> GetCompletionsAsync(
        string documentId, string fileId, int cursorOffset, string? triggerChar, CancellationToken ct);
}

public interface IChktexDiagnosticsService
{
    Task<IReadOnlyList<LatexDiagnosticItem>> RunChktexAsync(
        string fileId, string utf8Content, string projectRoot, CancellationToken ct);
}

public sealed class LatexEditorViewModel
{
    private const string OriginPaneId = "pane_latex";
    private ulong _localRevision;
    private ulong _appliedRevision;
    private bool _isApplyingSurgicalPatch;
    private CancellationTokenSource? _debounceCts;

    public async Task OnUserTextChangedAsync(string docId, string fileId, string utf8Text, Func<ulong, string, Task> syncToIr)
    {
        if (_isApplyingSurgicalPatch) return;
        _debounceCts?.Cancel();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        try
        {
            await Task.Delay(100, token);
            var rev = ++_localRevision;
            await syncToIr(rev, OriginPaneId);
            _appliedRevision = rev;
        }
        catch (OperationCanceledException) { }
    }

    public bool ShouldApplyExternalPatch(string originPaneId, ulong revision)
        => !(originPaneId == OriginPaneId && revision <= _appliedRevision);

    public void BeginSurgicalPatch(ulong revision)
    {
        _isApplyingSurgicalPatch = true;
        _appliedRevision = Math.Max(_appliedRevision, revision);
    }

    public void EndSurgicalPatch() => _isApplyingSurgicalPatch = false;
}
```

### 4.2 Barra limpia del Visor LaTeX y Popups (`LatexViewerControl.xaml`)

```xml
<UserControl
    x:Class="TeXSync.App.Views.LatexViewerControl"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:canvas="using:Microsoft.Graphics.Canvas.UI.Xaml">
    <Grid RowDefinitions="38,*">
        <!-- Barra especializada limpia de 38 px -->
        <CommandBar Grid.Row="0" DefaultLabelPosition="Right" Background="{ThemeResource LayerFillColorDefaultBrush}">
            <AppBarButton Label="Formatear" Click="OnFormatClick" ToolTipService.ToolTip="Autoformatear LaTeX (Shift+Alt+F)">
                <AppBarButton.Icon><FontIcon Glyph="&#xE8A9;"/></AppBarButton.Icon>
            </AppBarButton>
            <AppBarButton Label="Buscar" Click="OnFindReplaceClick" ToolTipService.ToolTip="Buscar y reemplazar (Ctrl+F)">
                <AppBarButton.Icon><FontIcon Glyph="&#xE721;"/></AppBarButton.Icon>
            </AppBarButton>
            <AppBarToggleButton Label="Ajuste" IsChecked="{x:Bind ViewModel.WordWrap, Mode=TwoWay}">
                <AppBarToggleButton.Icon><FontIcon Glyph="&#xE8E4;"/></AppBarToggleButton.Icon>
            </AppBarToggleButton>
            <AppBarSeparator/>
            <AppBarButton Label="Insertar">
                <AppBarButton.Icon><FontIcon Glyph="&#xE710;"/></AppBarButton.Icon>
                <AppBarButton.Flyout>
                    <MenuFlyout>
                        <MenuFlyoutItem Text="Figura (staging real, 0.65\textwidth)" Click="OnInsertFigureSnippet"/>
                        <MenuFlyoutItem Text="Tabla (booktabs)" Click="OnInsertTableSnippet"/>
                        <MenuFlyoutItem Text="Ecuación (align)" Click="OnInsertEquationSnippet"/>
                        <MenuFlyoutItem Text="Cita (\cite)" Click="OnOpenQuickCitation"/>
                        <MenuFlyoutItem Text="Bloque de código (listings)" Click="OnInsertCodeSnippet"/>
                    </MenuFlyout>
                </AppBarButton.Flyout>
            </AppBarButton>
            <AppBarSeparator/>
            <AppBarButton x:Name="DiagnosticsButton" Label="chktex" Click="OnShowDiagnosticsFlyout">
                <AppBarButton.Icon><FontIcon Glyph="&#xE7BA;"/></AppBarButton.Icon>
            </AppBarButton>
            <AppBarButton Label="Compilar" Click="OnCompileClick">
                <AppBarButton.Icon><FontIcon Glyph="&#xE768;"/></AppBarButton.Icon>
            </AppBarButton>
        </CommandBar>

        <!-- Superficie nativa RichEditBox + Win2D Overlay -->
        <Grid Grid.Row="1">
            <RichEditBox x:Name="CodeEditor" FontFamily="JetBrains Mono" FontSize="13.5"
                         TextWrapping="NoWrap" AcceptsReturn="True" TextChanged="OnCodeTextChanged"/>
            <canvas:CanvasControl x:Name="OverlayCanvas" IsHitTestVisible="False" Draw="OnOverlayDraw"/>

            <!-- Popup nativo de autocompletado -->
            <Popup x:Name="CompletionPopup" IsLightDismissEnabled="True">
                <Border Background="{ThemeResource AcrylicBackgroundFillColorDefaultBrush}"
                        BorderBrush="{ThemeResource SurfaceStrokeColorDefaultBrush}"
                        BorderThickness="1" CornerRadius="6" Width="340" MaxHeight="240" Padding="4">
                    <ListView x:Name="CompletionList" SelectionMode="Single" IsItemClickEnabled="True"
                              ItemClick="OnCompletionItemClick"/>
                </Border>
            </Popup>

            <!-- TeachingTip para Quick-Fixes en 1 clic -->
            <TeachingTip x:Name="QuickFixTip" Title="Sugerencia rápida" IsLightDismissEnabled="True">
                <StackPanel x:Name="QuickFixActionsPanel" Spacing="6"/>
            </TeachingTip>
        </Grid>
    </Grid>
</UserControl>
```

---

## 5. Plan de Implementación por Fases para Codex

| Sub-fase | Tareas concretas | Criterios de aceptación |
| :--- | :--- | :--- |
| **1A — Esquema y núcleo IR** | Compilar `latex_viewer.fbs` con `flatc`; implementar `ProjectSymbolTable`, `SyncRevisionGuard`, `apply_surgical_edits`, `format_latex_span` y `ProactiveLatexAnalyzer` en `crates/texsync-ir`. | `cargo test -p texsync-ir` verde; tests de parcheo quirúrgico conservan comentarios `%`; formateador no altera entornos `minted`/`lstlisting`/`verbatim`. |
| **1B — `chktex` y autocompletado** | Implementar `ChktexDiagnosticsService` (parseo de formato `file:line:col:code:msg`), `LatexCompletionService` (comandos, paquetes instalados, `\ref`, `\cite`, rutas de `assets/`) y Quick-Fix de instalación de paquetes vía `tlmgr`. | Diagnósticos `chktex` + compilador aparecen con subrayado ondulado en Win2D; clic en Quick-Fix instala paquete o inserta `\usepackage{...}`. |
| **1C — UI nativa y Sync cruzado** | Construir `LatexViewerControl.xaml` + `LatexOverlayCanvas.cs` con debounce 100 ms, control anti-eco y respuesta a `CrossPaneHighlightEvent` desde PDF/Word/PowerPoint. | `dotnet build` sin warnings XAML; editar en Word actualiza `.tex` sin bucle de eco; resaltar en PDF enfoca e ilumina la línea exacta en LaTeX. |
