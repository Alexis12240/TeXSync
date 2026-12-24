using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Qué partes de la tabla destaca un diseño, como las casillas de Opciones de estilo de tabla de Word.</summary>
public sealed record TableLook(bool HeaderRow = true, bool FirstColumn = false, bool LastRow = false, bool BandedRows = true, bool BandedColumns = false);

/// <summary>
/// Un diseño de la galería de estilos de tabla. Se aplica como formato de las celdas (relleno, bordes, negrita), así que
/// se ve igual en Word y en LaTeX sin depender de los estilos de tabla de cada programa.
/// </summary>
/// <param name="Name">Nombre en la galería.</param>
/// <param name="Lines">Bordes de la tabla.</param>
public sealed record TableDesign(string Name, BorderSet Lines)
{
    /// <summary>Relleno de la fila de encabezado; <c>null</c> sin relleno.</summary>
    public string? Header { get; init; }

    /// <summary>Color del texto del encabezado; <c>null</c> el automático.</summary>
    public string? HeaderText { get; init; }

    /// <summary>Relleno de las filas o columnas alternas; <c>null</c> sin bandas.</summary>
    public string? Band { get; init; }

    /// <summary>Raya bajo el encabezado y sobre la fila de totales, si las tablas no tienen líneas entre filas.</summary>
    public Border? Rule { get; init; }
}

/// <summary>La galería de estilos de tabla de TeXSync.</summary>
public static class TableDesigns
{
    private static Border Line(string color, double width = 0.5) => new(BorderStyle.Solid, width, color);

    private static BorderSet Grid(string color) => new(Line(color), Line(color), Line(color), Line(color), Line(color), Line(color));

    private static readonly Border None = new(BorderStyle.None, 0);

    private static BorderSet Rows(string color) => new(Line(color), Line(color), None, None, Line(color), None);

    public static ImmutableArray<TableDesign> All { get; } =
    [
        new("Cuadrícula", Grid("000000")),
        new("Cuadrícula clara", Grid("B7C3C0")) { Header = "E3ECEA", Band = "F4F7F6" },
        new("Verde azulado", Rows("B9D6D2")) { Header = "0F766E", HeaderText = "FFFFFF", Band = "E6F2F0" },
        new("Pizarra", Rows("C9CFCD")) { Header = "2E3533", HeaderText = "FFFFFF", Band = "EEF1F0" },
        new("Ámbar", Rows("EBCDA8")) { Header = "B45309", HeaderText = "FFFFFF", Band = "FDF3E7" },
        new("Índigo", Grid("C5CAE9")) { Header = "3949AB", HeaderText = "FFFFFF", Band = "ECEEF9" },
        new("Académica", new BorderSet(Line("000000", 1.5), Line("000000", 1.5), None, None, None, None)) { Rule = Line("000000", 0.75) },
        new("Sin bordes", new BorderSet(None, None, None, None, None, None)) { Band = "F1F3F2" },
    ];

    /// <summary>Los colores de texto que ponen los diseños: al cambiar de diseño se quitan de las celdas que ya no los llevan.</summary>
    internal static ImmutableHashSet<string> TextColors { get; } = [.. All.Select(d => d.HeaderText).OfType<string>()];
}

// Galería de estilos de tabla y tamaño de columnas y filas.
public static partial class Editing
{
    /// <summary>Ancho mínimo de una columna al arrastrar su borde.</summary>
    public static readonly Length MinColumnWidth = Length.FromPoints(12);

    /// <summary>
    /// Da a la tabla un diseño de la galería: bordes, relleno del encabezado y de las bandas, y negrita en el
    /// encabezado, la primera columna y la fila de totales, según <paramref name="look"/>.
    /// </summary>
    public static Document ApplyTableDesign(this Document document, BlockPath tablePath, TableDesign design, TableLook look)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(design);
        ArgumentNullException.ThrowIfNull(look);
        var table = (Table)document.BlockAt(tablePath);
        var last = table.Rows.Length - 1;
        var header = look.HeaderRow && table.Rows.Length > 1;
        var totals = look.LastRow && table.Rows.Length > (header ? 2 : 1);
        var rows = ImmutableArray.CreateBuilder<TableRow>(table.Rows.Length);
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var row = table.Rows[r];
            var cells = ImmutableArray.CreateBuilder<TableCell>(row.Cells.Length);
            for (var c = 0; c < row.Cells.Length; c++)
            {
                var column = StartColumn(row, c);
                var isHeader = header && r == 0;
                var isTotal = totals && r == last;
                var isFirst = look.FirstColumn && column == 0;
                var body = r - (header ? 1 : 0);
                string? fill = isHeader ? design.Header
                    : isTotal ? null
                    : look.BandedRows && body % 2 == 0 ? design.Band
                    : look.BandedColumns && column % 2 == (look.FirstColumn ? 1 : 0) ? design.Band
                    : null;
                var borders = default(BorderSet);
                if (design.Rule is { } rule)
                {
                    borders = isHeader ? borders with { Bottom = rule } : isTotal ? borders with { Top = rule } : borders;
                }

                var cell = row.Cells[c] with { Shading = fill, Borders = borders };

                // Solo se toca el texto de las celdas que un diseño puede destacar, para no quitar negritas del cuerpo.
                if (r == 0 || r == last || column == 0)
                {
                    var bold = isHeader || isTotal || isFirst;
                    var color = isHeader ? design.HeaderText : null;
                    cell = cell with { Blocks = [.. cell.Blocks.Select(b => b is Paragraph p ? Emphasize(p, bold, color) : b)] };
                }

                cells.Add(cell);
            }

            rows.Add(row with { Cells = cells.MoveToImmutable() });
        }

        return document.ReplaceAt(tablePath, table with { Borders = design.Lines, Rows = rows.MoveToImmutable() });
    }

    private static Paragraph Emphasize(Paragraph paragraph, bool bold, string? color)
    {
        RunFormat Change(RunFormat format) => format with
        {
            Bold = bold,
            Color = color ?? (format.Color is { } current && TableDesigns.TextColors.Contains(current) ? null : format.Color),
        };

        return paragraph with { Inlines = [.. paragraph.Inlines.Select(i => i is TextRun run ? run with { Format = Change(run.Format) } : i)] };
    }

    /// <summary>
    /// Mueve el borde derecho de la columna <paramref name="column"/>: cambia su ancho y, si hay una columna a su derecha,
    /// esta cede o gana lo mismo, para que la tabla siga igual de ancha, como al arrastrar el borde en Word.
    /// </summary>
    public static Document SetColumnWidth(this Document document, BlockPath tablePath, int column, Length width)
    {
        ArgumentNullException.ThrowIfNull(document);
        var table = (Table)document.BlockAt(tablePath);
        var grid = Grid(table);
        if (column < 0 || column >= grid.Length)
        {
            return document;
        }

        var wanted = Math.Max(width.Emu, MinColumnWidth.Emu);
        if (column + 1 < grid.Length)
        {
            var pair = grid[column].Emu + grid[column + 1].Emu;
            wanted = Math.Min(wanted, pair - MinColumnWidth.Emu);
            grid = grid.SetItem(column + 1, new Length(pair - wanted));
        }

        grid = grid.SetItem(column, new Length(wanted));
        return document.ReplaceAt(tablePath, table with { Grid = grid });
    }

    /// <summary>Alto mínimo de una fila; cero para que crezca solo con su contenido.</summary>
    public static Document SetRowHeight(this Document document, BlockPath tablePath, int row, Length height)
    {
        ArgumentNullException.ThrowIfNull(document);
        var table = (Table)document.BlockAt(tablePath);
        if (row < 0 || row >= table.Rows.Length)
        {
            return document;
        }

        return document.ReplaceAt(tablePath, table.ReplaceRow(row, table.Rows[row] with { MinHeight = new Length(Math.Max(height.Emu, 0)) }));
    }
}
