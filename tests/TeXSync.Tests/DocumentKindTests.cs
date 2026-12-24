using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Artículo o presentación: lo dice el formato o la clase al abrir, y la página no lo cambia (ADR-0033).</summary>
public sealed class DocumentKindTests
{
    public DocumentKindTests() => Headless.Start();

    private static Document Read(string documentClass, string preamble = "") =>
        LatexFile.Load(Encoding.UTF8.GetBytes("\\documentclass" + documentClass + "\n" + preamble + "\\begin{document}\nHola.\n\\end{document}\n"));

    private static Document Reload(Document document) => LatexFile.Load(Encoding.UTF8.GetBytes(LatexFile.Export(document).Tex));

    /// <summary>De un extremo a otro: tamaño, orientación y márgenes.</summary>
    private static Document WithPage(Document document, double width, double height, double margin)
    {
        var editor = new DocumentEditor(document);
        var side = Length.FromMillimeters(margin);
        editor.SetPage(p => p with
        {
            Width = Length.FromMillimeters(width),
            Height = Length.FromMillimeters(height),
            Orientation = width > height ? PageOrientation.Landscape : PageOrientation.Portrait,
            Margins = p.Margins with { Top = side, Bottom = side, Left = side, Right = side },
        }, wholeDocument: true);
        return editor.Whole;
    }

    private static void HasPage(Document document, double width, double height, double margin)
    {
        var page = document.Page!;
        Assert.Equal(width, page.Width.Inches * 25.4, 0.1);
        Assert.Equal(height, page.Height.Inches * 25.4, 0.1);
        Assert.All((Length[])[page.Margins.Top, page.Margins.Bottom, page.Margins.Left, page.Margins.Right], m => Assert.Equal(margin, m.Inches * 25.4, 0.1));
    }

    [Theory]
    [InlineData("{article}")]
    [InlineData("[12pt,a4paper]{report}")]
    [InlineData("{book}")]
    [InlineData("{scrartcl}")]
    public void Latex_text_classes_are_articles(string documentClass) => Assert.Equal(DocumentKind.Article, Read(documentClass).Kind);

    [Fact]
    public void Beamer_is_a_presentation_with_the_slide_of_its_aspect_ratio()
    {
        var classic = Read("{beamer}");
        Assert.Equal(DocumentKind.Presentation, classic.Kind);
        Assert.Equal((128, 96), (Math.Round(classic.Page!.Width.Inches * 25.4), Math.Round(classic.Page.Height.Inches * 25.4)));
        Assert.Equal(HeaderSet.Empty, classic.Headers);

        var wide = Read("[aspectratio=169,14pt]{beamer}");
        Assert.Equal((160, 90), (Math.Round(wide.Page!.Width.Inches * 25.4), Math.Round(wide.Page.Height.Inches * 25.4)));
        Assert.Equal(14, wide.Styles.DefaultParagraph.FontSize);
    }

    [Fact]
    public void Word_documents_are_articles()
    {
        Assert.Equal(DocumentKind.Article, DocxFile.New(PageSetup.Default, "es-ES").Kind);
        Assert.Equal(DocumentKind.Article, new Document([]).Kind);
    }

    [Fact]
    public void A_Latex_article_with_the_page_of_a_slide_is_still_an_article()
    {
        var edited = WithPage(Read("{article}"), 160, 90, 5);
        Assert.Equal(DocumentKind.Article, edited.Kind);

        var reloaded = Reload(edited);
        Assert.Equal(DocumentKind.Article, reloaded.Kind);
        HasPage(reloaded, 160, 90, 5);
    }

    [Fact]
    public void A_Word_article_with_the_page_of_a_slide_is_still_an_article()
    {
        var edited = WithPage(DocxFile.New(PageSetup.Default, "es-ES"), 338.7, 190.5, 5);
        Assert.Equal(DocumentKind.Article, edited.Kind);

        var reloaded = Load(Save(edited));
        Assert.Equal(DocumentKind.Article, reloaded.Kind);
        HasPage(reloaded, 338.7, 190.5, 5);
    }

    [Fact]
    public void A_presentation_with_the_page_of_an_article_is_still_a_presentation()
    {
        var edited = WithPage(Read("[aspectratio=169]{beamer}"), 210, 297, 25);
        Assert.Equal(DocumentKind.Presentation, edited.Kind);

        var tex = LatexFile.Export(edited).Tex;
        Assert.StartsWith("\\documentclass[aspectratio=169]{beamer}", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("{geometry}", tex, StringComparison.Ordinal); // beamer ya lo carga: con otras opciones no compila.

        var reloaded = Reload(edited);
        Assert.Equal(DocumentKind.Presentation, reloaded.Kind);
        HasPage(reloaded, 210, 297, 25);
        HasPage(Reload(WithPage(reloaded, 160, 90, 12)), 160, 90, 12); // Otra vez: se sustituye, no se repite.
    }
}
