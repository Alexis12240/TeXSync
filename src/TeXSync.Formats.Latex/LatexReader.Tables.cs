using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Tablas: columnas, filas con sus líneas y celdas, que se leen como pequeños cuerpos.
internal sealed partial class LatexReader
{
    private const double CellPadding = 6;

    private sealed record Column(ParagraphAlignment? Alignment, double? Width, bool Flexible, bool RuleBefore, bool RuleAfter);

    private sealed record Cell(Story Story, int Span, int Rows, string? Shading);

    private static readonly Border Rule = new(BorderStyle.Solid, 0.5);

    /// <summary>
    /// Lee la tabla que empieza en <paramref name="from"/>; <paramref name="at"/> es lo que sigue a <c>\begin{…}</c>.
    /// Devuelve <c>null</c> si no tiene filas o no se cierra, y entonces se conserva entera.
    /// </summary>
    private (Table Node, SourceTable Source, int End)? ReadTable(string environment, string signature, int from, int at, int end, Frame frame)
    {
        var range = EnvironmentEnd(environment, at, end);
        if (range.Content < 0 || _depth >= MaxDepth)
        {
            return null;
        }

        var arguments = LatexLexer.Arguments(_s, ref at, range.Content, signature + "m");
        if (arguments[^1] is not { } specification)
        {
            return null;
        }

        double? total = environment is "tabular*" or "tabularx" or "tabulary" && arguments[0] is { } width ? Measure(_s[width]) : null;
        var columns = Columns(_s[specification]);
        var source = new SourceTable { Start = at, End = range.Content };
        var rows = new List<(SourceRow Source, List<Cell> Cells, bool Ruled)>();
        var tailRule = ReadRows(source, rows, columns, at, range.Content, frame);
        if (rows.Count == 0)
        {
            return null;
        }

        var count = Math.Max(columns.Count, rows.Max(r => r.Cells.Sum(c => c.Span)));
        while (columns.Count < count)
        {
            columns.Add(new Column(null, null, false, false, false));
        }

        source.Rows.AddRange(rows.Select(r => r.Source));
        var table = new Table(null, Grid(columns, rows.Select(r => r.Cells), total), Borders(columns, rows.ConvertAll(r => r.Ruled), tailRule), Rows(rows, columns, count, source.HeaderRows))
        {
            Alignment = frame.Alignment ?? (environment == "longtable" ? ParagraphAlignment.Center : ParagraphAlignment.Left),
        };
        return (table, source, range.End);
    }

    /// <summary>Columnas de <c>|l|p{3cm}|*{2}{c}</c>: alineación, ancho y líneas verticales.</summary>
    private List<Column> Columns(string specification)
    {
        var columns = new List<Column>();
        var rule = false;
        for (var i = 0; i < specification.Length && columns.Count < 200;)
        {
            var c = specification[i++];
            switch (c)
            {
                case '|' when columns.Count == 0:
                    rule = true;
                    break;
                case '|':
                    columns[^1] = columns[^1] with { RuleAfter = true };
                    break;
                case 'l' or 'c' or 'r' or 'X' or 'L' or 'C' or 'R' or 'J' or 'S' or 'Y':
                    LatexLexer.Arguments(specification, ref i, specification.Length, "o");
                    columns.Add(new Column(char.ToLowerInvariant(c) switch { 'c' or 's' => ParagraphAlignment.Center, 'r' => ParagraphAlignment.Right, _ => null }, null, c is 'X' or 'Y', rule && columns.Count == 0, false));
                    break;
                case 'p' or 'm' or 'b':
                    var width = LatexLexer.Arguments(specification, ref i, specification.Length, "m")[0];
                    columns.Add(new Column(null, width is { } w ? Measure(specification[w]) : null, false, rule && columns.Count == 0, false));
                    break;
                case '@' or '!' or '>' or '<':
                    LatexLexer.Arguments(specification, ref i, specification.Length, "m");
                    break;
                case '*':
                    var repeated = LatexLexer.Arguments(specification, ref i, specification.Length, "mm");
                    if (repeated[0] is { } times && repeated[1] is { } inner && int.TryParse(specification[times], out var n))
                    {
                        var piece = Columns(specification[inner]);
                        for (var k = 0; k < Math.Min(n, 100); k++)
                        {
                            columns.AddRange(piece);
                        }
                    }

                    break;
            }
        }

        if (rule && columns.Count > 0)
        {
            columns[0] = columns[0] with { RuleBefore = true };
        }

        return columns;
    }

    /// <summary>Lee las filas; devuelve si hay una línea bajo la última.</summary>
    private bool ReadRows(SourceTable source, List<(SourceRow Source, List<Cell> Cells, bool Ruled)> rows, List<Column> columns, int at, int end, Frame frame)
    {
        var start = at;
        var headStart = -1; // Primera fila tras \endfirsthead o \endhead: la cabecera repetida no es otra fila del documento.
        while (true)
        {
            var ruled = false;
            at = ReadRowLead(at, end, ref ruled, out var mark);
            if (mark is not null)
            {
                if (headStart >= 0 && rows.Count > headStart)
                {
                    start = rows[headStart].Source.Start;
                    rows.RemoveRange(headStart, rows.Count - headStart);
                }

                if (headStart < 0 && mark is "endfirsthead" or "endhead" && source.HeaderRows == 0)
                {
                    source.HeaderRows = rows.Count;
                }

                headStart = rows.Count;
                if (at < end)
                {
                    continue;
                }
            }

            if (at >= end)
            {
                return ruled;
            }

            var content = at;
            var row = new List<Cell>();
            var terminated = false;
            while (true)
            {
                var stop = CellEnd(at, end, out var next, out var last);
                var column = row.Sum(c => c.Span);
                row.Add(ReadCell(at, stop, column < columns.Count ? columns[column] : null, frame));
                at = next;
                if (last)
                {
                    terminated = next > stop;
                    break;
                }
            }

            if (!terminated && row.Count == 1 && row[0].Story.Blocks is [{ Node: Paragraph { Inlines.IsEmpty: true } }])
            {
                return ruled; // Tras el último «\\» solo quedaban espacios.
            }

            var fragment = new SourceRow { Start = start, Content = content, End = at, IsTerminated = terminated };
            fragment.Cells.AddRange(row.Select(c => c.Story));
            rows.Add((fragment, row, ruled));
            start = at;
        }
    }

    /// <summary>
    /// Lo que precede a una fila: líneas, espacio, color y las marcas de cabecera de <c>longtable</c>. Se detiene tras una
    /// marca y la devuelve en <paramref name="mark"/>.
    /// </summary>
    private int ReadRowLead(int at, int end, ref bool ruled, out string? mark)
    {
        mark = null;
        while (at < end)
        {
            if (LatexLexer.IsSpace(_s[at]))
            {
                at = LatexLexer.Spaces(_s, at, end, out _);
                continue;
            }

            if (_s[at] == '%')
            {
                at = LatexLexer.Comment(_s, at, end);
                continue;
            }

            if (_s[at] != '\\')
            {
                return at;
            }

            var name = LatexLexer.Command(_s, at, end, out var next);
            switch (name)
            {
                case "hline" or "toprule" or "midrule" or "bottomrule" or "specialrule" or "hhline":
                    LatexLexer.Arguments(_s, ref next, end, name switch { "hline" => string.Empty, "specialrule" => "mmm", "hhline" => "m", _ => "o" });
                    ruled = true;
                    break;
                case "cline" or "addlinespace" or "cmidrule" or "morecmidrules" or "noalign" or "rowcolor" or "arrayrulecolor" or "rowcolors" or "arrayrulewidth" or "arraystretch":
                    LatexLexer.Arguments(_s, ref next, end, name switch
                    {
                        "cmidrule" => "opm", "addlinespace" => "o", "rowcolor" => "omoo", "arrayrulecolor" => "om", "rowcolors" => "ommm", "morecmidrules" => string.Empty, _ => "m",
                    });
                    break;
                case "caption" or "label":
                    LatexLexer.Arguments(_s, ref next, end, "*om");
                    if (LatexLexer.Spaces(_s, next, end, out _) is var after && LatexLexer.Is(_s, after, end, "\\\\"))
                    {
                        next = after + 2;
                    }

                    break;
                case "endfirsthead" or "endhead" or "endfoot" or "endlastfoot":
                    mark = name;
                    return next;
                default:
                    return at;
            }

            at = next;
        }

        return at;
    }

    /// <summary>Fin del contenido de una celda: <c>&amp;</c> o <c>\\</c> fuera de llaves, entornos y fórmulas.</summary>
    private int CellEnd(int at, int end, out int next, out bool last)
    {
        while (at < end)
        {
            var c = _s[at];
            if (c == '&')
            {
                next = at + 1;
                last = false;
                return at;
            }

            if (c == '{')
            {
                at = LatexLexer.CloseBrace(_s, at, end) is > 0 and var brace ? brace + 1 : at + 1;
            }
            else if (c == '%')
            {
                at = LatexLexer.Comment(_s, at, end);
            }
            else if (c == '\\')
            {
                var from = at;
                var name = LatexLexer.Command(_s, at, end, out at);
                if (name is "\\" or "tabularnewline")
                {
                    next = at;
                    if (next < end && _s[next] is '*' or '[')
                    {
                        LatexLexer.Arguments(_s, ref next, end, "*o");
                    }

                    last = true;
                    return from;
                }

                if (name == "begin")
                {
                    at = EnvironmentEnd(Environment(ref at, end), at, end) is { Content: >= 0 } range ? range.End : at;
                }
            }
            else
            {
                at++;
            }
        }

        next = end;
        last = true;
        return end;
    }

    private Cell ReadCell(int at, int end, Column? column, Frame frame)
    {
        var (span, rows) = (1, 1);
        string? shading = null;
        var alignment = column?.Alignment;

        // \multicolumn, \multirow y \cellcolor envuelven o preceden al contenido: este es lo de dentro.
        while (true)
        {
            at = SkipBlank(at, end);
            if (at >= end || _s[at] != '\\')
            {
                break;
            }

            var name = LatexLexer.Command(_s, at, end, out var next);
            if (name == "cellcolor")
            {
                var color = LatexLexer.Arguments(_s, ref next, end, "om");
                shading = Color(color[0], color[1]) ?? shading;
                at = next;
                continue;
            }

            if (name is not ("multicolumn" or "multirow"))
            {
                break;
            }

            var arguments = LatexLexer.Arguments(_s, ref next, end, name == "multicolumn" ? "mmm" : "omomom");
            if (arguments[^1] is not { } content || SkipBlank(next, end) < end)
            {
                break;
            }

            if (name == "multicolumn")
            {
                span = int.TryParse(_s[arguments[0]!.Value], out var n) ? Math.Clamp(n, 1, 200) : 1;
                alignment = Columns(_s[arguments[1]!.Value]) is [var own, ..] ? own.Alignment : alignment;
            }
            else
            {
                rows = int.TryParse(_s[arguments[1]!.Value], out var n) ? Math.Clamp(n, 1, 1000) : 1;
            }

            (at, end) = (content.Start.Value, content.End.Value);
        }

        while (end > at && LatexLexer.IsSpace(_s[end - 1]))
        {
            end--;
        }

        var story = new Story { Start = Math.Min(at, end), End = end };
        _depth++;
        ReadStory(story, new Frame { Name = string.Empty, Scope = null, Format = frame.Format, Alignment = alignment, Stretch = _lineSpread });
        _depth--;
        if (story.Blocks.Count == 0)
        {
            var empty = new SourceBlock { Story = story, Index = 0, Node = new Paragraph(null, []) { Alignment = alignment }, Scope = null, Start = end, End = end, Ambient = frame.Format };
            empty.Node = _source.Register(empty.Node, empty);
            story.Blocks.Add(empty);
        }

        return new Cell(story, span, rows, shading);
    }

    private int SkipBlank(int at, int end)
    {
        while (at < end && (LatexLexer.IsSpace(_s[at]) || _s[at] == '%'))
        {
            at = _s[at] == '%' ? LatexLexer.Comment(_s, at, end) : at + 1;
        }

        return Math.Min(at, end);
    }

    private ImmutableArray<TableRow> Rows(List<(SourceRow Source, List<Cell> Cells, bool Ruled)> rows, List<Column> columns, int count, int headers)
    {
        var merged = new int[count]; // Filas que le quedan a la combinación vertical de cada columna.
        var insideRules = InsideRules(rows.ConvertAll(r => r.Ruled));
        var result = ImmutableArray.CreateBuilder<TableRow>(rows.Count);
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = ImmutableArray.CreateBuilder<TableCell>();
            var column = 0;
            foreach (var cell in rows[r].Cells)
            {
                var span = Math.Min(cell.Span, count - column);
                if (span <= 0)
                {
                    break;
                }

                var merge = VerticalMerge.None;
                if (merged[column] > 0)
                {
                    merge = VerticalMerge.Continue;
                }
                else if (cell.Rows > 1)
                {
                    merge = VerticalMerge.Restart;
                    Array.Fill(merged, Math.Min(cell.Rows, rows.Count - r), column, span);
                }

                // Una línea que solo está bajo algunas filas (booktabs: bajo la cabecera) es borde de sus celdas.
                var below = r + 1 < rows.Count && rows[r + 1].Ruled && !insideRules;
                var node = new TableCell([.. cell.Story.Blocks.Select(b => (Block)b.Node)], span, merge, below ? new BorderSet(Bottom: Rule) : default) { Shading = cell.Shading };
                cells.Add(_source.Register(node, cell.Story));
                column += span;
            }

            for (; column < count; column++)
            {
                cells.Add(new TableCell([new Paragraph(null, []) { Alignment = columns[column].Alignment }])); // LaTeX deja acabar la fila antes.
            }

            for (var c = 0; c < count; c++)
            {
                merged[c] = Math.Max(0, merged[c] - 1);
            }

            result.Add(_source.Register(new TableRow(cells.ToImmutable()) { RepeatHeader = r < headers }, rows[r].Source));
        }

        return result.ToImmutable();
    }

    /// <summary>¿Hay línea entre todas las filas?</summary>
    private static bool InsideRules(List<bool> ruled) => ruled.Count > 1 && ruled.Skip(1).All(r => r);

    private static BorderSet Borders(List<Column> columns, List<bool> ruled, bool tailRule)
    {
        static Border? On(bool rule) => rule ? Rule : null;
        return new BorderSet(
            Top: On(ruled[0]),
            Bottom: On(tailRule),
            Left: On(columns[0].RuleBefore),
            Right: On(columns[^1].RuleAfter),
            InsideHorizontal: On(InsideRules(ruled)),
            InsideVertical: On(columns.Take(columns.Count - 1).Any(c => c.RuleAfter)));
    }

    /// <summary>
    /// Ancho de las columnas. LaTeX ajusta las de <c>l</c>, <c>c</c> y <c>r</c> a su texto más largo: aquí se estima por
    /// el número de caracteres y se reduce si la tabla no cabe.
    /// </summary>
    private ImmutableArray<Length> Grid(List<Column> columns, IEnumerable<List<Cell>> rows, double? total)
    {
        var widths = new double[columns.Count];
        foreach (var row in rows)
        {
            var column = 0;
            foreach (var cell in row)
            {
                if (cell.Span == 1 && column < widths.Length)
                {
                    var characters = cell.Story.Blocks.Max(b => ((Block)b.Node).PlainText.Split('\n').Max(l => l.Length) + (b.Inlines.Count(i => i.Node is Equation) * 6));
                    widths[column] = Math.Max(widths[column], (characters * _fontSize * 0.5) + 4);
                }

                column += cell.Span;
            }
        }

        for (var i = 0; i < widths.Length; i++)
        {
            widths[i] = (columns[i].Width ?? Math.Max(12, widths[i])) + (2 * CellPadding);
        }

        var limit = total ?? LineWidth;
        var flexible = columns.Count(c => c.Flexible);
        var rest = limit - widths.Where((_, i) => !columns[i].Flexible).Sum();
        if (flexible > 0 && rest > 0)
        {
            widths = [.. widths.Select((w, i) => columns[i].Flexible ? rest / flexible : w)];
        }

        var factor = widths.Sum() > limit ? limit / widths.Sum() : 1;
        return [.. widths.Select(w => Length.FromPoints(Math.Round(w * factor, 1)))];
    }
}
