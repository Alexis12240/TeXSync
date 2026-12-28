using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Encuentra las tablas con rayas: las que las tienen verticales, con <see cref="GridFinder"/>, y las que solo tienen varias
/// horizontales con los mismos extremos y, entre ellas, texto en columnas. Las que no tienen rayas las deduce
/// <see cref="ParagraphReader"/> de los renglones.
/// </summary>
internal static class TableFinder
{
    public const double Thin = 3;

    /// <summary>Blanco entre dos columnas, en veces la letra: más que un espacio, también en la letra de máquina.</summary>
    private const double ColumnGap = 0.7;

    public static List<(PdfBox Box, TablePiece Table)> Find(PdfPage page, IReadOnlyList<Rule> rules, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<Word> words)
    {
        var found = GridFinder.Find(page, rules, fills, words);
        var across = Join(rules.Where(r => r.IsAcross && r.Box.Width > 6)).FindAll(r => !found.Exists(g => g.Box.Touches(r.Box)));
        var down = rules.Where(r => r.IsDown && r.Box.Height > 5).ToList();
        var sets = new List<List<Rule>>();
        foreach (var rule in across.Where(r => r.Box.Width > 60 && r.Box.Top > page.Height * 0.06 && r.Box.Top < page.Height * 0.95 && !IsFraction(r.Box, words)).OrderBy(r => r.Box.Top))
        {
            if (sets.Find(s => Math.Abs(s[0].Box.Left - rule.Box.Left) < 4 && Math.Abs(s[0].Box.Right - rule.Box.Right) < 4) is { } same)
            {
                same.Add(rule);
            }
            else
            {
                sets.Add([rule]);
            }
        }

        foreach (var lines in sets)
        {
            if (Above(lines, words) is { } above)
            {
                lines.Insert(0, above);
            }

            for (var i = 0; i + 1 < lines.Count; i++)
            {
                // Se alarga la tabla mientras lo que hay entre dos rayas siga teniendo columnas.
                var table = (Box: default(PdfBox), Read: (TablePiece?)null);
                var last = i;
                for (var j = i + 1; j < lines.Count; j++)
                {
                    var box = new PdfBox(lines[i].Box.Left, lines[i].Box.Top, lines[i].Box.Right, lines[j].Box.Bottom);
                    if (Segment(words, lines[j - 1].Box, lines[j].Box).Count == 0)
                    {
                        continue; // Una raya doble.
                    }

                    if (Read(box, lines[i..(j + 1)], [.. down.Where(d => d.Box.Touches(box, 1))], fills, words, out var isText) is { } read)
                    {
                        (table, last) = ((box, read), j);
                    }
                    else if (isText)
                    {
                        break;
                    }
                }

                if (table.Read is not null)
                {
                    found.Add((table.Box, table.Read));
                    i = last - 1;
                }
            }
        }

        return Apart(found);
    }

    /// <summary>¿Es la raya de una fracción? Tiene pegado a un lado, a su misma altura, algo más de su fórmula: un «=» o un «.».</summary>
    private static bool IsFraction(PdfBox rule, IReadOnlyList<Word> words) => words.Any(w => Math.Abs(w.Main.Baseline - (w.Main.Size * 0.25) - rule.Top) < w.Main.Size * 0.15
        && (rule.Left - w.Right is var before && before > -1 && before < w.Main.Size || (w.Left - rule.Right is var after && after > -1 && after < w.Main.Size)));

    /// <summary>
    /// Una lista con una raya debajo de cada fila no la tiene encima de la primera: se la supone. <c>null</c> si las rayas no van todas
    /// a la misma distancia o lo de encima no cae en las mismas columnas que lo de debajo.
    /// </summary>
    private static Rule? Above(List<Rule> lines, IReadOnlyList<Word> words)
    {
        var steps = lines.Zip(lines.Skip(1), (a, b) => b.Box.Top - a.Box.Top).Where(s => s > Thin).ToList();
        if (steps.Count < 2 || steps.Max() - steps.Min() > 2)
        {
            return null;
        }

        var (first, step) = (lines[0], steps.Min());
        var top = first with { Box = new PdfBox(first.Box.Left, first.Box.Top - step, first.Box.Right, first.Box.Top - step), Color = string.Empty };
        return PageReader.Rows(Segment(words, top.Box, first.Box)) is [var own] && PageReader.Rows(Segment(words, first.Box, lines[1].Box)) is [var next, ..]
            && own.Cells() is { Count: > 1 } cells && next.Cells() is var others && others.Count == cells.Count
            && cells.Zip(others).All(c => Math.Abs(c.First[0].Left - c.Second[0].Left) < 2 || Math.Abs(c.First[^1].Right - c.Second[^1].Right) < 2) ? top : null;
    }

    /// <summary>
    /// Las rayas de dentro de una fila con celdas combinadas también parecen una tabla, encima de la suya. Solo cuenta la mayor, que
    /// ya tiene ese texto: con las dos saldría repetido.
    /// </summary>
    private static List<(PdfBox Box, TablePiece Table)> Apart(List<(PdfBox Box, TablePiece Table)> found)
    {
        var apart = new List<PdfBox>();
        foreach (var box in found.Select(t => t.Box).OrderByDescending(b => b.Width * b.Height))
        {
            if (!apart.Exists(a => Math.Min(a.Right, box.Right) - Math.Max(a.Left, box.Left) > Thin && Math.Min(a.Bottom, box.Bottom) - Math.Max(a.Top, box.Top) > Thin))
            {
                apart.Add(box);
            }
        }

        return found.FindAll(t => apart.Contains(t.Box));
    }

    /// <summary>Une los trozos de una misma raya: muchos programas dibujan una por celda.</summary>
    internal static List<Rule> Join(IEnumerable<Rule> rules)
    {
        var joined = new List<Rule>();
        foreach (var rule in rules.OrderBy(r => Math.Round(r.Box.Top)).ThenBy(r => r.Box.Left))
        {
            var at = joined.FindIndex(j => Math.Abs(j.Box.Top - rule.Box.Top) < 1.5 && rule.Box.Left < j.Box.Right + 4 && j.Box.Left < rule.Box.Right + 4);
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

    private static List<Word> Segment(IReadOnlyList<Word> words, PdfBox above, PdfBox below) =>
        [.. words.Where(w => (w.Left + w.Right) / 2 is var x && x > above.Left && x < above.Right && w.Main.Baseline > above.Top && w.Main.Baseline <= below.Bottom)];

    /// <param name="isText">Entre las rayas no hay columnas. Si es falso y no hay tabla, solo le faltan filas.</param>
    private static TablePiece? Read(PdfBox box, List<Rule> rules, List<Rule> down, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<Word> words, out bool isText)
    {
        isText = false;
        var segments = rules.Zip(rules.Skip(1), (a, b) => (Rule: a, Rows: PageReader.Rows(Segment(words, a.Box, b.Box)))).Where(s => s.Rows.Count > 0).ToList();
        var edges = new List<double> { box.Left };

        // Sin rayas verticales, separa las columnas el blanco que las cruza de arriba abajo.
        var rows = segments.SelectMany(s => s.Rows).ToList();
        var covered = new List<(double Left, double Right)>();
        foreach (var cell in rows.SelectMany(r => r.Cells(ColumnGap)).OrderBy(c => c[0].Left))
        {
            if (covered.Count > 0 && cell[0].Left < covered[^1].Right + (cell[0].Main.Size * ColumnGap))
            {
                covered[^1] = (covered[^1].Left, Math.Max(covered[^1].Right, cell[^1].Right));
            }
            else
            {
                covered.Add((cell[0].Left, cell[^1].Right));
            }
        }

        covered = [.. covered.SelectMany(c => Split(c, rows))];
        edges.AddRange(covered.Zip(covered.Skip(1), (a, b) => (a.Right + b.Left) / 2));
        isText = covered.Count < 2;
        if (rows.Count < 2 || rows.Count(r => r.Cells().Count > 1) < 2)
        {
            return null;
        }

        if (edges.Count < 2)
        {
            return null;
        }

        // Cada renglón que empieza en la primera columna es una fila.
        var pitch = RowSplitter.Pitch(segments.Select(s => s.Rows));
        var read = new List<IReadOnlyList<List<Row>>>();
        var lines = new List<Rule?>(); // La raya de encima de cada fila.
        foreach (var (rule, segment) in segments)
        {
            // Lo que hay sobre la segunda raya es el encabezado: una fila, aunque ocupe varios renglones.
            var isHeader = read.Count == 0 && segments.Count > 1 && segment.Count <= 3;
            Row? previous = null;
            foreach (var row in segment)
            {
                var cells = edges.Select(_ => new List<Word>()).ToList();
                foreach (var word in row.Words)
                {
                    cells[Math.Max(0, edges.FindLastIndex(e => e <= (word.Left + word.Right) / 2))].Add(word);
                }

                var parts = cells.ConvertAll(c => c.Count == 0 ? [] : new List<Row> { new(c) });
                if (previous is not null && (isHeader || RowSplitter.Continues(read[^1], parts, [.. edges, box.Right], row.Baseline - previous.Baseline, pitch)))
                {
                    foreach (var (cell, more) in read[^1].Zip(parts))
                    {
                        cell.AddRange(more);
                    }
                }
                else
                {
                    read.Add(parts);
                    lines.Add(previous is null ? rule : null);
                }

                previous = row;
            }
        }

        edges.Add(box.Right);
        lines.Add(rules[^1]);
        return read.Count < 2 ? null : new TablePiece([.. edges.Zip(edges.Skip(1))], read)
        {
            Box = box,
            Lines = [.. lines.Select(l => l is { IsDrawn: false } ? null : l)],
            Sides = down,
            Fills = [.. fills.Where(f => f.Box.Touches(box))],
        };
    }

    /// <summary>
    /// Separa dos columnas pegadas: casi todos los renglones tienen una palabra que empieza en el mismo sitio y ninguna lo
    /// cruza. Pasa cuando una celda llena su columna y el blanco que queda es como el de un espacio.
    /// </summary>
    private static IEnumerable<(double Left, double Right)> Split((double Left, double Right) column, List<Row> rows)
    {
        var words = rows.Select(r => r.Words.Where(w => w.Left >= column.Left - 1 && w.Right <= column.Right + 1).ToList()).Where(r => r.Count > 0).ToList();
        foreach (var x in words.SelectMany(r => r.Skip(1)).Select(w => w.Left).Order())
        {
            var starts = words.Count(r => r.Exists(w => Math.Abs(w.Left - x) < 0.8));
            var gap = words.SelectMany(r => r.Zip(r.Skip(1))).Where(p => Math.Abs(p.Second.Left - x) < 0.8).Select(p => p.Second.Left - p.First.Right).DefaultIfEmpty(0).Min();
            if (starts >= Math.Max(3, words.Count * 0.7) && gap > rows[0].Size * 0.4 && !words.Exists(r => r.Exists(w => w.Left < x - 0.8 && w.Right > x)))
            {
                var left = words.SelectMany(r => r).Where(w => w.Right <= x).Max(w => w.Right);
                return [(column.Left, left), .. Split((x, column.Right), rows)];
            }
        }

        return [column];
    }
}

/// <summary>Decide si un renglón de una tabla sin rayas entre filas sigue la fila de encima o empieza otra.</summary>
internal static class RowSplitter
{
    /// <summary>La distancia más corta entre renglones, que es la de los de una misma celda, y si hay otras mayores.</summary>
    public static (double Least, bool Varies) Pitch(IEnumerable<IReadOnlyList<Row>> segments)
    {
        var steps = segments.SelectMany(s => s.Zip(s.Skip(1), (a, b) => b.Baseline - a.Baseline)).Where(d => d > 1).ToList();
        var least = steps.Count == 0 ? 0 : steps.Min();
        return (least, steps.Exists(d => d > least * 1.12));
    }

    /// <param name="edges">Bordes de las columnas, también el último.</param>
    /// <param name="step">Distancia al renglón anterior.</param>
    public static bool Continues(IReadOnlyList<List<Row>> above, IReadOnlyList<List<Row>> cells, IReadOnlyList<double> edges, double step, (double Least, bool Varies) pitch)
    {
        var size = cells.SelectMany(c => c).Max(r => r.Size);
        if (step > size * 1.7 || (pitch.Varies && step > pitch.Least * 1.12))
        {
            return false;
        }

        if (cells[0].Count == 0)
        {
            return true;
        }

        // Con todos los renglones a la misma distancia, sigue si cada celda se cortó por falta de sitio y alguna, a media frase.
        var pairs = cells.Select((cell, i) => (Cell: cell, Above: above[i], Room: edges[i + 1] - edges[i])).Where(c => c.Cell.Count > 0).ToList();
        return pairs.TrueForAll(p => p.Above.Count > 0 && p.Above[^1] is var last && last.Text[^1] is not '.' && last.Right - last.Left + p.Cell[0].Words[0].Right - p.Cell[0].Words[0].Left + (size * 0.3) > p.Room - (size * 1.2))
            && pairs.Exists(p => char.IsLower(p.Cell[0].Text[0]) && p.Above[^1].Text.Any(char.IsLetter));
    }
}
