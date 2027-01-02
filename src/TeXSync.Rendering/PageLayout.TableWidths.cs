using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Anchos de las columnas de una tabla, como los reparte Word.</summary>
internal sealed partial class PageLayout
{
    /// <summary>Lo bastante ancho para que ningún párrafo se parta al medirlo.</summary>
    private const double Unbroken = 20000;

    /// <summary>Lo mínimo y lo que querría medir algo: sin partir palabras y sin partir renglones.</summary>
    private readonly record struct Extent(double Least, double Most)
    {
        public Extent Or(Extent other) => new(Math.Max(Least, other.Least), Math.Max(Most, other.Most));
    }

    private double[] ColumnsOf(Table table, double width) => _placed || table.Preferred is not { } wanted
        ? FromGrid(table, width, table.FitsText && !_placed)
        : _cache.Columns(table, width, _document.Styles, () => Preferred(table, wanted, width));

    /// <summary>
    /// Los de la rejilla o, si no hay, el ancho disponible repartido por igual. Si se ajusta al texto (<paramref name="fit"/>), una
    /// rejilla más ancha se encoge en proporción.
    /// </summary>
    private static double[] FromGrid(Table table, double width, bool fit)
    {
        var count = CountOf(table);
        var grid = table.Grid.Select(Units.Dip).ToList();
        if (grid.Sum() <= 0)
        {
            return [.. Enumerable.Repeat(width / count, count)];
        }

        var average = grid.Average();
        while (grid.Count < count)
        {
            grid.Add(average);
        }

        var scale = fit && grid.Sum() > width ? width / grid.Sum() : 1;
        return [.. grid.Select(c => c * scale)];
    }

    /// <summary>El espacio entre celdas que lleva una a sus lados: se añade al ancho que pide.</summary>
    private static double Apart(Table table, int column, int span, int count) =>
        table.CellSpacing is { } gap ? Units.Dip(gap) * (2 + (column == 0 ? 1 : 0) + (column + span >= count ? 1 : 0)) : 0;

    private static int CountOf(Table table) => Math.Max(table.Rows.Select(r => r.Cells.Sum(c => Math.Max(c.GridSpan, 1))).DefaultIfEmpty(1).Max(), 1);

    /// <summary>
    /// Cada columna mide lo que pide o, si no pide nada, lo que su texto; nunca menos que su palabra más larga. Lo que sobra o falta
    /// para el ancho de la tabla se reparte en proporción, y falta antes a las que no piden nada.
    /// </summary>
    private double[] Preferred(Table table, PreferredWidths wanted, double width)
    {
        var count = CountOf(table);
        double? asked = wanted.Table is { } own ? own.Share * width ?? Units.Dip(own.Length) : null;
        var columns = Enumerable.Range(0, count).Select(c => c < wanted.Columns.Length && wanted.Columns[c] is { } p ? p.Share * (asked ?? width) ?? Units.Dip(p.Length) + Apart(table, c, 1, count) : (double?)null).ToArray();
        var grid = FromGrid(table, width, table.FitsText);
        if (asked is { } whole && table.Grid.Length == count && Math.Abs(grid.Sum() - whole) < 0.01 * whole)
        {
            return grid; // Suma lo que pide la tabla: ya la repartió Word.
        }

        if (wanted.Fixed)
        {
            return [.. columns.Select((c, i) => c ?? grid[i])];
        }

        // Si sale casi lo mismo que en la rejilla, es que la calculó Word: la suya es la buena. La que repite lo que piden las celdas,
        // sin el espacio que las separa, no es suya.
        var isSpaced = table.CellSpacing is { Emu: > 0 } && columns.Any(c => c is not null);
        var widths = ByContent(table, columns, asked, width);
        return table.Grid.Length == count && grid.Zip(widths).All(p => Math.Abs(p.First - p.Second) < (isSpaced ? 1.5 : Math.Max(5, 0.05 * p.First))) ? grid : widths;
    }

    /// <summary>
    /// Los anchos que da a la tabla su contenido, sin contar los que ya tiene: cada columna, lo que su renglón más largo, y si no caben
    /// todas en <paramref name="width"/>, parten sus renglones.
    /// </summary>
    public static double[] FitToContent(Document document, Table table, double width, LayoutCache cache) =>
        new PageLayout(document, cache).ByContent(table, new double?[CountOf(table)], null, width);

    private double[] ByContent(Table table, double?[] columns, double? asked, double width)
    {
        var extents = Extents(table, columns.Length);
        var least = extents.Select(e => e.Least).ToArray();
        var most = columns.Select((c, i) => Math.Max(c ?? extents[i].Most, least[i])).ToArray();
        var room = asked ?? Math.Min(most.Sum(), width);
        if (most.Sum() <= room)
        {
            var scale = room / Math.Max(most.Sum(), 1);
            return [.. most.Select(m => m * scale)];
        }

        // Primero ceden las que no piden nada; después, todas, hasta su palabra más larga.
        var floor = most.Select((m, i) => columns[i] is null ? least[i] : m).ToArray();
        return floor.Sum() <= room ? Between(floor, most, room)
            : least.Sum() <= room ? Between(least, floor, room)
            : [.. least.Select(l => l * room / least.Sum())];

        static double[] Between(double[] low, double[] high, double room)
        {
            var part = (room - low.Sum()) / Math.Max(high.Sum() - low.Sum(), 0.001);
            return [.. low.Zip(high, (l, h) => l + ((h - l) * part))];
        }
    }

    /// <summary>Lo que pide el contenido de cada columna, con el aire de sus celdas.</summary>
    private Extent[] Extents(Table table, int count)
    {
        var margins = table.Margins.Or(_document.Styles.StyleOf(table)?.Margins ?? default);
        var columns = new Extent[count];
        var wide = new List<(int Column, int Span, Extent Extent)>();
        foreach (var row in table.Rows)
        {
            var column = 0;
            foreach (var cell in row.Cells)
            {
                var span = Math.Max(cell.GridSpan, 1);
                if (cell.Merge != VerticalMerge.Continue)
                {
                    var padding = PaddingOf(cell, margins);
                    var air = padding.Left + padding.Right + Apart(table, column, span, count);
                    var inside = cell.Blocks.Select(ExtentOf).Aggregate(default(Extent), (a, b) => a.Or(b));
                    var extent = new Extent(inside.Least + air, inside.Most + air);
                    if (span == 1)
                    {
                        columns[column] = columns[column].Or(extent);
                    }
                    else
                    {
                        wide.Add((column, span, extent));
                    }
                }

                column += span;
            }
        }

        // Lo que a una celda combinada le falta con sus columnas se reparte entre ellas.
        foreach (var (column, span, extent) in wide.OrderBy(w => w.Span))
        {
            var inside = columns.AsSpan(column, span);
            var (least, most) = (0d, 0d);
            foreach (var part in inside)
            {
                (least, most) = (least + part.Least, most + part.Most);
            }

            foreach (ref var part in inside)
            {
                part = new Extent(part.Least + (Math.Max(extent.Least - least, 0) / span), part.Most + (Math.Max(extent.Most - most, 0) / span));
            }
        }

        return columns;
    }

    private Extent ExtentOf(Block block)
    {
        if (block is Table table)
        {
            var count = CountOf(table);
            var asked = table.Preferred;
            if (asked is null)
            {
                var total = table.Grid.Sum(c => Units.Dip(c));
                return new Extent(total, total);
            }

            var columns = Extents(table, count).Select((e, i) => i < asked.Columns.Length && asked.Columns[i] is { Share: null } own
                ? asked.Fixed ? new Extent(Units.Dip(own.Length), Units.Dip(own.Length)) : new Extent(e.Least, Math.Max(e.Least, Units.Dip(own.Length))) : e).ToList();
            var sum = new Extent(columns.Sum(c => c.Least), columns.Sum(c => c.Most));
            return asked.Table is { Share: null } whole ? new Extent(sum.Least, Math.Max(sum.Least, Units.Dip(whole.Length))) : sum;
        }

        // Alineado a otro lado, un renglón empezaría lejos del borde.
        if (block is Paragraph aligned && (aligned.Alignment ?? StyleOf(aligned).Alignment) is ParagraphAlignment.Center or ParagraphAlignment.Right)
        {
            block = aligned with { Alignment = ParagraphAlignment.Left };
        }

        var extent = default(Extent);
        var right = block is Paragraph paragraph ? Units.FromPoints(Math.Max(StyleOf(paragraph).RightIndent, 0)) : 0;
        foreach (var text in LayoutBlock(block, Unbroken).SelectMany(c => c.Items).OfType<TextPrimitive>())
        {
            var start = Math.Max(text.Indent, 0) + right;
            extent = extent.Or(new Extent(start + LongestWord(text.Line), start + text.Line.Width));
        }

        return extent;
    }

    /// <summary>Lo que mide el trozo más ancho de una línea que no se puede partir.</summary>
    private static double LongestWord(TextLine line)
    {
        var (longest, start, position) = (0d, 0d, line.FirstTextSourceIndex);
        foreach (var run in line.TextRuns)
        {
            var text = run.Text.Span;
            if (text.Length != run.Length)
            {
                Cut(position, position); // Un objeto es una pieza aparte.
                Cut(position + run.Length, position + run.Length);
            }
            else
            {
                for (var i = 0; i < text.Length; i++)
                {
                    if (char.IsWhiteSpace(text[i]) && text[i] is not ('\u00A0' or '\u202F'))
                    {
                        Cut(position + i, position + i + 1);
                    }
                    else if (text[i] == '-' || text[i] >= '\u2E80')
                    {
                        Cut(position + i + 1, position + i + 1);
                    }
                }
            }

            position += run.Length;
        }

        Cut(position, position);
        return longest;

        void Cut(int end, int next)
        {
            longest = Math.Max(longest, line.GetDistanceFromCharacterHit(new CharacterHit(end)) - start);
            start = line.GetDistanceFromCharacterHit(new CharacterHit(next));
        }
    }
}
