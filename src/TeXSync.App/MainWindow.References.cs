using Avalonia.Input;

namespace TeXSync.App;

/// <summary>Pestaña Referencias: tabla de contenido y notas al pie y al final.</summary>
public sealed partial class MainWindow
{
    private void BuildReferenceControls()
    {
        ContentsButton.Click += (_, _) => Act(Pages.InsertContents);
        UpdateContentsButton.Click += (_, _) => Act(Pages.UpdateContents);
        FootnoteButton.Click += (_, _) => InsertNote(atEnd: false);
        EndnoteButton.Click += (_, _) => InsertNote(atEnd: true);

        // Los atajos de Word.
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(() => InsertNote(atEnd: false)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(() => InsertNote(atEnd: true)) });
    }

    private void InsertNote(bool atEnd)
    {
        Act(() => Pages.InsertNote(atEnd));
        Pages.Focus();
    }
}
