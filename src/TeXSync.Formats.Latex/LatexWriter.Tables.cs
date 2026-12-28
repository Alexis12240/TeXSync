using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Tablas: <c>longtable</c>, que se parte entre páginas como las de Word, o <c>tabular</c> donde no cabe. El aire de las celdas, el
/// alto de las filas y el grosor y el color de las líneas son los del documento.
/// </summary>
internal sealed partial class LatexWriter
{
    /// <summary>Separación de columna de LaTeX (<c>\tabcolsep</c>) a cada lado de una celda, en puntos.</summary>
    private const double CellPadding = 6;

    /// <summary>La que deja Word si la tabla no dice otra.</summary>
    private const double WordCellPadding = 5.4;

    /// <summary>Lo que el estilo de la tabla pone en la celda que se escribe; <c>null</c> fuera de ellas.</summary>
    private TablePart? _part;

    /// <summary>La alineación que ya da la columna a lo que se escribe; <c>null</c> fuera de una tabla.</summary>
    private ParagraphAlignment? _columnAlignment;

    /// <summary>Lo que mide y cómo se ve una tabla entera.</summary>
    /// <param name="Text">El texto de la mayoría de sus celdas.</param>
    /// <param name="Above">Lo que hay sobre la línea base del primer renglón de una celda, con su aire.</param>
    /// <param name="Below">Lo que hay bajo la del último.</param>
    /// <param name="Top">Lo que <paramref name="Above"/> tiene de aire de la celda.</param>
    /// <param name="Bottom">Lo mismo de <paramref name="Below"/>.</param>
    /// <param name="Side">Aire a cada lado.</param>
    /// <param name="Rule">Grosor de la mayoría de las líneas.</param>
    /// <param name="Color">Su color; <c>null</c> si es negro.</param>
    private sealed record TableShape(ParagraphStyle Text, double Above, double Below, double Top, double Bottom, double Side, double Rule, string? Color);

    private TableShape ShapeOf(Table table)
    {
        var margins = table.Margins.Or(_styles.StyleOf(table)?.Margins ?? default);
        var cells = Cells(table).ToList();
        var padding = cells.Select(c => c.Cell.Padding).FirstOrDefault(p => p is not null);
        var paragraphs = cells.SelectMany(c => c.Cell.Blocks.OfType<Paragraph>().Where(p => p.PlainText.Trim().Length > 0).Select(p => InPart(c.Part, () => Uniform(p)))).ToList();
        var text = paragraphs.GroupBy(p => (p.FontFamily, p.FontSize, Pitch: LinePitch(p))).OrderByDescending(g => g.Count()).FirstOrDefault()?.First() ?? Normal;
        var rules = cells.SelectMany(c => new[] { c.Borders.Top, c.Borders.Bottom, c.Borders.Left, c.Borders.Right }).Where(b => b is { IsVisible: true }).Select(b => b!.Value).ToList();
        var rule = rules.GroupBy(b => b.WidthPoints).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? 0.5;
        var color = rules.GroupBy(b => b.Color).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
        var spaces = paragraphs.Count > 0 ? (Before: paragraphs.Min(p => p.SpaceBefore), After: paragraphs.Min(p => p.SpaceAfter)) : default;
        return new TableShape(
            text,
            AscentOf(text) + (padding?.Top ?? margins.Top ?? default).Points + spaces.Before,
            LinePitch(text) - AscentOf(text) + (padding?.Bottom ?? margins.Bottom ?? default).Points + spaces.After,
            (padding?.Top ?? margins.Top ?? default).Points,
            (padding?.Bottom ?? margins.Bottom ?? default).Points,
            ((padding?.Left ?? margins.Left)?.Points ?? WordCellPadding) is var left && ((padding?.Right ?? margins.Right)?.Points ?? WordCellPadding) is var right ? (left + right) / 2 : 0,
            rule,
            color is not null && IsColor(color) && color != "000000" ? color.ToUpperInvariant() : null);
    }

    /// <summary>Las celdas de una tabla con su sitio, lo que su estilo pone en ellas y los bordes con los que se ven.</summary>
    private IEnumerable<(TableCell Cell, int Row, int Column, int Span, TablePart? Part, BorderSet Borders)> Cells(Table table)
    {
        var (look, whole, columns) = (_styles.StyleOf(table), _styles.BordersOf(table), Math.Max(table.Grid.Length, 1));
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var column = 0;
            foreach (var cell in table.Rows[r].Cells)
            {
                var span = Math.Max(1, cell.GridSpan);
                var part = look?.PartOf(table.Look, r, table.Rows.Length, column, span, columns);
                var outer = table.Rows[r].Borders.Or(whole);
                var around = new BorderSet(
                    r == 0 ? outer.Top : outer.InsideHorizontal, r == table.Rows.Length - 1 ? outer.Bottom : outer.InsideHorizontal,
                    column == 0 ? outer.Left : outer.InsideVertical, column + span >= columns ? outer.Right : outer.InsideVertical);
                yield return (cell, r, column, span, part, cell.Borders.Or(part?.Borders ?? default).Or(around));
                column += span;
            }
        }
    }

    private T InPart<T>(TablePart? part, Func<T> action)
    {
        var outer = _part;
        _part = part;
        try
        {
            return action();
        }
        finally
        {
            _part = outer;
        }
    }

    private void WriteTable(StringBuilder tex, Table table, bool inTable, double available)
    {
        var columns = Math.Max(table.Grid.Length, table.Rows.Select(r => r.Cells.Sum(c => Math.Max(1, c.GridSpan))).DefaultIfEmpty(0).Max());
        if (columns == 0)
        {
            return;
        }

        var widths = table.Grid.Length == columns && table.Grid.All(w => w.Emu > 0)
            ? table.Grid.Select(w => w.Points).ToArray()
            : Enumerable.Repeat(available / columns, columns).ToArray();
        if (widths.Sum() > available + 1)
        {
            var factor = available / widths.Sum();
            widths = [.. widths.Select(w => w * factor)];
        }

        var shape = ImitatesWord ? ShapeOf(table) : null;
        var (topPad, bottomPad) = (shape?.Top ?? 0, shape?.Bottom ?? 0);
        if (_inSlideTable && shape is not null)
        {
            // En una diapositiva cada fila dice su alto entero y las celdas se reparten en él: sus renglones van sin aire.
            shape = shape with { Above = shape.Above - topPad, Below = shape.Below - bottomPad, Top = 0, Bottom = 0 };
            _dress = NoDress;
        }

        var side = shape?.Side ?? CellPadding;
        var placed = Cells(table with { Grid = table.Grid.Length == columns ? table.Grid : [.. widths.Select(Length.FromPoints)] }).ToList();
        static bool Visible(Border? border) => border is { IsVisible: true };

        // Una línea vertical va en la columna si la lleva la mayoría de sus celdas.
        bool Rules(int column, bool right) => placed.Where(c => right ? c.Column + c.Span - 1 == column : c.Column == column).ToList() is { Count: > 0 } own
            && own.Count(c => Visible(right ? c.Borders.Right : c.Borders.Left)) * 2 > own.Count;
        var (leftRule, rules) = (Rules(0, right: false), Enumerable.Range(0, columns).Select(c => Rules(c, right: true) || (c + 1 < columns && Rules(c + 1, right: false))).ToArray());

        // Las celdas de LaTeX justifican su texto y lo ponen arriba; las de Word, lo que diga cada una.
        var cells = placed.Where(c => c.Cell.PlainText.Trim().Length > 0).ToList();
        ParagraphAlignment AlignmentIn(TableCell cell, TablePart? part) => cell.Blocks.OfType<Paragraph>().FirstOrDefault(p => p.PlainText.Trim().Length > 0) is { } first ? InPart(part, () => AlignmentOf(first)) : ParagraphAlignment.Left;
        var alignments = Enumerable.Range(0, columns).Select(c => Source is not null ? ParagraphAlignment.Justify : cells.Where(x => x.Column == c && x.Span == 1)
            .GroupBy(x => AlignmentIn(x.Cell, x.Part)).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? ParagraphAlignment.Left).ToArray();
        var middle = _inSlideTable || Source is null && columns > 1 && cells.Count(c => c.Cell.VerticalAlignment == CellAlignment.Center) * 2 > cells.Count;
        var bottom = Source is null && cells.Count(c => c.Cell.VerticalAlignment == CellAlignment.Bottom) * 2 > cells.Count;
        if (Source is null)
        {
            Use("array");
        }

        double Inside(int start, int span) => Math.Max(10, widths.Skip(start).Take(span).Sum() - (2 * side) - (shape is not null && rules[start + span - 1] ? shape.Rule : 0));
        string Spec(int start, int span, ParagraphAlignment alignment, bool tall = false) =>
            (start == 0 && leftRule ? "|" : string.Empty)
            + alignment switch { ParagraphAlignment.Center => ">{\\centering\\arraybackslash}", ParagraphAlignment.Right => ">{\\raggedleft\\arraybackslash}", ParagraphAlignment.Left => ">{\\raggedright\\arraybackslash}", _ => string.Empty }
            + (tall ? "p{" : middle ? "m{" : bottom ? "b{" : "p{") + Number(Inside(start, span)) + (shape is null ? "pt}" : "bp}") + (rules[start + span - 1] ? "|" : string.Empty);

        // longtable no funciona dentro de multicols ni en una diapositiva, que no tiene salto de página que partir.
        var whole = inTable || InColumns || _isBeamer;
        var environment = whole ? "tabular" : "longtable";
        var centered = whole && !inTable && ((_isBeamer && _placed is null) || table.Alignment == ParagraphAlignment.Center);
        _centersTables |= centered && ImitatesWord;
        var (grouped, dressed) = (false, string.Empty);
        if (shape is not null)
        {
            grouped = Math.Abs(shape.Text.FontSize - (_surrounding ?? BaseSize)) >= 0.25;
            dressed = Dress(shape, grouped);
        }

        var surrounding = _surrounding;
        _surrounding = grouped ? shape!.Text.FontSize : surrounding;
        tex.Append(centered ? "\\begin{center}\n" : string.Empty).Append(grouped ? "{" : string.Empty).Append(dressed);
        var spec = string.Concat(Enumerable.Range(0, columns).Select(c => Spec(c, 1, alignments[c]))) + (_inSlideTable ? SlideObjects.LastColumn : string.Empty);
        if (whole)
        {
            tex.Append("\\begin{tabular}{").Append(spec).Append("}\n");
        }
        else
        {
            Use("longtable");
            var position = table.Alignment switch { ParagraphAlignment.Center => "c", ParagraphAlignment.Right => "r", _ => "l" };
            tex.Append("\\begin{longtable}[").Append(position).Append("]{").Append(spec).Append("}\n");
        }

        tex.Append(RuleAt(0));
        var above = new string?[columns]; // El color de las celdas combinadas hacia abajo.
        var heads = whole ? 0 : table.Rows.TakeWhile(r => r.RepeatHeader).Count();
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var height = _inSlideTable ? Math.Max(table.Rows[r].MinHeight.Points - (RuleAt(r + 1).Length > 0 ? shape!.Rule : 0), shape!.Above + shape.Below + topPad + bottomPad) : 0;
            var texts = new List<string>();
            foreach (var (cell, _, column, wide, part, _) in placed.Where(c => c.Row == r))
            {
                var span = Math.Min(wide, columns - column);
                if (span <= 0)
                {
                    Warn("fila con más celdas que columnas: se omiten las sobrantes");
                    break;
                }

                var merges = cell.Merge == VerticalMerge.Continue;
                var fill = cell.Shading ?? (shape is null ? null : part?.Shading);
                fill = merges && _inSlideTable ? above[column] ?? fill : fill;
                above[column] = fill;
                var tall = middle && !_inSlideTable && shape is not null && cell.Blocks.OfType<Paragraph>().Count(p => p.PlainText.Trim().Length > 0) > 1; // Sus líneas se reparten desde arriba.
                var own = tall || span > 1 || (column == 0 && fill is not null);
                var alignment = own && Source is null ? AlignmentIn(cell, part) : alignments[column];
                _columnAlignment = Source is null ? alignment : null;
                var content = merges ? _inSlideTable ? "\\sigue{}" : string.Empty : InPart(shape is null ? null : part, () => CellContent(cell, Inside(column, span), shape is null ? null : (shape, middle && !tall)));
                _columnAlignment = null;
                if (_inSlideTable && !merges && content.Length > 0 && cell.VerticalAlignment != CellAlignment.Center)
                {
                    content = "\\celda{" + (cell.VerticalAlignment == CellAlignment.Bottom ? "b" : "t") + "}{" + Number(height - topPad - bottomPad) + "}{" + content + "}";
                }

                if (fill is { } shading && (!merges || _inSlideTable) && IsColor(shading))
                {
                    Use("xcolor", "table");
                    content = "\\cellcolor[HTML]{" + shading.ToUpperInvariant() + "}" + content;
                }

                texts.Add(own ? Invariant($"\\multicolumn{{{span}}}{{{Spec(column, span, alignment, tall)}}}{{{content}}}") : content);
            }

            // Una fila que en Word va con la siguiente no se separa de ella al cambiar de página.
            var keeps = !whole && shape is not null && r < table.Rows.Length - 1 && r != heads - 1 && KeepsWithNext(table.Rows[r]);
            tex.Append(string.Join(" & ", texts)).Append(_inSlideTable ? " & \\alto{" + Number(height) + "}" : string.Empty).Append(keeps ? " \\\\*" : " \\\\").Append(_inSlideTable ? string.Empty : shape is null ? RowSpace(table.Rows[r]) : RowSpace(table.Rows[r], shape, placed.Where(c => c.Row == r))).Append('\n');
            tex.Append(RuleAt(r + 1));
            if (r == heads - 1 && heads < table.Rows.Length)
            {
                tex.Append("\\endhead\n"); // Estas filas se repiten arriba de cada página.
            }
        }

        _surrounding = surrounding;
        tex.Append("\\end{").Append(environment).Append('}').Append(grouped ? "}" : string.Empty).Append(centered ? "\n\\end{center}\n\n" : "\n\n");

        // La línea entre dos filas, entera o por tramos: el borde de abajo de la de arriba o el de arriba de la de abajo.
        string RuleAt(int line)
        {
            var borders = new Border?[columns];
            foreach (var cell in placed.Where(c => c.Row == line - 1 || c.Row == line))
            {
                var border = cell.Row == line ? cell.Borders.Top : cell.Borders.Bottom;
                for (var c = cell.Column; c < Math.Min(columns, cell.Column + cell.Span); c++)
                {
                    borders[c] = cell.Row == line && cell.Cell.Merge == VerticalMerge.Continue ? null : Visible(border) && (borders[c]?.WidthPoints ?? 0) < border!.Value.WidthPoints ? border : borders[c];
                }
            }

            if (borders.All(b => b is not null))
            {
                var width = borders.Max(b => b!.Value.WidthPoints);
                if (shape is null || Math.Abs(width - shape.Rule) < 0.1)
                {
                    return "\\hline\n";
                }

                Use("booktabs");
                return Invariant($"\\specialrule{{{Number(width)}bp}}{{0pt}}{{0pt}}\n");
            }

            var rule = new StringBuilder();
            for (var c = 0; c < columns; c++)
            {
                if (borders[c] is null)
                {
                    continue;
                }

                var end = c;
                while (end + 1 < columns && borders[end + 1] is not null)
                {
                    end++;
                }

                rule.Append(Invariant($"\\cline{{{c + 1}-{end + 1}}}"));
                c = end;
            }

            return rule.Length > 0 ? rule.Append('\n').ToString() : string.Empty;
        }
    }

    /// <summary>Hay tablas centradas con <c>center</c>, que en Word no deja espacio alrededor.</summary>
    private bool _centersTables;

    private bool KeepsWithNext(TableRow row) => row.Cells.All(c => c.Blocks.OfType<Paragraph>().All(p => _styles.Resolve(p).KeepWithNext));

    /// <summary>Las medidas de tabla que ya están puestas donde se escribe: solo se cambia la que es otra.</summary>
    private (double Side, double Extra, double Stretch, double Rule, string? Color) _dress = NoDress;

    /// <summary>Las de LaTeX.</summary>
    private static readonly (double Side, double Extra, double Stretch, double Rule, string? Color) NoDress = (CellPadding, 0, 1, 0.4, null);

    /// <summary>Las órdenes que dan a la tabla que sigue sus medidas. Con otro tamaño de letra van en su grupo.</summary>
    private string Dress(TableShape shape, bool grouped)
    {
        var tex = new StringBuilder();
        var pitch = LinePitch(shape.Text);
        if (grouped)
        {
            tex.Append(Invariant($"\\fontsize{{{Number(shape.Text.FontSize)}bp}}{{{Number(pitch / _stretch)}bp}}\\selectfont\n"));
        }

        // array hace el alto de una fila con siete décimas del renglón más \extrarowheight sobre la línea base y tres debajo, todo por \arraystretch.
        var line = grouped ? pitch : _stretch * BaseLine;
        var stretch = Math.Max(0.1, Math.Round(shape.Below / (0.3 * line), 3));
        var now = (Side: Math.Round(shape.Side, 2), Extra: Math.Round((shape.Above / stretch) - (0.7 * line), 2), Stretch: stretch, Rule: Math.Round(shape.Rule, 2), shape.Color);
        tex.Append(now.Side != _dress.Side ? Invariant($"\\setlength{{\\tabcolsep}}{{{Number(now.Side)}bp}}") : string.Empty);
        tex.Append(now.Extra != _dress.Extra ? Invariant($"\\setlength{{\\extrarowheight}}{{{Number(now.Extra)}bp}}") : string.Empty);
        tex.Append(now.Stretch != _dress.Stretch ? Invariant($"\\renewcommand{{\\arraystretch}}{{{Number3(now.Stretch)}}}") : string.Empty);
        tex.Append(now.Rule != _dress.Rule ? Invariant($"\\setlength{{\\arrayrulewidth}}{{{Number(now.Rule)}bp}}") : string.Empty);
        if (now.Color != _dress.Color)
        {
            Use("xcolor", "table");
            tex.Append(now.Color is { } color ? "\\arrayrulecolor[HTML]{" + color + "}" : "\\arrayrulecolor{black}");
        }

        _dress = grouped ? _dress with { Color = now.Color } : now; // El color vale también al cerrar el grupo.
        return tex.Length > 0 ? tex.Append(tex[^1] == '\n' ? string.Empty : "\n").ToString() : string.Empty;
    }

    /// <summary>Lo que falta a una fila de una línea para medir lo que en Word: su alto mínimo o el espacio de sus párrafos.</summary>
    private string RowSpace(TableRow row, TableShape? shape = null, IEnumerable<(TableCell Cell, int Row, int Column, int Span, TablePart? Part, BorderSet Borders)>? cells = null)
    {
        if (Source is not null)
        {
            return string.Empty;
        }

        var space = row.MinHeight.Points - (shape is null ? _stretch * BaseLine : shape.Above + shape.Below);
        foreach (var cell in shape is null ? row.Cells : [])
        {
            var paragraphs = cell.Blocks.OfType<Paragraph>().Select(_styles.Resolve).ToList();
            space = paragraphs.Count > 0 ? Math.Max(space, paragraphs[0].SpaceBefore + paragraphs[^1].SpaceAfter) : space;
        }

        // Lo que el último párrafo de una celda baja más que los de las demás.
        foreach (var (cell, _, _, _, part, _) in cells ?? [])
        {
            if (cell.Blocks is [Paragraph last] && InPart(part, () => Uniform(last)) is var style)
            {
                space = Math.Max(space, LinePitch(style) - AscentOf(style) + style.SpaceAfter + shape!.Bottom - shape.Below);
            }
        }

        return space > Unnoticed ? Invariant($"[{Number(space)}bp]") : string.Empty;
    }

    /// <summary>El último bloque con texto de la celda que se escribe: los párrafos vacíos que lo preceden ocupan su línea.</summary>
    private Block? _lastInCell;

    /// <summary>La tabla de la celda que se escribe y si su contenido va centrado en la fila; <c>null</c> fuera de las que imitan a Word.</summary>
    private (TableShape Shape, bool Middle)? _cell;

    /// <summary>La distancia de un párrafo de una celda al anterior o, si es el primero, al borde de la fila.</summary>
    private void ApproachInCell(StringBuilder tex, IReadOnlyList<Block> blocks, int at)
    {
        var (shape, middle) = _cell!.Value;
        var style = Uniform((Paragraph)blocks[at]);
        if (tex.Length == 0)
        {
            // La primera línea lleva un puntal que sube lo que las demás filas: solo se dice lo que falta.
            var more = AscentOf(style) + style.SpaceBefore + shape.Top - shape.Above;
            tex.Append(more > UnnoticedByHeading ? Invariant($"\\vspace*{{{Number(middle ? more : more - shape.Above)}bp}}\n") : string.Empty);
            return;
        }

        var gap = SpaceBetween(blocks, at) + Shift(blocks[at - 1] is Paragraph above ? Uniform(above) : null, style);
        tex.Append(Math.Abs(gap) > Unnoticed ? Invariant($"\\vspace{{{Number(gap)}bp}}\n") : string.Empty);
    }

    private string CellContent(TableCell cell, double width, (TableShape, bool)? within)
    {
        var inner = new StringBuilder();
        var (outer, last, around) = (_lastInCell, cell.Blocks.LastOrDefault(b => b.PlainText.Trim().Length > 0), _cell);
        (_lastInCell, _cell) = (last, within);
        WriteBlocks(inner, cell.Blocks, inTable: true, Math.Max(10, width));
        (_lastInCell, _cell) = (outer, around);
        if (within is var (shape, _) && cell.Blocks.Length > 1 && last is Paragraph closing && Uniform(closing) is var style && ReferenceEquals(closing, cell.Blocks[^1])
            && LinePitch(style) - AscentOf(style) + style.SpaceAfter + shape.Bottom - shape.Below is > UnnoticedByHeading and var more)
        {
            // La celda acaba con un puntal en su propio renglón, que hay que descontar.
            inner.Append(Invariant($"\\vspace*{{{Number(more - LinePitch(style))}bp}}\n\n"));
        }

        var paragraphs = inner.ToString().Trim().Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // Lo que declara el último párrafo acaba con la celda: un \endgraf suyo dejaría debajo un renglón vacío.
        const string end = "\\endgraf}";
        if (Source is null && paragraphs.Length > 0 && paragraphs[^1] is var final && (final.StartsWith("\\vspace", StringComparison.Ordinal) ? final.IndexOf('\n', StringComparison.Ordinal) + 1 : 0) is var start
            && final[start..] is ['{', '\\', ..] own && own.EndsWith(end, StringComparison.Ordinal) && LatexLexer.CloseBrace(own, 0, own.Length) == own.Length - 1)
        {
            paragraphs[^1] = final[..start] + AlignsCell().Replace(own[1..^end.Length], "$1\\arraybackslash", 1);
        }

        // \endgraf es \par con otro nombre: \multicolumn no admite \par en su argumento.
        return string.Join("\\endgraf\n", paragraphs);
    }

    /// <summary>Las órdenes que alinean cambian <c>\\</c>, que en una celda ha de seguir cerrando la fila.</summary>
    [GeneratedRegex(@"^(\\(?:centering|raggedleft|raggedright))(?![a-zA-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex AlignsCell();
}
