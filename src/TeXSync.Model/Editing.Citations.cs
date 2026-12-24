using System.Collections.Immutable;

namespace TeXSync.Model;

// Citas y bibliografía: insertar, cambiar las obras y el estilo. Tras cada cambio se recomponen todas.
public static partial class Editing
{
    /// <summary>Inserta una cita en el cursor, ya compuesta, y devuelve dónde sigue el cursor.</summary>
    public static (Document Document, TextPosition Caret) InsertCitation(this Document document, TextPosition at, CitationRequest request)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(request);
        var (inserted, _) = document.InsertInline(at, new TextRun("?") { Field = request.Field });
        var updated = Fields.UpdateCitations(inserted);
        var length = updated.ParagraphAt(at.Paragraph).PlainText.Length - document.ParagraphAt(at.Paragraph).PlainText.Length;
        return (updated, at with { Offset = at.Offset + Math.Max(0, length) });
    }

    /// <summary>
    /// Inserta la bibliografía en el cursor del cuerpo: un título y las obras citadas (todas, si aún no hay citas). Si
    /// el documento ya tiene una, no pone otra.
    /// </summary>
    public static (Document Document, TextPosition After) InsertBibliography(this Document document, TextPosition at, string title = "Referencias")
    {
        ArgumentNullException.ThrowIfNull(document);
        if (at.Paragraph.Steps.Length != 1 || document.Blocks[at.Paragraph.Index] is not Paragraph paragraph || document.HasBibliography())
        {
            return (document, at);
        }

        var index = at.Paragraph.Index;
        if (at.Offset > 0 && paragraph.PlainText.Length > 0)
        {
            if (at.Offset < paragraph.PlainText.Length)
            {
                (document, _) = document.SplitParagraph(at);
            }

            index++;
        }

        var style = document.Styles.Paragraphs.ContainsKey("Heading1") ? "Heading1" : null;
        var heading = new Paragraph(style, [new TextRun(title)]) { Field = FieldCode.Bibliography, Unlisted = true };
        var placeholder = new Paragraph(Fields.BibliographyStyle, [new TextRun(string.Empty)]) { Field = FieldCode.Bibliography };
        var blocks = document.Blocks.Insert(index, placeholder).Insert(index, heading);
        var count = blocks.Length;
        if (index + 2 >= blocks.Length)
        {
            blocks = blocks.Add(new Paragraph(null, [new TextRun(string.Empty)]));
            count = blocks.Length;
        }

        var updated = Fields.UpdateCitations(document with { Blocks = blocks });
        return (updated, new TextPosition(BlockPath.Top(index + 2 + updated.Blocks.Length - count), 0));
    }

    /// <summary>El documento tiene una bibliografía que se compone sola.</summary>
    public static bool HasBibliography(this Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.Blocks.Any(b => FieldCode.Parse(b.Field) is { Name: FieldCode.Bibliography });
    }

    /// <summary>Cambia las obras del documento (añadir, corregir o quitar fuentes) y recompone citas y bibliografía.</summary>
    public static Document WithWorks(this Document document, ImmutableArray<Work> works)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Fields.UpdateCitations(document with { Works = works });
    }

    /// <summary>Cambia el estilo y recompone todas las citas y la bibliografía.</summary>
    public static Document WithCitationStyle(this Document document, CitationStyle style)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.CitationStyle == style ? document : Fields.UpdateCitations(document with { CitationStyle = style });
    }
}
