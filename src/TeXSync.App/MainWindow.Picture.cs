using Avalonia.Controls;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Pestaña contextual Formato de imagen o de forma, como en Word: aparece al seleccionar una imagen o una forma
/// y su grupo Organizar cambia el ajuste del texto y el orden de apilado.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Opciones de Ajustar texto, en el orden de Word; <c>null</c> = en línea con el texto.</summary>
    private static readonly (string Title, TextWrap? Wrap)[] WrapOptions =
    [
        ("En línea con el texto", null),
        ("Cuadrado", TextWrap.Square),
        ("Estrecho", TextWrap.Tight),
        ("Transparente", TextWrap.Through),
        ("Arriba y abajo", TextWrap.TopAndBottom),
        ("Detrás del texto", TextWrap.BehindText),
        ("Delante del texto", TextWrap.InFrontOfText),
    ];

    private void BuildPictureControls()
    {
        var wrap = new LiveMenu
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Fill = items =>
            {
                var current = Pages.CurrentPlacement?.Wrap;
                foreach (var (title, mode) in WrapOptions)
                {
                    var item = new MenuItem { Header = title, ToggleType = MenuItemToggleType.Radio, IsChecked = Pages.CurrentDrawing is not null && current == mode };
                    item.Click += (_, _) => Act(() => Pages.WrapDrawing(mode));
                    items.Add(item);
                }
            },
        };
        WrapTextButton.Flyout = wrap;
        EditChartButton.Click += (_, _) => Act(() => _ = Pages.EditChartAsync());
        EditDiagramButton.Click += (_, _) => Act(() => _ = Pages.EditDiagramTextAsync());
        ChartButton.Flyout = Gallery(menu =>
        {
            foreach (var group in ChartDialog.AllTypes.GroupBy(t => t.Group))
            {
                menu.Title(group.Key);
                menu.Tiles(3, group.Select(t => new Choice(t.Name, Sketches.Chart(t.Kind, t.Stacked, t.Percent, 1.2), () => _ = Pages.InsertChartAsync(t.Apply(Chart.Sample(t.Kind))))));
            }
        });
        SmartArtButton.Flyout = Gallery(menu => menu.Tiles(3, DocxFile.SmartArtKinds.Select(k => new Choice(k.Name, Sketches.SmartArt(k.Kind), () => _ = Pages.InsertSmartArtAsync(DocxFile.NewSmartArt(k.Kind)))
        {
            Detail = k.Kind switch
            {
                SmartArtKind.Process => "Pasos que van uno detrás de otro",
                SmartArtKind.Cycle => "Etapas que se repiten",
                SmartArtKind.Hierarchy => "Algo que se divide en partes",
                SmartArtKind.OrganizationChart => "Quién depende de quién",
                _ => "Ideas sueltas, sin un orden",
            },
        })));

        BringForwardButton.Flyout = Menu(
            Item(null, "Traer adelante", null, () => Pages.Arrange(Arrangement.BringForward)),
            Item(null, "Traer al frente", null, () => Pages.Arrange(Arrangement.BringToFront)),
            Item(null, "Traer delante del texto", null, () => Pages.WrapDrawing(TextWrap.InFrontOfText)));
        var group = new LiveMenu
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Fill = items =>
            {
                var join = new MenuItem { Header = "Agrupar", IsEnabled = Pages.CanGroup };
                join.Click += (_, _) => Act(Pages.Group);
                var split = new MenuItem { Header = "Desagrupar", IsEnabled = Pages.CanUngroup };
                split.Click += (_, _) => Act(Pages.Ungroup);
                items.Add(join);
                items.Add(split);
            },
        };
        GroupButton.Flyout = group;

        SendBackwardButton.Flyout = Menu(
            Item(null, "Enviar atrás", null, () => Pages.Arrange(Arrangement.SendBackward)),
            Item(null, "Enviar al fondo", null, () => Pages.Arrange(Arrangement.SendToBack)),
            Item(null, "Enviar detrás del texto", null, () => Pages.WrapDrawing(TextWrap.BehindText)));
    }

    /// <summary>
    /// Muestra la pestaña con una imagen o forma seleccionada, con el nombre que le da Word; el orden solo se
    /// puede cambiar si flota.
    /// </summary>
    private void SyncPictureControls()
    {
        var drawing = Pages.CurrentDrawing;
        PictureTab.IsVisible = drawing is not null;
        var chart = Pages.CurrentChart is not null;
        var diagram = Pages.CurrentDiagramText is not null;
        PictureTab.Header = drawing is TeXSync.Model.Image ? "Formato de imagen" : chart ? "Formato de gráfico" : diagram ? "Formato de SmartArt" : "Formato de forma";
        ChartDataGroup.IsVisible = ChartDataSeparator.IsVisible = chart || diagram;
        EditChartButton.IsVisible = chart;
        EditDiagramButton.IsVisible = diagram;
        EditDiagramButton.IsEnabled = Pages.CurrentDiagramText is { IsEmpty: false };
        if (drawing is null && Ribbon.SelectedItem == PictureTab)
        {
            Ribbon.SelectedIndex = 0;
        }

        BringForwardButton.IsEnabled = SendBackwardButton.IsEnabled = Pages.CurrentPlacement is not null;
        GroupButton.IsEnabled = Pages.CanGroup || Pages.CanUngroup;
    }
}
