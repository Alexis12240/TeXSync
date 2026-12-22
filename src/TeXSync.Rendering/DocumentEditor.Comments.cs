using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Comentarios de revisión, como Revisar › Nuevo comentario de Word: el tramo comentado se ve resaltado y cada comentario
/// tiene una marca en el margen derecho, a la altura de su tramo.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Lado de la marca de un comentario en el margen.</summary>
    private const double CommentMarker = 18;

    private Document? _commentsOf;
    private List<(Comment Comment, TextPosition From, TextPosition To)> _comments = [];

    /// <summary>Los comentarios del cuerpo, en el orden del documento.</summary>
    public IReadOnlyList<(Comment Comment, TextPosition From, TextPosition To)> AllComments
    {
        get
        {
            if (!ReferenceEquals(_commentsOf, Whole))
            {
                _comments = [.. Whole.Comments()];
                _commentsOf = Whole;
            }

            return _comments;
        }
    }

    /// <summary>
    /// Comenta la selección o, sin ella, la palabra del cursor (o solo el cursor si no hay palabra). Solo en el cuerpo.
    /// </summary>
    public Comment? AddComment(string text, string? author, string? initials)
    {
        if (_story is not null || _note is not null || Caret is not { } caret)
        {
            return null;
        }

        var (from, to) = HasSelection ? Ordered(Anchor!.Value, caret) : WordAround(caret);
        var (document, comment) = Document.AddComment(from, to, text, author, initials, DateTimeOffset.Now);
        Commit(null, document, Caret, Anchor, null);
        return comment;
    }

    /// <summary>Cambia el texto de un comentario.</summary>
    public void ChangeComment(Comment comment, string text)
    {
        var changed = Whole.ChangeComment(comment.Id, text);
        if (!ReferenceEquals(changed, Whole) && _story is null && _note is null)
        {
            Commit(null, changed, Caret, Anchor, null);
        }
    }

    /// <summary>Responde a la conversación de un comentario.</summary>
    public Comment? ReplyToComment(Comment comment, string text, string? author, string? initials)
    {
        if (_story is not null || _note is not null)
        {
            return null;
        }

        var (document, reply) = Whole.ReplyToComment(comment.Id, text, author, initials, DateTimeOffset.Now);
        Commit(null, document, Caret, Anchor, null);
        return reply;
    }

    /// <summary>Resuelve o vuelve a abrir la conversación de un comentario.</summary>
    public void ResolveComment(Comment comment, bool done)
    {
        var changed = Whole.ResolveComment(comment.Id, done);
        if (!ReferenceEquals(changed, Whole) && _story is null && _note is null)
        {
            Commit(null, changed, Caret, Anchor, null);
        }
    }

    /// <summary>La conversación de un comentario: el que la abre y sus respuestas, en orden.</summary>
    public IReadOnlyList<Comment> Thread(Comment comment)
    {
        var root = comment.ParentId ?? comment.Id;
        return [.. AllComments.Select(c => c.Comment).Where(c => c.Id == root || c.ParentId == root)];
    }

    /// <summary>Quita un comentario; el texto comentado se queda.</summary>
    public void RemoveComment(Comment comment)
    {
        if (_story is null && _note is null)
        {
            Commit(null, Whole.RemoveComment(comment.Id), Caret, Anchor, null);
        }
    }

    /// <summary>El comentario cuyo tramo contiene el cursor (el más interior si hay varios), o <c>null</c>.</summary>
    public Comment? CommentAtCaret() =>
        _story is null && _note is null && Caret is { } caret
            ? AllComments.Where(c => c.Comment.ParentId is null && c.From <= caret && caret <= c.To).Select(c => c.Comment).LastOrDefault()
            : null;

    /// <summary>El comentario bajo un punto de una página: en su marca del margen o en su tramo resaltado.</summary>
    public Comment? CommentAt(int page, Point point) =>
        CommentMarkers(page).Where(m => m.Box.Contains(point)).Select(m => m.Comment).FirstOrDefault()
        ?? CommentSpans(page).Where(s => s.Box.Contains(point)).Select(s => s.Comment).LastOrDefault();

    /// <summary>Rectángulos de los tramos comentados de una página, para resaltarlos.</summary>
    public IEnumerable<Rect> CommentBoxes(int page) => CommentSpans(page).Select(s => s.Box);

    /// <summary>La marca de cada comentario de una página, en el margen derecho a la altura del principio de su tramo.</summary>
    public IEnumerable<(Rect Box, Comment Comment)> CommentMarkers(int page)
    {
        if (_story is not null || _note is not null || page >= Pages.Length || AllComments.Count == 0)
        {
            yield break;
        }

        var laid = Pages[page];
        var x = laid.Content.Right + Math.Max(4, (laid.Size.Width - laid.Content.Right - CommentMarker) / 2);
        var bottom = double.NegativeInfinity;
        foreach (var (comment, from, _) in AllComments)
        {
            if (comment.ParentId is not null)
            {
                // Las respuestas van en la marca de su conversación.
                continue;
            }

            var line = PageLines(page).FirstOrDefault(l => new BlockPath(l.Path) == from.Paragraph && l.First <= from.Offset && from.Offset <= Math.Max(l.First, l.Last));
            if (line is null)
            {
                continue;
            }

            // Las marcas de comentarios en la misma línea se apilan hacia abajo.
            var y = Math.Max(line.Origin.Y, bottom + 2);
            bottom = y + CommentMarker;
            yield return (new Rect(x, y, CommentMarker, CommentMarker), comment);
        }
    }

    private IEnumerable<(Rect Box, Comment Comment)> CommentSpans(int page)
    {
        if (_story is not null || _note is not null || page >= Pages.Length || AllComments.Count == 0)
        {
            yield break;
        }

        foreach (var line in PageLines(page))
        {
            var path = new BlockPath(line.Path);
            foreach (var (comment, from, to) in AllComments)
            {
                if (comment.ParentId is not null || comment.Done)
                {
                    continue;
                }

                if (from.Paragraph != path && to.Paragraph != path && !(from < new TextPosition(path, 0) && new TextPosition(path, 0) < to))
                {
                    continue;
                }

                var start = from.Paragraph == path ? from.Offset : 0;
                var end = to.Paragraph == path ? to.Offset : int.MaxValue;
                foreach (var box in line.BoundsOf(start, end))
                {
                    yield return (box, comment);
                }
            }
        }
    }

    /// <summary>Selecciona el tramo de un comentario (o pone el cursor donde está, si no tiene).</summary>
    public void GoToComment(Comment comment)
    {
        if (_story is not null || _note is not null || AllComments.FirstOrDefault(c => c.Comment.Id == comment.Id) is not { Comment: not null } found)
        {
            return;
        }

        SetCaret(found.From, extend: false);
        if (found.To != found.From)
        {
            SetCaret(found.To, extend: true);
        }
    }

    private static (TextPosition From, TextPosition To) Ordered(TextPosition a, TextPosition b) => a <= b ? (a, b) : (b, a);

    /// <summary>La palabra que contiene la posición o la toca; sin palabra, la posición sola.</summary>
    private (TextPosition From, TextPosition To) WordAround(TextPosition at)
    {
        var text = Document.ParagraphAt(at.Paragraph).PlainText;
        var (start, end) = (at.Offset, at.Offset);
        while (start > 0 && char.IsLetterOrDigit(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && char.IsLetterOrDigit(text[end]))
        {
            end++;
        }

        return (at with { Offset = start }, at with { Offset = end });
    }
}
