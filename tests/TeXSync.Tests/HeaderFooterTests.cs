using TeXSync.Fidelity;
using Avalonia;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Encabezados y pies editables: texto, imágenes y nuevos, guardados en sus propias partes.</summary>
public sealed class HeaderFooterTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    public HeaderFooterTests() => Headless.Start();

    private static string Texts(PageStory story) =>
        string.Concat(story.Items.OfType<TextPrimitive>().SelectMany(l => l.Line.TextRuns).Select(r => r.Text.ToString())).TrimEnd('\r', '\n', '\u00B6', ' ');

    /// <summary>PNG de 1 × 1.</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static Document EditStory(Document document, HeaderFooter story, Func<Document, Document> edit) =>
        document.WithStory(story, edit(document.StoryDocument(story))).Document;

    [Fact]
    public void An_edited_header_is_saved_in_its_part_and_the_body_stays_byte_for_byte()
    {
        var document = Load(Features);
        var header = document.Headers.Header!;
        var edited = EditStory(document, header, d => d.InsertText(new TextPosition(BlockPath.Top(0), "Encabezado".Length), " editado").Document);
        Assert.Equal("Encabezado editado TeXSync", edited.Headers.Header!.Blocks[0].PlainText);

        var saved = Save(edited);
        Assert.Empty(SchemaErrorList(saved));
        Assert.Equal(DocumentXml(Features), DocumentXml(saved));
        var reloaded = Load(saved);
        Assert.Equal("Encabezado editado TeXSync", reloaded.Headers.Header!.Blocks[0].PlainText);

        // Sin cambios, el encabezado vuelve a guardarse igual.
        Assert.Equal(Save(reloaded), Save(Load(Save(reloaded))));
    }

    [Fact]
    public void A_new_footer_and_a_first_page_header_get_their_own_parts_and_references()
    {
        var document = Load(Features);
        var (withFooter, footer) = document.AddStory(null, HeaderSlot.Footer);
        withFooter = EditStory(withFooter, footer, d => d.InsertText(new TextPosition(BlockPath.Top(0), 0), "Pie nuevo").Document);
        var (withFirst, first) = withFooter.SetTitlePage(null, true).AddStory(null, HeaderSlot.FirstHeader);
        withFirst = EditStory(withFirst, first, d => d.InsertText(new TextPosition(BlockPath.Top(0), 0), "Portada").Document);

        var saved = Save(withFirst);
        Assert.Empty(SchemaErrorList(saved));
        var reloaded = Load(saved);
        Assert.Equal("Pie nuevo", reloaded.Headers.Footer!.Blocks[0].PlainText);
        Assert.Equal("Portada", reloaded.Headers.FirstHeader!.Blocks[0].PlainText);
        Assert.Equal("Encabezado TeXSync", reloaded.Headers.Header!.Blocks[0].PlainText);
        Assert.True(reloaded.Headers.TitlePage);
        Assert.Contains("titlePg", DocumentXml(saved));
    }

    [Fact]
    public void An_image_in_a_header_gets_a_relationship_from_the_header_part()
    {
        var document = Load(Features);
        var header = document.Headers.Header!;
        var edited = EditStory(document, header, d =>
        {
            var (resources, id) = d.Resources.Add(new Resource("image/png", Png), "png");
            return (d with { Resources = resources }).InsertInline(new TextPosition(BlockPath.Top(0), 0), new Image(id, Length.FromInches(0.5), Length.FromInches(0.5))).Document;
        });

        var saved = Save(edited);
        Assert.Empty(SchemaErrorList(saved));
        var reloaded = Load(saved);
        var image = Assert.Single(reloaded.Headers.Header!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
        Assert.Equal(Png, reloaded.Resources.Find(image.ResourceId)!.Bytes.ToArray());
    }

    [Fact]
    public void Double_click_edits_the_header_in_place_dims_the_body_and_undoes()
    {
        var editor = new DocumentEditor(Load(Features));
        var body = editor.Whole.Blocks;
        var page = editor.Pages[0];

        Assert.True(editor.DoubleClick(0, new Point(page.Content.Left + 2, page.Header.Items[0].Bounds.Center.Y)));
        Assert.True(editor.InHeaderFooter);
        Assert.False(editor.InFooter);
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Type(" 2026");

        Assert.Equal("Encabezado TeXSync 2026", editor.Whole.Headers.Header!.Blocks[0].PlainText);
        Assert.Equal(body, editor.Whole.Blocks);
        Assert.Contains("2026", Texts(editor.Pages[0].Header));
        Assert.Equal(0, editor.CaretBox()!.Value.Page);

        // Un clic en el cuerpo no saca del encabezado; doble clic sí, con el cursor donde estaba.
        var inBody = new Point(page.Content.Center.X, page.Content.Center.Y);
        editor.Press(0, inBody, extend: false);
        Assert.True(editor.InHeaderFooter);
        Assert.True(editor.DoubleClick(0, inBody));
        Assert.False(editor.InHeaderFooter);
        Assert.Equal(new TextPosition(BlockPath.Top(0), 0), editor.Caret);

        editor.Undo();
        Assert.Equal("Encabezado TeXSync", editor.Whole.Headers.Header!.Blocks[0].PlainText);
    }

    [Fact]
    public void A_new_footer_with_a_page_number_shows_each_page_and_saves_as_a_field()
    {
        var editor = new DocumentEditor(Load(Features) with { Blocks = [new Paragraph(null, [new TextRun("Uno")]), new Paragraph(null, [new TextRun("\fDos")])] });
        Assert.Null(editor.Pages[0].Footer.Story);
        var page = editor.Pages[0];
        Assert.True(editor.DoubleClick(0, new Point(page.Content.Left + 2, page.Size.Height - 30)));
        Assert.True(editor.InFooter);
        editor.Type("Página ");
        editor.InsertPageNumber();
        editor.Type(" de 2");

        Assert.Equal(2, editor.Pages.Length);
        Assert.Equal("Página 1 de 2", Texts(editor.Pages[0].Footer));
        Assert.Equal("Página 2 de 2", Texts(editor.Pages[1].Footer));

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        var footer = Load(saved).Headers.Footer!;
        Assert.Equal("Página 1 de 2", footer.Blocks[0].PlainText);
        Assert.Equal("PAGE", Assert.Single(((Paragraph)footer.Blocks[0]).Inlines, i => i.Field is not null).Field!.Trim());
    }

    [Fact]
    public void Different_first_page_gives_the_first_page_its_own_empty_header()
    {
        var editor = new DocumentEditor(Load(Features) with { Blocks = [new Paragraph(null, [new TextRun("Uno")]), new Paragraph(null, [new TextRun("\fDos")])] });
        editor.EditHeaderFooter(0, footer: false);
        editor.SetDifferentFirstPage(true);

        Assert.True(editor.DifferentFirstPage);
        Assert.Equal(string.Empty, Texts(editor.Pages[0].Header));
        Assert.Equal("Encabezado TeXSync", Texts(editor.Pages[1].Header));
        editor.Type("Portada");
        Assert.Equal("Portada", Texts(editor.Pages[0].Header));

        var saved = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(saved));
        var headers = Load(saved).Headers;
        Assert.True(headers.TitlePage);
        Assert.Equal("Portada", headers.FirstHeader!.Blocks[0].PlainText);
    }
}
