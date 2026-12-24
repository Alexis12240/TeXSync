using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Tabla: rejilla de columnas, bordes y filas de celdas. Cada celda contiene bloques (también tablas).
/// Editar una celda solo regenera esa celda: las filas y celdas sin cambios se copian byte a byte.
/// </summary>
/// <param name="StyleId">Estilo de tabla (sus bordes están en <see cref="StyleSheet"/>).</param>
/// <param name="Grid">Ancho de cada columna de la rejilla.</param>
/// <param name="Borders">Bordes aplicados directamente a la tabla.</param>
/// <param name="Rows">Filas en orden.</param>
public sealed record Table(string? StyleId, ImmutableArray<Length> Grid, BorderSet Borders, ImmutableArray<TableRow> Rows) : Block
{
    /// <summary>Filas separadas por saltos de línea y celdas por tabuladores.</summary>
    public override string PlainText => string.Join('\n', Rows.Select(r => r.PlainText));

    /// <summary>Sangría desde el margen izquierdo; puede ser negativa (la tabla sale del margen). Aún no se edita.</summary>
    public Length Indent { get; init; }

    /// <summary>Alineación de la tabla entre los márgenes (izquierda, centro o derecha). Aún no se edita.</summary>
    public ParagraphAlignment Alignment { get; init; }

    /// <summary>Aire de sus celdas. Como <see cref="Look"/>, no forma parte de la huella: se ve, pero aún no se edita.</summary>
    public CellMargins Margins { get; init; }

    /// <summary>Dónde flota, si no va en el texto. Tampoco forma parte de la huella.</summary>
    public FloatingPlacement? Floating { get; init; }

    /// <summary>Su primera columna es la de la derecha (<c>w:bidiVisual</c>). Tampoco forma parte de la huella.</summary>
    public bool RightToLeft { get; init; }

    /// <summary>Partes de su estilo que enseña.</summary>
    public TableOptions Look { get; init; }

    /// <summary>
    /// Espacio alrededor de cada celda, que entonces lleva su propio recuadro (las tablas pegadas de una página web); <c>null</c> si
    /// las celdas comparten los bordes.
    /// </summary>
    public Length? CellSpacing { get; init; }

    /// <summary>Si sus columnas suman más que el ancho del texto, se encogen hasta caber (el ancho automático de Word).</summary>
    public bool FitsText { get; init; }

    /// <summary>
    /// Anchos que piden la tabla y sus celdas en Word, que mandan sobre la rejilla; <c>null</c> si manda la rejilla. Tampoco forma
    /// parte de la huella.
    /// </summary>
    public PreferredWidths? Preferred
    {
        // Si se cambian las columnas, lo pedido ya no vale: manda la rejilla nueva.
        get => field is { } widths && widths.Grid == Grid ? widths : null;
        init;
    }

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("tbl").Add(StyleId).Add((ulong)Indent.Emu).Add((ulong)Alignment).Add((ulong)Grid.Length);
            foreach (var column in Grid)
            {
                hash = hash.Add((ulong)column.Emu);
            }

            hash = Borders.AddTo(hash);
            foreach (var row in Rows)
            {
                hash = hash.Add(row.Fingerprint);
            }

            return hash.Value;
        }
    }

    public Table ReplaceRow(int index, TableRow row) => this with { Rows = Rows.SetItem(index, row) };

    /// <summary>Sustituye la celda <paramref name="cell"/> de la fila <paramref name="row"/>.</summary>
    public Table ReplaceCell(int row, int cell, TableCell value) => ReplaceRow(row, Rows[row].ReplaceCell(cell, value));
}

/// <summary>Un ancho pedido: una medida o una parte (de 0 a 1) del ancho de la tabla o, si es el de la tabla, del texto.</summary>
public readonly record struct PreferredWidth(Length Length, double? Share = null);

/// <summary>Los anchos que piden una tabla y sus celdas.</summary>
/// <param name="Grid">La rejilla de la tabla que los pide.</param>
/// <param name="Columns">El de cada columna; <c>null</c> si se ajusta a su contenido.</param>
/// <param name="Table">El de toda la tabla; <c>null</c> si es la suma de sus columnas.</param>
/// <param name="Fixed">Las columnas no crecen con su contenido.</param>
public sealed record PreferredWidths(ImmutableArray<Length> Grid, ImmutableArray<PreferredWidth?> Columns, PreferredWidth? Table, bool Fixed);

/// <summary>Fila de tabla.</summary>
public sealed record TableRow(ImmutableArray<TableCell> Cells) : Node
{
    public string PlainText => string.Join('\t', Cells.Select(c => c.PlainText));

    /// <summary>Alto mínimo de la fila; cero si crece solo con su contenido. Se cambia arrastrando su borde inferior.</summary>
    public Length MinHeight { get; init; }

    /// <summary>El alto es exacto: el contenido que no cabe no la agranda. No forma parte de la huella: se ve, pero aún no se edita.</summary>
    public bool FixedHeight { get; init; }

    /// <summary>La fila no se parte entre dos páginas. Tampoco forma parte de la huella.</summary>
    public bool KeepTogether { get; init; }

    /// <summary>Bordes que la fila pone en lugar de los de su tabla (<c>w:tblPrEx</c>). Tampoco forman parte de la huella.</summary>
    public BorderSet Borders { get; init; }

    /// <summary>Fila de encabezado que se repite arriba de cada página por la que sigue la tabla.</summary>
    public bool RepeatHeader { get; init; }

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("tr").Add((ulong)MinHeight.Emu);
            if (RepeatHeader)
            {
                hash = hash.Add("th");
            }

            foreach (var cell in Cells)
            {
                hash = hash.Add(cell.Fingerprint);
            }

            return hash.Value;
        }
    }

    public TableRow ReplaceCell(int index, TableCell cell) => this with { Cells = Cells.SetItem(index, cell) };
}

/// <summary>Combinación vertical de una celda con las de las filas siguientes.</summary>
public enum VerticalMerge
{
    /// <summary>Celda normal.</summary>
    None,

    /// <summary>Primera celda de una combinación vertical; su contenido ocupa toda la combinación.</summary>
    Restart,

    /// <summary>Continúa la combinación de la celda de arriba; no tiene contenido propio visible.</summary>
    Continue,
}

/// <summary>Posición vertical del contenido de una celda.</summary>
public enum CellAlignment
{
    Top,
    Center,
    Bottom,
}

/// <summary>Celda de tabla.</summary>
/// <param name="Blocks">Contenido de la celda (párrafos, tablas anidadas...).</param>
/// <param name="GridSpan">Columnas de la rejilla que ocupa.</param>
/// <param name="Merge">Combinación vertical.</param>
/// <param name="Borders">Bordes propios de la celda; los no definidos se toman de la tabla.</param>
public sealed record TableCell(ImmutableArray<Block> Blocks, int GridSpan = 1, VerticalMerge Merge = VerticalMerge.None, BorderSet Borders = default) : Node
{
    public string PlainText => string.Join('\n', Blocks.Select(b => b.PlainText));

    /// <summary>Posición vertical del contenido cuando la celda es más alta que él.</summary>
    public CellAlignment VerticalAlignment { get; init; }

    /// <summary>Color de fondo en RGB hexadecimal; <c>null</c> si no tiene.</summary>
    public string? Shading { get; init; }

    /// <summary>Aire entre los bordes y el contenido (izquierda, arriba, derecha y abajo); <c>null</c> = el de siempre.</summary>
    public (Length Left, Length Top, Length Right, Length Bottom)? Padding { get; init; }

    /// <summary>Los lados de ese aire que la celda define en Word; los demás, de su tabla. Se ve, pero aún no se edita.</summary>
    public CellMargins Margins { get; init; }

    protected override ulong ContentFingerprint
    {
        get
        {
            var hash = new Fnv64().Add("tc").Add((ulong)GridSpan).Add((ulong)Merge).Add((ulong)VerticalAlignment).Add(Shading);
            hash = Borders.AddTo(hash);
            foreach (var block in Blocks)
            {
                hash = hash.Add(block.Fingerprint);
            }

            return hash.Value;
        }
    }

    public TableCell ReplaceBlock(int index, Block block) => this with { Blocks = Blocks.SetItem(index, block) };
}

/// <summary>Trazo de un borde.</summary>
public enum BorderStyle
{
    None,
    Solid,
    Thick,
    DoubleLine,
    Dotted,
    Dashed,
    DotDash,
    DotDotDash,
    Triple,

    /// <summary>Un trazo grueso y otro fino, en ese orden de arriba abajo y de izquierda a derecha, con poco hueco entre ellos.</summary>
    ThickThinSmallGap,
    ThickThinMediumGap,
    ThickThinLargeGap,
    ThinThickSmallGap,
    ThinThickMediumGap,
    ThinThickLargeGap,
    ThinThickThinSmallGap,
    ThinThickThinMediumGap,
    ThinThickThinLargeGap,

    /// <summary>Cualquier otro trazo (ondulado, artístico...); se muestra como continuo.</summary>
    Other,
}

/// <summary>Un borde: trazo, grosor en puntos y color RGB hexadecimal (<c>null</c> = automático).</summary>
public readonly record struct Border(BorderStyle Style, double WidthPoints = 0.5, string? Color = null)
{
    public bool IsVisible => Style != BorderStyle.None;

    /// <summary>Lo que ocupa, con los huecos entre sus trazos.</summary>
    public double Thickness => Stripes.Sum();

    /// <summary>Los trazos y los huecos que lo forman, alternados y empezando por un trazo, de arriba abajo o de izquierda a derecha, como en Word.</summary>
    public ImmutableArray<double> Stripes => (Style, WidthPoints) switch
    {
        (BorderStyle.DoubleLine, var w) => [w, w, w],
        (BorderStyle.Triple, var w) => [w, w, w, w, w],
        (BorderStyle.ThickThinSmallGap, var w) => [w, Thin, Thin],
        (BorderStyle.ThickThinMediumGap, var w) => [w, w / 2, w / 2],
        (BorderStyle.ThickThinLargeGap, var w) => [2 * Thin, w, Thin],
        (BorderStyle.ThinThickSmallGap, var w) => [Thin, Thin, w],
        (BorderStyle.ThinThickMediumGap, var w) => [w / 2, w / 2, w],
        (BorderStyle.ThinThickLargeGap, var w) => [Thin, w, 2 * Thin],
        (BorderStyle.ThinThickThinSmallGap, var w) => [Thin, Thin, w, Thin, Thin],
        (BorderStyle.ThinThickThinMediumGap, var w) => [w / 2, w / 2, w, w / 2, w / 2],
        (BorderStyle.ThinThickThinLargeGap, var w) => [Thin, w, 2 * Thin, w, Thin],
        (_, var w) => [w],
    };

    private const double Thin = 0.75;

    /// <summary>
    /// Separación entre el borde de un párrafo y su texto, en puntos; <c>null</c> es la que pone Word al elegirlo: 1 arriba y abajo y
    /// 4 a los lados.
    /// </summary>
    public double? Space { get; init; }
}

/// <summary>Bordes de una tabla o celda. Un lado <c>null</c> no está definido aquí y se hereda.</summary>
public readonly record struct BorderSet(
    Border? Top = null,
    Border? Bottom = null,
    Border? Left = null,
    Border? Right = null,
    Border? InsideHorizontal = null,
    Border? InsideVertical = null)
{
    public bool IsEmpty => this == default;

    /// <summary>Completa los lados no definidos con los de <paramref name="fallback"/>.</summary>
    public BorderSet Or(BorderSet fallback) => new(
        Top ?? fallback.Top,
        Bottom ?? fallback.Bottom,
        Left ?? fallback.Left,
        Right ?? fallback.Right,
        InsideHorizontal ?? fallback.InsideHorizontal,
        InsideVertical ?? fallback.InsideVertical);

    internal Fnv64 AddTo(Fnv64 hash)
    {
        foreach (var side in (ReadOnlySpan<Border?>)[Top, Bottom, Left, Right, InsideHorizontal, InsideVertical])
        {
            hash = side is { } border
                ? hash.Add((ulong)border.Style + 1).Add(BitConverter.DoubleToUInt64Bits(border.WidthPoints)).Add(border.Color)
                : hash.Add(0UL);
        }

        return hash;
    }
}
