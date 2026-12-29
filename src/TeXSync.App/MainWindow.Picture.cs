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
    private static readonly (string Title, string Short, string Use, TextWrap? Wrap)[] WrapOptions =
    [
        ("En línea con el texto", "En línea", "Se mueve con el texto, como una letra más", null),
        ("Cuadrado", "Cuadrado", "El texto la rodea en un recuadro", TextWrap.Square),
        ("Estrecho", "Estrecho", "El texto sigue su contorno", TextWrap.Tight),
        ("Transparente", "Transparente", "El texto entra también en sus huecos", TextWrap.Through),
        ("Arriba y abajo", "Arriba y abajo", "Sin texto a los lados", TextWrap.TopAndBottom),
        ("Detrás del texto", "Detrás", "Como una marca de agua", TextWrap.BehindText),
        ("Delante del texto", "Delante", "Tapa lo que haya debajo", TextWrap.InFrontOfText),
    ];

    private void BuildPictureControls()
    {
        WrapTextButton.Flyout = Gallery(menu => menu.Rows(WrapOptions.Select(o => new Choice(o.Title, Sketches.Wrap(o.Wrap), () => Pages.WrapDrawing(o.Wrap))
        {
            Detail = o.Use,
            Chosen = Pages.CurrentDrawing is not null && Pages.CurrentPlacement?.Wrap == o.Wrap,
        })));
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

        CropButton.Click += (_, _) => Act(Pages.ToggleCrop);
        CropRatioButton.Flyout = Gallery(FillCropRatios);
        ResetCropButton.Click += (_, _) => Act(Pages.ResetCrop);
        BringForwardButton.Flyout = Gallery(menu => menu.Tiles(3,
        [
            new("Un puesto", Sketches.Order(1), () => Pages.Arrange(Arrangement.BringForward)),
            new("Al frente", Sketches.Order(2), () => Pages.Arrange(Arrangement.BringToFront)),
            new("Sobre el texto", Sketches.Wrap(TextWrap.InFrontOfText), () => Pages.WrapDrawing(TextWrap.InFrontOfText)),
        ]));
        SendBackwardButton.Flyout = Gallery(menu => menu.Tiles(3,
        [
            new("Un puesto", Sketches.Order(1), () => Pages.Arrange(Arrangement.SendBackward)),
            new("Al fondo", Sketches.Order(0), () => Pages.Arrange(Arrangement.SendToBack)),
            new("Tras el texto", Sketches.Wrap(TextWrap.BehindText), () => Pages.WrapDrawing(TextWrap.BehindText)),
        ]));
        ShapeStyleButton.Flyout = Gallery(FillShapeStyles);
        ShapeFillButton.Flyout = Gallery(FillShapeFill);
        ShapeLineButton.Flyout = Gallery(FillShapeLine);
        GroupButton.Flyout = Gallery(menu => menu.Tiles(2,
        [
            new("Agrupar", Sketches.Group(true), Pages.Group) { Enabled = Pages.CanGroup },
            new("Desagrupar", Sketches.Group(false), Pages.Ungroup) { Enabled = Pages.CanUngroup },
        ]));
    }

    /// <summary>Las proporciones de Recortar de Word: cuadrada, vertical y horizontal.</summary>
    private void FillCropRatios(Gallery menu)
    {
        foreach (var (title, ratios) in new (string, (int Width, int Height)[])[]
        {
            ("Cuadrada", [(1, 1)]),
            ("Vertical", [(2, 3), (3, 4), (3, 5), (4, 5)]),
            ("Horizontal", [(3, 2), (4, 3), (5, 3), (5, 4), (16, 9), (16, 10)]),
        })
        {
            menu.Title(title);
            menu.Tiles(4, ratios.Select(r => new Choice($"{r.Width}:{r.Height}", Sketches.Crop(r.Width / (double)r.Height), () => Pages.CropTo(r.Width / (double)r.Height))));
        }
    }

    /// <summary>
    /// Muestra la pestaña con una imagen o forma seleccionada, con el nombre que le da Word; el orden solo se
    /// puede cambiar si flota.
    /// </summary>
    private void SyncPictureControls()
    {
        var drawing = Pages.CurrentDrawing;
        ShowTab(PictureTab, drawing is not null);
        var chart = Pages.CurrentChart is not null;
        var diagram = Pages.CurrentDiagramText is not null;
        PictureTab.Header = drawing is TeXSync.Model.Image ? "Formato de imagen" : chart ? "Formato de gráfico" : diagram ? "Formato de SmartArt" : "Formato de forma";
        ChartDataGroup.IsVisible = ChartDataSeparator.IsVisible = chart || diagram;
        ShapePaintGroup.IsVisible = ShapePaintSeparator.IsVisible = Pages.CurrentPaint is not null;
        ShapeFillButton.IsEnabled = Pages.CurrentPaint is { } paint && ShapePaint.CanFill(paint);
        CropGroup.IsVisible = CropSeparator.IsVisible = Pages.CanCrop;
        CropButton.IsChecked = Pages.IsCropping;
        ResetCropButton.IsEnabled = Pages.IsCropped;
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
