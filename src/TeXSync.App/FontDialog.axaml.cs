using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>Lo que el cuadro Fuente ofrece del espacio y la posición de las letras, según lo que guarda el documento.</summary>
internal enum LetterControls
{
    /// <summary>LaTeX: nada de ello pasa a un <c>.tex</c>.</summary>
    None,

    /// <summary>PowerPoint: solo el espacio entre letras.</summary>
    Spacing,

    All,
}

/// <summary>
/// Cuadro Fuente, como el de Word (Ctrl+D): tipo, estilo, tamaño, color, tipo de subrayado y efectos, con vista previa.
/// Devuelve solo lo que se cambió, así una selección con formatos distintos conserva el resto.
/// </summary>
public sealed partial class FontDialog : Window
{
    /// <summary>Tipos de subrayado en el orden de la lista; <c>null</c> es «(ninguno)».</summary>
    internal static readonly (string Name, UnderlineKind? Kind)[] Underlines =
    [
        ("(ninguno)", null), ("Sencillo", UnderlineKind.Line), ("Solo palabras", UnderlineKind.Words), ("Doble", UnderlineKind.DoubleLine),
        ("Grueso", UnderlineKind.Thick), ("Punteado", UnderlineKind.Dotted), ("Discontinuo", UnderlineKind.Dashed), ("Ondulado", UnderlineKind.Wave),
    ];

    private static readonly string[] StyleNames = ["Normal", "Cursiva", "Negrita", "Negrita cursiva"];

    private readonly (string Name, string? Rgb)[] _colors;
    private readonly Func<Func<RunFormat, RunFormat>> _result;

    /// <summary>El cambio que se haría al aceptar ahora.</summary>
    internal Func<RunFormat, RunFormat> Change => _result();

    public FontDialog()
        : this([], ParagraphStyle.Default, default)
    {
    }

    /// <param name="fonts">Tipos de letra del sistema.</param>
    /// <param name="style">Estilo del párrafo del cursor, para lo que el texto no tiene propio.</param>
    /// <param name="format">Formato directo del texto en el cursor.</param>
    /// <param name="letters">Lo que el documento sabe guardar del espacio y la posición de las letras.</param>
    /// <param name="hidden">Si está oculto lo seleccionado; <c>null</c>, solo una parte.</param>
    internal FontDialog(IReadOnlyList<string> fonts, ParagraphStyle style, RunFormat format, LetterControls letters = LetterControls.All, bool? hidden = false)
    {
        InitializeComponent();
        _colors = [("Automático", null), .. MainWindow.StandardFontColors.Select(c => (c.Name, (string?)c.Rgb))];
        var font = format.Font ?? style.FontFamily ?? "Times New Roman";
        var bold = format.Bold || style.Bold;
        var italic = format.Italic || style.Italic;
        var size = format.Size ?? style.FontSize;
        var color = format.Color;
        var underline = format.Underline ? format.UnderlineKind : (UnderlineKind?)null;

        FontName.ItemsSource = fonts;
        FontName.Text = font;
        StyleBox.ItemsSource = StyleNames;
        StyleBox.SelectedIndex = (bold ? 2 : 0) + (italic ? 1 : 0);
        SizeBox.Value = (decimal)size;
        var colors = _colors.Select(c => c.Name).ToList();
        if (color is not null && !_colors.Any(c => c.Rgb == color))
        {
            colors.Add("#" + color);
        }

        // Cada opción se enseña como queda; los nombres siguen siendo lo que se elige.
        StyleBox.ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock
        {
            Text = name,
            FontWeight = Array.IndexOf(StyleNames, name) >= 2 ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = Array.IndexOf(StyleNames, name) % 2 == 1 ? Avalonia.Media.FontStyle.Italic : Avalonia.Media.FontStyle.Normal,
        });
        FontColor.ItemTemplate = new FuncDataTemplate<string>((name, _) => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            Children = { Sketches.Swatch(name is null || name.StartsWith('#') ? color : Array.Find(_colors, c => c.Name == name).Rgb), new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } },
        });
        Underline.ItemTemplate = new FuncDataTemplate<string>((name, _) => Array.Find(Underlines, u => u.Name == name).Kind is not { } kind ? new TextBlock { Text = "Sin subrayado" }
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { Sketches.Underline(kind), new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } });
        foreach (var (box, name, sample) in new (Avalonia.Controls.Primitives.ToggleButton, string, RunFormat)[]
        {
            (Strike, "Tachado", new(Strike: true)), (DoubleStrike, "Doble tachado", new(DoubleStrike: true)), (Superscript, "Superíndice", new(Script: ScriptPosition.Superscript)),
            (Subscript, "Subíndice", new(Script: ScriptPosition.Subscript)), (SmallCaps, "Versalitas", new(SmallCaps: true)), (AllCaps, "Mayúsculas", new(AllCaps: true)),
        })
        {
            box.Content = new StackPanel { Spacing = 5, Children = { Sketches.Letters([new TextRun("Ab", sample.Script == ScriptPosition.Normal ? sample : default), .. sample.Script == ScriptPosition.Normal ? Array.Empty<TextRun>() : [new TextRun("2", sample)]], 76, 40, 20), new TextBlock { Classes = { "tileName" }, Text = name } } };
            AutomationProperties.SetName(box, name);
        }

        FontColor.ItemsSource = colors;
        FontColor.SelectedIndex = color is null ? 0 : Array.FindIndex(_colors, c => c.Rgb == color) is >= 0 and var known ? known : colors.Count - 1;
        Underline.ItemsSource = Underlines.Select(u => u.Name).ToList();
        Underline.SelectedIndex = Array.FindIndex(Underlines, u => u.Kind == underline);
        Strike.IsChecked = format.Strike;
        DoubleStrike.IsChecked = format.DoubleStrike;
        Superscript.IsChecked = format.Script == ScriptPosition.Superscript;
        Subscript.IsChecked = format.Script == ScriptPosition.Subscript;
        SmallCaps.IsChecked = format.SmallCaps;
        AllCaps.IsChecked = format.AllCaps;

        // Los que se excluyen entre sí, como en Word.
        Strike.IsCheckedChanged += (_, _) => DoubleStrike.IsChecked = Strike.IsChecked != true && DoubleStrike.IsChecked == true;
        DoubleStrike.IsCheckedChanged += (_, _) => Strike.IsChecked = DoubleStrike.IsChecked != true && Strike.IsChecked == true;
        Superscript.IsCheckedChanged += (_, _) => Subscript.IsChecked = Superscript.IsChecked != true && Subscript.IsChecked == true;
        Subscript.IsCheckedChanged += (_, _) => Superscript.IsChecked = Subscript.IsChecked != true && Superscript.IsChecked == true;
        SmallCaps.IsCheckedChanged += (_, _) => AllCaps.IsChecked = SmallCaps.IsChecked != true && AllCaps.IsChecked == true;
        AllCaps.IsCheckedChanged += (_, _) => SmallCaps.IsChecked = AllCaps.IsChecked != true && SmallCaps.IsChecked == true;

        // Sin nada propio se enseña lo que le da su estilo.
        var spacing = (decimal)Math.Round(format.LetterSpacing ?? style.Text?.LetterSpacing ?? 0, 2);
        var scale = (decimal)Math.Round((format.LetterScale ?? style.Text?.LetterScale ?? 1) * 100);
        var raised = (decimal)Math.Round(format.Raise ?? style.Text?.Raise ?? 0, 1);
        (SpacingBox.FormatString, ScaleBox.FormatString, RaiseBox.FormatString) = ("0.## pt", "0 '%'", "0.# pt");
        (SpacingBox.Value, ScaleBox.Value, RaiseBox.Value) = (spacing, scale, raised);
        HiddenBox.IsChecked = hidden;
        Letters.IsVisible = letters != LetterControls.None;
        ScaleBox.IsVisible = ScaleNote.IsVisible = RaiseBox.IsVisible = RaiseNote.IsVisible = HiddenBox.IsVisible = letters == LetterControls.All;
        foreach (var box in new[] { SpacingBox, ScaleBox, RaiseBox })
        {
            box.ValueChanged += (_, _) => Redraw();
        }

        foreach (var box in new[] { Strike, DoubleStrike, Superscript, Subscript, SmallCaps, AllCaps })
        {
            box.IsCheckedChanged += (_, _) => Redraw();
        }

        FontName.TextChanged += (_, _) => Redraw();
        StyleBox.SelectionChanged += (_, _) => Redraw();
        SizeBox.ValueChanged += (_, _) => Redraw();
        FontColor.SelectionChanged += (_, _) => Redraw();
        Underline.SelectionChanged += (_, _) => Redraw();
        OkButton.Click += (_, _) => Close(Result());
        _result = Result;
        CancelButton.Click += (_, _) => Close(null);
        Redraw();

        // Solo lo que cambió respecto a lo que se mostraba al abrir.
        Func<RunFormat, RunFormat> Result()
        {
            var (newFont, newStyle, newSize, newColor, newUnderline) = (Chosen(FontName.Text), StyleBox.SelectedIndex, (double?)SizeBox.Value, ChosenColor(), Underlines[Math.Max(Underline.SelectedIndex, 0)].Kind);
            var (strike, doubleStrike, script, smallCaps, allCaps) = Effects();
            var (newSpacing, newScale, newRaised, newHidden) = (SpacingBox.Value ?? spacing, ScaleBox.Value ?? scale, RaiseBox.Value ?? raised, HiddenBox.IsChecked);
            var original = format;
            return f =>
            {
                if (newFont is not null && newFont != font)
                {
                    f = f with { Font = newFont };
                }

                if (newStyle != (bold ? 2 : 0) + (italic ? 1 : 0))
                {
                    f = f with { Bold = newStyle >= 2, Italic = newStyle % 2 == 1 };
                }

                if (newSize is { } points && Math.Abs(points - size) > 0.01)
                {
                    f = f with { Size = Math.Clamp(points, 1, 1638) };
                }

                if (newColor != color)
                {
                    f = f with { Color = newColor };
                }

                if (newUnderline != underline)
                {
                    f = f with { Underline = newUnderline is not null, UnderlineKind = newUnderline ?? UnderlineKind.Line };
                }

                if (strike != original.Strike || doubleStrike != original.DoubleStrike)
                {
                    f = f with { Strike = strike, DoubleStrike = doubleStrike };
                }

                if (script != original.Script)
                {
                    f = f with { Script = script };
                }

                if (smallCaps != original.SmallCaps || allCaps != original.AllCaps)
                {
                    f = f with { SmallCaps = smallCaps, AllCaps = allCaps };
                }

                if (newSpacing != spacing)
                {
                    f = f with { LetterSpacing = Own(newSpacing, style.Text?.LetterSpacing ?? 0) };
                }

                if (newScale != scale)
                {
                    f = f with { LetterScale = Own(newScale / 100, style.Text?.LetterScale ?? 1) };
                }

                if (newRaised != raised)
                {
                    f = f with { Raise = Own(newRaised, style.Text?.Raise ?? 0) };
                }

                if (newHidden is { } hides && newHidden != hidden)
                {
                    f = f with { Hidden = hides };
                }

                return f;
            };

            // Lo mismo que da el estilo no se apunta: así sigue al estilo si cambia.
            static double? Own(decimal value, double inherited) => Math.Abs((double)value - inherited) < 0.001 ? null : (double)value;
        }

        void Redraw()
        {
            var (strike, doubleStrike, script, smallCaps, allCaps) = Effects();
            var kind = Underlines[Math.Max(Underline.SelectedIndex, 0)].Kind;
            var sample = Chosen(FontName.Text) ?? font;
            Preview.Content = Sketches.Letters([new TextRun(sample, new RunFormat
            {
                Font = sample,
                Bold = StyleBox.SelectedIndex >= 2,
                Italic = StyleBox.SelectedIndex % 2 == 1,
                Size = Math.Clamp((double)(SizeBox.Value ?? 11), 1, 44),
                Color = ChosenColor(),
                Underline = kind is not null,
                UnderlineKind = kind ?? UnderlineKind.Line,
                Strike = strike,
                DoubleStrike = doubleStrike,
                Script = script,
                SmallCaps = smallCaps,
                AllCaps = allCaps,
                LetterSpacing = (double)(SpacingBox.Value ?? 0),
                LetterScale = (double)(ScaleBox.Value ?? 100) / 100,
                Raise = (double)(RaiseBox.Value ?? 0),
            })], 568, 84, null);
        }

        (bool Strike, bool DoubleStrike, ScriptPosition Script, bool SmallCaps, bool AllCaps) Effects() =>
            (Strike.IsChecked == true, DoubleStrike.IsChecked == true,
             Superscript.IsChecked == true ? ScriptPosition.Superscript : Subscript.IsChecked == true ? ScriptPosition.Subscript : ScriptPosition.Normal,
             SmallCaps.IsChecked == true, AllCaps.IsChecked == true);

        string? ChosenColor() => FontColor.SelectedIndex switch
        {
            < 0 => color,
            var i when i < _colors.Length => _colors[i].Rgb,
            _ => color,
        };
    }

    private static string? Chosen(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
