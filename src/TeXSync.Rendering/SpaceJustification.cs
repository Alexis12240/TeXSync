using Avalonia.Media.TextFormatting;

namespace TeXSync.Rendering;

/// <summary>
/// Estira una línea hasta un ancho abriendo solo sus espacios, como Word y LaTeX, o la encoge cerrándolos. La de Avalonia reparte el hueco entre
/// todos los sitios por donde se puede cortar, también detrás de un guion o de una barra: «Hidro- boil», «km/ h».
/// </summary>
internal sealed class SpaceJustification(double width) : JustificationProperties
{
    public override double Width => width;

    public override void Justify(TextLine textLine)
    {
        var spaces = new List<(ShapedTextRun Run, int Glyph)>();
        var position = 0;
        var (trailing, blank) = Trailing(textLine);
        var end = textLine.Length - trailing;
        foreach (var run in textLine.TextRuns)
        {
            if (run is ShapedTextRun { ShapedBuffer: var buffer } shaped)
            {
                var text = shaped.Text.Span;
                var first = buffer.Length == 0 ? 0 : Math.Min(buffer[0].GlyphCluster, buffer[buffer.Length - 1].GlyphCluster);
                for (var i = 0; i < buffer.Length; i++)
                {
                    var at = buffer[i].GlyphCluster - first;
                    if (at < text.Length && text[at] == ' ' && position + at < end)
                    {
                        spaces.Add((shaped, i));
                    }
                }
            }
            else if (run is ITab { IsTab: true })
            {
                spaces.Clear(); // Lo que va antes de una tabulación se queda donde está.
            }

            position += run.Length;
        }

        var room = width - (textLine.WidthIncludingTrailingWhitespace - blank);
        if (spaces.Count == 0 || room == 0 || !double.IsFinite(room))
        {
            return;
        }

        foreach (var (run, i) in spaces)
        {
            var glyph = run.ShapedBuffer[i];
            run.ShapedBuffer[i] = new GlyphInfo(glyph.GlyphIndex, glyph.GlyphCluster, glyph.GlyphAdvance + (room / spaces.Count), glyph.GlyphOffset);
        }

        foreach (var run in spaces.Select(s => s.Run).Distinct())
        {
            run.GlyphRun.GlyphInfos = run.ShapedBuffer;
        }
    }

    /// <summary>
    /// Los espacios con los que acaba la línea y lo que miden. Avalonia cuenta también los de delante de una fórmula o de un dibujo que la
    /// cierre, y la línea se pasaría del margen.
    /// </summary>
    private static (int Length, double Width) Trailing(TextLine line)
    {
        var (length, blank) = (0, 0.0);
        foreach (var run in line.TextRuns.Reverse())
        {
            if (run is ShapedTextRun shaped)
            {
                if (!shaped.Text.Span.IsWhiteSpace())
                {
                    break;
                }

                blank += shaped.Size.Width;
            }
            else if (run is DrawableTextRun)
            {
                return (length, blank);
            }

            length += run.Length;
        }

        return (line.TrailingWhitespaceLength, line.WidthIncludingTrailingWhitespace - line.Width);
    }
}

/// <summary>Un hueco de la línea que puede ser una tabulación.</summary>
internal interface ITab
{
    bool IsTab { get; }
}
