using System.IO.Compression;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class WorkingProjectTests
{
    [Fact]
    public void WordTemplateTextBecomesEditableLatexWithoutModifyingTheTemplate()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-word-template-");
        try
        {
            var docx = Path.Combine(directory.FullName, "origen.docx");
            var template = Path.Combine(directory.FullName, "modelo.dotx");
            using var document = new DocumentSession();
            document.SetText("Introducción\nDatos del estudio");
            document.SaveDocument(docx);
            File.Copy(docx, template);
            using (var package = ZipFile.Open(template, ZipArchiveMode.Update))
            {
                var types = package.GetEntry("[Content_Types].xml")!;
                string xml;
                using (var input = new StreamReader(types.Open()))
                {
                    xml = input.ReadToEnd();
                }
                types.Delete();
                using var output = new StreamWriter(package.CreateEntry("[Content_Types].xml").Open());
                output.Write(xml.Replace("wordprocessingml.document.main+xml", "wordprocessingml.template.main+xml",
                    StringComparison.Ordinal));
            }
            var bytes = File.ReadAllBytes(template);
            using var imported = new DocumentSession();
            Assert.Equal("Introducción\nDatos del estudio", imported.ImportOfficeText(template));
            Assert.Contains("Datos del estudio", imported.GetLatexSource());
            Assert.Equal(bytes, File.ReadAllBytes(template));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ReopenRestoresEditableStateAndEmbeddedImageWithoutItsSourceFile()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-project-");
        try
        {
            var projectPath = Path.Combine(directory.FullName, "tesis.tsync");
            var imagePath = Path.Combine(directory.FullName, "figura.png");
            var image = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGNgAAIAAAUAAXpeqz8AAAAASUVORK5CYII=");
            File.WriteAllBytes(imagePath, image);

            using (var source = new DocumentSession())
            {
                source.SetText("Aquí comienza la tesis.");
                source.InsertCitation("Aquí", "Autora", "Título", "2026");
                source.InsertFraction("Aquí comienza la tesis.", "π", "x₂");
                source.InsertFigure("Aquí comienza la tesis.", imagePath, "Figura de control");
                source.SaveProject(projectPath, "Tesis — Control");
            }
            File.Delete(imagePath);

            using var reopened = new DocumentSession();
            var restored = reopened.OpenProject(projectPath);
            Assert.Equal("Tesis — Control", restored.Title);
            Assert.Equal("Aquí comienza la tesis.", restored.Text);
            var elements = reopened.ReadAcademicElements();
            Assert.Equal(image, Assert.IsType<AcademicElement.Figure>(elements[2]).Image);
            Assert.IsType<AcademicElement.Fraction>(elements[1]);
            Assert.Contains(@"Aquí~\cite{ref-1} comienza", reopened.GetLatexSource());

            var sourceAfterOpen = reopened.ReadLatexSource();
            reopened.ApplyLatex(sourceAfterOpen.Revision,
                sourceAfterOpen.Source.Replace("Aquí", "Prólogo. Aquí", StringComparison.Ordinal));
            reopened.SaveProject(projectPath, "Tesis corregida");
            var updated = reopened.OpenProject(projectPath);
            Assert.Equal("Tesis corregida", updated.Title);
            Assert.StartsWith("Prólogo.", updated.Text);
            var bundle = Path.Combine(directory.FullName, "tesis.zip");
            reopened.SaveDocument(bundle);
            using var zip = ZipFile.OpenRead(bundle);
            Assert.NotNull(zip.GetEntry("figuras/figura-3.png"));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void OpeningAnInvalidProjectLeavesTheCurrentDocumentUnchanged()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-invalid-");
        try
        {
            var path = Path.Combine(directory.FullName, "invalido.tsync");
            File.WriteAllText(path, "contenido incompleto");
            using var document = new DocumentSession();
            document.SetText("Texto activo");
            var before = document.ReadLatexSource();
            Assert.Equal(TsResultCode.InvalidDocument,
                Assert.Throws<TeXSyncNativeException>(() => document.OpenProject(path)).ResultCode);
            Assert.Equal(before, document.ReadLatexSource());
            document.SaveProject(path, "Original");
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(TsResultCode.InvalidDocument,
                Assert.Throws<TeXSyncNativeException>(() => document.SaveProject(path, "título\ninválido")).ResultCode);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            document.SetText("Otra versión");
            document.OpenProject(path);
            Assert.Equal(TsResultCode.StaleRevision,
                Assert.Throws<TeXSyncNativeException>(() => document.ApplyLatex(before.Revision, before.Source)).ResultCode);
            Assert.Equal("Texto activo", document.Render(400).Text);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void ApplyingLatexEditsTextAndAnEquationWithoutLosingItsCitation()
    {
        using var document = new DocumentSession();
        document.SetText("Área & forma.\nResultado\tfinal.");
        document.InsertCitation("Área & forma", "Autora", "Control", "2026");
        document.InsertEquation("Área & forma.\nResultado\tfinal.", "E = mc²");

        var original = document.ReadLatexSource();
        Assert.Equal("Área & forma.\nResultado\tfinal.", document.ApplyLatex(original.Revision, original.Source));
        Assert.Equal(original, document.ReadLatexSource());
        var edited = original.Source.Replace("Resultado", "Medición", StringComparison.Ordinal)
            .Replace("E=mc^{2}", @"\frac{\pi}{x_3}", StringComparison.Ordinal);
        Assert.Equal("Área & forma.\nMedición\tfinal.", document.ApplyLatex(original.Revision, edited.TrimEnd('\n')));
        var formula = Assert.IsType<AcademicElement.Fraction>(document.ReadAcademicElements()[1]);
        Assert.Equal("π", formula.Numerator);
        Assert.Equal("x₃", formula.Denominator);
        Assert.Contains(@"Área \& forma~\cite{ref-1}", document.GetLatexSource());

        var applied = document.ReadLatexSource();
        Assert.Throws<InvalidOperationException>(() => document.ApplyLatex(applied.Revision,
            applied.Source.Replace("Medición", @"\input{otro}", StringComparison.Ordinal)));
        Assert.Throws<InvalidOperationException>(() => document.ApplyLatex(applied.Revision,
            applied.Source.Replace(@"\cite{ref-1}", "", StringComparison.Ordinal)));
        Assert.Equal(applied, document.ReadLatexSource());

        document.SetText("Cambio posterior.");
        Assert.Equal(TsResultCode.StaleRevision,
            Assert.Throws<TeXSyncNativeException>(() => document.ApplyLatex(applied.Revision, applied.Source)).ResultCode);
        Assert.Equal("Cambio posterior.", document.Render(400).Text);
    }
}
