using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Tablas: columnas, filas con sus líneas y celdas, que se leen como pequeños cuerpos.
internal sealed partial class LatexReader
{
    /// <summary>Una columna: su alineación, su ancho si lo dice, las líneas a sus lados y lo que <c>&gt;{…}</c> pone en cada celda.</summary>
    private sealed record Column(ParagraphAlignment? Alignment, double? Width, bool Flexible, bool RuleBefore, bool RuleAfter)
    {
        /// <summary>Órdenes que van delante de cada celda (<c>\bfseries</c>, <c>\columncolor{…}</c>).</summary>
        public string Code { get; init; } = string.Empty;

        public CellAlignment Vertical { get; init; }

        /// <summary>Aire a cada lado: <c>\tabcolsep</c>, o lo que ponga <c>@{…}</c>.</summary>
        public double Left { get; init; }

        public double Right { get; init; }

        /// <summary>Lo que falta hasta el ancho de la tabla se reparte (<c>\extracolsep{\fill}</c>).</summary>
        public bool Fills { get; init; }
    }

    private sealed record Cell(Story Story, int Span, int Rows, string? Shading)
    {
        /// <summary>Las líneas de su <c>\multicolumn</c>, que mandan sobre las de la columna.</summary>
        public Column? Own { get; init; }

        public CellAlignment Vertical { get; init; }
    }

    /// <summary>Las líneas que hay encima de una fila (o bajo la última), su color y el espacio que piden.</summary>
    private sealed class RowLead
    {
        /// <summary>Tramos de línea, por columnas contadas desde 1; una entera llega hasta el máximo.</summary>
        public List<(int From, int To, Border Line)> Rules { get; } = [];

        public string? Shading { get; set; }

        /// <summary>Espacio entre la fila de encima y la línea, y entre la línea y esta fila (los de booktabs).</summary>
        public double Above { get; set; }

        public double Below { get; set; }

        public bool IsRuled => Rules.Exists(r => r is { From: 1, To: int.MaxValue });

        public Border? At(int column)
        {
            Border? found = null;
            foreach (var (from, to, line) in Rules)
            {
                if (column + 1 >= from && column + 1 <= to)
                {
                    found = found is { Style: BorderStyle.Solid } ? line with { Style = BorderStyle.DoubleLine } : line;
                }
            }

            return found;
        }
    }

    private static readonly Border Rule = new(BorderStyle.Solid, 0.5);

    /// <summary>Medidas de las tablas, que valen hasta que se cierra el entorno donde se cambian.</summary>
    /// <param name="Stretch"><c>\arraystretch</c>.</param>
    /// <param name="Padding"><c>\tabcolsep</c>.</param>
    /// <param name="Extra"><c>\extrarowheight</c>.</param>
    /// <param name="Colors">Los de <c>\rowcolors</c>: desde qué fila, el de las impares y el de las pares.</param>
    private sealed record TableLook(double Stretch = 1, double Padding = 6, double Extra = 0, (int From, string? Odd, string? Even)? Colors = null, string? RuleColor = null);

    private TableLook _tables = new();

    private readonly Dictionary<string, (int Arguments, string Body)> _columnTypes = new(StringComparer.Ordinal);

    /// <summary>Anota lo que una orden cambia de las tablas; <c>false</c>, sin avanzar, si es otra cosa.</summary>
    private bool TableOrder(string name, ref int next, int end)
    {
        var at = next;
        string Text(Range? range) => range is { } r ? _s[r].Trim() : string.Empty;
        TableLook? look = null;
        switch (name)
        {
            case "renewcommand" when LatexLexer.Arguments(_s, ref at, end, "*moom") is var given && Text(given[1]) == "\\arraystretch":
                look = double.TryParse(Text(given[4]), NumberStyles.Float, CultureInfo.InvariantCulture, out var stretch) && stretch is > 0.1 and < 10 ? _tables with { Stretch = stretch } : null;
                break;

            case "def" when LatexLexer.Is(_s, LatexLexer.Blank(_s, at, end), end, "\\arraystretch"):
                look = LatexLexer.Arguments(_s, ref at, end, "mm") is [_, { } factor] && double.TryParse(Text(factor), NumberStyles.Float, CultureInfo.InvariantCulture, out var defined) && defined is > 0.1 and < 10
                    ? _tables with { Stretch = defined } : null;
                break;

            case "setlength" when LatexLexer.Arguments(_s, ref at, end, "mm") is [{ } target, { } amount] && Natural(_s[amount]) is { } points:
                look = Text(target).Trim('\\') switch { "tabcolsep" => _tables with { Padding = points }, "extrarowheight" => _tables with { Extra = points }, _ => null };
                break;

            case "tabcolsep" or "extrarowheight" when LatexLexer.Arguments(_s, ref at, end, "d")[0] is { } dimension && Natural(_s[dimension].TrimStart('=', ' ')) is { } width:
                look = name == "tabcolsep" ? _tables with { Padding = width } : _tables with { Extra = width };
                break;

            case "rowcolors":
                var colors = LatexLexer.Arguments(_s, ref at, end, "*ommm");
                look = int.TryParse(Text(colors[2]), out var first) ? _tables with { Colors = (first, Color(null, colors[3]), Color(null, colors[4])) } : null;
                break;

            case "arrayrulecolor":
                var line = LatexLexer.Arguments(_s, ref at, end, "om");
                look = _tables with { RuleColor = Color(line[0], line[1]) is { } painted && painted != "000000" ? painted : null };
                break;
        }

        if (look is null)
        {
            return false;
        }

        _tables = look;
        next = at;
        return true;
    }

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
        var columns = Columns(Untyped(_s[specification]));
        var source = new SourceTable { Start = at, End = range.Content };
        var rows = new List<TableLine>();
        var tail = ReadRows(source, rows, columns, at, range.Content, frame);
        if (rows.Count == 0)
        {
            return null;
        }

        var count = Math.Max(columns.Count, rows.Max(r => r.Cells.Sum(c => c.Span)));
        while (columns.Count < count)
        {
            columns.Add(new Column(null, null, false, false, false) { Left = _tables.Padding, Right = _tables.Padding });
        }

        source.Rows.AddRange(rows.Select(r => r.Source));
        var leads = rows.ConvertAll(r => r.Lead);
        leads.Add(tail);
        AirRows(rows, leads, frame, range.End);
        var grid = Grid(columns, rows.Select(r => r.Cells), total);
        var borders = Borders(columns, leads);
        var padding = Length.FromPoints(_tables.Padding);
        var alignment = frame.Alignment ?? (environment == "longtable" ? ParagraphAlignment.Center : ParagraphAlignment.Left);
        var table = new Table(null, grid, borders, Rows(rows, leads, columns, count, source.HeaderRows, borders))
        {
            // Una más ancha que el texto no se centra: LaTeX la empieza en el margen.
            Alignment = alignment == ParagraphAlignment.Center && grid.Sum(w => w.Points) > LineWidth + 0.5 ? ParagraphAlignment.Left : alignment,
            Margins = new CellMargins(padding, null, padding, null),
        };
        return (table, source, range.End);
    }

    private sealed record TableLine(SourceRow Source, List<Cell> Cells, RowLead Lead)
    {
        /// <summary>Espacio que pide su <c>\\[4pt]</c>.</summary>
        public double After { get; init; }
    }

    /// <summary>
    /// El aire de cada fila: LaTeX da a la primera línea siete décimas del alto de la fila y a la última, tres; lo que
    /// <c>\arraystretch</c> y booktabs añaden va encima y debajo del texto.
    /// </summary>
    private void AirRows(List<TableLine> rows, List<RowLead> leads, Frame frame, int end)
    {
        var pitch = frame.Stretch * (frame.Format.Size is { } size ? PitchOf(size) : NormalLine);

        // Una tabla dentro de un flotante tampoco se parte; la leyenda que la siga va con ella.
        var scope = frame.Scope;
        while (scope is { IsFloat: false })
        {
            scope = scope.Outer;
        }

        var isFloat = scope is not null && _depth == 0 && _kind != DocumentKind.Presentation;
        var follows = isFloat && _s.IndexOf("\\end{" + scope!.Name + "}", end, StringComparison.Ordinal) is > 0 and var close && _s.IndexOf("\\caption", end, close - end, StringComparison.Ordinal) >= 0;
        for (var r = 0; r < rows.Count; r++)
        {
            var above = (0.7 * (_tables.Stretch - 1) * pitch) + _tables.Extra + leads[r].Below;
            var below = (0.3 * (_tables.Stretch - 1) * pitch) + rows[r].After + leads[r + 1].Above;
            var keeps = isFloat && (r + 1 < rows.Count || follows);
            foreach (var cell in rows[r].Cells)
            {
                foreach (var block in keeps ? cell.Story.Blocks : [])
                {
                    if (block.Node is Paragraph line)
                    {
                        Rewrite(block, line with { Format = line.Format with { KeepWithNext = true } });
                    }
                }

                if (cell.Story.Blocks is [{ Node: Paragraph first } opening, ..])
                {
                    Rewrite(opening, first with { Format = first.Format with { SpaceBefore = Spaced((first.Format.SpaceBefore ?? 0) + above) } });
                }

                if (cell.Story.Blocks is [.., { Node: Paragraph last } closing])
                {
                    Rewrite(closing, last with { Format = last.Format with { SpaceAfter = Spaced(below) ?? (_parSkip > 0 ? 0 : null) } });
                }
            }
        }

        static double? Spaced(double points) => points > 0.05 ? Math.Round(points, 1) : null;
    }

    /// <summary>Cambia un nodo recién leído, que sigue siendo el de su archivo.</summary>
    private static void Rewrite(SourceBlock block, Block node) => block.Node = node with { Origin = new Origin(block.Node.Origin!.Key, node.Fingerprint) };

    /// <summary>La especificación con los tipos de columna del documento (<c>\newcolumntype</c>) ya desarrollados.</summary>
    private string Untyped(string specification, int depth = 0)
    {
        if (_columnTypes.Count == 0 || depth > 8)
        {
            return specification;
        }

        var result = new System.Text.StringBuilder();
        var changed = false;
        for (var i = 0; i < specification.Length;)
        {
            var c = specification[i];
            if (c == '{' && LatexLexer.CloseBrace(specification, i, specification.Length) is > 0 and var close)
            {
                // Dentro de *{3}{…} sí hay columnas; en las demás llaves, medidas u órdenes.
                result.Append(specification, i, close + 1 - i);
                i = close + 1;
                continue;
            }

            i++;
            if (c == '*' && LatexLexer.Arguments(specification, ref i, specification.Length, "mm") is [{ } times, { } inner])
            {
                result.Append("*{").Append(specification[times]).Append("}{").Append(Untyped(specification[inner], depth + 1)).Append('}');
                continue;
            }

            if (!_columnTypes.TryGetValue(c.ToString(), out var type))
            {
                result.Append(c);
                continue;
            }

            var body = type.Body;
            var values = LatexLexer.Arguments(specification, ref i, specification.Length, new string('m', type.Arguments));
            for (var k = 0; k < values.Length; k++)
            {
                body = body.Replace("#" + (k + 1).ToString(CultureInfo.InvariantCulture), values[k] is { } value ? specification[value] : string.Empty, StringComparison.Ordinal);
            }

            result.Append(body);
            changed = true;
        }

        return changed ? Untyped(result.ToString(), depth + 1) : result.ToString();
    }

    /// <summary>Columnas de <c>|l|p{3cm}|*{2}{c}</c>: alineación, ancho y líneas verticales.</summary>
    private List<Column> Columns(string specification)
    {
        var columns = new List<Column>();
        var rule = false;
        var fills = false;
        var code = string.Empty;
        double? before = null; // Lo que un @{…} deja a la izquierda de la columna que viene.
        void Add(ParagraphAlignment? alignment, double? width = null, bool flexible = false, CellAlignment vertical = CellAlignment.Top)
        {
            columns.Add(new Column(alignment, width, flexible, rule && columns.Count == 0, false)
            {
                Code = code, Vertical = vertical, Left = before ?? _tables.Padding, Right = _tables.Padding, Fills = fills && columns.Count > 0,
            });
            (code, before) = (string.Empty, null);
        }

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
                    Add(char.ToLowerInvariant(c) switch { 'c' or 's' => ParagraphAlignment.Center, 'r' => ParagraphAlignment.Right, _ => null }, flexible: c is 'X' or 'Y');
                    break;
                case 'p' or 'm' or 'b' or 'w' or 'W':
                    var aligned = c is 'w' or 'W' ? LatexLexer.Arguments(specification, ref i, specification.Length, "m")[0] : null;
                    var width = LatexLexer.Arguments(specification, ref i, specification.Length, "m")[0];
                    Add(aligned is { } side ? specification[side].Trim() switch { "c" => ParagraphAlignment.Center, "r" => ParagraphAlignment.Right, _ => null } : null,
                        width is { } w ? Measure(specification[w]) : null, vertical: c switch { 'm' => CellAlignment.Center, 'b' => CellAlignment.Bottom, _ => CellAlignment.Top });
                    break;
                case '>':
                    code += LatexLexer.Arguments(specification, ref i, specification.Length, "m")[0] is { } declared ? specification[declared] : string.Empty;
                    break;
                case '@' or '!':
                    var between = LatexLexer.Arguments(specification, ref i, specification.Length, "m")[0] is { } inserted ? specification[inserted] : string.Empty;
                    fills |= between.Contains("extracolsep", StringComparison.Ordinal);
                    if (c == '@' && !between.Contains("extracolsep", StringComparison.Ordinal))
                    {
                        var gap = between.IndexOf("\\hspace", StringComparison.Ordinal) is >= 0 and var start && start + "\\hspace".Length is var argument
                            && LatexLexer.Arguments(between, ref argument, between.Length, "*m")[1] is { } space ? Measure(between[space]) ?? 0 : 0;
                        before = columns.Count == 0 ? gap : gap / 2;
                        if (columns.Count > 0)
                        {
                            columns[^1] = columns[^1] with { Right = gap / 2 };
                        }
                    }

                    break;
                case '<':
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

    /// <summary>Lo que ponen a cada celda las órdenes de su columna: formato, alineación y fondo.</summary>
    private (RunFormat Format, ParagraphAlignment? Alignment, string? Shading) ColumnLook(Column? column, RunFormat format)
    {
        var (alignment, shading) = (column?.Alignment, default(string));
        var code = column?.Code ?? string.Empty;
        for (var at = 0; at < code.Length;)
        {
            if (code[at] != '\\')
            {
                at++;
                continue;
            }

            var name = LatexLexer.Command(code, at, code.Length, out at);
            if (name == "columncolor")
            {
                var color = LatexLexer.Arguments(code, ref at, code.Length, "omoo");
                shading = Color(code, color[0], color[1]);
            }
            else if (IsDeclaration(name))
            {
                format = Declare(code, name, format, ref at, code.Length);
            }
            else
            {
                alignment = AlignmentOf(name) ?? alignment;
            }
        }

        return (format, alignment, shading);
    }

    private static ParagraphAlignment? AlignmentOf(string command) => command switch
    {
        "centering" or "Centering" => ParagraphAlignment.Center,
        "raggedright" or "RaggedRight" => ParagraphAlignment.Left,
        "raggedleft" or "RaggedLeft" => ParagraphAlignment.Right,
        "justifying" => ParagraphAlignment.Justify,
        _ => null,
    };

    /// <summary>Lee las filas; devuelve lo que hay bajo la última.</summary>
    private RowLead ReadRows(SourceTable source, List<TableLine> rows, List<Column> columns, int at, int end, Frame frame)
    {
        var start = at;
        var headStart = -1; // Primera fila tras \endfirsthead o \endhead: la cabecera repetida no es otra fila del documento.
        RowLead? headed = null;
        while (true)
        {
            var lead = headed ?? new RowLead(); // La línea que cierra la cabecera va encima de la primera fila.
            headed = null;
            at = ReadRowLead(at, end, lead, out var mark);
            if (mark is not null)
            {
                headed = mark is "endfirsthead" or "endhead" ? new RowLead() : null;
                headed?.Rules.AddRange(lead.Rules);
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
                return lead;
            }

            var content = at;
            var row = new List<Cell>();
            var terminated = false;
            var after = 0d;
            while (true)
            {
                var stop = CellEnd(at, end, out var next, out var last);
                var column = row.Sum(c => c.Span);
                row.Add(ReadCell(at, stop, column < columns.Count ? columns[column] : null, frame));
                at = next;
                if (last)
                {
                    terminated = next > stop;
                    after = terminated && _s.IndexOf('[', stop, next - stop) is >= 0 and var skip ? Measure(_s[(skip + 1)..(next - 1)]) ?? 0 : 0;
                    break;
                }
            }

            if (!terminated && row.Count == 1 && row[0].Story.Blocks is [{ Node: Paragraph { Inlines.IsEmpty: true } }])
            {
                return lead; // Tras el último «\\» solo quedaban espacios.
            }

            var fragment = new SourceRow { Start = start, Content = content, End = at, IsTerminated = terminated };
            fragment.Cells.AddRange(row.Select(c => c.Story));
            rows.Add(new TableLine(fragment, row, lead) { After = after });
            start = at;
        }
    }

    /// <summary>
    /// Lo que precede a una fila: líneas, espacio, color y las marcas de cabecera de <c>longtable</c>. Se detiene tras una
    /// marca y la devuelve en <paramref name="mark"/>.
    /// </summary>
    private int ReadRowLead(int at, int end, RowLead lead, out string? mark)
    {
        mark = null;
        var ex = 0.43 * NormalSize;
        void Line(double width, int from = 1, int to = int.MaxValue) => lead.Rules.Add((from, to, Rule with { WidthPoints = width, Color = _tables.RuleColor }));
        void Span(Range? columns, double width)
        {
            if (columns is { } given && _s[given].Split('-') is [var a, var b] && int.TryParse(a, out var first) && int.TryParse(b, out var last))
            {
                Line(width, first, last);
            }
        }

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
                case "hline" or "firsthline" or "lasthline" or "Xhline" or "specialrule":
                    LatexLexer.Arguments(_s, ref next, end, name switch { "Xhline" => "m", "specialrule" => "mmm", _ => string.Empty });
                    Line(Rule.WidthPoints);
                    break;
                case "toprule" or "midrule" or "bottomrule":
                    LatexLexer.Arguments(_s, ref next, end, "o");
                    Line(name == "midrule" ? 0.5 : 0.875);
                    (lead.Above, lead.Below) = (name == "toprule" ? lead.Above : 0.4 * ex, 0.65 * ex);
                    break;
                case "hhline":
                    var pattern = LatexLexer.Arguments(_s, ref next, end, "m")[0] is { } drawn ? _s[drawn].Where(c => c is '-' or '=' or '~').ToList() : [];
                    if (pattern.TrueForAll(c => c != '~'))
                    {
                        Line(Rule.WidthPoints);
                        break;
                    }

                    for (var i = 0; i < pattern.Count; i++)
                    {
                        if (pattern[i] != '~')
                        {
                            Line(Rule.WidthPoints, i + 1, i + 1);
                        }
                    }

                    break;
                case "cline":
                    Span(LatexLexer.Arguments(_s, ref next, end, "m")[0], Rule.WidthPoints);
                    break;
                case "cmidrule":
                    Span(LatexLexer.Arguments(_s, ref next, end, "opm")[2], Rule.WidthPoints);
                    (lead.Above, lead.Below) = (0.4 * ex, 0.65 * ex);
                    break;
                case "addlinespace":
                    lead.Above += LatexLexer.Arguments(_s, ref next, end, "o")[0] is { } added ? Measure(_s[added]) ?? 0 : 0.5 * NormalSize;
                    break;
                case "rowcolor":
                    var color = LatexLexer.Arguments(_s, ref next, end, "omoo");
                    lead.Shading = Color(color[0], color[1]) ?? lead.Shading;
                    break;
                case "rowcolors" or "arrayrulecolor" when TableOrder(name, ref next, end):
                    break;
                case "morecmidrules" or "noalign" or "rowcolors" or "arrayrulecolor" or "arrayrulewidth" or "arraystretch":
                    LatexLexer.Arguments(_s, ref next, end, name switch { "rowcolors" => "*ommm", "arrayrulecolor" => "om", "morecmidrules" => string.Empty, _ => "m" });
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
        Column? own = null;
        var vertical = column?.Vertical ?? CellAlignment.Top;
        var (format, alignment, shading) = ColumnLook(column, frame.Format);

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
                if (Columns(Untyped(_s[arguments[1]!.Value])) is [var given, ..])
                {
                    own = given;
                    (format, alignment, var painted) = ColumnLook(given, frame.Format);
                    (shading, vertical) = (painted, given.Vertical);
                }
            }
            else
            {
                rows = int.TryParse(_s[arguments[1]!.Value], out var n) ? Math.Clamp(Math.Abs(n), 1, 1000) : 1;
                vertical = CellAlignment.Center;
            }

            (at, end) = (content.Start.Value, content.End.Value);
        }

        while (end > at && LatexLexer.IsSpace(_s[end - 1]))
        {
            end--;
        }

        var story = new Story { Start = Math.Min(at, end), End = end };
        _depth++;
        ReadStory(story, new Frame { Name = string.Empty, Scope = null, Format = format, Alignment = alignment, Stretch = frame.Stretch });
        _depth--;
        if (story.Blocks.Count == 0)
        {
            var empty = new SourceBlock { Story = story, Index = 0, Node = new Paragraph(null, []) { Alignment = alignment }, Scope = null, Start = end, End = end, Ambient = format };
            empty.Node = _source.Register(empty.Node, empty);
            story.Blocks.Add(empty);
        }

        return new Cell(story, span, rows, shading) { Own = own, Vertical = vertical };
    }

    private int SkipBlank(int at, int end)
    {
        while (at < end && (LatexLexer.IsSpace(_s[at]) || _s[at] == '%'))
        {
            at = _s[at] == '%' ? LatexLexer.Comment(_s, at, end) : at + 1;
        }

        return Math.Min(at, end);
    }

    private ImmutableArray<TableRow> Rows(List<TableLine> rows, List<RowLead> leads, List<Column> columns, int count, int headers, BorderSet table)
    {
        var merged = new int[count]; // Filas que le quedan a la combinación vertical de cada columna.
        var result = ImmutableArray.CreateBuilder<TableRow>(rows.Count);
        for (var r = 0; r < rows.Count; r++)
        {
            var cells = ImmutableArray.CreateBuilder<TableCell>();
            var column = 0;
            var ruledBefore = columns[0].RuleBefore;
            var shading = leads[r].Shading ?? (_tables.Colors is var (from, odd, even) && r + 1 >= from ? (r + 1) % 2 == 1 ? odd : even : null);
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

                var ruledAfter = cell.Own?.RuleAfter ?? columns[column + span - 1].RuleAfter;
                var borders = CellBorders(table, leads, r, column, span, count, merged[column] > 1, cell.Own?.RuleBefore == true || ruledBefore, ruledAfter);
                ruledBefore = ruledAfter;
                var (left, right) = (cell.Own?.Left ?? columns[column].Left, cell.Own?.Right ?? columns[column + span - 1].Right);
                var painted = (IsColored(cell) ? cell.Shading : null) ?? shading ?? cell.Shading;
                var node = new TableCell([.. cell.Story.Blocks.Select(b => (Block)b.Node)], span, merge, borders)
                {
                    Shading = painted == "FFFFFF" ? null : painted,
                    VerticalAlignment = cell.Vertical,
                    Margins = new CellMargins(Margin(left), null, Margin(right), null),
                };
                cells.Add(_source.Register(node, cell.Story));
                column += span;
            }

            for (; column < count; column++)
            {
                // LaTeX deja acabar la fila antes, sin líneas ni color.
                cells.Add(new TableCell([new Paragraph(null, []) { Alignment = columns[column].Alignment }], 1, VerticalMerge.None, CellBorders(table, leads, r, column, 1, count, false, ruledBefore, false)));
                ruledBefore = false;
            }

            for (var c = 0; c < count; c++)
            {
                merged[c] = Math.Max(0, merged[c] - 1);
            }

            result.Add(_source.Register(new TableRow(cells.ToImmutable()) { RepeatHeader = r < headers }, rows[r].Source));
        }

        return result.ToImmutable();

        Length? Margin(double points) => Math.Abs(points - _tables.Padding) < 0.05 ? null : Length.FromPoints(points);

        // El color propio de una celda (\cellcolor) manda sobre el de la fila; el de la columna, no.
        bool IsColored(Cell cell) => cell.Shading is not null && _s.LastIndexOf("\\cellcolor", cell.Story.Start, Math.Min(cell.Story.Start, 200), StringComparison.Ordinal) is >= 0 and var at
            && _s.AsSpan(at, cell.Story.Start - at).IndexOfAny('&', '\n') < 0;
    }

    /// <summary>Las líneas de una celda que no son las de toda la tabla.</summary>
    private static BorderSet CellBorders(BorderSet table, List<RowLead> leads, int row, int column, int span, int count, bool continues, bool ruledBefore, bool ruledAfter)
    {
        var last = row == leads.Count - 2;
        var below = continues ? null : leads[row + 1].At(column);
        var above = row == 0 ? leads[0].At(column) : null;
        static Border? Own(Border? wanted, Border? shared) => wanted == shared ? null : wanted ?? new Border(BorderStyle.None, 0);
        var before = ruledBefore ? Rule : (Border?)null;
        var after = ruledAfter ? Rule : (Border?)null;
        static Border? Plain(Border? line) => line is { } l ? Rule with { Color = l.Color } : null;
        return new BorderSet(
            Top: row == 0 ? Own(above, table.Top) : null,
            Bottom: continues ? null : Own(below, last ? table.Bottom : table.InsideHorizontal),
            Left: Own(before, Plain(column == 0 ? table.Left : table.InsideVertical)),
            Right: Own(after, Plain(column + span == count ? table.Right : table.InsideVertical)));
    }

    /// <summary>Las líneas que son iguales en toda la tabla.</summary>
    private static BorderSet Borders(List<Column> columns, List<RowLead> leads)
    {
        static Border? On(bool rule) => rule ? Rule : null;
        static Border? Whole(RowLead lead) => lead.IsRuled ? lead.At(0) : null;
        var inside = leads[1..^1].ConvertAll(Whole);
        return new BorderSet(
            Top: Whole(leads[0]),
            Bottom: Whole(leads[^1]),
            Left: On(columns[0].RuleBefore),
            Right: On(columns[^1].RuleAfter),
            InsideHorizontal: inside.Count > 0 && inside.TrueForAll(line => line == inside[0]) ? inside[0] : null,
            InsideVertical: On(columns.Count > 1 && columns.Take(columns.Count - 1).All(c => c.RuleAfter)));
    }

    /// <summary>
    /// Ancho de las columnas. LaTeX ajusta las de <c>l</c>, <c>c</c> y <c>r</c> a su texto más largo, que aquí se mide con los
    /// anchos de su letra; si la tabla no cabe, se estrecha.
    /// </summary>
    private ImmutableArray<Length> Grid(List<Column> columns, IEnumerable<List<Cell>> rows, double? total)
    {
        var widths = new double[columns.Count];
        var spans = new List<(int Column, int Span, double Width)>();
        foreach (var row in rows)
        {
            var column = 0;
            foreach (var cell in row)
            {
                if (column < widths.Length)
                {
                    var natural = cell.Story.Blocks.Max(b => b.Node switch
                    {
                        Paragraph paragraph => WidthOf(paragraph) + (paragraph.Format.LeftIndent ?? 0),
                        Table inner => inner.Grid.Sum(w => w.Points),
                        _ => 0,
                    });
                    if (cell.Span == 1)
                    {
                        widths[column] = Math.Max(widths[column], natural);
                    }
                    else
                    {
                        spans.Add((column, Math.Min(cell.Span, widths.Length - column), natural));
                    }
                }

                column += cell.Span;
            }
        }

        for (var i = 0; i < widths.Length; i++)
        {
            // Medio punto de más: al redondear, Word no debe cortar el texto.
            widths[i] = (columns[i].Width ?? (Math.Max(1, widths[i]) + 0.5)) + columns[i].Left + columns[i].Right;
        }

        foreach (var (column, span, natural) in spans)
        {
            var missing = natural + columns[column].Left + columns[column + span - 1].Right - widths.AsSpan(column, span).ToArray().Sum();
            if (missing > 0 && columns[column + span - 1] is { Width: null })
            {
                widths[column + span - 1] += missing; // Como TeX: lo que falta va a la última.
            }
        }

        var limit = total ?? LineWidth;
        var flexible = columns.Count(c => c.Flexible);
        var rest = limit - widths.Where((_, i) => !columns[i].Flexible).Sum();
        if (flexible > 0 && rest > 0)
        {
            widths = [.. widths.Select((w, i) => columns[i].Flexible ? rest / flexible : w)];
        }

        if (total is { } wanted && wanted > widths.Sum() && columns.Count(c => c.Fills) is > 0 and var gaps)
        {
            var gap = (wanted - widths.Sum()) / gaps;
            widths = [.. widths.Select((w, i) => i + 1 < columns.Count && columns[i + 1].Fills ? w + gap : w)];
        }

        // Puede salirse un poco del texto, como en LaTeX.
        var room = total is null ? limit + (_page.Margins.Right.Points * 0.8) : limit;
        var factor = widths.Sum() > room + 0.5 ? room / widths.Sum() : 1;
        return [.. widths.Select(w => Length.FromPoints(Math.Round(w * factor, 1)))];
    }
}
