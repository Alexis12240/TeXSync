using Avalonia.Controls;
using System.Globalization;
using Avalonia.Input;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Pestaña Revisar: comentarios, como en Word.</summary>
public sealed partial class MainWindow
{
    private void BuildCommentControls()
    {
        NewCommentButton.Click += (_, _) => NewComment();
        PreviousCommentButton.Click += (_, _) => GoToComment(-1);
        NextCommentButton.Click += (_, _) => GoToComment(1);
        Pages.OpenComment = comment => OpenComment(comment);

        // El atajo de Word.
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.M, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(NewComment) });
    }

    /// <summary>Opciones de comentario del menú contextual.</summary>
    private IEnumerable<Control> CommentMenuItems()
    {
        if (Pages.CommentAtCaret is { } comment)
        {
            yield return Wire(Item("\ue0b9", "Abrir comentario...", null, () => OpenComment(comment)));
            yield return Wire(Item("\ue16f", "Eliminar comentario", null, () => Act(() => Pages.RemoveComment(comment))));
        }
        else
        {
            yield return Wire(Item("\ue0b9", "Nuevo comentario", null, NewComment));
        }
    }

    /// <summary>Autor de los comentarios nuevos: el usuario del sistema.</summary>
    private static string Author => Environment.UserName;

    /// <summary>Iniciales de un nombre: la primera letra de cada palabra, como las pone Word.</summary>
    internal static string Initials(string name) =>
        string.Concat(name.Split([' ', '.', '_', '-'], StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpper(w[0], CultureInfo.CurrentCulture)));

    private async void NewComment()
    {
        if (Pages.Document is null || Pages.InNote || Pages.InHeaderFooter)
        {
            return;
        }

        var dialog = new CommentDialog(Author, string.Empty, existing: false);
        if (await dialog.ShowDialog<CommentChoice?>(this) is { Text: { } text })
        {
            Act(() => Pages.AddComment(text, Author, Initials(Author)));
        }

        Pages.Focus();
    }

    private async void OpenComment(Comment comment)
    {
        var thread = Pages.CommentThread(comment);
        var root = thread.FirstOrDefault(c => c.ParentId is null) ?? comment;
        var replies = thread.Where(c => c.ParentId is not null).Select(c => new CommentReplyView(Heading(c), c.Text)).ToList();
        var dialog = new CommentDialog(Heading(root), root.Text, existing: true, replies, root.Done);
        if (await dialog.ShowDialog<CommentChoice?>(this) is { } choice)
        {
            Act(() =>
            {
                if (choice.Text is not { } text)
                {
                    Pages.RemoveComment(root);
                    return;
                }

                Pages.ChangeComment(root, text);
                if (choice.Reply is { } reply)
                {
                    Pages.ReplyToComment(root, reply, Author, Initials(Author));
                }

                if (choice.Done is { } done)
                {
                    Pages.ResolveComment(root, done);
                }
            });
        }

        Pages.Focus();

        static string Heading(Comment comment) =>
            (comment.Author ?? "Sin autor") + (DateTimeOffset.TryParse(comment.Date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
                ? " · " + date.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
                : string.Empty);
    }

    /// <summary>Lleva al comentario anterior o siguiente al cursor, dando la vuelta al llegar al final.</summary>
    private void GoToComment(int direction)
    {
        var comments = Pages.Comments;
        if (comments.Count == 0)
        {
            return;
        }

        var current = Pages.CommentAtCaret;
        var index = current is null ? (direction > 0 ? -1 : 0) : comments.ToList().FindIndex(c => c.Id == current.Id);
        Pages.GoToComment(comments[(index + direction + comments.Count) % comments.Count]);
        Pages.Focus();
    }
}
