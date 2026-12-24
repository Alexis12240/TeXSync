using Avalonia.Controls;
using Avalonia.Input;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Pestaña Referencias (tabla de contenido, índices y notas) y las marcas de formato de Vista.</summary>
public sealed partial class MainWindow
{
    private void BuildReferenceControls()
    {
        var contents = new MenuFlyout();
        var levels = new MenuItem { Header = "Niveles de las tablas del documento" };
        for (var n = 1; n <= 6; n++)
        {
            var count = n;
            var insert = new MenuItem { Header = count == 3 ? "Tabla automática: títulos 1 a 3" : count == 1 ? "Solo títulos 1" : $"Títulos 1 a {count}" };
            insert.Click += (_, _) => Act(() => Pages.InsertContents(count));
            contents.Items.Add(insert);
            var change = new MenuItem { Header = count == 1 ? "1 nivel" : $"{count} niveles" };
            change.Click += (_, _) => Act(() => Pages.SetContentsLevels(count));
            levels.Items.Add(change);
        }

        contents.Items.Add(new Separator());
        contents.Items.Add(levels);
        ContentsButton.Flyout = contents;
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

        Pages.Focus();
    }

    private async Task FormatNotesAsync()
    {
        if (Pages.CurrentPage is { } page && await new NoteNumberDialog(page.Footnotes, page.Endnotes).ShowDialog<NoteNumberChoice?>(this) is { } choice)
        {
            Act(() => Pages.SetNoteNumbering(choice.AtEnd, choice.Numbering, choice.Everywhere));
        }

        Pages.Focus();
    }

    private void InsertNote(bool atEnd)
    {
        Act(() => Pages.InsertNote(atEnd));
        Pages.Focus();
    }
}
