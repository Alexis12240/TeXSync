# Especificación Técnica: Visor PowerPoint (Beamer 16:9) de TeXSync

**Stack:** .NET 10 · WinUI 3 (`Microsoft.UI.Xaml.Controls`) · Win2D (`Microsoft.Graphics.Canvas`) · Rust (`texsync_core.dll` + `texsync-ir`) · FFI v1 C ABI + FlatBuffers (`ADR-0001`).  
**Restricciones:** Licencia **Apache-2.0** · Cero scripts `.ps1` · Cero GitHub Actions · Controles 100% nativos WinUI 3/Win2D · Chrome global y panel lateral (`Archivos | Esquema | Citas | Flujos` + acordeón `Esquema ^`) intactos.

---

## 1. Arquitectura del Visor PowerPoint (Beamer 16:9)

### 1.1 Distribución interna del visor

| Zona | Control WinUI 3 / Win2D | Responsabilidad principal |
| :--- | :--- | :--- |
| Ribbon superior del visor | `PowerPointRibbonControl` (`SelectorBar` + bandas + `Flyout`) | 5 pestañas permanentes (`Inicio`, `Insertar`, `Diseño`, `Revisar`, `Vista`) + 2 contextuales (`Formato de imagen`, `Formato de forma`) con íconos duotono. |
| Tira de miniaturas (izquierda) | `ListView` (`CanReorderItems="True"`) | Miniaturas 16:9 en caché (`CanvasRenderTarget`), separadores de `\section{}`, ícono de notas `\note{}` y badge rojo ante `Overfull \vbox`. |
| Lienzo interactivo 16:9 (centro) | `ScrollViewer` + `CanvasControl` (Win2D) | Arrastre libre, redimensionado, rotación, recorte `trim`/`clip`, agrupación y motor de guías inteligentes (`SmartGuidesEngine`) a 60 FPS. |
| Notas del orador (inferior colapsable) | `Border` redimensionable + `TextBox` | Edición bidireccional de `\note{...}` sincronizada al `frame_id` activo. |
| Vista Clasificador / Presentación | `GridView` reordenable / `Window` `FullScreen` | Reorganización masiva de frames y proyección 16:9 limpia con teclado y puntero láser opcional. |

### 1.2 Coordenadas normalizadas y traducción a Beamer
Beamer `aspectratio=169` usa un lienzo lógico de `16.0 cm × 9.0 cm` (`12.8 cm × 9.6 cm` en `4:3`). `texsync-ir` almacena toda geometría en `NormalizedRect { x, y, w, h }` en `[0.0, 1.0]`:
- **Win2D (DIPs):** `x_dip = originX + x * slideW`, `y_dip = originY + y * slideH`.
- **Beamer/TikZ absoluto (`cm`):** `x_cm = x * 16.0`, `y_cm = -y * 9.0` desde `current page.north west`.
- **Imágenes (staging con nombre real):** se copian a `.texsync/staging/assets/<nombre_real>` y se insertan acotadas a `width<=0.65\linewidth, height<=0.68\textheight, keepaspectratio` para no desbordar el frame.

### 1.3 Detección de `Overfull \vbox` y `DesignAdvisor`
1. **Estimación en tiempo real (Rust):** calcula altura acumulada por frame según fuente del tema, viñetas, bloques e imágenes. Si supera `0.94` del área útil, activa `EstimatedOverflow`.
2. **Confirmación del compilador:** captura `Overfull \vbox (Xpt too high) detected at line Y` y lo enlaza al `frame_id` (`CompilerConfirmedOverflow`).
3. **Sugerencias ejecutables en 1 clic:** `SplitIntoTwoFrames` (dividir en 2 frames), `ConvertToTwoColumns` (`\begin{columns}` 50/50), `CompactLineSpacing` o `FitMediaToSafeArea`.

---

## 2. Fluent Ribbon Completo de PowerPoint + Contextuales

| Pestaña | Grupos y controles WinUI 3 | Traducción Beamer / Mutación IR |
| :--- | :--- | :--- |
| **Inicio** | **Portapapeles**: `Pegar`, `Cortar`, `Copiar`, `Copiar formato`. **Diapositivas**: `Nueva diapositiva` (`GridView` de 9 layouts), `Diseño`, `Restablecer`, `Sección` (`\section{}`). **Fuente**: Familia/tamaño, Agrandar/Encoger, Borrar formato, `N`, `K`, `S`, `Sombra`, `Tachado`, espaciado, mayúsculas, resaltado, color. **Párrafo**: Viñetas, Numeración, Sangría, Interlineado, Alineación, Dirección/Alineación en cuadro, Columnas. **Dibujo**: Galería rápida de formas (cuadro texto, línea, flecha, rectángulo, óvalo, triángulo, llaves, estrellas), `Organizar` (traer al frente, enviar atrás, agrupar, alinear, girar), `Estilos rápidos`, `Relleno`, `Contorno`, `Efectos`. **Edición**: `Buscar y reemplazar`, `Reemplazar fuentes`, `Seleccionar`. **Sugerencias de diseño** (con `InfoBadge`). | `UpsertSlideFrame`, `UpdateSlideElementTransform`, `GroupSlideElements`, nodos `Shape` TikZ. |
| **Insertar** | **Diapositivas y Tablas**: `Nueva diapositiva`, `Tabla` (grid `N×M`). **Imágenes**: `Imágenes` (staging nombre real + ajuste proporcional a frame), `Captura`, `Álbum`. **Ilustraciones**: `Formas`, `Íconos`, `Diagramas/SmartArt → TikZ`, `Gráficos/PGFPlots`. **Vínculos y Comentarios**: `Vínculo` (`\href`), `Acción/Hyperlink Beamer` (`\hyperlink`), `Comentario`. **Texto**: `Cuadro de texto`, `Encabezado y pie`, `Fecha y hora`, `Número de diapositiva`, **Bloque Beamer** (`block`, `alertblock`, `exampleblock`). **Símbolos**: `Ecuación`, `Símbolo`. | `StageAndInsertFigure`, `InsertBeamerBlock`, `InsertTikzDiagram`, `InsertPgfPlot`. |
| **Diseño** | **Galería visual de Temas Beamer** (`GridView` horizontal de miniaturas): `Madrid`, `Metropolis`, `Berkeley`, `Boadilla`, `Warsaw`, `Minimal`, `Dark Academic`, `Singapore`. **Personalizar**: `Variantes`, `Colores` (`\usecolortheme`), `Fuentes` (`\usefonttheme`), `Efectos`, `Estilos de fondo`. **Diapositivas**: `Diseño`, `Tamaño de diapositiva` (`16:9` por defecto / `4:3`). **Sugerencias de diseño**. | `ApplyBeamerTheme` → `\documentclass[aspectratio=169]{beamer}` + `\usetheme{...}`. |
| **Revisar** | `Ortografía y gramática`, `Sinónimos`, `Idioma` (`babel`), `Comentarios`. | `ISpellChecker` + `chktex` + `SetDocumentLanguage`. |
| **Vista** | `Normal` (miniaturas + lienzo + notas `\note{}`), `Clasificador de diapositivas`, `Regla`, `Cuadrícula`, `Guías`, `Zoom`, `Modo Presentación`. | Estado visual de `PowerPointViewerPane`. |
| **Formato de imagen** *(contextual)* | **Recortar en lienzo** (`trim`/`clip`), `Organizar`, `Agrupar`, `Girar`, `Ancho`/`Alto` (`NumberBox`), estilos de borde/sombra. | `UpdateSlideElementTransform` con `ImageCrop`. |
| **Formato de forma** *(contextual)* | `Relleno`, `Contorno`, `Efectos`, `Texto`, `Agrupar`/`Desagrupar`, `Alinear`, `Girar`, selector `block`/`alertblock`/`exampleblock`. | `UpdateSlideElementTransform`, `GroupSlideElements`. |

---

## 3. Contrato FlatBuffers (`core/schemas/beamer_ir.fbs`)

```fbs
// SPDX-License-Identifier: Apache-2.0
namespace texsync.ir.beamer;

enum AspectRatio : ubyte { Ratio16x9 = 0, Ratio4x3 = 1 }
enum BeamerThemeId : ubyte { Madrid = 0, Metropolis = 1, Berkeley = 2, Boadilla = 3, Warsaw = 4, Minimal = 5, DarkAcademic = 6, Singapore = 7 }
enum SlideLayoutKind : ubyte { TitleSlide = 0, TitleAndContent = 1, SectionHeader = 2, TwoContent = 3, Comparison = 4, TitleOnly = 5, Blank = 6, ContentWithCaption = 7, PictureWithCaption = 8 }
enum SlideElementKind : ubyte { TextBox = 0, Image = 1, Shape = 2, BeamerBlock = 3, TikzDiagram = 4, PgfPlot = 5, Table = 6, Equation = 7 }
enum GroupExportMode : ubyte { TikzPictureRelative = 0, ColumnsMinipage = 1 }
enum OverflowSeverity : ubyte { None = 0, EstimatedOverflow = 1, CompilerConfirmedOverflow = 2 }

struct NormalizedRect { x: float; y: float; w: float; h: float; }
struct ImageCrop { left: float; bottom: float; right: float; top: float; }

table SlideElement {
  id: string (required);
  kind: SlideElementKind;
  bounds: NormalizedRect;
  rotation_deg: float = 0.0;
  z_index: int32 = 0;
  group_id: string;
  text_latex: string;
  asset_path: string;
  crop: ImageCrop;
}

table SlideFrame {
  frame_id: string (required);
  index: uint32;
  section_title: string;
  title_latex: string;
  subtitle_latex: string;
  layout: SlideLayoutKind = TitleAndContent;
  elements: [SlideElement];
  speaker_notes_latex: string;
  overflow_severity: OverflowSeverity = None;
  overflow_pt: float = 0.0;
}

table BeamerThemeConfig {
  theme: BeamerThemeId = Metropolis;
  color_theme: string;
  font_theme: string;
  background_hex: string;
  aspect_ratio: AspectRatio = Ratio16x9;
}

table UpsertSlideFrameCmd {
  frame_id: string;
  insert_at_index: int32 = -1;
  layout: SlideLayoutKind = TitleAndContent;
  title_latex: string;
  subtitle_latex: string;
  section_title: string;
  speaker_notes_latex: string;
}

table UpdateSlideElementTransformCmd {
  frame_id: string (required);
  element_id: string (required);
  bounds: NormalizedRect;
  rotation_deg: float = 0.0;
  z_index: int32 = 0;
  has_crop: bool = false;
  crop: ImageCrop;
}

table GroupSlideElementsCmd {
  frame_id: string (required);
  group_id: string;
  element_ids: [string] (required);
  ungroup: bool = false;
  export_mode: GroupExportMode = TikzPictureRelative;
}

table ApplyBeamerThemeCmd { config: BeamerThemeConfig (required); }

union BeamerMutationPayload {
  UpsertSlideFrameCmd,
  UpdateSlideElementTransformCmd,
  GroupSlideElementsCmd,
  ApplyBeamerThemeCmd
}

table BeamerMutationRequest { base_version: uint64; payload: BeamerMutationPayload (required); }
root_type BeamerMutationRequest;
```

---

## 4. Mutaciones Rust (`core/crates/texsync-ir/src/beamer_mutations.rs`)

```rust
// SPDX-License-Identifier: Apache-2.0
use std::collections::HashSet;
use std::fmt::Write;
use uuid::Uuid;

#[derive(Debug, Clone, Copy, PartialEq)]
pub struct NormalizedRect { pub x: f32, pub y: f32, pub w: f32, pub h: f32 }
#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct ImageCrop { pub left: f32, pub bottom: f32, pub right: f32, pub top: f32 }
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum AspectRatio { Ratio16x9, Ratio4x3 }
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GroupExportMode { TikzPictureRelative, ColumnsMinipage }

impl AspectRatio {
    pub fn paper_cm(self) -> (f32, f32) {
        match self { Self::Ratio16x9 => (16.0, 9.0), Self::Ratio4x3 => (12.8, 9.6) }
    }
    pub fn latex_option(self) -> &'static str {
        match self { Self::Ratio16x9 => "aspectratio=169", Self::Ratio4x3 => "aspectratio=43" }
    }
}

#[derive(Debug, Clone)]
pub struct BeamerThemeConfig {
    pub theme_latex_name: String, // "Madrid" | "metropolis" | "Berkeley" | ...
    pub color_theme: Option<String>,
    pub font_theme: Option<String>,
    pub aspect_ratio: AspectRatio,
}

#[derive(Debug, Clone)]
pub struct SlideElement {
    pub id: String,
    pub bounds: NormalizedRect,
    pub rotation_deg: f32,
    pub z_index: i32,
    pub group_id: Option<String>,
    pub text_latex: String,
    pub asset_path: Option<String>,
    pub crop: Option<ImageCrop>,
}

#[derive(Debug, Clone)]
pub struct SlideGroup {
    pub group_id: String,
    pub member_ids: Vec<String>,
    pub export_mode: GroupExportMode,
}

#[derive(Debug, Clone)]
pub struct SlideFrame {
    pub frame_id: String,
    pub section_title: Option<String>,
    pub title_latex: String,
    pub elements: Vec<SlideElement>,
    pub groups: Vec<SlideGroup>,
    pub speaker_notes_latex: Option<String>,
    pub estimated_overflow_pt: f32,
}

#[derive(Debug, Clone)]
pub struct BeamerDeck {
    pub version: u64,
    pub theme: BeamerThemeConfig,
    pub frames: Vec<SlideFrame>,
}

impl BeamerDeck {
    pub fn apply_beamer_theme(&mut self, config: BeamerThemeConfig) -> String {
        self.theme = config;
        self.version += 1;
        self.emit_beamer_latex()
    }

    pub fn group_slide_elements(
        &mut self, frame_id: &str, group_id: Option<String>,
        element_ids: &[String], ungroup: bool, export_mode: GroupExportMode,
    ) -> Result<String, String> {
        let frame = self.frames.iter_mut().find(|f| f.frame_id == frame_id)
            .ok_or_else(|| format!("Frame no encontrado: {frame_id}"))?;

        if ungroup {
            if let Some(gid) = group_id {
                frame.groups.retain(|g| g.group_id != gid);
                for el in &mut frame.elements {
                    if el.group_id.as_deref() == Some(gid.as_str()) { el.group_id = None; }
                }
            }
        } else {
            let uniq: HashSet<&str> = element_ids.iter().map(|s| s.as_str()).collect();
            if uniq.len() < 2 { return Err("Se requieren al menos 2 elementos para agrupar".into()); }
            let gid = group_id.filter(|s| !s.is_empty()).unwrap_or_else(|| format!("grp_{}", Uuid::new_v4().simple()));
            for el in &mut frame.elements {
                if uniq.contains(el.id.as_str()) { el.group_id = Some(gid.clone()); }
            }
            frame.groups.push(SlideGroup {
                group_id: gid,
                member_ids: element_ids.to_vec(),
                export_mode,
            });
        }
        self.version += 1;
        Ok(self.emit_beamer_latex())
    }

    pub fn emit_beamer_latex(&self) -> String {
        let (pw, ph) = self.theme.aspect_ratio.paper_cm();
        let mut out = String::new();
        let _ = writeln!(out, "\\documentclass[{}]{{beamer}}", self.theme.aspect_ratio.latex_option());
        let _ = writeln!(out, "\\usetheme{{{}}}", self.theme.theme_latex_name);
        if let Some(ct) = &self.theme.color_theme { let _ = writeln!(out, "\\usecolortheme{{{ct}}}"); }
        if let Some(ft) = &self.theme.font_theme { let _ = writeln!(out, "\\usefonttheme{{{ft}}}"); }
        let _ = writeln!(out, "\\usepackage{{graphicx,tikz}}\n\\begin{{document}}");

        for frame in &self.frames {
            if let Some(sec) = &frame.section_title { let _ = writeln!(out, "\\section{{{sec}}}"); }
            let _ = writeln!(out, "\\begin{{frame}}{{{}}}", frame.title_latex);
            let mut sorted = frame.elements.clone();
            sorted.sort_by_key(|e| e.z_index);

            for el in &sorted {
                if let Some(path) = &el.asset_path {
                    let mut opts = format!("width={:.2}\\linewidth,height=0.68\\textheight,keepaspectratio", el.bounds.w.clamp(0.15, 0.95));
                    if let Some(c) = el.crop {
                        if c.left > 0.0 || c.bottom > 0.0 || c.right > 0.0 || c.top > 0.0 {
                            let _ = write!(opts, ",trim={{{:.2}cm {:.2}cm {:.2}cm {:.2}cm}},clip",
                                c.left * pw, c.bottom * ph, c.right * pw, c.top * ph);
                        }
                    }
                    let _ = writeln!(out, "  \\begin{{tikzpicture}}[remember picture,overlay]\n    \\node[anchor=north west,inner sep=0pt,rotate={:.1}] at ([xshift={:.2}cm,yshift=-{:.2}cm]current page.north west) {{\\includegraphics[{opts}]{{{path}}}}};\n  \\end{{tikzpicture}}",
                        -el.rotation_deg, el.bounds.x * pw, el.bounds.y * ph);
                } else if !el.text_latex.is_empty() {
                    let _ = writeln!(out, "  {}", el.text_latex);
                }
            }
            if let Some(notes) = &frame.speaker_notes_latex {
                if !notes.trim().is_empty() { let _ = writeln!(out, "  \\note{{{notes}}}"); }
            }
            let _ = writeln!(out, "\\end{{frame}}\n");
        }
        let _ = writeln!(out, "\\end{{document}}");
        out
    }
}
```

---

## 5. XAML Galería de Temas Beamer y Motor de Guías Inteligentes Win2D

### 5.1 Galería de Temas en `PowerPointRibbonControl.xaml`

```xml
<GridView x:Name="BeamerThemeGallery" SelectionMode="Single" Height="68"
          ScrollViewer.HorizontalScrollBarVisibility="Auto"
          ScrollViewer.VerticalScrollBarVisibility="Disabled"
          SelectionChanged="OnBeamerThemeSelected">
    <GridView.ItemsPanel>
        <ItemsPanelTemplate>
            <ItemsStackPanel Orientation="Horizontal" Spacing="6"/>
        </ItemsPanelTemplate>
    </GridView.ItemsPanel>
    <GridView.ItemTemplate>
        <DataTemplate>
            <Border Width="96" Height="56" CornerRadius="4" BorderThickness="1"
                    BorderBrush="{ThemeResource CardStrokeColorDefaultBrush}"
                    Background="{Binding BackgroundBrush}" Padding="6">
                <Grid RowDefinitions="Auto,*,Auto">
                    <TextBlock Text="Aa" FontSize="15" FontWeight="SemiBold" Foreground="{Binding TitleBrush}"/>
                    <TextBlock Grid.Row="1" Text="{Binding DisplayName}" FontSize="10" Opacity="0.8"/>
                    <StackPanel Grid.Row="2" Orientation="Horizontal" Spacing="2">
                        <Rectangle Width="12" Height="4" Fill="{Binding PrimaryBrush}"/>
                        <Rectangle Width="12" Height="4" Fill="{Binding AccentBrush}"/>
                    </StackPanel>
                </Grid>
            </Border>
        </DataTemplate>
    </GridView.ItemTemplate>
</GridView>
```

### 5.2 `SmartGuidesEngine.cs` (guías magnéticas 16:9 en Win2D)

```csharp
// SPDX-License-Identifier: Apache-2.0
using Windows.Foundation;

namespace TeXSync.App.Views.PowerPointViewer.Canvas;

public sealed record GuideLine(bool IsVertical, float PositionNorm);

public sealed class SmartGuidesEngine
{
    public (Rect SnappedNorm, IReadOnlyList<GuideLine> Guides) Snap(
        Rect movingNorm, IEnumerable<Rect> siblingNorms, float zoom)
    {
        float tol = 0.012f / Math.Max(zoom, 0.5f);
        var guides = new List<GuideLine>();
        double x = movingNorm.X, y = movingNorm.Y;
        double cx = x + movingNorm.Width / 2.0, cy = y + movingNorm.Height / 2.0;

        // Anclas clave del frame 16:9 (márgenes 5%/95% y centro 50%)
        double[] xTargets = [0.05, 0.50, 0.95];
        double[] yTargets = [0.16, 0.50, 0.92];

        foreach (var tx in xTargets)
        {
            if (Math.Abs(cx - tx) <= tol) { x = tx - movingNorm.Width / 2.0; guides.Add(new(true, (float)tx)); break; }
            if (Math.Abs(x - tx) <= tol) { x = tx; guides.Add(new(true, (float)tx)); break; }
        }
        foreach (var ty in yTargets)
        {
            if (Math.Abs(cy - ty) <= tol) { y = ty - movingNorm.Height / 2.0; guides.Add(new(false, (float)ty)); break; }
            if (Math.Abs(y - ty) <= tol) { y = ty; guides.Add(new(false, (float)ty)); break; }
        }

        foreach (var sib in siblingNorms)
        {
            if (Math.Abs(x - sib.X) <= tol) { x = sib.X; guides.Add(new(true, (float)sib.X)); }
            if (Math.Abs(y - sib.Y) <= tol) { y = sib.Y; guides.Add(new(false, (float)sib.Y)); }
        }

        return (new Rect(Math.Clamp(x, 0, 1 - movingNorm.Width), Math.Clamp(y, 0, 1 - movingNorm.Height),
            movingNorm.Width, movingNorm.Height), guides);
    }
}
```

---

## 6. Plan de Implementación por Sub-fases para Codex

| Sub-fase | Tareas concretas | Criterios de aceptación |
| :--- | :--- | :--- |
| **4A — IR Beamer + Temas + Overflow** | Compilar `beamer_ir.fbs`, implementar `beamer_mutations.rs`, parser de `Overfull \vbox` y `DesignAdvisor` en `texsync-ir`. | `cargo test -p texsync-ir` verde; emisión limpia de `\documentclass[aspectratio=169]{beamer}`, `\usetheme`, `\note{}` y grupos `tikzpicture`. |
| **4B — Ribbon PowerPoint + Galería de Temas** | Construir `PowerPointRibbonControl.xaml` (5 pestañas + 2 contextuales) con galería visual de temas Beamer y selector de 9 layouts. | `dotnet build` limpio; cambiar tema en la galería actualiza `\usetheme{...}` y repinta miniaturas y lienzo al instante. |
| **4C — Lienzo 16:9 Win2D + Guías + Presentación** | Implementar `PowerPointCanvasControl`, `SmartGuidesEngine`, recorte directo en lienzo, agrupación, notas `\note{}` y `PresentationWindow` pantalla completa. | Arrastrar/recortar/agrupar en 16:9 sincroniza sin eco con LaTeX; desbordamiento muestra alerta con sugerencia ejecutable en 1 clic. |
