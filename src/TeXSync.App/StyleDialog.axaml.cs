using Avalonia.Controls;
using Avalonia.Media;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Cuadro Modificar estilo (y Crear estilo): nombre, letra y párrafo de un estilo, como el de Word. Devuelve el estilo con
/// los cambios, o <c>null</c> si se cancela.
/// </summary>
public sealed partial class StyleDialog : Window
{
    private const double PointsPerCentimeter = 72 / 2.54;

    private static readonly (string Name, double Multiple)[] Lines = [("Sencillo", 1), ("1,15", 1.15), ("1,5 líneas", 1.5), ("Doble", 2)];

    private readonly ParagraphStyle _style;
    private readonly (string Name, string? Rgb)[] _colors;

    public StyleDialog()
        : this([], ParagraphStyle.Default, null, creating: false)
    {
    }

    /// <param name="basedOn">Nombre del estilo del que hereda, para mostrarlo.</param>
    /// <param name="creating">Se crea un estilo nuevo: el nombre se pide vacío.</param>
    internal StyleDialog(IReadOnlyList<string> fonts, ParagraphStyle style, string? basedOn, bool creating)
    {
        InitializeComponent();
        _style = style;
        Title = creating ? "Crear un estilo" : "Modificar estilo";
        NameBox.Text = creating ? string.Empty : style.Name ?? style.Id;
        BasedOnText.Text = basedOn is null ? string.Empty : "Basado en: " + basedOn;
        FontName.ItemsSource = fonts;
        FontName.Text = style.FontFamily ?? "Times New Roman";
        FontSizeBox.Value = (decimal)style.FontSize;
        BoldBox.IsChecked = style.Bold;
        ItalicBox.IsChecked = style.Italic;

        _colors = [("Automático", null), .. MainWindow.StandardFontColors.Select(c => (c.Name, (string?)c.Rgb))];
        var colors = _colors.Select(c => c.Name).ToList();
        if (style.Color is { } color && !_colors.Any(c => c.Rgb == color))
        {
            colors.Add("#" + color);
        }

        ColorBox.ItemsSource = colors;
        ColorBox.SelectedIndex = style.Color is null ? 0 : Array.FindIndex(_colors, c => c.Rgb == style.Color) is >= 0 and var known ? known : colors.Count - 1;

        AlignmentBox.SelectedIndex = (int)style.Alignment switch { var a and >= 0 and <= 3 => a, _ => 0 };
        var lines = Lines.Select(l => l.Name).ToList();
        var line = Array.FindIndex(Lines, l => style.ExactLineHeight is null && Math.Abs(l.Multiple - style.LineSpacing) < 0.001);
        if (line < 0)
        {
            // Lo que el estilo tiene y no es de la lista se queda como opción, tal cual.
            lines.Add(style.ExactLineHeight is { } exact ? $"Exacto {exact:0.#} pt" : $"Múltiple {style.LineSpacing:0.##}");
            line = lines.Count - 1;
        }

        LineBox.ItemsSource = lines;
        LineBox.SelectedIndex = line;
        BeforeBox.Value = (decimal)style.SpaceBefore;
        AfterBox.Value = (decimal)style.SpaceAfter;
        LeftBox.Value = Centimeters(style.LeftIndent);
        RightBox.Value = Centimeters(style.RightIndent);
        FirstBox.Value = Centimeters(style.FirstLineIndent);

        foreach (var box in new[] { FontSizeBox, LeftBox, RightBox, FirstBox })
        {
            box.ValueChanged += (_, _) => ShowSample();
        }

        foreach (var box in new[] { ColorBox, AlignmentBox })
        {
            box.SelectionChanged += (_, _) => ShowSample();
        }

        FontName.TextChanged += (_, _) => ShowSample();
        BoldBox.IsCheckedChanged += (_, _) => ShowSample();
        ItalicBox.IsCheckedChanged += (_, _) => ShowSample();
        ShowSample();
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => NameBox.Focus();
    }

    /// <summary>Una frase con el estilo, a su tamaño.</summary>
    private void ShowSample()
    {
        const double pixelsPerPoint = 96 / 72.0;
        Sample.FontFamily = string.IsNullOrWhiteSpace(FontName.Text) ? FontFamily.Default : OfficeFonts.Family(FontName.Text.Trim());
        Sample.FontSize = Math.Clamp((double)(FontSizeBox.Value ?? 11), 1, 60) * pixelsPerPoint;
        Sample.FontWeight = BoldBox.IsChecked == true ? FontWeight.Bold : FontWeight.Normal;
        Sample.FontStyle = ItalicBox.IsChecked == true ? FontStyle.Italic : FontStyle.Normal;
        Sample.TextAlignment = AlignmentBox.SelectedIndex switch { 1 => TextAlignment.Center, 2 => TextAlignment.Right, 3 => TextAlignment.Justify, _ => TextAlignment.Left };
        var color = ColorBox.SelectedIndex is >= 0 and var c && c < _colors.Length ? _colors[c].Rgb : _style.Color;
        Sample.Foreground = color is null ? Brushes.Black : new SolidColorBrush(Color.Parse("#" + color));
    }

    private static decimal Centimeters(double points) => Math.Round((decimal)(points / PointsPerCentimeter), 2);

    private static double Points(decimal? centimeters) => (double)(centimeters ?? 0) * PointsPerCentimeter;

    private void Accept()
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            NameBox.Focus();
            return;
        }

        var style = _style with
        {
            Name = NameBox.Text.Trim(),
            FontFamily = string.IsNullOrWhiteSpace(FontName.Text) ? _style.FontFamily : FontName.Text.Trim(),
            FontSize = (double)(FontSizeBox.Value ?? (decimal)_style.FontSize),
            Bold = BoldBox.IsChecked == true,
            Italic = ItalicBox.IsChecked == true,
            Color = ColorBox.SelectedIndex is >= 0 and var c && c < _colors.Length ? _colors[c].Rgb : _style.Color,
            Alignment = (ParagraphAlignment)Math.Max(AlignmentBox.SelectedIndex, 0),
            SpaceBefore = (double)(BeforeBox.Value ?? 0),
            SpaceAfter = (double)(AfterBox.Value ?? 0),
            SpaceBeforeShare = null,
            SpaceAfterShare = null,
            LeftIndent = Points(LeftBox.Value),
            RightIndent = Points(RightBox.Value),
            FirstLineIndent = Points(FirstBox.Value),
        };
        if (LineBox.SelectedIndex is >= 0 and var line && line < Lines.Length)
        {
            style = style with { LineSpacing = Lines[line].Multiple, ExactLineHeight = null };
        }

        // Las medidas que no se tocaron conservan su valor exacto, sin el redondeo de los cuadros.
        style = style with
        {
            LeftIndent = Centimeters(_style.LeftIndent) == LeftBox.Value ? _style.LeftIndent : style.LeftIndent,
            RightIndent = Centimeters(_style.RightIndent) == RightBox.Value ? _style.RightIndent : style.RightIndent,
            FirstLineIndent = Centimeters(_style.FirstLineIndent) == FirstBox.Value ? _style.FirstLineIndent : style.FirstLineIndent,
            SpaceBeforeShare = Math.Abs(_style.SpaceBefore - style.SpaceBefore) < 0.001 ? _style.SpaceBeforeShare : null,
            SpaceAfterShare = Math.Abs(_style.SpaceAfter - style.SpaceAfter) < 0.001 ? _style.SpaceAfterShare : null,
        };
        Close(style);
    }
}
