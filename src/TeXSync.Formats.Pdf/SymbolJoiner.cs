using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Junta los símbolos que TeX dibuja a trozos: los paréntesis de una matriz, las flechas largas y los signos tachados. Un paréntesis
/// grande queda en la línea base de su fórmula, que va a un cuarto de letra por debajo de su mitad: la suya está en su punta de arriba.
/// </summary>
internal static class SymbolJoiner
{
    private const string Pieces = "⎛⎜⎝⎞⎟⎠⎡⎢⎣⎤⎥⎦⎧⎨⎩⎫⎬⎭⎪";
    private const string Delimiters = "()[]{}⌊⌋⌈⌉⟨⟩|‖";

    public static List<PdfGlyph> Join(IReadOnlyList<PdfGlyph> glyphs)
    {
        var joined = new List<PdfGlyph>(glyphs.Count);
        foreach (var glyph in glyphs)
        {
            if (Stacks(glyph) && joined.FindLastIndex(g => Stacks(g) && IsBar(g) == IsBar(glyph) && Math.Abs(g.Left - glyph.Left) < 0.5 && Touch(g.Ink!.Value, glyph.Ink!.Value)) is >= 0 and var at)
            {
                var (other, own) = (joined[at], glyph.Ink!.Value);
                joined[at] = other with { Text = other.Text == "⎪" ? glyph.Text : other.Text, Ink = (Math.Min(other.Ink!.Value.Top, own.Top), Math.Max(other.Ink.Value.Bottom, own.Bottom)) };
            }
            else if (joined.Count > 0 && Merge(joined[^1], glyph) is { } sign)
            {
                joined[^1] = joined[^1] with { Text = sign, Right = Math.Max(joined[^1].Right, glyph.Right), Left = Math.Min(joined[^1].Left, glyph.Left) };
            }
            else
            {
                joined.Add(glyph);
            }
        }

        return joined.ConvertAll(g => g.Ink is { } ink && (Stacks(g) || (g.Text.Length == 1 && Delimiters.Contains(g.Text[0])))
            ? g with { Text = Whole(g.Text), Baseline = ((ink.Top + ink.Bottom) / 2) + (g.Size * 0.25) } : g);
    }

    private static bool Stacks(PdfGlyph glyph) => glyph.Ink is not null && glyph.Text.Length == 1 && (Pieces.Contains(glyph.Text[0]) || IsBar(glyph)); // Las rayas de un determinante también van a trozos.

    private static bool IsBar(PdfGlyph glyph) => glyph.Text is "|" or "‖";

    private static bool Touch((double Top, double Bottom) one, (double Top, double Bottom) other) => one.Top < other.Bottom + 1 && other.Top < one.Bottom + 1;

    /// <summary>El signo que forman dos seguidos que se pisan; <c>null</c> si son dos.</summary>
    private static string? Merge(PdfGlyph first, PdfGlyph second) => second.Left > first.Right + 0.3 || Math.Abs(first.Baseline - second.Baseline) > 0.1 ? null : (first.Text, second.Text) switch
    {
        ("\u0338", "=") => "≠",
        ("\u0338", "∈") => "∉",
        ("↦", "→") => "↦",
        ("↦", "−") => "⟼",
        ("⟼", "→") => "⟼",
        ("−", "−") when second.Left < first.Right - 0.3 => "−",
        ("−", "→") => "⟶",
        ("←", "−") => "⟵",
        ("=", "⇒") => "⟹",
        ("⇐", "=") => "⟸",
        _ => null,
    };

    private static string Whole(string piece) => piece switch
    {
        "⎛" or "⎜" or "⎝" => "(",
        "⎞" or "⎟" or "⎠" => ")",
        "⎡" or "⎢" or "⎣" => "[",
        "⎤" or "⎥" or "⎦" => "]",
        "⎧" or "⎨" or "⎩" => "{",
        "⎫" or "⎬" or "⎭" => "}",
        _ => piece,
    };
}
