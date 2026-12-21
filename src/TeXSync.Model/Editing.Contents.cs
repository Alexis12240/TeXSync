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
    public static (Document Document, TextPosition After) InsertContents(this Document document, TextPosition at, string title = "Contenido")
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

        var heading = new Paragraph(Fields.ContentsHeading, [new TextRun(title)]) { Field = DefaultContents };
        var blocks = document.Blocks.Insert(index, heading);

        // Siempre queda un párrafo después, para seguir escribiendo.
        if (index + 1 >= blocks.Length)
        {
            blocks = blocks.Add(new Paragraph(null, [new TextRun(string.Empty)]));
        }

        return (document with { Blocks = blocks }, new TextPosition(BlockPath.Top(index + 1), 0));
    }
}
