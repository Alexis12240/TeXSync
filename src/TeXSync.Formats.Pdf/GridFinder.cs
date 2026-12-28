using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Las columnas y las filas que ocupa una celda; ninguna si la tapa otra combinada.</summary>
internal readonly record struct Span(int Columns, int Rows)
{
    public static Span One { get; } = new(1, 1);
}

/// <summary>
/// Lee las tablas con rayas verticales. Las rayas que se tocan forman una cuadrícula, y dos huecos vecinos son la misma celda si
/// entre ellos no hay raya: así se reconocen las celdas combinadas, a lo ancho y a lo alto.
/// </summary>
internal static class GridFinder
{
    /// <summary>Dos rayas más juntas que esto son la misma, o una doble: entre ellas no cabe un renglón.</summary>
    private const double Same = 4;

    /// <summary>Lo que puede faltarles a dos rayas para tocarse: muchos programas dejan sin pintar la esquina.</summary>
    private const double Touch = 2;

    public static List<(PdfBox Box, TablePiece Table)> Find(PdfPage page, IReadOnlyList<Rule> rules, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<Word> words)
    {
        var across = TableFinder.Join(rules.Where(r => r.IsAcross)).FindAll(r => r.Box.Width > 6);
        var down = JoinDown(rules.Where(r => r.IsDown)).FindAll(r => r.Box.Height > 5);
        var found = new List<(PdfBox, TablePiece)>();
        foreach (var (own, sides) in Together(across, down))
        {
            var box = own.Concat(sides).Select(r => r.Box).Aggregate((a, b) => a.Union(b));

            // Lo que cabe entero en el margen es de un encabezado o de un pie.
            if (box.Width > 60 && box.Bottom > page.Height * 0.06 && box.Top < page.Height * 0.95 && Read(box, own, sides, fills, words) is { } table)
            {
                found.Add((box, table));
            }
        }

        return found;
    }

    /// <summary>Une los trozos de una misma raya vertical, que suele ir por filas.</summary>
    internal static List<Rule> JoinDown(IEnumerable<Rule> rules)
    {
        var joined = new List<Rule>();
        foreach (var rule in rules.OrderBy(r => r.Box.Top))
        {
            var at = joined.FindIndex(j => Math.Abs(j.Box.Left - rule.Box.Left) < 1.5 && rule.Box.Top < j.Box.Bottom + Same);
            if (at < 0)
            {
                joined.Add(rule);
            }
            else
            {
                joined[at] = joined[at] with { Box = joined[at].Box.Union(rule.Box) };
            }
        }

        return joined;
    }

    /// <summary>Las rayas de cada tabla: las que se tocan, directamente o a través de otras.</summary>
    private static IEnumerable<(List<Rule> Across, List<Rule> Down)> Together(List<Rule> across, List<Rule> down)
    {
        var (rows, sides) = (across.ToList(), down.ToList());
        while (sides.Count > 0)
        {
            var (ownRows, ownSides) = (new List<Rule>(), new List<Rule> { sides[^1] });
            sides.RemoveAt(sides.Count - 1);
            for (var grows = true; grows;)
            {
                grows = Take(rows, ownRows, ownSides) | Take(sides, ownSides, ownRows);
            }

            if (ownRows.Count > 0)
            {
                yield return (ownRows, ownSides);
            }
        }

        static bool Take(List<Rule> from, List<Rule> to, List<Rule> touching)
        {
            var taken = from.FindAll(r => touching.Exists(t => t.Box.Touches(r.Box, Touch)));
            to.AddRange(taken);
            return from.RemoveAll(taken.Contains) > 0;
        }
    }

    private static TablePiece? Read(PdfBox box, List<Rule> across, List<Rule> down, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<Word> words)
    {
        var columns = Edges(box.Left, down.Select(d => (d.Box.Left + d.Box.Right) / 2), box.Right);
        var levels = Edges(box.Top, across.Select(a => a.Box.Top), box.Bottom);
        if (columns.Count < 3)
        {
            return null;
        }

        // Sin rayas a los lados, como las de LaTeX, puede que solo una separe los nombres: las demás columnas las separa el blanco.
        var isOpen = !down.Exists(d => Math.Abs(d.Box.Left - box.Left) < Same || Math.Abs(d.Box.Right - box.Right) < Same);
        var sides = isOpen ? [.. down, .. Blanks(box, columns, words)] : down;
        columns = isOpen ? Edges(box.Left, sides.Select(d => (d.Box.Left + d.Box.Right) / 2), box.Right) : columns;

        // Sin raya entre dos huecos son la misma celda, y una línea en la que no empieza ninguna sobra.
        var cells = Cells(columns, levels, across, sides);
        columns = [.. columns.Where((_, c) => c == columns.Count - 1 || cells.Exists(cell => cell.Column == c))];
        levels = [.. levels.Where((_, r) => r == levels.Count - 1 || cells.Exists(cell => cell.Row == r))];
        cells = Cells(columns, levels, across, sides);
        var (width, height) = (columns.Count - 1, levels.Count - 1);
        if (width < 2)
        {
            return null;
        }

        var owner = new int[height, width];
        foreach (var (i, cell) in cells.Index())
        {
            for (var r = cell.Row; r < cell.Row + cell.Span.Rows; r++)
            {
                for (var c = cell.Column; c < cell.Column + cell.Span.Columns; c++)
                {
                    owner[r, c] = i;
                }
            }
        }

        var texts = cells.ConvertAll(_ => new List<Word>());
        foreach (var word in words.Where(w => box.Contains((w.Left + w.Right) / 2, w.Main.Baseline)))
        {
            texts[owner[At(levels, word.Main.Baseline), At(columns, (word.Left + word.Right) / 2)]].Add(word);
        }

        var isClosed = down.Exists(d => Math.Abs(d.Box.Left - box.Left) < Same) && down.Exists(d => Math.Abs(d.Box.Right - box.Right) < Same);
        var filled = cells.Where((_, i) => texts[i].Count > 0).ToList();
        if (filled.Count < 2 || (filled.TrueForAll(c => c.Row == filled[0].Row) && !isClosed))
        {
            return null;
        }

        var bands = Enumerable.Range(0, height).Select(r => new Band(
            [.. Enumerable.Range(0, width).Select(c => cells[owner[r, c]] is var cell && cell.Row == r && cell.Column == c ? cell.Span : default)],
            [.. Enumerable.Range(0, width).Select(c => cells[owner[r, c]] is var cell && cell.Row == r && cell.Column == c ? PageReader.Rows(texts[owner[r, c]]) : [])],
            across.Where(a => Math.Abs(a.Box.Top - levels[r]) < Same).Select(a => (Rule?)a).MaxBy(a => a!.Value.Box.Width))).ToList();
        bands = Unruled(bands, columns, isOpen);
        return new TablePiece([.. columns.Zip(columns.Skip(1))], [.. bands.Select(b => b.Cells)])
        {
            Box = box,
            Lines = [.. bands.Select(b => b.Over), across.Where(a => Math.Abs(a.Box.Bottom - box.Bottom) < Same).Select(a => (Rule?)a).MaxBy(a => a!.Value.Box.Width)],
            Across = across,
            Sides = down,
            Spans = [.. bands.Select(b => b.Spans)],
            Fills = [.. fills.Where(f => f.Box.Touches(box))],
        };
    }

    /// <summary>El blanco que cruza una columna de arriba abajo, con texto a los dos lados en dos renglones o más, como una raya que no se ve.</summary>
    private static IEnumerable<Rule> Blanks(PdfBox box, List<double> columns, IReadOnlyList<Word> words)
    {
        foreach (var (left, right) in columns.Zip(columns.Skip(1)))
        {
            var cells = PageReader.Rows([.. words.Where(w => (w.Left + w.Right) / 2 is var x && x > left && x < right && w.Main.Baseline > box.Top && w.Main.Baseline <= box.Bottom)])
                .ConvertAll(r => r.Cells(TableFinder.ColumnGap));
            var end = double.NaN;
            foreach (var cell in cells.SelectMany(c => c).OrderBy(c => c[0].Left))
            {
                if (cell[0].Left - end > cell[0].Main.Size * TableFinder.ColumnGap && cells.Count(r => r.Exists(c => c[^1].Right <= end) && r.Exists(c => c[0].Left >= cell[0].Left)) > 1)
                {
                    var middle = (end + cell[0].Left) / 2;
                    yield return new Rule(new PdfBox(middle, box.Top, middle, box.Bottom), string.Empty, 0);
                }

                end = Math.Max(double.IsNaN(end) ? 0 : end, cell[^1].Right);
            }
        }
    }

    /// <param name="Over">La raya de encima; <c>null</c> si no la tiene.</param>
    private sealed record Band(IReadOnlyList<Span> Spans, IReadOnlyList<List<Row>> Cells, Rule? Over);

    /// <summary>Los bordes de un lado a otro, sin los repetidos.</summary>
    private static List<double> Edges(double from, IEnumerable<double> between, double to)
    {
        var edges = new List<double> { from };
        foreach (var at in between.Order())
        {
            if (at > edges[^1] + Same && at < to - Same)
            {
                edges.Add(at);
            }
        }

        edges.Add(to);
        return edges;
    }

    /// <summary>En qué hueco cae algo.</summary>
    private static int At(List<double> edges, double at) => Math.Clamp(edges.FindLastIndex(e => e < at), 0, edges.Count - 2);

    /// <summary>
    /// Reparte la cuadrícula en rectángulos: cada celda llega hasta la primera raya que tenga a la derecha y hasta la primera que
    /// tenga debajo.
    /// </summary>
    private static List<(int Row, int Column, Span Span)> Cells(List<double> columns, List<double> levels, List<Rule> across, List<Rule> down)
    {
        var (width, height) = (columns.Count - 1, levels.Count - 1);
        var taken = new bool[height, width];
        var cells = new List<(int, int, Span)>();
        for (var r = 0; r < height; r++)
        {
            for (var c = 0; c < width; c++)
            {
                if (taken[r, c])
                {
                    continue;
                }

                var (right, bottom) = (c + 1, r + 1);
                while (right < width && !taken[r, right] && !IsSide(r, right))
                {
                    right++;
                }

                while (bottom < height && Enumerable.Range(c, right - c).All(x => !taken[bottom, x] && !IsLevel(bottom, x) && (x == c || !IsSide(bottom, x))))
                {
                    bottom++;
                }

                for (var y = r; y < bottom; y++)
                {
                    for (var x = c; x < right; x++)
                    {
                        taken[y, x] = true;
                    }
                }

                cells.Add((r, c, new Span(right - c, bottom - r)));
            }
        }

        return cells;

        // Hay raya si cubre más de la mitad del lado.
        bool IsSide(int row, int column) => down.Where(d => Math.Abs(((d.Box.Left + d.Box.Right) / 2) - columns[column]) < Same)
            .Sum(d => Math.Max(0, Math.Min(d.Box.Bottom, levels[row + 1]) - Math.Max(d.Box.Top, levels[row]))) > (levels[row + 1] - levels[row]) / 2;
        bool IsLevel(int row, int column) => across.Where(a => Math.Abs(a.Box.Top - levels[row]) < Same)
            .Sum(a => Math.Max(0, Math.Min(a.Box.Right, columns[column + 1]) - Math.Max(a.Box.Left, columns[column]))) > (columns[column + 1] - columns[column]) / 2;
    }

    /// <summary>
    /// Separa las filas de una tabla que solo tiene rayas alrededor y bajo el encabezado: ahí lo que hay entre dos rayas no es una
    /// fila, sino todas.
    /// </summary>
    private static List<Band> Unruled(List<Band> bands, List<double> columns, bool isOpen)
    {
        var lines = bands.ConvertAll(b => PageReader.Rows(b.Cells.SelectMany(c => c).SelectMany(r => r.Words)));
        var segments = lines.FindAll(l => l.Count > 0);
        if (segments.Count >= 3 || (!isOpen && segments.TrueForAll(s => s.Count <= 3)) || bands.Exists(b => b.Spans.Any(s => s.Rows > 1)))
        {
            return bands;
        }

        var pitch = RowSplitter.Pitch(segments);
        var split = new List<Band>();
        foreach (var (band, rows) in bands.Zip(lines))
        {
            // Lo que hay sobre la segunda raya es el encabezado: una fila, aunque ocupe varios renglones.
            // Y si el primer renglón no llega a la primera celda con texto, esa va a media altura: también es una sola fila.
            if (rows.Count < 2 || (split.Count == 0 && segments.Count > 1 && rows.Count <= 3)
                || !band.Cells.First(c => c.Count > 0).Exists(own => rows[0].Words.Contains(own.Words[0])))
            {
                split.Add(band);
                continue;
            }

            Row? previous = null;
            foreach (var row in rows)
            {
                var parts = band.Cells.Select(cell => cell.Where(own => row.Words.Contains(own.Words[0])).ToList()).ToList();
                if (previous is not null && RowSplitter.Continues(split[^1].Cells, parts, columns, row.Baseline - previous.Baseline, pitch))
                {
                    foreach (var (cell, more) in split[^1].Cells.Zip(parts))
                    {
                        cell.AddRange(more);
                    }
                }
                else
                {
                    split.Add(new Band(band.Spans, parts, previous is null ? band.Over : null));
                }

                previous = row;
            }
        }

        return split;
    }
}
