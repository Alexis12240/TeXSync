using System.IO.Compression;
using System.Xml.Linq;
using TeXSync.Interop;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class ProjectFolderTests
{
    [Fact]
    public void WorkspacePersistsSourceAndResourcesAndReopensWithItsImages()
    {
        var scratch = Directory.CreateTempSubdirectory("texsync-workspace-");
        try
        {
            using var document = new DocumentSession();
            document.SetText("Antes\nDespués");
            var path = Path.Combine(scratch.FullName, "Proyecto");
            document.SaveProject(path, "Proyecto", createWorkspace: true);
            var source = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAQSURBVBhXY2Bg6P7PgBUAACQMAYuLa9I5AAAAAElFTkSuQmCC");
            document.InsertClipboardFigure(5, source);
            document.SaveProject(path, "Proyecto");

            var asset = Path.Combine(path, "figuras", "figura-1.png");
            Assert.Equal(source, File.ReadAllBytes(asset));
            Assert.Contains("figuras/figura-1.png", File.ReadAllText(Path.Combine(path, "documento.tex")));
            Assert.Equal(TsResultCode.IoError,
                Assert.Throws<TeXSyncNativeException>(() => document.SaveProject(path, "Otro", createWorkspace: true)).ResultCode);

            using var opened = new DocumentSession();
            Assert.Equal("Proyecto", opened.OpenProject(path).Title);
            var page = opened.RenderPdfPage(0);
            opened.CropFigure(page.Revision, 0, 50, 0, 0, 0);
            opened.SaveProject(Path.Combine(path, "proyecto.tsync"), "Proyecto");
            var cropped = Assert.Single(opened.RenderPdfPage(0).Figures);
            Assert.Equal(1f / 3f, cropped.Width / cropped.Height, precision: 3);
            Assert.Equal(Assert.IsType<AcademicElement.Figure>(Assert.Single(opened.ReadAcademicElements())).Image,
                File.ReadAllBytes(asset));
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [Fact]
    public void ExternalSourceAndItsReferencedGraphicArePreservedInTheWorkspace()
    {
        var scratch = Directory.CreateTempSubdirectory("texsync-external-workspace-");
        try
        {
            using var document = new DocumentSession();
            var imports = Directory.CreateDirectory(Path.Combine(scratch.FullName, "Original"));
            byte[] graphic = [1, 2, 3];
            File.WriteAllBytes(Path.Combine(imports.FullName, "diagram.jpg"), graphic);
            var path = Path.Combine(scratch.FullName, "Proyecto");
            const string source = "\\documentclass{article}\n\\usepackage{graphicx}\n\\begin{document}\\includegraphics{diagram.jpg}\\end{document}\n";
            document.SaveProject(path, "Fuente original", createWorkspace: true, externalSource: source, resources: imports.FullName);
            Assert.Equal(source, File.ReadAllText(Path.Combine(path, "documento.tex")));
            Assert.Equal(graphic, File.ReadAllBytes(Path.Combine(path, "diagram.jpg")));
            using var reopened = new DocumentSession();
            var restored = reopened.OpenProject(Path.Combine(path, "proyecto.tsync"));
            Assert.Equal("Fuente original", restored.Title);
            Assert.Equal(source, restored.ExternalSource);
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }

    [Fact]
    public void ManualPageBreakSurvivesWordLatexAndThePagedRenderer()
    {
        var scratch = Directory.CreateTempSubdirectory("texsync-page-break-");
        try
        {
            using var document = new DocumentSession();
            document.SetText("Primera\fSegunda");
            Assert.Contains(@"\newpage{}", document.GetLatexSource());
            Assert.Equal(2u, document.RenderPdfPage(0).Count);
            Assert.Contains(document.RenderPdfPage(1).Rows, row => row.Text == "Segunda");
            Assert.Equal(new[] { "Primera", "Segunda" }, document.ReadPresentation().Slides);

            var output = Path.Combine(scratch.FullName, "documento.docx");
            document.SaveDocument(output);
            using var archive = ZipFile.OpenRead(output);
            using var stream = archive.GetEntry("word/document.xml")!.Open();
            var xml = XDocument.Load(stream);
            XNamespace word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            Assert.Contains(xml.Descendants(word + "br"), node => (string?)node.Attribute(word + "type") == "page");
        }
        finally
        {
            scratch.Delete(recursive: true);
        }
    }
}
