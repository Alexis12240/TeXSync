using System.Collections.Immutable;
using System.Globalization;

namespace TeXSync.Model;

/// <summary>Comentarios de revisión: ponerlos sobre un tramo, cambiar su texto y quitarlos.</summary>
public static partial class Editing
{
    /// <summary>
    /// Comenta el tramo [<paramref name="from"/>, <paramref name="to"/>): pone sus marcas y, tras la de cierre, el
    /// comentario con un identificador nuevo. Devuelve también el comentario.
    /// </summary>
    public static (Document Document, Comment Comment) AddComment(this Document document, TextPosition from, TextPosition to, string text, string? author, string? initials, DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (to < from)
        {
            (from, to) = (to, from);
        }

        var id = (document.Comments().Select(c => int.TryParse(c.Comment.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1).DefaultIfEmpty(-1).Max() + 1)
            .ToString(CultureInfo.InvariantCulture);
        var comment = new Comment(id, CommentBlocks(document, text))
        {
            Author = author,
            Initials = initials,
            Date = when.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        };

        // El texto no cambia: las posiciones siguen valiendo tras cada marca.
        (document, _) = document.InsertInline(to, new CommentMark(id, IsEnd: true));
        (document, _) = document.InsertInline(to, comment);
        (document, _) = document.InsertInline(from, new CommentMark(id));
        return (document, comment);
    }

    /// <summary>Cambia el texto de un comentario (buscado por su identificador); si el texto es el mismo, no cambia nada.</summary>
    public static Document ChangeComment(this Document document, string id, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return document.RewriteComments(id, inline => inline is Comment comment && comment.Text != text.ReplaceLineEndings("\n")
            ? comment with { Blocks = CommentBlocks(document, text, comment.Blocks) }
            : inline);
    }

    /// <summary>Quita un comentario y las marcas de su tramo; el texto comentado se queda.</summary>
    public static Document RemoveComment(this Document document, string id) => document.RewriteComments(id, _ => null);

    /// <summary>Los comentarios del cuerpo, en el orden del documento, con dónde empieza y acaba cada tramo.</summary>
    public static IEnumerable<(Comment Comment, TextPosition From, TextPosition To)> Comments(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var starts = new Dictionary<string, TextPosition>(StringComparer.Ordinal);
        var ends = new Dictionary<string, TextPosition>(StringComparer.Ordinal);
        foreach (var path in document.Paragraphs())
        {
            var offset = 0;
            foreach (var inline in document.ParagraphAt(path).Inlines)
            {
                switch (inline)
                {
                    case CommentMark { IsEnd: false } start:
                        starts.TryAdd(start.Id, new TextPosition(path, offset));
                        break;
                    case CommentMark end:
                        ends[end.Id] = new TextPosition(path, offset);
                        break;
                    case Comment comment:
                        var at = new TextPosition(path, offset);
                        yield return (comment, starts.GetValueOrDefault(comment.Id, ends.GetValueOrDefault(comment.Id, at)), ends.GetValueOrDefault(comment.Id, at));
                        break;
                }

                offset += inline.PlainText.Length;
            }
        }
    }

    /// <summary>Cambia o quita (con <c>null</c>) el comentario y las marcas de un identificador.</summary>
    private static Document RewriteComments(this Document document, string id, Func<Inline, Inline?> change)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var path in document.Paragraphs().ToList())
        {
            var paragraph = document.ParagraphAt(path);
            if (!paragraph.Inlines.Any(i => i is CommentMark m && m.Id == id || i is Comment c && c.Id == id))
            {
                continue;
            }

            var inlines = ImmutableArray.CreateBuilder<Inline>(paragraph.Inlines.Length);
            foreach (var inline in paragraph.Inlines)
            {
                if (inline is CommentMark { Id: var markId } && markId == id)
                {
                    if (change(inline) is { } kept)
                    {
                        inlines.Add(kept);
                    }
                }
                else if (inline is Comment { Id: var commentId } && commentId == id)
                {
                    if (change(inline) is { } kept)
                    {
                        inlines.Add(kept);
                    }
                }
                else
                {
                    inlines.Add(inline);
                }
            }

            if (inlines.Count != paragraph.Inlines.Length || inlines.Where((inline, i) => !ReferenceEquals(inline, paragraph.Inlines[i])).Any())
            {
                document = document.ReplaceAt(path, paragraph with { Inlines = inlines.Count == 0 ? [new TextRun(string.Empty)] : inlines.ToImmutable() });
            }
        }

        return document;
    }

    /// <summary>
    /// El texto de un comentario como párrafos, uno por línea, en el estilo de los comentarios de Word si el documento lo
    /// tiene. Un párrafo cuyo texto no cambió se queda como estaba.
    /// </summary>
    private static ImmutableArray<Block> CommentBlocks(Document document, string text, ImmutableArray<Block> old = default)
    {
        var style = document.Styles.Paragraphs.ContainsKey(CommentTextStyle) ? CommentTextStyle : null;
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var blocks = ImmutableArray.CreateBuilder<Block>(lines.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            var previous = !old.IsDefault && i < old.Length ? old[i] as Paragraph : null;
            blocks.Add(previous is not null && previous.PlainText == lines[i]
                ? previous
                : new Paragraph(previous?.StyleId ?? style, [new TextRun(lines[i])]) { Format = previous?.Format ?? ParagraphFormat.None });
        }

        return blocks.ToImmutable();
    }

    /// <summary>Estilo del texto de los comentarios de Word.</summary>
    public const string CommentTextStyle = "CommentText";
}
