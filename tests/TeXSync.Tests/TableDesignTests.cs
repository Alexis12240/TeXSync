using Avalonia;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Galería de estilos de tabla y arrastrar los bordes de columnas y filas.</summary>
public sealed class TableDesignTests
{
    private static readonly byte[] Features = TeXSync.Fidelity.CorpusGenerator.Features();

    public TableDesignTests() => Headless.Start();

    private static (Document Document, BlockPath Table) NewTable(int rows, int columns)
    {
        var start = Packages.Load(Features) with { Blocks = [new Paragraph(null, [new TextRun("Antes después")])] };
        var (document, caret) = start.InsertTable(new TextPosition(BlockPath.Top(0), 6), rows, columns, Length.FromInches(6));
        var table = document.CellAt(caret.Paragraph)!.Value.Table;
        var model = (Table)document.BlockAt(table);
        model = model with
        {
            Rows = [.. model.Rows.Select((row, r) => row with { Cells = [.. row.Cells.Select((cell, c) => cell with { Blocks = [new Paragraph(null, [new TextRun($"{r}{c}")])] })] })],
        };
        return (document.ReplaceAt(table, model), table);
    }

    private static Table TableOf(Document document, BlockPath path) => (Table)document.BlockAt(path);

    private static TextRun Run(TableCell cell) => ((Paragraph)cell.Blocks[0]).Inlines.OfType<TextRun>().Single();

    private static TableDesign Design(string name) => TableDesigns.All.Single(d => d.Name == name);

    [Fact]
    public void A_design_fills_the_header_and_the_bands_and_another_replaces_it()
    {
        var (document, path) = NewTable(4, 3);
        document = document.ApplyTableDesign(path, Design("Verde azulado"), new TableLook());
        var table = TableOf(document, path);
        Assert.Equal(Design("Verde azulado").Lines, table.Borders);
        Assert.All(table.Rows[0].Cells, c => Assert.Equal("0F766E", c.Shading));
        Assert.All(table.Rows[0].Cells, c => Assert.Equal(new RunFormat(Bold: true, Color: "FFFFFF"), Run(c).Format));
        Assert.Equal(["E6F2F0", null, "E6F2F0"], table.Rows.Skip(1).Select(r => r.Cells[1].Shading));
        Assert.False(Run(table.Rows[1].Cells[0]).Format.Bold);

        // Otro diseño, sin encabezado y con la primera columna destacada: no queda nada del anterior.
        document = document.ApplyTableDesign(path, Design("Cuadrícula"), new TableLook(HeaderRow: false, FirstColumn: true, BandedRows: false));
        table = TableOf(document, path);
        Assert.All(table.Rows.SelectMany(r => r.Cells), c => Assert.Null(c.Shading));
        Assert.Equal(new RunFormat(), Run(table.Rows[0].Cells[1]).Format);
        Assert.True(Run(table.Rows[2].Cells[0]).Format.Bold);
        Assert.False(Run(table.Rows[2].Cells[1]).Format.Bold);
    }

    [Fact]
    public void The_academic_design_rules_the_header_and_the_totals_and_reaches_word_and_latex()
    {
        var (document, path) = NewTable(4, 2);
        document = document.ApplyTableDesign(path, Design("Académica"), new TableLook(LastRow: true, BandedRows: false));
        var table = TableOf(document, path);
        Assert.All(table.Rows[0].Cells, c => Assert.Equal(0.75, c.Borders.Bottom!.Value.WidthPoints));
        Assert.All(table.Rows[3].Cells, c => Assert.Equal(0.75, c.Borders.Top!.Value.WidthPoints));
        Assert.True(Run(table.Rows[3].Cells[1]).Format.Bold);

        var word = Packages.Load(Packages.Save(document));
        var again = word.Blocks.OfType<Table>().Single();
        Assert.Equal(table.Borders, again.Borders);
        Assert.Equal(0.75, again.Rows[0].Cells[0].Borders.Bottom!.Value.WidthPoints);

        var banded = document.ApplyTableDesign(path, Design("Índigo"), new TableLook());
        var tex = LatexFile.Export(Packages.Load(Packages.Save(banded)) with { Source = null }).Tex;
        Assert.Contains("\\cellcolor[HTML]{3949AB}", tex, StringComparison.Ordinal);
        Assert.Contains("\\cellcolor[HTML]{ECEEF9}", tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Widening_a_column_narrows_the_next_and_row_heights_reach_word()
    {
        var (document, path) = NewTable(2, 3);
        var grid = TableOf(document, path).Grid;
        var total = grid.Sum(g => g.Emu);

        var wider = TableOf(document.SetColumnWidth(path, 0, new Length(grid[0].Emu + Length.FromInches(0.5).Emu)), path).Grid;
        Assert.Equal(total, wider.Sum(g => g.Emu));
        Assert.Equal(grid[1].Emu - Length.FromInches(0.5).Emu, wider[1].Emu);

        // La de al lado no baja del mínimo; la última columna sí cambia el ancho de la tabla.
        var squeezed = TableOf(document.SetColumnWidth(path, 0, Length.FromInches(20)), path).Grid;
        Assert.Equal(Editing.MinColumnWidth, squeezed[1]);
        var last = TableOf(document.SetColumnWidth(path, 2, Length.FromInches(1)), path).Grid;
        Assert.Equal(Length.FromInches(1), last[2]);

        var tall = document.SetRowHeight(path, 1, Length.FromInches(1));
        var saved = Packages.Save(tall);
        Assert.Empty(Packages.SchemaErrorList(saved));
        var reloaded = Packages.Load(saved);
        var table = reloaded.Blocks.OfType<Table>().Single();
        Assert.Equal(Length.FromInches(1).Points, table.Rows[1].MinHeight.Points, 1);
        Assert.Equal(0, table.Rows[0].MinHeight.Emu);

        // Quitar el alto de una fila leída de Word.
        var path2 = new BlockPath([reloaded.Blocks.IndexOf(table)]);
        var back = Packages.Load(Packages.Save(reloaded.SetRowHeight(path2, 1, Length.Zero)));
        Assert.Equal(0, back.Blocks.OfType<Table>().Single().Rows[1].MinHeight.Emu);
    }

    [Fact]
    public void Dragging_a_column_border_resizes_it_and_undo_restores_it()
    {
        var (document, path) = NewTable(2, 3);
        var editor = new DocumentEditor(document);
        var before = TableOf(editor.Document, path).Grid;
        var cell = editor.Pages[0].Items.OfType<CellPrimitive>().First(c => c.Path.SequenceEqual([.. path.Steps, 0, 0]));
        var edge = new Point(cell.Box.Right, cell.Box.Top + (cell.Box.Height / 2));
        Assert.Equal(new TableEdge(path, true, 0, cell.Box.Width), editor.EdgeAt(0, edge)!.Value with { Size = cell.Box.Width });

        editor.Press(0, edge, extend: false);
        editor.Drag(0, edge + new Vector(48, 0));
        editor.Release();
        var after = TableOf(editor.Document, path).Grid;
        Assert.Equal(before[0].Inches + 0.5, after[0].Inches, 2);
        Assert.Equal(before.Sum(g => g.Emu), after.Sum(g => g.Emu));

        editor.Undo();
        Assert.Equal(before, TableOf(editor.Document, path).Grid);
    }
}
