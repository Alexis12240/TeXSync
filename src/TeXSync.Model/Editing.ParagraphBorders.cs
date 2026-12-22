namespace TeXSync.Model;

// Sombreado y bordes de párrafo: los botones Sombreado y Bordes del grupo Párrafo de Word.
public static partial class Editing
{
    /// <summary>
    /// Bordes de los párrafos entre dos posiciones. Los seguidos con los mismos bordes van en un solo marco, así que
    /// «Bordes externos» rodea toda la selección y «Todos los bordes» añade una raya entre párrafo y párrafo.
    /// </summary>
    public static Document SetParagraphBorders(this Document document, TextPosition from, TextPosition to, BorderPreset preset, Border? border = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        var line = border ?? DefaultBorder;
        var none = new Border(BorderStyle.None, 0);
        return document.ChangeParagraphs(from, to, paragraph =>
        {
            var own = paragraph.Format.Borders ?? default;
            BorderSet? borders = preset switch
            {
                // Sin borde: se quitan los propios y, si el estilo trae, se anulan.
                BorderPreset.None => document.Styles.Resolve(paragraph.StyleId).Borders.IsEmpty ? null : new BorderSet(none, none, none, none, none),
                BorderPreset.All => new BorderSet(line, line, line, line, line),
                BorderPreset.Outside => own with { Top = line, Bottom = line, Left = line, Right = line },
                BorderPreset.Inside or BorderPreset.InsideHorizontal => own with { InsideHorizontal = line },
                BorderPreset.Top => own with { Top = line },
                BorderPreset.Bottom => own with { Bottom = line },
                BorderPreset.Left => own with { Left = line },
                BorderPreset.Right => own with { Right = line },
                _ => paragraph.Format.Borders,
            };
            return paragraph with { Format = paragraph.Format with { Borders = borders } };
        });
    }

    /// <summary>Sombreado de los párrafos entre dos posiciones; <c>null</c> lo quita (también el que trae el estilo).</summary>
    public static Document SetParagraphShading(this Document document, TextPosition from, TextPosition to, string? color)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.ChangeParagraphs(from, to, paragraph => paragraph with
        {
            Format = paragraph.Format with
            {
                Shading = color ?? (document.Styles.Resolve(paragraph.StyleId).Shading is null ? null : ParagraphFormat.NoShading),
            },
        });
    }
}
