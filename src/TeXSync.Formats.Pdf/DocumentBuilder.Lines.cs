using System.Collections.Immutable;
using TeXSync.Model;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Junta los renglones de un párrafo en un texto seguido: decide qué guion es de una palabra partida, y apunta dónde acababa
/// cada renglón para que se pueda seguir viendo igual.
/// </summary>
internal sealed partial class DocumentBuilder
{
    /// <summary>Un texto y dónde acaba cada uno de los renglones de los que salió.</summary>
    private readonly record struct Written(ImmutableArray<Inline> Inlines, ImmutableArray<WrittenLine> Ends)
    {
        /// <summary>El mismo con algo delante, en su primer renglón.</summary>
        public Written After(params ImmutableArray<Inline> start) => new([.. start, .. Inlines],
            Ends is [var first, .. var rest] ? [first with { Length = first.Length + start.Sum(LineBreaks.LengthOf) }, .. rest] : Ends);
    }

    /// <summary>Las palabras del documento que están enteras en algún renglón, en minúsculas: ni la que acaba en guion ni lo que la sigue.</summary>
    private HashSet<string> Vocabulary => field ??= [.. _pages.SelectMany(p => PageContent.Stretches(p.Rows))
        .SelectMany(rows => rows.SelectMany((r, i) => r.Words.Skip(i > 0 && EndsInHyphen(rows[i - 1]) ? 1 : 0).SkipLast(EndsInHyphen(r) ? 1 : 0)))
        .Select(w => Bare(w.Text))];

    private static bool EndsInHyphen(Row row) => row.Words is [.., { Text: [.., '-'] }];

    /// <summary>
    /// Si el documento parte palabras al final de los renglones, como los de LaTeX. En uno que no lo hace, como casi todos los de
    /// Word, el guion del final es de la palabra: el de «T-cell» o «high-quality». Se sabe porque lo que sigue es una palabra entera.
    /// </summary>
    private bool DividesWords => _dividesWords ??= AfterHyphens().Select(w => Vocabulary.Contains(Bare(w)) ? 0 : 1).DefaultIfEmpty(1).Average() >= 0.5;

    private bool? _dividesWords;

    /// <summary>Lo que empieza cada renglón que sigue a uno acabado en guion.</summary>
    private IEnumerable<string> AfterHyphens() => _pages.SelectMany(p => p.Rows.Zip(p.Rows.Skip(1)))
        .Where(r => r.First.Words is [.., { Text: [.., var letter, '-'] }] && char.IsLetter(letter) && r.Second.Words is [{ Text: [var next, ..] }, ..] && char.IsLower(next))
        .Select(r => r.Second.Words[0].Text);

    /// <summary>
    /// Si a un párrafo hay que decirle que no parta palabras: el original no partió ninguna y Word sí lo haría. TeX prefiere abrir o
    /// encoger los espacios, y Word parte siempre que caben dos letras y el guion, sin mirar la zona de división en un texto justificado.
    /// </summary>
    private bool KeepsWords(TextPiece text)
    {
        if (_kind != DocumentKind.Article || !IsBody(text) || text.Rows.SkipLast(1).Any(EndsInHyphen))
        {
            return false;
        }

        return text.Rows.Zip(text.Rows.Skip(1)).Any(r =>
        {
            var (row, words) = (r.First, Gathered(r.First, plain: false));
            double RoomAfter(int count) => text.Edge - row.Left - words.Take(count).Sum(w => w.Right - w.Left) - (count * _space * row.Size);
            var isTight = words.Count > 1 && RoomAfter(words.Count) < -_space * row.Size;
            return Bare((isTight ? words[^1] : r.Second.Words[0]).Text) is { Length: > 3 } word && word.All(char.IsLetter) && RoomAfter(words.Count - (isTight ? 1 : 0)) > row.Size;
        });
    }

    /// <summary>Un párrafo de varios renglones con la letra del texto.</summary>
    private bool IsBody(TextPiece text) => text.Rows.Count > 1 && text.Rows.TrueForAll(r => r.Block is null && Math.Abs(r.Size - _size) < 0.5);

    /// <summary>Lo que mide un espacio sin estirar, respecto al tamaño de la letra: el de los últimos renglones de los párrafos.</summary>
    private double _space = 0.25;

    private void MeasureSpace(IEnumerable<TextPiece> texts)
    {
        _isKerned = HasKerning(texts.Where(IsBody).SelectMany(t => t.Rows));
        var spaces = texts.Where(IsBody).SelectMany(t => t.Rows[^1].Words.Zip(t.Rows[^1].Words.Skip(1), (a, b) => b.Left - a.Right)).Order().ToList();
        _space = spaces.Count > 0 ? Math.Clamp(spaces[spaces.Count / 2] / _size, 0.15, 0.5) : _space;

        // Los renglones justificados que llenan su ancho, y lo que miden sus espacios respecto a uno sin estirar.
        var filled = texts.Where(t => IsBody(t) && t.Marker is null).SelectMany(t => t.Rows.SkipLast(1).Where(r => r.Words.Count > 4 && t.Edge - r.Right < 1.5))
            .Select(r => (r.Right - r.Left - r.Words.Sum(w => w.Right - w.Left)) / ((r.Words.Count - 1) * _space * r.Size)).ToList();
        _onlyStretches = _isJustified && filled.Count >= 10 && filled.Count(s => s < 0.95) <= filled.Count * 0.02;
    }

    /// <summary>
    /// Si el original acerca unas letras a otras, como «Ta» o «Ко»: bastantes empiezan antes de que acabe la anterior. No cuentan las
    /// que siempre se salen de su sitio, como la «f».
    /// </summary>
    internal static bool HasKerning(IEnumerable<Row> rows)
    {
        var pairs = rows.SelectMany(r => r.Words).SelectMany(w => w.Letters.Select(l => l.Glyph).Zip(w.Letters.Skip(1).Select(l => l.Glyph)))
            .Where(p => char.IsLetter(p.First.Text[0]) && char.IsLetter(p.Second.Text[0]) && p.First.Font == p.Second.Font)
            .GroupBy(p => (p.First.Font, p.First.Text), p => Math.Round((p.Second.Left - p.First.Right) / p.First.Size, 2)).ToList();
        var closer = pairs.Where(g => Math.Abs(Most(g, 0)) < 0.005).Sum(g => g.Count(gap => gap < -0.005));
        var total = pairs.Sum(g => g.Count());
        return total >= 200 && closer > total * 0.05;
    }

    private bool _isKerned;

    /// <summary>
    /// El original nunca encoge los espacios de un renglón justificado, como Word 2010, LibreOffice o un navegador; TeX y Word 2013 sí.
    /// </summary>
    private bool _onlyStretches;

    /// <summary>
    /// Lo que Word encoge los espacios de un renglón justificado, respecto a lo que miden: seguro que lo hace hasta el primero y que no
    /// pasa del segundo.
    /// </summary>
    private static readonly (double Sure, double Most) Tight = (0.2, 0.24);

    /// <summary>
    /// Lo que hay que ensanchar un párrafo de varios renglones para que Word los corte donde el original. De los anchos que dejan
    /// bien más renglones seguidos desde el primero, el más cercano a <paramref name="usual"/>. Negativo si hay que estrecharlo.
    /// </summary>
    private double Widening(TextPiece text, bool isJustified, double usual)
    {
        var width = text.Edge - text.Left;
        var gathered = text.Rows.ConvertAll(r => Gathered(r, plain: false));
        var lines = text.Rows.Zip(text.Rows.Skip(1), (row, next) => (Row: row, Next: next)).Select((pair, i) =>
        {
            var (row, words, following) = (pair.Row, gathered[i], gathered[i + 1][0]);
            // Word guarda medios puntos, y el ancho que falta o sobra en un tanto por ciento entero.
            var size = Points(row.Size, row.Words[0].Main.Font);
            var half = Math.Round(size * 2) / 2;
            var scale = half * Math.Round(size / half * 100) / 100 / (row.Size * _scale);
            var space = _space * row.Size * scale;
            var all = words.Sum(w => InWord(w)) + ((words.Count - 1) * space);
            return (Room: text.Edge - row.Left, Space: space, Spaces: words.Count - 1, All: all,
                Before: all - InWord(words[^1]) - space, After: all + space + InWord(following, isStart: true));

            // Las fórmulas van con la letra de Word, y sin el ajuste de ancho de las del texto.
            double InWord(Word word, bool isStart = false)
            {
                var (letters, own) = (word.Right - word.Left, 0.0);
                foreach (var letter in word.Letters)
                {
                    if (letter.InWord is var (whole, start))
                    {
                        (letters, own) = (letters - (letter.Glyph.Right - letter.Glyph.Left), own + ((isStart ? start : whole) * half / _scale));
                    }
                }

                return (letters * scale) + own;
            }
        }).ToList();
        return Enumerable.Range(-10, 41).Select(i => width * i / 1000)
            .OrderByDescending(w => lines.TakeWhile(l => Fits(l.Before, l.All, l.Spaces, l.Space, l.Room + w, Tight.Sure) && !Fits(l.All, l.After, l.Spaces + 1, l.Space, l.Room + w, Tight.Most)).Count())
            .ThenBy(w => Math.Abs(w - usual)).First();

        // Si Word pone una palabra más: cabe, o el texto va justificado y ensanchar los espacios sin ella costaría más del doble que
        // encogerlos con ella.
        bool Fits(double without, double with, int spaces, double space, double room, double tightest) => with <= room
            || (isJustified && !_onlyStretches && spaces > 1 && (with - room) / (spaces * space) is var shrink && shrink <= tightest && (room - without) / ((spaces - 1) * space) > 2 * shrink);
    }

    /// <summary>Lo que un renglón mide de más en Word por la letra de sus fórmulas; negativo si mide menos.</summary>
    private double Grown(Row row) => Gathered(row, plain: false).SelectMany(w => w.Letters)
        .Sum(l => l.InWord is var (whole, _) ? (whole * row.Size) - (l.Glyph.Right - l.Glyph.Left) : 0);

    private static string Bare(string word) => word.Trim('.', ',', ';', ':', '(', ')', '«', '»', '"', '“', '”', '¿', '?', '¡', '!', '[', ']').ToLowerInvariant();

    /// <summary>Añade un renglón a los anteriores.</summary>
    private Written Append(Written first, ImmutableArray<Inline> line)
    {
        var length = line.Sum(LineBreaks.LengthOf);
        if (first.Inlines.IsDefaultOrEmpty || line.IsEmpty)
        {
            return new(first.Inlines.IsDefault ? line : first.Inlines.AddRange(line), length == 0 ? first.Ends.IsDefault ? [] : first.Ends : [new WrittenLine(length)]);
        }

        var (text, isDivided) = Join(first.Inlines, line);
        var grown = text.Sum(LineBreaks.LengthOf) - length - first.Inlines.Sum(LineBreaks.LengthOf);
        var last = first.Ends[^1];
        return new(text, [.. first.Ends.RemoveAt(first.Ends.Length - 1), last with { Length = last.Length + grown, IsDivided = isDivided }, new WrittenLine(length)]);
    }

    /// <summary>Une un texto con lo que sigue en otra página: los renglones de los dos, uno tras otro.</summary>
    private Written Append(Written first, Written second)
    {
        var (text, isDivided) = Join(first.Inlines, second.Inlines);
        var grown = text.Sum(LineBreaks.LengthOf) - second.Inlines.Sum(LineBreaks.LengthOf) - first.Inlines.Sum(LineBreaks.LengthOf);
        if (first.Ends.IsDefaultOrEmpty || second.Ends.IsDefaultOrEmpty)
        {
            return new(text, []);
        }

        var last = first.Ends[^1];
        return new(text, [.. first.Ends.RemoveAt(first.Ends.Length - 1), last with { Length = last.Length + grown, IsDivided = isDivided }, .. second.Ends]);
    }

    /// <summary>Junta dos renglones: con un espacio o, si el primero acaba en una palabra partida, sin él y sin el guion.</summary>
    private (ImmutableArray<Inline> Text, bool IsDivided) Join(ImmutableArray<Inline> first, ImmutableArray<Inline> second)
    {
        if (first is [.., Equation or TextRun] && second is [Equation or TextRun, ..] && (first[^1] is Equation || second[0] is Equation))
        {
            // Una fórmula no se parte en dos renglones: lo que hay entre ella y lo que sigue es un espacio.
            return (first[^1] is TextRun before
                ? [.. first.RemoveAt(first.Length - 1), before with { Text = before.Text + " " }, .. second]
                : [.. first, .. second[0] is TextRun after ? second.SetItem(0, after with { Text = " " + after.Text }) : [new TextRun(" "), .. second]], false);
        }

        if (first is not [.., TextRun last] || second is not [TextRun next, ..])
        {
            return (first.AddRange(second), false);
        }

        var (glue, isDivided) = Seam(first, second, last, next);
        last = last with { Text = (isDivided ? last.Text[..^1] : last.Text) + glue };
        return (last.Format == next.Format && last.Wrapper?.Target == next.Wrapper?.Target
            ? [.. first.RemoveAt(first.Length - 1), last with { Text = last.Text + next.Text }, .. second.RemoveAt(0)]
            : [.. first.RemoveAt(first.Length - 1), last, .. second], isDivided);
    }

    /// <summary>Lo que va entre dos renglones, y si el guion con el que acaba el primero solo parte una palabra.</summary>
    private (string Glue, bool IsDivided) Seam(ImmutableArray<Inline> first, ImmutableArray<Inline> second, TextRun last, TextRun next)
    {
        var before = string.Concat(first.OfType<TextRun>().TakeLast(4).Select(r => r.Text)).Split(' ', '\t')[^1];
        var after = string.Concat(second.OfType<TextRun>().Take(4).Select(r => r.Text)).Split(' ', '\t')[0];
        if (before.Length < 2 || after.Length == 0)
        {
            return (" ", false);
        }

        // Una dirección se corta en cualquier sitio, sin guion.
        if (last.Wrapper?.Target is { } target && next.Wrapper?.Target == target && target.Contains(before + after, StringComparison.OrdinalIgnoreCase))
        {
            return (string.Empty, false);
        }

        if (before[^1] == '\u00AD')
        {
            return (string.Empty, true);
        }

        // Detrás de una barra se corta sin espacio: «km/» y «h».
        if (before[^1] == '/')
        {
            return (char.IsLetterOrDigit(before[^2]) && char.IsLetterOrDigit(after[0]) ? string.Empty : " ", false);
        }

        if (before[^1] != '-' || !char.IsLetterOrDigit(before[^2]) || !char.IsLetterOrDigit(after[0]) || Bare(after) is "y" or "e" or "o" or "u" or "and" or "or")
        {
            return (" ", false); // «pre- y posproceso» lleva los dos.
        }

        // Un guion propio, como el de «T-01» o «físico-químico», se queda. Se sabe por cómo está escrito en otro renglón.
        var (joined, compound) = (Bare(before[..^1] + after), Bare(before + after));
        var isDivided = char.IsLetter(before[^2]) && char.IsLower(after[0])
            && (Vocabulary.Contains(joined) || (!Vocabulary.Contains(compound) && (DividesWords || !Vocabulary.Contains(Bare(after)))));
        return (string.Empty, isDivided);
    }

    /// <summary>
    /// Los renglones de un texto que va a todo el ancho de la página; <c>null</c> si va en una columna más estrecha, que aquí se
    /// ensancha. Se dan sin medir: <see cref="Seal"/> les quita las sangrías.
    /// </summary>
    private LineBreaks? BreaksOf(Written text, TextPiece piece)
    {
        if (_kind != DocumentKind.Article || text.Ends.IsDefaultOrEmpty || Math.Abs(piece.Edge - piece.Left - _textWidth) > 3)
        {
            return null;
        }

        return new LineBreaks(_textWidth, WithRoom(text.Ends));
    }

    /// <summary>Si es lo último de su página, el sitio que quedaba debajo de su último renglón.</summary>
    private ImmutableArray<WrittenLine> WithRoom(ImmutableArray<WrittenLine> ends) =>
        _room is { } room && !ends.IsDefaultOrEmpty ? ends.SetItem(ends.Length - 1, ends[^1] with { Room = Math.Round(room, 1) }) : ends;
}
