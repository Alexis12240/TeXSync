using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Herramientas de tabla: las pestañas Diseño de tabla y Disposición de Word.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Celdas seleccionadas (la del cursor si no hay selección); <c>null</c> si el cursor no está en una tabla.</summary>
    public CellRange? CurrentCells => Caret is { } caret && SelectedImage is null ? Document.CellsBetween(Anchor ?? caret, caret) : null;

    /// <summary>El cursor está en una tabla.</summary>
    public bool InTable => CurrentCells is not null;

    /// <summary>
    /// Bloque de celdas seleccionado: el extremo fijo y el cursor están en celdas distintas de la misma tabla. Se copia,
    /// se vacía y se pega por celdas.
    /// </summary>
    public CellRange? SelectedCellBlock =>
        Anchor is { } anchor && Caret is { } caret && SelectedImage is null && Document.CellAt(anchor.Paragraph) is var (table, _, _)
        && Document.CellAt(caret.Paragraph) is var (other, _, _) && table == other
        && !anchor.Paragraph.Steps.AsSpan()[..(table.Steps.Length + 2)].SequenceEqual(caret.Paragraph.Steps.AsSpan()[..(table.Steps.Length + 2)])
            ? CurrentCells
            : null;

    /// <summary>Hay más de una celda seleccionada: se pueden combinar.</summary>
    public bool CanMergeCells => CurrentCells is { } range && !range.IsSingleCell((Table)Document.BlockAt(range.Table));

    /// <summary>
    /// Inserta una tabla de <paramref name="rows"/> × <paramref name="columns"/> en el cursor, del ancho de la
    /// columna de texto (o de la celda) donde está, como Insertar › Tabla.
    /// </summary>
    public void InsertTable(int rows, int columns)
    {
        var width = CaretLine() is (_, { } line) ? ToLength(line.BoxWidth) : Length.FromInches(6.5);
        Edit(null, (document, at) => document.InsertTable(at, rows, columns, width));
    }

    public void InsertRows(bool below) => ChangeTable((d, range) => d.InsertRows(range, below));

    public void InsertColumns(bool right) => ChangeTable((d, range) => d.InsertColumns(range, right));

    public void DeleteRows() => ChangeTable((d, range) => d.DeleteRows(range));

    public void DeleteColumns() => ChangeTable((d, range) => d.DeleteColumns(range));

    public void DeleteTable() => ChangeTable((d, range) => d.DeleteTable(range.Table));

    public void MergeCells() => ChangeTable((d, range) => d.MergeCells(range));

    /// <summary>Divide la celda del cursor en columnas y filas, como Dividir celdas.</summary>
    public void SplitCell(int columns, int rows)
    {
        if (Caret is { } caret && Document.CellAt(caret.Paragraph) is var (table, row, cell))
        {
            var (document, at) = Document.SplitCell(table, row, cell, columns, rows);
            Commit(null, document, at, null, null);
        }
    }

    /// <summary>Alinea el contenido de las celdas seleccionadas (los nueve botones de Alineación).</summary>
    public void AlignCells(CellAlignment vertical, ParagraphAlignment horizontal) =>
        ChangeCells(range => Document.AlignCells(range, vertical, horizontal));

    /// <summary>Color de fondo de las celdas seleccionadas; <c>null</c> lo quita (Sombreado › Sin color).</summary>
    public void ShadeCells(string? color) => ChangeCells(range => Document.ShadeCells(range, color));

    /// <summary>Bordes de las celdas seleccionadas.</summary>
    public void SetCellBorders(BorderPreset preset) => ChangeCells(range => Document.SetCellBorders(range, preset));

    /// <summary>Reparte por igual el ancho de las columnas (las seleccionadas, o todas).</summary>
    public void DistributeColumns() => ChangeCells(range => Document.DistributeColumns(range));

    /// <summary>Selecciona la tabla entera.</summary>
    public void SelectTable()
    {
        if (CurrentCells is not { } range)
        {
            return;
        }

        var table = (Table)Document.BlockAt(range.Table);
        var last = table.Rows.Length - 1;
        var lastCell = table.Rows[last].Cells.Length - 1;
        var end = Document.ContainerOf(new BlockPath([.. range.Table.Steps, last, lastCell, 0]));
        Anchor = new TextPosition(new BlockPath([.. range.Table.Steps, 0, 0, 0]), 0);
        Caret = Clamp(new TextPosition(new BlockPath([.. range.Table.Steps, last, lastCell, end.Length - 1]), int.MaxValue));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cajas de las celdas seleccionadas en una página, si la selección abarca más de una celda.</summary>
    private IEnumerable<Rect> CellBoxes(int page)
    {
        if (SelectedCellBlock is not { } range)
        {
            yield break;
        }

        var table = range.Table;

        var model = (Table)Document.BlockAt(table);
        var depth = table.Steps.Length;
        foreach (var cell in ItemsOf(page).OfType<CellPrimitive>())
        {
            if (cell.Path.Length != depth + 2 || !cell.Path.AsSpan()[..depth].SequenceEqual(table.Steps.AsSpan()))
            {
                continue;
            }

            var (r, c) = (cell.Path[depth], cell.Path[depth + 1]);
            var start = Editing.StartColumnOf(model.Rows[r], c);
            var end = start + Math.Max(model.Rows[r].Cells[c].GridSpan, 1) - 1;
            if (r >= range.FirstRow && r <= range.LastRow && end >= range.FirstColumn && start <= range.LastColumn)
            {
                yield return cell.Box;
            }
        }
    }

    /// <summary>Vacía el bloque de celdas seleccionado (Suprimir o Retroceso sobre él); <c>false</c> si no hay.</summary>
    private bool ClearCellBlock()
    {
        if (SelectedCellBlock is not { } range)
        {
            return false;
        }

        var (document, caret) = Document.ClearCells(range);
        Commit(null, document, caret, null, null);
        return true;
    }

    private void ChangeTable(Func<Document, CellRange, (Document Document, TextPosition Caret)> change)
    {
        if (CurrentCells is { } range)
        {
            var (document, caret) = change(Document, range);
            Commit(null, document, caret, null, null);
        }
    }

    /// <summary>Cambia el formato de las celdas sin mover el cursor ni la selección.</summary>
    private void ChangeCells(Func<CellRange, Document> change)
    {
        if (CurrentCells is { } range)
        {
            Commit(null, change(range), Caret, Anchor, null);
        }
    }
}
