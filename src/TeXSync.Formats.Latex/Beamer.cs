using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>Las medidas de la clase <c>beamer</c>, que comparten el lector y el escritor.</summary>
internal static class Beamer
{
    /// <summary>Tamaño de la diapositiva de cada <c>aspectratio</c>, en milímetros.</summary>
    private static readonly (string Ratio, double Width, double Height)[] Ratios =
    [
        ("43", 128, 96), ("169", 160, 90), ("1610", 160, 100), ("149", 140, 90), ("141", 148.5, 105), ("54", 125, 100), ("32", 135, 90),
    ];

    /// <summary>
    /// Los márgenes de una diapositiva: 1 cm a los lados. Arriba y abajo la clase no deja margen, sino sitio para lo que
    /// pone el tema; aquí es lo que separa el título y el texto del borde.
    /// </summary>
    public static PageMargins Margins { get; } = new(
        Length.FromMillimeters(4), Length.FromMillimeters(10), Length.FromMillimeters(5), Length.FromMillimeters(10), Length.Zero, Length.Zero, Length.Zero);

    /// <summary>Tamaño de una proporción, o el de 4:3 de la clase si no se conoce.</summary>
    public static (Length Width, Length Height) SizeOf(string? ratio)
    {
        var (_, width, height) = Array.Find(Ratios, r => r.Ratio == ratio) is { Ratio: not null } known ? known : Ratios[0];
        return (Length.FromMillimeters(width), Length.FromMillimeters(height));
    }

    /// <summary>La proporción que da justo ese tamaño, o <c>null</c> si es otro.</summary>
    public static string? RatioOf(PageSetup page) =>
        Array.Find(Ratios, r => Near(page.Width, Length.FromMillimeters(r.Width)) && Near(page.Height, Length.FromMillimeters(r.Height))).Ratio;

    /// <summary>Iguales a menos de una décima de punto, que se pierde al escribir milímetros.</summary>
    public static bool Near(Length a, Length b) => Math.Abs((a - b).Points) < 0.1;
}
