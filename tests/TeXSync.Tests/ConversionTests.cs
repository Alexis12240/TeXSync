using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Pasar un documento de un formato a otro a través del modelo.</summary>
public sealed class ConversionTests
{
    private static string Sample(string name)
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "TeXSync.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return Path.Combine(folder, "tests", "latex", name);
    }

    [Theory]
    [InlineData("articulo.tex")]
    [InlineData("apuntes.tex")]
    [InlineData("trozo.tex")]
    public void A_latex_file_becomes_a_valid_word_document_with_its_text(string name)
    {
        var tex = LatexFile.Load(Sample(name));

        var package = Save(tex);
        using (var word = WordprocessingDocument.Open(new MemoryStream(package), false))
        {
            Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(word, TestContext.Current.CancellationToken).Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}"));
        }

        var document = Load(package);
        // En Word, cada número de la bibliografía lleva sus corchetes, y una ecuación de bloque parte su párrafo.
        static string Text(Document document) => string.Join(' ', document.PlainText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal(Text(tex).Replace("[1, 2]", "[1], [2]", StringComparison.Ordinal), Text(document));
        Assert.Equal(tex.Blocks.OfType<Table>().Count(), document.Blocks.OfType<Table>().Count());
        Assert.Equal(Equations(tex), Equations(document));
        Assert.Equal(tex.Blocks.OfType<Paragraph>().Count(p => p.StyleId == "Heading1"), document.Blocks.OfType<Paragraph>().Count(p => p.StyleId is "Heading1" or "UnlistedHeading1"));
        var page = tex.Page ?? PageSetup.Default;
        Assert.Equal(page.Width.Points, document.Page!.Width.Points, 0.1);
        Assert.Equal(page.Margins.Left.Points, document.Page.Margins.Left.Points, 0.1);
    }

    private static int Equations(Document document) => document.Blocks.OfType<Paragraph>().Sum(p => p.Inlines.OfType<Equation>().Count());

    [Fact]
    public void Headers_lists_and_images_reach_word()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-conv").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "foto.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
            var path = Path.Combine(folder, "a.tex");
            File.WriteAllText(path, "\\documentclass{article}\n\\usepackage{fancyhdr}\n\\pagestyle{fancy}\\fancyhf{}\\fancyhead[L]{Cabecera}\n\\begin{document}\n\\begin{enumerate}\n\\item uno\n\\item dos\n\\end{enumerate}\n\\includegraphics[width=2in]{foto}\n\\end{document}\n");

            var document = Load(Save(LatexFile.Load(path)));

            Assert.Contains("Cabecera", string.Concat(document.Headers.Header!.Blocks.Select(b => b.PlainText)), StringComparison.Ordinal);
            var items = document.Blocks.OfType<Paragraph>().Where(p => p.List is not null).ToList();
            Assert.Equal(["uno", "dos"], items.Select(i => i.PlainText));
            Assert.True(document.Styles.Lists[items[0].List!.Value.List].IsNumbered(0));
            var image = Assert.Single(document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
            Assert.Equal(144, image.Width.Points, 1);
            Assert.NotNull(document.Resources.Find(image.ResourceId));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Word_to_latex_and_back_keeps_the_text()
    {
        var word = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX");
        word = word with
        {
            Blocks =
            [
                new Paragraph("Heading1", [new TextRun("Título & más")]),
                new Paragraph(null, [new TextRun("Con "), new TextRun("negrita", new RunFormat(Bold: true)), new TextRun(" y "), new Equation("a^2", false)]),
            ],
        };

        using var stream = new MemoryStream();
        Assert.Empty(LatexFile.Save(word, stream));
        var tex = LatexFile.Load(stream.ToArray());
        Assert.Contains("\\section", Encoding.UTF8.GetString(stream.ToArray()), StringComparison.Ordinal);

        var back = Load(Save(tex));
        Assert.Equal(word.PlainText.Trim(), back.PlainText.Trim());
        Assert.Contains(((Paragraph)back.Blocks[1]).Inlines, i => i is TextRun { Text: "negrita", Format.Bold: true });
        Assert.Equal("Heading1", ((Paragraph)back.Blocks[0]).StyleId);
    }
}
