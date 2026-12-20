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
        if (section is not { } index)
        {
            return (document with { Headers = document.Headers.With(slot, story) }, story);
        }

        var paragraph = (Paragraph)document.Blocks[index];
        var updated = paragraph.Section! with { Headers = paragraph.Section.Headers.With(slot, story) };
        return (document with { Blocks = document.Blocks.SetItem(index, paragraph with { Section = updated }) }, story);
    }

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
    public static Document SetTitlePage(this Document document, int? section, bool on)
    {
        if (section is not { } index)
        {
            return document with { Headers = document.Headers with { TitlePage = on } };
        }

        var paragraph = (Paragraph)document.Blocks[index];
        var updated = paragraph.Section! with { Headers = paragraph.Section.Headers with { TitlePage = on } };
        return document with { Blocks = document.Blocks.SetItem(index, paragraph with { Section = updated }) };
    }
}
