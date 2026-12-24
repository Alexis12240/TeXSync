using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>
/// Alto de los renglones con dibujos, espacios o saltos y sitio de las tablas con espacio entre celdas, comparados con lo que
/// mide Word (en puntos) en documentos con Arial de 10 puntos.
/// </summary>
public sealed class WordLineTests
{
    public WordLineTests() => Headless.Start();

    private static string Run(string text, int size = 20) => $"<w:r><w:rPr><w:sz w:val=\"{size}\"/></w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r>";

    private static string Break(int size) => $"<w:r><w:rPr><w:sz w:val=\"{size}\"/></w:rPr><w:br/></w:r>";

    private static string Rule(string height, int size) =>
        $"<w:r><w:rPr><w:sz w:val=\"{size}\"/></w:rPr><w:pict xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\"><v:rect style=\"width:0;height:{height}pt\" o:hr=\"t\" fillcolor=\"#808080\"/></w:pict></w:r>";

    private static List<(double X, double Y, string Text)> Lines(Document document) =>
        [.. PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().Select(t => ((t.Origin.X + t.Line.Start) * 72 / 96, (t.Origin.Y + t.Line.Baseline) * 72 / 96, string.Concat(t.Line.TextRuns.Select(r => r.Text.ToString())).Trim()))
            .Where(t => t.Item3.Length > 0)];

    /// <summary>Lo que bajan los renglones «a» y «b» entre los que va <paramref name="between"/>.</summary>
    private static double Step(string between, int mode = 15) =>
        Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + $"<w:p>{between}</w:p>" + OfficeLayoutTests.P("b"), mode: mode)) is var lines
            ? lines.Last(l => l.Text == "b").Y - lines.First(l => l.Text == "a").Y : 0;

    [Theory]
    [InlineData("1.5", 16, 20.7)]
    [InlineData("1.5", 40, 34.5)]
    [InlineData("9", 16, 25.5)]
    public void A_horizontal_rule_keeps_two_and_a_half_points_around_it(string height, int size, double step) => Assert.Equal(step, Step(Rule(height, size)), 0.2);

    [Fact]
    public void Spaces_do_not_make_a_line_taller()
    {
        Assert.Equal(23, Step(Run("x") + Run(" ", 48)), 0.2);
        Assert.Equal(23, Step(Run(" ", 48) + Run("x")), 0.2);
        Assert.Equal(23, Step(Run(" ", 48)), 0.2);
        Assert.Equal(23, Step("<w:r><w:rPr><w:sz w:val=\"48\"/></w:rPr><w:tab/></w:r>"), 0.2);
    }

    [Fact]
    public void A_break_only_counts_when_it_is_alone_in_its_line()
    {
        Assert.Equal(34.5, Step(Run("x") + Break(48) + Run("x")), 0.2);
        Assert.Equal(50.6, Step(Break(48) + Run("x")), 0.2);
        Assert.Equal(34.5, Step(Run("x") + Break(48)), 0.2);
    }

    [Theory]
    [InlineData(2, 8, 0, 20.7)]
    [InlineData(2, 20, 0, 34.5)]
    [InlineData(20, 10, 0, 31.5)]
    [InlineData(4, 10, 5, 23)]
    [InlineData(4, 10, -20, 31.5)]
    [InlineData(20, 10, 5, 36.5)]
    public void A_picture_alone_asks_for_the_letter_it_goes_in_and_its_position(double height, double size, double raise, double step)
    {
        var document = OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + OfficeLayoutTests.P("x") + OfficeLayoutTests.P("b"));
        var image = new Image("no", Length.FromPoints(10), Length.FromPoints(height)) { Format = new RunFormat { Size = size, Raise = raise } };
        var lines = Lines(document.ReplaceBlock(1, (Paragraph)document.Blocks[1] with { Inlines = [image] }));

        Assert.Equal(step, lines.Last(l => l.Text == "b").Y - lines[0].Y, 0.2);
    }

    private static string Table(string properties, string[] rows, string row = "") =>
        $"<w:tbl><w:tblPr>{properties}<w:tblCellMar><w:left w:w=\"60\" w:type=\"dxa\"/><w:right w:w=\"60\" w:type=\"dxa\"/></w:tblCellMar></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid>"
        + string.Concat(rows.Select(r => $"<w:tr>{row}{string.Concat(r.Split('|').Select(c => $"<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>{(c.StartsWith('<') ? c : OfficeLayoutTests.P(c))}</w:tc>"))}</w:tr>")) + "</w:tbl>";

    [Fact]
    public void The_edge_of_a_table_with_cell_spacing_is_as_wide_as_the_gap_between_two_cells()
    {
        var lines = Lines(OfficeLayoutTests.Load(OfficeLayoutTests.P("a") + Table("<w:tblCellSpacing w:w=\"100\" w:type=\"dxa\"/>", ["uno|dos", "tres|cuatro"]) + OfficeLayoutTests.P("b")));
        (double X, double Y, string Text) At(string text) => lines.Single(l => l.Text == text);

        Assert.Equal(72 + 10 + 3, At("uno").X, 0.2);
        Assert.Equal(11.5 + 10, At("uno").Y - At("a").Y, 0.2);
        Assert.Equal(11.5 + 10, At("tres").Y - At("uno").Y, 0.2);
        Assert.Equal(11.5 + 10, At("b").Y - At("cuatro").Y, 0.2);
    }

    [Fact]
    public void A_table_inside_another_does_not_hang_out_of_its_cell()
    {
        var inner = Table("", ["dentro|x"]) + "<w:p><w:r><w:rPr/></w:r></w:p>";
        var lines = Lines(OfficeLayoutTests.Load(Table("", ["fuera|y", $"{inner}|z"]) + OfficeLayoutTests.P("b"), mode: 12));

        Assert.Equal(72, lines.Single(l => l.Text == "fuera").X, 0.2);
        Assert.Equal(75, lines.Single(l => l.Text == "dentro").X, 0.2);
        Assert.Equal(23, lines.Single(l => l.Text == "b").Y - lines.Single(l => l.Text == "fuera").Y, 0.2); // El párrafo vacío tras la tabla no ocupa sitio.
    }

    [Fact]
    public void A_row_can_change_the_padding_of_its_cells()
    {
        const string Exception = "<w:tblPrEx><w:tblCellMar><w:left w:w=\"400\" w:type=\"dxa\"/></w:tblCellMar></w:tblPrEx>";
        var lines = Lines(OfficeLayoutTests.Load(Table("", ["uno|dos"], Exception) + OfficeLayoutTests.P("b")));

        Assert.Equal(92, lines.Single(l => l.Text == "uno").X, 0.2);
    }
}
