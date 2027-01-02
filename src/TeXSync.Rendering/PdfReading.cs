using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>
/// Una página de un PDF en el orden en que se lee. El archivo solo dice dónde va cada letra: de ahí salen sus columnas, sus renglones, las
/// fórmulas de varios pisos y los párrafos (ADR-0051). Cada letra tiene un puesto, desde 0; los espacios no: se saben por lo que hay delante.
/// </summary>
internal sealed partial class PdfReading
{
    /// <summary>Lo que separa a una letra de la anterior de su renglón.</summary>
    private enum Gap : byte
    {
        None,
        Space,
        Cell,
        Row,
    }

    /// <summary>Un trozo de renglón sin nada encima ni debajo, o un piso de una fórmula: sus puestos y su sitio.</summary>
    private readonly record struct Piece(int First, int End, PdfBox Box);

    /// <summary>Una parte de un renglón, de izquierda a derecha: con varios pisos si es una fracción o una matriz.</summary>
    private readonly record struct Part(ImmutableArray<Piece> Pieces, PdfBox Box)
    {
        public int First => Pieces[0].First;

        public int End => Pieces[^1].End;
    }

    private sealed record Line(ImmutableArray<Part> Parts, PdfBox Box, double Baseline, double Size, bool IsDisplay)
    {
        public int First => Parts[0].First;

        public int End => Parts[^1].End;

        /// <summary>Empieza un párrafo.</summary>
        public bool Starts { get; set; } = true;

        /// <summary>El número de la página, solo en su sitio.</summary>
        public bool IsFolio { get; set; }

        /// <summary>Los huecos anchos entre sus letras: así se ven las celdas de una tabla.</summary>
        public ImmutableArray<(int At, double Left, double Right)> Wide { get; init; } = [];

        public bool HasCells { get; set; }
    }

    /// <summary>Un trozo de página que se lee entero antes de pasar al siguiente.</summary>
    /// <param name="Cell">Hasta dónde manda: entre todos llenan la página.</param>
    private sealed record Column(PdfBox Cell, int FirstLine, int EndLine, bool IsTurned);

    /// <summary>Letras seguidas del archivo, sin espacios y en la misma línea base.</summary>
    private sealed class Word
    {
        public required List<int> Letters { get; init; }

        public required PdfBox Box { get; set; }

        /// <summary>El alto de su letra, sin contar lo que la fuente reserva de más; en un signo grande, lo que pinta.</summary>
        public double Top { get; set; }

        public double Bottom { get; set; }

        public double Baseline { get; set; }

        public double Size { get; init; }

        public bool IsTall { get; init; }

        /// <summary>Un sumatorio o algo así, con límites encima y debajo.</summary>
        public bool IsLimited { get; init; }

        /// <summary>Una palabra de verdad, y no una cifra ni un trozo de fórmula.</summary>
        public bool IsText { get; set; }

        /// <summary>Empieza en minúscula: al principio de un renglón, es que sigue una frase.</summary>
        public bool IsLower { get; set; }

        /// <summary>El número de una referencia o de un punto de una lista, como «[12]» o «12.»; 0 si no lo es.</summary>
        public int Number { get; set; }

        /// <summary>Subíndices, superíndices y límites que van con ella.</summary>
        public List<Word> Scripts { get; } = [];

        public double Left => Box.Left;

        public double Right => Box.Right;

        /// <summary>Hasta dónde llega con sus índices.</summary>
        public double FullRight => Scripts.Count == 0 ? Right : Math.Max(Right, Scripts.Max(s => s.FullRight));

        public double FullLeft => Scripts.Count == 0 ? Left : Math.Min(Left, Scripts.Min(s => s.FullLeft));

        public double Middle => (Top + Bottom) / 2;
    }

    /// <summary>Las palabras de una misma línea base.</summary>
    private sealed class Row(double baseline, double size)
    {
        public double Baseline => baseline;

        public double Size => size;

        public List<Word> Words { get; } = [];

        public double Top => baseline - (size * Above);

        public double Bottom => baseline + (size * Below);
    }

    /// <summary>Lo que ocupa una letra por encima y por debajo de su línea base, en su tamaño: justo uno, y por eso dos renglones de texto no se pisan.</summary>
    private const double Above = 0.75;
    private const double Below = 0.25;

    private readonly ImmutableArray<PdfLetter> _letters;
    private readonly List<int> _order = [];
    private readonly List<Gap> _gaps = [];
    private readonly List<Line> _lines = [];
    private readonly List<Column> _columns = [];

    /// <summary>El puesto de cada letra del archivo; -1 si no se ve.</summary>
    private readonly int[] _places;

    public PdfReading(ImmutableArray<PdfLetter> letters, double width, double height)
    {
        _letters = letters;
        _places = new int[letters.Length];
        Array.Fill(_places, -1);
        var (words, turned) = Words();
        if (words.Count > 0)
        {
            foreach (var (cell, own) in Cut(words, new PdfBox(0, 0, width, height), 0))
            {
                Add(cell, own);
            }
        }

        // Lo girado, como el sello del margen de un artículo, no se mezcla con lo demás.
        foreach (var word in turned)
        {
            var first = _order.Count;
            Take(word, Gap.None);
            _columns.Add(new Column(word.Box, _lines.Count, _lines.Count + 1, IsTurned: true));
            _lines.Add(new Line([new Part([new Piece(first, _order.Count, word.Box)], word.Box)], word.Box, word.Baseline, word.Size, IsDisplay: true));
        }

        for (var i = 0; i < _order.Count; i++)
        {
            _places[_order[i]] = i;
        }

        MarkFolio(height);
    }

    /// <summary>Cuántas letras se ven.</summary>
    public int Count => _order.Count;

    public PdfLetter this[int place] => _letters[_order[place]];

    /// <summary>Los puestos seguidos de unas letras del archivo, que pueden estar en varios renglones.</summary>
    public IEnumerable<(int First, int End)> PlacesOf(int first, int last)
    {
        var places = Enumerable.Range(first, last - first + 1).Select(i => _places[i]).Where(p => p >= 0).Order().ToList();
        for (var (from, i) = (0, 1); i <= places.Count; i++)
        {
            if (i == places.Count || places[i] != places[i - 1] + 1)
            {
                yield return (places[from], places[i - 1] + 1);
                from = i;
            }
        }
    }

    // ---- Del archivo a palabras ----

    /// <summary>Lo que se ve de una letra: algunas fuentes reservan varias veces su alto.</summary>
    private static PdfBox Shown(PdfLetter letter) => letter switch
    {
        { Ink: { } ink } => ink,
        { Size: > 0, IsTurned: false } => letter.Box with { Top = Math.Max(letter.Box.Top, letter.Baseline - letter.Size), Bottom = Math.Min(letter.Box.Bottom, letter.Baseline + (letter.Size * 0.35)) },
        _ => letter.Box,
    };

    private (List<Word> Words, List<Word> Turned) Words()
    {
        List<Word> words = [], turned = [];
        Word? last = null;

        // El tamaño más usado: un paréntesis mucho mayor es el de una fórmula, aunque su fuente no lo diga.
        var sizes = _letters.Where(l => l.Size > 0 && l.Text.Length > 0).Select(l => l.Size).Order().ToList();
        var em = sizes.Count > 0 ? sizes[sizes.Count / 2] : 0;
        for (var (i, apart) = (0, false); i < _letters.Length; i++)
        {
            var letter = _letters[i];
            if (letter.Text.Length == 0 || letter.Box.Width <= 0 || string.IsNullOrWhiteSpace(letter.Text))
            {
                apart |= letter.Text.Length > 0;
                continue;
            }

            var box = Shown(letter);
            var size = letter.Size > 0 ? letter.Size : box.Height;
            var baseline = letter.Size > 0 ? letter.Baseline : box.Bottom - (size * Below);
            if (letter.IsTurned)
            {
                // Seguidas, son un solo sello, también con espacios.
                if (last is { } stamp && turned.Count > 0 && stamp == turned[^1] && stamp.Box.Touches(box, size))
                {
                    stamp.Letters.Add(i);
                    stamp.Box = stamp.Box.Union(box);
                }
                else
                {
                    turned.Add(last = NewWord(i, box, baseline, size, tall: false));
                }

                apart = false;
                continue;
            }

            // Un acento suelto va con la letra que lo lleva, aunque una mayúscula lo ponga más alto. LaTeX lo escribe antes; LibreOffice, a veces después.
            if ((IsAccent(letter) || letter.Text is "~" or "^" or "˙" or "ˉ") && HolderOf(i) is { } holder)
            {
                baseline = holder.Baseline;
            }

            // Estirado para abrazar una fórmula, su tamaño no dice nada: cuenta el de alrededor.
            var isFence = letter.Text is "(" or ")" or "[" or "]" or "{" or "}" or "|" or "‖";
            var tall = letter.Ink is not null || (isFence && size > em * 1.5);
            size = tall ? em : isFence ? Math.Min(size, em) : size;
            if (last is not null && tall && last.IsTall && Math.Min(Math.Abs(last.Left - box.Left), Math.Abs(last.Right - box.Right)) < size * 0.1 && box.Top < last.Bottom + (size * 0.15) && box.Bottom > last.Top - (size * 0.15))
            {
                // Los trozos con los que TeX arma un paréntesis grande.
                Join(last, i, box);
                (last.Top, last.Bottom) = (last.Box.Top, last.Box.Bottom);
            }
            else if (last is not null && !apart && !tall && !last.IsTall && !last.Letters.Exists(l => _letters[l].IsTurned) && Math.Abs(last.Baseline - baseline) < size * 0.05 && Math.Abs(last.Size - size) < size * 0.05
                && box.Left - last.Right < size * 0.25 && box.Right > last.Left - (size * 0.3) && (box.Left > last.Right - (size * 1.2) || IsRightToLeft(letter.Text)))
            {
                Join(last, i, box);
            }
            else
            {
                words.Add(last = NewWord(i, box, baseline, size, tall, tall && IsLimited(letter.Text)));
            }

            apart = false;
        }

        foreach (var word in words)
        {
            word.IsLower = char.IsLower(_letters[word.Letters[0]].Text[0]);
            word.Number = NumberOf(word);
            word.IsText = word.Letters.Count > 2 && word.Letters.TrueForAll(l => char.IsLetter(_letters[l].Text[0]) || char.IsPunctuation(_letters[l].Text[0]) || IsAccent(_letters[l]))
                && !Functions.Contains(string.Concat(word.Letters.Select(l => _letters[l].Text)));
        }

        return (words, turned);

        int NumberOf(Word word)
        {
            if (word.Letters.Count is < 2 or > 5)
            {
                return 0;
            }

            var text = string.Concat(word.Letters.Select(l => _letters[l].Text));
            var digits = text is ['[', .., ']'] ? text[1..^1] : text[^1] == '.' ? text[..^1] : string.Empty;
            return digits.Length is > 0 and < 5 && digits.All(char.IsAsciiDigit) ? int.Parse(digits, CultureInfo.InvariantCulture) : 0;
        }

        PdfLetter? HolderOf(int accent)
        {
            var box = _letters[accent].Box;
            foreach (var step in (ReadOnlySpan<int>)[1, -1])
            {
                var at = accent + step;
                while (at >= 0 && at < _letters.Length && _letters[at] is var skipped && (skipped.Box.Width <= 0 || string.IsNullOrWhiteSpace(skipped.Text)))
                {
                    at += step;
                }

                if (at >= 0 && at < _letters.Length && _letters[at] is { Size: > 0, IsTurned: false } other && Math.Min(other.Box.Right, box.Right) - Math.Max(other.Box.Left, box.Left) > Math.Min(box.Width, other.Box.Width) * 0.5
                    && Math.Abs(other.Baseline - _letters[accent].Baseline) < other.Size * 0.6)
                {
                    return other;
                }
            }

            return null;
        }

        static Word NewWord(int at, PdfBox box, double baseline, double size, bool tall, bool limited = false) => new()
        {
            Letters = [at],
            Box = box,
            Baseline = baseline,
            Size = size,
            IsTall = tall,
            IsLimited = limited,
            Top = tall ? box.Top : baseline - (size * Above),
            Bottom = tall ? box.Bottom : baseline + (size * Below),
        };

        static void Join(Word word, int at, PdfBox box)
        {
            word.Letters.Add(at);
            word.Box = word.Box.Union(box);
        }
    }

    /// <summary>Se escriben con letras, pero son de una fórmula.</summary>
    private static readonly HashSet<string> Functions = ["cos", "sin", "sen", "tan", "cot", "sec", "csc", "log", "exp", "lim", "máx", "mín", "max", "min", "det"];

    /// <summary>Los signos que llevan límites encima y debajo.</summary>
    private static bool IsLimited(string text) => text[0] is '∑' or '∏' or '∐' or '∫' or '∮' or '⋃' or '⋂' or '⨁' or '⨂' or '⋁' or '⋀' or '⨀' or '⨄' or '⨆';

    private static bool IsRightToLeft(string text) => text[0] is >= '\u0590' and < '\u0900' or >= '\uFB1D' and < '\uFE00' or >= '\uFE70' and < '\uFEFF';

    /// <summary>El tamaño de letra más usado.</summary>
    private static double Em(List<Word> words)
    {
        var sizes = words.Where(w => !w.IsTall).OrderBy(w => w.Size).ToList();
        if (sizes.Count == 0)
        {
            return Math.Max(1, words[0].Size);
        }

        var half = sizes.Sum(w => w.Letters.Count) / 2;
        return Math.Max(1, sizes.First(w => (half -= w.Letters.Count) <= 0).Size);
    }

    // ---- Columnas ----

    /// <summary>Parte la página en trozos que se leen uno tras otro: lo que cruza las columnas y, entre medias, cada columna.</summary>
    private static List<(PdfBox Cell, List<Word> Words)> Cut(List<Word> words, PdfBox cell, int depth)
    {
        if (words.Count == 0)
        {
            return [];
        }

        if (depth > 8 || words.Count < 8 || FindGutter(words) is not var (x, top, bottom))
        {
            return [(cell, words)];
        }

        List<Word> above = [], left = [], right = [], below = [];
        foreach (var word in words)
        {
            (word.Middle < top ? above : word.Middle > bottom ? below : (word.Left + word.Right) / 2 < x ? left : right).Add(word);
        }

        var (from, to) = (above.Count > 0 ? Math.Max(cell.Top, above.Max(w => w.Bottom)) : cell.Top, below.Count > 0 ? Math.Min(cell.Bottom, below.Min(w => w.Top)) : cell.Bottom);
        return
        [
            .. Cut(above, cell with { Bottom = from }, depth + 1),
            .. Cut(left, new PdfBox(cell.Left, from, x, to), depth + 1),
            .. Cut(right, new PdfBox(x, from, cell.Right, to), depth + 1),
            .. Cut(below, cell with { Top = to }, depth + 1),
        ];
    }

    /// <summary>Una franja vertical sin letras, entre dos textos: dónde está y de qué altura a qué altura.</summary>
    private static (double X, double Top, double Bottom)? FindGutter(List<Word> words)
    {
        var em = Em(words);
        var sorted = words.OrderBy(w => w.Top).ToList();
        var (left, right) = (words.Min(w => w.Left), words.Max(w => w.Right));
        var found = new List<(double X, double Top, double Bottom, int Count)>();
        for (var x = left + (em * 6); x < right - (em * 6); x += em * 0.25)
        {
            // Lo que cruza la franja la corta; entre un corte y el siguiente, cuántas palabras hay a cada lado.
            var (from, onLeft, onRight) = (double.NegativeInfinity, 0, 0);
            var pending = new List<Word>();
            foreach (var word in sorted)
            {
                if (word.Left < x + (em * 0.4) && word.Right > x - (em * 0.4))
                {
                    Close(word.Top);
                    from = Math.Max(from, word.Bottom);
                    (onLeft, onRight) = (0, 0);
                    pending.Clear();
                }
                else if (word.Middle > from)
                {
                    pending.Add(word);
                    if (word.Left < x)
                    {
                        onLeft++;
                    }
                    else
                    {
                        onRight++;
                    }
                }
            }

            Close(double.PositiveInfinity);

            void Close(double to)
            {
                if (Math.Min(onLeft, onRight) >= 4)
                {
                    foreach (var late in pending.AsEnumerable().Reverse().TakeWhile(w => w.Bottom > to - em).Where(w => w.Middle > to))
                    {
                        (onLeft, onRight) = late.Left < x ? (onLeft - 1, onRight) : (onLeft, onRight - 1);
                    }

                    found.Add((x, from, to, onLeft + onRight));
                }
            }
        }

        var tries = 0;
        foreach (var best in found.OrderByDescending(f => f.Count))
        {
            // En medio de su franja.
            var same = found.Where(f => f.Top == best.Top && f.Bottom == best.Bottom && f.Count == best.Count).ToList();
            var x = (same[0].X + same[^1].X) / 2;
            x = same.MinBy(f => Math.Abs(f.X - x)).X;
            var inside = words.Where(w => w.Middle > best.Top && w.Middle < best.Bottom).ToList();
            if (AreColumns(inside.Where(w => w.Left < x).ToList(), inside.Where(w => w.Left >= x).ToList(), em))
            {
                return (x, best.Top, best.Bottom);
            }

            if (++tries == 24)
            {
                break;
            }
        }

        return null;
    }

    /// <summary>Dos columnas de texto, y no las celdas de una tabla ni los números de unos renglones.</summary>
    private static bool AreColumns(List<Word> left, List<Word> right, double em)
    {
        var (ours, theirs) = (Lines(left), Lines(right));
        if (Lines(left.FindAll(w => w.IsText)).Count < 3 || Lines(right.FindAll(w => w.IsText)).Count < 3 || (Math.Min(ours.Count, theirs.Count) < 4 && right.Min(w => w.Left) - left.Max(w => w.Right) < em * 2))
        {
            return false;
        }

        var ((ownWidth, ownFull), (width, full)) = (Fill(ours), Fill(theirs));
        if (Math.Min(ownWidth, width) < em * 8)
        {
            return false;
        }

        var aligned = ours.Count(a => theirs.Exists(b => Math.Abs(a.Baseline - b.Baseline) < em * 0.15)) / (double)Math.Min(ours.Count, theirs.Count);
        if (aligned < 0.5)
        {
            // Una al lado de la otra, y no un encabezado a la derecha y una fórmula más abajo.
            return Math.Min(ours[^1].Baseline, theirs[^1].Baseline) - Math.Max(ours[0].Baseline, theirs[0].Baseline) > Math.Min(ours[^1].Baseline - ours[0].Baseline, theirs[^1].Baseline - theirs[0].Baseline) * 0.6;
        }

        // Una bibliografía sigue contando en la otra columna, aunque sus renglones sean cortos y casi todos empiecen con mayúscula.
        if (Counts(left, right, em))
        {
            return true;
        }

        // Los rótulos sueltos de una figura, dentro de una columna, no dicen nada de ella: cuentan sus renglones de texto seguido.
        var (prose, other) = (Lines(Prose(left)), Lines(Prose(right)));
        if (Math.Min(prose.Count, other.Count) >= 8 && Fill(prose).Full >= 0.5 && Fill(other).Full >= 0.5 && Goes(prose, 0.5) && Goes(other, 0.5))
        {
            return true;
        }

        // A la misma altura también van las filas de una tabla, pero sus celdas no siguen la frase de la de arriba.
        return ownFull >= 0.5 && full >= 0.5 && Goes(ours, 0.3) && Goes(theirs, 0.3);

        static bool Goes(List<(double Baseline, double Left, double Right, bool IsLower)> lines, double share) => lines.Skip(1).Count(l => l.IsLower) >= (lines.Count - 1) * share;

        static List<Word> Prose(List<Word> words) => [.. words.Where(w => w.IsText).GroupBy(w => Math.Round(w.Baseline)).Where(g => g.Count() >= 3).SelectMany(g => g)];

        static bool Counts(List<Word> left, List<Word> right, double em)
        {
            var (ours, theirs) = (Numbers(left, em), Numbers(right, em));
            return ours.Count > 0 && theirs.Count > 0 && ours.Count + theirs.Count > 2 && ours.Concat(theirs).Select((n, i) => n - i).Distinct().Count() == 1;
        }

        // Los del margen de la columna, de arriba abajo.
        static List<int> Numbers(List<Word> words, double em)
        {
            var margin = words.Min(w => w.Left) + (em * 2);
            return [.. words.Where(w => w.Number > 0 && w.Left < margin).OrderBy(w => w.Baseline).Select(w => w.Number)];
        }

        static List<(double Baseline, double Left, double Right, bool IsLower)> Lines(List<Word> words)
        {
            var lines = new List<(double Baseline, double Left, double Right, bool IsLower)>();
            foreach (var word in words.Where(w => !w.IsTall).OrderBy(w => w.Baseline))
            {
                if (lines.Count > 0 && word.Baseline - lines[^1].Baseline < word.Size * 0.5)
                {
                    lines[^1] = (lines[^1].Baseline, Math.Min(lines[^1].Left, word.Left), Math.Max(lines[^1].Right, word.Right), word.Left < lines[^1].Left ? word.IsLower : lines[^1].IsLower);
                }
                else
                {
                    lines.Add((word.Baseline, word.Left, word.Right, word.IsLower));
                }
            }

            return lines;
        }

        static (double Width, double Full) Fill(List<(double Baseline, double Left, double Right, bool IsLower)> lines)
        {
            var width = lines.Max(l => l.Right) - lines.Min(l => l.Left);
            return (width, lines.Count(l => l.Right - l.Left > width * 0.75) / (double)lines.Count);
        }
    }

    // ---- Renglones ----

    private void Add(PdfBox cell, List<Word> words)
    {
        var em = Em(words);
        var first = _lines.Count;
        foreach (var band in Bands(Rows(words, _letters), words, em).OrderBy(b => b.Middle))
        {
            _lines.Add(band.Rows.TrueForAll(r => Math.Abs(r.Baseline - band.Rows[0].Baseline) < Math.Min(r.Size, band.Rows[0].Size) * 0.5) ? Plain(band.Rows, band.Tall, em) : Stacked(band.Rows, band.Tall, em));
        }

        FindCells(first);
        FindParagraphs(first);
        _columns.Add(new Column(cell, first, _lines.Count, IsTurned: false));
    }

    /// <summary>Junta las palabras por su línea base y da a cada índice y a cada límite su letra.</summary>
    private static List<Row> Rows(List<Word> words, ImmutableArray<PdfLetter> letters)
    {
        var mains = new List<Word>();
        var largest = words.Max(w => w.Size);
        var hosts = words.OrderBy(w => w.Left).ToList();
        var hostOf = new Dictionary<Word, Word>();
        foreach (var word in hosts)
        {
            if (!word.IsTall && word.Size < largest * 0.85 && HostOf(word) is { } host)
            {
                hostOf[word] = host;
                host.Scripts.Add(word);
            }
            else
            {
                mains.Add(word);
            }
        }

        LowerCapitals(mains);
        var rows = new List<Row>();
        foreach (var word in mains.Where(w => !w.IsTall).OrderBy(w => w.Baseline))
        {
            var row = rows.FindLast(r => Math.Abs(r.Baseline - word.Baseline) < Math.Min(r.Size, word.Size) * 0.15);
            if (row is null)
            {
                rows.Add(row = new Row(word.Baseline, Em([.. mains.Where(w => !w.IsTall && Math.Abs(w.Baseline - word.Baseline) < Math.Min(w.Size, word.Size) * 0.15)])));
            }

            row.Words.Add(word);
        }

        // La raíz va en el renglón de lo que tiene dentro.
        foreach (var root in mains.Where(w => w.IsTall && letters[w.Letters[0]].Text == "√"))
        {
            rows.Where(r => r.Baseline > root.Top && r.Baseline < root.Bottom + (root.Size * 0.1)).FirstOrDefault(r => r.Words.Exists(w => w.Left > root.Right - (root.Size * 0.2) && w.Left < root.Right + (root.Size * 0.3)))?.Words.Add(root);
        }

        return rows;

        Word? HostOf(Word script)
        {
            var (best, cost) = ((Word?)null, double.MaxValue);
            foreach (var other in hosts)
            {
                if (other == script || script.Top > other.Bottom + other.Size || script.Bottom < other.Top - other.Size)
                {
                    continue;
                }

                // La que sigue a otro índice de la misma letra: «n−1».
                if (hostOf.TryGetValue(other, out var shared) && Math.Abs(other.Baseline - script.Baseline) < script.Size * 0.1)
                {
                    if (script.Left - other.Right is var next && next > -0.3 * script.Size && next < script.Size * 0.45 && next < cost && shared.Size > script.Size * 1.2)
                    {
                        (best, cost) = (shared, next);
                    }

                    continue;
                }

                if (other.Size < script.Size * 1.3)
                {
                    continue;
                }

                var (after, before) = (script.Left - other.Right, other.Left - script.Right);
                // Un índice sube o baja: una letra algo menor en la misma línea no lo es.
                var beside = (other.IsTall || Math.Abs(script.Baseline - other.Baseline) > other.Size * 0.12) && script.Bottom > other.Top - (other.IsTall ? other.Size * 0.3 : 0) && script.Top < other.Bottom + (other.IsTall ? other.Size * 0.35 : 0);
                var margin = other.IsTall ? other.Size * 0.8 : 0;
                var shift = other.IsTall ? 0 : Math.Abs(script.Baseline - other.Baseline) * 0.3;
                var level = Math.Max(script.Top - other.Bottom, other.Top - script.Bottom);
                var distance = beside && after > other.Size * -0.5 && after < other.Size * 0.3 ? Math.Abs(after) + shift
                    : beside && before > other.Size * -0.2 && before < other.Size * 0.12 ? Math.Abs(before) + (other.Size * 0.2) + shift
                    : after < margin && before < margin && level < other.Size * (other.IsTall ? 0.6 : 0.15) && (other.IsTall ? other.IsLimited : !script.IsText && level > other.Size * -0.3) ? Math.Max(0, level) + (other.Size * 0.1)
                    : double.MaxValue;
                if (distance < cost)
                {
                    (best, cost) = (other, distance);
                }
            }

            return best;
        }
    }
}
