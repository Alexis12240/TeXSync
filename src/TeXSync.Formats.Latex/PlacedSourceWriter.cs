using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Guarda una presentación con diseño que vino de un <c>.tex</c>: las diapositivas que no cambiaron se copian tal cual y las demás se
/// escriben de nuevo, con lo que les falte en el preámbulo.
/// </summary>
internal static class PlacedSourceWriter
{
    public static LatexExport Write(Document document, LatexSource source, string figureFolder, LatexPainter? painter)
    {
        var original = source.Original!;
        if (document.Blocks == original.Blocks)
        {
            return new LatexExport(source.Text, [], []);
        }

        var writer = new LatexWriter(document, figureFolder, painter) { Placing = source };
        var body = new StringBuilder();
        var written = new HashSet<int>();
        var blocks = source.Body.Blocks;
        for (var i = 0; i < document.Blocks.Length; i++)
        {
            var known = source.Find<SourceBlock>(document.Blocks[i]);
            if (known is not null && written.Add(known.Index))
            {
                body.Append(source.Text, known.Index == 0 ? source.Body.Start : blocks[known.Index - 1].End, known.Start - (known.Index == 0 ? source.Body.Start : blocks[known.Index - 1].End));
                if (IsSame(document, i, original, known.Index))
                {
                    body.Append(source.Text, known.Start, known.End - known.Start);
                    continue;
                }
            }
            else
            {
                body.Append(source.NewLine).Append(source.NewLine);
            }

            body.Append(writer.PlacedSlide(i).TrimEnd().ReplaceLineEndings(source.NewLine));
        }

        // Lo que había entre las diapositivas que se quitaron, si es algo más que espacio.
        foreach (var gone in blocks.Where(b => !written.Contains(b.Index)))
        {
            var from = gone.Index == 0 ? source.Body.Start : blocks[gone.Index - 1].End;
            body.Append(source.Text[from..gone.Start].Trim() is { Length: > 0 } between ? source.NewLine + between : string.Empty);
        }

        var begin = source.Text.LastIndexOf("\\begin{document}", source.Body.Start, StringComparison.Ordinal);
        var preamble = source.Text[..begin];
        var added = writer.PlacedNeeds(preamble);
        var tex = preamble + (added.Length > 0 ? (preamble.EndsWith('\n') ? string.Empty : source.NewLine) + added.ReplaceLineEndings(source.NewLine) : string.Empty)
            + source.Text[begin..source.Body.Start] + body + source.Text[blocks[^1].End..];
        return new LatexExport(tex, writer.Figures, writer.Warnings);
    }

    /// <summary>La diapositiva sigue como se leyó: los mismos objetos, notas y fondo.</summary>
    private static bool IsSame(Document document, int at, Document original, int before)
    {
        var (now, then) = ((Paragraph)document.Blocks[at], (Paragraph)original.Blocks[before]);
        var (sheet, own) = (document.PageOf(at).Slide, original.PageOf(before).Slide);
        return now.Notes == then.Notes && sheet?.Hidden == own?.Hidden && sheet?.Layout == own?.Layout
            && (now.Inlines == then.Inlines || (now.Inlines.Length == then.Inlines.Length && now.Inlines.Zip(then.Inlines).All(p => ReferenceEquals(p.First, p.Second) || OnlyRenumbered(p.First, p.Second))));
    }

    /// <summary>Solo cambió el número de la diapositiva, que en LaTeX sale solo.</summary>
    private static bool OnlyRenumbered(Inline now, Inline then) => now is PreservedInline { Shape: { Role: SlideRole.Footer } a } && then is PreservedInline { Shape: { Role: SlideRole.Footer } b }
        && a.Blocks.Length == b.Blocks.Length && a with { Blocks = b.Blocks } == b
        && a.Blocks.Zip(b.Blocks).All(p => p.First is Paragraph x && p.Second is Paragraph y && x.Inlines.All(i => i is PreservedInline { Kind: Slides.NumberField }) && y.Inlines.All(i => i is PreservedInline { Kind: Slides.NumberField }));
}
