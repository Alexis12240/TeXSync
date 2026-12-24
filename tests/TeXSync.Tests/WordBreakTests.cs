using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Saltos de página y tipos de letra que faltan, como los resuelve Word.</summary>
public sealed class WordBreakTests
{
    public WordBreakTests() => Headless.Start();

    private const string Break = "<w:r><w:br w:type=\"page\"/></w:r>";

    private static List<double> Tops(string body, int page) =>
        [.. PageLayout.Paginate(OfficeLayoutTests.Load(body))[page].Items.OfType<TextPrimitive>().Select(t => t.Origin.Y)];

    [Theory]
    [InlineData("<w:p>" + Break + "</w:p>")]
    [InlineData("<w:p><w:r><w:t>antes</w:t></w:r>" + Break + "</w:p>")]
    public void The_mark_of_a_paragraph_that_ends_in_a_page_break_stays_on_its_page(string paragraph)
    {
        var body = OfficeLayoutTests.P("uno") + paragraph + OfficeLayoutTests.P("dos");
        Assert.Equal(Tops(OfficeLayoutTests.P("uno"), 0)[0], Assert.Single(Tops(body, 1)), 0.01);
        Assert.Single(PageLayout.Paginate(OfficeLayoutTests.Load(OfficeLayoutTests.P("uno") + paragraph)));
    }

    [Fact]
    public void Text_after_a_page_break_goes_on_the_next_page() =>
        Assert.Equal(2, Tops($"<w:p>{Break}<w:r><w:t>dos</w:t></w:r></w:p>{OfficeLayoutTests.P("tres")}", 1).Count);

    [Fact]
    public void A_page_break_at_the_end_of_a_paragraph_leaves_the_caret_on_the_new_page()
    {
        var editor = new DocumentEditor(OfficeLayoutTests.Load(OfficeLayoutTests.P("uno")));
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.PageBreak();
        editor.Type("dos");

        Assert.Equal(["uno\f", "dos"], editor.Document.Blocks.Select(b => b.PlainText));
        Assert.Equal(2, editor.Pages.Length);
    }

    [Theory]
    [InlineData("roman")]
    [InlineData("swiss")]
    [InlineData("modern")]
    [InlineData("auto")]
    public void A_missing_font_without_an_alternative_is_shown_with_Calibri(string family) =>
        Assert.Equal("Calibri", OfficeLayoutTests.Load(OfficeLayoutTests.P("uno"), fonts: $"<w:font w:name=\"No está\"><w:family w:val=\"{family}\"/></w:font>").Styles.FontSubstitutes["No está"]);
}
