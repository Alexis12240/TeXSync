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
    /// <summary>Márgenes predefinidos de Word, en pulgadas: superior, inferior, izquierdo (o interior) y derecho (o exterior).</summary>
    private static readonly (string Name, double Top, double Bottom, double Left, double Right, bool Mirrored)[] MarginPresets =
    [
        ("Normal", 1, 1, 1, 1, false),
        ("Estrecho", 0.5, 0.5, 0.5, 0.5, false),
        ("Moderado", 1, 1, 0.75, 0.75, false),
        ("Ancho", 1, 1, 2, 2, false),
        ("Reflejado", 1, 1, 1.25, 1, true),
        ("Clásico", 1, 1, 1.25, 1.25, false),
    ];

    private void BuildLayoutMenus()
    {
        PageBreakButton.Click += (_, _) => Act(Pages.PageBreak);
        PageSetupLauncher.Click += (_, _) => OpenPageSetup(0);
        Pages.SetUpPage = () => OpenPageSetup(0);
        BlankPageButton.Click += (_, _) => Act(() =>
        {
            Pages.PageBreak();
            Pages.PageBreak();
        });

        MarginsButton.Flyout = Live(MarginItems);

        OrientationButton.Flyout = Menu(
            Item("", "Vertical", null, () => Pages.SetPage(p => p.WithOrientation(PageOrientation.Portrait))),
            Item("", "Horizontal", null, () => Pages.SetPage(p => p.WithOrientation(PageOrientation.Landscape))));

        PaperButton.Flyout = Live(PaperItems);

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

        var hyphenation = new LiveMenu
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Fill = items =>
            {
                var current = Pages.Hyphenation ?? Hyphenation.Off;
                foreach (var (title, automatic) in new[] { ("Ninguno", false), ("Automático", true) })
                {
                    var item = new MenuItem { Header = title, ToggleType = MenuItemToggleType.Radio, IsChecked = current.Automatic == automatic };
                    item.Click += (_, _) => Act(() => Pages.SetHyphenation(current with { Automatic = automatic }));
                    items.Add(item);
                }
            },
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

        var result = await new PageSetupDialog(page, Pages.Binding, tab).ShowDialog<PageSetupDialog.Result?>(this);
        if (result is not null)
        {
            Act(() => Pages.SetPage(result.Change, result.Scope, result.Binding));
            if (result.ChangesMargins && Pages.CurrentPage?.Margins is { } margins)
            {
                Settings.LastMargins = string.Join(' ', new[] { margins.Top, margins.Bottom, margins.Left, margins.Right }.Select(m => m.Inches.ToString("0.####", CultureInfo.InvariantCulture))) + (Pages.Binding.Mirrored ? " 1" : " 0");
            }
        }
    }

    /// <summary>Los márgenes predefinidos, con los de la sección marcados, y los últimos que se pusieron a mano.</summary>
    private IEnumerable<MenuItem> MarginItems()
    {
        var presets = MarginPresets.AsEnumerable();
        if (Settings.LastMargins.Split(' ').Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var inches) ? inches : double.NaN).ToArray() is [var top, var bottom, var left, var right, var mirrored]
            && double.IsFinite(top + bottom + left + right))
        {
            presets = presets.Prepend(("Última personalizada", top, bottom, left, right, mirrored == 1));
        }

        var (now, binding) = (Pages.CurrentPage?.Margins ?? default, Pages.Binding);
        foreach (var p in presets)
        {
            var (inner, outer) = p.Mirrored ? ("Interior", "Exterior") : ("Izquierda", "Derecha");
            var current = binding.Mirrored == p.Mirrored && Near(now.Top, p.Top) && Near(now.Bottom, p.Bottom) && Near(now.Left, p.Left) && Near(now.Right, p.Right);
            yield return Item("\ue9c8", p.Name, $"Superior: {Cm(p.Top)}   Inferior: {Cm(p.Bottom)}\n{inner}: {Cm(p.Left)}   {outer}: {Cm(p.Right)}",
                () => SetMargins(p.Top, p.Bottom, p.Left, p.Right, p.Mirrored), current);
        }

        yield return Item(null, "Márgenes personalizados...", null, () => OpenPageSetup(0));
    }

    private static bool Near(Length length, double inches) => Math.Abs(length.Inches - inches) < 0.01;

    /// <summary>Los tamaños de papel más usados y los demás en submenús, con el de la sección marcado.</summary>
    private IEnumerable<MenuItem> PaperItems()
    {
        var current = Pages.CurrentPage is { } page ? PaperSize.Of(page) : null;
        MenuItem Of(PaperSize paper, bool large) => Item(large ? "\ue873" : null, paper.Name, $"{Cm(paper.Width / 25.4)} x {Cm(paper.Height / 25.4)}",
            () => Pages.SetPage(p => p.WithPaper(Length.FromMillimeters(paper.Width), Length.FromMillimeters(paper.Height))), paper == current);
        foreach (var paper in PaperSize.Offered.Where(p => p.Group == PaperGroup.Common || (p == current && Pages.CurrentPage is not null)))
        {
            yield return Of(paper, large: true);
        }

        foreach (var (group, title) in new[] { (PaperGroup.SeriesA, "Serie A"), (PaperGroup.SeriesB, "Serie B"), (PaperGroup.Envelope, "Sobres"), (PaperGroup.Other, "Otros tamaños") })
        {
            var more = Item(null, title, null, null);
            more.IsEnabled = true;
            foreach (var paper in PaperSize.Offered.Where(p => p.Group == group))
            {
                more.Items.Add(Wire(Of(paper, large: false)));
            }

            yield return more;
        }

        yield return Item(null, "Más tamaños de papel...", null, () => OpenPageSetup(1));
    }

    private void SetMargins(double top, double bottom, double left, double right, bool mirrored) => Pages.SetPage(page => page with
    {
        Margins = page.Margins with
        {
            Top = Length.FromInches(top),
            Bottom = Length.FromInches(bottom),
            Left = Length.FromInches(left),
            Right = Length.FromInches(right),
        },
    }, binding: Pages.Binding with { Mirrored = mirrored });

    /// <summary>Numera las líneas de la sección, conservando el intervalo y el primer número si ya tenía.</summary>
    private void NumberLines(LineNumberRestart restart) =>
        Pages.SetPage(p => p with { LineNumbers = (p.LineNumbers ?? new LineNumbering()) with { Restart = restart } });

    /// <summary>Dos columnas desiguales, como las de Word: la estrecha ocupa un tercio del ancho del texto.</summary>
    private static TextColumns Uneven(PageSetup page, bool narrowFirst)
    {
        var text = page.TextWidth() - TextColumns.DefaultSpacing;
        var narrow = text * (1d / 3);
        var wide = text - narrow;
        return new TextColumns(2, TextColumns.DefaultSpacing)
        {
            Widths = narrowFirst ? [(narrow, TextColumns.DefaultSpacing), (wide, Length.Zero)] : [(wide, TextColumns.DefaultSpacing), (narrow, Length.Zero)],
        };
    }

    /// <summary>Salto de columna: con una sola columna, el texto sigue en la línea siguiente, como en Word.</summary>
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

    /// <summary>Lo mismo, con las opciones que tocan cada vez que se abre.</summary>
    private LiveMenu Live(Func<IEnumerable<MenuItem>> items) => new()
    {
        Placement = PlacementMode.BottomEdgeAlignedLeft,
        Fill = list => list.AddRange(items().Select(Wire)),
    };

    /// <summary>Opción de menú con icono grande, nombre en negrita y descripción, como en Word.</summary>
    /// <param name="action"><c>null</c> si TeXSync aún no lo admite: se muestra desactivada.</param>
    /// <param name="chosen">Es lo que hay ahora: lleva una marca.</param>
    private static MenuItem Item(string? icon, string title, string? detail, Action? action, bool chosen = false)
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
            ToggleType = chosen ? MenuItemToggleType.Radio : MenuItemToggleType.None,
            IsChecked = chosen,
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
