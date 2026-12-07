using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Espaciado y sangría aplicados directamente a un párrafo, como en el cuadro Párrafo de Word. Cada valor
/// <c>null</c> deja el del estilo. Las medidas van en puntos.
/// </summary>
/// <param name="SpaceBefore">Espacio antes del párrafo.</param>
/// <param name="SpaceAfter">Espacio después del párrafo.</param>
/// <param name="LineSpacing">Interlineado proporcional (1 = sencillo). Excluye <paramref name="ExactLineHeight"/>.</param>
/// <param name="ExactLineHeight">Altura de línea fija. Excluye <paramref name="LineSpacing"/>.</param>
/// <param name="LeftIndent">Sangría izquierda.</param>
/// <param name="RightIndent">Sangría derecha.</param>
/// <param name="FirstLineIndent">Sangría de la primera línea respecto a la izquierda; negativa = francesa.</param>
public sealed record ParagraphFormat(
    double? SpaceBefore = null,
    double? SpaceAfter = null,
    double? LineSpacing = null,
    double? ExactLineHeight = null,
    double? LeftIndent = null,
    double? RightIndent = null,
    double? FirstLineIndent = null)
{
    /// <summary>
    /// Tabulaciones propias del párrafo, que se suman a las del estilo; una <see cref="TabAlignment.Clear"/>
    /// quita la del estilo en su posición.
    /// </summary>
    public ImmutableArray<TabStop> Tabs { get; init; } = [];

    /// <summary>Sin formato directo: todo sale del estilo.</summary>
    public static ParagraphFormat None { get; } = new();

    /// <summary>El estilo con estos valores directos encima.</summary>
    public ParagraphStyle Over(ParagraphStyle style)
    {
        if (this == None)
        {
            return style;
        }

        var line = LineSpacing is not null || ExactLineHeight is not null;
        return style with
        {
            SpaceBefore = SpaceBefore ?? style.SpaceBefore,
            SpaceAfter = SpaceAfter ?? style.SpaceAfter,
            LineSpacing = line ? LineSpacing ?? 1 : style.LineSpacing,
            ExactLineHeight = line ? ExactLineHeight : style.ExactLineHeight,
            LeftIndent = LeftIndent ?? style.LeftIndent,
            RightIndent = RightIndent ?? style.RightIndent,
            FirstLineIndent = FirstLineIndent ?? style.FirstLineIndent,
            Tabs = Tabs.IsEmpty ? style.Tabs : MergeTabs(style.Tabs, Tabs),
        };
    }

    /// <summary>Tabulaciones del estilo con las del párrafo encima, ordenadas por posición.</summary>
    public static ImmutableArray<TabStop> MergeTabs(ImmutableArray<TabStop> inherited, ImmutableArray<TabStop> own)
    {
        static bool Same(TabStop a, TabStop b) => Math.Abs(a.Position - b.Position) < 0.05;
        return
        [
            .. inherited.Where(t => !own.Any(o => Same(o, t))).Concat(own.Where(o => o.Alignment != TabAlignment.Clear)).OrderBy(t => t.Position),
        ];
    }

    internal ulong Fingerprint
    {
        get
        {
            var hash = new Fnv64();
            foreach (var value in (ReadOnlySpan<double?>)[SpaceBefore, SpaceAfter, LineSpacing, ExactLineHeight, LeftIndent, RightIndent, FirstLineIndent])
            {
                hash = hash.Add(value is { } v ? (ulong)BitConverter.DoubleToInt64Bits(v) : 0x7FF8_0000_0000_0001UL);
            }

            foreach (var tab in Tabs)
            {
                hash = hash.Add((ulong)BitConverter.DoubleToInt64Bits(tab.Position)).Add(((ulong)tab.Alignment << 8) | (ulong)tab.Leader);
            }

            return hash.Value;
        }
    }
}
