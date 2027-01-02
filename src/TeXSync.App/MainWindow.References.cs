using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Pestaña Referencias (tabla de contenido, índices y notas) y las marcas de formato de Vista.</summary>
public sealed partial class MainWindow
{
    private void BuildReferenceControls()
    {
        ContentsButton.Flyout = Gallery(menu =>
        {
            menu.Title("Poner una tabla de contenido");
            menu.Tiles(3, Enumerable.Range(1, 6).Select(n => new Choice(n == 1 ? "Solo títulos 1" : $"Títulos 1 a {n}", Sketches.Contents(n), () => Pages.InsertContents(n)) { Detail = n == 3 ? "La de siempre" : null }));
            menu.Title("Cambiar los niveles de las que ya hay");
            menu.Tiles(6, Enumerable.Range(1, 6).Select(n => new Choice($"Hasta títulos {n}", new TextBlock { Text = n.ToString(System.Globalization.CultureInfo.CurrentCulture), Width = 24, TextAlignment = Avalonia.Media.TextAlignment.Center }, () => Pages.SetContentsLevels(n))), named: false);
        });
        UpdateContentsButton.Click += (_, _) => Act(Pages.UpdateContents);
        FootnoteButton.Click += (_, _) => InsertNote(atEnd: false);
        EndnoteButton.Click += (_, _) => InsertNote(atEnd: true);
        NoteFormatButton.Click += async (_, _) => await FormatNotesAsync();
        CaptionButton.Click += async (_, _) => await InsertCaptionAsync();
        CaptionListButton.Flyout = CaptionListMenu();
        MarkIndexButton.Click += async (_, _) => await MarkIndexEntryAsync();
        IndexButton.Click += (_, _) => Act(Pages.InsertIndex);

        FormattingMarksButton.IsCheckedChanged += (_, _) => Pages.ShowFormattingMarks = FormattingMarksButton.IsChecked == true;
        RulerButton.IsCheckedChanged += (_, _) => Pages.ShowRuler = RulerButton.IsChecked == true;

        // Los atajos de Word.
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D8, KeyModifiers.Control | KeyModifiers.Shift), Command = new Command(() => FormattingMarksButton.IsChecked = FormattingMarksButton.IsChecked != true) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(() => InsertNote(atEnd: false)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(() => InsertNote(atEnd: true)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.X, KeyModifiers.Alt | KeyModifiers.Shift), Command = new Command(() => _ = MarkIndexEntryAsync()) });
    }

    /// <summary>Insertar leyenda. En un documento de LaTeX va en el código, donde tiene su orden y su etiqueta.</summary>
    private async Task InsertCaptionAsync()
    {
        if (Pages.Document is null)
        {
            return;
        }

        if (IsLatex)
        {
            await InsertCodeCaptionAsync();
            return;
        }

        if (!Pages.CanCaption)
        {
            Status.Text = "Para poner una leyenda, elige antes una imagen o pon el cursor en una tabla o un párrafo del documento.";
            return;
        }

        // Las palabras que ya usa el documento mandan: uno en inglés sigue con «Figure».
        var used = Pages.CaptionLabels.Where(l => l.Length > 0).Select(l => l.Replace('_', ' ')).ToList();
        string Word(params string[] names) => used.Find(names.Contains) ?? names[0];
        var (figure, table, equation) = (Word("Figura", "Figure", "Ilustración", "Imagen"), Word("Tabla", "Table", "Cuadro"), Word("Ecuación", "Equation"));
        var labels = new[] { figure, table, equation }.Concat(used).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var dialog = new CaptionDialog(labels, Pages.CaptionsTable ? table : figure, (label, above) => Pages.NextCaption(label, above).ToString(System.Globalization.CultureInfo.CurrentCulture));
        if (await dialog.ShowDialog<CaptionChoice?>(this) is { } choice)
        {
            Act(() => Pages.InsertCaption(choice.Label, choice.Text, choice.Above));
        }

        FocusText();
    }

    private async Task InsertCodeCaptionAsync()
    {
        // Con el cursor en las páginas, el sitio es el de su bloque en el código.
        FlushCode();
        var at = !_inCode && OnScreen(Pages) && Pages.CaretBlock is { } block && OffsetOf(block) is { } offset ? offset : _code.Caret;
        var code = _code.Text;
        if (LatexCaptions.For(code, at, table: false, "x", above: false) is null)
        {
            Status.Text = "Esa figura o tabla ya tiene su leyenda.";
            return;
        }

        var dialog = new CaptionDialog(["Figura", "Tabla"], LatexCaptions.IsTable(code, at) ? "Tabla" : "Figura", (label, _) => Pages.NextCaption(label, above: false).ToString(System.Globalization.CultureInfo.CurrentCulture));
        if (await dialog.ShowDialog<CaptionChoice?>(this) is { } choice)
        {
            WriteCodeCaption(at, choice);
        }

        _code.FocusText();
    }

    internal void WriteCodeCaption(int at, CaptionChoice choice)
    {
        if (LatexCaptions.For(_code.Text, at, choice.Label == "Tabla", choice.Text, choice.Above) is not { } caption)
        {
            return;
        }

        _code.Replace(caption.Start, 0, caption.Text);
        _code.Reveal(caption.Start);
        if (caption.Package is { } package && !UsesPackage(package))
        {
            AddPackage(package);
        }

        FlushCode();
    }

    /// <summary>Una tabla por cada clase de leyenda del documento; si no hay ninguna, las dos de siempre.</summary>
    private GalleryFlyout CaptionListMenu() => Gallery(menu =>
        menu.Rows((Pages.CaptionLabels is { Count: > 0 } labels ? labels : ["Figura", "Tabla"]).Select(label =>
        {
            var plural = label.ToLower(System.Globalization.CultureInfo.CurrentCulture);
            plural += "aeiou".Contains(plural[^1], StringComparison.Ordinal) ? "s" : "es";
            var title = "Índice de " + plural;
            return new Choice(title, Sketches.Contents(1), () => Pages.InsertCaptionList(label, title)) { Detail = $"Todas las leyendas «{label}», con su página" };
        })));

    private async Task MarkIndexEntryAsync()
    {
        if (Pages.Document is null)
        {
            return;
        }

        var selected = Pages.SelectedText();
        if (await new IndexEntryDialog(selected).ShowDialog<IndexEntryChoice?>(this) is { } choice)
        {
            Act(() => Pages.MarkIndexEntry(choice.Entry, choice.Everywhere ? selected.Trim() : null));
        }

        FocusText();
    }

    private async Task FormatNotesAsync()
    {
        if (Pages.CurrentPage is { } page && await new NoteNumberDialog(page.Footnotes, page.Endnotes).ShowDialog<NoteNumberChoice?>(this) is { } choice)
        {
            Act(() => Pages.SetNoteNumbering(choice.AtEnd, choice.Numbering, choice.Everywhere));
        }

        FocusText();
    }

    private void InsertNote(bool atEnd)
    {
        Act(() => Pages.InsertNote(atEnd));
        FocusText();
    }
}
