using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Encuentra las tablas con rayas: varias horizontales con los mismos extremos y, entre ellas, texto en columnas. Las
/// que no tienen rayas las deduce <see cref="ParagraphReader"/> de los renglones.
/// </summary>
internal static class TableFinder
{
    public const double Thin = 3;

    /// <summary>Blanco entre dos columnas, en veces la letra: más que un espacio, también en la letra de máquina.</summary>
    private const double ColumnGap = 0.7;

    public static List<(PdfBox Box, TablePiece Table)> Find(PdfPage page, IReadOnlyList<Rule> rules, IReadOnlyList<(PdfBox Box, string Color)> fills, IReadOnlyList<Word> words)
    {
        var across = Join(rules.Where(r => r.Box.Height < Thin && r.Box.Width > 6));
        var down = rules.Where(r => r.Box.Width < Thin && r.Box.Height > 5).ToList();
        var found = new List<(PdfBox, TablePiece)>();
        var sets = new List<List<Rule>>();

        // Una raya en el margen es de un encabezado o un pie, salvo que de ella salgan las verticales de una tabla.
        bool IsInText(PdfBox line) => (line.Top > page.Height * 0.06 && line.Top < page.Height * 0.95) || down.Count(d => d.Box.Left > line.Left - 2 && d.Box.Right < line.Right + 2 && (Math.Abs(d.Box.Top - line.Top) < 2 || Math.Abs(d.Box.Bottom - line.Bottom) < 2)) > 1;
        foreach (var rule in across.Where(r => r.Box.Width > 60 && IsInText(r.Box)).OrderBy(r => r.Box.Top))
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
            for (var i = 0; i + 1 < lines.Count; i++)
            {
                // Se alarga la tabla mientras lo que hay entre dos rayas siga teniendo columnas.
                var table = (Box: default(PdfBox), Read: (TablePiece?)null);
                var last = i;
                bool? isClosed = null;
                for (var j = i + 1; j < lines.Count; j++)
                {
                    var box = new PdfBox(lines[i].Box.Left, lines[i].Box.Top, lines[i].Box.Right, lines[j].Box.Bottom);
                    if (Segment(words, lines[j - 1].Box, lines[j].Box).Count == 0)
                    {
                        continue; // Una raya doble.
                    }

                    // Entre dos tablas seguidas de los mismos extremos hay texto sin rayas a los lados.
                    var hasSides = HasSides(down, lines[j - 1].Box, lines[j].Box);
                    if (hasSides != (isClosed ??= hasSides))
                    {
                        break;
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

        // Las rayas cortas de unas celdas divididas parecen otra tabla dentro de la suya.
        return [.. found.Where(f => !found.Exists(o => o.Item1.Width > f.Item1.Width + 4 && o.Item1.Left < f.Item1.Left + 2 && o.Item1.Right > f.Item1.Right - 2 && o.Item1.Top < f.Item1.Top + 2 && o.Item1.Bottom > f.Item1.Bottom - 2))];
    }

    /// <summary>¿Hay rayas verticales entre esas dos horizontales?</summary>
    private static bool HasSides(List<Rule> down, PdfBox above, PdfBox below)
    {
        var middle = (above.Bottom + below.Top) / 2;
        return down.Exists(d => d.Box.Top < middle && d.Box.Bottom > middle && d.Box.Right > above.Left - 2 && d.Box.Left < above.Right + 2);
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
        foreach (var x in down.Select(d => (d.Box.Left + d.Box.Right) / 2).Order())
        {
            if (x > edges[^1] + 4 && x < box.Right - 4)
            {
                edges.Add(x);
            }
        }

        var isGrid = edges.Count > 1;
        if (!isGrid)
        {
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
        }

        if (edges.Count < 2)
        {
            return null;
        }

        // Con una raya bajo cada fila, la fila es lo que hay entre dos; si no, cada renglón que empieza en la primera columna.
        var perRule = isGrid && (segments.Count >= 3 || segments.TrueForAll(s => s.Rows.Count <= 3));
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
                foreach (var chunk in row.Cells())
                {
                    var column = -1;
                    foreach (var word in chunk)
                    {
                        var own = Math.Max(0, edges.FindLastIndex(e => e <= (word.Left + word.Right) / 2));

                        // Una celda combinada no tiene raya donde acaba la columna: su texto queda junto en la primera.
                        var isMerged = isGrid && column >= 0 && own > column
                            && !down.Exists(d => Math.Abs(((d.Box.Left + d.Box.Right) / 2) - edges[own]) < 4 && d.Box.Top < row.Baseline && d.Box.Bottom > row.Baseline - row.Size);
                        column = isMerged ? column : own;
                        cells[column].Add(word);
                    }
                }

                var parts = cells.ConvertAll(c => c.Count == 0 ? [] : new List<Row> { new(c) });
                if (previous is not null && (perRule || isHeader || RowSplitter.Continues(read[^1], parts, [.. edges, box.Right], row.Baseline - previous.Baseline, pitch)))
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
            Lines = lines,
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
