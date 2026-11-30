# Especificación Técnica: Visor Word Nativo de TeXSync

**Stack:** .NET 10 · WinUI 3 (`Microsoft.UI.Xaml.Controls`) · Win2D (`Microsoft.Graphics.Canvas`) · Rust (`texsync_core.dll` + `texsync-ir`) · FFI v1 C ABI + FlatBuffers (`ADR-0001`).  
**Restricciones:** Licencia **Apache-2.0** · Cero scripts `.ps1` (tooling en `tools/TeXSync.Tools`) · Cero GitHub Actions · Controles 100% nativos WinUI 3/Win2D · Chrome global (`Inicio`, `Guardar`, `Panel`, Título, `1 Panel | Dividida | Vista final`, `Configuración`, `Comentarios`, `Exportar ▾`) y panel lateral (`Archivos | Esquema | Citas | Flujos` + acordeón `Esquema ^`) intactos.

---

## 1. Arquitectura del Visor Word

| Capa | Ruta propuesta | Responsabilidad |
| :--- | :--- | :--- |
| Shell del visor | `src/TeXSync.App/Views/WordViewer/WordViewerPane.xaml` | Compone `WordRibbonControl` (arriba), regla Win2D opcional, `ScrollViewer` + `WordPageCanvas` (centro) y barra de estado de página/palabras/zoom. |
| Ribbon Fluent completo | `src/TeXSync.App/Views/WordViewer/Ribbon/WordRibbonControl.xaml` | **7 pestañas permanentes** + **3 pestañas contextuales dinámicas** con íconos vectoriales duotono y modo colapsable. |
| Sistema de íconos duotono | `src/TeXSync.App/Themes/WordDuotoneIcons.xaml` | `ResourceDictionary` con geometrías SVG/Path de 2 capas (relleno tintado + trazo nítido) adaptable a los 5 temas. |
| Lienzo interactivo Win2D | `src/TeXSync.App/Views/WordViewer/Canvas/WordCanvasController.cs` | Renderizado de páginas A4/Letter, movimiento libre de imágenes/formas con guías magnéticas, **recorte directo en lienzo**, **agrupación/desagrupación** y edición inline. |
| Inteligencia de edición | `src/TeXSync.App/Views/WordViewer/Intelligence/` | `WordAutoFormatEngine` (`- `, `1. `, `--`, `---`, comillas tipográficas, ecuaciones rápidas) + `WindowsSpellCheckerService` (`ISpellChecker` nativo Windows) + tarjetas de sugerencias. |
| Contrato IR + Rust | `core/schemas/word_visual_ir.fbs`, `core/crates/texsync-ir/src/word_mutations.rs` | `UpdateFigurePlacement` (unificado), `CropFigure`, `GroupVisualNodes`, `ToggleFigureCaption`, `ApplyDocumentTheme` y emisión quirúrgica LaTeX. |

---

## 2. Sistema de Íconos Vectoriales Duotono (`WordDuotoneIcons.xaml`)

```xml
<ResourceDictionary
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">

    <SolidColorBrush x:Key="DuotoneBlueFill" Color="#332B7CD3" />
    <SolidColorBrush x:Key="DuotoneBlueStroke" Color="#2B7CD3" />
    <SolidColorBrush x:Key="DuotoneGreenFill" Color="#33107C41" />
    <SolidColorBrush x:Key="DuotoneGreenStroke" Color="#107C41" />
    <SolidColorBrush x:Key="DuotoneAmberFill" Color="#33D97706" />
    <SolidColorBrush x:Key="DuotoneAmberStroke" Color="#D97706" />
    <SolidColorBrush x:Key="DuotonePurpleFill" Color="#337C3AED" />
    <SolidColorBrush x:Key="DuotonePurpleStroke" Color="#7C3AED" />

    <!-- Geometrías 24x24 de ejemplo (Portapapeles, Imagen, Recortar, Agrupar, Ajustar texto) -->
    <x:String x:Key="GeoPasteBack">M6,5 H18 A2,2 0 0 1 20,7 V20 A2,2 0 0 1 18,22 H6 A2,2 0 0 1 4,20 V7 A2,2 0 0 1 6,5 Z</x:String>
    <x:String x:Key="GeoPasteFront">M9,2 H15 A1,1 0 0 1 16,3 V6 H8 V3 A1,1 0 0 1 9,2 Z M8,11 H16 M8,15 H14</x:String>
    <x:String x:Key="GeoImageFill">M3,6 A2,2 0 0 1 5,4 H19 A2,2 0 0 1 21,6 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 Z</x:String>
    <x:String x:Key="GeoImageDetail">M4,17 L9,12 L13,16 L16,13 L20,17 M9,9 A1.5,1.5 0 1 0 9,6 A1.5,1.5 0 1 0 9,9 Z</x:String>
    <x:String x:Key="GeoCropFill">M7,7 H17 V17 H7 Z</x:String>
    <x:String x:Key="GeoCropFrame">M7,2 V17 H22 M2,7 H17 V22</x:String>
    <x:String x:Key="GeoGroupFill">M5,5 H13 V13 H5 Z M11,11 H19 V19 H11 Z</x:String>
    <x:String x:Key="GeoGroupFrame">M3,3 H6 V6 H3 Z M18,3 H21 V6 H18 Z M3,18 H6 V21 H3 Z M18,18 H21 V21 H18 Z</x:String>
    <x:String x:Key="GeoWrapBox">M8,8 H16 V16 H8 Z</x:String>
    <x:String x:Key="GeoWrapLines">M3,4 H21 M3,9 H6 M18,9 H21 M3,15 H6 M18,15 H21 M3,20 H21</x:String>

    <DataTemplate x:Key="DuotoneIcon24Template">
        <Viewbox Width="20" Height="20" Stretch="Uniform">
            <Canvas Width="24" Height="24">
                <Path Data="{Binding SecondaryGeometry}" Fill="{Binding FillBrush}" />
                <Path Data="{Binding PrimaryGeometry}" Stroke="{Binding StrokeBrush}"
                      StrokeThickness="1.75" StrokeStartLineCap="Round"
                      StrokeEndLineCap="Round" StrokeLineJoin="Round" />
            </Canvas>
        </Viewbox>
    </DataTemplate>
</ResourceDictionary>
```

---

## 3. Fluent Ribbon Completo (7 Pestañas Permanentes + 3 Contextuales)

### 3.1 Pestañas permanentes

| Pestaña | Grupos y controles WinUI 3 nativos | Mapeo LaTeX / Mutación IR |
| :--- | :--- | :--- |
| **Inicio** | **Portapapeles**: `SplitButton` `Pegar` (opciones de pegado), `Cortar`, `Copiar`, `ToggleButton` `Copiar formato`. **Fuente**: `ComboBox` Familia/Tamaño, Agrandar/Encoger, Mayúsculas/Minúsculas, Borrar formato, `N`/`K`/`S`/`T`/`x₂`/`x²`, Resaltado (`\hl{}`), Color texto (`\textcolor{}`). **Párrafo**: Viñetas (`itemize`), Numeración (`enumerate`), Lista multinivel, Sangrías, Ordenar, `ToggleButton` Marcas `¶`, Alineación (Izq/Centro/Der/Justificado), Interlineado (`\setstretch{}`), Sombreado, Bordes. **Galería visual de Estilos** (`GridView` horizontal): `Normal`, `Sin espaciado`, `Título 1` (`\section`), `Título 2` (`\subsection`), `Título`, `Subtítulo`, `Énfasis sutil`. **Edición / Editor**: `Buscar`, `Reemplazar`, `Seleccionar`, `Editor`. | `ApplyInlineFormat`, `ApplyParagraphStyle`, `ToggleListEnvironment`, `ClearFormatting`. |
| **Insertar** | **Páginas**: `Portada`, `Página en blanco`, `Salto de página`. **Tablas**: `DropDownButton` con selector grid `8×8`. **Ilustraciones**: `Imágenes` (staging preservando nombre real, `0.65\textwidth`, sin `\caption` forzado), `Formas` (`tikzpicture`), `Íconos`, `Gráficos/PGFPlots`. **Vínculos**: `Vínculo` (`\href`), `Marcador` (`\label`), `Referencia cruzada` (`\ref`/`\eqref`). **Comentarios**: `Nuevo comentario`. **Encabezado y pie**: `Encabezado`, `Pie de página`, `Número de página` (`fancyhdr`). **Texto**: `Cuadro de texto` (`tcolorbox`), `Letra capital` (`lettrine`), `Fecha y hora`. **Símbolos**: `Ecuación`, `Símbolo`. | `StageAndInsertFigure`, `InsertTable`, `InsertShapeNode`, `InsertPgfPlot`, `ConfigureHeaderFooter`, `InsertEquation`. |
| **Diseño** | **Galería visual de Temas y Formato de documento** (`GridView` de miniaturas): Académico Clásico (`article`+CM), IEEE Doble Columna, Moderno Sans (`lmodern`), Tesis Formal (`report`), Memo Ejecutivo. **Personalización**: `Colores` (`xcolor`), `Fuentes`, `Espaciado entre párrafos` (`parskip`), `Establecer como predeterminado`. **Fondo de página**: `Marca de agua` (`draftwatermark`), `Color de página` (`\pagecolor`), `Bordes de página`. | `ApplyDocumentTheme` (actualiza preámbulo sin borrar paquetes del usuario). |
| **Disposición** | **Configurar página**: `Márgenes` (`geometry`), `Orientación`, `Tamaño` (`letterpaper`/`a4paper`), `Columnas` (`multicol`), `Saltos`, `Números de línea` (`lineno`), `Guiones`. **Párrafo**: `NumberBox` `Sangría Izq`, `Sangría Der`, `Espaciado Antes`, `Espaciado Después`. **Organizar**: `Posición`, `Ajustar texto`, `Traer adelante`, `Enviar atrás`, `Panel de selección`, `Alinear`, `Agrupar`, `Girar`. | `UpdatePageGeometry`, `UpdateParagraphMetrics`, `UpdateFigurePlacement`, `GroupVisualNodes`. |
| **Referencias** | **Tabla de contenido**: `Insertar TDC`, `Actualizar`. **Notas**: `Nota al pie` (`\footnote`), `Nota al final` (`\endnote`). **Citas y bibliografía**: `Insertar cita` (`QuickCitationFlyout`), `Administrar fuentes` (`CitationManagerDialog`), `ComboBox` Estilo (`APA`, `IEEE`, `BibTeX`), `Bibliografía`. **Títulos**: `Insertar título/caption` (opcional), `Tabla de ilustraciones` (`\listoffigures`), `Referencia cruzada`. **Índice**: `Marcar entrada`, `Insertar índice`. | `InsertCitation`, `SetBibStyle`, `ToggleFigureCaption`, `InsertTocOrLof`. |
| **Revisar** | **Revisión**: `Editor`, `Ortografía y gramática` (`ISpellChecker`), `Sinónimos`, `Contar palabras`. **Idioma**: `Idioma del documento` (`\usepackage[spanish]{babel}`). **Comentarios**: `Nuevo`, `Eliminar`, `Anterior`, `Siguiente`, `Mostrar`. **Control de cambios**: `Control de cambios`, `Aceptar`, `Rechazar`. **Comparar**. | `SetDocumentLanguage`, `SetTrackChanges`, `AcceptOrRejectChange`. |
| **Vista** | **Vistas**: `Modo lectura`, `Diseño de impresión`, `Esquema`, `Borrador`. **Movimiento**: `Vertical`, `En paralelo`. **Mostrar**: `CheckBox` `Regla`, `Líneas de cuadrícula`, `Panel de navegación`. **Zoom**: `Zoom`, `100%`, `Una página`, `Varias páginas`, `Ancho de página`. | `WordViewState` local + actualización de `WordCanvasController`. |

### 3.2 Pestañas contextuales dinámicas

| Pestaña contextual | Activación | Controles y traducción LaTeX |
| :--- | :--- | :--- |
| **Formato de imagen** | Nodo `Figure` o `VisualGroup` seleccionado | `ToggleButton` **Recortar en lienzo** (`trim={l b r t}, clip`), `Restablecer recorte`, `Posición libre`, `Ajustar texto` (`En línea`, `Cuadrado` → `wrapfigure`, `Estrecho`, `Arriba y abajo` → `figure`, `Detrás/Delante del texto` → `tikzpicture overlay`), `Traer adelante`, `Enviar atrás`, `Agrupar`/`Desagrupar`, `Girar`, `NumberBox` `Ancho` (`0.65\textwidth` por defecto), `Alto`, `ToggleButton` `Pie de figura` (opcional). |
| **Formato de forma** | Nodo `Shape` (`tikzpicture`) seleccionado | Insertar forma, Relleno, Contorno, Texto en forma, Posición, Ajustar texto, Z-Order, Agrupar, Girar, Dimensiones. |
| **Diseño / Disposición de tabla** | Cursor dentro de nodo `Table` | Estilo `booktabs`/cuadrícula, Fila encabezado, Filas con bandas, Insertar/Eliminar filas y columnas, Combinar/Dividir celdas, Alineación 9 posiciones. |

---

## 4. Contrato FlatBuffers (`core/schemas/word_visual_ir.fbs`)

```fbs
// SPDX-License-Identifier: Apache-2.0
namespace texsync.ir.word;

enum TextWrapMode : ubyte { Inline = 0, Square = 1, Tight = 2, TopAndBottom = 3, BehindText = 4, InFrontOfText = 5 }
enum HorizontalAnchor : ubyte { Left = 0, Center = 1, Right = 2, FreeOffset = 3 }
enum GroupLatexStrategy : ubyte { Subfigure = 0, Minipage = 1, TikzPicture = 2 }

struct CropRect { left_pt: float32; bottom_pt: float32; right_pt: float32; top_pt: float32; }
struct Point2D { x_pt: float32; y_pt: float32; }

table FigurePlacement {
  node_id: uint64;
  wrap_mode: TextWrapMode = TopAndBottom;
  h_anchor: HorizontalAnchor = Center;
  offset_pt: Point2D;
  width_textwidth: float32 = 0.65;
  height_pt: float32 = 0.0;
  rotation_deg: float32 = 0.0;
  z_index: int32 = 0;
  keep_aspect_ratio: bool = true;
  anchor_paragraph_id: uint64 = 0;
}

// Mutación canónica unificada (reemplaza MoveFigure + ReanchorFigure)
table UpdateFigurePlacementCmd { placement: FigurePlacement (required); }
table CropFigureCmd { node_id: uint64; crop: CropRect; reset_crop: bool = false; }
table GroupVisualNodesCmd {
  group_id: uint64;
  member_node_ids: [uint64] (required);
  strategy: GroupLatexStrategy = Subfigure;
  ungroup: bool = false;
  shared_caption: string;
}
table ToggleFigureCaptionCmd { node_id: uint64; enabled: bool; caption_text: string; }
table DocumentThemeCmd {
  theme_id: string (required);
  document_class: string (required);
  font_package: string;
  primary_color_hex: string;
  paragraph_spacing_pt: float32;
}

union WordMutationPayload {
  UpdateFigurePlacementCmd,
  CropFigureCmd,
  GroupVisualNodesCmd,
  ToggleFigureCaptionCmd,
  DocumentThemeCmd
}

table WordMutationEnvelope { revision: uint64; command: WordMutationPayload (required); }
root_type WordMutationEnvelope;
```

---

## 5. Mutaciones Rust (`core/crates/texsync-ir/src/word_mutations.rs`)

```rust
// SPDX-License-Identifier: Apache-2.0
use std::fmt::Write;

#[derive(Debug, Clone, Copy, PartialEq, Default)]
pub struct CropRect { pub left_pt: f32, pub bottom_pt: f32, pub right_pt: f32, pub top_pt: f32 }
impl CropRect {
    pub fn is_empty(&self) -> bool {
        self.left_pt.abs() < 0.1 && self.bottom_pt.abs() < 0.1 && self.right_pt.abs() < 0.1 && self.top_pt.abs() < 0.1
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TextWrapMode { Inline, Square, Tight, TopAndBottom, BehindText, InFrontOfText }
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum HorizontalAnchor { Left, Center, Right, FreeOffset }
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GroupLatexStrategy { Subfigure, Minipage, TikzPicture }

#[derive(Debug, Clone)]
pub struct FigureNode {
    pub id: u64,
    pub staged_path: String,          // Nombre real preservado, ej. "assets/motor_pid.png"
    pub width_textwidth: f32,         // 0.65 por defecto
    pub height_pt: Option<f32>,
    pub rotation_deg: f32,
    pub wrap_mode: TextWrapMode,
    pub h_anchor: HorizontalAnchor,
    pub offset_pt: (f32, f32),
    pub z_index: i32,
    pub crop: CropRect,
    pub caption: Option<String>,      // None por defecto (sin pie forzado)
    pub label: Option<String>,
    pub group_id: Option<u64>,
}

#[derive(Debug, Clone)]
pub struct VisualGroup {
    pub group_id: u64,
    pub member_ids: Vec<u64>,
    pub strategy: GroupLatexStrategy,
    pub shared_caption: Option<String>,
}

#[derive(Debug, Clone)]
pub struct LatexPatch { pub required_packages: Vec<&'static str>, pub generated_latex: String }

pub fn emit_figure_latex(fig: &FigureNode) -> LatexPatch {
    let mut pkgs = vec!["graphicx"];
    let mut opts = vec![format!("width={:.2}\\textwidth", fig.width_textwidth.clamp(0.05, 1.0))];
    if let Some(h) = fig.height_pt { opts.push(format!("height={:.1}pt", h)); }
    if fig.rotation_deg.abs() > 0.1 { opts.push(format!("angle={:.1}", -fig.rotation_deg)); }
    if !fig.crop.is_empty() {
        opts.push(format!("trim={{{:.1}pt {:.1}pt {:.1}pt {:.1}pt}},clip",
            fig.crop.left_pt, fig.crop.bottom_pt, fig.crop.right_pt, fig.crop.top_pt));
    }
    let inc = format!("\\includegraphics[{}]{{{}}}", opts.join(","), fig.staged_path);
    let mut out = String::new();

    match fig.wrap_mode {
        TextWrapMode::Inline => { let _ = write!(out, "{inc}"); }
        TextWrapMode::Square | TextWrapMode::Tight => {
            pkgs.push("wrapfig");
            let side = if fig.h_anchor == HorizontalAnchor::Left { "l" } else { "r" };
            let _ = writeln!(out, "\\begin{{wrapfigure}}{{{side}}}{{{:.2}\\textwidth}}\n  \\centering\n  {inc}", (fig.width_textwidth + 0.03).min(0.95));
            if let Some(c) = &fig.caption { let _ = writeln!(out, "  \\caption{{{c}}}"); }
            if let Some(l) = &fig.label { let _ = writeln!(out, "  \\label{{{l}}}"); }
            let _ = write!(out, "\\end{{wrapfigure}}");
        }
        TextWrapMode::BehindText | TextWrapMode::InFrontOfText => {
            pkgs.push("tikz");
            let _ = writeln!(out, "\\begin{{tikzpicture}}[remember picture,overlay]");
            let _ = writeln!(out, "  \\node[anchor=north west,inner sep=0pt] at ([xshift={:.1}pt,yshift=-{:.1}pt]current page.north west) {{{inc}}};",
                fig.offset_pt.0, fig.offset_pt.1);
            let _ = write!(out, "\\end{{tikzpicture}}");
        }
        TextWrapMode::TopAndBottom => {
            let align = match fig.h_anchor {
                HorizontalAnchor::Left => "\\raggedright",
                HorizontalAnchor::Right => "\\raggedleft",
                _ => "\\centering",
            };
            let _ = writeln!(out, "\\begin{{figure}}[!htbp]\n  {align}\n  {inc}");
            if let Some(c) = &fig.caption { let _ = writeln!(out, "  \\caption{{{c}}}"); }
            if let Some(l) = &fig.label { let _ = writeln!(out, "  \\label{{{l}}}"); }
            let _ = write!(out, "\\end{{figure}}");
        }
    }
    LatexPatch { required_packages: pkgs, generated_latex: out }
}

pub fn emit_grouped_nodes_latex(group: &VisualGroup, members: &[&FigureNode]) -> LatexPatch {
    let mut out = String::new();
    match group.strategy {
        GroupLatexStrategy::Subfigure => {
            let col_w = (0.94 / (members.len().max(1) as f32)).min(0.48);
            let _ = writeln!(out, "\\begin{{figure}}[!htbp]\n  \\centering");
            for (i, fig) in members.iter().enumerate() {
                let _ = writeln!(out, "  \\begin{{subfigure}}[b]{{{:.2}\\textwidth}}\n    \\centering\n    \\includegraphics[width=\\linewidth]{{{}}}", col_w, fig.staged_path);
                if let Some(c) = &fig.caption { let _ = writeln!(out, "    \\caption{{{c}}}"); }
                let _ = writeln!(out, "  \\end{{subfigure}}{}", if i + 1 < members.len() { "\\hfill" } else { "" });
            }
            if let Some(sc) = &group.shared_caption { let _ = writeln!(out, "  \\caption{{{sc}}}"); }
            let _ = write!(out, "\\end{{figure}}");
            LatexPatch { required_packages: vec!["graphicx", "subcaption"], generated_latex: out }
        }
        GroupLatexStrategy::Minipage => {
            let col_w = (0.94 / (members.len().max(1) as f32)).min(0.48);
            for (i, fig) in members.iter().enumerate() {
                let _ = writeln!(out, "\\begin{{minipage}}{{{:.2}\\textwidth}}\n  \\centering\n  \\includegraphics[width=\\linewidth]{{{}}}\n\\end{{minipage}}{}",
                    col_w, fig.staged_path, if i + 1 < members.len() { "\\hfill" } else { "" });
            }
            LatexPatch { required_packages: vec!["graphicx"], generated_latex: out }
        }
        GroupLatexStrategy::TikzPicture => {
            let _ = writeln!(out, "\\begin{{tikzpicture}}");
            for fig in members {
                let _ = writeln!(out, "  \\node[anchor=north west,inner sep=0pt] at ({:.1}pt,-{:.1}pt) {{\\includegraphics[width={:.2}\\textwidth]{{{}}}}};",
                    fig.offset_pt.0, fig.offset_pt.1, fig.width_textwidth, fig.staged_path);
            }
            let _ = write!(out, "\\end{{tikzpicture}}");
            LatexPatch { required_packages: vec!["graphicx", "tikz"], generated_latex: out }
        }
    }
}
```

---

## 6. XAML del Ribbon y Manipulador Win2D (Mover / Recortar / Agrupar)

### 6.1 `WordRibbonControl.xaml` (esqueleto con pestaña contextual `Formato de imagen`)

```xml
<UserControl
    x:Class="TeXSync.App.Views.WordViewer.Ribbon.WordRibbonControl"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Grid RowDefinitions="32,Auto">
        <Grid Grid.Row="0" ColumnDefinitions="*,Auto">
            <SelectorBar x:Name="RibbonTabs" SelectionChanged="OnRibbonTabChanged">
                <SelectorBarItem Tag="Home" Text="Inicio" IsSelected="True"/>
                <SelectorBarItem Tag="Insert" Text="Insertar"/>
                <SelectorBarItem Tag="Design" Text="Diseño"/>
                <SelectorBarItem Tag="Layout" Text="Disposición"/>
                <SelectorBarItem Tag="References" Text="Referencias"/>
                <SelectorBarItem Tag="Review" Text="Revisar"/>
                <SelectorBarItem Tag="View" Text="Vista"/>
                <!-- Pestañas contextuales visibles según selección -->
                <SelectorBarItem x:Name="ImageFormatTab" Tag="ImageFormat" Text="Formato de imagen" Visibility="Collapsed"/>
                <SelectorBarItem x:Name="ShapeFormatTab" Tag="ShapeFormat" Text="Formato de forma" Visibility="Collapsed"/>
                <SelectorBarItem x:Name="TableDesignTab" Tag="TableDesign" Text="Diseño de tabla" Visibility="Collapsed"/>
            </SelectorBar>
            <ToggleButton Grid.Column="1" x:Name="CollapseRibbonBtn" Width="32" Height="28" ToolTipService.ToolTip="Contraer cinta">
                <FontIcon Glyph="&#xE70E;" FontSize="12"/>
            </ToggleButton>
        </Grid>

        <!-- Banda contextual: Formato de imagen (recorte, ajuste, agrupación, tamaño proporcional) -->
        <ScrollViewer Grid.Row="1" x:Name="ImageFormatBand" Visibility="Collapsed"
                      HorizontalScrollBarVisibility="Auto" VerticalScrollBarVisibility="Disabled" Height="82">
            <StackPanel Orientation="Horizontal" Spacing="8" Padding="8,4">
                <ToggleButton x:Name="CropModeToggle" Content="Recortar" Checked="OnCropModeChanged" Unchecked="OnCropModeChanged"/>
                <Button Content="Restablecer recorte" Click="OnResetCropClick"/>
                <AppBarSeparator/>
                <DropDownButton Content="Ajustar texto">
                    <DropDownButton.Flyout>
                        <MenuFlyout>
                            <MenuFlyoutItem Text="En línea con el texto" Tag="Inline" Click="OnWrapModeSelected"/>
                            <MenuFlyoutItem Text="Cuadrado (wrapfigure)" Tag="Square" Click="OnWrapModeSelected"/>
                            <MenuFlyoutItem Text="Arriba y abajo (figure)" Tag="TopAndBottom" Click="OnWrapModeSelected"/>
                            <MenuFlyoutItem Text="Delante del texto (libre)" Tag="InFrontOfText" Click="OnWrapModeSelected"/>
                            <MenuFlyoutItem Text="Detrás del texto (libre)" Tag="BehindText" Click="OnWrapModeSelected"/>
                        </MenuFlyout>
                    </DropDownButton.Flyout>
                </DropDownButton>
                <Button Content="Agrupar" Click="OnGroupSelectedClick"/>
                <Button Content="Desagrupar" Click="OnUngroupSelectedClick"/>
                <Button Content="Traer adelante" Click="OnBringForwardClick"/>
                <Button Content="Enviar atrás" Click="OnSendBackwardClick"/>
                <AppBarSeparator/>
                <NumberBox Header="Ancho (\textwidth)" Value="0.65" Minimum="0.15" Maximum="1.0" SmallChange="0.05"
                           Width="130" ValueChanged="OnFigureWidthChanged"/>
                <ToggleButton x:Name="CaptionToggle" Content="Pie de figura" Checked="OnCaptionToggled" Unchecked="OnCaptionToggled"/>
            </StackPanel>
        </ScrollViewer>
    </Grid>
</UserControl>
```

### 6.2 Manipulador Win2D (`WordCanvasController.cs`: mover libre, recortar en vivo y agrupar)

```csharp
// SPDX-License-Identifier: Apache-2.0
using Microsoft.Graphics.Canvas;
using System.Numerics;
using Windows.Foundation;
using Windows.UI;

namespace TeXSync.App.Views.WordViewer.Canvas;

public enum CanvasInteractionMode { SelectOrMove, Resize, Crop }

public sealed class WordFigureVisual
{
    public ulong NodeId { get; init; }
    public Rect BoundsDip { get; set; }
    public float CropLeft { get; set; }
    public float CropTop { get; set; }
    public float CropRight { get; set; }
    public float CropBottom { get; set; }
    public ulong? GroupId { get; set; }
}

public sealed class WordCanvasController
{
    public CanvasInteractionMode Mode { get; set; } = CanvasInteractionMode.SelectOrMove;
    public HashSet<ulong> SelectedNodeIds { get; } = [];
    public List<float> ActiveVerticalGuidesDip { get; } = [];

    /// Dibuja manejadores de selección o asas negras de recorte directo en el lienzo Win2D.
    public void DrawSelectionOverlay(CanvasDrawingSession ds, WordFigureVisual fig)
    {
        var r = fig.BoundsDip;
        if (Mode == CanvasInteractionMode.Crop)
        {
            // Sombra semitransparente fuera del área recortada + asas gruesas en L
            ds.DrawRectangle(r, Color.FromArgb(220, 30, 30, 30), 2f);
            DrawCropCornerHandle(ds, (float)r.Left, (float)r.Top, 1, 1);
            DrawCropCornerHandle(ds, (float)r.Right, (float)r.Top, -1, 1);
            DrawCropCornerHandle(ds, (float)r.Left, (float)r.Bottom, 1, -1);
            DrawCropCornerHandle(ds, (float)r.Right, (float)r.Bottom, -1, -1);
        }
        else
        {
            var accent = Color.FromArgb(255, 43, 124, 211);
            ds.DrawRectangle(r, accent, 1.5f);
            foreach (var p in new[] {
                new Vector2((float)r.Left, (float)r.Top), new Vector2((float)r.Right, (float)r.Top),
                new Vector2((float)r.Left, (float)r.Bottom), new Vector2((float)r.Right, (float)r.Bottom) })
            {
                ds.FillCircle(p, 4.5f, Colors.White);
                ds.DrawCircle(p, 4.5f, accent, 1.5f);
            }
        }

        // Guías magnéticas de alineación
        foreach (var gx in ActiveVerticalGuidesDip)
            ds.DrawLine(gx, 0, gx, 1400, Color.FromArgb(200, 216, 59, 1), 1f);
    }

    private static void DrawCropCornerHandle(CanvasDrawingSession ds, float x, float y, int dx, int dy)
    {
        var dark = Color.FromArgb(255, 20, 20, 20);
        ds.DrawLine(x, y, x + dx * 12f, y, dark, 3.5f);
        ds.DrawLine(x, y, x, y + dy * 12f, dark, 3.5f);
    }
}
```

---

## 7. Autoformateo, Ortografía y Sugerencias

- **`WordAutoFormatEngine`**: intercepta espacio/Enter en `WordPageCanvas` para convertir `- ` / `* ` en `\begin{itemize}`, `1. ` en `\begin{enumerate}`, `--`/`---` en en-dash/em-dash, comillas rectas en tipográficas según idioma (`babel`) y `1/2` o `x^2` en modo matemático opcional (siempre reversible con `Ctrl+Z` en 1 paso).
- **`WindowsSpellCheckerService`**: usa la API nativa COM de Windows (`ISpellCheckerFactory` / `ISpellChecker`) para subrayado rojo de ortografía y menú contextual de sugerencias sin librerías externas.
- **Tarjetas de sugerencias (`Editor`)**: muestra avisos accionables (p. ej. párrafos sin estilo de título, imágenes con ancho > `0.95\textwidth`, referencias `\ref` sin etiqueta).

---

## 8. Plan de Implementación por Sub-fases para Codex

| Sub-fase | Tareas concretas | Criterios de aceptación |
| :--- | :--- | :--- |
| **3A — IR Word + Íconos Duotono** | Compilar `word_visual_ir.fbs`, implementar `word_mutations.rs` (`UpdateFigurePlacement`, `CropFigure`, `GroupVisualNodes`) y crear `WordDuotoneIcons.xaml`. | `cargo test -p texsync-ir` verde; round-trip de recorte `trim={l b r t}, clip`, `wrapfigure` y `subfigure`/`tikzpicture` validado. |
| **3B — Ribbon 7 pestañas + Contextuales** | Construir `WordRibbonControl.xaml` con las 7 pestañas completas, galerías de Estilos y Temas, y activación automática de `Formato de imagen`, `Formato de forma` y `Diseño de tabla`. | `dotnet build` limpio; seleccionar una imagen muestra `Formato de imagen` sin mover ni alterar la barra superior global. |
| **3C — Manipulación Win2D + Autoformateo** | Implementar `WordCanvasController` (arrastre libre + guías magnéticas + recorte interactivo + agrupación con `Ctrl+clic`), `WordAutoFormatEngine` y `WindowsSpellCheckerService`. | Recortar o agrupar imágenes en Word actualiza `.tex` al instante preservando el nombre real del archivo y `0.65\textwidth` inicial. |
