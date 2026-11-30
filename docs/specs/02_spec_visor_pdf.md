# Especificación Técnica: Visor PDF de TeXSync (Visualización + Resaltado Cruzado)

**Stack:** .NET 10 · WinUI 3 (`Microsoft.UI.Xaml.Controls`) · Win2D (`Microsoft.Graphics.Canvas`) · `Windows.Data.Pdf` · Rust (`texsync_core.dll` + `texsync-synctex` + `texsync-ir`) · FFI v1 C ABI + FlatBuffers (`ADR-0001`).  
**Restricciones:** Licencia **Apache-2.0** · Cero scripts `.ps1` · Cero GitHub Actions · Controles 100% nativos · Chrome global y panel lateral intactos.

---

## 1. Propósito y Arquitectura del Visor PDF

El Visor PDF se enfoca exclusivamente en dos tareas ejecutadas a nivel nativo:
1. **Visualización de alta precisión sin parpadeo:** rasterización HiDPI en `CanvasVirtualControl` con doble buffer atómico al recompilar, soporte de `keep-white-paper` en temas oscuros, modo página continua / doble página y zoom fluido.
2. **Resaltado y selección interactiva para sincronización cruzada:** al hacer clic, seleccionar texto o arrastrar una caja de resaltado sobre cualquier párrafo, ecuación, figura, tabla o cita en el PDF, TeXSync fija un resaltado translúcido y **ilumina y enfoca instantáneamente el elemento exacto en el otro visor abierto** (`LaTeX`, `Word` o `PowerPoint`), y viceversa (un pulso suave sigue al cursor desde el editor hacia el PDF).

### 1.1 Capas y responsabilidades

| Capa | Módulo / Archivo | Responsabilidad exacta |
| :--- | :--- | :--- |
| Rust SyncTeX | `core/crates/texsync-synctex` | Parseo puro en Rust de `.synctex.gz` y `.synctex`, índice espacial por página e índice `(archivo, línea) → cajas`. |
| Rust IR Bridge | `core/crates/texsync-ir` | Cruce `(archivo, línea, col) ↔ (NodeId, SourceSpan, IrNodeKind)` para párrafos, ecuaciones, figuras, tablas, citas y frames. |
| Rust FFI v1 | `core/crates/texsync-ffi/src/pdf_sync.rs` | Exportación C ABI (`texsync_synctex_load`, `_unload`, `_forward`, `_reverse`) con respuestas FlatBuffers. |
| Esquema binario | `core/schemas/pdf_sync.fbs` | Contrato `ForwardSyncResponse`, `ReverseSyncResponse`, `PdfRectPt` y `SourceSpan`. |
| Render Double-Buffer | `src/TeXSync.App/Services/Pdf/PdfDoubleBufferedDocumentService.cs` | Carga de PDF en `InMemoryRandomAccessStream` (sin bloquear el archivo en disco), caché LRU de `CanvasBitmap` y swap atómico sin parpadeo. |
| Capa Win2D de resaltado | `src/TeXSync.App/Controls/Pdf/PdfSyncHighlightLayer.cs` | Dibuja `PinnedHighlight`, `ForwardPulse` animado, `DragMarquee` y filtro de inversión cuando `keep-white-paper == false`. |
| Control WinUI 3 | `src/TeXSync.App/Controls/Pdf/PdfViewerControl.xaml(.cs)` | Barra limpia de `38 px`, `ScrollViewer` + `CanvasVirtualControl` y conexión al bus `IWorkspaceSyncBus`. |

### 1.2 Pipeline sin parpadeo al recompilar (Double-Buffer Swap)

1. El compilador termina `main.pdf` y `main.synctex.gz`.
2. `PdfDoubleBufferedDocumentService` lee `main.pdf` en memoria (`InMemoryRandomAccessStream`) para que Windows nunca bloquee el archivo en la siguiente compilación y abre `PdfDocument` con `DocumentVersion = N + 1`.
3. En paralelo, Rust recarga `main.synctex.gz` vía `texsync_synctex_load` en un `Arc<SyncTexIndex>` inmutable.
4. Mientras se pre-rasterizan en segundo plano únicamente las páginas visibles (±1 página) a `DIPs * RasterizationScale * ZoomFactor` (tope `4096 px`), el usuario sigue viendo la versión `N` sin pantalla blanca ni salto de scroll.
5. Cuando las páginas visibles de `N + 1` están listas, el hilo UI hace swap atómico preservando `(pageIndex, normalizedOffsetY)` y llama a `PdfCanvas.Invalidate()`.

---

## 2. Contrato FlatBuffers (`core/schemas/pdf_sync.fbs`)

```fbs
// SPDX-License-Identifier: Apache-2.0
namespace texsync.ffi.pdf_sync;

enum IrNodeKind : ubyte {
  Unknown = 0, Paragraph = 1, Heading = 2, MathInline = 3, MathBlock = 4,
  Figure = 5, Table = 6, Citation = 7, ListItem = 8, Footnote = 9, SlideFrame = 10
}

enum SyncMatchQuality : ubyte { Exact = 0, NearestLine = 1, FallbackBlock = 2, NotFound = 3 }

struct PdfRectPt {
  page: uint32;        // 1-based
  x: float32;          // PostScript points (72 pt/in), origen superior izquierdo
  y: float32;
  width: float32;
  height: float32;
}

struct SourceSpan {
  start_byte: uint32;
  end_byte: uint32;
  start_line: uint32;
  start_col: uint32;
  end_line: uint32;
  end_col: uint32;
}

table ForwardSyncResponse {
  quality: SyncMatchQuality = NotFound;
  node_id: string;
  node_kind: IrNodeKind = Unknown;
  rects: [PdfRectPt];
  resolved_file: string;
  resolved_line: uint32;
}

table ReverseSyncResponse {
  quality: SyncMatchQuality = NotFound;
  node_id: string;
  node_kind: IrNodeKind = Unknown;
  span: SourceSpan;
  source_file: string;
  line: uint32;
  column: uint32;
  matched_rects: [PdfRectPt]; // Cajas exactas para pintar PinnedHighlight
}

root_type ReverseSyncResponse;
```

---

## 3. Motor SyncTeX en Rust y API FFI v1

### 3.1 `core/crates/texsync-synctex/src/lib.rs` (núcleo de resolución)

```rust
// SPDX-License-Identifier: Apache-2.0
use std::collections::HashMap;
use std::fs::File;
use std::io::{BufRead, BufReader};
use std::path::{Path, PathBuf};
use flate2::read::GzDecoder;
use texsync_ir::{IrDocument, IrNodeKind, NodeId, SourceSpan};

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct PdfHighlightRect {
    pub page: u32,
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
}

#[derive(Debug, Clone, Copy)]
struct SyncBox {
    tag: u32,
    line: u32,
    col: u32,
    rect: PdfHighlightRect,
    is_hbox: bool,
}

pub struct ForwardSyncResult {
    pub node_id: Option<NodeId>,
    pub node_kind: IrNodeKind,
    pub rects: Vec<PdfHighlightRect>,
    pub resolved_file: String,
    pub resolved_line: u32,
}

pub struct ReverseSyncResult {
    pub node_id: Option<NodeId>,
    pub node_kind: IrNodeKind,
    pub span: SourceSpan,
    pub source_file: String,
    pub line: u32,
    pub column: u32,
    pub matched_rects: Vec<PdfHighlightRect>,
}

pub struct SyncTexIndex {
    inputs: HashMap<u32, PathBuf>,
    path_to_tag: HashMap<String, u32>,
    pages: HashMap<u32, Vec<SyncBox>>,
    by_tag_line: HashMap<(u32, u32), Vec<PdfHighlightRect>>,
}

impl SyncTexIndex {
    pub fn load(path: &Path) -> Result<Self, std::io::Error> {
        let file = File::open(path)?;
        let is_gz = path.extension().and_then(|e| e.to_str())
            .map(|e| e.eq_ignore_ascii_case("gz")).unwrap_or(false);
        if is_gz { Self::parse(BufReader::new(GzDecoder::new(file))) }
        else { Self::parse(BufReader::new(file)) }
    }

    pub fn forward_sync(&self, file: &str, line: u32, col: u32, ir: Option<&IrDocument>) -> Option<ForwardSyncResult> {
        let tag = self.resolve_tag(file)?;
        let (resolved_line, raw) = self.by_tag_line.get(&(tag, line)).map(|r| (line, r.as_slice()))
            .or_else(|| (1..=3).find_map(|d| {
                self.by_tag_line.get(&(tag, line.saturating_sub(d))).map(|r| (line.saturating_sub(d), r.as_slice()))
                    .or_else(|| self.by_tag_line.get(&(tag, line + d)).map(|r| (line + d, r.as_slice())))
            }))?;

        let (node_id, node_kind) = ir
            .and_then(|doc| doc.resolve_node_at_line_col(file, resolved_line, col))
            .map(|n| (Some(n.id.clone()), n.kind))
            .unwrap_or((None, IrNodeKind::Unknown));

        Some(ForwardSyncResult {
            node_id, node_kind, rects: merge_adjacent_rects(raw),
            resolved_file: file.to_string(), resolved_line,
        })
    }

    pub fn reverse_sync(
        &self, page: u32, x_pt: f32, y_pt: f32,
        selection_rect: Option<PdfHighlightRect>, ir: Option<&IrDocument>,
    ) -> Option<ReverseSyncResult> {
        let boxes = self.pages.get(&page)?;
        let chosen: Vec<&SyncBox> = match selection_rect {
            Some(sel) => {
                let hits: Vec<&SyncBox> = boxes.iter().filter(|b| b.is_hbox && rects_intersect(b.rect, sel)).collect();
                if hits.is_empty() { nearest_box(boxes, x_pt, y_pt).into_iter().collect() } else { hits }
            }
            None => nearest_box(boxes, x_pt, y_pt).into_iter().collect(),
        };

        let primary = *chosen.first()?;
        let source_file = self.inputs.get(&primary.tag).map(|p| p.to_string_lossy().into_owned()).unwrap_or_default();
        let min_line = chosen.iter().map(|b| b.line).min().unwrap_or(primary.line);
        let max_line = chosen.iter().map(|b| b.line).max().unwrap_or(primary.line);

        let (node_id, node_kind, span) = ir
            .and_then(|doc| doc.resolve_node_for_line_range(&source_file, min_line, max_line))
            .map(|n| (Some(n.id.clone()), n.kind, n.span))
            .unwrap_or_else(|| (None, IrNodeKind::Unknown, SourceSpan::from_lines(min_line, max_line, primary.col)));

        let matched_rects = merge_adjacent_rects(&chosen.iter().map(|b| b.rect).collect::<Vec<_>>());
        Some(ReverseSyncResult {
            node_id, node_kind, span, source_file, line: min_line, column: primary.col, matched_rects,
        })
    }

    fn resolve_tag(&self, file: &str) -> Option<u32> {
        let key = file.replace('\\', "/").trim_start_matches("./").to_ascii_lowercase();
        self.path_to_tag.get(&key).copied().or_else(|| {
            self.path_to_tag.iter().find(|(k, _)| k.ends_with(&key) || key.ends_with(k.as_str())).map(|(_, &t)| t)
        })
    }

    fn parse<R: BufRead>(reader: R) -> Result<Self, std::io::Error> {
        // Parseo estándar SyncTeX v1: Input:<tag>:<path>, Unit, Magnification, X/Y Offset, {<page>, cajas ( [ h v $ x
        let mut inputs = HashMap::new();
        let mut path_to_tag = HashMap::new();
        let mut pages: HashMap<u32, Vec<SyncBox>> = HashMap::new();
        let mut by_tag_line: HashMap<(u32, u32), Vec<PdfHighlightRect>> = HashMap::new();
        let (mut unit, mut mag, mut x_off, mut y_off, mut cur_page) = (1.0f64, 1000.0f64, 0.0f64, 0.0f64, 0u32);

        for line in reader.lines() {
            let l = line?;
            if let Some(rest) = l.strip_prefix("Input:") {
                if let Some((t, p)) = rest.split_once(':') {
                    if let Ok(tag) = t.parse::<u32>() {
                        inputs.insert(tag, PathBuf::from(p));
                        path_to_tag.insert(p.replace('\\', "/").trim_start_matches("./").to_ascii_lowercase(), tag);
                    }
                }
            } else if let Some(v) = l.strip_prefix("Unit:") { unit = v.trim().parse().unwrap_or(1.0); }
            else if let Some(v) = l.strip_prefix("Magnification:") { mag = v.trim().parse().unwrap_or(1000.0); }
            else if let Some(v) = l.strip_prefix("X Offset:") { x_off = v.trim().parse().unwrap_or(0.0); }
            else if let Some(v) = l.strip_prefix("Y Offset:") { y_off = v.trim().parse().unwrap_or(0.0); }
            else if let Some(p) = l.strip_prefix('{').and_then(|s| s.trim().parse::<u32>().ok()) {
                cur_page = p;
                pages.entry(cur_page).or_default();
            } else if cur_page > 0 && matches!(l.as_bytes().first().copied(), Some(b'(' | b'[' | b'h' | b'v' | b'$' | b'x')) {
                if let Some(sb) = parse_box_line(&l, cur_page, x_off, y_off, unit, mag) {
                    by_tag_line.entry((sb.tag, sb.line)).or_default().push(sb.rect);
                    pages.entry(cur_page).or_default().push(sb);
                }
            }
        }
        Ok(Self { inputs, path_to_tag, pages, by_tag_line })
    }
}

fn parse_box_line(line: &str, page: u32, x_off: f64, y_off: f64, unit: f64, mag: f64) -> Option<SyncBox> {
    let kind = line.as_bytes()[0] as char;
    let mut parts = line[1..].split(':');
    let mut h = parts.next()?.split(',');
    let tag: u32 = h.next()?.parse().ok()?;
    let ln: u32 = h.next()?.parse().ok()?;
    let col: u32 = h.next().and_then(|c| c.parse().ok()).unwrap_or(1);
    let mut c = parts.next()?.split(',');
    let px: f64 = c.next()?.parse().ok()?;
    let py: f64 = c.next()?.parse().ok()?;
    let (w, ht, dp) = parts.next().map(|d| {
        let mut it = d.split(',');
        (it.next().and_then(|s| s.parse().ok()).unwrap_or(0.0),
         it.next().and_then(|s| s.parse().ok()).unwrap_or(0.0),
         it.next().and_then(|s| s.parse().ok()).unwrap_or(0.0))
    }).unwrap_or((400_000.0, 650_000.0, 150_000.0));

    let to_pt = |raw: f64| (raw * (unit / 65781.76) * (mag / 1000.0)) as f32;
    let top = (to_pt(py + y_off) - to_pt(ht)).max(0.0);
    Some(SyncBox {
        tag, line: ln, col, is_hbox: matches!(kind, '(' | 'h' | '$' | 'x'),
        rect: PdfHighlightRect { page, x: to_pt(px + x_off), y: top, width: to_pt(w).max(6.0), height: to_pt(ht + dp).max(8.0) },
    })
}

fn rects_intersect(a: PdfHighlightRect, b: PdfHighlightRect) -> bool {
    a.page == b.page && a.x < b.x + b.width && a.x + a.width > b.x && a.y < b.y + b.height && a.y + a.height > b.y
}

fn nearest_box(boxes: &[SyncBox], px: f32, py: f32) -> Option<&SyncBox> {
    boxes.iter().filter(|b| b.is_hbox).min_by(|a, b| {
        let dist = |r: PdfHighlightRect| {
            let dx = (r.x - px).max(0.0).max(px - (r.x + r.width));
            let dy = (r.y - py).max(0.0).max(py - (r.y + r.height));
            dx * dx + dy * dy
        };
        dist(a.rect).total_cmp(&dist(b.rect))
    })
}

fn merge_adjacent_rects(rects: &[PdfHighlightRect]) -> Vec<PdfHighlightRect> {
    let mut sorted = rects.to_vec();
    sorted.sort_by(|a, b| a.page.cmp(&b.page).then_with(|| a.y.total_cmp(&b.y)).then_with(|| a.x.total_cmp(&b.x)));
    let mut out: Vec<PdfHighlightRect> = Vec::new();
    for r in sorted {
        if let Some(last) = out.last_mut() {
            if last.page == r.page && (last.y - r.y).abs() <= 3.5 && r.x <= last.x + last.width + 6.0 {
                let right = (last.x + last.width).max(r.x + r.width);
                let bottom = (last.y + last.height).max(r.y + r.height);
                last.y = last.y.min(r.y);
                last.width = right - last.x;
                last.height = bottom - last.y;
                continue;
            }
        }
        out.push(r);
    }
    out
}
```

### 3.2 Firmas FFI v1 C ABI (`core/crates/texsync-ffi/src/pdf_sync.rs`)

| Función | Firma resumida | Comportamiento |
| :--- | :--- | :--- |
| `texsync_synctex_load` | `(path_utf8, *mut *mut SyncTexHandle) -> i32` | Carga `.synctex.gz` o `.synctex` en memoria. |
| `texsync_synctex_unload` | `(*mut SyncTexHandle)` | Libera el índice. |
| `texsync_synctex_forward` | `(handle, ir_doc, file_utf8, line, col, *mut FfiByteBuffer) -> i32` | Serializa `ForwardSyncResponse` FlatBuffers. |
| `texsync_synctex_reverse` | `(handle, ir_doc, page, x_pt, y_pt, has_rect, rx, ry, rw, rh, *mut FfiByteBuffer) -> i32` | Serializa `ReverseSyncResponse` FlatBuffers. |

---

## 4. Capa Win2D y Control WinUI 3 (`PdfViewerControl`)

### 4.1 Barra limpia de 38 px y lienzo (`PdfViewerControl.xaml`)

```xml
<UserControl
    x:Class="TeXSync.App.Controls.Pdf.PdfViewerControl"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:canvas="using:Microsoft.Graphics.Canvas.UI.Xaml">
    <Grid RowDefinitions="38,*">
        <CommandBar Grid.Row="0" DefaultLabelPosition="Collapsed" Background="{ThemeResource LayerFillColorDefaultBrush}">
            <AppBarButton Icon="ZoomOut" Label="Alejar" Click="OnZoomOutClick"/>
            <AppBarElementContainer VerticalAlignment="Center">
                <ComboBox x:Name="ZoomCombo" Width="108" SelectedIndex="2" SelectionChanged="OnZoomChanged">
                    <ComboBoxItem Content="75%"/>
                    <ComboBoxItem Content="100%"/>
                    <ComboBoxItem Content="Ajustar ancho"/>
                    <ComboBoxItem Content="Ajustar página"/>
                    <ComboBoxItem Content="150%"/>
                </ComboBox>
            </AppBarElementContainer>
            <AppBarButton Icon="ZoomIn" Label="Acercar" Click="OnZoomInClick"/>
            <AppBarSeparator/>
            <AppBarButton Icon="Back" Label="Página anterior" Click="OnPrevPageClick"/>
            <AppBarElementContainer VerticalAlignment="Center">
                <StackPanel Orientation="Horizontal" Spacing="6" VerticalAlignment="Center">
                    <NumberBox x:Name="PageBox" Width="58" Minimum="1" SpinButtonPlacementMode="Hidden" ValueChanged="OnPageNumberChanged"/>
                    <TextBlock x:Name="TotalPagesText" Text="/ 1" VerticalAlignment="Center" Opacity="0.75"/>
                </StackPanel>
            </AppBarElementContainer>
            <AppBarButton Icon="Forward" Label="Página siguiente" Click="OnNextPageClick"/>
            <AppBarSeparator/>
            <AppBarToggleButton x:Name="HighlightSyncToggle" IsChecked="True" Label="Resaltar para sincronizar"
                                ToolTipService.ToolTip="Haz clic o arrastra sobre el PDF para resaltar el bloque en el otro visor">
                <AppBarToggleButton.Icon><FontIcon Glyph="&#xE7E6;"/></AppBarToggleButton.Icon>
            </AppBarToggleButton>
            <AppBarToggleButton x:Name="FollowCursorToggle" IsChecked="True" Label="Seguir cursor automáticamente">
                <AppBarToggleButton.Icon><FontIcon Glyph="&#xE895;"/></AppBarToggleButton.Icon>
            </AppBarToggleButton>
            <AppBarSeparator/>
            <AppBarButton Icon="Refresh" Label="Recompilar" Click="OnRecompileClick"/>
            <AppBarButton x:Name="CompileStatusButton" Label="Registro de compilación" Click="OnShowCompileLogFlyout">
                <AppBarButton.Icon><FontIcon Glyph="&#xE9D9;"/></AppBarButton.Icon>
            </AppBarButton>
        </CommandBar>

        <ScrollViewer Grid.Row="1" x:Name="PdfScrollViewer" ZoomMode="Enabled"
                      HorizontalScrollBarVisibility="Auto" VerticalScrollBarVisibility="Auto"
                      KeyDown="OnPdfKeyDown">
            <canvas:CanvasVirtualControl x:Name="PdfCanvas"
                                         RegionsInvalidated="OnRegionsInvalidated"
                                         PointerPressed="OnPointerPressed"
                                         PointerMoved="OnPointerMoved"
                                         PointerReleased="OnPointerReleased"/>
        </ScrollViewer>
    </Grid>
</UserControl>
```

### 4.2 Capa de resaltado Win2D (`PdfSyncHighlightLayer.cs`)

```csharp
// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas;
using Windows.Foundation;
using Windows.UI;

namespace TeXSync.App.Controls.Pdf;

public sealed class PdfSyncHighlightLayer
{
    public IReadOnlyList<Rect> PinnedRectsDip { get; private set; } = [];
    public IReadOnlyList<Rect> ForwardPulseRectsDip { get; private set; } = [];
    public Rect? DragMarqueeDip { get; set; }
    public float ForwardPulseOpacity { get; set; }

    public void SetPinned(IReadOnlyList<Rect> rectsDip) => PinnedRectsDip = rectsDip;
    public void ClearPinned() => PinnedRectsDip = [];

    public void TriggerForwardPulse(IReadOnlyList<Rect> rectsDip)
    {
        ForwardPulseRectsDip = rectsDip;
        ForwardPulseOpacity = 1.0f;
    }

    public void Draw(CanvasDrawingSession ds, bool isDarkTheme, bool keepWhitePaper)
    {
        // Resaltado fijado por el usuario (PDF -> Otro visor)
        var pinFill = Color.FromArgb(88, 255, 214, 10);
        var pinStroke = Color.FromArgb(210, 217, 119, 6);
        foreach (var r in PinnedRectsDip)
        {
            ds.FillRoundedRectangle(r, 3f, 3f, pinFill);
            ds.DrawRoundedRectangle(r, 3f, 3f, pinStroke, 1.5f);
        }

        // Pulso suave de sincronización inversa (Otro visor -> PDF)
        if (ForwardPulseOpacity > 0.02f)
        {
            byte aFill = (byte)(72 * ForwardPulseOpacity);
            byte aStroke = (byte)(220 * ForwardPulseOpacity);
            var pulseFill = Color.FromArgb(aFill, 37, 99, 235);
            var pulseStroke = Color.FromArgb(aStroke, 37, 99, 235);
            foreach (var r in ForwardPulseRectsDip)
            {
                ds.FillRoundedRectangle(r, 3f, 3f, pulseFill);
                ds.DrawRoundedRectangle(r, 3f, 3f, pulseStroke, 1.75f);
            }
        }

        // Caja de arrastre en vivo al resaltar un rango
        if (DragMarqueeDip is Rect drag && drag.Width > 2 && drag.Height > 2)
        {
            ds.FillRectangle(drag, Color.FromArgb(45, 37, 99, 235));
            ds.DrawRectangle(drag, Color.FromArgb(190, 37, 99, 235), 1.25f);
        }
    }
}
```

- Presionar `Esc` limpia `PinnedRectsDip` y notifica al visor hermano para quitar el resaltado persistente.
- Cuando `keep-white-paper == false` en tema oscuro, el `CanvasBitmap` de la página se pasa por `InvertEffect` + ajuste de luminosidad de Win2D (`Microsoft.Graphics.Canvas.Effects`) manteniendo legibles figuras y resaltados.

---

## 5. Plan de Implementación por Fases para Codex

| Sub-fase | Tareas concretas | Criterios de aceptación |
| :--- | :--- | :--- |
| **2A — Crate `texsync-synctex` + FFI** | Crear `core/crates/texsync-synctex`, compilar `pdf_sync.fbs` y exportar `texsync_synctex_*` en `texsync-ffi`. | `cargo test -p texsync-synctex` verde con `.synctex.gz` de prueba; `forward_sync` y `reverse_sync` devuelven coordenadas en `pt` exactas. |
| **2B — Render Double-Buffer Win2D** | Implementar `PdfDoubleBufferedDocumentService` con `InMemoryRandomAccessStream`, caché LRU HiDPI y soporte `keep-white-paper`. | Recompilar 10 veces seguidas sin parpadeo blanco, sin bloqueo de `main.pdf` y manteniendo la posición exacta de scroll. |
| **2C — Resaltado cruzado y barra 38 px** | Implementar `PdfViewerControl.xaml(.cs)` y `PdfSyncHighlightLayer` conectados a `IWorkspaceSyncBus`. | Arrastrar una caja sobre una ecuación o figura en el PDF fija el resaltado amarillo y enfoca instantáneamente el bloque exacto en LaTeX, Word o PowerPoint; `Esc` limpia ambos. |
