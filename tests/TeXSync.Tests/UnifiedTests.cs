using System.Collections.Immutable;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Lo que toca a varios formatos a la vez: lo que uno sabe hacer también llega bien a los demás.</summary>
public sealed class UnifiedTests
{
    public UnifiedTests() => Headless.Start();

    [Theory]
    [InlineData(SmartArtKind.List)]
    [InlineData(SmartArtKind.Process)]
    [InlineData(SmartArtKind.Cycle)]
    [InlineData(SmartArtKind.Hierarchy)]
    [InlineData(SmartArtKind.OrganizationChart)]
    public void A_new_smartart_is_drawn_in_latex_with_its_texts(SmartArtKind kind)
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        var shape = DocxFile.NewSmartArt(kind);
        editor.InsertShape(shape);

        var text = string.Concat(PaginationTests.Compile(editor.Whole).Select(p => p.Text));
        Assert.All(shape.DiagramText, t => Assert.Contains(t.Replace(" ", string.Empty, StringComparison.Ordinal), string.Concat(text.Where(c => !char.IsWhiteSpace(c))), StringComparison.Ordinal));
    }

    [Fact]
    public void Paragraph_spacing_is_added_in_a_slide_and_the_larger_one_wins_in_word()
    {
        static double Between(StyleSheet styles)
        {
            var (first, second) = (Spaced(0, 10), Spaced(12, 0));
            return styles.SpaceBelow(first, second) + styles.SpaceAbove(first, second);
        }

        static Paragraph Spaced(double before, double after) => new(null, [new TextRun("x")]) { Format = ParagraphFormat.None with { SpaceBefore = before, SpaceAfter = after } };

        var slides = PptxFile.New("es-MX");
        Assert.Equal(22, Between(slides.Styles));
        Assert.Equal(22, Between(slides.AsFlow().Styles));
        Assert.Equal(12, Between(slides.AsArticle(PageSetup.Default).Styles));
        Assert.Equal(12, Between(DocxFile.New(PageSetup.Default, "es-MX").Styles));
    }

    [Fact]
    public void A_presentation_compiles_with_one_page_per_slide()
    {
        var article = DocxFile.New(PageSetup.Default, "es-MX") with
        {
            Blocks =
            [
                new Paragraph("Heading1", [new TextRun("Primera")]),
                new Paragraph(null, [new TextRun("Texto "), new TextRun("en otra letra", new RunFormat(Font: "Georgia", Size: 14))]) { Alignment = ParagraphAlignment.Center },
                new Paragraph("Heading1", [new TextRun("Segunda")]),
                new Paragraph(null, [new TextRun("Más texto.")]) { Format = ParagraphFormat.None with { SpaceBefore = 12, LineSpacing = 1.5 } },
            ],
        };
        var pages = PaginationTests.Compile(article.AsSlides(PptxFile.New("es-MX")));

        Assert.Equal(2, pages.Count(p => p.Text.Contains("Primera", StringComparison.Ordinal) || p.Text.Contains("Segunda", StringComparison.Ordinal)));
        Assert.All(pages, p => Assert.True(p.Width > p.Height));
    }
}
