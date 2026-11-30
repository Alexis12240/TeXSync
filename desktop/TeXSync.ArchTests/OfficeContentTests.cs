using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Interop;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using W = DocumentFormat.OpenXml.Wordprocessing;
using Xunit;

namespace TeXSync.ArchTests;

public sealed class OfficeContentTests
{
    [Fact]
    public void WordImportKeepsTablePictureAndEquationWhenEditingLatexAndSaving()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-office-");
        try
        {
            var path = Path.Combine(folder.FullName, "informe.docx");
            var bitmap = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAQSURBVBhXY2Bg6P7PgBUAACQMAYuLa9I5AAAAAElFTkSuQmCC");
            using (var original = new DocumentSession())
            {
                original.SetText("Antes\nDespués");
                original.InsertClipboardFigure(5, bitmap);
                original.InsertFraction("Antes", "a+b", "2");
                original.SaveDocument(path);
            }
            using (var package = WordprocessingDocument.Open(path, true))
            {
                var row = new W.TableRow(new W.TableCell(new W.Paragraph(new W.Run(new W.Text("Periodo")))),
                    new W.TableCell(new W.Paragraph(new W.Run(new W.Text("Actividad")))));
                package.MainDocumentPart!.Document!.Body!.InsertAt(new W.Table(new W.TableProperties(),
                    new W.TableGrid(new W.GridColumn(), new W.GridColumn()), row), 1);
            }
            using var document = new DocumentSession();
            Assert.Equal("Antes\nDespués", document.ImportOfficeText(path));
            Assert.Equal(bitmap, Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Figure>()).Image);
            Assert.Contains(@"\frac{a+b}{2}", document.GetLatexSource());
            var table = Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Table>());
            Assert.Equal(new[] { "Periodo", "Actividad" }, table.Rows[0]);
            var latex = document.ReadLatexSource();
            Assert.Contains(@"\begin{tabular}{ll}", latex.Source);
            document.ApplyLatex(latex.Revision, latex.Source.Replace("Periodo & Actividad", "Fecha & Actividad"));
            Assert.Equal("Fecha", Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Table>()).Rows[0][0]);
            var page = document.RenderPdfPage(0);
            Assert.Contains(page.Rows, row => row.Text == "Fecha");
            Assert.Single(page.Figures);
            var cell = Assert.Single(page.Cells, cell => cell is { Row: 0, Column: 0 });
            var edited = document.EditCell(page.Revision, cell.Asset, 0, 0, "Fecha límite\nDiciembre");
            Assert.Equal(TsResultCode.StaleRevision,
                Assert.Throws<TeXSyncNativeException>(() => document.EditCell(page.Revision, cell.Asset, 0, 0, "Viejo")).ResultCode);
            Assert.Contains(@"\shortstack[l]{Fecha límite\\Diciembre} & Actividad", document.GetLatexSource());
            document.ApplyLatex(edited.Revision, document.GetLatexSource());
            Assert.Equal("Fecha límite\nDiciembre", Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Table>()).Rows[0][0]);

            var exported = Path.Combine(folder.FullName, "informe-editado.docx");
            document.SaveDocument(exported);
            using var opened = WordprocessingDocument.Open(exported, false);
            Assert.Empty(new OpenXmlValidator().Validate(opened));
            Assert.Contains("Fecha", opened.MainDocumentPart!.Document!.InnerText);
            Assert.Single(opened.MainDocumentPart!.ImageParts);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void PowerPointRoundTripKeepsEmbeddedPictureAndDrawingTableOnTheirSlide()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-pptx-content-");
        try
        {
            var path = Path.Combine(folder.FullName, "slides.pptx");
            using (var original = new DocumentSession())
            {
                original.SetText("Primera\n\nSegunda");
                original.SaveDocument(path);
            }
            var bitmap = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAIAAAADCAYAAAC56t6BAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAAQSURBVBhXY2Bg6P7PgBUAACQMAYuLa9I5AAAAAElFTkSuQmCC");
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                Replace("ppt/slides/slide2.xml", "</p:spTree>",
                    """<p:pic><p:nvPicPr><p:cNvPr id="3" name="Ilustración"/></p:nvPicPr><p:blipFill><a:blip r:embed="image"/></p:blipFill></p:pic><p:graphicFrame><a:graphic><a:graphicData><a:tbl><a:tr><a:tc><a:txBody><a:p><a:r><a:t>Dato</a:t></a:r></a:p></a:txBody></a:tc></a:tr></a:tbl></a:graphicData></a:graphic></p:graphicFrame></p:spTree>""");
                Replace("ppt/slides/_rels/slide2.xml.rels", "</Relationships>",
                    """<Relationship Id="image" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="../media/figure.png"/></Relationships>""");
                using var stream = archive.CreateEntry("ppt/media/figure.png").Open();
                stream.Write(bitmap);

                void Replace(string part, string before, string after)
                {
                    var entry = archive.GetEntry(part)!;
                    string xml;
                    using (var reader = new StreamReader(entry.Open()))
                    {
                        xml = reader.ReadToEnd();
                    }
                    entry.Delete();
                    using var writer = new StreamWriter(archive.CreateEntry(part).Open());
                    writer.Write(xml.Replace(before, after));
                }
            }
            using var document = new DocumentSession();
            document.ImportOfficeText(path);
            var slides = document.ReadPresentation();
            Assert.Equal(new[] { "Primera", "Segunda" }, slides.Slides);
            Assert.All(document.ReadAcademicElements(), item => Assert.True(item.TextPosition >= slides.Starts[1]));
            Assert.Equal(bitmap, Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Figure>()).Image);
            Assert.Equal("Dato", Assert.Single(document.ReadAcademicElements().OfType<AcademicElement.Table>()).Rows[0][0]);
            Assert.Contains(@"\includegraphics", document.GetLatexSource());

            var exported = Path.Combine(folder.FullName, "slides-exportadas.pptx");
            document.SaveDocument(exported);
            using (var package = PresentationDocument.Open(exported, false))
            {
                var errors = new OpenXmlValidator().Validate(package)
                    .Select(error => $"{error.Part?.Uri}: {error.Description}").Take(10).ToList();
                Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
                var presentation = package.PresentationPart!;
                var slideList = presentation.Presentation?.SlideIdList;
                Assert.NotNull(slideList);
                var slideIds = slideList.Elements<P.SlideId>().ToArray();
                Assert.Equal(2, slideIds.Length);
                var first = (SlidePart)presentation.GetPartById(slideIds[0].RelationshipId!.Value!);
                var second = (SlidePart)presentation.GetPartById(slideIds[1].RelationshipId!.Value!);
                var firstSlide = first.Slide;
                var secondSlide = second.Slide;
                Assert.NotNull(firstSlide);
                Assert.NotNull(secondSlide);
                Assert.Empty(firstSlide.Descendants<P.Picture>());
                Assert.Empty(firstSlide.Descendants<A.Table>());
                Assert.Single(secondSlide.Descendants<P.Picture>());
                Assert.Single(second.ImageParts);
                Assert.Equal("Dato", Assert.Single(secondSlide.Descendants<A.Table>()).InnerText);
            }

            using var reopened = new DocumentSession();
            reopened.ImportOfficeText(exported);
            Assert.Equal(slides.Slides.ToArray(), reopened.ReadPresentation().Slides.ToArray());
            Assert.Equal(bitmap, Assert.Single(reopened.ReadAcademicElements().OfType<AcademicElement.Figure>()).Image);
            Assert.Equal("Dato", Assert.Single(reopened.ReadAcademicElements().OfType<AcademicElement.Table>()).Rows[0][0]);

            var savedBytes = File.ReadAllBytes(exported);
            document.InsertFraction("Primera", "a+b", "2");
            Assert.Equal(TsResultCode.AcademicExportRequiresLatex,
                Assert.Throws<TeXSyncNativeException>(() => document.SaveDocument(exported)).ResultCode);
            Assert.Equal(savedBytes, File.ReadAllBytes(exported));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
