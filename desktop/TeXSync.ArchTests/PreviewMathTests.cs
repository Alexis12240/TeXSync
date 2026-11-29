using System.IO.Compression;
using System.Xml.Linq;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class PreviewMathTests
{
    [Fact]
    public void LatexDisplayFractionProjectsToPdfAndNativeWordMath()
    {
        using var document = new DocumentSession();
        document.SetText("Antes. Después.");
        var source = document.ReadLatexSource();
        var changed = source.Source.Replace("Antes. Después.", @"Antes.\[\frac{3}{7}\] Después.");
        Assert.Equal("Antes. Después.", document.ApplyLatex(source.Revision, changed));
        var fraction = Assert.IsType<AcademicElement.Fraction>(Assert.Single(document.ReadAcademicElements()));
        Assert.Equal("3", fraction.Numerator);
        Assert.Equal("7", fraction.Denominator);
        var page = document.RenderPdfPage(0);
        Assert.Contains(page.Rows, row => row.Text == "3");
        Assert.Contains(page.Rows, row => row.Text == "7");

        var directory = Directory.CreateTempSubdirectory("texsync-preview-math-");
        try
        {
            var pdfPath = Path.Combine(directory.FullName, "equation.pdf");
            document.SaveDocument(pdfPath);
            Assert.True(new FileInfo(pdfPath).Length > 0);
            var wordPath = Path.Combine(directory.FullName, "equation.docx");
            document.SaveDocument(wordPath);
            using var archive = ZipFile.OpenRead(wordPath);
            using var data = archive.GetEntry("word/document.xml")!.Open();
            var xml = XDocument.Load(data);
            XNamespace math = "http://schemas.openxmlformats.org/officeDocument/2006/math";
            var equation = Assert.Single(xml.Descendants(math + "oMath"));
            var structure = Assert.Single(equation.Elements(math + "f"));
            Assert.Equal("3", structure.Element(math + "num")?.Value);
            Assert.Equal("7", structure.Element(math + "den")?.Value);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
