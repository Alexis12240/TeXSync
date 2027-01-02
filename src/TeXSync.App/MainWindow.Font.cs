using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.App;

/// <summary>
/// Grupo Fuente de la cinta, más allá de letra y tamaño: tachado, subíndice, superíndice, versalitas, borrar formato, color de resaltado y
/// color de fuente (cada uno con su paleta, y el botón aplica el último elegido, como en Word), y la brocha de
/// Copiar formato del grupo Portapapeles.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>Colores estándar de fuente de Word.</summary>
    private static readonly (string Name, string Rgb)[] FontColors =
    [
        ("Rojo oscuro", "C00000"), ("Rojo", "FF0000"), ("Naranja", "FFC000"), ("Amarillo", "FFFF00"), ("Verde claro", "92D050"),
        ("Verde", "00B050"), ("Azul claro", "00B0F0"), ("Azul", "0070C0"), ("Azul oscuro", "002060"), ("Púrpura", "7030A0"),
        ("Negro", "000000"), ("Gris oscuro", "404040"), ("Gris", "7F7F7F"), ("Gris claro", "BFBFBF"), ("Blanco", "FFFFFF"),
    ];

    /// <summary>Colores de resaltado de Word: los que se guardan como resaltado y no como sombreado.</summary>
    private static readonly (string Name, string Rgb)[] HighlightColors =
    [
        ("Amarillo", "FFFF00"), ("Verde brillante", "00FF00"), ("Turquesa", "00FFFF"), ("Rosa", "FF00FF"), ("Azul", "0000FF"),
        ("Rojo", "FF0000"), ("Azul oscuro", "000080"), ("Verde azulado", "008080"), ("Verde", "008000"), ("Violeta", "800080"),
        ("Rojo oscuro", "800000"), ("Amarillo oscuro", "808000"), ("Gris 50 %", "808080"), ("Gris 25 %", "C0C0C0"), ("Negro", "000000"),
    ];

    /// <summary>Colores estándar de fuente, para el cuadro Fuente.</summary>
    internal static IReadOnlyList<(string Name, string Rgb)> StandardFontColors => FontColors;

    /// <summary>Opciones del botón Aa.</summary>
    private static readonly (string Name, string Use, TextCase Kind)[] Cases =
    [
        ("El péndulo invertido.", "Como en una oración", TextCase.Sentence), ("el péndulo invertido", "Todo en minúsculas", TextCase.Lower),
        ("EL PÉNDULO INVERTIDO", "Todo en mayúsculas", TextCase.Upper), ("El Péndulo Invertido", "Cada palabra con mayúscula", TextCase.Words),
        ("eL pÉNDULO iNVERTIDO", "Al revés de como está", TextCase.Toggle),
    ];

    /// <summary>Último color elegido en cada paleta: el que aplica el botón principal.</summary>
    private string? _fontColor = "C00000";

    private string? _highlight = "FFFF00";

    /// <summary>
    /// Tipo y tamaño de letra: se eligen en la lista o se escriben, y se aplican al cerrar la lista o con Intro. Esc, o irse
    /// a otro sitio, vuelve a mostrar los del cursor. Junto al tamaño, los botones de un paso más y uno menos.
    /// </summary>
    private void BuildFontBoxes()
    {
        FontBox.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Concat(OfficeFonts.Families).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        FontBox.ItemTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock { Text = name, FontSize = 14, FontFamily = name is null || IsSymbolFont(name) ? FontFamily.Default : OfficeFonts.Family(name) });
        SizeBox.ItemsSource = Editing.FontSizes.Select(Points).ToList();
        foreach (var (box, apply) in new (ComboBox, Action<bool>)[] { (FontBox, ApplyFont), (SizeBox, ApplySize) })
        {
            box.DropDownClosed += (_, _) =>
            {
                apply(false);
                FocusText();
                SyncRibbon();
            };
            box.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Escape && !box.IsDropDownOpen)
                {
                    if (e.Key == Key.Enter)
                    {
                        apply(true);
                    }

                    FocusText();
                    SyncRibbon();
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);
            box.LostFocus += (_, _) =>
            {
                if (!box.IsDropDownOpen && !box.IsKeyboardFocusWithin)
                {
                    SyncRibbon();
                }
            };
        }

        GrowFontButton.Click += (_, _) => Act(() => Pages.StepFontSize(larger: true));
        ShrinkFontButton.Click += (_, _) => Act(() => Pages.StepFontSize(larger: false));

        // Las teclas de Word: < y > en un teclado español, y coma y punto en uno inglés.
        foreach (var (key, modifiers, larger) in new[]
        {
            (Key.Oem102, KeyModifiers.Control | KeyModifiers.Shift, true), (Key.OemPeriod, KeyModifiers.Control | KeyModifiers.Shift, true),
            (Key.Oem102, KeyModifiers.Control, false), (Key.OemComma, KeyModifiers.Control | KeyModifiers.Shift, false),
        })
        {
            KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(key, modifiers), Command = new Command(() => Act(() => Pages.StepFontSize(larger))) });
        }
    }

    private void FillFontColors(Gallery menu) => menu.Colors(10, PaletteColors, "Automático", Pages.CurrentFormat?.Color, color =>
    {
        _fontColor = color;
        FontColorBar.Fill = Swatch(color ?? "000000");
        Pages.SetColor(color);
    }, color => Sketches.ColoredText(color, null));

    private void FillHighlightColors(Gallery menu) => menu.Colors(5, HighlightColors, "Sin resaltado", Pages.CurrentFormat?.Highlight, color =>
    {
        _highlight = color;
        HighlightBar.Fill = color is null ? Brushes.Transparent : Swatch(color);
        Pages.SetHighlight(color);
    }, color => Sketches.ColoredText(null, color));

    /// <summary>Las letras de dibujos: su nombre escrito con ellas no se leería.</summary>
    private static bool IsSymbolFont(string name) => name.Contains("dings", StringComparison.OrdinalIgnoreCase) || name is "Symbol" or "Marlett" or "MT Extra" or "MS Outlook" || name.Contains("Icons", StringComparison.Ordinal) || name.Contains("MDL2", StringComparison.Ordinal);

    /// <summary>Muestra en la caja lo del cursor, esté o no en su lista, si no se está escribiendo en ella.</summary>
    private static void ShowInBox(ComboBox box, string text)
    {
        if (box.IsDropDownOpen || box.IsKeyboardFocusWithin)
        {
            return;
        }

        box.SelectedItem = ((List<string>)box.ItemsSource!).Contains(text) ? text : null;
        box.Text = text;
    }

    /// <param name="typed">Con Intro se aplica siempre: la selección puede tener otras además de la del cursor.</param>
    private void ApplyFont(bool typed)
    {
        // Lo escrito vale si es una de las que hay; si no, se queda la que estaba.
        if (((List<string>)FontBox.ItemsSource!).Find(f => string.Equals(f, FontBox.Text?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } font
            && (typed || font != (Pages.CurrentFormat?.Font ?? Pages.CurrentParagraphStyle?.FontFamily)))
        {
            Pages.SetFont(font);
        }
    }

    private void ApplySize(bool typed)
    {
        if (double.TryParse(SizeBox.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var points) && points is >= 1 and <= 1638)
        {
            points = Math.Round(points * 2) / 2; // Word guarda medios puntos.
            if (typed || points != (Pages.CurrentFormat?.Size ?? Pages.CurrentParagraphStyle?.FontSize))
            {
                Pages.SetSize(points);
            }
        }
    }

    private void BuildFontControls()
    {
        StrikeButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Strike));
        SubscriptButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Subscript));
        SuperscriptButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.Superscript));
        SmallCapsButton.Click += (_, _) => Act(() => Pages.ToggleFormat(FormatToggle.SmallCaps));
        ClearFormattingButton.Click += (_, _) => Act(Pages.ClearFormatting);

        ClearFormattingMenuButton.Flyout = Gallery(menu => menu.Rows(
        [
            new("Borrar todo", Sketches.ClearFormat(paragraph: true), Pages.ClearFormatting) { Detail = "La letra, los colores, la alineación y las sangrías" },
            new("Borrar solo el de la letra", Sketches.ClearFormat(paragraph: false), Pages.ClearCharacterFormat) { Detail = "Los párrafos se quedan donde están", Keys = new KeyGesture(Key.Space, KeyModifiers.Control) },
            new("Quitar el resaltado", Sketches.ColoredText(null, "FFE14D"), () => Pages.SetHighlight(null)) { Detail = "Lo demás no cambia" },
        ]));
        ChangeCaseButton.Flyout = Gallery(menu =>
        {
            menu.Title("Mayúsculas y minúsculas");
            menu.Rows(Cases.Select(c => new Choice(c.Name, null, () => Pages.ChangeCase(c.Kind)) { Detail = c.Use }));
        });

        // Tipos de subrayado: el elegido se aplica y queda marcado; «Más subrayados» abre el cuadro Fuente.
        UnderlineMenuButton.Flyout = Gallery(menu =>
        {
            var current = Pages.CurrentFormat is { Underline: true } format ? format.UnderlineKind : (UnderlineKind?)null;
            menu.Rows(FontDialog.Underlines.Skip(1).Select(u => new Choice(u.Name, Sketches.Underline(u.Kind!.Value), () => Pages.ChangeFormat(f => f with { Underline = true, UnderlineKind = u.Kind!.Value })) { Chosen = u.Kind == current }));
            menu.Rule();
            menu.Command("\uf1e4", "Más subrayados...", OpenFontDialog);
        });
        FontLauncher.Click += (_, _) => OpenFontDialog();
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D, KeyModifiers.Control), Command = new Command(OpenFontDialog) });

        FontColorButton.Click += (_, _) => Act(() => Pages.SetColor(_fontColor));
        FontColorMenuButton.Flyout = Gallery(FillFontColors);

        HighlightButton.Click += (_, _) => Act(() => Pages.SetHighlight(_highlight));
        HighlightMenuButton.Flyout = Gallery(FillHighlightColors);

        // Un clic carga la brocha para una vez; el doble clic, para varias (el primer clic ya la cargó y el segundo la descargó).
        FormatPainterButton.Click += (_, _) => Act(() => Pages.PickFormat());
        FormatPainterButton.DoubleTapped += (_, _) => Act(() => Pages.PickFormat(sticky: true));
    }

    /// <summary>Cuadro Fuente sobre la selección o el texto que se escriba.</summary>
    private async void OpenFontDialog()
    {
        if (Pages.CurrentParagraphStyle is not { } style || Pages.CurrentFormat is not { } format)
        {
            return;
        }

        var change = await new FontDialog((List<string>)FontBox.ItemsSource!, style, format, IsLatex ? LetterControls.None : Pages.HasSlides ? LetterControls.Spacing : LetterControls.All, Pages.SelectionIsHidden).ShowDialog<Func<RunFormat, RunFormat>?>(this);
        if (change is not null)
        {
            Act(() => Pages.ChangeFormat(change));
        }
    }

    /// <summary>Pone al día los botones del grupo Fuente con el formato del cursor.</summary>
    private void SyncFontControls(RunFormat format)
    {
        StrikeButton.IsChecked = format.Strike || format.DoubleStrike;
        SubscriptButton.IsChecked = format.Script == ScriptPosition.Subscript;
        SuperscriptButton.IsChecked = format.Script == ScriptPosition.Superscript;
        SmallCapsButton.IsChecked = format.SmallCaps;
        FormatPainterButton.IsChecked = Pages.Painting;
    }

    private static SolidColorBrush Swatch(string rgb) => new SolidColorBrush(Color.Parse("#" + rgb));
}
