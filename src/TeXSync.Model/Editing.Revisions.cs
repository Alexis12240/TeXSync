using System.Globalization;

namespace TeXSync.Model;

/// <summary>
/// Control de cambios, como en Word: con él activado, lo escrito queda como inserción y lo borrado como eliminación
/// (tachado, pero en el documento) hasta que alguien acepte o rechace cada cambio. Las revisiones son envoltorios
/// <see cref="Wrapper.Insertion"/> y <see cref="Wrapper.Deletion"/> con su autor y su fecha.
/// </summary>
public static partial class Editing
{
    /// <summary>Envoltorio de una revisión nueva de <paramref name="author"/>.</summary>
    public static Wrapper Revision(string kind, string? author, DateTimeOffset when) =>
        new(kind) { Author = author, Date = ReviewDate.Write(when) };

    /// <summary>La inserción o eliminación más interior de la cadena de envoltorios, o <c>null</c>.</summary>
    public static Wrapper? RevisionOf(Wrapper? wrapper)
    {
        for (; wrapper is not null; wrapper = wrapper.Outer)
        {
            if (wrapper.Kind is Wrapper.Insertion or Wrapper.Deletion)
            {
                return wrapper;
            }
        }

        return null;
    }

    /// <summary>
    /// Marca como insertado lo que hay entre dos posiciones (lo recién escrito o pegado): lo que no era ya una
    /// inserción pasa a serlo con <paramref name="revision"/>, y nada de ello queda eliminado.
    /// </summary>
    public static Document MarkInserted(this Document document, TextPosition from, TextPosition to, Wrapper revision) =>
        document.Revise(from, to, inline =>
        {
            var chain = Strip(inline.Wrapper, Wrapper.Deletion);
            return inline with { Wrapper = Find(chain, Wrapper.Insertion) is null ? revision with { Outer = chain } : chain };
        }).ReviseMarks(from, to, mark => mark?.Kind == Wrapper.Insertion ? mark : revision);

    /// <summary>Cambia la marca de revisión de los finales de párrafo que hay entre dos posiciones del mismo contenedor.</summary>
    private static Document ReviseMarks(this Document document, TextPosition from, TextPosition to, Func<Wrapper?, Wrapper?> change)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (!from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        for (var i = from.Paragraph.Index; i < to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is Paragraph paragraph && change(paragraph.MarkRevision) is var mark && !Equals(mark, paragraph.MarkRevision))
            {
                document = document.ReplaceAt(path, paragraph with { MarkRevision = mark });
            }
        }

        return document;
    }

    /// <summary>
    /// Final de párrafo con control de cambios (Retroceso al principio del siguiente o Supr al final de este): si lo
    /// insertó el mismo autor, se quita de verdad y los párrafos se unen; si no, queda marcado como eliminado.
    /// </summary>
    public static Document TrackDeleteMark(this Document document, BlockPath paragraph, Wrapper revision)
    {
        ArgumentNullException.ThrowIfNull(paragraph);
        if (document.BlockAt(paragraph) is not Paragraph current || NextSibling(document, paragraph) is not { } next)
        {
            return document;
        }

        return current.MarkRevision is { Kind: Wrapper.Insertion, Origin: null } inserted && inserted.Author == revision.Author
            ? Join(document, paragraph, next)
            : current.MarkRevision?.Kind == Wrapper.Deletion ? document : document.ReplaceAt(paragraph, current with { MarkRevision = revision });
    }

    /// <summary>Une un párrafo con el siguiente: queda el final de este último, con su revisión.</summary>
    private static Document Join(Document document, BlockPath path, BlockPath next)
    {
        var mark = document.ParagraphAt(next).MarkRevision;
        var joined = document.Delete(new TextPosition(path, document.ParagraphAt(path).PlainText.Length), new TextPosition(next, 0)).Document;
        return joined.BlockAt(path) is Paragraph merged && !Equals(merged.MarkRevision, mark) ? joined.ReplaceAt(path, merged with { MarkRevision = mark }) : joined;
    }

    /// <summary>El párrafo que sigue en el mismo contenedor, o <c>null</c>.</summary>
    private static BlockPath? NextSibling(Document document, BlockPath path)
    {
        var container = document.ContainerOf(path);
        return path.Index + 1 < container.Length && container[path.Index + 1] is Paragraph ? path.WithIndex(path.Index + 1) : null;
    }

    /// <summary>Acepta o rechaza el final de un párrafo: queda como estaba o se une con el siguiente.</summary>
    private static Document ResolveMark(Document document, BlockPath path, bool accept)
    {
        if (document.BlockAt(path) is not Paragraph { MarkRevision: { } mark } paragraph)
        {
            return document;
        }

        var join = (mark.Kind == Wrapper.Deletion) == accept;
        return join && NextSibling(document, path) is { } next
            ? Join(document, path, next)
            : document.ReplaceAt(path, paragraph with { MarkRevision = null });
    }

    /// <summary>
    /// Borra con control de cambios: lo insertado por el mismo autor se quita de verdad y lo demás queda marcado
    /// como eliminado. Los finales de párrafo no se borran. Devuelve dónde queda <paramref name="to"/>.
    /// </summary>
    public static (Document Document, TextPosition End) TrackDelete(this Document document, TextPosition from, TextPosition to, Wrapper revision)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        var before = document.BlockAt(to.Paragraph).PlainText.Length;
        var revised = document.Revise(from, to, inline =>
        {
            if (Find(inline.Wrapper, Wrapper.Deletion) is not null)
            {
                return inline;
            }

            return Find(inline.Wrapper, Wrapper.Insertion) is { } inserted && inserted.Author == revision.Author && inserted.Origin is null
                ? null
                : inline with { Wrapper = revision with { Outer = inline.Wrapper } };
        });
        revised = revised.ReviseMarks(from, to, mark => mark?.Kind == Wrapper.Deletion || (mark is { Kind: Wrapper.Insertion, Origin: null } && mark.Author == revision.Author) ? mark : revision);
        return (revised, to with { Offset = to.Offset - (before - revised.BlockAt(to.Paragraph).PlainText.Length) });
    }

    /// <summary>
    /// Acepta o rechaza los cambios entre dos posiciones. Aceptar deja lo insertado como texto normal y quita lo
    /// eliminado; rechazar hace lo contrario.
    /// </summary>
    public static Document ResolveRevisions(this Document document, TextPosition from, TextPosition to, bool accept)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        document = document.Revise(from, to, inline => Resolve(inline, accept));
        if (from.Paragraph.SameContainer(to.Paragraph))
        {
            // El formato de un párrafo se resuelve si la selección lo abarca entero, o si es el cambio del cursor.
            for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
            {
                var path = from.Paragraph.WithIndex(i);
                if (document.BlockAt(path) is Paragraph { FormatChange: not null } formatted
                    && (i > from.Paragraph.Index || from.Offset == 0) && (i < to.Paragraph.Index || to.Offset >= formatted.PlainText.Length))
                {
                    document = ResolveParagraphFormat(document, path, accept);
                }
            }

            // De atrás adelante: unir un párrafo no mueve los de antes.
            for (var i = to.Paragraph.Index - 1; i >= from.Paragraph.Index; i--)
            {
                document = ResolveMark(document, from.Paragraph.WithIndex(i), accept);
            }
        }

        return document;
    }

    /// <summary>
    /// Marca como cambio de formato de <paramref name="revision"/> lo que cambió de formato entre
    /// <paramref name="before"/> y este documento, entre dos posiciones (el texto es el mismo en los dos). Un texto que
    /// ya tenía un cambio de formato lo conserva, con el formato de antes del primero; si vuelve a él, deja de haber cambio.
    /// Lo insertado con control de cambios no lleva cambio de formato: ya es nuevo.
    /// </summary>
    public static Document MarkFormatChanges(this Document document, Document before, TextPosition from, TextPosition to, Wrapper revision)
    {
        ArgumentNullException.ThrowIfNull(before);
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (!from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is not Paragraph paragraph || before.BlockAt(path) is not Paragraph old || old.PlainText != paragraph.PlainText)
            {
                continue;
            }

            var runs = new List<(int Start, TextRun Run)>();
            var at = 0;
            foreach (var inline in old.Inlines)
            {
                if (inline is TextRun oldRun)
                {
                    runs.Add((at, oldRun));
                }

                at += inline.PlainText.Length;
            }

            var changed = false;
            var inlines = paragraph.Inlines.ToBuilder();
            at = 0;
            for (var k = 0; k < inlines.Count; k++)
            {
                var length = inlines[k].PlainText.Length;
                if (inlines[k] is TextRun run && length > 0 && Find(run.Wrapper, Wrapper.Insertion) is null
                    && runs.LastOrDefault(r => r.Start <= at && at < r.Start + r.Run.Text.Length).Run is { } was && was.Format != run.Format)
                {
                    var original = was.FormatChange?.Previous ?? was.Format;
                    var change = run.Format == original ? null : was.FormatChange ?? new FormatRevision(was.Format) { Author = revision.Author, Date = revision.Date };
                    if (!Equals(change, run.FormatChange))
                    {
                        inlines[k] = run with { FormatChange = change };
                        changed = true;
                    }
                }

                at += length;
            }

            if (changed)
            {
                document = document.ReplaceAt(path, paragraph with { Inlines = inlines.ToImmutable() });
            }
        }

        return document;
    }

    /// <summary>
    /// Marca como cambio de formato de párrafo de <paramref name="revision"/> los párrafos entre dos posiciones cuyo estilo
    /// o formato cambió entre <paramref name="before"/> y este documento. Un párrafo que ya tenía un cambio conserva el
    /// formato de antes del primero; si vuelve a él, deja de haber cambio.
    /// </summary>
    public static Document MarkParagraphChanges(this Document document, Document before, TextPosition from, TextPosition to, Wrapper revision)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(revision);
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (!from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is not Paragraph paragraph || before.BlockAt(path) is not Paragraph old || old.Formatting.SameAs(paragraph.Formatting))
            {
                continue;
            }

            var original = old.FormatChange ?? old.Formatting with { Author = revision.Author, Date = revision.Date };
            var change = original.SameAs(paragraph.Formatting) ? null : original;
            if (!Equals(change, paragraph.FormatChange))
            {
                document = document.ReplaceAt(path, paragraph with { FormatChange = change });
            }
        }

        return document;
    }

    /// <summary>Acepta o rechaza el cambio de formato de un párrafo: se queda el nuevo o vuelve el de antes.</summary>
    private static Document ResolveParagraphFormat(Document document, BlockPath path, bool accept) =>
        document.BlockAt(path) is Paragraph { FormatChange: { } change } paragraph
            ? document.ReplaceAt(path, accept ? paragraph with { FormatChange = null } : paragraph.WithFormatting(change) with { FormatChange = null })
            : document;

    /// <summary>Acepta o rechaza todos los cambios del documento.</summary>
    public static Document ResolveAllRevisions(this Document document, bool accept)
    {
        // De atrás adelante: al quitar una forma, las rutas de su texto dejan de existir, y ya se pasó por ellas.
        foreach (var path in document.AllParagraphs().Reverse().ToList())
        {
            var paragraph = document.ParagraphAt(path);
            if (paragraph.Inlines.Any(i => RevisionOf(i.Wrapper) is not null || i is TextRun { FormatChange: not null }))
            {
                document = document.ReplaceAt(path, Rewrite(paragraph, 0, int.MaxValue, inline => Resolve(inline, accept)));
            }
        }

        foreach (var path in document.AllParagraphs().ToList())
        {
            document = ResolveParagraphFormat(document, path, accept);
        }

        // De atrás adelante: unir un párrafo solo mueve los que van después.
        foreach (var path in document.AllParagraphs().Reverse().ToList())
        {
            document = ResolveMark(document, path, accept);
        }

        return document;
    }

    /// <summary>Cambios del documento en orden de lectura: cada tramo seguido con la misma revisión.</summary>
    public static IEnumerable<(Wrapper Revision, TextPosition From, TextPosition To)> Revisions(this Document document)
    {
        foreach (var path in document.AllParagraphs(BlockFacts.HasRevisions))
        {
            var position = 0;
            (Wrapper Revision, int Start)? open = null;
            foreach (var inline in document.ParagraphAt(path).Inlines)
            {
                var revision = RevisionOf(inline.Wrapper)
                    ?? (inline is TextRun { FormatChange: { } format } ? new Wrapper(Wrapper.Formatting) { Author = format.Author, Date = format.Date } : null);
                if (open is { } current && !Equals(current.Revision, revision))
                {
                    yield return (current.Revision, new TextPosition(path, current.Start), new TextPosition(path, position));
                    open = null;
                }

                if (revision is not null && open is null)
                {
                    open = (revision, position);
                }

                position += inline.PlainText.Length;
            }

            if (open is { } last)
            {
                yield return (last.Revision, new TextPosition(path, last.Start), new TextPosition(path, position));
            }

            if (document.ParagraphAt(path).FormatChange is { } change)
            {
                yield return (new Wrapper(Wrapper.Formatting) { Author = change.Author, Date = change.Date }, new TextPosition(path, 0), new TextPosition(path, position));
            }

            if (document.ParagraphAt(path).MarkRevision is { } mark && NextSibling(document, path) is { } next)
            {
                yield return (mark, new TextPosition(path, position), new TextPosition(next, 0));
            }
        }
    }

    private static Inline? Resolve(Inline inline, bool accept)
    {
        if (inline is TextRun { FormatChange: { } format } run)
        {
            inline = accept ? run with { FormatChange = null } : run with { Format = format.Previous, FormatChange = null };
        }

        if (Find(inline.Wrapper, Wrapper.Deletion) is { } deleted)
        {
            return accept ? null : inline with { Wrapper = Without(inline.Wrapper, deleted) };
        }

        if (Find(inline.Wrapper, Wrapper.Insertion) is { } inserted)
        {
            return accept ? inline with { Wrapper = Without(inline.Wrapper, inserted) } : null;
        }

        return inline;
    }

    /// <summary>Aplica <paramref name="change"/> a cada elemento entre dos posiciones del mismo contenedor.</summary>
    private static Document Revise(this Document document, TextPosition from, TextPosition to, Func<Inline, Inline?> change)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (from == to || !from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is Paragraph paragraph)
            {
                var (start, end) = (i == from.Paragraph.Index ? from.Offset : 0, i == to.Paragraph.Index ? to.Offset : paragraph.PlainText.Length);
                document = document.ReplaceAt(path, Rewrite(paragraph, start, end, change));
            }
        }

        return document;
    }

    private static Wrapper? Find(Wrapper? wrapper, string kind)
    {
        for (; wrapper is not null; wrapper = wrapper.Outer)
        {
            if (wrapper.Kind == kind)
            {
                return wrapper;
            }
        }

        return null;
    }

    /// <summary>La cadena sin <paramref name="target"/>; los envoltorios de dentro conservan su origen.</summary>
    private static Wrapper? Without(Wrapper? chain, Wrapper target) =>
        chain is null ? null
        : ReferenceEquals(chain, target) ? chain.Outer
        : chain with { Outer = Without(chain.Outer, target) };

    /// <summary>La cadena sin ningún envoltorio de la clase <paramref name="kind"/>.</summary>
    private static Wrapper? Strip(Wrapper? chain, string kind) =>
        Find(chain, kind) is { } found ? Strip(Without(chain, found), kind) : chain;
}
