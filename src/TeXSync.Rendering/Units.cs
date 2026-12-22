using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Conversión de medidas del modelo a DIP de Avalonia (96 por pulgada) y de colores.</summary>
internal static class Units
{
    public const double DipPerInch = 96;

    /// <summary>Sin ligaduras (ti, fi), como Word si no se piden; en un PDF, además, no se podrían buscar ni copiar.</summary>
    public static readonly FontFeatureCollection NoLigatures = FontFeatureCollection.Parse("-liga, -clig");

    public static double Dip(Length length) => length.Inches * DipPerInch;

    public static double FromPoints(double points) => points * DipPerInch / 72;

    /// <summary>Pincel para un color RGB hexadecimal; <c>null</c> si es automático o no es válido.</summary>
    public static IBrush? Brush(string? rgb) =>
        rgb is { Length: 6 } && uint.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            ? new ImmutableSolidColorBrush(Color.FromUInt32(0xFF000000 | value))
            : null;
}
