using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Celdas seleccionadas de una tabla: filas <see cref="FirstRow"/> a <see cref="LastRow"/> y columnas de la
/// rejilla <see cref="FirstColumn"/> a <see cref="LastColumn"/>, ambas incluidas.
/// </summary>
public readonly record struct CellRange(BlockPath Table, int FirstRow, int LastRow, int FirstColumn, int LastColumn)
{
    public bool IsSingleCell(Table table) =>
        FirstRow == LastRow && Editing.CellIndexAt(table.Rows[FirstRow], FirstColumn) is var cell and >= 0
        && Editing.StartColumn(table.Rows[FirstRow], cell) == FirstColumn
        && Editing.StartColumn(table.Rows[FirstRow], cell) + Math.Max(table.Rows[FirstRow].Cells[cell].GridSpan, 1) - 1 == LastColumn;
}

/// <summary>Bordes que pone el botón Bordes de Word sobre las celdas seleccionadas.</summary>
public enum BorderPreset
{
    All,
    None,
    Outside,
    Inside,
    Top,
    Bottom,
    Left,
    Right,
    InsideHorizontal,
    InsideVertical,
}

/// <summary>Edición de tablas, como las pestañas Disposición y Diseño de tabla de Word.</summary>
public static partial class Editing
{
    /// <summary>Borde normal de Word: línea continua de ½ punto, color automático.</summary>
    public static readonly Border DefaultBorder = new(BorderStyle.Solid, 0.5);

    /// <summary>La tabla más interior que contiene la ruta, con la fila y la celda; <c>null</c> si no está en una tabla.</summary>
    public static (BlockPath Table, int Row, int Cell)? CellAt(this Document document, BlockPath path)
    {
        var steps = path.Steps;
        (BlockPath, int, int)? found = null;
        for (var at = 0; steps.Length - at > 1; at += 3)
        {
            var container = new BlockPath(steps[..(at + 1)]);
            if (document.BlockAt(container) is Table)
            {
                found = (container, steps[at + 1], steps[at + 2]);
            }
        }

        return found;
    }

    /// <summary>
    /// Celdas entre dos posiciones de la misma tabla (la del cursor si están en tablas distintas), ampliadas para
    /// abarcar enteras las celdas combinadas que tocan, como la selección de Word.
    /// </summary>
    public static CellRange? CellsBetween(this Document document, TextPosition anchor, TextPosition caret)
    {
        if (document.CellAt(caret.Paragraph) is not var (table, row, cell))
        {
            return null;
        }

        var (otherRow, otherCell) = (row, cell);
        if (document.CellAt(anchor.Paragraph) is var (anchorTable, r, c) && anchorTable == table)
        {
            (otherRow, otherCell) = (r, c);
        }
        else if (anchor.Paragraph.Steps.Length > table.Steps.Length && anchor.Paragraph.Steps.AsSpan()[..table.Steps.Length].SequenceEqual(table.Steps.AsSpan()))
        {
            (otherRow, otherCell) = (anchor.Paragraph.Steps[table.Steps.Length], anchor.Paragraph.Steps[table.Steps.Length + 1]);
        }

        var model = (Table)document.BlockAt(table);
        var (first, last) = (Math.Min(row, otherRow), Math.Max(row, otherRow));
        var (a, b) = (StartColumn(model.Rows[row], cell), StartColumn(model.Rows[otherRow], otherCell));
        var left = Math.Min(a, b);
        var right = Math.Max(a + Span(model.Rows[row].Cells[cell]), b + Span(model.Rows[otherRow].Cells[otherCell])) - 1;

        // Se amplía hasta que ninguna celda quede cortada: por columnas y por combinaciones verticales.
        for (var changed = true; changed;)
        {
            changed = false;
            for (var rr = first; rr <= last; rr++)
            {
                var start = 0;
                foreach (var each in model.Rows[rr].Cells)
                {
                    var end = start + Span(each) - 1;
                    if (end >= left && start <= right && (start < left || end > right))
                    {
                        (left, right, changed) = (Math.Min(left, start), Math.Max(right, end), true);
                    }

                    if (end >= left && start <= right)
                    {
                        if (each.Merge == VerticalMerge.Continue && rr == first && first > 0)
                        {
                            (first, changed) = (first - 1, true);
                        }

                        if (rr == last && last + 1 < model.Rows.Length && CellIndexAt(model.Rows[last + 1], start) is var below and >= 0
                            && model.Rows[last + 1].Cells[below].Merge == VerticalMerge.Continue)
                        {
                            (last, changed) = (last + 1, true);
                        }
                    }

                    start = end + 1;
                }
            }
        }

        return new CellRange(table, first, last, left, right);
    }

    /// <summary>
    /// Inserta una tabla vacía de <paramref name="rows"/> × <paramref name="columns"/> en el cursor, con bordes
    /// sencillos y columnas iguales que llenan <paramref name="width"/>, como Insertar › Tabla. Un párrafo con texto
    /// se parte; el cursor queda en la primera celda.
    /// </summary>
    public static (Document Document, TextPosition Caret) InsertTable(this Document document, TextPosition at, int rows, int columns, Length width)
    {
        rows = Math.Clamp(rows, 1, 63);
        columns = Math.Clamp(columns, 1, 63);
        var border = DefaultBorder;
        var row = new TableRow([.. Enumerable.Range(0, columns).Select(_ => new TableCell([new Paragraph(null, [])]))]);
        var table = new Table(null, [.. Enumerable.Repeat(new Length(width.Emu / columns), columns)], new BorderSet(border, border, border, border, border, border), [.. Enumerable.Repeat(row, rows)]);

        var paragraph = document.ParagraphAt(at.Paragraph);
        var length = paragraph.PlainText.Length;
        BlockPath place;
        if (at.Offset == 0)
        {
            place = at.Paragraph; // Delante del párrafo, que queda debajo de la tabla.
        }
        else if (at.Offset >= length && paragraph.Section is null && at.Paragraph.Index + 1 < document.ContainerOf(at.Paragraph).Length)
        {
            place = at.Paragraph.WithIndex(at.Paragraph.Index + 1);
        }
        else
        {
            (document, var split) = document.SplitParagraph(at);
            place = split.Paragraph;
        }

        document = document.UpdateContainer(place, blocks => blocks.Insert(place.Index, table));
        return (document, new TextPosition(new BlockPath([.. place.Steps, 0, 0, 0]), 0));
    }

    /// <summary>Vacía las celdas seleccionadas sin quitarlas, como Suprimir sobre celdas en Word; el cursor va a la primera.</summary>
    public static (Document Document, TextPosition Caret) ClearCells(this Document document, CellRange range)
    {
        document = document.ChangeCells(range, (cell, _) => cell.Merge == VerticalMerge.Continue ? cell : Blank(cell));
        return (document, CaretIn(range.Table, (Table)document.BlockAt(range.Table), range.FirstRow, range.FirstColumn));
    }

    /// <summary>Inserta tantas filas como hay seleccionadas, encima o debajo, con el formato de la fila vecina.</summary>
    public static (Document Document, TextPosition Caret) InsertRows(this Document document, CellRange range, bool below)
    {
        var table = (Table)document.BlockAt(range.Table);
        var template = table.Rows[below ? range.LastRow : range.FirstRow];
        var next = below && range.LastRow + 1 < table.Rows.Length ? table.Rows[range.LastRow + 1] : null;
        var cells = ImmutableArray.CreateBuilder<TableCell>();
        var start = 0;
        foreach (var cell in template.Cells)
        {
            // Dentro de una combinación vertical, la fila nueva la continúa.
            var inside = below
                ? next is not null && CellIndexAt(next, start) is var n and >= 0 && next.Cells[n].Merge == VerticalMerge.Continue
                : cell.Merge == VerticalMerge.Continue;
            cells.Add(Blank(cell) with { Merge = inside ? VerticalMerge.Continue : VerticalMerge.None });
            start += Span(cell);
        }

        var count = range.LastRow - range.FirstRow + 1;
        var row = template with { Cells = cells.ToImmutable() };
        var at = below ? range.LastRow + 1 : range.FirstRow;
        table = table with { Rows = table.Rows.InsertRange(at, Enumerable.Repeat(row, count)) };
        return (document.ReplaceAt(range.Table, table), CaretIn(range.Table, table, at, range.FirstColumn));
    }

    /// <summary>Elimina las filas seleccionadas; si eran todas, la tabla entera.</summary>
    public static (Document Document, TextPosition Caret) DeleteRows(this Document document, CellRange range)
    {
        var table = (Table)document.BlockAt(range.Table);
        var count = range.LastRow - range.FirstRow + 1;
        if (count >= table.Rows.Length)
        {
            return document.DeleteTable(range.Table);
        }

        var rows = table.Rows.RemoveRange(range.FirstRow, count);
        if (range.FirstRow < rows.Length)
        {
            // Una combinación vertical que empezaba en las filas borradas empieza ahora en la siguiente.
            var after = rows[range.FirstRow];
            var start = 0;
            var cells = after.Cells.ToBuilder();
            for (var i = 0; i < cells.Count; i++)
            {
                var above = range.FirstRow > 0 ? CellIndexAt(rows[range.FirstRow - 1], start) : -1;
                if (cells[i].Merge == VerticalMerge.Continue && (above < 0 || rows[range.FirstRow - 1].Cells[above].Merge == VerticalMerge.None))
                {
                    cells[i] = cells[i] with { Merge = VerticalMerge.Restart };
                }

                start += Span(cells[i]);
            }

            rows = rows.SetItem(range.FirstRow, after with { Cells = cells.ToImmutable() });
        }

        table = table with { Rows = rows };
        return (document.ReplaceAt(range.Table, table), CaretIn(range.Table, table, Math.Min(range.FirstRow, rows.Length - 1), range.FirstColumn));
    }

    /// <summary>
    /// Inserta tantas columnas como hay seleccionadas, a la izquierda o a la derecha, con el formato de la vecina.
    /// La tabla conserva su ancho: las columnas se estrechan para dejarles sitio.
    /// </summary>
    public static (Document Document, TextPosition Caret) InsertColumns(this Document document, CellRange range, bool right)
    {
        var table = (Table)document.BlockAt(range.Table);
        var count = range.LastColumn - range.FirstColumn + 1;
        var boundary = right ? range.LastColumn + 1 : range.FirstColumn;
        var reference = right ? range.LastColumn : range.FirstColumn;
        var grid = Grid(table);
        var widths = grid.Skip(range.FirstColumn).Take(count).ToList();
        var total = grid.Sum(g => g.Emu);
        var inserted = grid.InsertRange(Math.Min(boundary, grid.Length), widths);
        var scale = total / (double)Math.Max(inserted.Sum(g => g.Emu), 1);
        inserted = [.. inserted.Select(g => new Length((long)Math.Round(g.Emu * scale)))];

        var rows = table.Rows.Select(row =>
        {
            var cells = row.Cells.ToBuilder();
            var start = 0;
            for (var i = 0; i < cells.Count; i++)
            {
                var end = start + Span(cells[i]);
                if (start < boundary && boundary < end)
                {
                    cells[i] = cells[i] with { GridSpan = Span(cells[i]) + count }; // La celda que cruza el borde se ensancha.
                    return row with { Cells = cells.ToImmutable() };
                }

                if (start == boundary || (end == boundary && i == cells.Count - 1))
                {
                    var neighbour = CellIndexAt(row, reference) is var n and >= 0 ? row.Cells[n] : cells[i];
                    var blank = Blank(neighbour) with { GridSpan = 1, Merge = VerticalMerge.None };
                    cells.InsertRange(start == boundary ? i : i + 1, Enumerable.Repeat(blank, count));
                    return row with { Cells = cells.ToImmutable() };
                }

                start = end;
            }

            return row;
        });

        table = table with { Grid = inserted, Rows = [.. rows] };
        return (document.ReplaceAt(range.Table, table), CaretIn(range.Table, table, range.FirstRow, boundary));
    }

    /// <summary>Elimina las columnas seleccionadas; si eran todas, la tabla entera.</summary>
    public static (Document Document, TextPosition Caret) DeleteColumns(this Document document, CellRange range)
    {
        var table = (Table)document.BlockAt(range.Table);
        var grid = Grid(table);
        var count = range.LastColumn - range.FirstColumn + 1;
        if (count >= grid.Length)
        {
            return document.DeleteTable(range.Table);
        }

        var rows = ImmutableArray.CreateBuilder<TableRow>();
        foreach (var row in table.Rows)
        {
            var cells = ImmutableArray.CreateBuilder<TableCell>();
            var start = 0;
            foreach (var cell in row.Cells)
            {
                var end = start + Span(cell) - 1;
                var overlap = Math.Max(0, Math.Min(end, range.LastColumn) - Math.Max(start, range.FirstColumn) + 1);
                if (Span(cell) - overlap > 0)
                {
                    cells.Add(overlap > 0 ? cell with { GridSpan = Span(cell) - overlap } : cell);
                }

                start = end + 1;
            }

            if (cells.Count > 0)
            {
                rows.Add(row with { Cells = cells.ToImmutable() });
            }
        }

        if (rows.Count == 0)
        {
            return document.DeleteTable(range.Table);
        }

        table = table with { Grid = grid.RemoveRange(range.FirstColumn, Math.Min(count, grid.Length - range.FirstColumn)), Rows = rows.ToImmutable() };
        return (document.ReplaceAt(range.Table, table), CaretIn(range.Table, table, range.FirstRow, Math.Max(range.FirstColumn - 1, 0)));
    }

    /// <summary>Elimina la tabla; el cursor pasa al bloque que la seguía.</summary>
    public static (Document Document, TextPosition Caret) DeleteTable(this Document document, BlockPath table)
    {
        var container = document.ContainerOf(table);
        if (container.Length == 1)
        {
            // Un contenedor no puede quedar vacío: queda un párrafo en su lugar.
            document = document.ReplaceAt(table, new Paragraph(null, []));
            return (document, new TextPosition(table, 0));
        }

        document = document.UpdateContainer(table, blocks => blocks.RemoveAt(table.Index));
        var index = Math.Min(table.Index, container.Length - 2);
        var caret = Paragraphs(document.ContainerOf(table), [.. table.Steps[..^1]]).FirstOrDefault(p => p.Steps[table.Steps.Length - 1] >= index)
            ?? Paragraphs(document.ContainerOf(table), [.. table.Steps[..^1]]).Last();
        return (document, new TextPosition(caret, 0));
    }

    /// <summary>
    /// Combina las celdas seleccionadas en una, como Combinar celdas de Word: su texto se junta, por párrafos, en la
    /// primera. Varias filas quedan como combinación vertical.
    /// </summary>
    public static (Document Document, TextPosition Caret) MergeCells(this Document document, CellRange range)
    {
        var table = (Table)document.BlockAt(range.Table);
        if (range.IsSingleCell(table))
        {
            return (document, CaretIn(range.Table, table, range.FirstRow, range.FirstColumn));
        }

        var span = range.LastColumn - range.FirstColumn + 1;
        var content = new List<Block>();
        for (var r = range.FirstRow; r <= range.LastRow; r++)
        {
            foreach (var cell in CellsIn(table.Rows[r], range))
            {
                if (cell.Merge != VerticalMerge.Continue && !cell.Blocks.All(b => b is Paragraph { PlainText.Length: 0 }))
                {
                    content.AddRange(cell.Blocks);
                }
            }
        }

        var rows = table.Rows.ToBuilder();
        for (var r = range.FirstRow; r <= range.LastRow; r++)
        {
            var row = rows[r];
            var cells = CellsIn(row, range).ToList();
            if (cells.Count == 0)
            {
                continue;
            }

            var first = row.Cells.IndexOf(cells[0]);
            var top = r == range.FirstRow;
            var merged = cells[0] with
            {
                GridSpan = span,
                Merge = range.FirstRow == range.LastRow ? VerticalMerge.None : top ? VerticalMerge.Restart : VerticalMerge.Continue,
                Blocks = top ? (content.Count > 0 ? [.. content] : cells[0].Blocks) : Blank(cells[0]).Blocks,
            };
            rows[r] = row with { Cells = row.Cells.RemoveRange(first, cells.Count).Insert(first, merged) };
        }

        table = table with { Rows = rows.ToImmutable() };
        return (document.ReplaceAt(range.Table, table), CaretIn(range.Table, table, range.FirstRow, range.FirstColumn));
    }

    /// <summary>
    /// Divide la celda del cursor en <paramref name="columns"/> × <paramref name="rows"/>, como Dividir celdas de
    /// Word. Una celda combinada en vertical primero se separa en las suyas.
    /// </summary>
    public static (Document Document, TextPosition Caret) SplitCell(this Document document, BlockPath tablePath, int row, int cellIndex, int columns, int rows)
    {
        columns = Math.Clamp(columns, 1, 63);
        rows = Math.Clamp(rows, 1, 63);
        var table = (Table)document.BlockAt(tablePath);
        var cell = table.Rows[row].Cells[cellIndex];
        var start = StartColumn(table.Rows[row], cellIndex);
        var span = Span(cell);

        // Deshace la combinación vertical: cada fila recupera su celda.
        if (cell.Merge == VerticalMerge.Restart)
        {
            var list = table.Rows.ToBuilder();
            list[row] = list[row].ReplaceCell(cellIndex, cell with { Merge = VerticalMerge.None });
            for (var r = row + 1; r < list.Count && CellIndexAt(list[r], start) is var c and >= 0 && list[r].Cells[c].Merge == VerticalMerge.Continue; r++)
            {
                list[r] = list[r].ReplaceCell(c, list[r].Cells[c] with { Merge = VerticalMerge.None });
            }

            table = table with { Rows = list.ToImmutable() };
            cell = table.Rows[row].Cells[cellIndex];
            rows = 1;
        }

        // Si faltan columnas en la rejilla, la última de la celda se parte y las demás filas la abarcan entera.
        if (columns > span)
        {
            var extra = columns - span;
            var grid = Grid(table);
            var column = start + span - 1;
            var piece = new Length(grid[column].Emu / (extra + 1));
            grid = grid.SetItem(column, piece).InsertRange(column + 1, Enumerable.Repeat(piece, extra));
            table = table with
            {
                Grid = grid,
                Rows = [.. table.Rows.Select((each, r) =>
                {
                    var index = CellIndexAt(each, column);
                    return index < 0 || (r == row && index == cellIndex) ? each : each.ReplaceCell(index, each.Cells[index] with { GridSpan = Span(each.Cells[index]) + extra });
                })],
            };
            span = columns;
            cell = cell with { GridSpan = span };
        }

        // La celda se reparte en columnas, lo más iguales posible; la primera conserva el contenido.
        var parts = Enumerable.Range(0, columns).Select(k => (span / columns) + (k < span % columns ? 1 : 0))
            .Select((width, k) => (k == 0 ? cell : Blank(cell)) with { GridSpan = width }).ToList();
        var target = table.Rows[row];
        table = table.ReplaceRow(row, target with { Cells = target.Cells.RemoveAt(cellIndex).InsertRange(cellIndex, parts) });

        if (rows > 1)
        {
            // Las filas nuevas llevan celdas propias bajo la dividida; el resto de la fila se combina en vertical.
            var original = table.Rows[row];
            var newRow = original with
            {
                Cells = [.. original.Cells.Select((each, k) => k >= cellIndex && k < cellIndex + columns
                    ? Blank(each) with { Merge = VerticalMerge.None }
                    : Blank(each) with { Merge = VerticalMerge.Continue })],
            };
            table = table.ReplaceRow(row, original with
            {
                Cells = [.. original.Cells.Select((each, k) => k >= cellIndex && k < cellIndex + columns || each.Merge != VerticalMerge.None
                    ? each
                    : each with { Merge = VerticalMerge.Restart })],
            });
            table = table with { Rows = table.Rows.InsertRange(row + 1, Enumerable.Repeat(newRow, rows - 1)) };
        }

        return (document.ReplaceAt(tablePath, table), CaretIn(tablePath, table, row, start));
    }

    /// <summary>Alineación del contenido de las celdas: vertical en la celda y horizontal en sus párrafos.</summary>
    public static Document AlignCells(this Document document, CellRange range, CellAlignment vertical, ParagraphAlignment horizontal) =>
        document.ChangeCells(range, (cell, _) => cell with
        {
            VerticalAlignment = vertical,
            Blocks = [.. cell.Blocks.Select(b => b is Paragraph p ? p with { Alignment = horizontal } : b)],
        });

    /// <summary>Color de fondo de las celdas; <c>null</c> lo quita.</summary>
    public static Document ShadeCells(this Document document, CellRange range, string? color) =>
        document.ChangeCells(range, (cell, _) => cell with { Shading = color });

    /// <summary>Bordes de las celdas, como el botón Bordes: los exteriores son los del contorno de la selección.</summary>
    public static Document SetCellBorders(this Document document, CellRange range, BorderPreset preset, Border? border = null)
    {
        var line = border ?? DefaultBorder;
        var none = new Border(BorderStyle.None, 0);
        return document.ChangeCells(range, (cell, edges) =>
        {
            var b = cell.Borders;
            Border? Pick(Border? current, bool outer, BorderPreset side, bool inside) => preset switch
            {
                BorderPreset.All => line,
                BorderPreset.None => none,
                BorderPreset.Outside => outer ? line : current,
                BorderPreset.Inside => outer ? current : line,
                _ when preset == side => outer ? line : current,
                BorderPreset.InsideHorizontal or BorderPreset.InsideVertical when inside => outer ? current : line,
                _ => current,
            };
            var horizontal = preset == BorderPreset.InsideHorizontal;
            var vertical = preset == BorderPreset.InsideVertical;
            return cell with
            {
                Borders = b with
                {
                    Top = Pick(b.Top, edges.Top, BorderPreset.Top, horizontal),
                    Bottom = Pick(b.Bottom, edges.Bottom, BorderPreset.Bottom, horizontal),
                    Left = Pick(b.Left, edges.Left, BorderPreset.Left, vertical),
                    Right = Pick(b.Right, edges.Right, BorderPreset.Right, vertical),
                },
            };
        });
    }

    /// <summary>Reparte por igual el ancho de las columnas seleccionadas (Distribuir columnas).</summary>
    public static Document DistributeColumns(this Document document, CellRange range)
    {
        var table = (Table)document.BlockAt(range.Table);
        var grid = Grid(table);
        var (first, last) = (range.FirstColumn, Math.Min(range.LastColumn, grid.Length - 1));
        if (first == last)
        {
            (first, last) = (0, grid.Length - 1);
        }

        var count = last - first + 1;
        var width = new Length(grid.Skip(first).Take(count).Sum(g => g.Emu) / count);
        for (var c = first; c <= last; c++)
        {
            grid = grid.SetItem(c, width);
        }

        return document.ReplaceAt(range.Table, table with { Grid = grid });
    }

    /// <summary>Da a la tabla los anchos de columna de <paramref name="widths"/>.</summary>
    public static Document SetColumnWidths(this Document document, BlockPath table, ImmutableArray<Length> widths) =>
        document.ReplaceAt(table, (Table)document.BlockAt(table) with { Grid = widths });

    /// <summary>El mismo alto mínimo para las filas de <paramref name="first"/> a <paramref name="last"/> (Distribuir filas).</summary>
    public static Document SetRowHeights(this Document document, BlockPath tablePath, int first, int last, Length height)
    {
        var table = (Table)document.BlockAt(tablePath);
        return document.ReplaceAt(tablePath, table with
        {
            Rows = [.. table.Rows.Select((row, r) => r < first || r > last || row.MinHeight == height ? row : row with { MinHeight = height, FixedHeight = false })],
        });
    }

    /// <summary>Columna de la rejilla donde empieza la celda <paramref name="cell"/> de la fila.</summary>
    public static int StartColumnOf(TableRow row, int cell) => StartColumn(row, cell);

    internal static int StartColumn(TableRow row, int cell)
    {
        var start = 0;
        for (var i = 0; i < cell && i < row.Cells.Length; i++)
        {
            start += Span(row.Cells[i]);
        }

        return start;
    }

    /// <summary>Índice de la celda de la fila que cubre la columna de la rejilla; -1 si la fila no llega.</summary>
    internal static int CellIndexAt(TableRow row, int column)
    {
        var start = 0;
        for (var i = 0; i < row.Cells.Length; i++)
        {
            start += Span(row.Cells[i]);
            if (column < start)
            {
                return i;
            }
        }

        return -1;
    }

    private static int Span(TableCell cell) => Math.Max(cell.GridSpan, 1);

    /// <summary>Rejilla con tantas columnas como abarca la fila más ancha (las que faltan, con el ancho medio).</summary>
    private static ImmutableArray<Length> Grid(Table table)
    {
        var count = table.Rows.Select(r => r.Cells.Sum(Span)).DefaultIfEmpty(1).Max();
        var grid = table.Grid;
        if (grid.Length >= count)
        {
            return grid;
        }

        var average = grid.IsEmpty ? Length.FromInches(1) : new Length((long)grid.Average(g => g.Emu));
        return grid.AddRange(Enumerable.Repeat(average, count - grid.Length));
    }

    /// <summary>Celdas de la fila dentro de las columnas de la selección.</summary>
    private static IEnumerable<TableCell> CellsIn(TableRow row, CellRange range)
    {
        var start = 0;
        foreach (var cell in row.Cells)
        {
            var end = start + Span(cell) - 1;
            if (end >= range.FirstColumn && start <= range.LastColumn)
            {
                yield return cell;
            }

            start = end + 1;
        }
    }

    /// <summary>Cambia cada celda de la selección; recibe también en qué bordes del contorno está.</summary>
    private static Document ChangeCells(this Document document, CellRange range, Func<TableCell, (bool Top, bool Bottom, bool Left, bool Right), TableCell> change)
    {
        var table = (Table)document.BlockAt(range.Table);
        var rows = table.Rows.ToBuilder();
        for (var r = range.FirstRow; r <= range.LastRow && r < rows.Count; r++)
        {
            var cells = rows[r].Cells.ToBuilder();
            var start = 0;
            for (var i = 0; i < cells.Count; i++)
            {
                var end = start + Span(cells[i]) - 1;
                if (end >= range.FirstColumn && start <= range.LastColumn)
                {
                    cells[i] = change(cells[i], (r == range.FirstRow, r == range.LastRow, start == range.FirstColumn, end == range.LastColumn));
                }

                start = end + 1;
            }

            rows[r] = rows[r] with { Cells = cells.ToImmutable() };
        }

        return document.ReplaceAt(range.Table, table with { Rows = rows.ToImmutable() });
    }

    /// <summary>Copia vacía de una celda: su formato y un párrafo vacío con el del primero.</summary>
    private static TableCell Blank(TableCell cell)
    {
        var paragraph = cell.Blocks.OfType<Paragraph>().FirstOrDefault() is { } p ? p with { Inlines = [], Section = null } : new Paragraph(null, []);
        return cell with { Blocks = [paragraph] };
    }

    /// <summary>Cursor al principio de la celda de la fila que cubre la columna (o la última de la fila).</summary>
    private static TextPosition CaretIn(BlockPath tablePath, Table table, int row, int column)
    {
        row = Math.Clamp(row, 0, table.Rows.Length - 1);
        var cells = table.Rows[row].Cells;
        var cell = CellIndexAt(table.Rows[row], column) is var c and >= 0 ? c : cells.Length - 1;
        var blocks = cells[cell].Blocks;
        var index = Math.Max(blocks.IndexOf(blocks.FirstOrDefault(b => b is Paragraph) ?? blocks[0]), 0);
        var paragraph = Paragraphs(blocks, [.. tablePath.Steps, row, cell]).FirstOrDefault() ?? new BlockPath([.. tablePath.Steps, row, cell, index]);
        return new TextPosition(paragraph, 0);
    }
}
