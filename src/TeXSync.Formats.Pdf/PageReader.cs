using System.Text;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Una letra con su vínculo, si lo tiene.</summary>
internal readonly record struct Letter(PdfGlyph Glyph, string? Link);

/// <summary>Letras seguidas en un renglón, sin espacios.</summary>
internal sealed record Word(IReadOnlyList<Letter> Letters)
{
    public double Left { get; } = Letters.Min(l => l.Glyph.Left);

    public double Right { get; } = Letters.Max(l => l.Glyph.Right);

    /// <summary>La letra más grande manda: es la que no es índice ni exponente.</summary>
    public PdfGlyph Main { get; } = Letters.MaxBy(l => l.Glyph.Size).Glyph;

    public string Text { get; } = string.Concat(Letters.Select(l => l.Glyph.Text));
}

/// <summary>Un dibujo o una foto y dónde está.</summary>
internal sealed record Figure(PdfBox Box, byte[] Bytes, string ContentType);

/// <summary>Un renglón: palabras a la misma altura, o una figura o una tabla con rayas.</summary>
internal sealed class Row
{
    public Row(IEnumerable<Word> words)
    {
        Words = [.. words.OrderBy(w => w.Left)];
        var main = Words.MaxBy(w => w.Main.Size)!.Main;
        (Size, Baseline) = (main.Size, main.Baseline);
        (Left, Right) = (Words[0].Left, Words.Max(w => w.Right));
    }

    public Row(PdfBox box, Piece block)
    {
        (Words, Block) = ([], block);
        (Left, Right, Baseline, Size) = (box.Left, box.Right, box.Bottom, box.Height);
    }

    public IReadOnlyList<Word> Words { get; }

    /// <summary>La figura o la tabla; <c>null</c> en un renglón de texto.</summary>
    public Piece? Block { get; }

    public double Left { get; }

    public double Right { get; }

    public double Baseline { get; }

    public double Size { get; }

    public double Top => Baseline - (Block is null ? Size * 0.8 : Size);

    public string Text => string.Join(' ', Words.Select(w => w.Text));

    /// <summary>Trozos separados por un hueco mayor que un espacio, como las celdas de una tabla.</summary>
    /// <param name="gap">El hueco, en veces la letra.</param>
    public List<List<Word>> Cells(double gap = 1.1)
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
internal sealed record Column(IReadOnlyList<Row> Rows, double Left, double Right);

/// <summary>Lo que hay en una página, ya en renglones. Sin <see cref="Rows"/>, no tiene texto que se pueda leer.</summary>
internal sealed record PageContent(double Width, double Height, List<Row> Rows, bool IsPicture);

/// <summary>Junta las letras de una página en palabras y renglones, y separa sus figuras.</summary>
internal static class PageReader
{
    public static PageContent Read(PdfFile file, int number, PdfPage page)
    {
        var links = page.Links();
        var glyphs = Compose(page.Glyphs());
        var objects = page.Objects();
        var readable = glyphs.Count(g => g.Text[0] is not ((>= '\uE000' and <= '\uF8FF') or '\uFFFD'));
        var area = page.Width * page.Height;

        // Un escaneo, o un texto cuyas letras no dicen cuáles son: se ve la página, pero no se puede leer.
        if (readable < glyphs.Count * 0.7 || (glyphs.Count < 5 && objects.Any(o => o.Kind != PdfObjectKind.Path && Area(o.Box) > area * 0.4)))
        {
            return new PageContent(page.Width, page.Height, [], IsPicture: true);
        }

        var figures = Figures(file, number, page, objects, glyphs);
        var words = Words(glyphs.Where(g => !figures.Exists(f => f.Box.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3))))
            .Select(g => new Letter(g, links.FirstOrDefault(l => l.Box.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3))).Target)));
        var tables = TableFinder.Find(page, [.. objects.Where(o => !figures.Exists(f => f.Box.Touches(o.Box)))], words);
        words.RemoveAll(w => tables.Exists(t => t.Box.Contains((w.Left + w.Right) / 2, w.Main.Baseline)));
        return new PageContent(page.Width, page.Height,
            [.. Rows(words).Concat(figures.Select(f => new Row(f.Box, new FigurePiece(f)))).Concat(tables.Select(t => new Row(t.Box, t.Table))).OrderBy(r => r.Top)], IsPicture: false);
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

        return read;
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
                if (next.AfterSpace || gap > size * 0.16 || gap < -size * 0.5 || Math.Abs(next.Baseline - last.Baseline) > size * 0.6)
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
    /// de la página no lo son. Una foto JPEG sola sale tal cual y lo demás, como un PDF con ese trozo de página.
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
        foreach (var (box, items) in groups)
        {
            var pictures = items.Count(i => i.Kind != PdfObjectKind.Path);
            var curves = items.Count(i => i.Curved);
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

            var cut = new PdfBox(Math.Max(0, box.Left - 1), Math.Max(0, box.Top - 1), Math.Min(page.Width, box.Right + 1), Math.Min(page.Height, box.Bottom + 1));
            if (file.Extract(number, cut) is { } drawing)
            {
                figures.Add(new Figure(cut, drawing, "application/pdf"));
            }
        }

        return figures;
    }

    // ---------------------------------------------------------------- Columnas

    /// <summary>
    /// Los renglones en orden de lectura. Donde hay varios seguidos con el mismo pasillo en blanco y texto a los dos lados,
    /// se lee la columna de la izquierda y luego la de la derecha.
    /// </summary>
    public static List<Column> Columns(List<Row> rows, double left, double right)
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

                if (i - from > best.To - best.From && IsAisle(rows, from, i, x))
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

        var inside = rows[best.From..best.To];
        List<Row> Side(bool first) =>
        [
            .. Rows(inside.SelectMany(r => r.Words).Where(w => w.Left < best.X == first))
                .Concat(inside.Where(r => r.Block is not null && r.Left < best.X == first)).OrderBy(r => r.Top),
        ];
        var (one, two) = (Side(true), Side(false));
        return
        [
            .. Columns(rows[..best.From], left, right),
            .. Columns(one, left, one.Max(r => r.Right)),
            .. Columns(two, two.Min(r => r.Left), right),
            .. Columns(rows[best.To..], left, right),
        ];

        static bool IsFree(Row row, double x) => row.Block is null ? !row.Words.Any(w => w.Left < x + 3.5 && w.Right > x - 3.5) : row.Left > x || row.Right < x;

        // Con frases a los dos lados: en una tabla casi todas las celdas tienen una o dos palabras.
        static bool IsAisle(List<Row> rows, int from, int to, double x)
        {
            var both = rows[from..to].Where(r => r.Left < x && r.Right > x && r.Block is null).ToList();
            var phrases = both.Count(r => r.Words.Count(w => w.Left < x) >= 3 && r.Words.Count(w => w.Left > x) >= 3);
            return phrases >= least && phrases > both.Count * 0.35;
        }
    }
}
