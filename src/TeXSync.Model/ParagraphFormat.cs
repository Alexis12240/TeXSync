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

    /// <summary>Altura mínima de línea ("Como mínimo"). Excluye <see cref="LineSpacing"/> y <see cref="ExactLineHeight"/>.</summary>
    public double? MinimumLineHeight { get; init; }

    /// <summary>No agregar espacio entre párrafos del mismo estilo; <c>null</c> deja lo del estilo.</summary>
    public bool? ContextualSpacing { get; init; }

    /// <summary>Conservar con el siguiente: no queda al pie de una página separado del párrafo que le sigue.</summary>
    public bool? KeepWithNext { get; init; }

    /// <summary>Conservar líneas juntas: el párrafo no se parte entre páginas.</summary>
    public bool? KeepLinesTogether { get; init; }

    /// <summary>Control de líneas viudas y huérfanas: nunca queda una sola línea del párrafo arriba o abajo de una página.</summary>
    public bool? WidowControl { get; init; }

    /// <summary>Salto de página anterior: el párrafo empieza siempre en una página nueva.</summary>
    public bool? PageBreakBefore { get; init; }

    /// <summary>Suprimir números de línea: el párrafo no se numera ni cuenta.</summary>
    public bool? SuppressLineNumbers { get; init; }

    /// <summary>No dividir con guiones: la división automática de palabras no se aplica al párrafo.</summary>
    public bool? SuppressHyphenation { get; init; }

    /// <summary>
    /// De derecha a izquierda (<c>w:bidi</c>): la sangría izquierda y las tabulaciones se miden desde la derecha y las alineaciones a
    /// la izquierda y a la derecha se cambian una por otra. Solo lectura por ahora: no forma parte de la huella.
    /// </summary>
    public bool? RightToLeft { get; init; }

    /// <summary>
    /// Bordes propios del párrafo, que se suman a los del estilo lado por lado; un lado con <see cref="BorderStyle.None"/>
    /// quita el del estilo. <c>null</c> deja los del estilo.
    /// </summary>
    public BorderSet? Borders { get; init; }

    /// <summary>Sombreado propio en RGB hexadecimal; <see cref="NoShading"/> lo quita y <c>null</c> deja el del estilo.</summary>
    public string? Shading { get; init; }

    /// <summary>Valor de <see cref="Shading"/> que quita el sombreado del estilo (<c>w:shd w:fill="auto"</c>).</summary>
    public const string NoShading = "auto";

    /// <summary>
    /// Letra capital: el párrafo (su primera letra) se dibuja grande junto a las primeras líneas del siguiente, que lo
    /// rodean. <c>null</c> si es un párrafo normal.
    /// </summary>
    public DropCap? DropCap { get; init; }

    /// <summary>
    /// Espacio automático de las páginas web, 14 pt: Word no lo pone encima del primer párrafo ni entre los elementos de una
    /// lista. La diezmilésima lo distingue de 14 pt puestos a mano, que siempre se ven.
    /// </summary>
    public const double WebSpace = 14.0001;

    /// <summary>Sin formato directo: todo sale del estilo.</summary>
    public static ParagraphFormat None { get; } = new();

    /// <summary>El estilo con estos valores directos encima.</summary>
    public ParagraphStyle Over(ParagraphStyle style)
    {
        if (this == None)
        {
            return style;
        }

        var line = LineSpacing is not null || ExactLineHeight is not null || MinimumLineHeight is not null;
        return style with
        {
            SpaceBefore = SpaceBefore ?? style.SpaceBefore,
            SpaceAfter = SpaceAfter ?? style.SpaceAfter,
            SpaceBeforeShare = SpaceBefore is null ? style.SpaceBeforeShare : null,
            SpaceAfterShare = SpaceAfter is null ? style.SpaceAfterShare : null,
            LineSpacing = line ? LineSpacing ?? 1 : style.LineSpacing,
            ExactLineHeight = line ? ExactLineHeight : style.ExactLineHeight,
            MinimumLineHeight = line ? MinimumLineHeight : style.MinimumLineHeight,
            ContextualSpacing = ContextualSpacing ?? style.ContextualSpacing,
            KeepWithNext = KeepWithNext ?? style.KeepWithNext,
            KeepLinesTogether = KeepLinesTogether ?? style.KeepLinesTogether,
            WidowControl = WidowControl ?? style.WidowControl,
            PageBreakBefore = PageBreakBefore ?? style.PageBreakBefore,
            SuppressLineNumbers = SuppressLineNumbers ?? style.SuppressLineNumbers,
            SuppressHyphenation = SuppressHyphenation ?? style.SuppressHyphenation,
            RightToLeft = RightToLeft ?? style.RightToLeft,
            LeftIndent = LeftIndent ?? style.LeftIndent,
            RightIndent = RightIndent ?? style.RightIndent,
            FirstLineIndent = FirstLineIndent ?? style.FirstLineIndent,
            Tabs = Tabs.IsEmpty ? style.Tabs : MergeTabs(style.Tabs, Tabs),
            Borders = Borders is { } own ? own.Or(style.Borders) : style.Borders,
            Shading = Shading is NoShading ? null : Shading ?? style.Shading,
        };
    }

    /// <summary>
    /// El formato con otras sangrías, dadas como en el cuadro Párrafo de Word: la izquierda es la del borde del texto, y con
    /// sangría francesa las demás líneas se meten desde ahí. Lo que es <c>null</c> queda como en <paramref name="style"/>.
    /// </summary>
    /// <param name="style">Formato efectivo del párrafo.</param>
    /// <param name="first">Sangría especial: positiva, de primera línea; negativa, francesa.</param>
    public ParagraphFormat WithIndents(ParagraphStyle style, double? left = null, double? first = null)
    {
        var special = first ?? style.FirstLineIndent;
        return this with { LeftIndent = Math.Round((left ?? style.TextLeft) - Math.Min(special, 0), 2), FirstLineIndent = first ?? FirstLineIndent };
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
            foreach (var value in (ReadOnlySpan<double?>)[SpaceBefore, SpaceAfter, LineSpacing, ExactLineHeight, MinimumLineHeight, LeftIndent, RightIndent, FirstLineIndent])
            {
                hash = hash.Add(value is { } v ? (ulong)BitConverter.DoubleToInt64Bits(v) : 0x7FF8_0000_0000_0001UL);
            }

            foreach (var toggle in (ReadOnlySpan<bool?>)[ContextualSpacing, KeepWithNext, KeepLinesTogether, WidowControl, PageBreakBefore, SuppressLineNumbers, SuppressHyphenation])
            {
                hash = hash.Add(toggle is { } on ? (on ? 1UL : 2UL) : 0UL);
            }
            hash = Borders is { } borders ? borders.AddTo(hash.Add(1UL)) : hash.Add(0UL);
            hash = hash.Add(Shading);
            if (DropCap is { } drop)
            {
                hash = hash.Add("drop").Add((ulong)drop.Lines).Add(drop.InMargin ? 1UL : 0UL);
            }

            foreach (var tab in Tabs)
            {
                hash = hash.Add((ulong)BitConverter.DoubleToInt64Bits(tab.Position)).Add(((ulong)tab.Alignment << 8) | (ulong)tab.Leader);
            }

            return hash.Value;
        }
    }
}

/// <summary>Letra capital de Word: cuántas líneas del párrafo siguiente ocupa y si va en el margen en vez de dentro del texto.</summary>
public sealed record DropCap(int Lines, bool InMargin = false);
