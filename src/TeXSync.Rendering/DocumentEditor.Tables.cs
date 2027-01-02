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

    /// <summary>La tabla del cursor repite su primera fila arriba de cada página.</summary>
    public bool HeaderRowsRepeated => CurrentCells is { } range && ((Table)Document.BlockAt(range.Table)).Rows[0].RepeatHeader;

    /// <summary>Repetir filas de título: marca o desmarca las filas desde la primera hasta la de la selección.</summary>
    public void ToggleHeaderRows() => ChangeCells(range => Document.SetHeaderRows(range, !HeaderRowsRepeated));

    /// <summary>Textos de la primera fila de la tabla del cursor, para elegir la columna por la que ordenar.</summary>
    public IReadOnlyList<string> SortColumns => CurrentCells is { } range && (Table)Document.BlockAt(range.Table) is var table && Editing.CanSort(table)
        ? [.. Enumerable.Range(0, table.Rows[0].Cells.Sum(c => Math.Max(c.GridSpan, 1))).Select(c => table.Rows[0].Cells.ElementAtOrDefault(Editing.CellIndexOf(table.Rows[0], c))?.PlainText.Trim() ?? string.Empty)]
        : [];

    /// <summary>Ordena las filas de la tabla del cursor por una columna de la rejilla.</summary>
    public void SortTable(int column, bool descending, bool header, System.Globalization.CultureInfo culture)
    {
        if (CurrentCells is { } range)
        {
            Commit(null, Document.SortTable(range.Table, column, descending, header, culture), Caret, Anchor, null);
        }
    }

    /// <summary>Resultado que tendría una fórmula en la celda del cursor; <c>null</c> fuera de una tabla.</summary>
    public string? FormulaPreview(TableFunction function, TableDirection direction, string? picture, System.Globalization.CultureInfo culture) =>
        CurrentCells is { } range && Caret is { } caret && Document.CellAt(caret.Paragraph) is var (path, row, cell)
            ? Editing.EvaluateFormula((Table)Document.BlockAt(path), row, Editing.StartColumnOf(((Table)Document.BlockAt(path)).Rows[row], cell), function, direction, picture, culture)
            : null;

    /// <summary>Fórmula: pone en el cursor el campo de Word con su resultado (se recalcula con F9 en Word).</summary>
    public void InsertFormula(TableFunction function, TableDirection direction, string? picture, System.Globalization.CultureInfo culture)
    {
        if (FormulaPreview(function, direction, picture, culture) is { } result)
        {
            Edit(null, (document, at) => document.InsertInline(at, new TextRun(result, document.FormatAt(at)) { Field = Editing.FormulaField(function, direction, picture) }));
        }
    }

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

    public void InsertColumns(bool right) => ChangeTable((d, range) => Settled(d, range.Table).InsertColumns(range, right));

    public void DeleteRows() => ChangeTable((d, range) => d.DeleteRows(range));

    public void DeleteColumns() => ChangeTable((d, range) => Settled(d, range.Table).DeleteColumns(range));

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
    public void DistributeColumns() => ChangeCells(range => Settled(Document, range.Table).DistributeColumns(range));

    /// <summary>Cada columna, del ancho de lo que lleva escrito, sin pasar entre todas del sitio que hay.</summary>
    public void FitColumnsToContent() => ChangeCells(range =>
        WithWidths(Document, range.Table, PageLayout.FitToContent(Document, (Table)Document.BlockAt(range.Table), RoomFor(range.Table), _cache)));

    /// <summary>La tabla ocupa todo el ancho del texto (o de la celda en la que está); sus columnas guardan la proporción.</summary>
    public void FitColumnsToPage() => ChangeCells(range =>
    {
        var document = Settled(Document, range.Table);
        var grid = ((Table)document.BlockAt(range.Table)).Grid;
        var total = grid.Sum(Units.Dip);
        return total <= 0 ? Document : WithWidths(document, range.Table, [.. grid.Select(c => Units.Dip(c) * RoomFor(range.Table) / total)]);
    });

    /// <summary>
    /// El mismo alto para las filas seleccionadas, o para todas: el que tienen de media, o el de la más alta si su contenido no cabe en menos.
    /// </summary>
    public void DistributeRows() => ChangeCells(range =>
    {
        var table = (Table)Document.BlockAt(range.Table);
        var (first, last) = range.FirstRow == range.LastRow ? (0, table.Rows.Length - 1) : (range.FirstRow, range.LastRow);
        var seen = CellsOf(range.Table).Where(c => c.Path[^2] < table.Rows.Length && c.Path[^1] < table.Rows[c.Path[^2]].Cells.Length && table.Rows[c.Path[^2]].Cells[c.Path[^1]].Merge == VerticalMerge.None)
            .GroupBy(c => c.Path[^2]).ToDictionary(g => g.Key, g => g.Max(c => c.Box.Height - c.Air));
        var (sum, least) = (0d, 0d);
        for (var r = first; r <= last; r++)
        {
            var asked = Units.Dip(table.Rows[r].MinHeight);
            var height = seen.GetValueOrDefault(r, asked);
            sum += height;
            least = height > asked + 0.5 && !table.Rows[r].FixedHeight ? Math.Max(least, height) : least;
        }

        return Document.SetRowHeights(range.Table, first, last, ToLength(Math.Max(sum / (last - first + 1), least)));
    });

    private static Document WithWidths(Document document, BlockPath table, double[] widths) => document.SetColumnWidths(table, [.. widths.Select(ToLength)]);

    /// <summary>Las celdas de una tabla tal como se ven, en todas sus páginas.</summary>
    private IEnumerable<CellPrimitive> CellsOf(BlockPath table) => Enumerable.Range(0, Pages.Length).SelectMany(p => ItemsOf(p)).OfType<CellPrimitive>()
        .Where(c => c.Path.Length == table.Steps.Length + 2 && c.Path.AsSpan()[..table.Steps.Length].SequenceEqual(table.Steps.AsSpan()));

    /// <summary>El ancho que tiene una tabla donde está: el del texto, el de su columna o el de la celda que la lleva dentro.</summary>
    private double RoomFor(BlockPath path)
    {
        var table = (Table)Document.BlockAt(path);
        var steps = path.Steps;
        var own = CellsOf(path).ToList();
        var left = own.Count > 0 ? own.Min(c => c.Box.Left) : 0;
        var now = own.Count > 0 ? own.Max(c => c.Box.Right) - left : table.Grid.Sum(Units.Dip);
        if (steps.Length > 3 && CellsOf(new BlockPath(steps[..^3])).FirstOrDefault(c => c.Path[^2] == steps[^3] && c.Path[^1] == steps[^2]) is { } outer)
        {
            return Math.Max(outer.Box.Width - (2 * PageLayout.CellPadding), 24);
        }

        if (steps.Length > 1 || Document.ArePlaced())
        {
            return now; // En una forma o una diapositiva, el sitio es el que se le dio.
        }

        var page = CurrentPage;
        var room = Units.Dip(page.TextWidth(Whole.Binding));
        if (page.Columns is { Count: > 1 } columns)
        {
            var content = Pages[Math.Clamp(CaretLine()?.Page ?? 0, 0, Pages.Length - 1)].Content.Left;
            room = Enumerable.Range(0, columns.Count).Select(c => PageLayout.ColumnSpan(columns, room, c)).Where((c, i) => i == 0 || content + c.X <= left + 10).Last().Width;
        }

        return Math.Max(room - Math.Max(Units.Dip(table.Indent), 0), 24);
    }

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
