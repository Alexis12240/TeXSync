using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Párrafos y tablas de derecha a izquierda, comparados con lo que mide Word (en puntos) con Arial de 10 puntos.</summary>
public sealed class WordRightToLeftTests
{
    public WordRightToLeftTests() => Headless.Start();

    private const string Hebrew = "שלום עולם טוב";

    private static string Paragraph(string text, string properties = "", string letters = "") =>
        $"<w:p><w:pPr><w:bidi/>{properties}</w:pPr><w:r><w:rPr>{letters}<w:rtl/></w:rPr><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";

    /// <summary>Bordes izquierdo y derecho del texto de cada línea.</summary>
    private static List<(double Left, double Right)> Edges(Document document) =>
        [.. PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>()
            .Select(t => (t.Origin.X + t.Line.Start, t.Line.Width, Trailing: t.Line.WidthIncludingTrailingWhitespace - t.Line.Width))
            .Select(t => ((t.Item1 + t.Trailing) * 0.75, (t.Item1 + t.Trailing + t.Item2) * 0.75))];

    [Theory]
    [InlineData("", 540d)]
    [InlineData("<w:jc w:val=\"left\"/>", 540d)]
    [InlineData("<w:jc w:val=\"right\"/>", null)]
    [InlineData("<w:ind w:left=\"720\"/>", 504d)]
    public void A_paragraph_starts_at_the_right_and_swaps_its_sides(string properties, double? right)
    {
        var (left, end) = Assert.Single(Edges(OfficeLayoutTests.Load(Paragraph(Hebrew, properties))));
        if (right is { } edge)
        {
            Assert.Equal(edge, end, 0.6);
        }
        else
        {
            Assert.Equal(72, left, 0.6);
        }
    }

    [Fact]
    public void Its_number_goes_at_the_right()
    {
        const string Numbering = "<w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/><w:lvlJc w:val=\"left\"/><w:pPr><w:ind w:left=\"720\" w:hanging=\"360\"/></w:pPr></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num>";
        var page = PageLayout.Paginate(OfficeLayoutTests.Load(Paragraph(Hebrew, "<w:numPr><w:ilvl w:val=\"0\"/><w:numId w:val=\"1\"/></w:numPr>"), numbering: Numbering))[0];

        Assert.Equal(522.3, Assert.Single(page.Items.OfType<LabelPrimitive>()).Bounds.Right * 0.75, 0.6);
    }

    [Fact]
    public void A_table_starts_with_its_right_column()
    {
        static string Cell(string text) => $"<w:tc><w:tcPr><w:tcW w:w=\"2000\" w:type=\"dxa\"/></w:tcPr>{OfficeLayoutTests.P(text)}</w:tc>";
        var document = OfficeLayoutTests.Load($"<w:tbl><w:tblPr><w:bidiVisual/></w:tblPr><w:tblGrid><w:gridCol w:w=\"2000\"/><w:gridCol w:w=\"2000\"/></w:tblGrid><w:tr>{Cell("uno")}{Cell("dos")}</w:tr></w:tbl>");

        Assert.True(Assert.IsType<Table>(document.Blocks[0]).RightToLeft);
        var edges = Edges(document);
        Assert.Equal(100, edges[0].Left - edges[1].Left, 0.2);
    }

    [Fact]
    public void Complex_scripts_have_their_own_size_and_bold()
    {
        var run = Assert.IsType<TextRun>(((Paragraph)OfficeLayoutTests.Load(Paragraph(Hebrew, letters: "<w:b/><w:sz w:val=\"20\"/><w:szCs w:val=\"32\"/>")).Blocks[0]).Inlines[0]);

        Assert.Equal((16, false), (run.Format.Size, run.Format.Bold));
    }
}
