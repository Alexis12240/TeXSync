using TeXSync.Fidelity;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Encabezados y pies editables: texto, imágenes y nuevos, guardados en sus propias partes.</summary>
public sealed class HeaderFooterTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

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
}
