using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class DocumentSurfaceTests
{
    [Fact]
    public void EditingOneSlideUpdatesTheCanonicalTextAndPowerPointExport()
    {
        using var document = new DocumentSession();
        document.SetText("Uno (α)\nDetalles\n\nDos\n\nTres");
        var initial = document.ReadPresentation();
        Assert.Equal(new[] { "Uno (α)\nDetalles", "Dos", "Tres" }, initial.Slides);

        Assert.Throws<InvalidOperationException>(() =>
            document.EditPresentationSlide(initial.Revision, 1, "Dos\n\nInserción accidental"));
        Assert.Equal(initial.Revision, document.ReadPresentation().Revision);
        Assert.Equal("Uno (α)\nDetalles\n\nSegundo\nMás texto\n\nTres",
            document.EditPresentationSlide(initial.Revision, 1, "Segundo\r\nMás texto"));
        Assert.Equal(TsResultCode.StaleRevision,
            Assert.Throws<TeXSyncNativeException>(() => document.EditPresentationSlide(initial.Revision, 0, "Revisión anterior")).ResultCode);

        var directory = Directory.CreateTempSubdirectory("texsync-slides-");
        try
        {
            var path = Path.Combine(directory.FullName, "defensa.pptx");
            document.SaveDocument(path);
            using var reopened = new DocumentSession();
            reopened.ImportOfficeText(path);
            Assert.Equal(document.ReadPresentation().Slides, reopened.ReadPresentation().Slides);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Tesis: avance / revisión", "Tesis avance revisión")]
    [InlineData("CON", "TeXSync CON")]
    [InlineData("   ...", "Documento TeXSync")]
    [InlineData("Proyecto final", "Proyecto final")]
    public void TheDocumentTitleSuggestsAnEditableWindowsFileName(string title, string expected) =>
        Assert.Equal(expected, DocumentFileName.Suggest(title));
}
