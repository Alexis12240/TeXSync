using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Una letra con su vínculo y el color que tiene detrás, si los tiene.</summary>
/// <param name="IsUnderlined">Un vínculo con una raya debajo, como los de Word.</param>
internal readonly record struct Letter(PdfGlyph Glyph, string? Link, string? Back = null, bool IsUnderlined = false)
{
    /// <summary>La fórmula que hay en su sitio, si es una y no una letra (<see cref="DeclaredFormulas"/>).</summary>
    public string? Latex { get; init; }

    /// <summary>Lo que mide la fórmula en Word, y lo que mide hasta su primer signo, por donde Word la puede partir, en letras de su tamaño.</summary>
    public (double Whole, double Start)? InWord { get; init; }

    /// <summary>Lleva una raya encima, como la de una media: «x̄».</summary>
    public bool IsOverlined { get; init; }
}

/// <summary>Una raya horizontal o vertical.</summary>
/// <param name="Thickness">El grosor de una línea; 0 en un rectángulo relleno, que es tan grueso como alto.</param>
internal readonly record struct Rule(PdfBox Box, string Color, double Thickness)
{
    /// <summary>Está pintada: una supuesta no tiene color.</summary>
    public bool IsDrawn => Color.Length > 0;

    /// <summary>¿Es una raya de lado a lado? PDFium añade a la caja de un trazo el doble de lo que pinta.</summary>
    public bool IsAcross => Box.Height - Thickness < TableFinder.Thin && Box.Width > Box.Height;

    /// <summary>¿Es una raya de arriba abajo?</summary>
    public bool IsDown => Box.Width - Thickness < TableFinder.Thin && Box.Height > Box.Width;

    /// <summary>El grosor como lo guarda Word, en octavos de punto.</summary>
    public double Width => Math.Round(Math.Clamp(Thickness > 0 ? Thickness : Math.Min(Box.Width, Box.Height), 0.25, 3) * 8) / 8;
}

/// <summary>Letras seguidas en un renglón, sin espacios.</summary>
internal sealed record Word(IReadOnlyList<Letter> Letters)
{
    public double Left { get; } = Letters.Min(l => l.Glyph.Left);

    public double Right { get; } = Letters.Max(l => l.Glyph.Right);

    /// <summary>La letra más grande manda: es la que no es índice ni exponente.</summary>
    public PdfGlyph Main { get; } = Letters.MaxBy(l => l.Glyph.Size).Glyph;

    public string Text { get; } = string.Concat(Letters.Select(l => l.Glyph.Text));

    /// <summary>Sin los espacios que hacen de aire en una etiqueta de color.</summary>
    public string Bare => Text.Trim();
}

/// <summary>Un dibujo o una foto y dónde está.</summary>
/// <param name="IsDrawn">Sus trazos están en la propia página: no es un archivo que se puso en ella.</param>
internal sealed record Figure(PdfBox Box, byte[] Bytes, string ContentType, bool IsDrawn = false);

/// <summary>Un renglón: palabras a la misma altura, o una figura o una tabla con rayas.</summary>
internal sealed class Row
{
    public Row(IEnumerable<Word> words)
    {
        Words = [.. words.OrderBy(w => w.Left)];

        // Manda el tamaño con más letras: ni un índice ni una palabra de otro tipo de letra algo mayor cambian el renglón.
        var main = Words.SelectMany(w => w.Letters).Select(l => l.Glyph).GroupBy(g => Math.Round(g.Size * 2)).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First().First();
        (Size, Baseline) = (main.Size, main.Baseline);
        (Left, Right) = (Words[0].Left, Words.Max(w => w.Right));
    }

    public Row(PdfBox box, Piece block)
    {
        (Words, Block) = ([], block);
        (Left, Right, Baseline, Size) = (box.Left, box.Right, box.Bottom, box.Height);
    }

    public IReadOnlyList<Word> Words { get; }

    /// <summary>Todo en letra de máquina: en un texto que va en otra, un renglón de código.</summary>
    public bool IsFixed => Block is null && Words.SelectMany(w => w.Letters).All(l => l.Glyph.Font.Monospaced);

    /// <summary>
    /// Lo que avanza cada letra de unos renglones de código y lo que ocupa: LaTeX puede abrirlas para que vayan en columnas.
    /// <c>null</c> si van a su paso.
    /// </summary>
    public static (double Pitch, double Width)? Spread(IEnumerable<Row> rows)
    {
        var (steps, widths) = (new List<double>(), new List<double>());
        foreach (var letters in rows.SelectMany(r => r.Words).Select(w => w.Letters))
        {
            widths.AddRange(letters.Select(l => l.Glyph.Right - l.Glyph.Left));
            steps.AddRange(letters.Zip(letters.Skip(1), (a, b) => (b.Glyph.Left + b.Glyph.Right - a.Glyph.Left - a.Glyph.Right) / 2));
        }

        if (steps.Count == 0)
        {
            return null;
        }

        steps.Sort();
        widths.Sort();
        var (pitch, width) = (steps[steps.Count / 2], widths[widths.Count / 2]);
        return widths.Count(w => Math.Abs(w - width) < width * 0.05) > widths.Count * 0.8 && pitch > width * 1.04 && pitch < width * 2 && steps.Count(s => Math.Abs(s - pitch) < width * 0.1) > steps.Count * 0.8 ? (pitch, width) : null;
    }

    /// <summary>La figura o la tabla; <c>null</c> en un renglón de texto.</summary>
    public Piece? Block { get; }

    public double Left { get; }

    public double Right { get; }

    public double Baseline { get; }

    public double Size { get; }

    public double Top => Baseline - (Block is null ? Size * 0.8 : Size);

    public string Text => string.Join(' ', Words.Select(w => w.Text));

    /// <summary>La etiqueta del párrafo o el título que es, la de casi todas sus letras; <c>null</c> si el archivo no la lleva.</summary>
    public PdfTag? Tag => field ??= Words.SelectMany(w => w.Letters).Any(l => l.Glyph.Tag is not null)
        ? Words.SelectMany(w => w.Letters).GroupBy(l => Declared.BlockOf(l.Glyph.Tag)).MaxBy(g => g.Count())!.Key : null;

    /// <summary>Trozos separados por un hueco mayor que un espacio, como las celdas de una tabla.</summary>
    /// <param name="gap">El hueco, en veces la letra.</param>
    public List<List<Word>> Cells(double gap = 1.08)
    {
        var cells = new List<List<Word>>();
        foreach (var word in Words)
        {
            if (cells.Count > 0 && word.Left - cells[^1][^1].Right <= Size * gap)
            {
                cells[^1].Add(word);
            }
            else
            {
                cells.Add([word]);
            }
        }

        return cells;
    }
}

/// <summary>Renglones que se leen seguidos, con los bordes de su columna.</summary>
internal sealed record Column(IReadOnlyList<Row> Rows, double Left, double Right)
{
    /// <summary>Si es una de dos iguales, cuál.</summary>
    public Lane? Lane { get; init; }
}

/// <summary>Lo que hay en una página, ya en renglones. Sin <see cref="Rows"/>, no tiene texto que se pueda leer.</summary>
internal sealed record PageContent(double Width, double Height, List<Row> Rows, bool IsPicture)
{
    /// <summary>Las barras de color y los recuadros con texto dentro.</summary>
    public IReadOnlyList<Panel> Panels { get; init; } = [];

    /// <summary>
    /// Mete en su recuadro, como una sola pieza, lo que va dentro de los que llevan título, listas, tablas o fórmulas: el fondo de unos
    /// párrafos con sangrías distintas saldría a trozos.
    /// </summary>
    public void Enclose()
    {
        foreach (var panel in Panels.Where(p => p.Box.Height < Height * 0.7))
        {
            var inside = Rows.FindAll(r => r.Block is null ? panel.Holds(r) : r.Block is not BoxPiece && panel.Box.Contains((r.Left + r.Right) / 2, (r.Top + r.Baseline) / 2) && r.Left > panel.Box.Left - 1 && r.Right < panel.Box.Right + 1);
            var title = panel.Title is { } band ? inside.FindAll(r => r.Block is null && r.Baseline - (r.Size * 0.3) < band.Bottom) : [];
            if (inside.Count == title.Count || (panel.Title is null ? !inside.Exists(r => r.Block is not (null or RulePiece) || Marker.Of(r) is not null) : title.Count == 0) || (panel.Title is null && panel.Line is null))
            {
                continue;
            }

            Rows.RemoveAll(inside.Contains);
            var row = new Row(panel.Box, new BoxPiece(panel, title, [.. inside.Except(title)]));
            Rows.Insert(Rows.FindIndex(r => r.Top > row.Top) is >= 0 and var at ? at : Rows.Count, row);
        }
    }

    /// <summary>Todos los renglones de texto, también los de las tablas y los recuadros.</summary>
    public IEnumerable<Row> Texts => Stretches(Rows).SelectMany(s => s).Where(r => r.Block is null);

    /// <summary>Los renglones que se leen seguidos: los de la página, los de cada celda y los de cada recuadro.</summary>
    public static IEnumerable<IReadOnlyList<Row>> Stretches(IReadOnlyList<Row> rows) => rows.SelectMany(r => r.Block switch
    {
        TablePiece table => table.Rows.SelectMany(c => c),
        BoxPiece box => Stretches(box.Title).Concat(Stretches(box.Body)),
        _ => [],
    }).Append(rows);

    /// <summary>El recuadro en el que está un renglón; <c>null</c> si en ninguno.</summary>
    public Panel? PanelOf(Row row) => row.Block is null ? Panels.LastOrDefault(p => p.Holds(row)) : null;

    /// <summary>Los rectángulos de color.</summary>
    public IReadOnlyList<(PdfBox Box, string Color)> Fills { get; init; } = [];

    /// <summary>Todas las rayas.</summary>
    public IReadOnlyList<Rule> Rules { get; init; } = [];

    /// <summary>Las rayas horizontales, que pueden ser de una fracción o de una raíz.</summary>
    public IReadOnlyList<PdfBox> Bars { get; init; } = [];

    /// <summary>Dónde hay letras que no se sabe cuáles son.</summary>
    public IReadOnlyList<PdfBox> Unread { get; init; } = [];

    /// <summary>Los trazos pequeños que no son rayas ni rectángulos: en una fórmula, una flecha o una llave que no se sabe leer.</summary>
    public IReadOnlyList<PdfBox> Strokes { get; init; } = [];

    /// <summary>
    /// El texto del documento no va en letra de máquina: lo que sí va en ella es código, donde cada renglón es suyo y los huecos
    /// son espacios, no columnas.
    /// </summary>
    public bool HasCode { get; init; }

    /// <summary>Lo que se repite en el margen de arriba, que es el encabezado, y en el de abajo.</summary>
    public List<Row> Header { get; } = [];

    public List<Row> Footer { get; } = [];
}

/// <summary>Junta las letras de una página en palabras y renglones, y separa sus figuras.</summary>
internal static partial class PageReader
{
    public static PageContent Read(PdfFile file, int number, PdfPage page)
    {
        var links = page.Links();
        // Fuera de la página, como las marcas de corte de una imprenta, no se ve nada.
        var sheet = new PdfBox(0, 0, page.Width, page.Height);
        var objects = page.Objects().Where(o => sheet.Touches(o.Box, 1)).ToList();
        var glyphs = Compose(Seen([.. page.Glyphs().Where(g => sheet.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3)))], objects));
        var readable = glyphs.Count(g => g.Text[0] is not ((>= '\uE000' and <= '\uF8FF') or '\uFFFD'));
        var area = page.Width * page.Height;

        // Un escaneo, o un texto cuyas letras no dicen cuáles son: se ve la página, pero no se puede leer.
        if (readable < glyphs.Count * 0.7 || (glyphs.Count < 5 && objects.Any(o => o.Kind != PdfObjectKind.Path && Area(o.Box) > area * 0.4)))
        {
            return new PageContent(page.Width, page.Height, [], IsPicture: true);
        }

        var figures = Figures(file, number, page, objects, glyphs);
        var shapes = objects.Where(o => o.Kind == PdfObjectKind.Path && !figures.Exists(f => f.Box.Touches(o.Box))).ToList();
        var fills = shapes.Where(o => o.Fill is not (null or "FFFFFF") && o.Box is { Width: > 6, Height: > 5 } && Area(o.Box) < area * 0.85).Select(o => (o.Box, Color: o.Fill!)).ToList();
        var frames = shapes.Where(o => o.IsBox && o.Stroke is not (null or "FFFFFF") && o.Box.Width > 6 + (2 * o.LineWidth) && o.Box.Height > 5 + (2 * o.LineWidth)).ToList();
        var bands = PanelFinder.Stack([.. shapes.Where(o => o.Fill is not null && !frames.Contains(o)).Select(o => (o.Box, o.Fill!))]);
        var labels = Labels(bands, glyphs);
        var rules = shapes.Where(o => (o.Fill ?? o.Stroke) is not (null or "FFFFFF")).Select(o => new Rule(o.Box, (o.Fill ?? o.Stroke)!, o.Fill is null ? o.LineWidth : 0)).ToList();
        List<PdfBox> strokes = [.. shapes.Where(o => o.Curved && !o.IsBox && o.Box.Width < 60 && o.Box.Height < 60).Select(o => o.Box)];
        var formulas = DeclaredFormulas.Collapse(glyphs, rules);
        AddBullets(glyphs, shapes);
        var words = Words(Padded(glyphs.Where(g => !figures.Exists(f => f.Box.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3)))), labels)
            .Select(g => new Letter(g, links.FirstOrDefault(l => l.Box.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3))).Target,
                labels.LastOrDefault(f => f.Box.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3))).Color) 
                {
                    IsOverlined = rules.Exists(r => IsOver(r.Box, g)),
                    Latex = g.Text == DeclaredFormulas.Mark && g.Tag is { } tag ? formulas.GetValueOrDefault(tag) : null,
                }))
            // La raya se corta en las letras que bajan, como la «g»: cuenta la palabra entera.
            .Select(w => w.Letters.Any(l => l.Link is not null && rules.Exists(r => IsUnder(r.Box, l.Glyph))) ? new Word([.. w.Letters.Select(l => l with { IsUnderlined = true })]) : w).ToList();
        List<Rule> drawn = [.. rules, .. frames.SelectMany(SidesOf)];
        var tables = DeclaredTables.Correct(page, TableFinder.Find(page, drawn, fills, words), drawn, fills, words);
        var panels = PanelFinder.Find(page, [.. bands.Except(labels)], frames, rules, [.. tables.Select(t => t.Box), .. figures.Select(f => f.Box)]);
        words.RemoveAll(w => tables.Exists(t => t.Box.Contains((w.Left + w.Right) / 2, w.Main.Baseline)));
        var rows = Displayed(Rows(words));
        return new PageContent(page.Width, page.Height,
            [
                .. rows.Concat(figures.Select(f => new Row(f.Box, new FigurePiece(f)))).Concat(tables.Select(t => new Row(t.Box, t.Table)))
                    .Concat(TableFinder.Join(rules.Where(r => IsLoose(r.Box))).Where(r => r.Box.Width > 60).Select(r => new Row(r.Box, new RulePiece(r)))).OrderBy(r => r.Top),
            ], IsPicture: false) { Fills = fills, Panels = panels, Rules = rules, Bars = [.. rules.Where(r => r.Box.Height < TableFinder.Thin && r.Box.Width > r.Box.Height * 2 && !strokes.Contains(r.Box)).Select(r => r.Box)], Strokes = strokes, Unread = page.Unread };

        static bool IsOver(PdfBox rule, PdfGlyph glyph) => rule.Height < TableFinder.Thin && char.IsLetter(glyph.Text[0]) && glyph.Baseline - rule.Bottom is var up && up > glyph.Size * 0.4 && up < glyph.Size * 0.8
            && Math.Abs(rule.Left - glyph.Left) < glyph.Size * 0.25 && Math.Abs(rule.Right - glyph.Right) < glyph.Size * 0.25;
        static bool IsUnder(PdfBox rule, PdfGlyph glyph) => rule.Height < TableFinder.Thin && rule.Top - glyph.Baseline is > -1 and < 3.5 && (glyph.Left + glyph.Right) / 2 is var middle && rule.Left < middle && middle < rule.Right;

        // Una raya suelta: ni de una tabla, ni el borde de un recuadro, ni el subrayado de un renglón.
        bool IsLoose(PdfBox rule) => rule.Height < TableFinder.Thin && rule.Width > 6 && !tables.Exists(t => t.Box.Touches(rule, 2) || IsCut(t.Table, rule)) && !fills.Exists(f => f.Box.Touches(rule, 1)) && !panels.Exists(p => p.Line is not null && p.Box.Touches(rule, 1))
            && !rows.Exists(r => rule.Top - r.Baseline is > -1 and < 3.5 && rule.Left > r.Left - 2 && rule.Right < r.Right + 2 && r.Cells(3).Count == 1); // La de un encabezado pasa por el hueco de en medio.

        // Donde una tabla se parte entre dos páginas, su última raya puede quedar algo más allá de lo escrito.
        static bool IsCut(TablePiece table, PdfBox rule) => rule.Left < table.Box.Right && rule.Right > table.Box.Left
            && ((table.Cut.After && rule.Top - table.Box.Bottom is > 0 and < 40) || (table.Cut.Before && table.Box.Top - rule.Bottom is > 0 and < 40));
    }

    [GeneratedRegex(@"^\(([A-Za-z]?[\dIVXLC]*(?:[.\-]?\d+)*[a-z]?)\)$")]
    internal static partial Regex EquationNumber { get; }

    /// <summary>Saca a su propio renglón las fórmulas que van solas y centradas, con el número que lleven al margen.</summary>
    private static List<Row> Displayed(List<Row> rows)
    {
        if (!rows.Exists(r => r.Words[0].Letters[0].Latex is not null))
        {
            return rows;
        }

        var (left, right) = (rows.Min(r => r.Left), rows.Max(r => r.Right));
        return rows.ConvertAll(row =>
        {
            if (row.Words is not [{ Letters: [{ Latex: { } latex, Glyph: var glyph }] } formula, ..] || row.Words.Count > 2 || rows.Exists(r => r != row && r.Tag is not null && r.Tag == row.Tag))
            {
                return row;
            }

            var number = row.Words.Count > 1 ? EquationNumber.Match(row.Words[1].Text) : null;
            var isCentered = Math.Abs(formula.Left - left - (right - formula.Right)) < Math.Max(12, glyph.Size * 1.5) || number is not null;
            if (number is { Success: false } || !isCentered || formula.Left < left + glyph.Size)
            {
                return row;
            }

            var box = new PdfBox(formula.Left, glyph.Ink!.Value.Top, formula.Right, glyph.Ink.Value.Bottom);
            return new Row(box, new EquationPiece(latex, number?.Groups[1].Value, box));
        });
    }

    /// <summary>
    /// Los rectángulos que solo resaltan unas palabras: ciñen su texto. Los que son mucho más anchos que él son la barra de un título
    /// o el fondo de una celda.
    /// </summary>
    private static List<(PdfBox Box, string Color)> Labels(List<(PdfBox Box, string Color)> fills, List<PdfGlyph> glyphs) => fills.FindAll(f =>
    {
        if (f.Color == "FFFFFF" || f.Box is not { Width: > 6, Height: > 5 })
        {
            return false;
        }

        var inside = glyphs.Where(g => f.Box.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3))).OrderBy(g => g.Left).ToList();
        return inside.Count > 0 && inside.Max(g => g.Size) is var size && f.Box.Height < size * 2
            && inside[0].Left - f.Box.Left < size * 1.2 && f.Box.Right - inside[^1].Right < size * 1.2 && inside.Zip(inside.Skip(1)).All(p => p.Second.Left - p.First.Right < size * 3);
    });

    /// <summary>Los cuatro lados de un rectángulo dibujado con línea, como si fueran rayas sueltas.</summary>
    private static IEnumerable<Rule> SidesOf(PdfObject frame)
    {
        var (color, half) = (frame.Stroke!, frame.LineWidth / 2);
        var (left, top, right, bottom) = (frame.Box.Left + frame.LineWidth, frame.Box.Top + frame.LineWidth, frame.Box.Right - frame.LineWidth, frame.Box.Bottom - frame.LineWidth);
        yield return new Rule(new PdfBox(left, top - half, right, top + half), color, frame.LineWidth);
        yield return new Rule(new PdfBox(left, bottom - half, right, bottom + half), color, frame.LineWidth);
        yield return new Rule(new PdfBox(left - half, top, left + half, bottom), color, frame.LineWidth);
        yield return new Rule(new PdfBox(right - half, top, right + half, bottom), color, frame.LineWidth);
    }

    /// <summary>Las viñetas que son un cuadrado o un círculo dibujado delante de un renglón se leen como la letra que harían.</summary>
    private static void AddBullets(List<PdfGlyph> glyphs, List<PdfObject> shapes)
    {
        foreach (var box in shapes.Where(s => s.Fill is not (null or "FFFFFF") && s.Box is { Width: > 1.5 and < 7, Height: > 1.5 and < 7 } && Math.Abs(s.Box.Width - s.Box.Height) < 0.6).Select(s => s.Box))
        {
            var middle = (box.Top + box.Bottom) / 2;
            var level = glyphs.Where(g => g.Baseline - middle is var up && up > g.Size * 0.1 && up < g.Size * 0.55).ToList();
            if (level.Where(g => g.Left > box.Right).OrderBy(g => g.Left).FirstOrDefault() is { Text.Length: > 0 } first && first.Left - box.Right < first.Size * 2 && first.Left - box.Right > first.Size * 0.2 && box.Width < first.Size * 0.6
                && level.TrueForAll(g => g.Left > box.Right))
            {
                glyphs.Insert(glyphs.IndexOf(first), first with { Text = "•", Left = box.Left, Right = box.Right });
            }
        }
    }

    /// <summary>
    /// Una etiqueta de color deja aire a los lados de su texto: son espacios que no se parten, con el mismo fondo, como se hacen en
    /// Word.
    /// </summary>
    private static IEnumerable<PdfGlyph> Padded(IEnumerable<PdfGlyph> glyphs, List<(PdfBox Box, string Color)> fills)
    {
        const double space = 0.278; // El de casi todas las letras, en veces su tamaño.
        PdfGlyph? last = null;
        PdfBox? open = null;
        foreach (var glyph in glyphs)
        {
            var at = fills.FindLastIndex(f => f.Box.Height > glyph.Size && f.Box.Contains((glyph.Left + glyph.Right) / 2, glyph.Baseline - (glyph.Size * 0.3)));
            PdfBox? box = at < 0 ? null : fills[at].Box;
            if (box != open)
            {
                foreach (var pad in Pads(last, open?.Right ?? 0, isEnd: true))
                {
                    yield return pad;
                }

                var starts = false;
                foreach (var pad in Pads(box is null ? null : glyph, box?.Left ?? 0, isEnd: false))
                {
                    yield return pad with { AfterSpace = !starts && glyph.AfterSpace };
                    starts = true;
                }

                yield return starts ? glyph with { AfterSpace = false } : glyph;
            }
            else
            {
                yield return glyph;
            }

            (last, open) = (glyph, box);
        }

        foreach (var pad in Pads(last, open?.Right ?? 0, isEnd: true))
        {
            yield return pad;
        }

        IEnumerable<PdfGlyph> Pads(PdfGlyph? beside, double edge, bool isEnd)
        {
            if (beside is not { } glyph || (isEnd && open is null))
            {
                yield break;
            }

            var from = isEnd ? glyph.Right : edge;
            var room = isEnd ? edge - glyph.Right : glyph.Left - edge;
            var count = (int)Math.Clamp(Math.Round(room / (glyph.Size * space)), 0, 4);
            for (var i = 0; i < count; i++)
            {
                yield return glyph with { Text = "\u00A0", Left = from + (room * i / count), Right = from + (room * (i + 1) / count), AfterSpace = false };
            }
        }
    }

    /// <summary>
    /// Las letras que se ven. Las blancas sobre el papel, como los números de renglón que deja una imprenta, no se ven en el PDF y
    /// aquí harían de columna. Si son casi todas, es que lo que llevan detrás no se ha sabido leer.
    /// </summary>
    private static IReadOnlyList<PdfGlyph> Seen(IReadOnlyList<PdfGlyph> glyphs, IReadOnlyList<PdfObject> objects)
    {
        var backs = objects.Where(o => o.Kind != PdfObjectKind.Path || o.Fill is not (null or "FFFFFF")).ToList();
        var seen = glyphs.Where(g => g.Color != "FFFFFF" || backs.Exists(o => o.Box.Touches(new PdfBox(g.Left, g.Baseline - g.Size, g.Right, g.Baseline)))).ToList();
        return seen.Count * 2 > glyphs.Count ? seen : glyphs;
    }

    private static double Area(PdfBox box) => Math.Max(0, box.Width) * Math.Max(0, box.Height);

    // ---------------------------------------------------------------- Letras y palabras

    /// <summary>Deshace las ligaduras (ﬁ) y junta con su letra las tildes que TeX dibuja aparte.</summary>
    private static List<PdfGlyph> Compose(IReadOnlyList<PdfGlyph> glyphs)
    {
        var read = new List<PdfGlyph>(glyphs.Count);
        for (var i = 0; i < glyphs.Count; i++)
        {
            var glyph = glyphs[i];
            if (read.Count > 0 && read[^1] is var before && before.Left == glyph.Left && before.Right == glyph.Right && before.Baseline == glyph.Baseline)
            {
                read[^1] = before with { Text = before.Text + glyph.Text }; // Las letras de una ligadura, todas en el mismo sitio.
                continue;
            }

            char? mark = glyph.Text switch
            {
                "´" or "\u02CA" => '\u0301',
                "`" or "\u02CB" => '\u0300',
                "¨" => '\u0308',
                "ˆ" or "^" => '\u0302',
                "˜" or "~" => '\u0303',
                "¸" => '\u0327',
                "ˇ" => '\u030C',
                "˚" => '\u030A',
                _ => null,
            };
            if (mark is { } accent && i + 1 < glyphs.Count && glyphs[i + 1] is var next && next.Text.Length == 1 && (char.IsLetter(next.Text[0]) || next.Text == "ı")
                && Math.Abs(next.Left + next.Right - glyph.Left - glyph.Right) < glyph.Size * 0.6)
            {
                var composed = ((next.Text == "ı" ? "i" : next.Text) + accent).Normalize(NormalizationForm.FormC);
                if (composed.Length == 1)
                {
                    read.Add(next with { Text = composed });
                    i++;
                    continue;
                }
            }

            read.Add(glyph.Text[0] switch
            {
                >= '\uFB00' and <= '\uFB06' => glyph with { Text = glyph.Text.Normalize(NormalizationForm.FormKC) },
                'I' when glyph.Font.Name.StartsWith("MSAM", StringComparison.OrdinalIgnoreCase) => glyph with { Text = "•" }, // El triángulo de las listas de beamer.
                _ => glyph,
            });
        }

        return SymbolJoiner.Join(read);
    }

    private static List<Word> Words(IEnumerable<Letter> letters)
    {
        var words = new List<Word>();
        var current = new List<Letter>();
        foreach (var letter in letters)
        {
            if (current.Count > 0)
            {
                var (last, next) = (current[^1].Glyph, letter.Glyph);
                var size = Math.Max(last.Size, next.Size);
                var gap = next.Left - last.Right;

                // Tras un signo el hueco es más estrecho: la letra se le arrima, y un renglón justo encoge el espacio.
                var least = last.Text[^1] is ',' or '.' or ';' or ':' or '!' or '?' && char.IsLetter(next.Text[0]) ? 0.1 : 0.16;
                if (next.AfterSpace || AfterDots(letter) || gap > size * least || gap < -size * 0.5 || Math.Abs(next.Baseline - last.Baseline) > size * 0.6)
                {
                    words.Add(new Word([.. current]));
                    current.Clear();
                }
            }

            current.Add(letter);
        }

        if (current.Count > 0)
        {
            words.Add(new Word([.. current]));
        }

        return words;

        // Los puntos de un índice llegan casi hasta el número de página.
        bool AfterDots(Letter letter) => letter.Glyph.Text != "." && current.Count > 3 && current.TakeLast(4).All(l => l.Glyph.Text == ".");
    }

    /// <summary>Palabras a la misma altura; un índice o un exponente va en el renglón de su base.</summary>
    internal static List<Row> Rows(IEnumerable<Word> words)
    {
        var rows = new List<List<Word>>();
        foreach (var word in words.OrderByDescending(w => Math.Round(w.Main.Size)).ThenBy(w => w.Main.Baseline))
        {
            var row = rows.Where(r => Math.Abs(r[0].Main.Baseline - word.Main.Baseline) < (word.Main.Size < r[0].Main.Size * 0.8 ? r[0].Main.Size * 0.5 : r[0].Main.Size * 0.3))
                .MinBy(r => Math.Abs(r[0].Main.Baseline - word.Main.Baseline));
            if (row is null)
            {
                rows.Add([word]);
            }
            else
            {
                row.Add(word);
            }
        }

        return [.. rows.Select(r => new Row(r)).OrderBy(r => r.Baseline)];
    }

    // ---------------------------------------------------------------- Figuras

    /// <summary>
    /// Las fotos y los dibujos. Los trazos que se tocan forman un dibujo; las rayas de una tabla, un recuadro o el fondo
    /// de la página no lo son. Una foto sola sale con sus propios píxeles y lo demás, como un PDF con ese trozo de página.
    /// </summary>
    private static List<Figure> Figures(PdfFile file, int number, PdfPage page, IReadOnlyList<PdfObject> objects, List<PdfGlyph> glyphs)
    {
        const double join = 4;
        var area = page.Width * page.Height;
        var groups = new List<(PdfBox Box, List<PdfObject> Items)>();
        foreach (var item in objects.Where(o => Area(o.Box) < area * 0.85 && o.Box.Touches(new PdfBox(0, 0, page.Width, page.Height))))
        {
            var (box, items) = (item.Box, new List<PdfObject> { item });
            for (var touching = groups.FindIndex(g => g.Box.Touches(box, join)); touching >= 0; touching = groups.FindIndex(g => g.Box.Touches(box, join)))
            {
                box = box.Union(groups[touching].Box);
                items.AddRange(groups[touching].Items);
                groups.RemoveAt(touching);
            }

            groups.Add((box, items));
        }

        var figures = new List<Figure>();
        var plots = Plots(page, groups).ToList();
        var drawings = plots.Where(g => g.Items.Count == 0 || (g.Box is { Width: >= 30, Height: >= 30 } && DrawingFinder.IsDrawing(g.Items))).Select(g => g.Box).ToList();
        if (drawings.Count > 0)
        {
            drawings = DrawingFinder.WithLabels(drawings, Rows(Words(glyphs.Select(g => new Letter(g, null)))), page.Turned, plots.ConvertAll(p => p.Box));
            plots = [.. drawings.Select(d => (d with { Left = d.Left - 1, Top = d.Top - 1, Right = d.Right + 1, Bottom = d.Bottom + 1 }, new List<PdfObject>())), .. plots.Where(p => !drawings.Exists(d => d.Touches(p.Box)))];
        }

        foreach (var (box, items) in plots)
        {
            // Una matriz o una gráfica con rótulos girados: se corta entera, con los rótulos de alrededor.
            if (items.Count == 0)
            {
                if (file.Extract(number, box) is { } plot)
                {
                    figures.Add(new Figure(box, plot, "application/pdf", !objects.Any(o => o.Kind != PdfObjectKind.Path && o.Box.Touches(box))));
                }

                continue;
            }

            var pictures = items.Count(i => i.Kind != PdfObjectKind.Path);
            var curves = items.Count(i => i.Curved);

            // Una curva hecha de trazos muy cortos. Word dibuja cada cruce de las rayas de una tabla con un cuadrado aparte: esos no cuentan.
            var specks = items.FindAll(i => i.Box is { Width: < 4, Height: < 4 });
            if (specks.Count >= 20)
            {
                var sides = items.FindAll(i => i.IsBox && i.Box is { Width: >= 4, Height: < 4 } or { Width: < 4, Height: >= 4 });
                curves += specks.Count(i => !(i.IsBox && i.Fill is not null && sides.Exists(o => o.Box.Touches(i.Box, 0.2)))) / 20;
            }

            if (box.Width < 12 || box.Height < 12 || (pictures == 0 && (curves < 3 || box.Width < 40 || box.Height < 40)))
            {
                continue;
            }

            // Con mucho texto encima es un fondo o un recuadro, no una figura.
            var text = glyphs.Where(g => box.Contains((g.Left + g.Right) / 2, g.Baseline)).Sum(g => (g.Right - g.Left) * g.Size);
            if (text > Area(box) * 0.25)
            {
                continue;
            }

            if (items is [{ Jpeg: { } jpeg }] && text == 0)
            {
                figures.Add(new Figure(box, jpeg, "image/jpeg"));
                continue;
            }

            if (items is [{ Kind: PdfObjectKind.Image } picture] && text == 0 && page.Pixels(picture) is { } pixels)
            {
                figures.Add(new Figure(box, Png.Encode(pixels.Width, pixels.Height, pixels.Rgba), "image/png"));
                continue;
            }

            var cut = new PdfBox(Math.Max(0, box.Left - 1), Math.Max(0, box.Top - 1), Math.Min(page.Width, box.Right + 1), Math.Min(page.Height, box.Bottom + 1));
            if (file.Extract(number, cut) is { } drawing)
            {
                figures.Add(new Figure(cut, drawing, "application/pdf", pictures == 0));
            }
        }

        return figures;
    }

    /// <summary>
    /// Junta en un solo recorte, sin trazos, los dibujos con letras giradas al lado, que no son una tabla: el recorte llega
    /// de lado a lado para que entren sus rótulos. Los demás quedan como estaban.
    /// </summary>
    private static IEnumerable<(PdfBox Box, List<PdfObject> Items)> Plots(PdfPage page, List<(PdfBox Box, List<PdfObject> Items)> groups)
    {
        const double near = 30, close = 14;
        var plots = new List<PdfBox>();
        foreach (var (box, items) in groups.Where(g => g.Items.Count >= 6 && g.Box is { Width: > 60, Height: > 40 }))
        {
            var labels = page.Turned.Where(t => t.Touches(box, near)).ToList();
            if (labels.Count < 3)
            {
                continue;
            }

            // Los rótulos seguidos y los dibujos pequeños pegados, como los cuadros de la leyenda.
            var plot = box;
            for (var before = default(PdfBox); before != plot;)
            {
                before = plot;
                plot = page.Turned.Where(t => t.Touches(before, close)).Concat(groups.Select(g => g.Box).Where(g => g.Height < 40 && g.Height > 3 && g.Touches(before, close))).Aggregate(plot, (a, b) => a.Union(b));
            }

            plots.Add(new PdfBox(page.Width * 0.08, Math.Max(0, plot.Top - 2), page.Width * 0.92, Math.Min(page.Height, plot.Bottom + 2)));
        }

        return plots.Select(p => (p, new List<PdfObject>())).Concat(groups.Where(g => !plots.Exists(p => p.Touches(g.Box))));
    }

    // ---------------------------------------------------------------- Columnas

    /// <summary>
    /// Los renglones en orden de lectura. Donde hay varios seguidos con el mismo pasillo en blanco y texto a los dos lados,
    /// se lee la columna de la izquierda y luego la de la derecha.
    /// </summary>
    public static List<Column> Columns(List<Row> rows, double left, double right, bool hasCode = false)
    {
        const int least = 4;
        var best = (From: 0, To: 0, X: 0d);
        for (var x = left + 80; x < right - 80; x += 2)
        {
            var from = 0;
            for (var i = 0; i <= rows.Count; i++)
            {
                if (i < rows.Count && IsFree(rows[i], x))
                {
                    continue;
                }

                if (i - from > best.To - best.From && IsAisle(rows, from, i, x, hasCode))
                {
                    best = (from, i, x);
                }

                from = i + 1;
            }
        }

        if (best.To - best.From < least)
        {
            return rows.Count == 0 ? [] : [new Column(rows, left, right)];
        }

        // El último renglón, corto, de un párrafo a todo el ancho no es lo primero de una columna.
        if (best.From > 0 && rows[best.From - 1] is { Block: null } above && rows[best.From] is { Block: null } closing && closing.Right < best.X
            && Math.Abs(closing.Size - above.Size) < 0.5 && closing.Baseline - above.Baseline < closing.Size * 1.5)
        {
            best.From++;
        }

        var inside = rows[best.From..best.To];
        List<Row> Side(bool first) =>
        [
            .. Rows(inside.SelectMany(r => r.Words).Where(w => w.Left < best.X == first))
                .Concat(inside.Where(r => r.Block is not null && r.Left < best.X == first)).OrderBy(r => r.Top),
        ];
        var (one, two) = (Side(true), Side(false));

        // Dos columnas de texto miden lo mismo; si no, una es una nota al margen o parte de otra cosa.
        var (end, start) = (EndOf(one), two.Min(r => r.Left));
        var isEven = Math.Abs(end - left - (right - start)) < (right - left) * 0.05;
        List<Column> Lanes(List<Column> columns, bool isSecond) => isEven ? columns.ConvertAll(c => c with { Lane = new Lane(isSecond, start - end) }) : columns;
        return
        [
            .. Columns(rows[..best.From], left, right, hasCode),
            .. Lanes(Columns(one, left, end, hasCode), isSecond: false),
            .. Lanes(Columns(two, start, right, hasCode), isSecond: true),
            .. Columns(rows[best.To..], left, right, hasCode),
        ];

        // Donde acaban casi todos sus renglones: uno suelto que se sale no ensancha la columna.
        static double EndOf(List<Row> rows)
        {
            var ends = rows.Where(r => r.Block is null).Select(r => r.Right).Order().ToList();
            var most = ends.Select(e => (End: e, Count: ends.Count(o => Math.Abs(o - e) <= 0.3))).OrderByDescending(e => e.Count).FirstOrDefault();
            return most.Count >= Math.Max(3, ends.Count * 0.3) ? most.End : rows.Max(r => r.Right);
        }

        static bool IsFree(Row row, double x) => row.Block is null ? !row.Words.Any(w => w.Left < x + 3.5 && w.Right > x - 3.5) : row.Left > x || row.Right < x;

        // Las palabras de un trozo de renglón; el que casi solo lleva cifras, como el de una tabla de datos, no pasa de una.
        static int Phrase(IEnumerable<Word> words) => words.ToList() is var all && all.Count(w => w.Text.Any(char.IsLetter) && !w.Text.Any(char.IsDigit)) * 2 >= all.Count ? all.Count : Math.Min(all.Count, 1);

        // Con frases a los dos lados: en una tabla casi todas las celdas tienen una o dos palabras, o cifras.
        static bool IsAisle(List<Row> rows, int from, int to, double x, bool hasCode)
        {
            // Los renglones de dos columnas no siempre caen a la misma altura: se cuentan los de cada lado.
            var texts = rows[from..to].Where(r => r.Block is null && !(hasCode && r.IsFixed)).Select(r => (Left: Phrase(r.Words.Where(w => w.Left < x)), Right: Phrase(r.Words.Where(w => w.Left > x)))).ToList();
            var (lefts, rights) = (texts.Count(t => t.Left >= 3), texts.Count(t => t.Right >= 3));
            var both = texts.Where(t => t is { Left: > 0, Right: > 0 }).ToList();
            return Math.Min(lefts, rights) >= least && lefts > texts.Count(t => t.Left > 0) * 0.35 && rights > texts.Count(t => t.Right > 0) * 0.35
                && (both.Count < least || both.Count(t => t is { Left: >= 3, Right: >= 3 }) > both.Count * 0.35);
        }
    }
}
