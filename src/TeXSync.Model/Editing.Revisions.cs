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
        new(kind) { Author = author, Date = when.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) };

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
        });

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
        return (revised, to with { Offset = to.Offset - (before - revised.BlockAt(to.Paragraph).PlainText.Length) });
    }

    /// <summary>
    /// Acepta o rechaza los cambios entre dos posiciones. Aceptar deja lo insertado como texto normal y quita lo
    /// eliminado; rechazar hace lo contrario.
    /// </summary>
    public static Document ResolveRevisions(this Document document, TextPosition from, TextPosition to, bool accept) =>
        document.Revise(from, to, inline => Resolve(inline, accept));

    /// <summary>Acepta o rechaza todos los cambios del documento.</summary>
    public static Document ResolveAllRevisions(this Document document, bool accept)
    {
        foreach (var path in document.AllParagraphs().ToList())
        {
            var paragraph = document.ParagraphAt(path);
            if (paragraph.Inlines.Any(i => RevisionOf(i.Wrapper) is not null))
            {
                document = document.ReplaceAt(path, Rewrite(paragraph, 0, int.MaxValue, inline => Resolve(inline, accept)));
            }
        }

        return document;
    }

    /// <summary>Cambios del documento en orden de lectura: cada tramo seguido con la misma revisión.</summary>
    public static IEnumerable<(Wrapper Revision, TextPosition From, TextPosition To)> Revisions(this Document document)
    {
        foreach (var path in document.AllParagraphs())
        {
            var position = 0;
            (Wrapper Revision, int Start)? open = null;
            foreach (var inline in document.ParagraphAt(path).Inlines)
            {
                var revision = RevisionOf(inline.Wrapper);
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
        }
    }

    private static Inline? Resolve(Inline inline, bool accept)
    {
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
