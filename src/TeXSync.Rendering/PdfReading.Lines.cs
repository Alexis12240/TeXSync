using System.Collections.Immutable;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>De palabras a renglones, fórmulas, celdas y párrafos.</summary>
internal sealed partial class PdfReading
{
    /// <summary>Lo que se lee de una vez, de izquierda a derecha: un renglón de texto o una fórmula entera con sus pisos.</summary>
    private sealed record Band(List<Row> Rows, List<Word> Tall)
    {
        public double Middle { get; } = Rows.Count > 0 ? (Rows.Min(r => r.Top) + Rows.Max(r => r.Bottom)) / 2 : (Tall.Min(w => w.Top) + Tall.Max(w => w.Bottom)) / 2;
    }

    /// <summary>La letra grande con la que empieza un capítulo va con el primero de los renglones que ocupa.</summary>
    private static void LowerCapitals(List<Word> words)
    {
        foreach (var capital in words.Where(w => !w.IsTall && w.Letters.Count <= 2).ToList())
        {
            var beside = words.Where(w => !w.IsTall && capital.Size > w.Size * 1.8 && w.Left > capital.Right - w.Size && w.Left < capital.Right + (w.Size * 1.5) && w.Middle > capital.Top && w.Middle < capital.Bottom).ToList();
            if (beside.Select(w => Math.Round(w.Baseline)).Distinct().Count() > 1)
            {
                capital.Baseline = beside.Min(w => w.Baseline);
            }
        }
    }

    private static bool IsProse(Row row) => row.Words.Count(w => w.IsText) >= 3;

    /// <summary>Junta los renglones que forman una misma fórmula: los que se pisan o los que abarca un paréntesis grande.</summary>
    private List<Band> Bands(List<Row> rows, List<Word> words, double em)
    {
        // Cada renglón, y cada signo grande, en su propio grupo hasta que toca a otro.
        var tall = words.Where(w => w.IsTall && !rows.Exists(r => r.Words.Contains(w))).ToList();
        var count = rows.Count + tall.Count;
        var groups = Enumerable.Range(0, count).ToArray();
        int Group(int i) => groups[i] == i ? i : groups[i] = Group(groups[i]);
        var prose = rows.ConvertAll(IsProse);
        var reach = rows.ConvertAll(r => (Left: r.Words.Min(w => w.FullLeft), Right: r.Words.Max(w => w.FullRight),
            Top: Math.Min(r.Top, r.Words.Min(w => w.Scripts.Count == 0 ? r.Top : w.Scripts.Min(s => s.Top))), Bottom: Math.Max(r.Bottom, r.Words.Max(w => w.Scripts.Count == 0 ? r.Bottom : w.Scripts.Max(s => s.Bottom)))));
        (double Top, double Bottom) Span(int i) => i < rows.Count ? (rows[i].Top, rows[i].Bottom) : (tall[i - rows.Count].Top, tall[i - rows.Count].Bottom);
        var joins = new List<(double Shared, int A, int B)>();
        for (var i = 0; i < count; i++)
        {
            for (var j = i + 1; j < count; j++)
            {
                var (a, b) = (Span(i), Span(j));
                var shared = (Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top)) / Math.Min(a.Bottom - a.Top, b.Bottom - b.Top);

                // El piso de abajo de una fracción con sumatorios queda algo más lejos.
                if (shared > 0.2 || (j < rows.Count && !prose[i] && !prose[j] && reach[i].Left < reach[j].Right && reach[j].Left < reach[i].Right && Math.Max(reach[i].Top, reach[j].Top) - Math.Min(reach[i].Bottom, reach[j].Bottom) < em * 0.1))
                {
                    joins.Add((shared, i, j));
                }
            }
        }

        // Dos renglones de texto no son uno: lo que pisa a los dos, como un signo suelto, va con el que más pisa. Pero al lado de una celda
        // de varios renglones puede haber otra de uno, a media altura.
        prose.AddRange(tall.Select(_ => false));
        foreach (var (shared, i, j) in joins.OrderByDescending(j => j.Shared))
        {
            var (a, b) = (Group(i), Group(j));
            if (a != b && (shared > 0.6 || !(prose[a] && prose[b]) || (j < rows.Count && (reach[i].Right < reach[j].Left || reach[j].Right < reach[i].Left))))
            {
                (groups[b], prose[a]) = (a, prose[a] || prose[b]);
            }
        }

        return [.. Enumerable.Range(0, count).GroupBy(Group).Select(g => new Band([.. g.Where(i => i < rows.Count).Select(i => rows[i])], [.. g.Where(i => i >= rows.Count).Select(i => tall[i - rows.Count])]))];
    }

    // ---- El orden dentro de un renglón ----

    /// <summary>Pone una palabra a continuación, con sus índices: delante, como la llamada de una nota al pie, o detrás.</summary>
    private void Take(Word word, Gap gap)
    {
        foreach (var script in Sorted(word.Scripts.Where(s => s.Right < word.Left + (word.Size * 0.2)), 0))
        {
            Take(script, gap);
            gap = Gap.None;
        }

        foreach (var letter in word.Letters)
        {
            _order.Add(letter);
            _gaps.Add(gap);
            gap = Gap.None;
        }

        foreach (var script in Sorted(word.Scripts.Where(s => s.Right >= word.Left + (word.Size * 0.2)), 0))
        {
            Take(script, Gap.None);
        }
    }

    /// <summary>De izquierda a derecha y, si una está encima de otra, primero la de arriba.</summary>
    private static IEnumerable<Word> Sorted(IEnumerable<Word> words, double shared) =>
        Stacks(words, w => w.Left, w => w.Right, shared).SelectMany(s => s.Count == 1 ? s : Levels(s, w => w).SelectMany(l => l.OrderBy(w => w.Left)));

    /// <summary>Los pisos de unas cosas que están una encima de otra, de arriba abajo. Las que apenas suben o bajan van en el mismo.</summary>
    private static List<List<T>> Levels<T>(IEnumerable<T> things, Func<T, Word> main)
    {
        var levels = new List<(double Top, double Bottom, List<T> Things)>();
        foreach (var thing in things.OrderBy(t => main(t).Middle))
        {
            var (top, bottom) = (main(thing).Top, main(thing).Bottom);
            if (levels.Count > 0 && levels[^1] is var last && Math.Min(bottom, last.Bottom) - Math.Max(top, last.Top) > Math.Min(bottom - top, last.Bottom - last.Top) * 0.5)
            {
                last.Things.Add(thing);
            }
            else
            {
                levels.Add((top, bottom, [thing]));
            }
        }

        return levels.ConvertAll(l => l.Things);
    }

    /// <summary>Grupos de cosas que están una encima de otra, de izquierda a derecha.</summary>
    private static List<List<T>> Stacks<T>(IEnumerable<T> things, Func<T, double> left, Func<T, double> right, double shared)
    {
        var stacks = new List<List<T>>();
        var end = double.NegativeInfinity;
        foreach (var thing in things.OrderBy(left))
        {
            if (stacks.Count > 0 && left(thing) < end - shared)
            {
                stacks[^1].Add(thing);
                end = Math.Max(end, right(thing));
            }
            else
            {
                stacks.Add([thing]);
                end = right(thing);
            }
        }

        return stacks;
    }

    /// <summary>¿Hay un espacio entre dos palabras seguidas? Lo dice el archivo o, si no van seguidas en él, el hueco.</summary>
    private Gap Between(Word before, Word after)
    {
        var (from, to) = (before.Letters[^1], after.Letters[0]);
        var apart = after.FullLeft - before.FullRight;
        if (to > from && to - from < 5)
        {
            for (var i = from + 1; i < to; i++)
            {
                if (_letters[i].Text is not "\n" && string.IsNullOrWhiteSpace(_letters[i].Text) && _letters[i].Text.Length > 0)
                {
                    return Gap.Space;
                }
            }
        }

        return apart > Math.Min(before.Size, after.Size) * 0.18 ? Gap.Space : Gap.None;
    }

    private List<Word> InOrder(List<Word> words)
    {
        var sorted = Sorted(words, words.First().Size * 0.3).ToList();
        if (sorted.Count(w => IsRightToLeft(_letters[w.Letters[0]].Text)) > sorted.Count / 2)
        {
            sorted.Reverse();
        }

        return sorted;
    }

    private Piece Write(List<Word> words, Gap first)
    {
        var start = _order.Count;
        for (var i = 0; i < words.Count; i++)
        {
            Take(words[i], i == 0 ? first : Between(words[i - 1], words[i]));
        }

        return new Piece(start, _order.Count, BoxOf(start, _order.Count));
    }

    private PdfBox BoxOf(int first, int end)
    {
        var box = Shown(this[first]);
        for (var i = first + 1; i < end; i++)
        {
            box = box.Union(Shown(this[i]));
        }

        return box;
    }

    /// <summary>Un renglón de texto, o una fórmula de un piso.</summary>
    private Line Plain(List<Row> rows, List<Word> tall, double em)
    {
        var words = InOrder([.. rows.SelectMany(r => r.Words), .. tall]);
        var piece = Write(words, Gap.None);
        var main = rows.Count > 0 ? rows.MaxBy(r => r.Words.Sum(w => w.Letters.Count))! : null;
        em = Math.Max(em, main?.Size ?? 0); // Con una figura de rótulos diminutos en la columna, el de alrededor no sirve de medida.
        var wide = ImmutableArray.CreateBuilder<(int, double, double)>();
        var at = piece.First;
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0 && words[i].FullLeft - words[i - 1].FullRight is var gap && gap > em * 1.2)
            {
                wide.Add((at, words[i - 1].FullRight, words[i].FullLeft));
            }

            at += words[i].Letters.Count + words[i].Scripts.Sum(s => s.Letters.Count + s.Scripts.Sum(t => t.Letters.Count));
        }

        return new Line([new Part([piece], piece.Box)], piece.Box, main?.Baseline ?? words[0].Baseline, main?.Size ?? words[0].Size, wide.Any(w => w.Item3 - w.Item2 > em * 2.5)) { Wide = wide.ToImmutable() };
    }

    /// <summary>Una fórmula con pisos: de izquierda a derecha y, donde hay algo encima de algo, de arriba abajo.</summary>
    private Line Stacked(List<Row> rows, List<Word> tall, double em)
    {
        // Trozos de cada piso sin nada en medio, tampoco de otro piso.
        var chunks = tall.ConvertAll(w => (List<Word>)[w]);
        foreach (var row in rows)
        {
            var words = row.Words.OrderBy(w => w.Left).ToList();
            for (var (from, i) = (0, 1); i <= words.Count; i++)
            {
                if (i == words.Count || words[i].FullLeft - words[i - 1].FullRight > em * 0.7 || tall.Exists(t => t.Right > words[i - 1].Right && t.Left < words[i].Left && t.Middle > row.Top && t.Middle < row.Bottom)
                    || (IsProse(row) && words[i].FullLeft - words[i - 1].FullRight > em * 0.3 && rows.Exists(r => r != row && r.Words.Exists(w => w.Left > words[i - 1].FullRight - (em * 0.1) && w.Right < words[i].FullLeft + (em * 0.1))))
                    || tall.Exists(t => t.Bottom - t.Top > em * 1.8 && t.Left > words[i - 1].Left && t.Right < words[i].Right && t.Top < row.Baseline && t.Bottom > row.Baseline))
                {
                    chunks.Add(words[from..i]);
                    from = i;
                }
            }
        }

        var stacks = Stacks(chunks, c => c.Min(w => w.FullLeft), c => c.Max(w => w.FullRight), em * 0.15);
        for (var i = stacks.Count - 1; i > 0; i--)
        {
            // Dos pilas con los mismos renglones son las columnas de una matriz: se lee por filas. Si son de texto, dos celdas de una tabla.
            if (!IsCell(stacks[i]) && !IsCell(stacks[i - 1]) && stacks[i - 1].Count(a => stacks[i].Exists(b => !a[0].IsTall && !b[0].IsTall && Math.Abs(a[0].Baseline - b[0].Baseline) < em * 0.15)) >= 2)
            {
                stacks[i - 1].AddRange(stacks[i]);
                stacks.RemoveAt(i);
            }
        }

        var parts = ImmutableArray.CreateBuilder<Part>();
        Word? last = null;
        foreach (var stack in stacks)
        {
            var pieces = ImmutableArray.CreateBuilder<Piece>();
            var levels = Levels(stack, c => c[0]).ConvertAll(l => InOrder([.. l.SelectMany(c => c)]));
            var isGrid = levels.Count(l => l.Zip(l.Skip(1), (a, b) => b.FullLeft - a.FullRight).Any(g => g > em * 0.7)) > 1;
            foreach (var words in levels)
            {
                pieces.Add(Write(words, last is null ? Gap.None : pieces.Count == 0 ? Between(last, words[0]) : isGrid ? Gap.Row : Gap.Space));
                last = words[^1];
            }

            parts.Add(new Part(pieces.ToImmutable(), pieces.Select(p => p.Box).Aggregate((a, b) => a.Union(b))));
        }

        var box = parts.Select(p => p.Box).Aggregate((a, b) => a.Union(b));
        var wide = parts.Skip(1).Select((p, i) => (p.First, parts[i].Box.Right, p.Box.Left)).Where(g => g.Left - g.Right > em * 0.8).ToImmutableArray();
        var isRow = wide.Length > 0 && stacks.Exists(s => s.Count > 1 && IsCell(s));
        foreach (var (at, _, _) in isRow ? wide : [])
        {
            _gaps[at] = Gap.Cell;
        }

        // Un renglón de texto con una fracción dentro sigue siendo del párrafo.
        var prose = rows.Find(IsProse);
        return new Line(parts.ToImmutable(), box, (prose ?? rows[^1]).Baseline, prose?.Size ?? em, IsDisplay: isRow || prose is null) { Wide = wide, HasCells = isRow };

        static bool IsCell(List<List<Word>> stack) => stack.Exists(c => c.Count(w => w.IsText) > 1);
    }

    // ---- Celdas y párrafos ----

    /// <summary>Un hueco ancho en el mismo sitio de dos renglones seguidos separa celdas.</summary>
    private void FindCells(int first)
    {
        for (var i = first; i < _lines.Count; i++)
        {
            var line = _lines[i];
            foreach (var (at, left, right) in line.Wide)
            {
                if ((i > first && Shares(_lines[i - 1])) || (i + 1 < _lines.Count && Shares(_lines[i + 1])))
                {
                    _gaps[at] = Gap.Cell;
                    line.HasCells = true;
                }

                bool Shares(Line other) => other.Wide.Any(w => Math.Min(w.Right, right) - Math.Max(w.Left, left) > line.Size * 0.6);
            }
        }
    }

    private void FindParagraphs(int first)
    {
        var steps = new List<double>();
        for (var i = first + 1; i < _lines.Count; i++)
        {
            if (!_lines[i].IsDisplay && !_lines[i - 1].IsDisplay && Math.Abs(_lines[i].Size - _lines[i - 1].Size) < _lines[i].Size * 0.08)
            {
                steps.Add((_lines[i].Baseline - _lines[i - 1].Baseline) / _lines[i].Size);
            }
        }

        // Lo normal entre dos renglones de esta columna, en tamaños de letra.
        steps.Sort();
        var usual = steps.Count > 2 ? steps[steps.Count / 2] : 1.3;
        for (var i = first + 1; i < _lines.Count; i++)
        {
            _lines[i].Starts = Starts(first, i, usual);
        }

        // Un párrafo puede seguir en la columna siguiente.
        if (_columns.Count > 0 && first < _lines.Count && _columns[^1] is { EndLine: var end } && end == first)
        {
            _lines[first].Starts = !Follows(end - 1, this, first);
        }
    }

    private bool Starts(int first, int at, double usual)
    {
        var (before, line) = (_lines[at - 1], _lines[at]);
        var em = line.Size;
        if (before.IsDisplay || line.IsDisplay || before.HasCells || line.HasCells || Math.Abs(before.Size - em) > em * 0.08 || line.Baseline - before.Baseline > em * Math.Max(usual * 1.25, 1.2))
        {
            return true;
        }

        var marker = MarkerOf(line);
        if (marker == '•')
        {
            return true;
        }

        var ended = IsShort(first, at - 1, line);
        if (ended)
        {
            // Un título centrado no llena sus renglones.
            var (ours, theirs) = ((line.Box.Left + line.Box.Right) / 2, (before.Box.Left + before.Box.Right) / 2);
            return !(Math.Abs(ours - theirs) < em * 0.3 && Math.Abs(line.Box.Left - before.Box.Left) > em * 0.5 && before.Box.Width > (Widest(first) * 0.5));
        }

        var isSentence = EndsSentence(before);
        var indent = (line.Box.Left - before.Box.Left) / em;
        if (marker != default && (isSentence || indent < -0.8))
        {
            return true;
        }

        if (indent > 0.8)
        {
            // Más adentro que el anterior: sangría de un párrafo nuevo, salvo que lo que sigue también vaya adentro, como en una lista.
            var hangs = at + 1 < _lines.Count && Math.Abs(_lines[at + 1].Box.Left - line.Box.Left) < em * 0.3;
            return hangs ? !before.Starts : isSentence || (at + 1 < _lines.Count && !before.Starts);
        }

        return indent < -0.8 && !before.Starts;
    }

    private double Widest(int first) => Enumerable.Range(first, _lines.Count - first).Max(i => _lines[i].Box.Width);

    /// <summary>Un renglón que terminó antes: la primera palabra del siguiente habría cabido.</summary>
    private bool IsShort(int first, int at, Line next)
    {
        var (line, em) = (_lines[at], _lines[at].Size);
        if (EndsHyphenated(line) || Math.Abs(line.Box.Right - next.Box.Right) < em * 0.3 || (at > first && Math.Abs(_lines[at - 1].Box.Right - line.Box.Right) < em * 0.3))
        {
            return false;
        }

        var right = Enumerable.Range(first, _lines.Count - first).Where(i => Math.Abs(i - at) < 12 && !_lines[i].IsDisplay && Math.Abs(_lines[i].Size - em) < em * 0.08).Max(i => _lines[i].Box.Right);
        var end = next.First + 1;
        while (end < next.End && _gaps[end] == Gap.None)
        {
            end++;
        }

        return right - line.Box.Right > BoxOf(next.First, end).Width + (em * 0.6);
    }

    private bool EndsHyphenated(Line line) => line.End - line.First > 1 && this[line.End - 1].Text is "-" or "\u2010" or "\u00AD" && char.IsLetter(this[line.End - 2].Text[0]);

    private bool EndsSentence(Line line)
    {
        var at = line.End - 1;
        while (at > line.First && this[at].Text is ")" or "]" or "»" or "”" or "\"" or "’")
        {
            at--;
        }

        return this[at].Text is "." or "!" or "?" or ":" or ";" or "…";
    }

    /// <summary>Con qué empieza el punto de una lista: <c>•</c> si es una viñeta, <c>1</c> si es un número o una letra; nada si no lo es.</summary>
    private char MarkerOf(Line line)
    {
        var end = line.First + 1;
        while (end < line.End && _gaps[end] == Gap.None)
        {
            end++;
        }

        if (end == line.End)
        {
            return default;
        }

        var text = string.Concat(Enumerable.Range(line.First, end - line.First).Select(i => this[i].Text));
        return text is "•" or "▪" or "■" or "◦" or "‣" or "∙" or "·" or "●" or "○" or "–" or "—" or "-" or "*" or "\uF0B7" or "\uF0A7" or "✓" or "➢" ? '•'
            : text.Length is > 1 and < 7 && text[^1] is '.' or ')' or ']' && text[..^1].Trim('(', '[', '.') is { Length: > 0 } inside && (inside.All(c => char.IsAsciiDigit(c) || c == '.') || inside.Length == 1) ? '1' : default;
    }

    /// <summary>Sigue en este renglón, el primero de otra columna o de otra página, el párrafo de aquel.</summary>
    private bool Follows(int last, PdfReading next, int at)
    {
        var (line, other) = (_lines[last], next._lines[at]);
        return !line.IsDisplay && !other.IsDisplay && !line.HasCells && !other.HasCells && Math.Abs(line.Size - other.Size) < line.Size * 0.08 && !EndsSentence(line)
            && next.MarkerOf(other) == default && (EndsHyphenated(line) ? char.IsLetter(next[other.First].Text[0]) : char.IsLower(next[other.First].Text[0]));
    }

    /// <summary>El número de la página, arriba o abajo del todo y lejos de lo demás: no corta el párrafo que pasa a la página siguiente.</summary>
    private void MarkFolio(double height)
    {
        var lines = _lines.Take(_columns.Where(c => !c.IsTurned).Select(c => c.EndLine).LastOrDefault()).ToList();
        if (lines.Count < 2)
        {
            return;
        }

        foreach (var (edge, isLast) in new[] { (lines.MaxBy(l => l.Box.Bottom)!, true), (lines.MinBy(l => l.Box.Top)!, false) })
        {
            var text = string.Concat(Enumerable.Range(edge.First, edge.End - edge.First).Select(i => this[i].Text)).Trim('-', '–', '—');
            var apart = isLast ? edge.Box.Top - lines.Where(l => l != edge).Max(l => l.Box.Bottom) : lines.Where(l => l != edge).Min(l => l.Box.Top) - edge.Box.Bottom;
            var near = isLast ? edge.Box.Top > height * 0.8 : edge.Box.Bottom < height * 0.2;
            edge.IsFolio |= near && apart > edge.Size * 0.5 && text.Length is > 0 and < 6 && (text.All(char.IsAsciiDigit) || text.All(c => c is 'i' or 'v' or 'x' or 'l'));
        }
    }
}
