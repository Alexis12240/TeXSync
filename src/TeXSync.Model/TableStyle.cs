using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Aire entre los bordes de una celda y su contenido; los lados sin valor lo toman de la tabla o de su estilo.</summary>
public readonly record struct CellMargins(Length? Left = null, Length? Top = null, Length? Right = null, Length? Bottom = null)
{
    /// <summary>Completa los lados no definidos con los de <paramref name="fallback"/>.</summary>
    public CellMargins Or(CellMargins fallback) => new(Left ?? fallback.Left, Top ?? fallback.Top, Right ?? fallback.Right, Bottom ?? fallback.Bottom);
}

/// <summary>Partes de una tabla a las que su estilo puede dar un aspecto propio (<c>w:tblStylePr</c>), de menor a mayor prioridad.</summary>
public enum TableRegion
{
    /// <summary>Columnas alternas, las impares.</summary>
    OddColumns,

    /// <summary>Columnas alternas, las pares.</summary>
    EvenColumns,

    /// <summary>Filas alternas, las impares.</summary>
    OddRows,

    /// <summary>Filas alternas, las pares.</summary>
    EvenRows,

    /// <summary>Primera columna.</summary>
    FirstColumn,

    /// <summary>Última columna.</summary>
    LastColumn,

    /// <summary>Fila de encabezado.</summary>
    FirstRow,

    /// <summary>Fila de totales.</summary>
    LastRow,

    /// <summary>Celda superior izquierda.</summary>
    TopLeft,

    /// <summary>Celda superior derecha.</summary>
    TopRight,

    /// <summary>Celda inferior izquierda.</summary>
    BottomLeft,

    /// <summary>Celda inferior derecha.</summary>
    BottomRight,
}

/// <summary>Partes del estilo que la tabla enseña (<c>w:tblLook</c>); las bandas, salvo que diga que no.</summary>
public readonly record struct TableOptions(bool FirstRow, bool LastRow, bool FirstColumn, bool LastColumn, bool PlainRows, bool PlainColumns);

/// <summary>Aspecto que un estilo de tabla da a toda ella o a una de sus partes. Lo que no define es <c>null</c>.</summary>
public sealed record TablePart
{
    /// <summary>Espaciado y sangrías de los párrafos.</summary>
    public ParagraphFormat Format { get; init; } = ParagraphFormat.None;

    /// <summary>Alineación de los párrafos.</summary>
    public ParagraphAlignment? Alignment { get; init; }

    /// <summary>Familia tipográfica.</summary>
    public string? FontFamily { get; init; }

    /// <summary>Tamaño de letra, en puntos.</summary>
    public double? FontSize { get; init; }

    /// <summary>Negritas.</summary>
    public bool? Bold { get; init; }

    /// <summary>Cursiva.</summary>
    public bool? Italic { get; init; }

    /// <summary>Color de la letra en RGB hexadecimal.</summary>
    public string? Color { get; init; }

    /// <summary>Fondo de las celdas en RGB hexadecimal.</summary>
    public string? Shading { get; init; }

    /// <summary>Bordes de la parte: los de fuera, en su contorno; los interiores, entre sus celdas.</summary>
    public BorderSet Borders { get; init; }

    /// <summary>Esta parte y, en lo que no define, <paramref name="under"/>.</summary>
    public TablePart Over(TablePart under)
    {
        ArgumentNullException.ThrowIfNull(under);
        var line = Format.LineSpacing is not null || Format.ExactLineHeight is not null || Format.MinimumLineHeight is not null;
        var spacing = line ? Format : under.Format;
        return new TablePart
        {
            Format = new ParagraphFormat(
                Format.SpaceBefore ?? under.Format.SpaceBefore, Format.SpaceAfter ?? under.Format.SpaceAfter, spacing.LineSpacing, spacing.ExactLineHeight,
                Format.LeftIndent ?? under.Format.LeftIndent, Format.RightIndent ?? under.Format.RightIndent, Format.FirstLineIndent ?? under.Format.FirstLineIndent)
            {
                MinimumLineHeight = spacing.MinimumLineHeight,
            },
            Alignment = Alignment ?? under.Alignment,
            FontFamily = FontFamily ?? under.FontFamily,
            FontSize = FontSize ?? under.FontSize,
            Bold = Bold ?? under.Bold,
            Italic = Italic ?? under.Italic,
            Color = Color ?? under.Color,
            Shading = Shading ?? under.Shading,
            Borders = Borders.Or(under.Borders),
        };
    }

    /// <summary>
    /// Estilo de un párrafo de la tabla: el de la tabla vale en lo que el del párrafo (o aquel del que hereda) no define,
    /// que es lo que indica <paramref name="own"/>. Así lo combina Word.
    /// </summary>
    internal ParagraphStyle Under(ParagraphStyle style, StyleProperties own)
    {
        bool Free(StyleProperties property) => (own & property) == 0;
        var line = Free(StyleProperties.LineSpacing) && (Format.LineSpacing is not null || Format.ExactLineHeight is not null || Format.MinimumLineHeight is not null);
        return style with
        {
            FontFamily = Free(StyleProperties.Font) ? FontFamily ?? style.FontFamily : style.FontFamily,
            FontSize = Free(StyleProperties.Size) ? FontSize ?? style.FontSize : style.FontSize,
            Bold = Free(StyleProperties.Bold) ? Bold ?? style.Bold : style.Bold,
            Italic = Free(StyleProperties.Italic) ? Italic ?? style.Italic : style.Italic,
            Color = Free(StyleProperties.Color) ? Color ?? style.Color : style.Color,
            Alignment = Free(StyleProperties.Alignment) ? Alignment ?? style.Alignment : style.Alignment,
            SpaceBefore = Free(StyleProperties.SpaceBefore) ? Format.SpaceBefore ?? style.SpaceBefore : style.SpaceBefore,
            SpaceAfter = Free(StyleProperties.SpaceAfter) ? Format.SpaceAfter ?? style.SpaceAfter : style.SpaceAfter,
            LineSpacing = line ? Format.LineSpacing ?? 1 : style.LineSpacing,
            ExactLineHeight = line ? Format.ExactLineHeight : style.ExactLineHeight,
            MinimumLineHeight = line ? Format.MinimumLineHeight : style.MinimumLineHeight,
            LeftIndent = Free(StyleProperties.LeftIndent) ? Format.LeftIndent ?? style.LeftIndent : style.LeftIndent,
            RightIndent = Free(StyleProperties.RightIndent) ? Format.RightIndent ?? style.RightIndent : style.RightIndent,
            FirstLineIndent = Free(StyleProperties.FirstLineIndent) ? Format.FirstLineIndent ?? style.FirstLineIndent : style.FirstLineIndent,
        };
    }
}

/// <summary>Estilo de tabla de Word: se ve, pero no se edita; al guardar se conserva el original.</summary>
public sealed record TableStyle(TablePart Whole, ImmutableDictionary<TableRegion, TablePart> Parts)
{
    /// <summary>Filas de cada banda.</summary>
    public int RowBand { get; init; } = 1;

    /// <summary>Columnas de cada banda.</summary>
    public int ColumnBand { get; init; } = 1;

    /// <summary>Aire de las celdas.</summary>
    public CellMargins Margins { get; init; }

    /// <summary>
    /// Aspecto de una celda: el de toda la tabla y, encima, el de las partes en las que está. Los bordes del resultado son
    /// ya los de la celda, sin interiores.
    /// </summary>
    /// <param name="look">Partes que enseña la tabla.</param>
    /// <param name="row">Su fila, de las <paramref name="rows"/> de la tabla.</param>
    /// <param name="column">Su primera columna, de las <paramref name="columns"/> de la tabla.</param>
    /// <param name="span">Columnas que ocupa.</param>
    public TablePart PartOf(TableOptions look, int row, int rows, int column, int span, int columns)
    {
        var (head, foot) = (look.FirstRow ? 1 : 0, look.LastRow && rows > 1 ? 1 : 0);
        var (left, right) = (look.FirstColumn ? 1 : 0, look.LastColumn && columns > 1 ? 1 : 0);
        var end = column + span;
        var (first, last) = (row < head, row >= rows - foot);
        var (start, finish) = (column < left, end > columns - right);
        var part = Whole with { Borders = default };

        void Add(TableRegion region, bool inside, int top, int bottom, int from, int to)
        {
            if (inside && Parts.GetValueOrDefault(region) is { } own)
            {
                var b = own.Borders;
                part = (own with
                {
                    Borders = new BorderSet(
                        row <= top ? b.Top : b.InsideHorizontal, row >= bottom - 1 ? b.Bottom : b.InsideHorizontal,
                        column <= from ? b.Left : b.InsideVertical, end >= to ? b.Right : b.InsideVertical),
                }).Over(part);
            }
        }

        if (!look.PlainColumns && !start && !finish)
        {
            var band = (column - left) / Math.Max(ColumnBand, 1);
            var from = left + (band * Math.Max(ColumnBand, 1));
            Add(band % 2 == 0 ? TableRegion.OddColumns : TableRegion.EvenColumns, true, head, rows - foot, from, Math.Min(from + ColumnBand, columns - right));
        }

        if (!look.PlainRows && !first && !last)
        {
            var band = (row - head) / Math.Max(RowBand, 1);
            var top = head + (band * Math.Max(RowBand, 1));
            Add(band % 2 == 0 ? TableRegion.OddRows : TableRegion.EvenRows, true, top, Math.Min(top + RowBand, rows - foot), 0, columns);
        }

        Add(TableRegion.FirstColumn, start, 0, rows, 0, left);
        Add(TableRegion.LastColumn, finish, 0, rows, columns - right, columns);
        Add(TableRegion.FirstRow, first, 0, head, 0, columns);
        Add(TableRegion.LastRow, last, rows - foot, rows, 0, columns);
        Add(TableRegion.TopLeft, first && start, row, row + 1, column, end);
        Add(TableRegion.TopRight, first && finish, row, row + 1, column, end);
        Add(TableRegion.BottomLeft, last && start, row, row + 1, column, end);
        Add(TableRegion.BottomRight, last && finish, row, row + 1, column, end);
        return part;
    }
}
