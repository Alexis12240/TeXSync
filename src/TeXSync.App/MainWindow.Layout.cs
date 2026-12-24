using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Menús de la pestaña Disposición (Márgenes, Orientación, Tamaño, Saltos) e Insertar › Páginas.</summary>
public sealed partial class MainWindow
{
    /// <summary>Márgenes predefinidos de Word, en pulgadas: superior, inferior, izquierdo y derecho.</summary>
    private static readonly (string Name, double Top, double Bottom, double Left, double Right)[] MarginPresets =
    [
        ("Normal", 1, 1, 1, 1),
        ("Estrecho", 0.5, 0.5, 0.5, 0.5),
        ("Moderado", 1, 1, 0.75, 0.75),
        ("Ancho", 1, 1, 2, 2),
        ("Clásico", 1, 1, 1.25, 1.25),
    ];

    private void BuildLayoutMenus()
    {
        PageBreakButton.Click += (_, _) => Act(Pages.PageBreak);
        PageSetupLauncher.Click += (_, _) => OpenPageSetup(0);
        BlankPageButton.Click += (_, _) => Act(() =>
        {
            Pages.PageBreak();
            Pages.PageBreak();
        });

        MarginsButton.Flyout = Menu(
            MarginPresets.Select(p => Item("", p.Name,
                $"Superior: {Cm(p.Top)}   Inferior: {Cm(p.Bottom)}\nIzquierda: {Cm(p.Left)}   Derecha: {Cm(p.Right)}",
                () => SetMargins(p.Top, p.Bottom, p.Left, p.Right)))
            .Append(Item(null, "Márgenes personalizados...", null, () => OpenPageSetup(0))));

        OrientationButton.Flyout = Menu(
            Item("", "Vertical", null, () => Pages.SetPage(p => p.WithOrientation(PageOrientation.Portrait))),
            Item("", "Horizontal", null, () => Pages.SetPage(p => p.WithOrientation(PageOrientation.Landscape))));

        PaperButton.Flyout = Menu(
            PageSetupDialog.PaperSizes.Select(s => Item("", s.Name, $"{Cm(s.Width / 25.4)} x {Cm(s.Height / 25.4)}",
                () => Pages.SetPage(p => p.WithPaper(Length.FromMillimeters(s.Width), Length.FromMillimeters(s.Height)))))
            .Append(Item(null, "Más tamaños de papel...", null, () => OpenPageSetup(1))));

        BreaksButton.Flyout = Menu(
            Heading("Saltos de página"),
            Item("", "Página", "Marca el punto en el que termina una página\ny comienza la siguiente.", Pages.PageBreak),
            Item("", "Columna", "Indica que el texto que sigue al salto de\ncolumna empezará en la columna siguiente.", ColumnBreak),
            Item("", "Ajuste del texto", "Separa el texto alrededor de los objetos\nen las páginas web.", null),
            Heading("Saltos de sección"),
            Item("", "Página siguiente", "Inserta un salto de sección y empieza la\nnueva sección en la página siguiente.", () => Pages.SectionBreak(SectionStart.NextPage)),
            Item("", "Continua", "Inserta un salto de sección y empieza la\nnueva sección en la misma página.", () => Pages.SectionBreak(SectionStart.Continuous)),
            Item("", "Página par", "Inserta un salto de sección y empieza la\nnueva sección en la siguiente página par.", () => Pages.SectionBreak(SectionStart.EvenPage)),
            Item("", "Página impar", "Inserta un salto de sección y empieza la\nnueva sección en la siguiente página impar.", () => Pages.SectionBreak(SectionStart.OddPage)));

        var hyphenation = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        hyphenation.Opening += (_, _) =>
        {
            hyphenation.Items.Clear();
            var current = Pages.Hyphenation ?? Hyphenation.Off;
            foreach (var (title, automatic) in new[] { ("Ninguno", false), ("Automático", true) })
            {
                var item = new MenuItem { Header = title, ToggleType = MenuItemToggleType.Radio, IsChecked = current.Automatic == automatic };
                item.Click += (_, _) => Act(() => Pages.SetHyphenation(current with { Automatic = automatic }));
                hyphenation.Items.Add(item);
            }
        };
        HyphenationButton.Flyout = hyphenation;

        ColumnsButton.Flyout = Menu(
            Item("", "Una", null, () => Pages.SetPage(p => p with { Columns = null })),
            Item("", "Dos", null, () => Pages.SetPage(p => p with { Columns = new TextColumns(2, TextColumns.DefaultSpacing) })),
            Item("", "Tres", null, () => Pages.SetPage(p => p with { Columns = new TextColumns(3, TextColumns.DefaultSpacing) })),
            Item("", "Izquierda", "Dos columnas, la de la izquierda más estrecha.", () => Pages.SetPage(p => p with { Columns = Uneven(p, narrowFirst: true) })),
            Item("", "Derecha", "Dos columnas, la de la derecha más estrecha.", () => Pages.SetPage(p => p with { Columns = Uneven(p, narrowFirst: false) })),
            Item(null, "Línea entre columnas", "Una línea vertical entre las columnas de la sección.", () => Pages.SetPage(p => p with { Columns = p.Columns is { } c ? c with { Separator = !c.Separator } : null })));

        LineNumbersButton.Flyout = Menu(
            Item(null, "Ninguno", null, () => Pages.SetPage(p => p with { LineNumbers = null })),
            Item(null, "Continuo", null, () => NumberLines(LineNumberRestart.Continuous)),
            Item(null, "Reiniciar cada página", null, () => NumberLines(LineNumberRestart.NewPage)),
            Item(null, "Reiniciar cada sección", null, () => NumberLines(LineNumberRestart.NewSection)),
            Item(null, "Suprimir para el párrafo actual", null, () =>
            {
                var suppressed = Pages.CurrentParagraphStyle?.SuppressLineNumbers == true;
                Pages.FormatParagraphs((_, format) => format with { SuppressLineNumbers = !suppressed });
            }));
    }

    /// <summary>Abre el cuadro Configurar página y aplica lo que se cambió en él.</summary>
    private async void OpenPageSetup(int tab)
    {
        if (Pages.CurrentPage is not { } page)
        {
            return;
        }

        var result = await new PageSetupDialog(page, tab).ShowDialog<PageSetupDialog.Result?>(this);
        if (result is not null)
        {
            Act(() => Pages.SetPage(result.Change, result.WholeDocument));
        }
    }

    private void SetMargins(double top, double bottom, double left, double right) => Pages.SetPage(page => page with
    {
        Margins = page.Margins with
        {
            Top = Length.FromInches(top),
            Bottom = Length.FromInches(bottom),
            Left = Length.FromInches(left),
            Right = Length.FromInches(right),
        },
    });

    /// <summary>Numera las líneas de la sección, conservando el intervalo y el primer número si ya tenía.</summary>
    private void NumberLines(LineNumberRestart restart) =>
        Pages.SetPage(p => p with { LineNumbers = (p.LineNumbers ?? new LineNumbering()) with { Restart = restart } });

    /// <summary>Salto de columna: con una sola columna, el texto sigue en la línea siguiente, como en Word.</summary>
    /// <summary>Dos columnas desiguales, como las de Word: la estrecha ocupa un tercio del ancho del texto.</summary>
    private static TextColumns Uneven(PageSetup page, bool narrowFirst)
    {
        var text = page.Width - page.Margins.Left - page.Margins.Right - page.Margins.Gutter - TextColumns.DefaultSpacing;
        var narrow = text * (1d / 3);
        var wide = text - narrow;
        return new TextColumns(2, TextColumns.DefaultSpacing)
        {
            Widths = narrowFirst ? [(narrow, TextColumns.DefaultSpacing), (wide, Length.Zero)] : [(wide, TextColumns.DefaultSpacing), (narrow, Length.Zero)],
        };
    }

    private void ColumnBreak() => Pages.TypeText("\v");

    private static string Cm(double inches) => (inches * 2.54).ToString("0.##", CultureInfo.CurrentCulture) + " cm";

    /// <summary>Menú desplegable de la cinta; cada orden devuelve el foco al documento.</summary>
    private MenuFlyout Menu(params IEnumerable<MenuItem> items)
    {
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var item in items)
        {
            if (item.Tag is Action action)
            {
                item.Click += (_, _) => Act(action);
            }

            menu.Items.Add(item);
        }

        return menu;
    }

    /// <summary>Opción de menú con icono grande, nombre en negrita y descripción, como en Word.</summary>
    /// <param name="action"><c>null</c> si TeXSync aún no lo admite: se muestra desactivada.</param>
    private static MenuItem Item(string? icon, string title, string? detail, Action? action)
    {
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = title, FontWeight = detail is null ? FontWeight.Normal : FontWeight.SemiBold } } };
        if (detail is not null)
        {
            text.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = 0.8 });
        }

        // El hueco de icono del menú mide 16 px: las opciones con descripción llevan uno grande junto al texto.
        TextBlock? Glyph(double size) => icon is null ? null : new TextBlock
        {
            Text = icon,
            FontFamily = (FontFamily)Application.Current!.FindResource("Icons")!,
            FontSize = size,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var large = detail is not null ? Glyph(36) : null;
        return new MenuItem
        {
            Header = large is null ? text : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { large, text } },
            Icon = detail is null ? Glyph(18) : null,
            IsEnabled = action is not null,
            Tag = action,
        };
    }

    /// <summary>Título de una sección del menú (por ejemplo, "Saltos de sección").</summary>
    private static MenuItem Heading(string text) => new()
    {
        Header = new TextBlock { Text = text, FontWeight = FontWeight.Bold },
        IsHitTestVisible = false,
        Focusable = false,
    };
}
