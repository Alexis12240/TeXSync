using Avalonia.Controls;
using Avalonia.Input;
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

    /// <summary>Una tabla por cada clase de leyenda del documento; si no hay ninguna, las dos de siempre.</summary>
    private LiveMenu CaptionListMenu()
    {
        var menu = new LiveMenu
        {
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            Fill = items =>
            {
                foreach (var label in Pages.CaptionLabels is { Count: > 0 } labels ? labels : ["Figura", "Tabla"])
                {
                    var plural = label.ToLower(System.Globalization.CultureInfo.CurrentCulture);
                    plural += "aeiou".Contains(plural[^1], StringComparison.Ordinal) ? "s" : "es";
                    var title = "Índice de " + plural;
                    var item = new MenuItem { Header = title };
                    item.Click += (_, _) => Act(() => Pages.InsertCaptionList(label, title));
                    items.Add(item);
                }
            },
        };
        return menu;
    }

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
