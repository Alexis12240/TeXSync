using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Repetir filas de título, ordenar y fórmulas en tablas.</summary>
public sealed class TableDataTests
{
    private static readonly byte[] Features = TeXSync.Fidelity.CorpusGenerator.Features();

    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static readonly string[] HeaderTexts = ["Encabezado", "Valor"];

    public TableDataTests() => Headless.Start();

    private static TableCell Cell(string text) => new([new Paragraph(null, string.IsNullOrEmpty(text) ? [] : [new TextRun(text)])]);

    private static Table Grid(params string[][] rows) => new(null, [.. Enumerable.Repeat(Length.FromInches(1.5), rows[0].Length)], default,
        [.. rows.Select(r => new TableRow([.. r.Select(Cell)]))]);

    private static Document With(Table table) => Packages.Load(Features) with { Blocks = [table, new Paragraph(null, [])] };

    private static string[] Column(Document document, int column) =>
        [.. ((Table)document.Blocks[0]).Rows.Select(r => r.Cells[column].PlainText)];

    private static CellRange Range(int lastRow) => new(BlockPath.Top(0), 0, lastRow, 0, 0);

    [Fact]
    public void Header_rows_are_saved_in_word_and_exact_heights_are_kept()
    {
        var document = With(Grid(["Nombre", "Edad"], ["Ana", "30"], ["Luis", "25"])).SetHeaderRows(Range(0), repeat: true);
        var saved = Packages.Save(document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        Assert.Contains("<w:tblHeader", Packages.DocumentXml(saved), StringComparison.Ordinal);
        var rows = ((Table)Packages.Load(saved).Blocks[0]).Rows;
        Assert.Equal([true, false, false], rows.Select(r => r.RepeatHeader));

        // Quitar la marca de una fila con alto exacto no cambia su alto.
        const string Row = "<w:tr><w:trPr><w:trHeight w:val=\"400\" w:hRule=\"exact\"/><w:tblHeader/></w:trPr><w:tc><w:p><w:r><w:t>A</w:t></w:r></w:p></w:tc></w:tr>";
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body><w:tbl><w:tblPr><w:tblW w:w=\"0\" w:type=\"auto\"/></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/></w:tblGrid>{Row}<w:tr><w:tc><w:p/></w:tc></w:tr></w:tbl><w:p/><w:sectPr/></w:body></w:document>";
        var raw = Packages.Load(Packages.WithDocumentXml(Features, xml));
        Assert.True(((Table)raw.Blocks[0]).Rows[0].RepeatHeader);
        var cleared = Packages.DocumentXml(Packages.Save(raw.SetHeaderRows(Range(0), repeat: false)));
        Assert.DoesNotContain("tblHeader", cleared, StringComparison.Ordinal);
        Assert.Contains("w:hRule=\"exact\"", cleared, StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_table_repeats_its_header_on_every_page()
    {
        var rows = new List<string[]> { HeaderTexts };
        rows.AddRange(Enumerable.Range(1, 120).Select(i => new[] { $"Fila {i}", i.ToString(CultureInfo.InvariantCulture) }));
        var document = With(Grid([.. rows]));
        var plain = PageLayout.Paginate(document);
        Assert.True(plain.Length > 1);
        Assert.All(plain, p => Assert.Empty(p.Items.OfType<RepeatedPrimitive>()));

        var repeated = PageLayout.Paginate(document.SetHeaderRows(Range(0), repeat: true));
        Assert.Empty(repeated[0].Items.OfType<RepeatedPrimitive>());
        Assert.All(repeated.Skip(1), p => Assert.Single(p.Items.OfType<RepeatedPrimitive>()));

        // La copia va arriba, antes de la primera fila que sigue.
        var second = repeated[1];
        var copy = second.Items.OfType<RepeatedPrimitive>().Single().Bounds;
        Assert.True(second.Items.OfType<TextPrimitive>().All(t => t.Bounds.Top >= copy.Bottom - 0.5));
    }

    [Fact]
    public void Rows_sort_by_number_or_text_and_keep_the_header()
    {
        var document = With(Grid(["Nombre", "Puntos"], ["Carla", "10"], ["ana", "9"], ["Beto", "100"]));
        var byNumber = document.SortTable(BlockPath.Top(0), 1, descending: false, header: true, Spanish);
        Assert.Equal(["Puntos", "9", "10", "100"], Column(byNumber, 1));

        var byName = document.SortTable(BlockPath.Top(0), 0, descending: true, header: true, Spanish);
        Assert.Equal(["Nombre", "Carla", "Beto", "ana"], Column(byName, 0));

        var merged = Grid(["a", "b"], ["c", "d"]);
        merged = merged with { Rows = merged.Rows.SetItem(1, merged.Rows[1].ReplaceCell(0, merged.Rows[1].Cells[0] with { Merge = VerticalMerge.Continue })) };
        Assert.False(Editing.CanSort(merged));
    }

    [Fact]
    public void Formulas_add_up_the_cells_above_or_to_the_left()
    {
        var table = Grid(["Concepto", "Importe"], ["Libros", "1.250,50"], ["Papel", "$ 49,50"], ["Total", ""]);
        Assert.Equal("1300", Editing.EvaluateFormula(table, 3, 1, TableFunction.Sum, TableDirection.Above, null, Spanish));
        Assert.Equal("1.300,00", Editing.EvaluateFormula(table, 3, 1, TableFunction.Sum, TableDirection.Above, "#,##0.00", Spanish));
        Assert.Equal("650", Editing.EvaluateFormula(table, 3, 1, TableFunction.Average, TableDirection.Above, "0", Spanish));
        Assert.Equal("2", Editing.EvaluateFormula(table, 3, 1, TableFunction.Count, TableDirection.Above, null, Spanish));

        var row = Grid(["2", "3", "4", ""]);
        Assert.Equal("24", Editing.EvaluateFormula(row, 0, 3, TableFunction.Product, TableDirection.Left, null, Spanish));
        Assert.Equal("4%", Editing.FormatNumber(4, "0%", Spanish));
    }

    [Fact]
    public void An_inserted_formula_is_a_word_field()
    {
        var editor = new DocumentEditor(With(Grid(["5", "x"], ["7", "y"], ["", "z"])));
        editor.MoveVertical(1, extend: false);
        editor.MoveVertical(1, extend: false);
        editor.InsertFormula(TableFunction.Sum, TableDirection.Above, null, Spanish);
        var table = (Table)editor.Document.Blocks[0];
        Assert.Equal("12", table.Rows[2].Cells[0].PlainText);

        var saved = Packages.Save(editor.Document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        var field = ((Paragraph)((Table)Packages.Load(saved).Blocks[0]).Rows[2].Cells[0].Blocks[0]).Inlines.OfType<TextRun>().Single(r => r.Field is not null);
        Assert.Equal("=SUM(ABOVE)", field.Field!.Trim());
        Assert.Equal("12", field.Text);
    }
}
