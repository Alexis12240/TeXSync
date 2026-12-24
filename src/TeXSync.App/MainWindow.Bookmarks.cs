using Avalonia.Input;

namespace TeXSync.App;

/// <summary>Insertar › Marcador y Referencia cruzada.</summary>
public sealed partial class MainWindow
{
    private void BuildBookmarkControls()
    {
        BookmarkButton.Click += async (_, _) => await EditBookmarksAsync();
        CrossReferenceButton.Click += async (_, _) => await InsertCrossReferenceAsync();
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F5, KeyModifiers.Control | KeyModifiers.Shift), Command = new Command(() => _ = EditBookmarksAsync()) });
    }

    private async Task EditBookmarksAsync()
    {
        if (Pages.Document is null)
        {
            return;
        }

        var dialog = new BookmarkDialog(Pages.BookmarkNames, BookmarkDialog.Suggest(Pages.SelectedText()));
        switch (await dialog.ShowDialog<BookmarkChoice?>(this))
        {
            case { Action: BookmarkAction.Add } add:
                Act(() => Pages.AddBookmark(add.Name));
                break;
            case { Action: BookmarkAction.Delete } delete:
                Act(() => Pages.RemoveBookmark(delete.Name));
                break;
            case { Action: BookmarkAction.GoTo } go:
                Pages.GoToBookmark(go.Name);
                break;
        }

        Pages.Focus();
    }

    private async Task InsertCrossReferenceAsync()
    {
        if (Pages.Document is null)
        {
            return;
        }

        var dialog = new CrossReferenceDialog(Pages.ReferenceChoices);
        if (await dialog.ShowDialog<CrossReferenceChoice?>(this) is { } choice)
        {
            Act(() => Pages.InsertCrossReference(choice.Target, choice.Shows));
        }

        Pages.Focus();
    }
}
