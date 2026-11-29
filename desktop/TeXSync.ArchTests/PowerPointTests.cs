using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Presentation;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Interop;
using Xunit;
using DrawingText = DocumentFormat.OpenXml.Drawing.Text;

namespace TeXSync.ArchTests;

public sealed class PowerPointTests
{
    [Fact]
    public void ExportedPresentationIsValidOpenXmlAndRetainsOrderedText()
    {
        var directory = Directory.CreateTempSubdirectory("texsync-pptx-");
        try
        {
            var path = Path.Combine(directory.FullName, "prueba.PPTX");
            const string original = "Introducción & ensayo\nDatos: <23,5>\n\n  Conclusión 🐢  ";
            using var document = new DocumentSession();
            document.SetText(original);
            document.SaveOfficeText(path);

            using (var deck = PresentationDocument.Open(path, isEditable: false))
            {
                var errors = new OpenXmlValidator().Validate(deck)
                    .Select(error => $"{error.Part?.Uri}: {error.Description}").Take(10).ToList();
                Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));

                var presentation = deck.PresentationPart!;
                var slideList = presentation.Presentation?.SlideIdList;
                Assert.NotNull(slideList);
                var slides = slideList.Elements<SlideId>()
                    .Select(id => (SlidePart)presentation.GetPartById(id.RelationshipId!.Value!))
                    .Select(slide => slide.Slide!.Descendants<DrawingText>().Select(text => text.Text).ToArray())
                    .ToArray();
                Assert.Collection(slides,
                    slide => Assert.Equal<string>(["Introducción & ensayo", "Datos: <23,5>"], slide),
                    slide => Assert.Equal<string>(["  Conclusión 🐢  "], slide));
            }

            using var imported = new DocumentSession();
            Assert.Equal(original, imported.ImportOfficeText(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
