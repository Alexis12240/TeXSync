using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Algo que va en el documento, aún con las medidas del PDF.</summary>
internal abstract record Piece
{
    /// <summary>La columna de la página en la que está, contando desde 0.</summary>
    public int Column { get; init; }

    /// <summary>Si la página va ahí a dos columnas iguales, la suya.</summary>
    public Lane? Lane { get; init; }

    /// <summary>Las figuras que tiene al lado, como un logotipo o un código: van ancladas a ella y no en su propio renglón.</summary>
    public IReadOnlyList<Figure> Beside { get; init; } = [];
}

/// <summary>Una de dos columnas iguales de texto.</summary>
/// <param name="Gap">El blanco entre las dos.</param>
internal readonly record struct Lane(bool IsSecond, double Gap);

/// <param name="IsFormula">Es una fórmula en su renglón: va en medio del texto, no donde quepa.</param>
internal sealed record FigurePiece(Figure Figure, bool IsFormula = false) : Piece;

/// <summary>Una fórmula en su renglón, ya en LaTeX, con el número que lleva al margen.</summary>
internal sealed record EquationPiece(string Latex, string? Number, PdfBox Box) : Piece;

/// <summary>Una raya de lado a lado, entre dos párrafos.</summary>
internal sealed record RulePiece(Rule Rule) : Piece;

/// <summary>Una entrada de un índice: su texto y su página, que va a la derecha tras unos puntos.</summary>
internal sealed record ContentsPiece(Row Row, IReadOnlyList<Word> Words, string Page, bool HasDots, double Left, double Right) : Piece;

/// <summary>Un recuadro con su contenido, y el título que lleve encima.</summary>
internal sealed record BoxPiece(Panel Panel, IReadOnlyList<Row> Title, IReadOnlyList<Row> Body) : Piece;

/// <summary>Un listado de código con sus renglones numerados.</summary>
/// <param name="Lines">El número de cada uno y lo que dice, sin él; <c>null</c> en uno vacío.</param>
/// <param name="Left">Dónde empieza el código sin sangría.</param>
/// <param name="Edge">El borde izquierdo de su columna.</param>
internal sealed record ListingPiece(IReadOnlyList<(Row Row, PdfGlyph? Number, Row? Code)> Lines, Panel? Panel, double Left, double Edge, double Right) : Piece;

/// <summary>Una tabla: por cada fila, los renglones de cada celda.</summary>
internal sealed record TablePiece(IReadOnlyList<(double Left, double Right)> Columns, IReadOnlyList<IReadOnlyList<List<Row>>> Rows) : Piece
{
    public required PdfBox Box { get; init; }

    /// <summary>La raya de encima de cada fila y, al final, la de debajo de la última; vacío en una tabla sin rayas.</summary>
    public IReadOnlyList<Rule?> Lines { get; init; } = [];

    /// <summary>Todas las rayas horizontales, también las que solo pasan por algunas columnas.</summary>
    public IReadOnlyList<Rule> Across { get; init; } = [];

    /// <summary>Lo que ocupa cada celda, si se sabe por las rayas; vacío si cada una ocupa la suya.</summary>
    public IReadOnlyList<IReadOnlyList<Span>> Spans { get; init; } = [];

    /// <summary>Si el archivo dice que viene de la página anterior y que sigue en la siguiente.</summary>
    public (bool Before, bool After) Cut { get; init; }

    /// <summary>El sitio de su primera fila y el de la última en la tabla entera, si lo dice el archivo: la que se parte entre dos páginas es la misma en las dos.</summary>
    public ((int Part, int Row) First, (int Part, int Row) Last)? Ends { get; init; }

    /// <summary>Las filas de su encabezado, si lo dice el archivo.</summary>
    public int? Heading { get; init; }

    /// <summary>Lo que ocupa una celda.</summary>
    public Span SpanOf(int row, int column) => Spans.Count == 0 ? Span.One : Spans[row][column];

    /// <summary>La celda que ocupa ese hueco: la suya o una combinada que empieza más arriba o más a la izquierda.</summary>
    public (int Row, int Column) OwnerOf(int row, int column)
    {
        for (var r = row; r >= 0; r--)
        {
            for (var c = column; c >= 0; c--)
            {
                if (SpanOf(r, c) is var span && r + span.Rows > row && c + span.Columns > column)
                {
                    return (r, c);
                }
            }
        }

        throw new InvalidOperationException("La cuadrícula tiene un hueco sin celda.");
    }

    /// <summary>Los renglones de las celdas que son solo de esa columna: el texto de una más ancha no dice nada de ella.</summary>
    public IEnumerable<List<Row>> CellsOf(int column, int from = 0) => Rows.Skip(from).Where((_, r) => SpanOf(r + from, column).Columns == 1).Select(r => r[column]);

    /// <summary>Las rayas verticales.</summary>
    public IReadOnlyList<Rule> Sides { get; init; } = [];

    public IReadOnlyList<(PdfBox Box, string Color)> Fills { get; init; } = [];
}

/// <summary>Unos renglones que forman un párrafo.</summary>
internal sealed partial record TextPiece(List<Row> Rows, double Left, double Right) : Piece
{
    [GeneratedRegex(@"^(Figura|Fig\.|Tabla|Cuadro|Figure|Table)\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex Caption { get; }

    /// <summary>El pie de una figura o el título de una tabla, que van con ella a donde quepa.</summary>
    public bool IsCaption => Rows[0].Tag is { Type: "Caption" } or { Name: "Caption" } || Caption.IsMatch(Rows[0].Text);

    /// <summary>El borde derecho de su columna; <see cref="Right"/> es donde acaban sus renglones.</summary>
    public double Edge { get; init; } = Right;

    public double Size => Rows.Max(r => r.Size);

    /// <summary>Viñeta o número con el que empieza un elemento de lista.</summary>
    public Marker? Marker { get; init; }

    /// <summary>Espacio que lo separa de lo anterior, en renglones de su letra; negativo si es lo primero de su columna.</summary>
    public double Gap { get; init; } = -1;

    public bool IsBold => Rows.SelectMany(r => r.Words).SelectMany(w => w.Letters).All(l => l.Glyph.Font.Bold || !char.IsLetterOrDigit(l.Glyph.Text[0]));

    /// <summary>Centrado entre los bordes de su columna, y no pegado a ellos.</summary>
    public bool IsCentered => Rows.Any(r => r.Left - Left > 8) && Rows.All(r => Math.Abs(r.Left - Left - (Right - r.Right)) < Math.Max(4, r.Size * 0.6));

    public bool IsRight => Rows.All(r => Right - r.Right < 2 && r.Left - Left > (Right - Left) * 0.3);

    public bool IsJustified => Rows.Count > 2 && Rows.SkipLast(1).All(r => Right - r.Right < 2);

    public string Text => string.Join(' ', Rows.Select(r => r.Text));
}

/// <param name="Number">Su número; 0 en una viñeta.</param>
/// <param name="Format">Cómo se numera su nivel.</param>
/// <param name="Pattern">El texto del número, con <c>#</c> en su sitio: <c>(#)</c>.</param>
internal sealed partial record Marker(int Number, NumberFormat Format, string Pattern)
{
    /// <summary>El nivel que dice el archivo; <c>null</c> si hay que deducirlo de su sangría.</summary>
    public int? Level { get; init; }

    /// <summary>El archivo dice que es el de una lista: lo es aunque no empiece en 1.</summary>
    public bool IsDeclared { get; init; }

    [GeneratedRegex(@"^(\(?)(\d{1,3}|[a-z])([.)])$")]
    private static partial Regex Numbered { get; }

    [GeneratedRegex(@"^(\(?)((?:\d{1,3}\.)*)(\d{1,3}|[a-zA-Z]|[ivxl]+|[IVXL]+)([.):]?)$")]
    private static partial Regex Label { get; }

    /// <summary>
    /// El de una etiqueta que el archivo dice que es de una lista, sea la que sea: números romanos, «1.2.» o una viñeta con
    /// cualquier dibujo.
    /// </summary>
    public static Marker? Labelled(string text)
    {
        if (Label.Match(text) is not { Success: true } match)
        {
            return text.Any(char.IsLetterOrDigit) || text.Length > 2 ? null : new Marker(0, NumberFormat.Bullet, text[0] is >= '\uE000' and <= '\uF8FF' ? "•" : text);
        }

        var own = match.Groups[3].Value;
        var pattern = match.Groups[1].Value + match.Groups[2].Value + "#" + match.Groups[4].Value;
        return own switch
        {
            [>= '0' and <= '9', ..] => new Marker(int.Parse(own, CultureInfo.InvariantCulture), NumberFormat.Arabic, pattern),
            "i" or [_, _, ..] when char.IsLower(own[0]) => new Marker(Roman(own), NumberFormat.LowerRoman, pattern),
            "I" or [_, _, ..] => new Marker(Roman(own), NumberFormat.UpperRoman, pattern),
            [>= 'a', ..] => new Marker(own[0] - 'a' + 1, NumberFormat.LowerLetter, pattern),
            _ => new Marker(own[0] - 'A' + 1, NumberFormat.UpperLetter, pattern),
        };

        static int Roman(string text)
        {
            var values = text.ToLowerInvariant().Select(c => c switch { 'i' => 1, 'v' => 5, 'x' => 10, _ => 50 }).ToList();
            return values.Select((v, i) => i + 1 < values.Count && values[i + 1] > v ? -v : v).Sum();
        }
    }

    /// <summary>El marcador que es la primera palabra de un renglón, si va seguida de texto.</summary>
    public static Marker? Of(Row row)
    {
        if (row.Words.Count < 2)
        {
            return null;
        }

        var text = row.Words[0].Text;
        if (text is ['\uF0B7' or '\uF0A7' or '\uF0D8' or '\uF076']) // Las viñetas de Symbol y Wingdings, sin su letra.
        {
            text = "•";
        }

        if (text is "•" or "◦" or "▪" or "‣" or "●" or "○" or "■" or "□" or "–" or "▶" or "►" or "·" or "∙")
        {
            return new Marker(0, NumberFormat.Bullet, text);
        }

        if (Numbered.Match(text) is not { Success: true } match || (match.Groups[1].Length > 0 && match.Groups[3].Value != ")"))
        {
            return null;
        }

        var own = match.Groups[2].Value;
        var pattern = match.Groups[1].Value + "#" + match.Groups[3].Value;
        return char.IsAsciiDigit(own[0]) ? new Marker(int.Parse(own, CultureInfo.InvariantCulture), NumberFormat.Arabic, pattern) : new Marker(own[0] - 'a' + 1, NumberFormat.LowerLetter, pattern);
    }
}

/// <summary>Reparte los renglones de una columna en párrafos, tablas y figuras.</summary>
/// <param name="pitch">Distancia entre renglones de un párrafo, en veces su letra.</param>
/// <param name="page">La página, con las rayas de sus fórmulas.</param>
/// <param name="declared">Lo que el archivo dice de su contenido.</param>
/// <param name="cut">Saca un trozo de la página como figura.</param>
internal sealed partial class ParagraphReader(double pitch, PageContent page, Declared declared, Func<PdfBox, byte[]?> cut)
{
    public List<Piece> Read(Column column)
    {
        var pieces = new List<Piece>();
        var aside = Aside(column);
        var rows = CutFormulas(column with { Rows = [.. column.Rows.Except(aside)] });
        for (var i = 0; i < rows.Count;)
        {
            if (rows[i].Block is { } block)
            {
                pieces.Add(block);
                i++;
            }
            else if (Listing(rows, i, column) is { } listing)
            {
                // Las rayas de su recuadro ya van en él.
                i += listing.Lines.Count(l => l.Number is not null || l.Code is not null);
                if (listing.Panel?.Box is { } frame)
                {
                    pieces.RemoveAll(p => p is RulePiece { Rule.Box: var rule } && rule.Touches(frame, 2));
                    i += rows.Skip(i).TakeWhile(r => r.Block is RulePiece { Rule.Box: var rule } && rule.Touches(frame, 2)).Count();
                }

                pieces.Add(listing);
            }
            else if (Contents(rows, i, column) is { Count: > 0 } entries)
            {
                pieces.AddRange(entries);
                i += entries.Count;
            }
            else if (declared.TitleAt(page, rows, i) is > 0 and var lines)
            {
                pieces.Add(new TextPiece(rows.GetRange(i, lines), column.Left, column.Right) { Gap = GapOf(i), Edge = column.Right });
                i += lines;
            }
            else if (Table(UntilTitle(i), i) is { } table)
            {
                pieces.Add(table.Piece);
                i = table.End;
            }
            else
            {
                var text = new TextPiece([rows[i]], column.Left, RightOf(rows, i, column)) { Marker = declared.MarkerOf(rows[i], i > 0 ? rows[i - 1] : null), Gap = GapOf(i), Edge = column.Right };
                for (i++; i < rows.Count && rows[i].Block is null && declared.TitleAt(page, rows, i) == 0 && Continues(text, rows[i]) && Table(UntilTitle(i), i) is null; i++)
                {
                    text.Rows.Add(rows[i]);
                }

                pieces.Add(text);
            }
        }

        foreach (var row in aside)
        {
            // Con lo primero que tiene al lado; lo que empieza por encima baja con ello.
            var at = pieces.FindIndex(p => SpanOf(p) is { } span && span.Bottom > row.Top && span.Top < row.Baseline);
            at = at < 0 ? pieces.FindIndex(p => p is TextPiece) : at;
            pieces[at] = pieces[at] with { Beside = [.. pieces[at].Beside, ((FigurePiece)row.Block!).Figure] };
        }

        return pieces;

        double GapOf(int at) => pieces.TrueForAll(p => p is FigurePiece { IsFormula: false } or TablePiece or TextPiece { IsCaption: true }) ? -1
            : rows[at - 1].Block is null ? Math.Max(0, ((rows[at].Baseline - rows[at - 1].Baseline) / rows[at].Size) - pitch) : 0;

        // Un título no es una fila de la tabla que tiene encima.
        List<Row> UntilTitle(int at)
        {
            var end = at + 1;
            while (end < rows.Count && rows[end].Block is null && declared.TitleAt(page, rows, end) == 0)
            {
                end++;
            }

            return end < rows.Count && rows[end].Block is null ? rows.GetRange(0, end) : rows;
        }

        static (double Top, double Bottom)? SpanOf(Piece piece) => piece switch
        {
            TextPiece text => (text.Rows[0].Top, text.Rows[^1].Baseline),
            TablePiece { Box: var box } => (box.Top, box.Bottom),
            FigurePiece { Figure.Box: var box } => (box.Top, box.Bottom),
            ContentsPiece { Row: var row } => (row.Top, row.Baseline),
            _ => null,
        };
    }

    /// <summary>
    /// Las figuras con texto al lado, a la derecha o a la izquierda, y las que siguen a otra a la misma altura. Un renglón que solo
    /// roza su borde no cuenta.
    /// </summary>
    private static List<Row> Aside(Column column)
    {
        var aside = new List<Row>();
        foreach (var row in column.Rows.Where(r => r.Block is FigurePiece { IsFormula: false }).OrderBy(r => r.Left))
        {
            var level = column.Rows.Where(r => r != row && r.Block is not RulePiece && !aside.Contains(r)
                && (r.Block is null ? r.Baseline - (r.Size * 0.3) is var middle && middle > row.Top && middle < row.Baseline
                    : Math.Min(r.Baseline, row.Baseline) - Math.Max(r.Top, row.Top) > Math.Min(r.Size, row.Size) / 2)).ToList();
            if (level.Exists(r => r.Block is null or TablePiece) ? level.TrueForAll(r => r.Right < row.Left + 1 || r.Left > row.Right - 1) : level.Exists(r => r.Right < row.Left + 1))
            {
                aside.Add(row);
            }
        }

        // Tiene que quedar algo a lo que anclarlas.
        return column.Rows.Except(aside).Any(r => r.Block is null or FigurePiece) ? aside : [];
    }

    /// <summary>
    /// El borde derecho del texto en ese renglón: el de la columna o, si los renglones de alrededor acaban juntos antes,
    /// ese (un resumen o una cita van más estrechos).
    /// </summary>
    private static double RightOf(List<Row> rows, int at, Column column)
    {
        var block = rows.Skip(at).TakeWhile((r, i) => r.Block is null && Math.Abs(r.Size - rows[at].Size) < 1 && (i == 0 || r.Baseline - rows[at + i - 1].Baseline < r.Size * 2)).Select(r => r.Right).ToList();
        // Dos renglones centrados pueden acabar juntos por casualidad; tres, no.
        var isCentered = Math.Abs(rows[at].Left - column.Left - (column.Right - rows[at].Right)) < 4;
        var least = isCentered ? 3 : 2;
        return block.Count >= least && block.Max() is var own && block.Take(least).All(r => own - r < 2) ? own : column.Right;
    }

    // ---------------------------------------------------------------- Código

    /// <summary>
    /// El listado que empieza en este renglón: seguidos, con números que crecen, en otra letra que la del código o fuera de su fondo; o
    /// sin números, si tiene un recuadro para él.
    /// </summary>
    private ListingPiece? Listing(List<Row> rows, int start, Column column)
    {
        if (!page.HasCode || rows[start].Block is not null)
        {
            return null;
        }

        var lines = Numbered(rows, start);
        var (isNumbered, code) = (lines.Count > 0, lines.Count > 0 ? lines[0].Code! : rows[start]);
        if (!isNumbered && !code.IsFixed)
        {
            return null;
        }

        // El fondo puede ir a trozos, uno por renglón: se juntan los del color que tiene detrás.
        var color = page.Fills.LastOrDefault(f => f.Box.Contains(code.Left + 1, code.Baseline - (code.Size * 0.3))).Color;
        lines = isNumbered ? lines : [.. rows.Skip(start).TakeWhile((r, i) => r.IsFixed && r.Words.All(w => w.Letters.All(l => Math.Abs(l.Glyph.Size - code.Size) < 0.5)) && (i == 0 || r.Baseline - rows[start + i - 1].Baseline < r.Size * 4)).Select(r => (r, (PdfGlyph?)null, (Row?)r))];
        if (lines.Count == 0)
        {
            return null; // Un rótulo con letras de varios tamaños.
        }

        var body = new PdfBox(lines.Min(l => l.Number?.Left ?? l.Row.Left), lines[0].Row.Top, lines.Max(l => l.Row.Right), lines[^1].Row.Baseline);
        var parts = page.Fills.Where(f => f.Color == color && f.Box.Touches(body)).Select(f => f.Box).ToList();
        var panel = parts.Count > 0 ? Framed(parts.Aggregate((a, b) => a.Union(b)), color) : Framed(body, null);
        if (panel is null ? !isNumbered || lines.Count < 2 : !isNumbered && !IsOwn(panel.Box))
        {
            return null;
        }

        return new ListingPiece(isNumbered ? lines : WithBlanks(lines), panel, lines.Where(l => l.Code is not null).Min(l => l.Code!.Left), column.Left, column.Right);

        // Un recuadro mayor, o el de una caja con título, ya se lee como tal.
        bool IsOwn(PdfBox box) => box.Top > lines[0].Row.Top - (code.Size * 1.5) && box.Bottom < lines[^1].Row.Baseline + (code.Size * 1.5)
            && !page.Panels.Any(p => p.Title is not null && p.Box.Contains(code.Left + 1, code.Baseline - (code.Size * 0.3)));

        // El recuadro con las rayas que tiene encima y debajo; sin fondo, hacen falta las dos.
        Panel? Framed(PdfBox box, string? fill)
        {
            var reach = fill is null ? code.Size : 4;
            var across = page.Rules.Where(r => r.IsAcross && r.Color != fill && r.Box.Width > box.Width * 0.9 && r.Box.Left < box.Left + 4 + (fill is null && isNumbered ? code.Left - box.Left : 0)).ToList();
            var above = across.Where(r => Math.Abs(r.Box.Top - box.Top) < reach).ToList();
            var below = across.Where(r => Math.Abs(r.Box.Bottom - box.Bottom) < reach).ToList();
            if (fill is null && (above.Count == 0 || below.Count == 0 || above[0].Color != below[0].Color))
            {
                return null;
            }

            Rule? line = below.Count > 0 ? below[0] : null;
            box = above.Concat(below).Where(r => r.Color == line?.Color).Select(r => r.Box).Aggregate(fill is null ? below[0].Box : box, (all, r) => all.Union(r));
            var sides = page.Rules.Where(r => r.IsDown && r.Color == line?.Color && r.Box.Touches(box, 5) && (Math.Abs(r.Box.Left - box.Left) < 5 || Math.Abs(r.Box.Right - box.Right) < 5)).Select(r => r.Box).ToList();
            return new Panel(sides.Aggregate(box, (all, r) => all.Union(r)), fill, line) { IsOpen = line is not null && sides.Count == 0 };
        }
    }

    /// <summary>Los renglones de código que siguen, si van numerados.</summary>
    private List<(Row Row, PdfGlyph? Number, Row? Code)> Numbered(List<Row> rows, int start)
    {
        var lines = new List<(Row Row, PdfGlyph? Number, Row? Code)>();
        for (var last = 0; start + lines.Count < rows.Count && rows[start + lines.Count] is { Block: null } row && int.TryParse(row.Words[0].Text, out var number); last = number)
        {
            var (own, code) = (row.Words[0].Main, row.Words.Count > 1 ? new Row(row.Words.Skip(1)) : null);
            if ((lines.Count > 0 && number != last + 1) || (code is null ? lines.Count == 0 || Math.Abs(own.Size - lines[0].Number!.Value.Size) > 0.1 : !code.IsFixed || !IsApart(own, code)))
            {
                break;
            }

            lines.Add((row, own, code));
        }

        // Un número al acabar es otra cosa, como el de la página.
        while (lines.Count > 0 && lines[^1].Code is null)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;

        bool IsApart(PdfGlyph number, Row code) => number.Size <= code.Size * 0.8 || !number.Font.Monospaced
            || page.Fills.Any(f => f.Box.Contains(code.Left + 1, code.Baseline - (code.Size * 0.3)) && f.Box.Left > number.Right - 1);
    }

    /// <summary>Con los renglones en blanco, que en la página no son nada.</summary>
    private static List<(Row Row, PdfGlyph? Number, Row? Code)> WithBlanks(List<(Row Row, PdfGlyph? Number, Row? Code)> lines)
    {
        var step = lines.Zip(lines.Skip(1), (a, b) => b.Row.Baseline - a.Row.Baseline).DefaultIfEmpty(0).Min();
        var all = new List<(Row Row, PdfGlyph? Number, Row? Code)>();
        foreach (var line in lines)
        {
            while (all.Count > 0 && line.Row.Baseline - all[^1].Row.Baseline > step * 1.6)
            {
                var blank = line.Row.Words[0].Letters[0];
                all.Add((new Row([new Word([blank with { Glyph = blank.Glyph with { Text = " ", Baseline = all[^1].Row.Baseline + step } }])]), null, null));
            }

            all.Add(line);
        }

        return all;
    }

    // ---------------------------------------------------------------- Índices

    /// <summary>
    /// Las entradas de un índice que empiezan en este renglón: acaban en un número de página pegado al borde derecho y la
    /// mayoría lo une con puntos. Las de los capítulos no suelen llevarlos.
    /// </summary>
    private static List<ContentsPiece> Contents(List<Row> rows, int start, Column column)
    {
        var entries = new List<ContentsPiece>();
        for (var i = start; i < rows.Count && Entry(rows[i]) is { } entry; i++)
        {
            entries.Add(entry);
        }

        // Sin puntos, lo dicen sus páginas, que nunca bajan, y que cada entrada es un solo texto con su número al otro lado.
        if (entries.Count > 4 && !entries.Exists(e => e.HasDots) && entries.TrueForAll(e => e.Row.Cells().Count == 2 && e.Words.Any(w => w.Text.Any(char.IsLetter)) && int.TryParse(e.Page, out _))
            && entries.Zip(entries.Skip(1)).All(p => int.Parse(p.First.Page, CultureInfo.InvariantCulture) <= int.Parse(p.Second.Page, CultureInfo.InvariantCulture)))
        {
            return entries;
        }

        while (entries.Count > 0 && !entries.Exists(e => e.HasDots))
        {
            entries.RemoveAt(entries.Count - 1);
        }

        return entries.Count(e => e.HasDots) >= 2 || (entries.Count == 1 && entries[0].HasDots) ? entries : [];

        ContentsPiece? Entry(Row row)
        {
            if (row.Block is not null || row.Words.Count < 2 || row.Right < column.Right - 4 || !PageNumber.IsMatch(row.Words[^1].Text))
            {
                return null;
            }

            var words = row.Words.SkipLast(1).ToList();
            var all = words.Count;
            while (words.Count > 0 && words[^1].Text.All(c => c is '.' or '·' or '…'))
            {
                words.RemoveAt(words.Count - 1);
            }

            var hasDots = all - words.Count >= 3 || (all > words.Count && string.Concat(row.Words.Skip(words.Count).SkipLast(1).Select(w => w.Text)).Length >= 3);
            return words.Count > 0 && (hasDots || row.Words[^1].Left - words[^1].Right > row.Size * 2)
                ? new ContentsPiece(row, words, row.Words[^1].Text, hasDots, column.Left, column.Right) : null;
        }
    }

    [GeneratedRegex(@"^(\d{1,4}|[ivxlc]{1,7})$")]
    private static partial Regex PageNumber { get; }

    // ---------------------------------------------------------------- Fórmulas

    [GeneratedRegex("^(CMMI|CMSY|CMEX|CMBSY|CMMIB|MSBM|MSAM|LMMath|KaTeX|EUFM)|Math|Symbol", RegexOptions.IgnoreCase)]
    internal static partial Regex MathFont { get; }

    /// <summary>
    /// Las fórmulas en su propio renglón: como ecuaciones si se leen con seguridad (<see cref="FormulaReader"/>) y si no como
    /// figuras, porque con las letras sueltas no se entenderían. Las que van dentro de un párrafo siguen siendo texto.
    /// </summary>
    private List<Row> CutFormulas(Column column)
    {
        var frames = Frames();
        bool IsFrame(Row row) => row.Block is RulePiece { Rule.Box: var side } && frames.Exists(f => f.Touches(side));
        var rows = column.Rows.SelectMany(Apart).Select(Drawn).ToList();
        for (var i = 0; i < rows.Count; i++)
        {
            if (!IsFormula(rows[i]) || rows[i].Left < column.Left + 10 || (page.HasCode && rows[i].IsFixed))
            {
                continue;
            }

            // Lo que está justo encima o debajo sin ser texto son sus límites, numeradores y demás renglones.
            var (from, to) = (i, i);
            while (from > 0 && IsPart(rows[from - 1], rows[from]))
            {
                from--;
            }

            while (to + 1 < rows.Count && IsPart(rows[to + 1], rows[to]))
            {
                to++;
            }

            // Una raya en la punta es otra cosa: la de una fracción tiene algo a cada lado.
            while (rows[from].Block is not null && !IsFrame(rows[from]))
            {
                from++;
            }

            while (rows[to].Block is not null && !IsFrame(rows[to]))
            {
                to--;
            }

            var part = rows[from..(to + 1)];
            var top = part.Min(r => r.Baseline - (r.Size * 1.2));
            var bottom = part.Max(r => r.Baseline + (r.Size * 0.8));
            top = from > 0 ? Math.Max(top, rows[from - 1].Baseline + (rows[from - 1].Block is null ? rows[from - 1].Size * 0.3 : 0)) : top;
            bottom = to + 1 < rows.Count ? Math.Min(bottom, rows[to + 1].Baseline - (rows[to + 1].Size * (rows[to + 1].Block is null ? 0.95 : 1))) : bottom;
            var box = new PdfBox(part.Min(r => r.Left) - 2, top, part.Max(r => r.Right) + 2, bottom);
            if (EquationOf(part, box, column, frames) is { } equation)
            {
                rows.RemoveRange(from, to - from + 1);
                rows.Insert(from, new Row(equation.Box, equation));
                i = from;
            }
            else if (box.Height > 4 && Whole(box, part.Max(r => r.Size)) is var whole && cut(whole) is { } bytes)
            {
                rows.RemoveRange(from, to - from + 1);
                rows.Insert(from, new Row(whole, new FigurePiece(new Figure(whole, bytes, "application/pdf"), IsFormula: true)));
                i = from;
            }
        }

        return rows;

        // La imagen lleva también los paréntesis dibujados con trazos, que caen a los lados de las letras.
        PdfBox Whole(PdfBox box, double size) => page.Strokes.Where(s => (s.Left + s.Right) / 2 is var x && x > box.Left - (size * 1.5) && x < box.Right + (size * 1.5) && (s.Top + s.Bottom) / 2 is var y && y > box.Top && y < box.Bottom)
            .Aggregate(box, (all, s) => all.Union(new PdfBox(s.Left - 1, s.Top, s.Right + 1, s.Bottom)));

        // La raya de una fracción de una sola letra, justo encima o debajo de ella.
        static bool IsFraction(PdfBox bar, PdfGlyph letter) => bar.Width < letter.Size * 3 && bar.Left < letter.Left + 1 && bar.Right > letter.Right - 1 && letter.Baseline - bar.Top is var down && (down > letter.Size * 0.8 ? down < letter.Size * 1.1 : down < -letter.Size * 0.15 && down > -letter.Size * 0.6);

        // Barras y bloques en fila, como los de un código de barras, son un dibujo: otra letra los haría de otro ancho.
        Row Drawn(Row row)
        {
            if (row.Block is not null || row.Words.Sum(w => w.Letters.Count) < 5 || !row.Words.All(w => w.Text.All(c => c is (>= '\u2580' and <= '\u259F') or (>= '\u2758' and <= '\u275A'))))
            {
                return row;
            }

            var box = new PdfBox(Math.Max(row.Left, 0), Math.Max(row.Baseline - row.Size, 0), Math.Min(row.Right, page.Width), Math.Min(row.Baseline + (row.Size * 0.25), page.Height));
            return cut(box) is { } bytes ? new Row(box, new FigurePiece(new Figure(box, bytes, "application/pdf"))) : row;
        }

        // El texto que acaba a la altura del primer renglón de una matriz es del párrafo de antes, no de ella.
        IEnumerable<Row> Apart(Row row, int at)
        {
            var near = column.Rows.Skip(at - 2).Take(at > 1 ? 5 : at + 3).Any(r => r != row && IsTall(r) && Math.Abs(r.Baseline - row.Baseline) < r.Size * 3);
            return near && row.Block is null && row.Cells() is { Count: > 1 } cells && cells[0].TrueForAll(IsText) && cells[1][0].Left - cells[0][^1].Right > row.Size * 3
                ? [new Row(cells[0]), new Row(cells.Skip(1).SelectMany(c => c))] : [row];
        }

        // Un paréntesis de varios renglones de alto es de una matriz, aunque lleve al lado un nombre o esté llena de cifras.
        static bool IsTall(Row row) => row.Block is null && row.Words.Any(w => w.Letters.Any(l => l.Glyph is { Text: "[" or "(" or "{" or "]" or ")", Ink: { } ink } && ink.Bottom - ink.Top > row.Size * 2.2));
        static bool HasWords(Row row) => row.Block is not null || (!IsTall(row) && row.Words.Any(w => w.Letters.Count(l => l.Glyph.Size > row.Size * 0.85 && char.IsLetter(l.Glyph.Text[0]) && !MathFont.IsMatch(l.Glyph.Font.Name)) > 3));
        static bool IsText(Word word) => word.Letters.Count > 1 && word.Letters.All(l => char.IsLetter(l.Glyph.Text[0]) && !MathFont.IsMatch(l.Glyph.Font.Name));

        // Uno de los renglones de una matriz puede llevar letras, como las que van sobre una flecha.
        static bool IsInside(Row row, Row other) => IsTall(other) && row.Left > other.Left - 2 && row.Right < other.Right + 2 && other.Words.SelectMany(w => w.Letters).Any(l => l.Glyph.Ink is { } ink && ink.Top < row.Baseline && row.Baseline < ink.Bottom);
        bool IsPart(Row row, Row other) => (row.Block is RulePiece ? row.Right - row.Left < (column.Right - column.Left) * 0.8 : (!HasWords(row) || IsInside(row, other)) && !(row.Right < other.Left - (row.Size * 2) && row.Words.All(IsText))) && Marker.Of(row) is null && Math.Abs(row.Baseline - other.Baseline) < Math.Max(row.Size, other.Size) * 1.9;
        bool IsFormula(Row row)
        {
            var letters = row.Words.SelectMany(w => w.Letters).Select(l => l.Glyph).ToList();
            if (IsTall(row))
            {
                return Marker.Of(row) is null;
            }

            return !HasWords(row) && Marker.Of(row) is null && (letters.Count > 1 || (letters is [var only] && MathFont.IsMatch(only.Font.Name) && page.Bars.Any(b => IsFraction(b, only))))
                && (letters.Count(g => MathFont.IsMatch(g.Font.Name)) >= letters.Count * 0.3 || letters.Exists(g => g.Text is "=" or "≈" or "+" && (MathFont.IsMatch(g.Font.Name) || TeXFonts.Of(g.Font) is not null)));
        }
    }

    /// <summary>Los recuadros de cuatro rayas que ciñen un trozo de fórmula.</summary>
    private List<PdfBox> Frames()
    {
        var sides = page.Rules.Where(r => r.IsDown && r.Box.Height < 60).Select(r => r.Box).ToList();
        return
        [
            .. from top in page.Rules.Where(r => r.IsAcross).Select(r => r.Box)
               from bottom in page.Rules.Where(r => r.IsAcross).Select(r => r.Box)
               where bottom.Top - top.Top is > 8 and < 60 && Math.Abs(top.Left - bottom.Left) < 1 && Math.Abs(top.Right - bottom.Right) < 1 && top.Width < page.Width * 0.6
                   && sides.Count(s => Math.Abs(s.Top - top.Top) < 1.5 && Math.Abs(s.Bottom - bottom.Bottom) < 1.5 && (Math.Abs(s.Left - top.Left) < 1.5 || Math.Abs(s.Right - top.Right) < 1.5)) == 2
               select top.Union(bottom),
        ];
    }

    /// <summary>La fórmula de esos renglones; <c>null</c> si no se lee con seguridad.</summary>
    private EquationPiece? EquationOf(List<Row> rows, PdfBox box, Column column, List<PdfBox> frames)
    {
        var words = rows.SelectMany(r => r.Words).ToList();
        string? number = null;
        if (words.MaxBy(w => w.Right) is { } last && last.Right > column.Right - 3 && PageReader.EquationNumber.Match(last.Text) is { Success: true } match && words.Where(w => w != last).All(w => w.Right < last.Left - (last.Main.Size * 1.5)))
        {
            number = match.Groups[1].Value;
            words.Remove(last);
        }

        var glyphs = words.SelectMany(w => w.Letters).Select(l => l.Glyph).ToList();
        if (glyphs.Count < 2 || page.Unread.Any(u => u.Touches(box)))
        {
            return null;
        }

        var (left, right) = (glyphs.Min(g => g.Left), glyphs.Max(g => g.Right));
        var bars = page.Bars.Where(b => b.Left > left - 2 && b.Right < right + 2 && b.Top > box.Top && b.Bottom < box.Bottom).ToList();
        var own = frames.FindAll(f => f.Touches(box));
        bars.RemoveAll(b => own.Exists(f => Math.Abs(b.Top - f.Top) < 1 || Math.Abs(b.Bottom - f.Bottom) < 1));
        // Los paréntesis dibujados caen a los lados de las letras.
        var size = glyphs.Max(g => g.Size);
        var around = box with { Left = box.Left - (size * 1.5), Right = box.Right + (size * 1.5) };
        if (page.Strokes.Any(s => around.Contains((s.Left + s.Right) / 2, (s.Top + s.Bottom) / 2)) || words.Exists(w => w.Right > column.Right - 3 && PageReader.EquationNumber.IsMatch(w.Text)))
        {
            return null; // Algo que no es una letra, o un número en cada renglón.
        }

        // Las rayas de arriba abajo son las de un valor absoluto o un determinante.
        var uprights = page.Rules.Where(r => r.IsDown && around.Contains((r.Box.Left + r.Box.Right) / 2, (r.Box.Top + r.Box.Bottom) / 2) && !own.Exists(f => f.Touches(r.Box)))
            .Select(r => glyphs[0] with { Text = "|", Left = r.Box.Left, Right = r.Box.Right, Baseline = ((r.Box.Top + r.Box.Bottom) / 2) + (size * 0.25), Size = size, Ink = (r.Box.Top, r.Box.Bottom) });
        if (FormulaReader.Read([.. glyphs, .. uprights], bars, own) is not { } latex)
        {
            return null;
        }

        // De arriba de sus letras altas a debajo de las que bajan; los símbolos grandes cuelgan de su línea base.
        bool Hangs(PdfGlyph glyph) => FormulaReader.Extension.IsMatch(glyph.Font.Name);
        return new EquationPiece(latex, number, new PdfBox(left, glyphs.Min(g => g.Ink?.Top ?? (Hangs(g) ? g.Baseline : g.Baseline - (g.Size * 0.7))), right,
            glyphs.Max(g => g.Ink?.Bottom ?? (Hangs(g) ? g.Baseline + (g.Size * (g.Text[0] is '∫' or '∮' ? 2.22 : 1.4)) : g.Baseline + (g.Size * 0.22)))));
    }

    /// <summary>¿Sigue este renglón el párrafo?</summary>
    private bool Continues(TextPiece text, Row row)
    {
        var last = text.Rows[^1];
        var first = text.Rows[0];
        if (!ReferenceEquals(page.PanelOf(row), page.PanelOf(last)))
        {
            return false; // Uno está en un recuadro y el otro no.
        }

        if (page.HasCode && row.IsFixed && last.IsFixed && text.Edge - last.Right > row.Size * 3)
        {
            return false; // Cada renglón de código es suyo.
        }

        if (declared.Continues(last, row, text.Right) is { } follows)
        {
            return follows;
        }

        if (Math.Abs(row.Size - last.Size) > last.Size * 0.08 || row.Baseline - last.Baseline > last.Size * ((pitch * 1.25) + 0.1) || (declared.MarkerOf(row, last) is { } marker && !IsInText(marker)))
        {
            return false;
        }

        var bold = new TextPiece([row], text.Left, text.Right).IsBold;
        if (bold != text.IsBold && (bold || text.Rows.Count == 1))
        {
            // Un título en negrita y su texto. Una frase en negrita sí pasa de un renglón que llega al borde al siguiente.
            return text.Right - last.Right < row.Size * 2 && row.Left <= first.Left + 1;
        }

        if (new TextPiece([row], text.Left, text.Right).IsCentered && text.IsCentered)
        {
            return last.Right - last.Left > (text.Right - text.Left) * 0.6; // Un título de dos renglones, no dos renglones centrados.
        }

        // Un «(2)» que cae al empezar un renglón no abre una lista: el texto venía seguido desde el anterior.
        bool IsInText(Marker marker) => text.Marker is null && marker.Number > 1 && text.Right - last.Right < row.Size && Math.Abs(row.Left - (text.Rows.Count > 1 ? last.Left : text.Left)) < 2;

        // Renglones que acaban juntos y empiezan cada uno en un sitio, lejos del margen: van a la derecha, y cada uno es un párrafo.
        if (last.Left - text.Left > 60 && Math.Abs(row.Left - last.Left) > row.Size * 0.6 && Math.Abs(row.Right - last.Right) < 2)
        {
            return false;
        }

        // La primera palabra habría cabido en el renglón anterior: el párrafo acabó allí.
        if (last.Right + (row.Words[0].Right - row.Words[0].Left) + (row.Size * 0.35) < text.Right - 1)
        {
            return false;
        }

        // Dos renglones seguidos con la misma sangría, el primero acabado en punto sin llegar al borde: son dos párrafos de uno.
        if (text.Rows.Count == 1 && first.Left - text.Left > row.Size && Math.Abs(row.Left - first.Left) < 1 && text.Right - last.Right > 2 && last.Text[^1] is ('.' or ';' or ':'))
        {
            return false;
        }

        // Con sangría empieza otro, salvo la francesa de las listas y de la bibliografía.
        var body = text.Rows.Count > 1 ? text.Rows[1].Left : first.Left;
        var hanging = text.Rows.Count == 1 && (text.Marker is not null || first.Words[0].Text.StartsWith('['));

        // El segundo renglón de un título numerado va bajo el texto del primero.
        hanging |= text.IsBold && first.Words.Count > 1 && DocumentBuilder.SectionNumber.IsMatch(first.Words[0].Text) && Math.Abs(row.Left - first.Words[1].Left) < 2;
        return hanging || row.Left < body + (row.Size * 0.6);
    }

    // ---------------------------------------------------------------- Tablas

    /// <summary>La tabla que empieza en este renglón: varios seguidos con trozos que caen en las mismas columnas.</summary>
    private (TablePiece Piece, int End)? Table(List<Row> rows, int start)
    {
        if (rows[start].Block is not null || (page.HasCode && rows[start].IsFixed) || rows[start].Cells().Count < 2 || declared.MarkerOf(rows[start], start > 0 ? rows[start - 1] : null) is not null)
        {
            return null;
        }

        if (rows[start].Tag is { } tag && (tag.Type is "TOCI" or "Caption" || Declared.ItemOf(tag) is not null))
        {
            return null; // El archivo dice que es otra cosa.
        }

        var columns = new List<(double Left, double Right)>();
        var read = new List<IReadOnlyList<List<Row>>>();
        var end = start;
        for (; end < rows.Count; end++)
        {
            var row = rows[end];
            // Una barra con un título tampoco es de la tabla que tiene encima.
            if (row.Block is not null || (end > start && (row.Baseline - rows[end - 1].Baseline > row.Size * 3 || (page.PanelOf(row) is not null && row.Cells().Count < 2))))
            {
                break;
            }

            var cells = row.Cells().Select(c => (Left: c[0].Left, Right: c[^1].Right, Words: c)).ToList();
            var grown = new List<(double Left, double Right)>(columns);
            foreach (var cell in cells)
            {
                var (left, right) = (cell.Left, cell.Right);
                for (var at = grown.FindIndex(c => c.Left < right && left < c.Right); at >= 0; at = grown.FindIndex(c => c.Left < right && left < c.Right))
                {
                    (left, right) = (Math.Min(left, grown[at].Left), Math.Max(right, grown[at].Right));
                    grown.RemoveAt(at);
                }

                grown.Add((left, right));
            }

            // Un renglón que une dos columnas ya separadas es otra cosa: el texto que sigue a la tabla.
            grown.Sort();
            if (grown.Count < Math.Max(2, columns.Count) || (cells.Count == 1 && (end == start || cells[0].Right - cells[0].Left > (grown[^1].Right - grown[0].Left) * 0.6)))
            {
                break;
            }

            columns = grown;
        }

        var body = rows.Skip(start).Take(end - start).ToList();
        while (body.Count > 0 && body[^1].Cells().Count < 2 && (body.Count < 2 || body[^1].Baseline - body[^2].Baseline > body[^1].Size * 1.6))
        {
            body.RemoveAt(body.Count - 1);
        }

        // El primer renglón de un párrafo justificado, con los espacios muy abiertos: el siguiente lo continúa de borde a borde.
        if (body.Count > 0 && start + body.Count < rows.Count && rows[start + body.Count] is { Block: null } next && body[^1] is var open
            && next.Baseline - open.Baseline < open.Size * 1.5 && Math.Abs(next.Right - open.Right) < 1.5 && next.Left < open.Left + 1 && next.Cells().Count == 1)
        {
            body.RemoveAt(body.Count - 1);
        }

        var full = body.Count(r => r.Cells().Count >= 2);
        if (full < 3 && !(full == 2 && columns.Count >= 3))
        {
            return null;
        }

        foreach (var row in body)
        {
            var cells = columns.Select(_ => new List<Row>()).ToList();
            foreach (var cell in row.Cells())
            {
                cells[columns.FindIndex(c => cell[0].Left < c.Right && c.Left < cell[^1].Right)].Add(new Row(cell));
            }

            // Sin primera celda y pegado al anterior, es la continuación de una celda larga.
            if (read.Count > 0 && cells[0].Count == 0 && row.Baseline - body[body.IndexOf(row) - 1].Baseline < row.Size * 1.5)
            {
                foreach (var (previous, more) in read[^1].Zip(cells))
                {
                    previous.AddRange(more);
                }
            }
            else
            {
                read.Add(cells);
            }
        }

        var box = new PdfBox(columns[0].Left, body[0].Top, columns[^1].Right, body[^1].Baseline + (body[^1].Size * 0.22));

        // El fondo del recuadro en el que está no es suyo.
        var frames = page.Rows.Select(r => r.Block).OfType<BoxPiece>().Select(b => b.Panel.Box).Where(b => b.Touches(box)).ToList();
        var fills = page.Fills.Where(f => f.Box.Touches(box) && !frames.Exists(b => f.Box.Touches(b) && f.Box.Width > b.Width * 0.97)).ToList();
        box = fills.Where(f => f.Box.Left < box.Left + 1 && f.Box.Right > box.Right - 1 && f.Box.Height < body[0].Size * 4).Aggregate(box, (all, f) => new PdfBox(all.Left, Math.Min(all.Top, f.Box.Top), all.Right, Math.Max(all.Bottom, f.Box.Bottom)));
        return (new TablePiece(columns, read) { Box = box, Fills = fills }, start + body.Count);
    }
}
