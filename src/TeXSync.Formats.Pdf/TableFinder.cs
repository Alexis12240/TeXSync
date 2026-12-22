using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Encuentra las tablas con rayas: varias horizontales con los mismos extremos y, entre ellas, texto en columnas. Las
/// que no tienen rayas las deduce <see cref="ParagraphReader"/> de los renglones.
/// </summary>
internal static class TableFinder
{
    private const double Thin = 3;

    /// <summary>Blanco entre dos columnas, en veces la letra: más que un espacio, también en la letra de máquina.</summary>
    private const double ColumnGap = 0.7;

    public static List<(PdfBox Box, TablePiece Table)> Find(PdfPage page, IReadOnlyList<PdfObject> objects, IReadOnlyList<Word> words)
    {
        var paths = objects.Where(o => o.Kind == PdfObjectKind.Path).Select(o => o.Box).ToList();
        var across = Join(paths.Where(b => b.Height < Thin && b.Width > 6));
        var down = paths.Where(b => b.Width < Thin && b.Height > 5).ToList();
        var found = new List<(PdfBox, TablePiece)>();
        var sets = new List<List<PdfBox>>();
        foreach (var rule in across.Where(r => r.Width > 60 && r.Top > page.Height * 0.06 && r.Top < page.Height * 0.95).OrderBy(r => r.Top))
        {
            if (sets.Find(s => Math.Abs(s[0].Left - rule.Left) < 4 && Math.Abs(s[0].Right - rule.Right) < 4) is { } same)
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
                for (var j = i + 1; j < lines.Count; j++)
                {
                    var box = new PdfBox(lines[i].Left, lines[i].Top, lines[i].Right, lines[j].Bottom);
                    if (Segment(words, lines[j - 1], lines[j]).Count == 0)
                    {
                        continue; // Una raya doble.
                    }

                    if (Read(box, lines[i..(j + 1)], [.. down.Where(d => d.Touches(box, 1))], words, out var isText) is { } read)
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

        return found;
    }

    /// <summary>Une los trozos de una misma raya: muchos programas dibujan una por celda.</summary>
    private static List<PdfBox> Join(IEnumerable<PdfBox> rules)
    {
        var joined = new List<PdfBox>();
        foreach (var rule in rules.OrderBy(r => Math.Round(r.Top)).ThenBy(r => r.Left))
        {
            var at = joined.FindIndex(j => Math.Abs(j.Top - rule.Top) < 1.5 && rule.Left < j.Right + 4 && j.Left < rule.Right + 4);
            if (at < 0)
            {
                joined.Add(rule);
            }
            else
            {
                joined[at] = joined[at].Union(rule);
            }
        }

        return joined;
    }

    private static List<Word> Segment(IReadOnlyList<Word> words, PdfBox above, PdfBox below) =>
        [.. words.Where(w => (w.Left + w.Right) / 2 is var x && x > above.Left && x < above.Right && w.Main.Baseline > above.Top && w.Main.Baseline <= below.Bottom)];

    /// <param name="isText">Entre las rayas no hay columnas. Si es falso y no hay tabla, solo le faltan filas.</param>
    private static TablePiece? Read(PdfBox box, List<PdfBox> rules, List<PdfBox> down, IReadOnlyList<Word> words, out bool isText)
    {
        isText = false;
        var segments = rules.Zip(rules.Skip(1), (a, b) => PageReader.Rows(Segment(words, a, b))).Where(s => s.Count > 0).ToList();
        var edges = new List<double> { box.Left };
        foreach (var x in down.Select(d => (d.Left + d.Right) / 2).Order())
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
            var rows = segments.SelectMany(s => s).ToList();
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
        var perRule = isGrid && (segments.Count >= 3 || segments.TrueForAll(s => s.Count <= 3));
        var read = new List<IReadOnlyList<List<Row>>>();
        foreach (var segment in segments)
        {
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
                            && !down.Exists(d => Math.Abs(((d.Left + d.Right) / 2) - edges[own]) < 4 && d.Top < row.Baseline && d.Bottom > row.Baseline - row.Size);
                        column = isMerged ? column : own;
                        cells[column].Add(word);
                    }
                }

                var lines = cells.ConvertAll(c => c.Count == 0 ? [] : new List<Row> { new(c) });
                if (previous is not null && (perRule || (lines[0].Count == 0 && row.Baseline - previous.Baseline < row.Size * 1.6)))
                {
                    foreach (var (cell, more) in read[^1].Zip(lines))
                    {
                        cell.AddRange(more);
                    }
                }
                else
                {
                    read.Add(lines);
                }

                previous = row;
            }
        }

        edges.Add(box.Right);
        return read.Count < 2 ? null : new TablePiece([.. edges.Zip(edges.Skip(1))], read);
    }
}
