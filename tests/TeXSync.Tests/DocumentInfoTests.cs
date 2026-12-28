using System.Text;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Pdf;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>El título, el autor, el asunto y las palabras clave del archivo.</summary>
public sealed class DocumentInfoTests
{
    private static readonly DocumentInfo Info = new("Costos & 50 % de «avance»", "Ana Peña", "Informe {final}", "acero; costo_total, obra");

    private static Document Article => DocxFile.New(PageSetup.Default, "es-MX") with { Info = Info, Blocks = [new Paragraph("Heading1", [new TextRun("Uno")])] };

    [Theory]
    [InlineData(DocumentFile.Word)]
    [InlineData(DocumentFile.Latex)]
    [InlineData(DocumentFile.PowerPoint)]
    public void The_properties_go_with_the_document_to_every_format_and_back(string format) => Headless.Run(() =>
    {
        var there = Reopened(Article, format);
        Assert.Equal(Info, there.Info);
        Assert.Equal(Info, Reopened(there, DocumentFile.Word).Info);
    });

    [Fact]
    public async Task The_pdf_carries_them_too()
    {
        Headless.Start();
        using var output = new MemoryStream();
        await PdfExport.WriteAsync(Article, output, "nombre del archivo");
        Assert.Equal(Info, PdfImport.Load(output.ToArray()).Info);
    }

    [Fact]
    public void Saving_without_changing_them_leaves_the_package_as_it_was()
    {
        using var first = new MemoryStream();
        DocxFile.Save(Article, first);
        Assert.Empty(Packages.SchemaErrorList(first.ToArray()));
        using var second = new MemoryStream();
        DocxFile.Save(DocxFile.Load(new MemoryStream(first.ToArray())), second);
        Assert.Equal(first.ToArray(), second.ToArray());
    }

    [Fact]
    public void Without_hypersetup_latex_gives_its_title_and_its_first_author()
    {
        var tex = "\\documentclass{article}\\title{Hornos \\& \\textbf{control}}\\author{Ana Peña\\thanks{Beca} \\and Luis Gil}\\begin{document}\\maketitle\\end{document}";
        Assert.Equal(new DocumentInfo("Hornos & control", "Ana Peña"), DocumentFile.Load(Encoding.UTF8.GetBytes(tex), "a.tex", null).Info);
    }

    private static Document Reopened(Document document, string format)
    {
        using var stream = new MemoryStream();
        DocumentFile.Save(document, stream, "a" + format);
        return DocumentFile.Load(stream.ToArray(), "a" + format, null);
    }
}
