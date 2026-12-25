using System.Globalization;
using Avalonia.Input;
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

        MarginsButton.Flyout = Gallery(FillMargins);
        OrientationButton.Flyout = Gallery(menu =>
        {
            var portrait = Pages.CurrentPage?.Orientation != PageOrientation.Landscape;
            menu.Tiles(2,
            [
                new("Vertical", Sketches.Orientation(portrait: true), () => Pages.SetPage(p => p.WithOrientation(PageOrientation.Portrait))) { Chosen = portrait },
                new("Horizontal", Sketches.Orientation(portrait: false), () => Pages.SetPage(p => p.WithOrientation(PageOrientation.Landscape))) { Chosen = !portrait },
            ]);
        });
        PaperButton.Flyout = Gallery(FillPaper);
        BreaksButton.Flyout = Gallery(menu =>
        {
            menu.Title("Seguir en otro sitio");
            menu.Rows(
            [
                new("Otra página", Sketches.Break(), Pages.PageBreak) { Detail = "Lo que sigue empieza en una página nueva", Keys = new KeyGesture(Key.Enter, KeyModifiers.Control) },
                new("Otra columna", Sketches.Break(column: true), ColumnBreak) { Detail = "Lo que sigue empieza arriba de la columna siguiente" },
            ]);
            menu.Title("Empezar una sección, con sus propios márgenes y encabezados");
            menu.Rows(
            [
                new("En la página siguiente", Sketches.Break(number: "§"), () => Pages.SectionBreak(SectionStart.NextPage)),
                new("Aquí mismo", Sketches.Break(samePage: true), () => Pages.SectionBreak(SectionStart.Continuous)) { Detail = "Por ejemplo, para pasar a dos columnas" },
                new("En la siguiente página par", Sketches.Break(number: "2"), () => Pages.SectionBreak(SectionStart.EvenPage)),
                new("En la siguiente página impar", Sketches.Break(number: "3"), () => Pages.SectionBreak(SectionStart.OddPage)) { Detail = "Como los capítulos de un libro" },
            ]);
        });
        HyphenationButton.Flyout = Gallery(menu =>
        {
            var current = Pages.Hyphenation ?? Hyphenation.Off;
            menu.Rows(
            [
                new("Sin guiones", Sketches.Hyphenation(on: false), () => Pages.SetHyphenation(current with { Automatic = false })) { Detail = "Las palabras no se parten", Chosen = !current.Automatic },
                new("Automáticos", Sketches.Hyphenation(on: true), () => Pages.SetHyphenation(current with { Automatic = true })) { Detail = "Se parten al final de la línea, por sus sílabas", Chosen = current.Automatic },
            ]);
        });
        ColumnsButton.Flyout = Gallery(menu =>
        {
            var now = Pages.CurrentPage?.Columns;
            var narrow = now is { Widths: [var first, var second, ..] } && first.Width != second.Width ? first.Width < second.Width : (bool?)null;
            var count = now?.Count ?? 1;
            menu.Tiles(5,
            [
                new("Una", Sketches.Columns([1]), () => Pages.SetPage(p => p with { Columns = null })) { Chosen = count == 1 },
                new("Dos", Sketches.Columns([1, 1]), () => Pages.SetPage(p => p with { Columns = new TextColumns(2, TextColumns.DefaultSpacing) })) { Chosen = count == 2 && narrow is null },
                new("Tres", Sketches.Columns([1, 1, 1]), () => Pages.SetPage(p => p with { Columns = new TextColumns(3, TextColumns.DefaultSpacing) })) { Chosen = count == 3 },
                new("Izquierda", Sketches.Columns([1, 2]), () => Pages.SetPage(p => p with { Columns = Uneven(p, narrowFirst: true) })) { Detail = "La estrecha, a la izquierda", Chosen = narrow == true },
                new("Derecha", Sketches.Columns([2, 1]), () => Pages.SetPage(p => p with { Columns = Uneven(p, narrowFirst: false) })) { Detail = "La estrecha, a la derecha", Chosen = narrow == false },
            ]);
            menu.Rule();
            menu.Rows([new("Línea entre columnas", Sketches.Columns([1, 1], separator: true), () => Pages.SetPage(p => p with { Columns = p.Columns is { } c ? c with { Separator = !c.Separator } : null })) { Enabled = count > 1, Chosen = now?.Separator == true }]);
        });
        LineNumbersButton.Flyout = Gallery(menu =>
        {
            var now = Pages.CurrentPage?.LineNumbers;
            var suppressed = Pages.CurrentParagraphStyle?.SuppressLineNumbers == true;
            menu.Tiles(4,
            [
                new("Ninguno", Sketches.LineNumbers(), () => Pages.SetPage(p => p with { LineNumbers = null })) { Chosen = now is null },
                new("Seguidos", Sketches.LineNumbers("41", "42", "43", "44"), () => NumberLines(LineNumberRestart.Continuous)) { Chosen = now?.Restart == LineNumberRestart.Continuous },
                new("Por página", Sketches.LineNumbers("1", "2", "3", "4"), () => NumberLines(LineNumberRestart.NewPage)) { Detail = "Vuelven a 1 en cada página", Chosen = now?.Restart == LineNumberRestart.NewPage },
                new("Por sección", Sketches.LineNumbers("8", "9", "1", "2"), () => NumberLines(LineNumberRestart.NewSection)) { Detail = "Vuelven a 1 en cada sección", Chosen = now?.Restart == LineNumberRestart.NewSection },
            ]);
            menu.Rule();
            menu.Command("\ue9ef", "No numerar este párrafo", () => Pages.FormatParagraphs((_, format) => format with { SuppressLineNumbers = !suppressed }), chosen: suppressed);
        });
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
    private void FillMargins(Gallery menu)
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
            menu.Rows([new Choice(p.Name, Sketches.Margins(p.Top, p.Bottom, p.Left, p.Right, p.Mirrored), () => SetMargins(p.Top, p.Bottom, p.Left, p.Right, p.Mirrored))
            {
                Detail = Near(Length.FromInches(p.Top), p.Bottom) && Near(Length.FromInches(p.Left), p.Right) && Near(Length.FromInches(p.Top), p.Left)
                    ? $"{Cm(p.Top)} por los cuatro lados"
                    : $"Arriba y abajo {Cm(p.Top)}{(p.Top == p.Bottom ? string.Empty : $" y {Cm(p.Bottom)}")}\n{inner} {Cm(p.Left)}, {outer.ToLowerInvariant()} {Cm(p.Right)}",
                Chosen = current,
            }]);
        }

        menu.Rule();
        menu.Command("\ue429", "Márgenes personalizados...", () => OpenPageSetup(0));
    }

    private static bool Near(Length length, double inches) => Math.Abs(length.Inches - inches) < 0.01;

    /// <summary>Los tamaños de papel más usados y los demás en submenús, con el de la sección marcado.</summary>
    private void FillPaper(Gallery menu)
    {
        var current = Pages.CurrentPage is { } page ? PaperSize.Of(page) : null;
        const double scale = 0.17; // Lo más alto que se enseña es una hoja de 30 cm.
        Choice Of(PaperSize paper) => new(paper.Name, Sketches.Paper(paper.Width, paper.Height, scale), () => Pages.SetPage(p => p.WithPaper(Length.FromMillimeters(paper.Width), Length.FromMillimeters(paper.Height))))
        {
            Detail = $"{Cm(paper.Width / 25.4)} × {Cm(paper.Height / 25.4)}",
            Chosen = paper == current,
        };
        menu.Title("Los más usados");
        menu.Tiles(5, PaperSize.Offered.Where(p => p.Group == PaperGroup.Common || (p == current && Pages.CurrentPage is not null)).Select(Of));
        foreach (var (group, title) in new[] { (PaperGroup.SeriesA, "Serie A"), (PaperGroup.SeriesB, "Serie B"), (PaperGroup.Envelope, "Sobres"), (PaperGroup.Other, "Otros tamaños") })
        {
            menu.Title(title);
            menu.Tiles(5, PaperSize.Offered.Where(p => p.Group == group).Select(Of));
        }

        menu.Rule();
        menu.Command("\ue429", "Otro tamaño...", () => OpenPageSetup(1));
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

    /// <summary>Menú con miniaturas de la cinta; cada orden devuelve el foco al documento.</summary>
    private GalleryFlyout Gallery(Action<Gallery> fill) => new(Act, menu =>
    {
        // Cada formato tiene su color, y sobre la hoja blanca de las miniaturas va siempre el de los temas claros.
        Sketches.Follow(_pdf is not null ? "#B3261E" : IsLatex ? "#0F766E" : Pages.HasSlides ? "#B8420E" : "#1E40AF");
        fill(menu);
    });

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
