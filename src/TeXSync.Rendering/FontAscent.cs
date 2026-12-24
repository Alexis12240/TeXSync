using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using SkiaSharp;

namespace TeXSync.Rendering;

/// <summary>
/// Distancia del borde superior de una línea a su línea base respecto al tamaño de la letra, como la mide Windows: la
/// ascendente de la tabla OS/2 y la interlínea que no cubran ya esa ascendente y su descendente. Con ella va la parte de
/// la ascendente en el alto de la letra, y lo que la línea baja de su línea base.
/// </summary>
internal static class FontAscent
{
    private static readonly ConditionalWeakTable<GlyphTypeface, StrongBox<(double, double, double)>> Known = [];

    private static readonly ConcurrentDictionary<string, (double Above, double Below)> Symbols = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Lo que sube y baja una fuente de símbolos (Symbol, Wingdings), que Avalonia no encuentra por no tener letras y cambia por otra; 0 si
    /// el equipo no la tiene.
    /// </summary>
    public static (double Above, double Below) OfSymbols(string family) => Symbols.GetOrAdd(family, static name =>
    {
        using var typeface = SKTypeface.FromFamilyName(name);
        return typeface is not null && typeface.FamilyName.Equals(name, StringComparison.OrdinalIgnoreCase) && typeface.TryGetTableData(0x4F532F32, out var os2) && os2.Length >= 78 // OS/2.
            ? (BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(74)) / (double)typeface.UnitsPerEm, BinaryPrimitives.ReadUInt16BigEndian(os2.AsSpan(76)) / (double)typeface.UnitsPerEm) : default;
    });

    public static (double Above, double Below, double Share) Of(GlyphTypeface typeface) => Known.GetValue(typeface, static t => new StrongBox<(double, double, double)>(Read(t))).Value;

    /// <summary>
    /// Lo que sube un superíndice (o baja un subíndice, negativo) respecto al tamaño de la letra. Medido en Word: lo que dice la
    /// fuente, con un tope que casi todas pasan.
    /// </summary>
    public static double ScriptOffset(GlyphTypeface typeface, Model.ScriptPosition script)
    {
        var (super, sub) = (0.35, 0.085);
        if (typeface.PlatformTypeface.TryGetTable(OpenTypeTag.Parse("OS/2"), out var table) && table.Length >= 78)
        {
            double Offset(int at, double most) => BinaryPrimitives.ReadInt16BigEndian(table.Span[at..]) is > 0 and var own ? Math.Min(own / (double)typeface.Metrics.DesignEmHeight, most) : most;
            (super, sub) = (Offset(24, super), Offset(16, sub));
        }

        return script switch { Model.ScriptPosition.Superscript => super, Model.ScriptPosition.Subscript => -sub, _ => 0 };
    }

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
