using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Un borde de tabla que se puede arrastrar: el derecho de una columna o el inferior de una fila.</summary>
/// <param name="Column">Es el borde de una columna (si no, el de una fila).</param>
/// <param name="Index">La columna de la rejilla o la fila.</param>
/// <param name="Size">Su ancho o alto al empezar, en unidades de pantalla.</param>
internal readonly record struct TableEdge(BlockPath Table, bool Column, int Index, double Size);

/// <summary>Galería de estilos de tabla y arrastre de los bordes de columnas y filas.</summary>
internal sealed partial class DocumentEditor
{
    /// <summary>Distancia al borde, en unidades de pantalla, a la que el puntero lo agarra.</summary>
    private const double EdgeTolerance = 3;

    /// <summary>Arrastre de un borde de tabla en curso.</summary>
    private (State Start, TableEdge Edge, Point From)? _edgeDrag;

    /// <summary>Da a la tabla del cursor un diseño de la galería.</summary>
    public void ApplyTableDesign(TableDesign design, TableLook look) => ChangeCells(range => Document.ApplyTableDesign(range.Table, design, look));

    /// <summary>El borde de tabla del cuerpo bajo el punto, si lo hay; el de la tabla más interior.</summary>
    public TableEdge? EdgeAt(int page, Point point)
    {
        if (_story is not null || _note is not null || page < 0 || page >= Pages.Length)
        {
            return null;
        }

        TableEdge? found = null;
        var depth = -1;
        foreach (var cell in ItemsOf(page).OfType<CellPrimitive>())
        {
            var box = cell.Box;
            if (cell.Path.Length < 3 || cell.Path.Length <= depth || !box.Inflate(EdgeTolerance).Contains(point))
            {
                continue;
            }

            var tablePath = new BlockPath([.. cell.Path.Take(cell.Path.Length - 2)]);
            var (r, c) = (cell.Path[^2], cell.Path[^1]);
            if (Whole.BlockAt(tablePath) is not Table table || r >= table.Rows.Length || c >= table.Rows[r].Cells.Length)
            {
                continue;
            }

            if (Math.Abs(point.X - box.Right) <= EdgeTolerance)
            {
                var column = Editing.StartColumnOf(table.Rows[r], c) + Math.Max(table.Rows[r].Cells[c].GridSpan, 1) - 1;
                var width = column < table.Grid.Length && table.Grid[column].Emu > 0 ? Units.Dip(table.Grid[column]) : box.Width;
                (found, depth) = (new TableEdge(tablePath, true, column, width), cell.Path.Length);
            }
            else if (Math.Abs(point.Y - box.Bottom) <= EdgeTolerance && table.Rows[r].Cells[c].Merge == VerticalMerge.None)
            {
                (found, depth) = (new TableEdge(tablePath, false, r, box.Height - cell.Air), cell.Path.Length);
            }
        }

        return found;
    }

    /// <summary>Empieza a arrastrar el borde bajo el punto; falso si no hay ninguno.</summary>
    private bool PressEdge(int page, Point point)
    {
        if (EdgeAt(page, point) is not { } edge)
        {
            return false;
        }

        _drag = null;
        _edgeDrag = (Snapshot(), edge, point);
        return true;
    }

    /// <summary>Mueve el borde: la columna cambia de ancho (y la de al lado, al revés) o la fila de alto mínimo.</summary>
    private void DragEdge(Point point)
    {
        var (start, edge, from) = _edgeDrag!.Value;
        var delta = edge.Column ? point.X - from.X : point.Y - from.Y;
        var size = Length.FromInches(Math.Max(edge.Size + delta, 1) / Units.DipPerInch);
        var document = edge.Column
            ? start.Document.SetColumnWidth(edge.Table, edge.Index, size)
            : start.Document.SetRowHeight(edge.Table, edge.Index, size);
        Apply(start with { Document = document, Image = null });
    }
}
