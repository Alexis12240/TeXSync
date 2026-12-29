using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Las tablas que el archivo dice que lo son, con sus filas, sus celdas y las que ocupan varias. Las rayas y los fondos siguen
/// saliendo de la página: el archivo no los cuenta.
/// </summary>
internal static class DeclaredTables
{
    /// <summary>Las que se han encontrado por sus rayas, corregidas con las que dice el archivo.</summary>
    public static List<(PdfBox Box, TablePiece Table)> Correct(PdfPage page, List<(PdfBox Box, TablePiece Table)> found, IReadOnlyList<Rule> rules, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<Word> words)
    {
        if (!words.Any(w => w.Main.Tag is not null))
        {
            return found;
        }

        // Unos párrafos, un título o una lista con un marco no son una tabla, aunque sus rayas lo parezcan.
        var tables = found.FindAll(f => !words.Any(w => f.Box.Contains((w.Left + w.Right) / 2, w.Main.Baseline) && Declared.TableOf(w.Main.Tag) is null
            && Declared.BlockOf(w.Main.Tag) is { } block && (Declared.IsTitle(block) || block.Type is "TOCI" or "Caption" || Declared.ItemOf(block) is not null)));
        foreach (var own in words.GroupBy(w => Declared.TableOf(w.Main.Tag)).Where(g => g.Key is not null))
        {
            if (Read(page, own.Key!, [.. own], rules, fills, words) is not { } table)
            {
                continue;
            }

            var guesses = tables.FindAll(t => Overlaps(t.Box, table.Box));
            tables.RemoveAll(guesses.Contains);

            // Si con sus rayas ya se había leído igual, mejor esa: sabe más de cómo es.
            tables.Add(guesses is [var only] && IsSame(only.Table, table) ? (only.Box, only.Table with { Cut = table.Cut, Heading = table.Heading, Ends = table.Ends, Spans = table.Spans.Any(r => r.Any(s => s != Span.One)) ? table.Spans : only.Table.Spans }) : (table.Box, table));
        }

        return tables;

        static bool Overlaps(PdfBox a, PdfBox b) => Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 3 && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > 3;
        static bool IsSame(TablePiece a, TablePiece b) => a.Rows.Count == b.Rows.Count && a.Columns.Count == b.Columns.Count
            && a.Rows.Zip(b.Rows).All(r => r.First.Zip(r.Second).All(c => c.First.Sum(l => l.Words.Count) == c.Second.Sum(l => l.Words.Count)));
    }

    /// <summary>Una celda: dónde empieza, lo que ocupa y su texto.</summary>
    private sealed record Cell(int Row, int Column, Span Span, List<Word> Words);

    private static TablePiece? Read(PdfPage page, PdfTag table, List<Word> own, IReadOnlyList<Rule> rules, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<Word> all)
    {
        const int most = 64;
        var texts = own.GroupBy(w => w.Main.Tag!.Up.TakeWhile(t => t != table).LastOrDefault(t => t.Type is "TD" or "TH")).Where(g => g.Key is not null).ToDictionary(g => g.Key!, g => g.ToList());
        if (texts.Values.Sum(t => t.Count) < own.Count * 0.9)
        {
            return null; // Tiene texto fuera de sus celdas: no se sabe qué es.
        }

        // Cada celda va en el primer hueco libre de su fila, como en HTML.
        var (cells, taken, height, heading) = (new List<Cell>(), new HashSet<(int, int)>(), 0, 0);
        var places = new List<(int, int)>();
        foreach (var (line, place) in Lines(table))
        {
            places.Add(place);
            var column = 0;
            heading += heading == height && line.Children.Any(c => c?.Type == "TH") && line.Children.All(c => c?.Type != "TD") ? 1 : 0;
            foreach (var child in line.Children.Where(c => c is null || c.Type is "TD" or "TH"))
            {
                while (taken.Contains((height, column)))
                {
                    column++;
                }

                var span = child?.Span ?? (1, 1);
                for (var r = 0; r < Math.Min(span.Rows, most); r++)
                {
                    for (var c = 0; c < Math.Min(span.Columns, most); c++)
                    {
                        taken.Add((height + r, column + c));
                    }
                }

                cells.Add(new Cell(height, column, new Span(span.Columns, span.Rows), child is null ? [] : texts.GetValueOrDefault(child, [])));
                column += span.Columns;
            }

            height++;
        }

        // Una fila que sigue en otra página trae aquí sus celdas vacías: las que no tienen nada sobran.
        while (height > 0 && cells.TrueForAll(c => c.Row != height - 1 || c.Words.Count == 0))
        {
            cells.RemoveAll(c => c.Row == height - 1);
            height--;
        }

        if (cells.Count == 0)
        {
            return null;
        }

        cells = cells.ConvertAll(c => c with { Span = c.Span with { Rows = Math.Min(c.Span.Rows, height - c.Row) } });
        var width = cells.Max(c => c.Column + c.Span.Columns);
        if (width is < 2 or > most)
        {
            return null;
        }

        var box = cells.SelectMany(c => c.Words).Select(BoxOf).Aggregate((a, b) => a.Union(b));
        var size = cells.SelectMany(c => c.Words).First().Main.Size;
        bool IsNear(Rule rule) => rule.Box.Touches(new PdfBox(box.Left - (size * 1.5), box.Top - size, box.Right + (size * 1.5), box.Bottom + size));
        var down = GridFinder.JoinDown(rules.Where(r => r.IsDown && IsNear(r))).FindAll(r => r.Box.Height > 5);
        var columns = Columns(cells, width, box, [.. rules.Where(r => (r.IsAcross && r.Box.Width > 6 || r.IsDown) && IsNear(r))], down);
        if (columns is null)
        {
            return null;
        }

        // El encabezado que se repite en otra página no lleva etiqueta: son los renglones sueltos que tiene justo encima.
        var isCut = table.Children is [null, ..];
        var repeated = isCut ? Above(box, all, rules) : [];
        if (repeated.Count > 0)
        {
            cells = [.. repeated.SelectMany(r => r.Words).GroupBy(w => Math.Max(0, columns.FindLastIndex(c => c.Left <= (w.Left + w.Right) / 2))).Select(g => new Cell(0, g.Key, Span.One, [.. g])),
                .. cells.Select(c => c with { Row = c.Row + 1 })];
            (height, heading) = (height + 1, 1);
            box = repeated.SelectMany(r => r.Words).Select(BoxOf).Aggregate(box, (a, b) => a.Union(b));
            down = GridFinder.JoinDown(rules.Where(r => r.IsDown && IsNear(r))).FindAll(r => r.Box.Height > 5);
        }

        var across = TableFinder.Join(rules.Where(r => r.IsAcross && IsNear(r))).FindAll(r => r.Box.Width > 6);
        var levels = Levels(cells, height);
        if (levels is null)
        {
            return null;
        }

        var ruled = Enumerable.Range(0, height + 1).Select(r => across.Where(a => a.Box.Top > levels[r].From - 1 && a.Box.Bottom < levels[r].To + 1).Select(a => (Rule?)a).MaxBy(a => a!.Value.Box.Width)).ToList();
        var isRuled = ruled.Exists(l => l is not null) || down.Count > 0;
        box = isRuled ? across.Concat(down).Select(r => r.Box).Where(b => b.Top > levels[0].From - 1 && b.Bottom < levels[^1].To + 1).Aggregate(box, (a, b) => a.Union(b)) : box;
        var rows = Enumerable.Range(0, height).Select(r => (IReadOnlyList<List<Row>>)[.. Enumerable.Range(0, width).Select(c => cells.Find(o => o.Row == r && o.Column == c) is { Words.Count: > 0 } cell ? PageReader.Rows(cell.Words) : [])]).ToList();
        var merges = cells.Exists(c => c.Span != Span.One);
        return new TablePiece(isRuled ? columns : Texts(cells, columns), rows)
        {
            Box = box,
            Lines = isRuled ? ruled : [],
            Across = isRuled ? across : [],
            Sides = down,
            Cut = (isCut, table.Children is [.., null]),
            Ends = (places[0], places[height - (repeated.Count > 0 ? 2 : 1)]),
            Heading = heading > 0 && heading < height ? heading : null,
            Spans = merges || down.Count > 0 ? [.. Enumerable.Range(0, height).Select(r => (IReadOnlyList<Span>)[.. Enumerable.Range(0, width).Select(c => cells.Find(o => o.Row == r && o.Column == c)?.Span ?? (IsCovered(r, c) ? default : Span.One))])] : [],
            Fills = [.. fills.Where(f => f.Box.Touches(box))],
        };

        bool IsCovered(int row, int column) => cells.Exists(o => row >= o.Row && row < o.Row + o.Span.Rows && column >= o.Column && column < o.Column + o.Span.Columns);
    }

    /// <summary>
    /// Los renglones sin etiqueta que hay pegados encima de una tabla. Si los separa una raya que la cruza, pueden
    /// estar algo más arriba.
    /// </summary>
    private static List<Row> Above(PdfBox box, IReadOnlyList<Word> words, IReadOnlyList<Rule> rules)
    {
        const int most = 16;
        var found = new List<Row>();
        var top = box.Top;
        foreach (var row in PageReader.Rows(words.Where(w => w.Main.Tag is null && w.Main.Baseline < box.Top + 1)).Where(r => r.Right > box.Left && r.Left < box.Right).Reverse())
        {
            var isRuled = found.Count == 0 && rules.Any(r => r.IsAcross && r.Box.Top > row.Baseline && r.Box.Bottom < box.Top + 1 && r.Box.Left < box.Left + row.Size && r.Box.Right > box.Right - row.Size);
            if (found.Count == most || top - row.Baseline > row.Size * (isRuled ? 3 : 1.8))
            {
                break;
            }

            found.Insert(0, row);
            top = row.Top;
        }

        return found;
    }

    /// <summary>Las filas de una tabla que hay en esta página, también las de su encabezado y su pie, con su sitio en ella.</summary>
    private static IEnumerable<(PdfTag Line, (int Part, int Row) Place)> Lines(PdfTag table) => table.Children.Index().SelectMany(c => c.Item switch
    {
        { Type: "TR" } => [(c.Item, (0, c.Index))],
        { Type: "THead" or "TBody" or "TFoot" } => c.Item.Children.Index().Where(r => r.Item?.Type == "TR").Select(r => (r.Item!, (c.Index + 1, r.Index))),
        _ => Enumerable.Empty<(PdfTag, (int, int))>(),
    });

    private static PdfBox BoxOf(Word word) => new(word.Left, word.Main.Baseline - (word.Main.Size * 0.75), word.Right, word.Main.Baseline + (word.Main.Size * 0.25));

    /// <summary>
    /// Los bordes de cada columna: la raya que haya entre los textos de dos o, si no la hay, la mitad del hueco. <c>null</c> si no se
    /// pueden saber.
    /// </summary>
    private static List<(double Left, double Right)>? Columns(List<Cell> cells, int width, PdfBox box, List<Rule> rules, List<Rule> down)
    {
        // Las del principio y las del final que no tienen nada escrito también ocupan su sitio.
        var edges = new List<double> { rules.Select(r => r.Box.Left).Append(box.Left - (cells.Where(c => c.Words.Count > 0).Min(c => c.Column) * 20)).Min() };
        var empty = width - cells.Where(c => c.Words.Count > 0).Max(c => c.Column + c.Span.Columns);
        var last = rules.Select(r => r.Box.Right).Append(box.Right + (empty * 20)).Max();
        var sides = down.Select(d => (d.Box.Left + d.Box.Right) / 2).Distinct().ToList();
        var least = edges[0];
        for (var c = 1; c < width; c++)
        {
            var before = cells.Where(o => o.Column + o.Span.Columns == c).SelectMany(o => o.Words).Select(w => w.Right).DefaultIfEmpty(double.NaN).Max();
            var after = cells.Where(o => o.Column == c).SelectMany(o => o.Words).Select(w => w.Left).DefaultIfEmpty(double.NaN).Min();
            if (double.IsNaN(before) && double.IsNaN(after))
            {
                edges.Add(double.NaN); // En este trozo no hay nada que diga dónde está.
                continue;
            }

            var (from, to) = (double.IsNaN(before) ? least + 3 : before - 2, double.IsNaN(after) ? last - 3 : after + 2);
            var side = sides.FindAll(s => s > from && s < to && s > least + 3).Select(s => (double?)s).Min();
            var edge = side ?? (double.IsNaN(after) ? before + 4 : double.IsNaN(before) ? after - 4 : (before + after) / 2);
            if (!(edge > least + 1 && edge < last - 1) || before > after + 2)
            {
                return null; // Los textos de dos columnas se cruzan.
            }

            edges.Add(edge);
            least = edge;
        }

        edges.Add(last);
        for (var c = 1; c < width; c++)
        {
            // Las que no se saben se reparten el sitio que queda entre las que sí.
            if (double.IsNaN(edges[c]))
            {
                var next = edges.FindIndex(c, e => !double.IsNaN(e));
                edges[c] = edges[c - 1] + ((edges[next] - edges[c - 1]) / (next - c + 1));
            }
        }

        return [.. edges.Zip(edges.Skip(1))];
    }

    /// <summary>Sin rayas, cada columna llega de donde empieza su texto a donde acaba.</summary>
    private static List<(double Left, double Right)> Texts(List<Cell> cells, List<(double Left, double Right)> columns) => [.. columns.Select((edge, c) =>
        cells.Where(o => o.Column == c && o.Span.Columns == 1).SelectMany(o => o.Words).ToList() is { Count: > 0 } own ? (own.Min(w => w.Left), own.Max(w => w.Right)) : edge)];

    /// <summary>Entre qué alturas está la raya de encima de cada fila y la de debajo de la última; <c>null</c> si las filas se cruzan.</summary>
    private static List<(double From, double To)>? Levels(List<Cell> cells, int height)
    {
        var tops = new double[height];
        var bottoms = new double[height];
        for (var r = 0; r < height; r++)
        {
            tops[r] = cells.Where(c => c.Row == r).SelectMany(c => c.Words).Select(w => w.Main.Baseline - (w.Main.Size * 0.6)).DefaultIfEmpty(double.NaN).Min();
            bottoms[r] = cells.Where(c => c.Row + c.Span.Rows - 1 == r).SelectMany(c => c.Words).Select(w => w.Main.Baseline).DefaultIfEmpty(double.NaN).Max();
        }

        var size = cells.SelectMany(c => c.Words).First().Main.Size;
        var levels = new List<(double From, double To)>();
        for (var r = 0; r <= height; r++)
        {
            var above = bottoms.Take(r).Where(b => !double.IsNaN(b)).DefaultIfEmpty(tops.First(t => !double.IsNaN(t)) - (size * 2)).Max();
            var below = tops.Skip(r).Where(t => !double.IsNaN(t)).DefaultIfEmpty(above + (size * 2.5)).Min();
            if (below < above - 1)
            {
                return null;
            }

            levels.Add((above, below));
        }

        return levels;
    }
}
