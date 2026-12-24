namespace TeXSync.Model;

/// <summary>Vínculos: ponerlos, cambiarlos, quitarlos y encontrar el que hay en una posición.</summary>
public static partial class Editing
{
    /// <summary>
    /// Convierte en vínculo el texto entre dos posiciones del mismo contenedor, párrafo a párrafo. Lo que ya era vínculo
    /// pasa a llevar a la nueva dirección.
    /// </summary>
    /// <param name="target">Dirección (<c>https://...</c>, <c>mailto:...</c>) o, con <c>#</c> delante, un marcador.</param>
    public static Document SetLink(this Document document, TextPosition from, TextPosition to, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        return document.Rewrap(from, to, wrapper => Outermost(WithoutLink(wrapper), new Wrapper(Wrapper.Link) { Target = target.Trim() }));
    }

    /// <summary>Quita los vínculos del texto entre dos posiciones; el texto se queda.</summary>
    public static Document RemoveLink(this Document document, TextPosition from, TextPosition to) =>
        document.Rewrap(from, to, WithoutLink);

    /// <summary>
    /// Vínculo en una posición: el tramo que ocupa y a dónde lleva. Cuenta el carácter de después y, al final de un
    /// vínculo, el de antes.
    /// </summary>
    public static (TextPosition From, TextPosition To, string Target)? LinkAt(this Document document, TextPosition at)
    {
        if (document.BlockAt(at.Paragraph) is not Paragraph paragraph)
        {
            return null;
        }

        // Elementos del párrafo con su posición.
        var spans = new List<(int Start, int End, Wrapper? Link)>(paragraph.Inlines.Length);
        var position = 0;
        foreach (var inline in paragraph.Inlines)
        {
            var length = inline.PlainText.Length;
            spans.Add((position, position + length, LinkIn(inline.Wrapper)));
            position += length;
        }

        var index = spans.FindIndex(s => s.Link is not null && s.Start <= at.Offset && at.Offset < s.End);
        if (index < 0)
        {
            index = spans.FindLastIndex(s => s.Link is not null && s.End == at.Offset && s.End > s.Start);
        }

        if (index < 0)
        {
            return null;
        }

        var link = spans[index].Link!;
        var (first, last) = (index, index);
        while (first > 0 && Equals(spans[first - 1].Link, link))
        {
            first--;
        }

        while (last + 1 < spans.Count && Equals(spans[last + 1].Link, link))
        {
            last++;
        }

        return (new TextPosition(at.Paragraph, spans[first].Start), new TextPosition(at.Paragraph, spans[last].End), link.Target ?? string.Empty);
    }

    /// <summary>El vínculo de la cadena de envoltorios, si hay uno.</summary>
    private static Wrapper? LinkIn(Wrapper? wrapper)
    {
        for (; wrapper is not null; wrapper = wrapper.Outer)
        {
            if (wrapper.Kind == Wrapper.Link)
            {
                return wrapper;
            }
        }

        return null;
    }

    /// <summary>La cadena sin sus vínculos.</summary>
    private static Wrapper? WithoutLink(Wrapper? wrapper) =>
        wrapper is null ? null
        : wrapper.Kind == Wrapper.Link ? WithoutLink(wrapper.Outer)
        : ReferenceEquals(WithoutLink(wrapper.Outer), wrapper.Outer) ? wrapper
        : wrapper with { Outer = WithoutLink(wrapper.Outer) };

    /// <summary>
    /// Pone <paramref name="outer"/> por fuera de toda la cadena: un vínculo envuelve, por ejemplo, a una inserción
    /// controlada, como hace Word.
    /// </summary>
    private static Wrapper Outermost(Wrapper? wrapper, Wrapper outer) =>
        wrapper is null ? outer : wrapper with { Outer = Outermost(wrapper.Outer, outer) };

    /// <summary>Cambia el envoltorio de lo que hay entre dos posiciones, párrafo a párrafo.</summary>
    private static Document Rewrap(this Document document, TextPosition from, TextPosition to, Func<Wrapper?, Wrapper?> change)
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
                if (end > start)
                {
                    document = document.ReplaceAt(path, Rewrite(paragraph, start, end, inline => inline with { Wrapper = change(inline.Wrapper) }));
                }
            }
        }

        return document;
    }
}
