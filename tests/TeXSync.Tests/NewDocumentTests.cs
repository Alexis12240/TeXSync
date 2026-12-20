using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Documento nuevo en blanco: estilos de Word, página según la región y un paquete válido al guardarlo.</summary>
public sealed class NewDocumentTests
{
    public NewDocumentTests() => Headless.Start();

    /// <summary>PNG de 1 × 1.</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>Errores de esquema de todas las partes del paquete (no solo de la principal).</summary>
    private static List<string> PackageErrors(byte[] package)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(package), false);
        return [.. new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(doc)
            .Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}")];
    }

    [Fact]
    public void A_new_document_has_one_empty_paragraph_word_styles_and_the_region_page()
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX");

        var paragraph = Assert.IsType<Paragraph>(Assert.Single(document.Blocks));
        Assert.Equal(string.Empty, paragraph.PlainText);
        Assert.Equal(PageSetup.Default.Fingerprint, document.Page!.Fingerprint);
        Assert.Equal(11, document.Styles.DefaultParagraph.FontSize);
        Assert.Equal([1, 2, 3], document.Styles.Paragraphs.Values.Where(s => s.HeadingLevel is not null).Select(s => s.HeadingLevel!.Value).Order());
        Assert.Contains(document.Styles.Gallery(), s => s.Name == "Title");

        var a4 = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES").Page!;
        Assert.Equal(210, a4.Width.Inches * 25.4, 0.1);
        Assert.Equal(297, a4.Height.Inches * 25.4, 0.1);
        Assert.Equal(Length.FromInches(1), a4.Margins.Left);
    }

    [Fact]
    public void An_untouched_new_document_saves_a_valid_package()
    {
        var saved = Save(DocxFile.New(PageSetup.ForRegion("US"), "en-US"));

        Assert.Empty(PackageErrors(saved));
        Assert.Single(Load(saved).Blocks);
    }

    [Fact]
    public void A_new_document_edited_with_every_tool_saves_valid_and_reopens_the_same()
    {
        var document = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var start = new TextPosition(BlockPath.Top(0), 0);

        // Título, párrafo y lista.
        (document, var caret) = document.InsertText(start, "Informe");
        document = document.SetStyle(start, caret, "Heading1");
        (document, caret) = document.SplitParagraph(caret);
        (document, caret) = document.InsertText(caret, "Primer punto");
        document = document.ToggleList(caret, caret, numbered: true);
        (document, caret) = document.SplitParagraph(caret);
        (document, caret) = document.InsertText(caret, "Texto con imagen ");

        // Imagen, tabla y pie de página.
        var (resources, id) = document.Resources.Add(new Resource("image/png", Png), "png");
        document = document with { Resources = resources };
        (document, caret) = document.InsertInline(caret, new Image(id, Length.FromInches(1), Length.FromInches(1)));
        (document, caret) = document.InsertTable(caret, 2, 2, Length.FromInches(6));
        (document, _) = document.InsertText(caret, "Celda");
        var (withFooter, footer) = document.AddStory(null, HeaderSlot.Footer);
        document = withFooter.WithStory(footer, withFooter.StoryDocument(footer).InsertText(start, "Pie").Document).Document;

        var saved = Save(document);
        Assert.Empty(PackageErrors(saved));

        var reloaded = Load(saved);
        Assert.Equal(document.PlainText, reloaded.PlainText);
        Assert.Equal("Heading1", reloaded.ParagraphAt(BlockPath.Top(0)).StyleId);
        Assert.NotNull(reloaded.ParagraphAt(BlockPath.Top(1)).List);
        Assert.Contains(reloaded.Blocks, b => b is Table);
        Assert.Single(reloaded.Paragraphs().Select(reloaded.ParagraphAt).SelectMany(p => p.Inlines).OfType<Image>());
        Assert.Equal("Pie", reloaded.Headers.Footer!.Blocks[0].PlainText);

        // Abierto de nuevo y sin cambios, se guarda igual.
        Assert.Equal(saved, Save(reloaded));
    }

    [Fact]
    public void The_editor_types_into_a_new_document_on_a_single_page()
    {
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        Assert.Single(editor.Pages);

        editor.Type("Hola");
        editor.Enter();
        editor.Type("mundo");
        editor.InsertTable(2, 3);

        Assert.Equal("Hola", editor.Document.Blocks[0].PlainText);
        Assert.Equal("mundo", editor.Document.Blocks[1].PlainText);
        Assert.Contains(editor.Document.Blocks, b => b is Table);
        Assert.Single(editor.Pages);
        Assert.Empty(PackageErrors(Save(editor.Document)));
    }
}
