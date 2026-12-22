using Avalonia.Controls;
using Avalonia.Input;

namespace TeXSync.App;

/// <summary>Pestaña Referencias (tabla de contenido y notas) y las marcas de formato de Vista.</summary>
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

        FormattingMarksButton.IsCheckedChanged += (_, _) => Pages.ShowFormattingMarks = FormattingMarksButton.IsChecked == true;
        RulerButton.IsCheckedChanged += (_, _) => Pages.ShowRuler = RulerButton.IsChecked == true;

        // Los atajos de Word.
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D8, KeyModifiers.Control | KeyModifiers.Shift), Command = new Command(() => FormattingMarksButton.IsChecked = FormattingMarksButton.IsChecked != true) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(() => InsertNote(atEnd: false)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(() => InsertNote(atEnd: true)) });
    }

    private void InsertNote(bool atEnd)
    {
        Act(() => Pages.InsertNote(atEnd));
        Pages.Focus();
    }
}
