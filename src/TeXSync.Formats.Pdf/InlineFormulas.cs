using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Las fórmulas que van dentro de un renglón de texto. Solo hay una donde está una letra que nada más se usa en fórmulas, y llega hasta
/// donde llegan los signos pegados a ella; si algo no se lee con seguridad, se queda como el texto que era.
/// </summary>
internal static partial class InlineFormulas
{
    /// <summary>Las letras de símbolos corrientes, que en Word y otros programas también ponen viñetas y griegas sueltas en el texto.</summary>
    [GeneratedRegex("^(Symbol|OpenSymbol|Wingdings|Webdings|Segoe)", RegexOptions.IgnoreCase)]
    private static partial Regex Common { get; }

    private static readonly FrozenSet<string> Functions = [.. FormulaReader.Functions, "sen", "senh", "arcsen", "mod", "mcd", "mcm"];

    /// <summary>Los espacios que pone el renglón al llenarse, que no son de la fórmula; entre las cifras de un número, sí.</summary>
    [GeneratedRegex(@"(?<digit>(?<=\d)\\; (?=\d))|\\; ")]
    private static partial Regex Stretched { get; }

    /// <summary>
    /// Lo que ocupa cada letra en Cambria Math, la que Word usa en todas las fórmulas, medido en los PDF que hace: sus cifras y sus
    /// paréntesis son más anchos que los de TeX. Las que faltan se dan por iguales.
    /// </summary>
    private static readonly FrozenDictionary<char, double> Cambria = new (string Letters, double Width)[]
    {
        (",.", 0.205), (":", 0.264), ("⌊⌋", 0.35), ("I", 0.379), ("J", 0.382), ("{}", 0.387), ("t", 0.391), ("[]", 0.4), ("()", 0.415), ("∘", 0.443),
        ("c", 0.46), ("r", 0.476), ("S", 0.529), ("Lx", 0.532), ("b", 0.539), ("v", 0.544), ("k", 0.552), ("0123456789", 0.554), ("h", 0.555),
        ("a", 0.557), ("p", 0.558), ("u", 0.574), ("Z", 0.592), ("T", 0.595), ("C", 0.597), ("Y", 0.603), ("F", 0.611), ("#", 0.619), ("P", 0.62),
        ("V", 0.625), ("G", 0.63), ("A", 0.633), ("R", 0.637), ("B", 0.656), ("Q", 0.676), ("D", 0.692), ("K", 0.698), ("×", 0.714), ("H", 0.728),
        ("N", 0.732), ("≈", 0.736), ("=+−", 0.747), ("<≤≥", 0.749), ("→", 0.838), ("M", 0.851), ("↦", 0.872), ("⊙", 0.995),
    }.SelectMany(g => g.Letters.Select(l => (l, g.Width))).ToFrozenDictionary(p => p.l, p => p.Width);

    /// <summary>El hueco que TeX deja detrás de una coma y Word no.</summary>
    private const double AfterComma = 0.11;

    /// <summary>El mismo renglón, con una sola letra en el sitio de cada fórmula, que la lleva dentro.</summary>
    public static IReadOnlyList<Word> Gather(Row row)
    {
        var letters = row.Words.SelectMany((w, i) => w.Letters.Select(l => (Letter: l, Word: i))).ToList();
        if (row.IsFixed || !letters.Exists(l => IsSeed(l.Letter)))
        {
            return row.Words;
        }

        var found = new List<(int From, int To, Letter Formula)>();
        for (var i = 0; i < letters.Count; i++)
        {
            if (!IsSeed(letters[i].Letter) || (found.Count > 0 && found[^1].To >= i))
            {
                continue;
            }

            var island = new Island([.. letters.Select(l => l.Letter)], row, i, found.Count > 0 ? found[^1].To + 1 : 0);
            if (island.Read() is { } formula)
            {
                found.Add((island.From, island.To, formula));
            }

            i = island.To;
        }

        if (found.Count == 0)
        {
            return row.Words;
        }

        // Una fórmula de varias palabras es de la primera, con lo que siga pegado a la última.
        var words = new List<List<Letter>>();
        var last = -1;
        for (var i = 0; i < letters.Count; i++)
        {
            var at = found.FindIndex(f => f.From <= i && i <= f.To);
            if (letters[i].Word != last)
            {
                words.Add([]);
            }

            words[^1].Add(at >= 0 ? found[at].Formula : letters[i].Letter);
            i = at >= 0 ? found[at].To : i;
            last = letters[i].Word;
        }

        return words.ConvertAll(w => new Word(w));
    }

    /// <summary>Una letra que solo se usa en fórmulas.</summary>
    private static bool IsSeed(Letter letter) => IsFree(letter) && Rune.TryGetRuneAt(letter.Glyph.Text, 0, out var rune) && Rune.IsLetter(rune)
        && (rune.Value is >= 0x1D400 and <= 0x1D7FF || (ParagraphReader.MathFont.IsMatch(letter.Glyph.Font.Name) && !Common.IsMatch(letter.Glyph.Font.Name)));

    private static bool IsFree(Letter letter) => letter is { Latex: null, Link: null, IsOverlined: false, IsUnderlined: false } && !letter.Glyph.Font.Monospaced;

    /// <summary>Lo que hay alrededor de una letra de fórmula y es de la misma.</summary>
    private sealed class Island
    {
        private readonly IReadOnlyList<Letter> _letters;
        private readonly Row _row;

        public Island(IReadOnlyList<Letter> letters, Row row, int seed, int least)
        {
            (_letters, _row, From, To) = (letters, row, seed, seed);
            while (To + 1 < letters.Count && Next(To + 1) is >= 0 and var end)
            {
                To = end;
            }

            while (From > least && Before(From - 1, least) is >= 0 and var start)
            {
                From = start;
            }

            Trim(seed);
        }

        public int From { get; private set; }

        public int To { get; private set; }

        /// <summary>La letra que la lleva dentro; <c>null</c> si no se lee con seguridad.</summary>
        public Letter? Read()
        {
            var glyphs = Enumerable.Range(From, To - From + 1).Select(i => _letters[i].Glyph).ToList();
            if (glyphs.Exists(g => g.Color != glyphs[0].Color) || Enumerable.Range(From, To - From + 1).Any(i => _letters[i].Back != _letters[From].Back) || FormulaReader.Read(glyphs, []) is not { } latex)
            {
                return null;
            }

            var main = glyphs.MaxBy(g => g.Size);
            return _letters[From] with { Latex = Stretched.Replace(latex, m => m.Groups["digit"].Success ? "\\," : string.Empty), Glyph = main with { Text = DeclaredFormulas.Mark, Left = glyphs.Min(g => g.Left), Right = glyphs.Max(g => g.Right), Baseline = _row.Baseline }, InWord = InWord(glyphs) };
        }

        private (double Whole, double Start) InWord(List<PdfGlyph> glyphs)
        {
            var sign = Enumerable.Range(1, glyphs.Count - 1).FirstOrDefault(i => IsSpaced(From + i) && Text(From + i) != ",", glyphs.Count);
            return (Width(glyphs.Count), Width(sign));

            double Width(int count) => (glyphs.Take(count).Max(g => g.Right) - glyphs[0].Left
                + glyphs.Take(count).Sum(g => g.Text.Normalize(NormalizationForm.FormKC) is [var letter] && Cambria.TryGetValue(letter, out var own) ? (own * g.Size) - (g.Right - g.Left) : 0)) / _row.Size
                - (AfterComma * glyphs.Take(count).SkipLast(1).Count(g => g.Text == ","));
        }

        private bool IsMath(int i) => ParagraphReader.MathFont.IsMatch(_letters[i].Glyph.Font.Name);

        private string Text(int i) => _letters[i].Glyph.Text;

        private bool IsLetter(int i) => Rune.TryGetRuneAt(Text(i), 0, out var rune) && Rune.IsLetter(rune);

        private bool IsSmall(int i) => _letters[i].Glyph is var glyph && glyph.Size < _row.Size * 0.85 && Math.Abs(glyph.Baseline - _row.Baseline) > _row.Size * 0.04;

        /// <summary>Un signo que lleva aire a los lados, como el de sumar o el de igual.</summary>
        private bool IsSpaced(int i) => Text(i) is "=" or "+" or "−" || (IsMath(i) && !IsLetter(i) && !IsSmall(i) && Text(i) is not ("(" or ")" or "[" or "]" or "{" or "}" or "|" or "∣" or "/" or "." or "!") && !char.IsAsciiDigit(Text(i)[0]));

        /// <summary>¿Van juntas dos letras seguidas? Entre dos fórmulas, o entre una y el texto, hay un espacio.</summary>
        private bool Join(int left, int right) => (_letters[right].Glyph.Left - _letters[left].Glyph.Right) / _row.Size is var gap && gap > -0.6 && gap < (IsSpaced(left) || IsSpaced(right) ? 0.6 : 0.2);

        /// <summary>
        /// ¿Puede ser de una fórmula? La coma y el punto de TeX son de la letra de las fórmulas cuando están en una, y del texto cuando no.
        /// </summary>
        private bool Fits(int i) => IsFree(_letters[i]) && (IsMath(i) ? Text(i) is not ("•" or "◦") || IsSmall(i) : (IsSmall(i) && !_letters[i].Glyph.Font.Bold) || (Text(i) is [>= '0' and <= '9' or '(' or ')' or '[' or ']' or '=' or '+' or '|' or '!'] && !_letters[i].Glyph.Font.Bold));

        /// <summary>Hasta dónde sigue la fórmula desde esa letra; -1 si no sigue.</summary>
        private int Next(int i)
        {
            if (!IsFree(_letters[i]) || !Join(i - 1, i))
            {
                return -1;
            }

            if (Fits(i))
            {
                return i;
            }

            var end = i;
            while (end + 1 < _letters.Count && IsLetter(end + 1) && !IsMath(end + 1) && !IsSmall(end + 1) && Math.Abs(_letters[end + 1].Glyph.Left - _letters[end].Glyph.Right) < _row.Size * 0.12)
            {
                end++;
            }

            // Una función sigue con su argumento.
            return end + 1 < _letters.Count && IsFunction(i, end) && Join(end, end + 1) && (Text(end + 1) == "(" || IsMath(end + 1) || IsSmall(end + 1)) ? end : -1;
        }

        private int Before(int i, int least)
        {
            if (!IsFree(_letters[i]) || !Join(i, i + 1))
            {
                return -1;
            }

            if (Fits(i))
            {
                return i;
            }

            var start = i;
            while (start > least && IsLetter(start - 1) && !IsMath(start - 1) && !IsSmall(start - 1) && Math.Abs(_letters[start].Glyph.Left - _letters[start - 1].Glyph.Right) < _row.Size * 0.12)
            {
                start--;
            }

            return IsFunction(start, i) ? start : -1;
        }

        private bool IsFunction(int from, int to) => Functions.Contains(string.Concat(Enumerable.Range(from, to - from + 1).Select(Text))) && !_letters[from].Glyph.Font.Bold && !_letters[from].Glyph.Font.Italic;

        /// <summary>Dónde se cierra ese paréntesis.</summary>
        private int Closes(int open)
        {
            var depth = 0;
            for (var i = open; i <= To; i++)
            {
                depth += Text(i) switch { "(" => 1, ")" => -1, _ => 0 };
                if (depth == 0)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>Quita de las puntas los paréntesis que no casan y los signos sueltos, que son del texto.</summary>
        private void Trim(int seed)
        {
            for (var before = (-1, -1); before != (From, To);)
            {
                before = (From, To);
                while (To > seed && (Text(To) is "," or "." or ";" or ":" || (Text(To) is "=" or "+" && !IsMath(To) && To + 1 < _letters.Count)))
                {
                    To--;
                }

                while (From < seed && (Text(From) is "," or "." or ";" or ":" || (Text(From) is "=" or "+" or "!" && !IsMath(From) && From > 0)))
                {
                    From++;
                }

                var open = new Stack<int>();
                for (var i = From; i <= To; i++)
                {
                    if (Text(i) is "(" or "[" or "{" or "⌊" or "⌈" or "⟨")
                    {
                        open.Push(i);
                    }
                    else if (Text(i) is ")" or "]" or "}" or "⌋" or "⌉" or "⟩" && !open.TryPop(out _))
                    {
                        (From, To) = i > seed ? (From, i - 1) : (i + 1, To);
                        open.Clear();
                        break;
                    }
                }

                // Un paréntesis del texto que encierra una fórmula entera; el de un par de coordenadas lleva su coma.
                if (Text(From) == "(" && Text(To) == ")" && From < seed && seed < To && Closes(From) == To && !Enumerable.Range(From, To - From).Any(i => Text(i) == ","))
                {
                    (From, To) = (From + 1, To - 1);
                }

                if (open.Count > 0)
                {
                    var at = open.Peek();
                    (From, To) = at > seed ? (From, at - 1) : (at + 1, To);
                }
            }
        }
    }
}
