using TeXSync.Interop;
using Windows.Data.Pdf;
using Windows.Storage;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class PdfTests
{
    [Fact]
    public async Task PreviewLineEditsAndPdfExportUseTheSamePagination()
    {
        using var document = new DocumentSession();
        document.SetText("Página inicial\n" + string.Concat(Enumerable.Repeat("Párrafo de prueba.\n", 60)));

        var original = document.RenderPdfPage(0);
        Assert.True(original.Count > 1);
        var first = original.Rows[0];
        Assert.Null(document.HitTestPdf(original, first.X - 12, first.Baseline - 2));
        var hit = document.HitTestPdf(original, first.X + 2, first.Baseline - 2);
        Assert.NotNull(hit);
        Assert.Equal("Página inicial", hit.Value.Text);
        Assert.StartsWith("Línea corregida\n", document.ReplacePdfText(hit.Value, "Línea corregida"));
        Assert.Throws<InvalidOperationException>(() => document.ReplacePdfText(hit.Value, "Edición anterior"));

        var changed = document.RenderPdfPage(0);
        Assert.Equal("Línea corregida", changed.Rows[0].Text);
        Assert.True(changed.Revision > original.Revision);
        Assert.Equal(1U, document.RenderPdfPage(1).Page);

        var directory = Directory.CreateTempSubdirectory("texsync-pdf-");
        try
        {
            var output = Path.Combine(directory.FullName, "documento.pdf");
            document.SaveOfficeText(output);
            var file = await StorageFile.GetFileFromPathAsync(output);
            var pdf = await PdfDocument.LoadFromFileAsync(file);
            Assert.Equal(changed.Count, pdf.PageCount);
            using var page = pdf.GetPage(0);
            Assert.InRange(page.Size.Width, 793, 795);
            Assert.InRange(page.Size.Height, 1122, 1124);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void UnsupportedGlyphCannotOverwriteAnExistingPdf()
    {
        using var document = new DocumentSession();
        var directory = Directory.CreateTempSubdirectory("texsync-glyph-");
        try
        {
            var output = Path.Combine(directory.FullName, "documento.pdf");
            document.SetText("Texto de prueba");
            document.SaveOfficeText(output);
            var previous = File.ReadAllBytes(output);

            document.SetText("Carácter sin fuente: 🐢");
            Assert.Throws<InvalidOperationException>(() => document.SaveOfficeText(output));
            Assert.Equal(previous, File.ReadAllBytes(output));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
