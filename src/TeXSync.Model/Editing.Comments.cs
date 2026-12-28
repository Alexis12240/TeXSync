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

        var id = NextCommentId(document).ToString(CultureInfo.InvariantCulture);
        var comment = new Comment(id, CommentBlocks(document, text))
        {
            Author = author,
            Initials = initials,
            Date = ReviewDate.Write(when),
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

    /// <summary>Quita un comentario, sus respuestas y las marcas de su tramo; el texto comentado se queda.</summary>
    public static Document RemoveComment(this Document document, string id)
    {
        foreach (var reply in document.Comments().Where(c => c.Comment.ParentId == id).Select(c => c.Comment.Id).ToList())
        {
            document = document.RewriteComments(reply, _ => null);
        }

        return document.RewriteComments(id, _ => null);
    }

    /// <summary>
    /// Responde a un comentario: la respuesta va justo después de él y de las respuestas que ya tenga, sin tramo propio,
    /// como en Word. Responder a una respuesta responde a la conversación.
    /// </summary>
    public static (Document Document, Comment Reply) ReplyToComment(this Document document, string id, string text, string? author, string? initials, DateTimeOffset when)
    {
        ArgumentNullException.ThrowIfNull(text);
        var all = document.Comments().ToList();
        var parent = all.FirstOrDefault(c => c.Comment.Id == id).Comment ?? throw new ArgumentException($"No hay un comentario {id}.", nameof(id));
        var root = parent.ParentId ?? parent.Id;
        var next = NextCommentId(document).ToString(CultureInfo.InvariantCulture);
        var reply = new Comment(next, CommentBlocks(document, text))
        {
            Author = author,
            Initials = initials,
            Date = ReviewDate.Write(when),
            ParentId = root,
            Done = all.First(c => c.Comment.Id == root).Comment.Done,
        };

        foreach (var path in document.Paragraphs())
        {
            var inlines = document.ParagraphAt(path).Inlines;
            var at = inlines.IndexOf(inlines.FirstOrDefault(i => i is Comment c && c.Id == root)!);
            if (at < 0)
            {
                continue;
            }

            at++;
            while (at < inlines.Length && inlines[at] is Comment { ParentId: var p } && p == root)
            {
                at++;
            }

            return (document.ReplaceAt(path, document.ParagraphAt(path) with { Inlines = inlines.Insert(at, reply) }), reply);
        }

        return (document, reply);
    }

    /// <summary>Resuelve (o vuelve a abrir) la conversación de un comentario: él y todas sus respuestas.</summary>
    public static Document ResolveComment(this Document document, string id, bool done)
    {
        var root = document.Comments().FirstOrDefault(c => c.Comment.Id == id).Comment is { ParentId: { } parent } ? parent : id;
        foreach (var member in document.Comments().Where(c => c.Comment.Id == root || c.Comment.ParentId == root).Select(c => c.Comment.Id).ToList())
        {
            document = document.RewriteComments(member, inline => inline is Comment comment && comment.Done != done ? comment with { Done = done } : inline);
        }

        return document;
    }

    /// <summary>Los comentarios del cuerpo, en el orden del documento, con dónde empieza y acaba cada tramo.</summary>
    public static IEnumerable<(Comment Comment, TextPosition From, TextPosition To)> Comments(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var starts = new Dictionary<string, TextPosition>(StringComparer.Ordinal);
        var ends = new Dictionary<string, TextPosition>(StringComparer.Ordinal);
        foreach (var path in Paragraphs(document.Blocks, [], BlockFacts.HasComments))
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

    private static int NextCommentId(Document document) =>
        document.Comments().Select(c => int.TryParse(c.Comment.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1).DefaultIfEmpty(-1).Max() + 1;

    /// <summary>
    /// Los comentarios de un trozo con el identificador que tendrán en el documento. Las marcas de uno que no vino con el trozo
    /// no están: se quitan al pegar.
    /// </summary>
    private static Dictionary<string, string> NewCommentIds(Document document, Clipping clipping)
    {
        var next = NextCommentId(document);
        return new Document(clipping.Blocks).Comments().Select(c => c.Comment.Id).Distinct(StringComparer.Ordinal).ToDictionary(id => id, _ => (next++).ToString(CultureInfo.InvariantCulture), StringComparer.Ordinal);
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
