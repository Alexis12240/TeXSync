namespace TeXSync.Model;

/// <summary>Tabla de contenido: insertarla en el cursor, como Referencias › Tabla de contenido de Word.</summary>
public static partial class Editing
{
    /// <summary>La instrucción de la tabla automática de Word: títulos 1 a 3, con vínculos y sin números en la web.</summary>
    public const string DefaultContents = "TOC \\o \"1-3\" \\h \\z \\u";

    /// <summary>
    /// Inserta una tabla de contenido (su título; las entradas las calcula <see cref="Fields.Update"/>) en el párrafo del
    /// cursor: antes de él si el cursor está al principio, en su lugar si está vacío y, si no, partiéndolo. Solo en el
    /// cuerpo, no en una tabla. Devuelve también la posición de después de la tabla.
    /// </summary>
    /// <param name="levels">Niveles de título que recoge (1 a 9); 3 es la tabla automática de Word.</param>
    public static (Document Document, TextPosition After) InsertContents(this Document document, TextPosition at, string title = "Contenido", int levels = 3)
    {
        return document.InsertList(at, title, ContentsField(levels));
    }

    /// <summary>Inserta la tabla de las leyendas de una clase (Figura, Tabla...), como Insertar Tabla de ilustraciones de Word.</summary>
    /// <param name="label">La palabra de las leyendas, que es el nombre de su secuencia.</param>
    public static (Document Document, TextPosition After) InsertCaptionList(this Document document, TextPosition at, string label, string title) =>
        document.InsertList(at, title, $"TOC \\h \\z \\c \"{label}\"");

    /// <summary>Inserta el índice alfabético, como Insertar índice de Word.</summary>
    public static (Document Document, TextPosition After) InsertIndex(this Document document, TextPosition at, string title = "Índice alfabético") =>
        document.InsertList(at, title, "INDEX \\c \"1\"");

    /// <summary>
    /// Marca una entrada del índice alfabético después de <paramref name="at"/>. Con <paramref name="everywhere"/>, en su lugar,
    /// tras la primera vez que sale ese texto en cada párrafo, como Marcar todas de Word.
    /// </summary>
    public static Document MarkIndexEntry(this Document document, TextPosition at, IndexEntry entry, string? everywhere = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(everywhere))
        {
            return document.InsertInline(at, entry).Document;
        }

        foreach (var path in document.Paragraphs().ToList())
        {
            var paragraph = document.ParagraphAt(path);
            var found = paragraph.Field is null ? paragraph.PlainText.IndexOf(everywhere, StringComparison.Ordinal) : -1;
            if (found >= 0 && !paragraph.Inlines.Any(i => i is IndexEntry own && own.Fingerprint == entry.Fingerprint))
            {
                document = document.InsertInline(new TextPosition(path, found + everywhere.Length), entry).Document;
            }
        }

        return document;
    }

    /// <summary>Inserta el título de una lista; sus entradas las calcula <see cref="Fields.Update"/>.</summary>
    private static (Document Document, TextPosition After) InsertList(this Document document, TextPosition at, string title, string field)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (at.Paragraph.Steps.Length != 1 || document.Blocks[at.Paragraph.Index] is not Paragraph paragraph)
        {
            return (document, at);
        }

        var index = at.Paragraph.Index;
        var length = paragraph.PlainText.Length;
        if (at.Offset > 0 && length > 0)
        {
            if (at.Offset < length)
            {
                (document, _) = document.SplitParagraph(at);
            }

            index++;
        }

        var heading = new Paragraph(Fields.ContentsHeading, [new TextRun(title)]) { Field = field };
        var blocks = document.Blocks.Insert(index, heading);

        // Siempre queda un párrafo después, para seguir escribiendo.
        if (index + 1 >= blocks.Length)
        {
            blocks = blocks.Add(new Paragraph(null, [new TextRun(string.Empty)]));
        }

        return (document with { Blocks = blocks }, new TextPosition(BlockPath.Top(index + 1), 0));
    }

    /// <summary>La instrucción de una tabla de contenido de los títulos 1 a <paramref name="levels"/>.</summary>
    public static string ContentsField(int levels) =>
        DefaultContents.Replace("\"1-3\"", $"\"1-{Math.Clamp(levels, 1, 9).ToString(System.Globalization.CultureInfo.InvariantCulture)}\"", StringComparison.Ordinal);

    /// <summary>
    /// Cambia cuántos niveles de título recogen las tablas de contenido del documento (no las de ilustraciones): el
    /// modificador <c>\o</c> de su campo. Las entradas se recalculan al actualizarlas.
    /// </summary>
    public static Document SetContentsLevels(this Document document, int levels)
    {
        ArgumentNullException.ThrowIfNull(document);
        var outline = $"\\o \"1-{Math.Clamp(levels, 1, 9).ToString(System.Globalization.CultureInfo.InvariantCulture)}\"";
        for (var i = 0; i < document.Blocks.Length; i++)
        {
            if (document.Blocks[i] is Paragraph { Field: { } field } paragraph && field.TrimStart().StartsWith("TOC", StringComparison.OrdinalIgnoreCase) && !field.Contains("\\c", StringComparison.Ordinal))
            {
                var changed = System.Text.RegularExpressions.Regex.IsMatch(field, "\\\\o\\s*\"[^\"]*\"")
                    ? System.Text.RegularExpressions.Regex.Replace(field, "\\\\o\\s*\"[^\"]*\"", outline)
                    : field.TrimEnd() + " " + outline;
                if (changed != field)
                {
                    document = document with { Blocks = document.Blocks.SetItem(i, paragraph with { Field = changed }) };
                }
            }
        }

        return document;
    }
}
