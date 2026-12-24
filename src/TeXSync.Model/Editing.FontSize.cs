using System.Collections.Immutable;

namespace TeXSync.Model;

public static partial class Editing
{
    /// <summary>Los tamaños de letra de la lista de Word, en puntos.</summary>
    public static ImmutableArray<double> FontSizes { get; } = [8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];

    /// <summary>
    /// El tamaño siguiente o el anterior a <paramref name="size"/>, como «Aumentar tamaño de letra» de Word: por los de la
    /// lista, de punto en punto por debajo de ella y de diez en diez por encima.
    /// </summary>
    public static double NextFontSize(double size, bool larger)
    {
        var (first, last) = (FontSizes[0], FontSizes[^1]);
        var next = larger
            ? size < first ? Math.Floor(size) + 1
                : size >= last ? (Math.Floor(size / 10) + 1) * 10
                : FontSizes.First(s => s > size)
            : size <= first ? Math.Ceiling(size) - 1
                : size > last ? Math.Max((Math.Ceiling(size / 10) - 1) * 10, last)
                : FontSizes.Last(s => s < size);
        return Math.Clamp(next, 1, 1638);
    }

    /// <summary>
    /// Agranda o reduce un paso el texto entre dos posiciones. Cada fragmento parte de su propio tamaño, o del de su
    /// párrafo si no tiene uno, así que un título y su texto siguen siendo distintos.
    /// </summary>
    public static Document StepFontSize(this Document document, TextPosition from, TextPosition to, bool larger)
    {
        if (from > to)
        {
            (from, to) = (to, from);
        }

        if (from == to || !from.Paragraph.SameContainer(to.Paragraph))
        {
            return document;
        }

        for (var i = from.Paragraph.Index; i <= to.Paragraph.Index; i++)
        {
            var path = from.Paragraph.WithIndex(i);
            if (document.BlockAt(path) is not Paragraph paragraph)
            {
                continue;
            }

            var normal = document.Styles.Resolve(paragraph).FontSize;
            var start = i == from.Paragraph.Index ? from.Offset : 0;
            var end = i == to.Paragraph.Index ? to.Offset : paragraph.PlainText.Length;
            document = document.ReplaceAt(path, Restyle(paragraph, start, end, f => f with { Size = NextFontSize(f.Size ?? normal, larger) }));
        }

        return document;
    }
}
