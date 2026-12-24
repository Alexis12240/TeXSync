using System.IO.Compression;
using Avalonia;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Las tablas de Word miden lo que en Word: anchos pedidos, ajuste al texto, espacio entre celdas y bordes de varios trazos.</summary>
public class TableWidthTests
{
    public TableWidthTests() => Headless.Start();

    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    private const string Fixed = "<w:tblLayout w:type=\"fixed\"/>";
    private const string TextWidth = "Un texto que ocupa mucho más de un renglón: ";

    private static string Table(string properties, int[] grid, params (string Text, string? Width)[] cells) =>
        $"<w:tbl><w:tblPr>{properties}</w:tblPr><w:tblGrid>{string.Concat(grid.Select(g => $"<w:gridCol w:w=\"{g}\"/>"))}</w:tblGrid><w:tr>"
        + string.Concat(cells.Select(c => $"<w:tc><w:tcPr>{(c.Width is null ? "" : $"<w:tcW {c.Width}/>")}</w:tcPr>{OfficeLayoutTests.P(c.Text)}</w:tc>")) + "</w:tr></w:tbl>";

    private static string Twips(int width) => $"w:w=\"{width}\" w:type=\"dxa\"";

    private static string Fiftieths(int width) => $"w:w=\"{width}\" w:type=\"pct\"";

    /// <summary>Ancho en puntos de cada celda de la primera página.</summary>
    private static double[] Widths(Document document) => [.. PageLayout.Paginate(document)[0].Items.OfType<CellPrimitive>().Select(c => Math.Round(c.Box.Width * 0.75, 1))];

    private static double[] Widths(string table) => Widths(OfficeLayoutTests.Load(table + OfficeLayoutTests.P("fin")));

    [Fact]
    public void Cells_that_ask_for_a_width_win_over_the_grid()
    {
        (string, string?)[] cells = [("a", Twips(3000)), ("b", Twips(5000))];
        Assert.Equal([150, 250], Widths(Table("", [2000, 2000], cells)));
        Assert.Equal([150, 250], Widths(Table(Fixed, [2000, 2000], cells)));

        // El ancho de la tabla manda sobre la suma, y los porcentajes son del texto.
        Assert.Equal([75, 225], Widths(Table($"<w:tblW {Twips(6000)}/>", [2000, 2000], ("a", Twips(1000)), ("b", Twips(3000)))));
        Assert.Equal([93.6, 374.4], Widths(Table($"<w:tblW {Fiftieths(5000)}/>", [2000, 2000], ("a", Fiftieths(1000)), ("b", Fiftieths(4000)))));
    }

    [Fact]
    public void Columns_without_a_width_fit_their_text()
    {
        var both = Widths(Table("", [4000, 4000], ("a", null), ("a", null)));
        Assert.Equal(both[0], both[1]);
        Assert.InRange(both[0], 1, 20);

        // El texto largo se queda con lo que deja libre el corto, y la palabra larga ensancha su columna, salvo si es fija.
        var pair = Widths(Table("", [2000, 2000], ("a", null), (string.Concat(Enumerable.Repeat(TextWidth, 5)), null)));
        Assert.Equal(both[0], pair[0]);
        Assert.Equal(468, pair.Sum(), 0);
        (string, string?)[] word = [(new string('m', 20), Twips(400)), ("b", Twips(2000))];
        Assert.InRange(Widths(Table("", [400, 2000], word))[0], 60, 400);
        Assert.Equal([20, 100], Widths(Table(Fixed, [400, 2000], word)));
    }

    [Fact]
    public void A_grid_that_word_worked_out_is_kept()
    {
        // Suma lo que pide la tabla: ya está repartida.
        Assert.Equal([100, 200], Widths(Table($"<w:tblW {Twips(6000)}/>", [2000, 4000], ("a", null), ("b", null))));
    }

    [Fact]
    public void The_space_between_cells_goes_outside_their_width()
    {
        var spaced = Widths(Table("<w:tblCellSpacing w:w=\"100\" w:type=\"dxa\"/>" + Fixed, [2000, 2000], ("a", Twips(2000)), ("b", Twips(2000))));
        Assert.Equal([115, 115], spaced);
    }

    [Fact]
    public void Cells_have_side_margins_only_if_a_style_gives_them()
    {
        const string Normal = "<w:style w:type=\"table\" w:default=\"1\" w:styleId=\"N\"><w:name w:val=\"Normal Table\"/><w:tblPr><w:tblCellMar><w:left w:w=\"108\" w:type=\"dxa\"/><w:right w:w=\"108\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr></w:style>";
        double Start(string styles) => PageLayout.Paginate(OfficeLayoutTests.Load(Table(Fixed, [2000], ("a", Twips(2000))) + OfficeLayoutTests.P("fin"), styles))[0].Items.OfType<TextPrimitive>().First().Origin.X;
        Assert.Equal(5.4, (Start(Normal) - Start("")) * 0.75, 2);
    }

    [Theory]
    [InlineData("triple", 3.75)]
    [InlineData("thinThickSmallGap", 2.25)]
    [InlineData("thickThinMediumGap", 1.5)]
    [InlineData("thinThickThinLargeGap", 4.5)]
    public void Borders_of_several_lines_take_their_room_and_survive_an_edit(string kind, double thickness)
    {
        var side = $"w:val=\"{kind}\" w:sz=\"6\" w:space=\"0\" w:color=\"auto\"";
        var document = OfficeLayoutTests.Load(Table($"<w:tblBorders><w:top {side}/><w:bottom {side}/></w:tblBorders>", [2000], ("a", Twips(2000))) + OfficeLayoutTests.P("fin"));
        var table = (Table)document.Blocks[0];
        Assert.Equal(thickness, table.Borders.Top!.Value.Thickness);

        var edited = document.ReplaceAt(BlockPath.Top(0), table with { Borders = table.Borders with { Bottom = null } });
        Assert.Equal(table.Borders.Top, ((Table)Packages.Load(Packages.Save(edited)).Blocks[0]).Borders.Top);
    }

    [Fact]
    public void Dragging_a_column_that_fits_its_text_leaves_the_others_where_they_are()
    {
        var editor = new DocumentEditor(OfficeLayoutTests.Load(Table("", [2000, 2000, 2000], ("uno", null), ("dos", null), ("tres", null)) + OfficeLayoutTests.P("fin")));
        var before = Widths(editor.Document);
        var cell = editor.Pages[0].Items.OfType<CellPrimitive>().First();
        var edge = new Point(cell.Box.Right, cell.Box.Center.Y);
        editor.Press(0, edge, extend: false);
        editor.Drag(0, edge + new Vector(4, 0));
        editor.Release();
        var after = Widths(editor.Document);
        Assert.Equal(before[0] + 3, after[0], 0);
        Assert.Equal(before[2], after[2], 0);
        Assert.Equal(before.Sum(), after.Sum(), 0);
    }

    [Fact]
    public void A_drop_down_field_shows_its_choice()
    {
        const string Field = "<w:p><w:r><w:fldChar w:fldCharType=\"begin\"><w:ffData><w:ddList><w:result w:val=\"1\"/><w:listEntry w:val=\"Uno\"/><w:listEntry w:val=\"Dos\"/></w:ddList></w:ffData></w:fldChar></w:r>"
            + "<w:r><w:instrText xml:space=\"preserve\"> FORMDROPDOWN </w:instrText></w:r><w:r><w:fldChar w:fldCharType=\"end\"/></w:r></w:p>";
        var line = PageLayout.Paginate(OfficeLayoutTests.Load(Field))[0].Items.OfType<TextPrimitive>().First();
        Assert.Contains("Dos", string.Concat(line.Line.TextRuns.Select(r => r.Text.ToString())), StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_without_styles_looks_like_a_new_one()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(xml);
            }

            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            Add("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Add("word/document.xml", $"<w:document {W}><w:body>{OfficeLayoutTests.P("Hola")}</w:body></w:document>");
        }

        stream.Position = 0;
        var style = DocxFile.Load(stream).Styles.DefaultParagraph;
        Assert.Equal(("Aptos", 12, 8), (style.FontFamily, style.FontSize, style.SpaceAfter));
    }
}
