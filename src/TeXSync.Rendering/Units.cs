using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Conversión de medidas del modelo a DIP de Avalonia (96 por pulgada) y de colores.</summary>
internal static class Units
{
    public const double DipPerInch = 96;

    private static readonly FontFeatureCollection[] Features =
    [
        FontFeatureCollection.Parse("-liga, -clig, -kern"),
        FontFeatureCollection.Parse("-liga, -clig"),
        FontFeatureCollection.Parse("-liga, -clig, -kern, -ccmp"),
        FontFeatureCollection.Parse("-liga, -clig, -ccmp"),
    ];

    /// <summary>
    /// Cómo se compone un texto: sin ligaduras (ti, fi), como Word si no se piden, y ajustando o no el espacio entre pares de
    /// letras. Las letras latinas con acento van enteras: Cambria las parte en letra y acento, y en un PDF no se podrían buscar ni copiar.
    /// </summary>
    public static FontFeatureCollection FeaturesOf(string text, bool kerns) =>
        Features[(kerns ? 1 : 0) + (text.AsSpan().ContainsAnyExceptInRange('\0', '\u024F') ? 0 : 2)];

    public static double Dip(Length length) => length.Inches * DipPerInch;

    public static double FromPoints(double points) => points * DipPerInch / 72;

    /// <summary>Pincel para un color RGB hexadecimal; <c>null</c> si es automático o no es válido.</summary>
    public static IBrush? Brush(string? rgb) =>
        rgb is { Length: 6 } && uint.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? new ImmutableSolidColorBrush(Color.FromUInt32(0xFF000000 | value))
            : null;
}
