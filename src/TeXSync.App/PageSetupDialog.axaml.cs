using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Cuadro Configurar página: márgenes, orientación, tamaño de papel (de la lista o personalizado) y distancia
/// de encabezado y pie, para la sección del cursor o todo el documento. Solo cambia los valores que se tocaron,
/// así que las demás medidas de cada sección se conservan exactas.
/// </summary>
public sealed partial class PageSetupDialog : Window
{
    /// <summary>Tamaños de papel habituales, en milímetros y en vertical.</summary>
    internal static readonly (string Name, double Width, double Height)[] PaperSizes =
    [
        ("Carta", 215.9, 279.4),
        ("Oficio", 215.9, 355.6),
        ("Ejecutivo", 184.15, 266.7),
        ("Tabloide", 279.4, 431.8),
        ("A3", 297, 420),
        ("A4", 210, 297),
        ("A5", 148, 210),
        ("B5 (JIS)", 182, 257),
    ];

    private const string CustomPaper = "Tamaño personalizado";

    /// <summary>Qué cambiar y dónde.</summary>
    public sealed record Result(Func<PageSetup, PageSetup> Change, bool WholeDocument);

    private readonly PageSetup _initial;
    private readonly decimal[] _start;
    private bool _updating;

    public PageSetupDialog()
        : this(PageSetup.Default, 0)
    {
    }

    /// <param name="tab">Pestaña inicial: 0 Márgenes, 1 Papel, 2 Diseño.</param>
    public PageSetupDialog(PageSetup page, int tab)
    {
        InitializeComponent();
        _initial = page;
        Tabs.SelectedIndex = tab;
        var m = page.Margins;
        _start = [.. new[] { m.Top, m.Bottom, m.Left, m.Right, m.Gutter, page.Width, page.Height, m.Header, m.Footer }.Select(Cm)];
        foreach (var (box, value) in Boxes.Zip(_start))
        {
            box.Value = value;
            box.ValueChanged += (_, _) => Refresh();
        }

        PortraitButton.IsChecked = page.Orientation == PageOrientation.Portrait;
        LandscapeButton.IsChecked = page.Orientation == PageOrientation.Landscape;
        LandscapeButton.IsCheckedChanged += (_, _) => Turn();

        PaperBox.ItemsSource = PaperSizes.Select(p => p.Name).Append(CustomPaper).ToList();
        PaperBox.SelectionChanged += (_, _) => ChoosePaper();

        OkButton.Click += (_, _) => Close(new Result(Change(), ApplyTo.SelectedIndex == 1));
        CancelButton.Click += (_, _) => Close(null);
        Refresh();
    }

    private NumericUpDown[] Boxes => [TopBox, BottomBox, LeftBox, RightBox, GutterBox, WidthBox, HeightBox, HeaderBox, FooterBox];

    private static decimal Cm(Length length) => Math.Round((decimal)length.Inches * 2.54m, 2);

    private static Length FromCm(decimal? cm) => Length.FromMillimeters((double)(cm ?? 0) * 10);

    private bool Landscape => LandscapeButton.IsChecked == true;

    /// <summary>Al girar la página se intercambian ancho y alto y giran los márgenes, como en Word.</summary>
    private void Turn()
    {
        _updating = true;
        (WidthBox.Value, HeightBox.Value) = (HeightBox.Value, WidthBox.Value);
        (TopBox.Value, RightBox.Value, BottomBox.Value, LeftBox.Value) = Landscape
            ? (LeftBox.Value, TopBox.Value, RightBox.Value, BottomBox.Value)
            : (RightBox.Value, BottomBox.Value, LeftBox.Value, TopBox.Value);
        _updating = false;
        Refresh();
    }

    private void ChoosePaper()
    {
        if (_updating || PaperBox.SelectedIndex is var index && (index < 0 || index >= PaperSizes.Length))
        {
            return;
        }

        var (_, width, height) = PaperSizes[index];
        var (shortSide, longSide) = ((decimal)Math.Round(width / 10, 2), (decimal)Math.Round(height / 10, 2));
        _updating = true;
        (WidthBox.Value, HeightBox.Value) = Landscape ? (longSide, shortSide) : (shortSide, longSide);
        _updating = false;
        Refresh();
    }

    /// <summary>Pone al día la lista de papel (el que coincide o "personalizado") y la vista previa.</summary>
    private void Refresh()
    {
        if (_updating)
        {
            return;
        }

        var (width, height) = ((double)(WidthBox.Value ?? 0), (double)(HeightBox.Value ?? 0));
        var (shortSide, longSide) = (Math.Min(width, height), Math.Max(width, height));
        var match = Array.FindIndex(PaperSizes, p => Math.Abs(p.Width / 10 - shortSide) < 0.05 && Math.Abs(p.Height / 10 - longSide) < 0.05);
        _updating = true;
        PaperBox.SelectedIndex = match >= 0 ? match : PaperSizes.Length;
        _updating = false;
        DrawPreview(width, height);
    }

    /// <summary>La hoja a escala, con el área de texto marcada y unas líneas de muestra.</summary>
    private void DrawPreview(double width, double height)
    {
        Preview.Children.Clear();
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var scale = 140 / Math.Max(width, height);
        var (w, h) = (width * scale, height * scale);
        var (x, y) = ((150 - w) / 2, (150 - h) / 2);
        var page = new Rectangle { Width = w, Height = h, Fill = Brushes.White, Stroke = Brushes.Gray, StrokeThickness = 1 };
        Canvas.SetLeft(page, x);
        Canvas.SetTop(page, y);
        Preview.Children.Add(page);

        double Value(NumericUpDown box) => (double)(box.Value ?? 0) * scale;
        var left = x + Value(LeftBox) + Value(GutterBox);
        var top = y + Value(TopBox);
        var textWidth = w - Value(LeftBox) - Value(GutterBox) - Value(RightBox);
        var textHeight = h - Value(TopBox) - Value(BottomBox);
        if (textWidth <= 2 || textHeight <= 2)
        {
            return;
        }

        for (var line = top + 2; line < top + textHeight - 2; line += 4)
        {
            var sample = new Rectangle { Width = textWidth, Height = 1.5, Fill = Brushes.LightGray };
            Canvas.SetLeft(sample, left);
            Canvas.SetTop(sample, line);
            Preview.Children.Add(sample);
        }

        var area = new Rectangle
        {
            Width = textWidth,
            Height = textHeight,
            Stroke = Brushes.SteelBlue,
            StrokeThickness = 0.75,
            StrokeDashArray = [3, 2],
        };
        Canvas.SetLeft(area, left);
        Canvas.SetTop(area, top);
        Preview.Children.Add(area);
    }

    /// <summary>Cambio que aplica solo los valores que difieren de los de partida.</summary>
    private Func<PageSetup, PageSetup> Change()
    {
        var values = Boxes.Select(b => b.Value ?? 0).ToArray();
        var changed = values.Select((v, i) => v != _start[i]).ToArray();
        var orientation = Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        var turned = orientation != _initial.Orientation;
        Length Pick(int index, Length current) => changed[index] ? FromCm(values[index]) : current;
        return page =>
        {
            var m = page.Margins;
            return page with
            {
                Orientation = turned ? orientation : page.Orientation,
                Width = Pick(5, page.Width),
                Height = Pick(6, page.Height),
                Margins = m with
                {
                    Top = Pick(0, m.Top),
                    Bottom = Pick(1, m.Bottom),
                    Left = Pick(2, m.Left),
                    Right = Pick(3, m.Right),
                    Gutter = Pick(4, m.Gutter),
                    Header = Pick(7, m.Header),
                    Footer = Pick(8, m.Footer),
                },
            };
        };
    }
}
