using System.Globalization;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;
using D = DocumentFormat.OpenXml.Drawing;

namespace TeXSync.Formats.Pptx;

/// <content>Las tablas: se copian las filas y celdas que no cambian y se rehace el resto.</content>
internal sealed partial class SlideWriter
{
    private const string EmptyCellText = "<a:txBody><a:bodyPr/><a:lstStyle/><a:p/></a:txBody>";

    /// <summary>Un <c>a:tbl</c> del archivo con el contenido de <paramref name="table"/>.</summary>
    private string TableXml(XElement original, Table table)
    {
        var edits = new TextEdits(_from!.Xml);
        var snapshot = NodeOf(table)?.Snapshot as Table;
        if (original.Element(A + "tblGrid") is { } grid && !(snapshot?.Grid.SequenceEqual(table.Grid) ?? false))
        {
            edits.Replace(grid, Grid(table));
        }

        var rows = original.Elements(A + "tr").ToList();
        var used = new HashSet<SlideNode>();
        var texts = table.Rows.Select((row, r) => RowXml(table, r, used)).ToList();
        if (rows.Count == table.Rows.Length && rows.Zip(table.Rows).All(p => NodeOf(p.Second)?.Element == p.First))
        {
            for (var r = 0; r < rows.Count; r++)
            {
                edits.Replace(rows[r], texts[r]);
            }
        }
        else if (rows.Count > 0)
        {
            edits.Replace(XmlSpans.Of(rows[0]).Start, XmlSpans.Of(rows[^1]).End, string.Concat(texts));
        }

        var span = XmlSpans.Of(original);
        return edits.Apply(span.Start, span.End);
    }

    private static string Grid(Table table) =>
        $"<a:tblGrid>{string.Concat(table.Grid.Select(w => string.Create(CultureInfo.InvariantCulture, $"<a:gridCol w=\"{w.Emu}\"/>")))}</a:tblGrid>";

    /// <summary>Una tabla nueva, con el estilo de las tablas nuevas de PowerPoint si no trae sus colores.</summary>
    private string NewTable(Table table)
    {
        var plain = table.Rows.SelectMany(r => r.Cells).All(c => c.Shading is null && c.Borders.IsEmpty);
        return $"<a:tbl><a:tblPr firstRow=\"1\"{(plain ? " bandRow=\"1\"" : string.Empty)}>{(plain ? $"<a:tableStyleId>{PptxReader.DefaultTableStyle}</a:tableStyleId>" : string.Empty)}</a:tblPr>"
            + Grid(table) + string.Concat(table.Rows.Select((_, r) => RowXml(table, r, []))) + "</a:tbl>";
    }

    private string RowXml(Table table, int index, HashSet<SlideNode> used)
    {
        var row = table.Rows[index];
        var node = NodeOf(row);
        var first = node is not null && used.Add(node);
        var snapshot = node?.Snapshot as TableRow;
        var column = 0;
        var output = new StringBuilder();
        var same = first && snapshot!.MinHeight == row.MinHeight && snapshot.Cells.Length == row.Cells.Length;
        foreach (var cell in row.Cells)
        {
            var spanRows = cell.Merge == VerticalMerge.Restart ? RowSpan(table, index, column) : 1;
            var text = CellXml(cell, spanRows);
            same = same && NodeOf(cell) is { } original && text.StartsWith(Slice(original.Element), StringComparison.Ordinal) && snapshot!.Cells.Any(c => c.Origin == cell.Origin);
            output.Append(text);
            column += cell.GridSpan;
        }

        if (same)
        {
            return Slice(node!.Element);
        }

        // Una fila repetida lleva identificador propio: el del original (a16:rowId) no se copia.
        var tail = first && node!.Element.Element(A + "extLst") is { } extensions ? Slice(extensions) : string.Empty;
        return string.Create(CultureInfo.InvariantCulture, $"<a:tr h=\"{(row.MinHeight.Emu > 0 ? row.MinHeight.Emu : 370_840)}\">{output}{tail}</a:tr>");
    }

    /// <summary>Filas que ocupa una celda combinada en vertical que empieza en esta.</summary>
    private static int RowSpan(Table table, int row, int column)
    {
        var count = 1;
        for (var r = row + 1; r < table.Rows.Length; r++, count++)
        {
            var at = 0;
            var below = table.Rows[r].Cells.FirstOrDefault(c => (at += c.GridSpan) > column);
            if (below is not { Merge: VerticalMerge.Continue })
            {
                break;
            }
        }

        return count;
    }

    /// <summary>Una celda y las que tapa a su derecha.</summary>
    private string CellXml(TableCell cell, int rowSpan)
    {
        var node = NodeOf(cell);
        var element = node?.Element;
        var snapshot = node?.Snapshot as TableCell;
        var covered = element?.ElementsAfterSelf(A + "tc").TakeWhile(c => PptxNames.IsOn(c.Attribute("hMerge"))).ToList() ?? [];
        var kept = element is not null && snapshot!.GridSpan == cell.GridSpan && snapshot.Merge == cell.Merge && covered.Count == cell.GridSpan - 1
            && (Measures.Integer((string?)element.Attribute("rowSpan")) ?? 1) == rowSpan;
        var attributes = (rowSpan > 1 ? string.Create(CultureInfo.InvariantCulture, $" rowSpan=\"{rowSpan}\"") : string.Empty)
            + (cell.Merge == VerticalMerge.Continue ? " vMerge=\"1\"" : string.Empty);
        var rest = kept ? string.Concat(covered.Select(Slice)) : string.Concat(Enumerable.Repeat($"<a:tc hMerge=\"1\"{attributes}>{EmptyCellText}<a:tcPr/></a:tc>", cell.GridSpan - 1));
        if (kept && snapshot!.Fingerprint == cell.Fingerprint && _restyled.Count == 0)
        {
            return Slice(element!) + rest;
        }

        var levels = node?.Levels ?? _source.Levels;
        var span = cell.GridSpan > 1 ? string.Create(CultureInfo.InvariantCulture, $" gridSpan=\"{cell.GridSpan}\"") : string.Empty;
        return $"<a:tc{(rowSpan > 1 ? attributes : string.Empty)}{span}{(cell.Merge == VerticalMerge.Continue ? attributes : string.Empty)}>"
            + (element?.Element(A + "txBody") is { } body ? Body(body, cell.Blocks, levels) : $"<a:txBody><a:bodyPr/><a:lstStyle/>{string.Concat(Paragraphs(cell.Blocks).Select(p => ParagraphXml(p, levels, Fragments.NewScope)))}</a:txBody>")
            + CellProperties(element?.Element(A + "tcPr"), snapshot, cell, element ?? Fragments.NewScope) + "</a:tc>" + rest;
    }

    private string CellProperties(XElement? original, TableCell? old, TableCell cell, XElement scope)
    {
        var element = original is null ? new XElement(A + "tcPr") : Fragments.Copy(original);
        if ((old?.VerticalAlignment ?? CellAlignment.Top) != cell.VerticalAlignment)
        {
            element.SetAttributeValue("anchor", cell.VerticalAlignment switch { CellAlignment.Center => "ctr", CellAlignment.Bottom => "b", _ => null });
        }

        if (old?.Shading != cell.Shading)
        {
            element.Elements().Where(e => e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal)).Remove();
            var name = cell.Shading is null ? "noFill" : "solidFill";
            SchemaOrder.Set<D.TableCellProperties>(element, A + name, new XElement(A + name, cell.Shading is null ? null : new XElement(A + "srgbClr", new XAttribute("val", cell.Shading))));
        }

        Side("lnL", old?.Borders.Left, cell.Borders.Left);
        Side("lnR", old?.Borders.Right, cell.Borders.Right);
        Side("lnT", old?.Borders.Top, cell.Borders.Top);
        Side("lnB", old?.Borders.Bottom, cell.Borders.Bottom);
        return original is null ? Fragments.Write(element, scope) : XNode.DeepEquals(element, original) ? Slice(original) : Fragments.Write(element, scope);

        void Side(string name, Border? was, Border? border)
        {
            if (was == border)
            {
                return;
            }

            SchemaOrder.Set<D.TableCellProperties>(element, A + name, border is not { } side ? null
                : !side.IsVisible ? new XElement(A + name, new XAttribute("w", 0), new XElement(A + "noFill"))
                : new XElement(A + name, new XAttribute("w", (long)Math.Round(side.WidthPoints * 12_700)),
                    new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", side.Color ?? "000000"))),
                    side.Style is BorderStyle.Dotted or BorderStyle.Dashed ? new XElement(A + "prstDash", new XAttribute("val", side.Style == BorderStyle.Dotted ? "sysDot" : "dash")) : null));
        }
    }
}
