using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Artículo o presentación: lo dice el formato o la clase al abrir, y la página no lo cambia (ADR-0033).</summary>
public sealed class DocumentKindTests
{
    public DocumentKindTests() => Headless.Start();

    private static Document Read(string documentClass, string preamble = "") =>
        LatexFile.Load(Encoding.UTF8.GetBytes("\\documentclass" + documentClass + "\n" + preamble + "\\begin{document}\nHola.\n\\end{document}\n"));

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
}
