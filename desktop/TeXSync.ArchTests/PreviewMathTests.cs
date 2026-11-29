using System.IO.Compression;
using System.Xml.Linq;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class PreviewMathTests
{
    [Fact]
    public void SuccessivePreviewEditsPublishWithFreshRevisions()
    {
        using var document = new DocumentSession();
        document.SetText("Control");
        var page = document.RenderPdfPage(0);
        var target = document.HitTestPdf(page, page.Rows[0].X + 1, page.Rows[0].Baseline - 2);
        Assert.True(target.HasValue);
        var initial = target.GetValueOrDefault();

        var first = document.UpdatePdfText(initial, "Edición");
        var range = new PdfTextSelection(first.Revision, initial.Start,
            initial.Start + (uint)System.Text.Encoding.UTF8.GetByteCount("Edición"), "Edición");
        var next = document.UpdatePdfText(range, "Edición en vivo");
        Assert.Contains("Edición en vivo", document.ReadLatexSource().Source);

        var slide = document.UpdateSlideText(next.Revision, 0, "Diapositiva");
        document.UpdateSlideText(slide.Revision, 0, "Diapositiva actualizada");
        Assert.Contains("Diapositiva actualizada", document.ReadLatexSource().Source);
    }

    [Fact]
    public void PidEquationAfterAnExistingFractionSynchronizesAndSurvivesProjectSave()
    {
        using var document = new DocumentSession();
        document.SetText("Texto escrito sobre la hoja");
        document.InsertFraction("Texto escrito sobre la hoja", "3", "7");
        var (revision, original) = document.ReadLatexSource();
        var changed = original.Replace("Texto escrito sobre la hoja\n\n", "Texto escrito sobre la hoja\nesto es una prueba\n", StringComparison.Ordinal);
        const string pid = @"u(t) = K_p e(t) + K_i \int e(t)\,dt + K_d \frac{de(t)}{dt}";
        changed = changed.Replace(@"\end{document}", $"\\begin{{equation}}\n{pid}\n\\end{{equation}}\n\n\\end{{document}}", StringComparison.Ordinal);
        Assert.Contains("esto es una prueba", document.ApplyLatex(revision, changed));
        var source = document.ReadLatexSource().Source;
        Assert.Contains(@"K_{p}", source);
        Assert.Contains(@"\frac{de(t)}{dt}", source);
        Assert.Contains(document.RenderPdfPage(0).Rows, row => row.Text.Contains("∫"));

        var directory = Directory.CreateTempSubdirectory("texsync-pid-");
        try
        {
            var project = Path.Combine(directory.FullName, "pid.tsync");
            document.SaveProject(project, "Control PID");
            using var reopened = new DocumentSession();
            var restored = reopened.OpenProject(project);
            Assert.Equal("Control PID", restored.Title);
            Assert.Equal(source, reopened.ReadLatexSource().Source);

            var pdfPath = Path.Combine(directory.FullName, "pid.pdf");
            reopened.SaveDocument(pdfPath);
            Assert.True(new FileInfo(pdfPath).Length > 0);
            var wordPath = Path.Combine(directory.FullName, "pid.docx");
            reopened.SaveDocument(wordPath);
            using var archive = ZipFile.OpenRead(wordPath);
            using var data = archive.GetEntry("word/document.xml")!.Open();
            var xml = XDocument.Load(data);
            XNamespace math = "http://schemas.openxmlformats.org/officeDocument/2006/math";
            Assert.Equal(new[] { "p", "i", "d" }, xml.Descendants(math + "sub").Select(part => part.Value));
            Assert.Equal(2, xml.Descendants(math + "f").Count());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
