using System.IO.Compression;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class AcademicTests
{
    [Fact]
    public void LatexBundlePreservesMediaEquationsCitationAnchorsAndEscapesText()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-latex-");
        try
        {
            var image = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAQSURBVBhXY2Bg6P7PgBUAACQMAYuLa9I5AAAAAElFTkSuQmCC");
            var imagePath = Path.Combine(directory.FullName, "figura.png");
            File.WriteAllBytes(imagePath, image);
            using var document = new DocumentSession();
            document.SetText("Área & forma\r\nResultado final.");
            document.InsertCitation("Área & forma\r\nResultado", "Ana & Luis", "Control #1", "2026");
            document.InsertEquation("Área & forma", "E = mc²");
            document.InsertFraction("Área & forma", "π", "x₁");
            document.InsertSquareRoot("Área & forma", "y³");
            document.InsertFigure("Área & forma", imagePath, "Curva 100%");
            File.Delete(imagePath);

            document.SetText("Datos: Área & forma\r\nResultado final.");
            var elements = document.ReadAcademicElements();
            Assert.Equal(5, elements.Count);
            var asset = Assert.IsType<AcademicElement.Figure>(elements[4]);
            Assert.Equal(image, asset.Image);
            Assert.Equal("figuras/figura-5.png", asset.LatexPath);
            Assert.Equal((uint)System.Text.Encoding.UTF8.GetByteCount("Datos: Área & forma"), asset.TextPosition);
            Assert.True(elements[0].TextPosition > asset.TextPosition);
            var source = document.GetLatexSource();
            Assert.Contains(@"Datos: Área \& forma", source);
            Assert.Contains(@"Resultado~\cite{ref-1} final.", source);
            Assert.Contains(@"\textit{Control \#1} (2026)", source);
            Assert.Contains(@"E=mc^{2}", source);
            Assert.Contains(@"\frac{\pi }{x_{1}}", source);
            Assert.Contains(@"\sqrt{y^{3}}", source);
            Assert.Contains(@"\caption{Curva 100\%}", source);

            Assert.Equal(TsResultCode.InvalidAcademicContent,
                Assert.Throws<TeXSyncNativeException>(() => document.InsertEquation("", @"\input")).ResultCode);
            Assert.Equal(5, document.ReadAcademicElements().Count);

            var archivePath = Path.Combine(directory.FullName, "proyecto.zip");
            document.SaveDocument(archivePath);
            using var archive = ZipFile.OpenRead(archivePath);
            using var sourceFile = new StreamReader(archive.GetEntry("documento.tex")!.Open());
            Assert.Equal(source, sourceFile.ReadToEnd());
            Assert.Contains("{" + asset.LatexPath + "}", source);
            using var figure = archive.GetEntry(asset.LatexPath)!.Open();
            using var contents = new MemoryStream();
            figure.CopyTo(contents);
            Assert.Equal(image, contents.ToArray());

            var pdfPath = Path.Combine(directory.FullName, "documento.pdf");
            document.SaveDocument(pdfPath);
            Assert.True(File.Exists(pdfPath));
            document.RemoveAcademicElement(0);
            Assert.DoesNotContain(@"\cite{", document.GetLatexSource());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void AReferenceAtTheEndStaysWithTheCitedTextWhenWritingContinues()
    {
        using var document = new DocumentSession();
        document.SetText("Término");
        document.InsertCitation("Término", "Autora", "Título", "2026");
        document.SetText("Término seguido de texto");
        Assert.Contains(@"Término~\cite{ref-1} seguido de texto", document.GetLatexSource());
    }
}
