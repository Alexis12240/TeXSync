using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// En LaTeX una ecuación de bloque va en medio de su párrafo. Word solo la pone en su renglón si no hay más texto en el párrafo, y
/// si la separa estira el renglón anterior como si no acabara ahí: al pasar a Word, cada trozo va en su propio párrafo.
/// </summary>
internal static class DisplayEquations
{
    public static Document Apart(Document document) =>
        document with { Blocks = [.. document.Blocks.SelectMany(IEnumerable<Block> (block) => block is Paragraph paragraph ? Apart(paragraph, document.Styles) : [block])] };

    private static IEnumerable<Paragraph> Apart(Paragraph paragraph, StyleSheet styles)
    {
        if (paragraph.Inlines.Length < 2 || !paragraph.Inlines.Any(i => i is Equation { Display: true }))
        {
            return [paragraph];
        }

        var parts = new List<ImmutableArray<Inline>>();
        var text = ImmutableArray.CreateBuilder<Inline>();
        foreach (var inline in paragraph.Inlines)
        {
            if (inline is not Equation { Display: true })
            {
                text.Add(inline);
                continue;
            }

            Flush();
            parts.Add([inline]);
        }

        Flush();
        var style = styles.Resolve(paragraph);
        return parts.Select((inlines, i) =>
        {
            var (isFirst, isLast) = (i == 0, i == parts.Count - 1);
            var space = inlines is [Equation { Space: { } air }] ? air : (double?)null;
            return paragraph with
            {
                Inlines = inlines,
                Breaks = null,
                Section = isLast ? paragraph.Section : null,
                MarkRevision = isLast ? paragraph.MarkRevision : null,
                List = isFirst ? paragraph.List : styles.ListOf(paragraph) is null ? null : new ListItem(0, 0), // Sigue dentro del punto, sin otro número.
                Format = paragraph.Format with
                {
                    SpaceBefore = isFirst ? paragraph.Format.SpaceBefore : space ?? 0,
                    SpaceAfter = isLast ? space is { } below ? Math.Max(below, style.SpaceAfter) : paragraph.Format.SpaceAfter : space ?? 0,
                    LeftIndent = isFirst ? paragraph.Format.LeftIndent : style.LeftIndent,
                    FirstLineIndent = isFirst ? paragraph.Format.FirstLineIndent : 0,
                    PageBreakBefore = isFirst ? paragraph.Format.PageBreakBefore : null,
                },
            };
        });

        // El espacio que separaba el texto de la ecuación ya no hace falta; un trozo sin nada que ver no es un párrafo.
        void Flush()
        {
            if (text.Count > 0 && text[^1] is TextRun last)
            {
                text[^1] = last with { Text = last.Text.TrimEnd(' ') };
            }

            if (text.Any(i => i is not TextRun { Text.Length: 0 }))
            {
                parts.Add(text.ToImmutable());
            }

            text.Clear();
        }
    }
}
