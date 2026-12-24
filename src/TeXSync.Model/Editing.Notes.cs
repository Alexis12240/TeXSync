using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Notas al pie y al final: insertarlas y editar su texto. El texto de una nota se edita como un documento propio
/// (<see cref="NoteDocument"/>), con las mismas operaciones que el cuerpo, y <see cref="WithNote"/> lo devuelve a su
/// llamada.
/// </summary>
public static partial class Editing
{
    /// <summary>Estilo del texto de las notas al pie de Word.</summary>
    public const string FootnoteTextStyle = "FootnoteText";

    /// <summary>Estilo del texto de las notas al final de Word.</summary>
    public const string EndnoteTextStyle = "EndnoteText";

    /// <summary>
    /// El texto de una nota como documento, con los estilos y recursos del documento entero y la instantánea de su parte:
    /// así, al pegar, solo conserva orígenes lo que viene de la misma nota.
    /// </summary>
    public static Document NoteDocument(this Document document, Note note)
    {
        ArgumentNullException.ThrowIfNull(note);
        return document with { Blocks = note.Blocks.IsEmpty ? [new Paragraph(StyleOf(document, note), [new TextRun(string.Empty)])] : note.Blocks, Page = null, Headers = HeaderSet.Empty, Source = note.Source };
    }

    /// <summary>
    /// Pone el cuerpo de <paramref name="edited"/> como texto de la nota (buscada por identidad) y adopta sus estilos
    /// y recursos. Devuelve también la nota nueva, para seguir editándola.
    /// </summary>
    public static (Document Document, Note Note) WithNote(this Document document, Note note, Document edited)
    {
        ArgumentNullException.ThrowIfNull(edited);
        var replacement = note with { Blocks = edited.Blocks };
        foreach (var path in document.Paragraphs())
        {
            var paragraph = document.ParagraphAt(path);
            var index = paragraph.Inlines.IndexOf(note, ReferenceEqualityComparer.Instance);
            if (index >= 0)
            {
                var changed = document.ReplaceAt(path, paragraph.ReplaceInline(index, replacement));
                return (changed with { Styles = edited.Styles, Resources = edited.Resources }, replacement);
            }
        }

        throw new ArgumentException("La nota no está en el documento.", nameof(note));
    }

    /// <summary>
    /// Inserta una nota nueva en una posición, con un párrafo vacío en el estilo del texto de las notas. Devuelve la
    /// nota, para escribir en ella.
    /// </summary>
    /// <param name="atEnd">Nota al final del documento; si no, al pie de la página.</param>
    public static (Document Document, Note Note) InsertNote(this Document document, TextPosition at, bool atEnd)
    {
        var note = new Note([], atEnd);
        note = note with { Blocks = [new Paragraph(StyleOf(document, note), [new TextRun(string.Empty)])] };
        var (inserted, _) = document.InsertInline(at, note);
        return (inserted, note);
    }

    /// <summary>Numeración de las notas al pie o al final de todas las secciones o de una sola.</summary>
    /// <param name="section">El párrafo que cierra la sección (<c>null</c>, la última), si no es para todo el documento.</param>
    public static Document SetNoteNumbering(this Document document, bool atEnd, NoteNumbering numbering, bool everywhere, int? section = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var each in everywhere ? document.SectionHeaders().Select(s => s.Section).ToList() : [section])
        {
            var page = document.PageOf(each);
            page = atEnd ? page with { Endnotes = numbering } : page with { Footnotes = numbering };
            document = page == document.PageOf(each) ? document : document.WithPage(each, page);
        }

        return document;
    }

    /// <summary>Notas del documento en el orden en que se numeran, con la posición de su llamada.</summary>
    public static IEnumerable<(Note Note, TextPosition At)> Notes(this Document document)
    {
        foreach (var path in document.Paragraphs())
        {
            var offset = 0;
            foreach (var inline in document.ParagraphAt(path).Inlines)
            {
                if (inline is Note note)
                {
                    yield return (note, new TextPosition(path, offset));
                }

                offset += inline.PlainText.Length;
            }
        }
    }

    /// <summary>El estilo del texto de las notas si el documento lo tiene; si no, el párrafo normal.</summary>
    private static string? StyleOf(Document document, Note note)
    {
        var style = note.AtEnd ? EndnoteTextStyle : FootnoteTextStyle;
        return document.Styles.Paragraphs.ContainsKey(style) ? style : null;
    }
}
