using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Cuadro Párrafo, como en Word. Sangría y espaciado: alineación, sangrías (con la especial de primera línea o
/// francesa), espacio antes y después, interlineado y "No agregar espacio entre párrafos del mismo estilo".
/// Líneas y saltos de página: líneas viudas y huérfanas, conservar con el siguiente, conservar líneas juntas y
/// salto de página anterior, y las excepciones (suprimir números de línea, no dividir con guiones). Una casilla
/// en la que los párrafos seleccionados no coinciden sale a medias y no cambia nada si no se toca. Solo cambia los valores que se tocaron, así que lo demás de cada párrafo se conserva.
/// </summary>
public sealed partial class ParagraphDialog : Window
{
    private const double PointsPerCm = 72 / 2.54;

    /// <summary>Qué cambiar: la alineación (si se tocó) y el formato directo de cada párrafo.</summary>
    public sealed record Result(ParagraphAlignment? Alignment, Func<ParagraphStyle, ParagraphFormat, ParagraphFormat> Change);

    private readonly object?[] _start;

    public ParagraphDialog()
        : this(ParagraphStyle.Default, [], ParagraphAlignment.Left)
    {
    }

    /// <param name="style">Formato efectivo del párrafo del cursor.</param>
    /// <param name="selected">Formato efectivo de cada párrafo seleccionado, para las casillas.</param>
    public ParagraphDialog(ParagraphStyle style, IReadOnlyList<ParagraphStyle> selected, ParagraphAlignment alignment)
    {
        InitializeComponent();
        Show(AlignmentBox, i => Sketches.Align((ParagraphAlignment)i));
        Show(SpecialBox, i => Sketches.SpecialIndent(i == 2 ? -1 : i));
        Show(LineRuleBox, i => Sketches.LineSpacing(i switch { 1 => 1.5, 2 => 2, 5 => 3, _ => 1 }));
        AlignmentBox.SelectedIndex = (int)alignment;
        LeftBox.Value = Cm(style.TextLeft);
        RightBox.Value = Cm(style.RightIndent);
        SpecialBox.SelectedIndex = style.FirstLineIndent switch { > 0.005 => 1, < -0.005 => 2, _ => 0 };
        SpecialByBox.Value = Cm(Math.Abs(style.FirstLineIndent));
        BeforeBox.Value = (decimal)Math.Round(style.SpaceBefore, 1);
        AfterBox.Value = (decimal)Math.Round(style.SpaceAfter, 1);
        (LineRuleBox.SelectedIndex, LineByBox.Value) = style switch
        {
            { ExactLineHeight: { } exact } => (4, (decimal)Math.Round(exact, 1)),
            { MinimumLineHeight: { } minimum } => (3, (decimal)Math.Round(minimum, 1)),
            { LineSpacing: var m } when Math.Abs(m - 1) < 0.005 => (0, 1m),
            { LineSpacing: var m } when Math.Abs(m - 1.5) < 0.005 => (1, 1.5m),
            { LineSpacing: var m } when Math.Abs(m - 2) < 0.005 => (2, 2m),
            { LineSpacing: var m } => (5, (decimal)Math.Round(m, 2)),
        };
        IReadOnlyList<ParagraphStyle> styles = selected.Count > 0 ? selected : [style];
        Check(ContextualBox, styles, s => s.ContextualSpacing);
        Check(WidowBox, styles, s => s.WidowControl);
        Check(KeepNextBox, styles, s => s.KeepWithNext);
        Check(KeepLinesBox, styles, s => s.KeepLinesTogether);
        Check(PageBreakBox, styles, s => s.PageBreakBefore);
        Check(NoNumbersBox, styles, s => s.SuppressLineNumbers);
        Check(NoHyphensBox, styles, s => s.SuppressHyphenation);
        ChooseLineRule();
        _start = Values();

        foreach (var box in new[] { LeftBox, RightBox, SpecialByBox, BeforeBox, AfterBox, LineByBox })
        {
            box.ValueChanged += (_, _) => Refresh();
        }

        AlignmentBox.SelectionChanged += (_, _) => Refresh();
        SpecialBox.SelectionChanged += (_, _) =>
        {
            if (SpecialBox.SelectedIndex > 0 && SpecialByBox.Value is null or 0)
            {
                SpecialByBox.Value = 1.27m; // La de Word.
            }

            Refresh();
        };
        LineRuleBox.SelectionChanged += (_, _) => ChooseLineRule();
        OkButton.Click += (_, _) => Close(Build());
        CancelButton.Click += (_, _) => Close(null);
    }

    /// <summary>
    /// Marca la casilla si todos los párrafos tienen la opción, la deja vacía si ninguno y a medias si no coinciden;
    /// al tocarla deja de admitir el estado a medias.
    /// </summary>
    private static void Check(CheckBox box, IReadOnlyList<ParagraphStyle> styles, Func<ParagraphStyle, bool> option)
    {
        var values = styles.Select(option).Distinct().ToList();
        box.IsThreeState = values.Count > 1;
        box.IsChecked = values.Count == 1 ? values[0] : null;
        box.IsCheckedChanged += (_, _) => box.IsThreeState &= box.IsChecked is null;
    }

    /// <summary>Pone a cada opción de una lista el dibujo de lo que hace.</summary>
    private static void Show(ComboBox box, Func<int, Control> sketch)
    {
        foreach (var (item, i) in box.Items.OfType<ComboBoxItem>().Select((item, i) => (item, i)).ToList())
        {
            item.Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 10,
                Children = { new Viewbox { Height = 26, Child = sketch(i) }, new TextBlock { Text = (string)item.Content!, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } },
            };
        }
    }

    private static decimal Cm(double points) => (decimal)Math.Round(points / PointsPerCm, 2);

    private static double Points(decimal? cm) => (double)(cm ?? 0) * PointsPerCm;

    private object?[] Values() =>
    [
        AlignmentBox.SelectedIndex, LeftBox.Value, RightBox.Value, SpecialBox.SelectedIndex, SpecialByBox.Value,
        BeforeBox.Value, AfterBox.Value, LineRuleBox.SelectedIndex, LineByBox.Value, ContextualBox.IsChecked,
        WidowBox.IsChecked, KeepNextBox.IsChecked, KeepLinesBox.IsChecked, PageBreakBox.IsChecked, NoNumbersBox.IsChecked,
        NoHyphensBox.IsChecked,
    ];

    private bool Changed(params int[] indexes)
    {
        var now = Values();
        return indexes.Any(i => !Equals(now[i], _start[i]));
    }

    /// <summary>
    /// Al elegir un interlineado, la casilla "En" muestra lo que corresponde: puntos para Mínimo y Exacto, veces
    /// para Múltiple; los fijos (Sencillo, 1,5 líneas, Doble) no la usan.
    /// </summary>
    private void ChooseLineRule()
    {
        var rule = LineRuleBox.SelectedIndex;
        LineByBox.IsEnabled = rule >= 3;
        LineByBox.FormatString = rule is 3 or 4 ? "0.# pto" : "0.##";
        LineByBox.Increment = rule is 3 or 4 ? 1 : 0.5m;
        if (rule is 3 or 4 && LineByBox.Value is < 1)
        {
            LineByBox.Value = 12;
        }
        else if (rule < 3)
        {
            LineByBox.Value = rule switch { 1 => 1.5m, 2 => 2m, _ => 1m };
        }
        else if (rule == 5 && LineByBox.Value is > 10)
        {
            LineByBox.Value = 3;
        }

        Refresh();
    }

    private (double? Multiple, double? Exact, double? Minimum) Line()
    {
        var by = (double)(LineByBox.Value ?? 1);
        return LineRuleBox.SelectedIndex switch
        {
            3 => (null, null, by),
            4 => (null, by, null),
            _ => (by, null, null),
        };
    }

    private double FirstLine() => SpecialBox.SelectedIndex switch
    {
        1 => Points(SpecialByBox.Value),
        2 => -Points(SpecialByBox.Value),
        _ => 0,
    };

    private void Refresh()
    {
        SpecialByBox.IsEnabled = SpecialBox.SelectedIndex > 0;
        var (multiple, exact, minimum) = Line();
        Preview.Show(new ParagraphPreview.Shape(
            (ParagraphAlignment)Math.Max(AlignmentBox.SelectedIndex, 0),
            Points(LeftBox.Value) - Math.Min(FirstLine(), 0),
            Points(RightBox.Value),
            FirstLine(),
            (double)(BeforeBox.Value ?? 0),
            (double)(AfterBox.Value ?? 0),
            exact ?? (minimum is { } least ? Math.Max(least, 12) : 12 * (multiple ?? 1))));
    }

    /// <summary>Lo que se cambió, como cambio de cada párrafo; lo que no se tocó queda como estaba en cada uno.</summary>
    private Result Build()
    {
        ParagraphAlignment? alignment = Changed(0) ? (ParagraphAlignment)AlignmentBox.SelectedIndex : null;
        var left = Changed(1) ? Points(LeftBox.Value) : (double?)null;
        var right = Changed(2) ? Points(RightBox.Value) : (double?)null;
        var first = Changed(3, 4) ? FirstLine() : (double?)null;
        var before = Changed(5) ? (double?)(BeforeBox.Value ?? 0) : null;
        var after = Changed(6) ? (double?)(AfterBox.Value ?? 0) : null;
        var line = Changed(7, 8) ? Line() : ((double?, double?, double?)?)null;
        bool? Toggle(int index, CheckBox box) => Changed(index) && box.IsChecked is { } on ? on : null;
        var contextual = Toggle(9, ContextualBox);
        var widow = Toggle(10, WidowBox);
        var keepNext = Toggle(11, KeepNextBox);
        var keepLines = Toggle(12, KeepLinesBox);
        var pageBreak = Toggle(13, PageBreakBox);
        var noNumbers = Toggle(14, NoNumbersBox);
        var noHyphens = Toggle(15, NoHyphensBox);
        return new Result(alignment, (style, format) =>
        {
            format = left is null && first is null ? format : format.WithIndents(style, left, first);
            format = format with
            {
                RightIndent = right ?? format.RightIndent,
                SpaceBefore = before ?? format.SpaceBefore,
                SpaceAfter = after ?? format.SpaceAfter,
                ContextualSpacing = contextual ?? format.ContextualSpacing,
                WidowControl = widow ?? format.WidowControl,
                KeepWithNext = keepNext ?? format.KeepWithNext,
                KeepLinesTogether = keepLines ?? format.KeepLinesTogether,
                PageBreakBefore = pageBreak ?? format.PageBreakBefore,
                SuppressLineNumbers = noNumbers ?? format.SuppressLineNumbers,
                SuppressHyphenation = noHyphens ?? format.SuppressHyphenation,
            };
            return line is var (multiple, exact, minimum)
                ? format with { LineSpacing = multiple, ExactLineHeight = exact, MinimumLineHeight = minimum }
                : format;
        });
    }
}

/// <summary>
/// Vista previa del cuadro Párrafo: el párrafo anterior y el siguiente en gris y el actual en azul, con sus
/// sangrías, espacios, interlineado y alineación a escala, como rayas en lugar de texto.
/// </summary>
public sealed class ParagraphPreview : Control
{
    /// <summary>Ancho de texto que representa la vista previa (una página carta con márgenes de 1 in), en puntos.</summary>
    private const double TextWidth = 468;

    private static readonly IBrush Gray = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
    private static readonly IBrush Dark = new SolidColorBrush(Color.FromRgb(0x1E, 0x40, 0xAF));
    private static readonly double[] Lengths = [1, 0.96, 1, 0.92, 0.55];

    /// <summary>Lo que se dibuja: medidas en puntos.</summary>
    public sealed record Shape(ParagraphAlignment Alignment, double Left, double Right, double FirstLine, double Before, double After, double LineHeight);

    private Shape _shape = new(ParagraphAlignment.Left, 0, 0, 0, 0, 0, 12);

    public void Show(Shape shape)
    {
        _shape = shape;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        // A lo ancho, a escala; a lo alto, a otra escala, para que se note el espacio entre renglones.
        var scale = Bounds.Width / TextWidth;
        var vertical = scale * 1.7;
        const double bar = 3;
        var y = 0.0;

        void Lines(int count, double left, double right, double first, double height, ParagraphAlignment alignment, IBrush brush)
        {
            for (var i = 0; i < count && y < Bounds.Height; i++)
            {
                var x0 = (left + (i == 0 ? first : 0)) * scale;
                var available = Math.Max(Bounds.Width - x0 - (right * scale), 4);
                var last = i == count - 1;
                var width = alignment == ParagraphAlignment.Justify && !last ? available : available * Lengths[Math.Min(i, Lengths.Length - 1)] * (last ? 1 : 0.97);
                var x = alignment switch
                {
                    ParagraphAlignment.Center => x0 + ((available - width) / 2),
                    ParagraphAlignment.Right => x0 + available - width,
                    _ => x0,
                };
                var step = Math.Max(height * vertical, bar + 1);
                context.FillRectangle(brush, new Rect(x, y + step - bar, width, bar));
                y += step;
            }
        }

        Lines(2, 0, 0, 0, 12, ParagraphAlignment.Left, Gray);
        y += _shape.Before * vertical;
        Lines(5, _shape.Left, _shape.Right, _shape.FirstLine, _shape.LineHeight, _shape.Alignment, Dark);
        y += _shape.After * vertical;
        Lines(3, 0, 0, 0, 12, ParagraphAlignment.Left, Gray);
    }
}
