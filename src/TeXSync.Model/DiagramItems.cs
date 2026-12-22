using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Añadir y quitar elementos de un diagrama (SmartArt), como en su panel de texto de Word. Las formas de cada elemento
/// (la suya y las flechas que lo siguen) se copian del último y se recolocan en el marco según como estaban: en fila,
/// en columna o en filas que se llenan de izquierda a derecha, con el tamaño que quepa. Word vuelve a colocarlas al
/// abrir el archivo; esto es para verlo igual mientras tanto.
/// </summary>
internal static class DiagramItems
{
    /// <summary>Cada forma es de un elemento, por orden, y cada elemento tiene una sola forma con texto, de un párrafo.</summary>
    public static bool CanChange(ImmutableArray<Shape> diagram)
    {
        if (diagram.IsEmpty || diagram.Any(s => s.DiagramItem is null))
        {
            return false;
        }

        var groups = Groups(diagram);
        return groups is not null && groups.All(g => g.Count(IsNode) == 1 && g.Single(IsNode).Blocks.OfType<Paragraph>().Count() == 1);
    }

    /// <summary>La forma con el texto de su elemento; las demás de un elemento son flechas o adornos sin texto.</summary>
    private static bool IsNode(Shape shape) => !shape.TextLocked && shape.Blocks.OfType<Paragraph>().Any();

    /// <summary>Las formas con un elemento por texto, recolocadas en el marco de <paramref name="width"/> por <paramref name="height"/>.</summary>
    public static ImmutableArray<Shape> Resize(ImmutableArray<Shape> diagram, IReadOnlyList<string> texts, Length width, Length height)
    {
        var groups = Groups(diagram)!;
        var n = groups.Count;
        var m = texts.Count;
        var nodes = groups.Select(g => g.Single(IsNode)).ToList();
        var (scale, places) = Place(nodes, m, width.Emu, height.Emu);
        var w = nodes[0].Width.Emu * scale;
        var h = nodes[0].Height.Emu * scale;
        (double X, double Y) Center(int j) => (places[j].X + (w / 2), places[j].Y + (h / 2));
        (double X, double Y) OldCenter(int k) => (nodes[k].X.Emu + (nodes[k].Width.Emu / 2.0), nodes[k].Y.Emu + (nodes[k].Height.Emu / 2.0));

        var result = ImmutableArray.CreateBuilder<Shape>();
        for (var j = 0; j < m; j++)
        {
            // Un elemento nuevo copia el último; las flechas que siguen a uno de en medio, las de otro de en medio.
            var template = Math.Min(j, n - 1);
            var arrows = j < n && (j == m - 1) == (j == n - 1) ? j : j == m - 1 ? n - 1 : n >= 2 ? Math.Min(j, n - 2) : -1;
            foreach (var shape in groups[template])
            {
                if (IsNode(shape))
                {
                    var sized = Scaled(shape, scale);
                    result.Add(sized with
                    {
                        X = new Length((long)Math.Round(places[j].X)),
                        Y = new Length((long)Math.Round(places[j].Y)),
                        Blocks = [.. sized.Blocks.Select(b => b is Paragraph p && (j >= n || p.PlainText != texts[j]) ? Retext(p, texts[j]) : b)],
                        DiagramItem = j,
                    });
                }
            }

            if (arrows < 0)
            {
                continue;
            }

            foreach (var arrow in groups[arrows].Where(s => !IsNode(s)))
            {
                // La flecha guarda su sitio respecto al punto medio entre su elemento y el siguiente.
                var before = arrows + 1 < n ? Middle(OldCenter(arrows), OldCenter(arrows + 1)) : OldCenter(arrows);
                var after = j + 1 < m ? Middle(Center(j), Center(j + 1)) : Center(j);
                var sized = Scaled(arrow, scale);
                var x = after.X + ((arrow.X.Emu + (arrow.Width.Emu / 2.0) - before.X) * scale) - (sized.Width.Emu / 2.0);
                var y = after.Y + ((arrow.Y.Emu + (arrow.Height.Emu / 2.0) - before.Y) * scale) - (sized.Height.Emu / 2.0);
                result.Add(sized with { X = new Length((long)Math.Round(x)), Y = new Length((long)Math.Round(y)), DiagramItem = j });
            }
        }

        return result.ToImmutable();
    }

    private static (double X, double Y) Middle((double X, double Y) a, (double X, double Y) b) => ((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    /// <summary>Las formas por elemento, o <c>null</c> si no van por orden empezando por el primero.</summary>
    private static List<List<Shape>>? Groups(ImmutableArray<Shape> diagram)
    {
        var groups = new List<List<Shape>>();
        foreach (var shape in diagram)
        {
            var item = shape.DiagramItem!.Value;
            if (item == groups.Count)
            {
                groups.Add([]);
            }
            else if (item != groups.Count - 1)
            {
                return null;
            }

            groups[^1].Add(shape);
        }

        return groups;
    }

    /// <summary>
    /// El tamaño (respecto al de ahora) y la esquina de las formas de <paramref name="count"/> elementos, en fila, en
    /// columna o en filas, como las de ahora, y centradas donde están.
    /// </summary>
    private static (double Scale, List<(double X, double Y)> Places) Place(List<Shape> nodes, int count, double width, double height)
    {
        var n = nodes.Count;
        double w = nodes[0].Width.Emu, h = nodes[0].Height.Emu;
        var tolerance = Math.Max(h, w) / 100;
        var row = n >= 2 && nodes.All(s => Math.Abs(s.Y.Emu - nodes[0].Y.Emu) <= tolerance);
        var column = n >= 2 && !row && nodes.All(s => Math.Abs(s.X.Emu - nodes[0].X.Emu) <= tolerance);
        var places = new List<(double X, double Y)>();
        if (row || column)
        {
            var size = row ? w : h;
            var across = row ? h : w;
            var gap = row ? nodes[1].X.Emu - (nodes[0].X.Emu + w) : nodes[1].Y.Emu - (nodes[0].Y.Emu + h);
            double Fit(int k) => Math.Min((row ? width : height) / ((k * size) + ((k - 1) * gap)), (row ? height : width) / across);
            var scale = Math.Min(Fit(count) / Fit(n), Fit(count));
            var middle = row ? (nodes[0].X.Emu + nodes[^1].X.Emu + w) / 2 : (nodes[0].Y.Emu + nodes[^1].Y.Emu + h) / 2;
            var start = middle - (scale * ((count * size) + ((count - 1) * gap)) / 2);
            var side = (row ? nodes[0].Y.Emu + (h / 2) : nodes[0].X.Emu + (w / 2)) - (scale * across / 2);
            for (var j = 0; j < count; j++)
            {
                var along = start + (j * scale * (size + gap));
                places.Add(row ? (along, side) : (side, along));
            }

            return (scale, places);
        }

        // En filas: el hueco entre formas de una fila y entre filas, de las que hay; si no, una décima del ancho.
        var neighbor = nodes.Skip(1).FirstOrDefault(s => Math.Abs(s.Y.Emu - nodes[0].Y.Emu) <= tolerance);
        var below = nodes.Skip(1).FirstOrDefault(s => s.Y.Emu > nodes[0].Y.Emu + (h / 2));
        var across2 = neighbor is not null ? neighbor.X.Emu - (nodes[0].X.Emu + w) : w / 10;
        var down = below is not null ? below.Y.Emu - (nodes[0].Y.Emu + h) : across2;
        (double Fit, int Columns) Best(int k)
        {
            var best = (Fit: 0.0, Columns: 1);
            for (var c = 1; c <= k; c++)
            {
                var r = (k + c - 1) / c;
                var fit = Math.Min(width / ((c * w) + ((c - 1) * across2)), height / ((r * h) + ((r - 1) * down)));
                if (fit > best.Fit)
                {
                    best = (fit, c);
                }
            }

            return best;
        }

        var (fitNow, columns) = Best(count);
        var gridScale = Math.Min(fitNow / Best(n).Fit, fitNow);
        var rows = (count + columns - 1) / columns;
        var top = (height - (gridScale * ((rows * h) + ((rows - 1) * down)))) / 2;
        for (var j = 0; j < count; j++)
        {
            var (line, at) = (j / columns, j % columns);
            var inLine = Math.Min(columns, count - (line * columns));
            var left = (width - (gridScale * ((inLine * w) + ((inLine - 1) * across2)))) / 2;
            places.Add((left + (at * gridScale * (w + across2)), top + (line * gridScale * (h + down))));
        }

        return (gridScale, places);
    }

    /// <summary>
    /// La forma a otro tamaño, con la letra a la par (en medios puntos) si se achica; si crece, la letra se queda, como
    /// en Word, que la ajusta al texto más largo.
    /// </summary>
    private static Shape Scaled(Shape shape, double scale) => scale == 1 ? shape : shape with
    {
        Width = new Length((long)Math.Round(shape.Width.Emu * scale)),
        Height = new Length((long)Math.Round(shape.Height.Emu * scale)),
        Blocks = [.. shape.Blocks.Select(b => b is Paragraph p ? p with
        {
            Inlines = [.. p.Inlines.Select(i => i is TextRun { Format.Size: { } size } run ? run with { Format = run.Format with { Size = Math.Max(1, Math.Round(size * Math.Min(scale, 1) * 2) / 2) } } : i)],
        } : b)],
    };

    private static Paragraph Retext(Paragraph paragraph, string text) =>
        paragraph with { Inlines = [new TextRun(text, paragraph.Inlines.OfType<TextRun>().FirstOrDefault()?.Format ?? default)] };
}
