using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Herramientas de tabla: insertar, filas y columnas, combinar, dividir, alinear, sombrear y bordes.</summary>
public sealed class TableEditingTests
{
    private static readonly byte[] Features = TeXSync.Fidelity.CorpusGenerator.Features();

    public TableEditingTests() => Headless.Start();

    private static Document Text(string text) => Packages.Load(Features) with { Blocks = [new Paragraph(null, [new TextRun(text)])] };

    private static (Document Document, BlockPath Table) NewTable(int rows, int columns)
    {
        var (document, caret) = Text("Antes después").InsertTable(new TextPosition(BlockPath.Top(0), 6), rows, columns, Length.FromInches(6));
        return (document, document.CellAt(caret.Paragraph)!.Value.Table);
    }

    private static Table TableOf(Document document, BlockPath path) => (Table)document.BlockAt(path);

    private static Document Reload(Document document)
    {
        var saved = Packages.Save(document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        return Packages.Load(saved);
    }

    private static CellRange Range(Document document, BlockPath table, int row, int cell, int toRow, int toCell) =>
        document.CellsBetween(new TextPosition(new BlockPath([.. table.Steps, row, cell, 0]), 0), new TextPosition(new BlockPath([.. table.Steps, toRow, toCell, 0]), 0))!.Value;

    [Fact]
    public void Inserting_a_table_splits_the_paragraph_and_puts_the_caret_in_the_first_cell()
    {
        var (document, caret) = Text("Antes después").InsertTable(new TextPosition(BlockPath.Top(0), 6), 2, 3, Length.FromInches(6));

        Assert.Equal(["Antes ", "", "después"], document.Blocks.Select(b => b is Table ? "" : b.PlainText));
        var table = Assert.IsType<Table>(document.Blocks[1]);
        Assert.Equal((2, 3), (table.Rows.Length, table.Rows[0].Cells.Length));
        Assert.Equal(Length.FromInches(2), table.Grid[0]);
        Assert.Equal(new TextPosition(new BlockPath([1, 0, 0, 0]), 0), caret);

        var reloaded = Assert.IsType<Table>(Reload(document).Blocks[1]);
        Assert.Equal((2, 3), (reloaded.Rows.Length, reloaded.Rows[0].Cells.Length));
        Assert.Equal(BorderStyle.Solid, reloaded.Borders.InsideVertical!.Value.Style);
    }

    [Fact]
    public void Rows_and_columns_are_inserted_and_deleted_keeping_the_table_width()
    {
        var (document, table) = NewTable(2, 2);
        (document, _) = document.InsertRows(Range(document, table, 0, 0, 0, 0), below: true);
        (document, _) = document.InsertColumns(Range(document, table, 0, 1, 1, 1), right: true);

        var edited = TableOf(document, table);
        Assert.Equal(3, edited.Rows.Length);
        Assert.All(edited.Rows, r => Assert.Equal(3, r.Cells.Length));
        Assert.InRange(edited.Grid.Sum(g => g.Emu), Length.FromInches(6).Emu - 3, Length.FromInches(6).Emu + 3);

        (document, _) = document.DeleteColumns(Range(document, table, 0, 0, 0, 0));
        (document, _) = document.DeleteRows(Range(document, table, 1, 0, 2, 0));
        edited = TableOf(document, table);
        Assert.Single(edited.Rows);
        Assert.Equal(2, edited.Rows[0].Cells.Length);

        var xml = Packages.DocumentXml(Packages.Save(document));
        Assert.Contains("<w:tcW w:w=\"", xml, StringComparison.Ordinal);
        Reload(document);

        var (gone, caret) = document.DeleteRows(Range(document, table, 0, 0, 0, 1));
        Assert.DoesNotContain(gone.Blocks, b => b is Table);
        Assert.Equal(1, caret.Paragraph.Index);
    }

    [Fact]
    public void Cells_merge_across_and_down_and_split_back()
    {
        var (document, table) = NewTable(3, 3);
        var cell = new BlockPath([.. table.Steps, 0, 1, 0]);
        (document, _) = document.InsertText(new TextPosition(cell, 0), "uno");
        (document, _) = document.MergeCells(Range(document, table, 0, 1, 1, 2));

        var merged = TableOf(document, table);
        Assert.Equal((2, VerticalMerge.Restart, "uno"), (merged.Rows[0].Cells[1].GridSpan, merged.Rows[0].Cells[1].Merge, merged.Rows[0].Cells[1].PlainText));
        Assert.Equal((2, VerticalMerge.Continue), (merged.Rows[1].Cells[1].GridSpan, merged.Rows[1].Cells[1].Merge));

        var reloaded = (Table)Reload(document).Blocks[1];
        Assert.Equal((2, VerticalMerge.Restart), (reloaded.Rows[0].Cells[1].GridSpan, reloaded.Rows[0].Cells[1].Merge));

        // Dividir la combinada: vuelve a ser una celda por fila y se parte en sus dos columnas.
        (document, _) = document.SplitCell(table, 0, 1, 2, 1);
        var split = TableOf(document, table);
        Assert.Equal(3, split.Rows[0].Cells.Length);
        Assert.Equal(VerticalMerge.None, split.Rows[1].Cells[1].Merge);

        // Más columnas de las que abarca: la rejilla crece y las demás filas abarcan la columna partida.
        (document, _) = document.SplitCell(table, 2, 0, 3, 2);
        split = TableOf(document, table);
        Assert.Equal(5, split.Grid.Length);
        Assert.Equal(4, split.Rows.Length);
        Assert.Equal(3, split.Rows[0].Cells[0].GridSpan);
        Assert.Equal(VerticalMerge.Restart, split.Rows[2].Cells[^1].Merge);
        Reload(document);
    }

    [Fact]
    public void Alignment_shading_and_borders_are_saved()
    {
        var (document, table) = NewTable(2, 2);
        var all = Range(document, table, 0, 0, 1, 1);
        document = document.AlignCells(all, CellAlignment.Center, ParagraphAlignment.Center);
        document = document.ShadeCells(Range(document, table, 0, 0, 0, 1), "FFC000");
        document = document.SetCellBorders(all, BorderPreset.None);
        document = document.SetCellBorders(all, BorderPreset.Outside, new Border(BorderStyle.Thick, 1.5));

        var reloaded = (Table)Reload(document).Blocks[1];
        var first = reloaded.Rows[0].Cells[0];
        Assert.Equal((CellAlignment.Center, "FFC000"), (first.VerticalAlignment, first.Shading));
        Assert.Equal(ParagraphAlignment.Center, ((Paragraph)first.Blocks[0]).Alignment);
        Assert.Equal(BorderStyle.Thick, first.Borders.Top!.Value.Style);
        Assert.Equal(BorderStyle.None, first.Borders.Right!.Value.Style);
        Assert.Null(reloaded.Rows[1].Cells[0].Shading);
    }

    [Fact]
    public void Editing_an_imported_table_keeps_the_rest_of_the_document_valid()
    {
        var document = Packages.Load(Features);
        var path = document.Paragraphs().First(p => document.CellAt(p) is not null);
        var table = document.CellAt(path)!.Value.Table;
        var range = document.CellsBetween(new TextPosition(path, 0), new TextPosition(path, 0))!.Value;

        (document, _) = document.InsertColumns(range, right: false);
        (document, _) = document.InsertRows(document.CellsBetween(new TextPosition(path, 0), new TextPosition(path, 0))!.Value, below: false);
        var before = TableOf(document, table);

        var reloaded = Reload(document);
        Assert.Equal(before.Rows.Length, TableOf(reloaded, table).Rows.Length);
        Assert.Equal(before.Grid.Length, TableOf(reloaded, table).Grid.Length);
    }

    [Fact]
    public void The_editor_inserts_a_table_selects_whole_cells_merges_them_and_undoes()
    {
        var editor = new DocumentEditor(Text("Antes"));
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertTable(2, 3);
        Assert.True(editor.InTable);
        Assert.False(editor.CanMergeCells);
        editor.Type("a");

        // Con la selección en dos celdas se resaltan las celdas enteras, como en Word.
        editor.MoveHorizontal(1, extend: true);
        Assert.True(editor.CanMergeCells);
        var table = editor.CurrentCells!.Value.Table;
        Assert.Equal((0, 0, 0, 1), (editor.CurrentCells.Value.FirstRow, editor.CurrentCells.Value.LastRow, editor.CurrentCells.Value.FirstColumn, editor.CurrentCells.Value.LastColumn));
        var boxes = editor.SelectionBoxes(0).ToList();
        Assert.Equal(2, boxes.Count);
        Assert.True(boxes[1].Left >= boxes[0].Right - 1);

        editor.MergeCells();
        Assert.Equal(2, TableOf(editor.Document, table).Rows[0].Cells.Length);
        Assert.False(editor.CanMergeCells);

        editor.InsertRows(below: true);
        Assert.Equal(3, TableOf(editor.Document, table).Rows.Length);

        editor.Undo();
        editor.Undo();
        Assert.Equal(3, TableOf(editor.Document, table).Rows[0].Cells.Length);

        editor.SelectTable();
        Assert.Equal(6, editor.SelectionBoxes(0).Count());
        editor.DeleteTable();
        Assert.DoesNotContain(editor.Document.Blocks, b => b is Table);
    }

    [Fact]
    public void Up_and_down_arrows_go_through_the_cells_of_a_table_like_in_Word()
    {
        // Una tabla de 2 × 2 con una celda de tres líneas, entre dos párrafos.
        var cell = (string text) => new TableCell([new Paragraph(null, [new TextRun(text)])]);
        var table = new Table(null, [Length.FromInches(3), Length.FromInches(3)], default,
        [
            new TableRow([cell("a"), cell("b\nb2\nb3")]),
            new TableRow([cell("c"), cell("d")]),
        ]);
        var editor = new DocumentEditor(Text("Antes") with { Blocks = [new Paragraph(null, [new TextRun("Antes")]), table, new Paragraph(null, [new TextRun("fin")])] });
        editor.MoveToDocumentEdge(end: false, extend: false);

        string Where() => editor.Document.BlockAt(editor.Caret!.Value.Paragraph).PlainText;

        editor.MoveVertical(1, extend: false);
        Assert.Equal("a", Where()); // Entra en la primera celda, no se salta la tabla.
        editor.MoveVertical(1, extend: false);
        Assert.Equal("c", Where()); // A la fila siguiente, no a la segunda línea de la celda vecina.
        editor.MoveVertical(1, extend: false);
        Assert.Equal("fin", Where()); // Desde la última fila sale de la tabla.
        editor.MoveVertical(-1, extend: false);
        Assert.Equal("c", Where());
        editor.MoveVertical(-1, extend: false);
        Assert.Equal("a", Where());
        editor.MoveVertical(-1, extend: false);
        Assert.Equal("Antes", Where());
    }
}
