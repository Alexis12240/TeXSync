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

    /// <summary>Las palabras del documento que están enteras en algún renglón, en minúsculas.</summary>
    private HashSet<string> Vocabulary => field ??= [.. _pages.SelectMany(p => p.Rows)
        .SelectMany(r => r.Block is TablePiece table ? table.Rows.SelectMany(c => c).SelectMany(c => c) : [r])
        .SelectMany(r => r.Words.SkipLast(r.Words.Count > 0 && r.Words[^1].Text is [.., '-'] ? 1 : 0)).Select(w => Bare(w.Text))];

    /// <summary>
    /// Si el documento parte palabras al final de los renglones, como los de LaTeX. En uno que no lo hace, como casi todos los de
    /// Word, el guion del final es de la palabra: el de «T-cell» o «high-quality». Se sabe porque lo que separa son dos palabras.
    /// </summary>
    private bool DividesWords => _dividesWords ??= Seams().Select(s => !AreWords(s.Before, s.After)).DefaultIfEmpty(true).Average(d => d ? 1 : 0) >= 0.5;

    private bool? _dividesWords;

    /// <summary>Si lo que hay a los dos lados de un guion son palabras enteras del documento. Una letra suelta no la deja ningún programa al partir.</summary>
    private bool AreWords(string before, string after) => (before.Length == 2 || Vocabulary.Contains(Bare(before[..^1]))) && Vocabulary.Contains(Bare(after));

    /// <summary>Lo que hay a los dos lados de cada final de renglón con guion entre dos letras.</summary>
    private IEnumerable<(string Before, string After)> Seams() => _pages.SelectMany(p => p.Rows.Zip(p.Rows.Skip(1)))
        .Where(r => r.First.Words.Count > 0 && r.Second.Words.Count > 0)
        .Select(r => (Before: r.First.Words[^1].Text, After: r.Second.Words[0].Text))
        .Where(s => s.Before is [.., var letter, '-'] && char.IsLetter(letter) && s.After.Length > 0 && char.IsLower(s.After[0]));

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
            && (Vocabulary.Contains(joined) || (!Vocabulary.Contains(compound) && (DividesWords || !AreWords(before, after))));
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
