using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>
/// Las rayas del texto: subrayados y tachados. Son objetos de Avalonia, que solo puede usar el hilo que los hizo, y las páginas
/// se maquetan también en otros: por eso se hacen una vez, en el hilo de la ventana (<see cref="Prepare"/>), y maquetar solo las
/// reparte, sin mirarlas.
/// </summary>
public static class TextRules
{
    private static readonly Rule[] Rules =
    [
        new(TextDecorationLocation.Underline),
        new(TextDecorationLocation.Underline, Offset: 3),
        new(TextDecorationLocation.Underline, Thickness: 2.2),
        new(TextDecorationLocation.Underline, Dashes: [1, 1.5]),
        new(TextDecorationLocation.Underline, Dashes: [4, 2.5]),
        new(TextDecorationLocation.Underline, Thickness: 1.4, Dashes: [2, 1.2], Round: true), // Avalonia no traza ondas bajo el texto: rayas cortas y redondeadas.
        new(TextDecorationLocation.Strikethrough),
        new(TextDecorationLocation.Strikethrough, Offset: -3),
    ];

    private static readonly TextDecoration[] Made = [.. Rules.Select(r => r.Make(null))];

    internal static TextDecoration Underline => Made[0];

    internal static TextDecoration SecondUnderline => Made[1];

    internal static TextDecoration Thick => Made[2];

    internal static TextDecoration Dotted => Made[3];

    internal static TextDecoration Dashed => Made[4];

    internal static TextDecoration Wave => Made[5];

    internal static TextDecoration Strike => Made[6];

    internal static TextDecoration SecondStrike => Made[7];

    /// <summary>Se llama al empezar, desde el hilo de la ventana.</summary>
    public static void Prepare() => _ = Made.Length;

    /// <summary>Las mismas rayas con su propio color, hechas para el hilo que las pide.</summary>
    internal static TextDecorationCollection Inked(TextDecorationCollection decorations, IBrush ink) =>
        [.. decorations.Select(d => Rules[Array.IndexOf(Made, d)].Make(ink))];

    private sealed record Rule(TextDecorationLocation Location, double Offset = 0, double? Thickness = null, double[]? Dashes = null, bool Round = false)
    {
        public TextDecoration Make(IBrush? ink)
        {
            var made = new TextDecoration { Location = Location };
            if (Offset != 0)
            {
                (made.StrokeOffset, made.StrokeOffsetUnit) = (Offset, TextDecorationUnit.Pixel);
            }

            if (Thickness is { } thickness)
            {
                made.StrokeThickness = thickness;
            }

            if (Dashes is not null)
            {
                made.StrokeDashArray = [.. Dashes];
            }

            if (Round)
            {
                made.StrokeLineCap = PenLineCap.Round;
            }

            if (ink is not null)
            {
                made.Stroke = ink;
            }

            return made;
        }
    }
}
