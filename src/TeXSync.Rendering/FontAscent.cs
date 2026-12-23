using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace TeXSync.Rendering;

/// <summary>
/// Distancia del borde superior de una línea a su línea base respecto al tamaño de la letra, como la mide Windows: la
/// ascendente de la tabla OS/2 y la interlínea que no cubran ya esa ascendente y su descendente. Con ella va la parte de
/// la ascendente en el alto de la letra, y lo que la línea baja de su línea base.
/// </summary>
internal static class FontAscent
{
    private static readonly ConditionalWeakTable<GlyphTypeface, StrongBox<(double, double, double)>> Known = [];

    public static (double Above, double Below, double Share) Of(GlyphTypeface typeface) => Known.GetValue(typeface, static t => new StrongBox<(double, double, double)>(Read(t))).Value;

    private static (double Above, double Below, double Share) Read(GlyphTypeface typeface)
    {
        var metrics = typeface.Metrics;
        double em = metrics.DesignEmHeight;
        var (ascent, descent, gap) = (-(double)metrics.Ascent, (double)metrics.Descent, (double)metrics.LineGap);
        if (!typeface.PlatformTypeface.TryGetTable(OpenTypeTag.Parse("OS/2"), out var table) || table.Length < 78)
        {
            return ((ascent + (gap / 2)) / em, (descent + (gap / 2)) / em, ascent / (ascent + descent));
        }

        var os2 = table.Span;
        if ((BinaryPrimitives.ReadUInt16BigEndian(os2[62..]) & 0x80) != 0)
        {
            double high = BinaryPrimitives.ReadInt16BigEndian(os2[68..]), low = -BinaryPrimitives.ReadInt16BigEndian(os2[70..]); // USE_TYPO_METRICS.
            return ((high + Math.Max((int)BinaryPrimitives.ReadInt16BigEndian(os2[72..]), 0)) / em, low / em, high / (high + low));
        }

        double above = BinaryPrimitives.ReadUInt16BigEndian(os2[74..]), below = BinaryPrimitives.ReadUInt16BigEndian(os2[76..]);
        return ((above + Math.Max(gap - (above + below - ascent - descent), 0)) / em, below / em, above / (above + below));
    }
}
