using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Marcas de formato, como Inicio › Mostrar todo (¶) de Word: un punto en cada espacio, una flecha en cada tabulación y
/// el calderón al final de cada párrafo. Solo se dibujan: no cambian el documento ni la maquetación.
/// </summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Clase de marca de formato.</summary>
    public enum FormattingMark
    {
        Space,
        Tab,
        Paragraph,
        LineBreak,
    }

    /// <summary>Dónde va cada marca de formato de una página: el tramo del carácter (o, al final, el sitio tras el texto).</summary>
    public IEnumerable<(Rect Box, FormattingMark Mark)> FormattingMarks(int page)
    {
        if (page >= Pages.Length)
        {
            yield break;
        }

        foreach (var line in PageLines(page))
        {
            if (Document.BlockAt(new BlockPath(line.Path)) is not Paragraph paragraph)
            {
                continue;
            }

            var text = paragraph.PlainText;
            for (var i = line.First; i < Math.Min(line.Last, text.Length); i++)
            {
                var mark = text[i] switch
                {
                    ' ' or '\u00A0' => FormattingMark.Space,
                    '\t' => FormattingMark.Tab,
                    '\n' or '\v' => FormattingMark.LineBreak,
                    _ => (FormattingMark?)null,
                };
                if (mark is { } found && line.BoundsOf(i, i + 1).FirstOrDefault() is { Width: > 0 } box)
                {
                    yield return (box, found);
                }
            }

            if (line.Last >= text.Length || (text.Length == 0 && line.First == 0))
            {
                var x = text.Length == 0 ? line.Bounds.Left : line.XOf(text.Length);
                yield return (new Rect(x + 1, line.Origin.Y, 0, line.Box.Height), FormattingMark.Paragraph);
            }
        }
    }
}
