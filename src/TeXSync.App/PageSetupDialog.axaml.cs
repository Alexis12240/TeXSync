using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Cuadro Configurar página: márgenes, orientación, tamaño de papel (de la lista o personalizado) y distancia
/// de encabezado y pie, para la sección del cursor, lo que sigue o todo el documento, y encuadernación (todo el documento). Solo cambia los valores que se tocaron,
/// así que las demás medidas de cada sección se conservan exactas.
/// </summary>
public sealed partial class PageSetupDialog : Window
{
    /// <summary>Los tamaños con nombre, en el orden de la lista.</summary>
    private static readonly PaperSize[] Papers = [.. PaperSize.Offered];

    /// <summary>Lo menos que puede medir el texto a lo ancho y a lo alto: 1 cm.</summary>
    private const double SmallestText = 1;

    private const string CustomPaper = "Tamaño personalizado";

    /// <summary>Qué cambiar y dónde.</summary>
    /// <param name="ChangesMargins">Se tocó alguno de los cuatro márgenes.</param>
    public sealed record Result(Func<PageSetup, PageSetup> Change, PageScope Scope, PageBinding Binding, bool ChangesMargins);

    private readonly PageSetup _initial;
    private readonly decimal[] _start;
    private bool _updating;

    public PageSetupDialog()
        : this(PageSetup.Default, default, 0)
    {
    }

    /// <param name="tab">Pestaña inicial: 0 Márgenes, 1 Papel, 2 Diseño.</param>
    public PageSetupDialog(PageSetup page, PageBinding binding, int tab)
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

        OrientationBox.Show([("Vertical", Sketches.Orientation(portrait: true)), ("Horizontal", Sketches.Orientation(portrait: false))]);
        OrientationBox.SelectedIndex = page.Orientation == PageOrientation.Landscape ? 1 : 0;
        OrientationBox.SelectionChanged += (_, _) => Turn();

        GutterSideBox.SelectedIndex = binding.GutterAtTop ? 1 : 0;
        PagesBox.Show([("Todas iguales", Sketches.Margins(1, 1, 1.2, 1.2, mirrored: false)), ("Como un libro", Sketches.Margins(1, 1, 2, 1, mirrored: true))]);
        PagesBox.SelectedIndex = binding.Mirrored ? 1 : 0;
        GutterSideBox.SelectionChanged += (_, _) => Refresh();
        PagesBox.SelectionChanged += (_, _) => Refresh();

        VerticalBox.Show(new[] { ("Arriba", PageAlignment.Top), ("Al centro", PageAlignment.Center), ("Repartido", PageAlignment.Justify), ("Abajo", PageAlignment.Bottom) }.Select(a => (a.Item1, Sketches.VerticalPlace(a.Item2))));
        VerticalBox.SelectedIndex = (int)page.VerticalAlignment;
        VerticalBox.SelectionChanged += (_, _) => Refresh();

        // Cada hoja a la misma escala, para comparar tamaños de un vistazo.
        var scale = 50 / Papers.Where(p => p.Height <= 420).Max(p => p.Height);
        PaperBox.ItemsSource = Papers.Select(p => PaperRow(p.Name, $"{p.Width / 10:0.##} × {p.Height / 10:0.##} cm", Sketches.Paper(p.Width, p.Height, scale)))
            .Append(PaperRow(CustomPaper, "Escribe el ancho y el alto", new TextBlock { Classes = { "icon" }, Text = "\ue3c9", Width = 46 })).ToList();
        PaperBox.SelectionChanged += (_, _) => ChoosePaper();

        OkButton.Click += (_, _) => Close(new Result(Change(), (PageScope)Math.Max(ApplyTo.SelectedIndex, 0), Binding, Boxes.Take(4).Zip(_start).Any(b => b.First.Value != b.Second)));
        CancelButton.Click += (_, _) => Close(null);
        Refresh();
    }

    private static StackPanel PaperRow(string name, string size, Control picture)
    {
        var row = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Spacing = 12,
            Children =
            {
                picture,
                new StackPanel { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Children = { new TextBlock { Classes = { "rowName" }, Text = name }, new TextBlock { Classes = { "detail" }, FontSize = 12, Text = size } } },
            },
        };
        Avalonia.Automation.AutomationProperties.SetName(row, $"{name}, {size}");
        return row;
    }

    private NumericUpDown[] Boxes => [TopBox, BottomBox, LeftBox, RightBox, GutterBox, WidthBox, HeightBox, HeaderBox, FooterBox];

    private static decimal Cm(Length length) => Math.Round((decimal)length.Inches * 2.54m, 2);

    private static Length FromCm(decimal? cm) => Length.FromMillimeters((double)(cm ?? 0) * 10);

    private bool Mirrored => PagesBox.SelectedIndex == 1;

    /// <summary>Con márgenes simétricos la encuadernación va siempre en el lado interior, como en Word.</summary>
    private PageBinding Binding => new(Mirrored, !Mirrored && GutterSideBox.SelectedIndex == 1);

    private bool Landscape => OrientationBox.SelectedIndex == 1;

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
        if (_updating || PaperBox.SelectedIndex is var index && (index < 0 || index >= Papers.Length))
        {
            return;
        }

        var (width, height) = (Papers[index].Width, Papers[index].Height);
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
        var match = Array.FindIndex(Papers, p => Math.Abs(p.Width / 10 - shortSide) < 0.05 && Math.Abs(p.Height / 10 - longSide) < 0.05);
        _updating = true;
        PaperBox.SelectedIndex = match >= 0 ? match : Papers.Length;
        PaperBox.ScrollIntoView(PaperBox.SelectedIndex);
        _updating = false;
        (LeftLabel.Text, RightLabel.Text) = Mirrored ? ("Por dentro", "Por fuera") : ("Izquierda", "Derecha");
        GutterSideBox.IsEnabled = !Mirrored;
        var (textWidth, textHeight) = TextSize(width, height);
        Problem.IsVisible = textWidth < SmallestText || textHeight < SmallestText;
        OkButton.IsEnabled = !Problem.IsVisible;
        DrawPreview(width, height);
    }

    private static double Of(NumericUpDown box) => (double)(box.Value ?? 0);

    private (double Width, double Height) TextSize(double width, double height)
    {
        var top = Binding.GutterAtTop;
        return (width - Of(LeftBox) - Of(RightBox) - (top ? 0 : Of(GutterBox)), height - Of(TopBox) - Of(BottomBox) - (top ? Of(GutterBox) : 0));
    }

    /// <summary>La hoja a escala, o las dos de un pliego con márgenes simétricos, con el área de texto marcada y unas líneas de muestra.</summary>
    private void DrawPreview(double width, double height)
    {
        foreach (var canvas in new[] { Preview, PaperPreview, LayoutPreview })
        {
            canvas.Children.Clear();
            if (width <= 0 || height <= 0)
            {
                continue;
            }

            var sheets = Mirrored ? 2 : 1;
            var scale = (PreviewSize - 10) / Math.Max(width * sheets, height);
            var (w, h) = (width * scale, height * scale);
            for (var i = 0; i < sheets; i++)
            {
                // En el pliego, la par va a la izquierda y su margen interior queda a la derecha.
                DrawSheet(canvas, (PreviewSize - (w * sheets)) / 2 + (i * w), (PreviewSize - h) / 2, w, h, scale, swapped: Mirrored && i == 0);
            }
        }
    }

    private const double PreviewSize = 230;

    private void DrawSheet(Canvas canvas, double x, double y, double w, double h, double scale, bool swapped)
    {
        void Add(Rectangle shape, double left, double top)
        {
            Canvas.SetLeft(shape, left);
            Canvas.SetTop(shape, top);
            canvas.Children.Add(shape);
        }

        Add(new Rectangle { Width = w, Height = h, Fill = Brushes.White, Stroke = SheetEdge, StrokeThickness = 1, RadiusX = 2, RadiusY = 2 }, x, y);
        var gutter = Of(GutterBox) * scale;
        var atTop = Binding.GutterAtTop;
        if (gutter > 0)
        {
            Add(new Rectangle { Width = atTop ? w : gutter, Height = atTop ? gutter : h, Fill = GutterFill }, swapped ? x + w - gutter : x, y);
        }

        var left = x + (swapped ? Of(RightBox) * scale : (Of(LeftBox) * scale) + (atTop ? 0 : gutter));
        var top = y + (Of(TopBox) * scale) + (atTop ? gutter : 0);
        var (textWidth, textHeight) = TextSize(w / scale, h / scale);
        (textWidth, textHeight) = (textWidth * scale, textHeight * scale);
        if (textWidth <= 2 || textHeight <= 2)
        {
            return;
        }

        // Con otra alineación vertical, unas pocas líneas: así se ve dónde quedan.
        var alignment = (PageAlignment)Math.Max(VerticalBox.SelectedIndex, 0);
        var few = alignment is PageAlignment.Center or PageAlignment.Bottom ? Math.Min(textHeight, 44) : textHeight;
        var start = top + ((textHeight - few) / (alignment == PageAlignment.Center ? 2 : 1));
        for (var line = start + 3; line < start + few - 3; line += 7)
        {
            Add(new Rectangle { Width = Math.Max(textWidth - 6, 1), Height = 2, Fill = TextFill, RadiusX = 1, RadiusY = 1 }, left + 3, line);
        }

        Add(new Rectangle { Width = textWidth, Height = textHeight, Stroke = Marked, StrokeThickness = 1, StrokeDashArray = [3, 2] }, left, top);
        if (canvas == LayoutPreview)
        {
            // El encabezado y el pie, a su distancia del borde.
            Add(new Rectangle { Width = textWidth / 2, Height = 3, Fill = Marked }, left, y + (Of(HeaderBox) * scale));
            Add(new Rectangle { Width = textWidth / 2, Height = 3, Fill = Marked }, left, Math.Max(y, y + h - (Of(FooterBox) * scale) - 3));
        }
    }

    private static readonly IBrush SheetEdge = new SolidColorBrush(Color.Parse("#C3C9D6")).ToImmutable();
    private static readonly IBrush TextFill = new SolidColorBrush(Color.Parse("#D3D8E2")).ToImmutable();
    private static readonly IBrush GutterFill = new SolidColorBrush(Color.Parse("#D5DEF7")).ToImmutable();
    private static readonly IBrush Marked = new SolidColorBrush(Color.Parse("#1E40AF")).ToImmutable();

    /// <summary>Cambio que aplica solo los valores que difieren de los de partida.</summary>
    private Func<PageSetup, PageSetup> Change()
    {
        var values = Boxes.Select(b => b.Value ?? 0).ToArray();
        var changed = values.Select((v, i) => v != _start[i]).ToArray();
        var orientation = Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        var turned = orientation != _initial.Orientation;
        var alignment = (PageAlignment)VerticalBox.SelectedIndex;
        Length Pick(int index, Length current) => changed[index] ? FromCm(values[index]) : current;
        return page =>
        {
            var m = page.Margins;
            return page with
            {
                Orientation = turned ? orientation : page.Orientation,
                Width = Pick(5, page.Width),
                Height = Pick(6, page.Height),
                VerticalAlignment = alignment != _initial.VerticalAlignment ? alignment : page.VerticalAlignment,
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
