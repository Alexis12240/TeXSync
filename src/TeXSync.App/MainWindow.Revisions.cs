using Avalonia.Input;

namespace TeXSync.App;

/// <summary>Pestaña Revisar: control de cambios, como en Word.</summary>
public sealed partial class MainWindow
{
    private void BuildRevisionControls()
    {
        Pages.ChangeAuthor = Author;
        TrackChangesButton.IsCheckedChanged += (_, _) =>
        {
            if (!_syncing && Pages.TrackChanges != (TrackChangesButton.IsChecked == true))
            {
                Act(() => Pages.TrackChanges = TrackChangesButton.IsChecked == true);
            }
        };
        AcceptButton.Flyout = Menu(
            Item("\ue876", "Aceptar este cambio", "El del cursor o los de la selección, y pasa al siguiente.", () => Pages.ResolveRevision(accept: true)),
            Item("\ue877", "Aceptar todos los cambios", null, () => Pages.ResolveAllRevisions(accept: true)));
        RejectButton.Flyout = Menu(
            Item("\ue5cd", "Rechazar este cambio", "El del cursor o los de la selección, y pasa al siguiente.", () => Pages.ResolveRevision(accept: false)),
            Item("\ue14c", "Rechazar todos los cambios", null, () => Pages.ResolveAllRevisions(accept: false)));
        PreviousChangeButton.Click += (_, _) => Act(() => Pages.GoToRevision(backward: true));
        NextChangeButton.Click += (_, _) => Act(() => Pages.GoToRevision(backward: false));

        // El atajo de Word.
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.E, KeyModifiers.Control | KeyModifiers.Shift), Command = new Command(() => TrackChangesButton.IsChecked = TrackChangesButton.IsChecked != true) });
    }

    /// <summary>Pone los botones de cambios al día: el control activado y si hay cambios que recorrer.</summary>
    private void SyncRevisionControls()
    {
        var open = Pages.Document is not null;
        TrackChangesButton.IsEnabled = open;
        TrackChangesButton.IsChecked = Pages.TrackChanges;
        AcceptButton.IsEnabled = RejectButton.IsEnabled = PreviousChangeButton.IsEnabled = NextChangeButton.IsEnabled = open && Pages.RevisionCount > 0;
    }
}
