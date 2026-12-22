using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Qué hacer con un marcador, elegido en el cuadro Marcador.</summary>
internal enum BookmarkAction
{
    Add,
    Delete,
    GoTo,
}

/// <summary>Lo elegido en el cuadro Marcador.</summary>
internal sealed record BookmarkChoice(BookmarkAction Action, string Name);

/// <summary>Cuadro Marcador, como el de Word: agregar uno sobre lo seleccionado, eliminarlo o ir a él.</summary>
public sealed partial class BookmarkDialog : Window
{
    public BookmarkDialog()
        : this([], string.Empty)
    {
    }

    /// <param name="suggested">Un nombre a partir de lo seleccionado.</param>
    internal BookmarkDialog(IReadOnlyList<string> names, string suggested)
    {
        InitializeComponent();
        Names.ItemsSource = names;
        BookmarkName.Text = suggested;
        Names.SelectionChanged += (_, _) =>
        {
            if (Names.SelectedItem is string name)
            {
                BookmarkName.Text = name;
            }
        };
        BookmarkName.TextChanged += (_, _) => Check();
        Names.DoubleTapped += (_, _) => Choose(BookmarkAction.GoTo);
        AddButton.Click += (_, _) => Choose(BookmarkAction.Add);
        DeleteButton.Click += (_, _) => Choose(BookmarkAction.Delete);
        GoButton.Click += (_, _) => Choose(BookmarkAction.GoTo);
        CloseButton.Click += (_, _) => Close(null);
        Opened += (_, _) =>
        {
            BookmarkName.Focus();
            BookmarkName.SelectAll();
        };
        Check();

        void Check()
        {
            var name = BookmarkName.Text?.Trim() ?? string.Empty;
            var exists = names.Contains(name, StringComparer.OrdinalIgnoreCase);
            AddButton.IsEnabled = Editing.IsBookmarkName(name);
            DeleteButton.IsEnabled = GoButton.IsEnabled = exists;
            Problem.Text = name.Length > 0 && !Editing.IsBookmarkName(name) ? "Empieza por una letra y usa solo letras, cifras y «_» (hasta 40)." : string.Empty;
            Problem.IsVisible = Problem.Text.Length > 0;
        }
    }

    /// <summary>Un nombre de marcador a partir de un texto: «Resultados finales» da «Resultados_finales».</summary>
    internal static string Suggest(string text)
    {
        var name = new string([.. text.Trim().Take(40).Select(c => char.IsLetterOrDigit(c) ? c : '_')]).Trim('_');
        return Editing.IsBookmarkName(name) ? name : string.Empty;
    }

    private void Choose(BookmarkAction action)
    {
        var name = BookmarkName.Text?.Trim() ?? string.Empty;
        if (action == BookmarkAction.Add ? Editing.IsBookmarkName(name) : name.Length > 0)
        {
            Close(new BookmarkChoice(action, name));
        }
    }
}
