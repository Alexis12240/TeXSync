using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Encabezados y pies: cada uno es una historia aparte que se edita con las mismas operaciones que el cuerpo.</summary>
public static partial class Editing
{
    /// <summary>
    /// Documento cuyo cuerpo es el encabezado o pie: con los mismos estilos y recursos, las ediciones del cuerpo
    /// valen para él. Su <see cref="Document.Source"/> es la de su parte: lo copiado de él solo conserva sus orígenes
    /// al pegarse en él. <see cref="WithStory"/> devuelve el resultado a su sitio.
    /// </summary>
    public static Document StoryDocument(this Document document, HeaderFooter story) =>
        document with { Blocks = story.Blocks, Page = null, Headers = HeaderSet.Empty, Source = story.Source };

    /// <summary>
    /// Sustituye un encabezado o pie (por identidad) en todas las secciones que lo usan por el cuerpo de
    /// <paramref name="edited"/>, y adopta sus estilos y recursos (listas o imágenes añadidas al editarlo).
    /// </summary>
    public static (Document Document, HeaderFooter Story) WithStory(this Document document, HeaderFooter story, Document edited)
    {
        var replacement = story with { Blocks = edited.Blocks };
        HeaderSet Swap(HeaderSet set)
        {
            foreach (var slot in Enum.GetValues<HeaderSlot>())
            {
                if (ReferenceEquals(set[slot], story))
                {
                    set = set.With(slot, replacement);
                }
            }

            return set;
        }

        var blocks = document.Blocks;
        for (var i = 0; i < blocks.Length; i++)
        {
            if (blocks[i] is Paragraph { Section: { } section } paragraph && Swap(section.Headers) is var headers && headers != section.Headers)
            {
                blocks = blocks.SetItem(i, paragraph with { Section = section with { Headers = headers } });
            }
        }

        return (document with { Blocks = blocks, Headers = Swap(document.Headers), Styles = edited.Styles, Resources = edited.Resources }, replacement);
    }

    /// <summary>
    /// Pone un encabezado o pie en una sección: la que termina en el párrafo <paramref name="section"/> o, con
    /// <c>null</c>, la última. Como en Word, uno nuevo empieza con un párrafo vacío del estilo Encabezado o Pie de página.
    /// </summary>
    public static (Document Document, HeaderFooter Story) AddStory(this Document document, int? section, HeaderSlot slot)
    {
        var footer = slot is HeaderSlot.Footer or HeaderSlot.FirstFooter or HeaderSlot.EvenFooter;
        // El nombre interno de los estilos integrados de Word es siempre el inglés ("header", "footer"), aunque el id cambie con el idioma.
        var style = document.Styles.Paragraphs.Values.FirstOrDefault(s => string.Equals(s.Name, footer ? "footer" : "header", StringComparison.OrdinalIgnoreCase))?.Id;
        var story = new HeaderFooter([new Paragraph(style, [])]);
        return (document.WithHeaders(section, document.HeadersOf(section).With(slot, story)), story);
    }

    /// <summary>
    /// Lo que una sección muestra en una posición si la hereda: lo de la sección anterior más cercana que la define.
    /// <c>null</c> si no hay sección anterior o ninguna la define.
    /// </summary>
    public static HeaderFooter? InheritedStory(this Document document, int? section, HeaderSlot slot) =>
        document.SectionHeaders().TakeWhile(s => s.Section != section).Select(s => s.Headers[slot]).LastOrDefault(s => s is not null);

    /// <summary>La sección no es la primera, así que puede vincularse a la anterior.</summary>
    public static bool HasPreviousSection(this Document document, int? section) => document.SectionHeaders().First().Section != section;

    /// <summary>
    /// La posición está vinculada a la sección anterior: no la define o muestra el mismo encabezado o pie que ella.
    /// </summary>
    public static bool IsLinkedToPrevious(this Document document, int? section, HeaderSlot slot) =>
        document.HasPreviousSection(section)
        && (document.HeadersOf(section)[slot] is not { } own || ReferenceEquals(own, document.InheritedStory(section, slot)));

    /// <summary>
    /// Vincular al anterior. Al desvincular, la sección se queda con una copia de lo que mostraba, que ya se edita
    /// aparte; al vincular, pierde lo suyo y vuelve a mostrar lo de la anterior.
    /// </summary>
    public static Document SetLinkedToPrevious(this Document document, int? section, HeaderSlot slot, bool linked)
    {
        if (!document.HasPreviousSection(section) || document.IsLinkedToPrevious(section, slot) == linked)
        {
            return document;
        }

        if (linked)
        {
            return document.WithHeaders(section, document.HeadersOf(section).With(slot, null));
        }

        // La copia es otro objeto con la misma instantánea: el formato le da una parte propia.
        return document.InheritedStory(section, slot) is { } shown
            ? document.WithHeaders(section, document.HeadersOf(section).With(slot, shown with { }))
            : document.AddStory(section, slot).Document;
    }

    /// <summary>
    /// Quita el encabezado o pie que se ve en una posición: el de la sección que lo define, con lo que también
    /// desaparece de las que lo heredan. Si una anterior tiene otro, queda uno vacío para no volver a mostrarlo.
    /// </summary>
    public static Document RemoveStory(this Document document, int? section, HeaderSlot slot)
    {
        var shown = document.HeadersOf(section)[slot] ?? document.InheritedStory(section, slot);
        if (shown is null)
        {
            return document;
        }

        HeaderFooter? blank = null;
        foreach (var owner in document.SectionHeaders().Where(s => ReferenceEquals(s.Headers[slot], shown)).Select(s => s.Section).ToList())
        {
            if (document.InheritedStory(owner, slot) is { } inherited && !ReferenceEquals(inherited, blank))
            {
                (document, blank) = document.AddStory(owner, slot);
            }
            else
            {
                document = document.WithHeaders(owner, document.HeadersOf(owner).With(slot, null));
            }
        }

        return document;
    }

    /// <summary>Encabezados y pies propios de una sección (<c>null</c>, la última).</summary>
    public static HeaderSet HeadersOf(this Document document, int? section) =>
        section is { } index && document.Blocks[index] is Paragraph { Section: { } closing } ? closing.Headers : document.Headers;

    /// <summary>La página de una sección (<c>null</c>, la última).</summary>
    public static PageSetup PageOf(this Document document, int? section) =>
        (section is { } index && document.Blocks[index] is Paragraph { Section: { } closing } ? closing.Page : null) ?? document.Page ?? PageSetup.Default;

    /// <summary>Formato de los números de página de una sección (<c>null</c>, la última).</summary>
    public static Document SetPageNumbering(this Document document, int? section, PageNumbering numbering) =>
        document.WithPage(section, document.PageOf(section) with { Numbering = numbering });

    internal static Document WithPage(this Document document, int? section, PageSetup page)
    {
        return section is { } index && document.Blocks[index] is Paragraph { Section: { } closing } paragraph
            ? document.ReplaceBlock(index, paragraph with { Section = closing with { Page = page } })
            : document with { Page = page };
    }

    private static Document WithHeaders(this Document document, int? section, HeaderSet headers) =>
        section is { } index && document.Blocks[index] is Paragraph { Section: { } closing } paragraph
            ? document.ReplaceBlock(index, paragraph with { Section = closing with { Headers = headers } })
            : document with { Headers = headers };

    /// <summary>Encabezados y pies de cada sección, en orden: el párrafo que la cierra (<c>null</c> la última) y su conjunto.</summary>
    public static IEnumerable<(int? Section, HeaderSet Headers)> SectionHeaders(this Document document)
    {
        for (var i = 0; i < document.Blocks.Length; i++)
        {
            if (document.Blocks[i] is Paragraph { Section: { } section })
            {
                yield return (i, section.Headers);
            }
        }

        yield return (null, document.Headers);
    }

    /// <summary>Activa o desactiva Primera página diferente en una sección (<c>null</c>, la última).</summary>
    public static Document SetTitlePage(this Document document, int? section, bool on) =>
        document.WithHeaders(section, document.HeadersOf(section) with { TitlePage = on });
}
