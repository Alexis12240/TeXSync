using TeXSync.Interop;
using Windows.Data.Pdf;
using Windows.Storage;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class PdfTests
{
    [Fact]
    public void PreviewLoadsAdjacentPagesFromOneRevisionAndClampsTheRequestedPage()
    {
        using var document = new DocumentSession();
        var revision = document.SetText("Primera\fSegunda\fTercera");

        var middle = document.RenderPdfPages(1, CancellationToken.None);
        Assert.Collection(new[] { middle.Previous, middle.Current, middle.Next },
            first => VerifyPage(first, 0, "Primera"),
            second => VerifyPage(second, 1, "Segunda"),
            third => VerifyPage(third, 2, "Tercera"));

        revision = document.SetText("Primera\fÚltima");
        var end = document.RenderPdfPages(20, CancellationToken.None);
        VerifyPage(end.Previous, 0, "Primera");
        VerifyPage(end.Current, 1, "Última");
        Assert.Equal(2u, end.Current.Count);
        Assert.Null(end.Next);
        Assert.Null(document.RenderPdfPages(0, CancellationToken.None).Previous);

        void VerifyPage(PdfPreview? page, uint number, string text)
        {
            Assert.NotNull(page);
            Assert.Equal(revision, page.Revision);
            Assert.Equal(number, page.Page);
            Assert.Contains(page.Rows, row => row.Text == text);
        }
    }

    [Fact]
    public void ACancelledPreviewRequestLeavesTheSessionUsable()
    {
        using var document = new DocumentSession();
        var revision = document.SetText("Documento");
        var cancelled = new CancellationToken(canceled: true);

        Assert.Throws<OperationCanceledException>(() => document.RenderPdfPages(0, cancelled));
        Assert.Equal(revision, document.RenderPdfPages(0, CancellationToken.None).Current.Revision);
    }

    [Fact]
    public async Task AnAnchoredFigureAppearsBetweenTextInPreviewAndExport()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-pdf-figure-");
        try
        {
            var source = Path.Combine(directory.FullName, "figura.png");
            File.WriteAllBytes(source, Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAQSURBVBhXY2Bg6P7PgBUAACQMAYuLa9I5AAAAAElFTkSuQmCC"));
            using var document = new DocumentSession();
            document.SetText("Antes de la figura\nDespués de la figura");
            document.InsertFigure("Antes de la figura", source, "Respuesta del sistema");
            File.Delete(source);
            var preview = document.RenderPdfPage(0);
            var image = Assert.Single(preview.Figures);
            var above = Assert.Single(preview.Rows, row => row.Text == "Antes de la figura");
            var caption = Assert.Single(preview.Rows, row => row.Text == "Respuesta del sistema");
            var below = Assert.Single(preview.Rows, row => row.Text == "Después de la figura");
            Assert.True(above.Baseline < image.Y);
            Assert.True(caption.Baseline > image.Y + image.Height);
            Assert.True(below.Baseline > caption.Baseline);
            Assert.Equal(2f / 3f, image.Width / image.Height, precision: 3);
            Assert.Null(document.HitTestPdf(preview, caption.X + 1, caption.Baseline - 2));
            Assert.NotNull(document.HitTestPdf(preview, below.X + 1, below.Baseline - 2));
            var path = Path.Combine(directory.FullName, "figura-exportada.pdf");
            document.SaveDocument(path);
            Assert.Matches(@"/Subtype\s*/Image\b", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path)));
            var documentFile = await StorageFile.GetFileFromPathAsync(path);
            var pdf = await PdfDocument.LoadFromFileAsync(documentFile);
            Assert.Equal(preview.Count, pdf.PageCount);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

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
        Assert.Equal(TsResultCode.StaleRevision,
            Assert.Throws<TeXSyncNativeException>(() => document.ReplacePdfText(hit.Value, "Edición anterior")).ResultCode);

        var changed = document.RenderPdfPage(0);
        Assert.Equal("Línea corregida", changed.Rows[0].Text);
        Assert.True(changed.Revision > original.Revision);
        Assert.Equal(1U, document.RenderPdfPage(1).Page);

        var directory = Directory.CreateTempSubdirectory("texsync-pdf-");
        try
        {
            var output = Path.Combine(directory.FullName, "documento.pdf");
            document.SaveDocument(output);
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
            document.SaveDocument(output);
            var previous = File.ReadAllBytes(output);

            document.SetText("Carácter sin fuente: 🐢");
            Assert.Equal(TsResultCode.UnsupportedGlyph,
                Assert.Throws<TeXSyncNativeException>(() => document.SaveDocument(output)).ResultCode);
            Assert.Equal(previous, File.ReadAllBytes(output));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
