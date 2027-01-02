using System.Text;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Lo que se hace con una página ya leída: dar con un sitio, saber qué ocupa lo seleccionado y copiarlo.</summary>
internal sealed partial class PdfReading
{
    // ---- Sitios ----

    /// <summary>El puesto más cercano a un punto: primero la columna, luego el renglón y al final la letra.</summary>
    public int PlaceAt(double x, double y)
    {
        if (_lines.Count == 0)
        {
            return 0;
        }

        // Un sello girado puede cruzar la página entera por debajo del texto: solo cuenta donde no hay otra cosa. Y el número de la página,
        // solo encima de él: quien baja arrastrando hasta el margen quiere el final del texto.
        bool Counts(Line line) => !line.IsFolio || (y > line.Box.Top - line.Size && x > line.Box.Left - line.Size && x < line.Box.Right + line.Size);
        var column = (IsOver(x, y, turned: false) ? null : _columns.Find(c => c.IsTurned && IsOver(c, x, y)))
            ?? _columns.MinBy(c => (c.IsTurned ? 2e6 : LinesOf(c).Any(Counts) ? 0 : 1e6) + Away(c.Cell, x, y))!;
        var lines = LinesOf(column).Where(Counts).ToList();
        var line = Nearest(lines.Count > 0 ? lines : [.. LinesOf(column)], l => l.Box, y);
        var part = line.Parts.MinBy(p => Math.Max(0, Math.Max(p.Box.Left - x, x - p.Box.Right)));
        var piece = Nearest(part.Pieces, p => p.Box, y);
        if (column.IsTurned)
        {
            return Enumerable.Range(piece.First, piece.End - piece.First).MinBy(i => Away(this[i].Box, x, y));
        }

        var (best, distance) = (piece.First, double.MaxValue);
        for (var i = piece.First; i < piece.End; i++)
        {
            var box = this[i].Box;
            var across = Math.Max(0, Math.Max(box.Left - x, x - box.Right)) + (Math.Max(0, Math.Max(box.Top - y, y - box.Bottom)) * 0.01);
            if (across < distance)
            {
                distance = across;
                best = x > (box.Left + box.Right) / 2 != IsRightToLeft(this[i].Text) ? i + 1 : i;
            }
        }

        return best;

        IEnumerable<Line> LinesOf(Column column) => _lines.Skip(column.FirstLine).Take(column.EndLine - column.FirstLine);

        static double Away(PdfBox box, double x, double y) => Math.Max(0, Math.Max(box.Left - x, x - box.Right)) + Math.Max(0, Math.Max(box.Top - y, y - box.Bottom));

        static T Nearest<T>(IReadOnlyList<T> things, Func<T, PdfBox> box, double y) => things.MinBy(t => Math.Max(0, Math.Max(box(t).Top - y, y - box(t).Bottom)))!;
    }

    /// <summary>¿Hay una letra en ese punto?</summary>
    public bool IsOver(double x, double y) => IsOver(x, y, turned: false) || IsOver(x, y, turned: true);

    private bool IsOver(double x, double y, bool turned) => _columns.Exists(c => c.IsTurned == turned && IsOver(c, x, y));

    private bool IsOver(Column column, double x, double y)
    {
        for (var i = column.FirstLine; i < column.EndLine; i++)
        {
            var line = _lines[i];
            for (var at = line.First; at < line.End && line.Box.Contains(x, y); at++)
            {
                if (this[at].Box.Contains(x, y))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>La palabra que hay en un puesto, entera aunque siga en el renglón de abajo; vacía si no es de una palabra.</summary>
    public (int First, int End) WordAt(int place)
    {
        var at = IsWord(place) ? place : place - 1;
        if (!IsWord(at))
        {
            return (place, place);
        }

        var (first, end) = (at, at + 1);
        while (Joins(first))
        {
            first--;
        }

        while (Joins(end))
        {
            end++;
        }

        return (first, end);

        bool IsWord(int i) => i >= 0 && i < Count && (this[i].Text is [var letter, ..] && (char.IsLetterOrDigit(letter) || char.IsSurrogate(letter) || letter == '_' || IsAccent(this[i])));

        // ¿Va lo de este puesto con lo de antes? El guion que parte una palabra al final de un renglón es parte de ella.
        bool Joins(int i) => i > 0 && i < Count && _gaps[i] == Gap.None && (IsLineStart(i) ? IsBroken(i) : IsWord(i - 1) && (IsWord(i) || IsBroken(i + 1)));

        bool IsBroken(int i) => i > 1 && i < Count && IsLineStart(i) && this[i - 1].Text is "-" or "\u2010" or "\u00AD" && IsWord(i - 2) && char.IsLower(this[i].Text[0]);
    }

    private int LineOf(int place)
    {
        var (low, high) = (0, _lines.Count - 1);
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            (low, high) = _lines[middle].First <= place ? (middle, high) : (low, middle - 1);
        }

        return low;
    }

    private bool IsLineStart(int place) => place < Count && _lines[LineOf(place)].First == place;

    // ---- Lo que ocupa ----

    /// <summary>
    /// Lo que ocupan unos puestos seguidos: un rectángulo por renglón y ninguno encima de otro. Una fórmula entera es uno solo.
    /// </summary>
    /// <param name="filled">También el hueco entre un renglón y el siguiente, para que sea una sola figura.</param>
    public List<PdfBox> Boxes(int first, int end, bool filled = false)
    {
        var boxes = new List<PdfBox>();
        if (first >= end)
        {
            return boxes;
        }

        var (from, to) = (LineOf(first), LineOf(end - 1));
        for (var i = from; i <= to; i++)
        {
            var line = _lines[i];
            var (top, bottom) = (line.Box.Top, line.Box.Bottom);
            if (i > from && Reaches(i - 1) is { } above)
            {
                top = above;
            }

            if (i < to && Reaches(i) is { } below)
            {
                bottom = below;
            }

            var (start, stop) = (Math.Max(first, line.First), Math.Min(end, line.End));
            if (start == line.First && stop == line.End)
            {
                boxes.Add(line.Box with { Top = top, Bottom = bottom });
                continue;
            }

            foreach (var part in line.Parts.Where(p => p.First < stop && p.End > start))
            {
                if (part.First >= start && part.End <= stop && line.Parts.Length > 1)
                {
                    var whole = part.Box with { Top = top, Bottom = bottom };
                    if (boxes.Count > 0 && boxes[^1].Top == top && boxes[^1].Bottom == bottom && boxes[^1].Right <= whole.Left + 0.01)
                    {
                        boxes[^1] = boxes[^1] with { Right = whole.Right };
                    }
                    else
                    {
                        boxes.Add(whole);
                    }

                    continue;
                }

                for (var p = 0; p < part.Pieces.Length; p++)
                {
                    var piece = part.Pieces[p];
                    if (piece.First >= stop || piece.End <= start)
                    {
                        continue;
                    }

                    var own = BoxOf(Math.Max(start, piece.First), Math.Min(stop, piece.End));
                    if (line.Parts.Length == 1 && part.Pieces.Length == 1)
                    {
                        boxes.Add(own with { Top = top, Bottom = bottom });
                        continue;
                    }

                    // Dos pisos que se pisan se reparten lo que comparten.
                    var (over, under) = (Math.Max(top, piece.Box.Top), Math.Min(bottom, piece.Box.Bottom));
                    over = p > 0 && part.Pieces[p - 1].Box.Bottom > piece.Box.Top ? Math.Max(over, (part.Pieces[p - 1].Box.Bottom + piece.Box.Top) / 2) : over;
                    under = p < part.Pieces.Length - 1 && part.Pieces[p + 1].Box.Top < piece.Box.Bottom ? Math.Min(under, (part.Pieces[p + 1].Box.Top + piece.Box.Bottom) / 2) : under;
                    if (under > over)
                    {
                        boxes.Add(own with { Top = over, Bottom = under });
                    }
                }
            }
        }

        return boxes;

        // La altura en la que se juntan un renglón y el siguiente: también la de los que se pisan un poco.
        double? Reaches(int i)
        {
            var (line, next) = (_lines[i], _lines[i + 1]);
            var apart = next.Box.Top - line.Box.Bottom;
            return (apart < 0 || filled) && next.Box.Top > line.Box.Top && Math.Abs(apart) < line.Size * 2 && !_columns.Exists(c => c.FirstLine == i + 1) ? (next.Box.Top + line.Box.Bottom) / 2 : null;
        }
    }

    // ---- Copiar ----

    private static bool IsAccent(PdfLetter letter) => letter.Text is "´" or "`" or "¨" or "ˆ" or "˜" or "ˇ" or "˚" or "¸" or "¯" or "˘" or "˝";

    /// <summary>El texto de varias páginas, con sus párrafos enteros.</summary>
    /// <param name="parts">Cada página con los puestos que se copian de ella.</param>
    /// <param name="knows">Si es una palabra, en el idioma que sea; sin ella, un guion al final de un renglón siempre parte una palabra.</param>
    public static string TextOf(IReadOnlyList<(PdfReading Page, int First, int End)> parts, Func<string, bool>? knows = null)
    {
        var text = new StringBuilder();
        (PdfReading Page, int Line)? last = null;
        foreach (var (page, first, end) in parts.Where(p => p.First < p.End))
        {
            for (var i = page.LineOf(first); i < page._lines.Count && page._lines[i].First < end; i++)
            {
                var line = page._lines[i];
                if (line.IsFolio && parts.Count > 1)
                {
                    continue; // Copiando varias páginas, sus números caerían en medio del texto.
                }

                if (last is { } before)
                {
                    var follows = before.Page == page && before.Line == i - 1 ? !line.Starts : before.Page.Follows(before.Line, page, i);
                    if (!follows)
                    {
                        text.Append('\n');
                    }
                    else if (!Joined(text, page, line, end, knows, parts))
                    {
                        text.Append(' ');
                    }
                }

                page.Write(text, Math.Max(first, line.First), Math.Min(end, line.End));
                last = (page, i);
            }
        }

        return text.ToString();
    }

    private void Write(StringBuilder text, int first, int end)
    {
        for (var i = first; i < end; i++)
        {
            var letter = this[i];
            if (i > first && _gaps[i] is not Gap.None and var gap)
            {
                text.Append(gap switch { Gap.Cell => '\t', Gap.Row => '\n', _ => ' ' });
            }

            if (IsAccent(letter) && i + 1 < end && _gaps[i + 1] == Gap.None && this[i + 1].Box.Left < letter.Box.Right - (letter.Box.Width * 0.3) && Accented(this[i + 1].Text, letter.Text[0]) is { } whole)
            {
                text.Append(whole);
                i++;
            }
            else if (letter.Text[0] is >= '⎛' and <= '⎭')
            {
                // Un paréntesis grande va en trozos: se copia uno.
                if (i == first || Fence(this[i - 1].Text[0]) != Fence(letter.Text[0]))
                {
                    text.Append(Fence(letter.Text[0]));
                }
            }
            else
            {
                text.Append(letter.Text[0] is >= '\uFB00' and <= '\uFB06' ? letter.Text.Normalize(NormalizationForm.FormKC) : letter.Text);
            }
        }

        static char Fence(char piece) => piece switch
        {
            >= '⎛' and <= '⎝' => '(',
            >= '⎞' and <= '⎠' => ')',
            >= '⎡' and <= '⎣' => '[',
            >= '⎤' and <= '⎦' => ']',
            >= '⎧' and <= '⎪' => '{',
            >= '⎫' and <= '⎭' => '}',
            _ => piece,
        };
    }

    /// <summary>La letra con el acento que LaTeX dibuja aparte cuando su fuente no la tiene.</summary>
    private static string? Accented(string letter, char accent)
    {
        var mark = accent switch
        {
            '´' => '\u0301', '`' => '\u0300', '¨' => '\u0308', 'ˆ' => '\u0302', '˜' => '\u0303', 'ˇ' => '\u030C', '˚' => '\u030A', '¸' => '\u0327', '¯' => '\u0304', '˘' => '\u0306', _ => '\u030B',
        };
        var bare = letter switch { "ı" => "i", "ȷ" => "j", _ => letter };
        return char.IsLetter(bare[0]) ? (bare + mark).Normalize(NormalizationForm.FormC) : null;
    }

    /// <summary>
    /// Si lo escrito termina en una palabra partida, le quita el guion, o se lo deja si es de los suyos, como en «teórico-práctico».
    /// </summary>
    /// <returns>Falso si no hay palabra partida: van separadas.</returns>
    private static bool Joined(StringBuilder text, PdfReading page, Line line, int end, Func<string, bool>? knows, IReadOnlyList<(PdfReading Page, int First, int End)> parts)
    {
        if (text.Length < 2 || text[^1] is not ('-' or '\u2010' or '\u00AD') || !char.IsLetterOrDigit(text[^2]))
        {
            return false;
        }

        var rest = new StringBuilder();
        page.Write(rest, line.First, Math.Min(line.End, line.First + 40));
        var next = new string([.. rest.ToString().TakeWhile(char.IsLetter)]);
        if (next.Length == 0 || !char.IsLower(next[0]) || !char.IsLetter(text[^2]))
        {
            return next.Length > 0 || char.IsLetterOrDigit(rest[0]); // «COVID-19», «1990-1995», «Navier-Stokes».
        }

        var from = text.Length - 1;
        while (from > 0 && char.IsLetter(text[from - 1]))
        {
            from--;
        }

        var half = text.ToString(from, text.Length - 1 - from);
        if (text[^1] == '\u00AD' || !KeepsHyphen(half, next, knows, parts.Select(p => p.Page)))
        {
            text.Length--;
        }

        return true;
    }

    private static bool KeepsHyphen(string half, string next, Func<string, bool>? knows, IEnumerable<PdfReading> pages)
    {
        // Lo que diga el propio texto, donde no esté partida, manda.
        foreach (var page in pages)
        {
            if (page.Has(half + "-" + next))
            {
                return true;
            }

            if (page.Has(half + next))
            {
                return false;
            }
        }

        return knows is not null && half.Length > 2 && next.Length > 2 && !knows(half + next) && knows(half) && knows(next);
    }

    private HashSet<string>? _words;

    private bool Has(string word)
    {
        if (_words is null)
        {
            _words = new(StringComparer.CurrentCultureIgnoreCase);
            foreach (var line in _lines)
            {
                var text = new StringBuilder();
                Write(text, line.First, line.End);
                var words = text.ToString().Split([' ', '\t', '\n'], StringSplitOptions.RemoveEmptyEntries);
                for (var i = 0; i < words.Length; i++)
                {
                    // La primera y la última pueden ser la mitad de una.
                    if ((i > 0 || line.Starts) && (i < words.Length - 1 || !EndsHyphenated(line)))
                    {
                        _words.Add(words[i].Trim('.', ',', ';', ':', '(', ')', '«', '»', '"', '“', '”', '¿', '?', '¡', '!'));
                    }
                }
            }
        }

        return _words.Contains(word);
    }
}
