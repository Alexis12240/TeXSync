using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Los SVG en los documentos: como en Word, un PNG que ve cualquiera con su SVG al lado.</summary>
public sealed class SvgDocumentTests
{
    private const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='200' height='100'><rect width='200' height='100' fill='red'/></svg>";

    private static Document Blank() => DocxFile.New(PageSetup.Default, "es-ES");

    private static Document WithSvg()
    {
        Document? result = null;
        Headless.Run(() =>
        {
            var editor = new DocumentEditor(Blank());
            Assert.True(editor.InsertImage(Encoding.UTF8.GetBytes(Svg), "image/svg+xml", "svg"));
            result = editor.Document;
        });
        return result!;
    }

    private static Image Picture(Document document) => Assert.Single(document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());

    /// <summary>El PNG de un recurso lleva el SVG; devuelve su texto.</summary>
    private static string? VectorOf(Document document, string id)
    {
        var resource = document.Resources.Find(id)!;
        Assert.Equal("image/png", resource.ContentType);
        Assert.Equal("‰PNG", Encoding.Latin1.GetString(resource.Bytes.Span[..4]).Replace('\u0089', '‰'));
        return resource.Vector is { ContentType: "image/svg+xml" } vector ? Encoding.UTF8.GetString(vector.Bytes.Span) : null;
    }

    /// <summary>Guarda, valida con las reglas de Word y comprueba que hay una sola parte SVG enlazada.</summary>
    private static byte[] SaveValid(Document document)
    {
        var bytes = Save(document);
        using (var word = WordprocessingDocument.Open(new MemoryStream(bytes), false))
        {
            Assert.Empty(new OpenXmlValidator(FileFormatVersions.Microsoft365).Validate(word, TestContext.Current.CancellationToken).Select(e => $"{e.Path?.XPath}: {e.Description}"));
        }

        using var zip = new ZipArchive(new MemoryStream(bytes));
        Assert.Single(zip.Entries, e => e.FullName.EndsWith(".svg", StringComparison.Ordinal));
        Assert.Contains("svgBlip", DocumentXml(bytes), StringComparison.Ordinal);
        return bytes;
    }

    [Fact]
    public void An_inserted_svg_is_saved_like_word_does_and_comes_back()
    {
        var document = WithSvg();
        var image = Picture(document);
        Assert.Equal((Length.FromInches(200 / 96.0), Length.FromInches(100 / 96.0)), (image.Width, image.Height));
        Assert.Equal(Svg, VectorOf(document, image.ResourceId));

        var bytes = SaveValid(document);
        var reloaded = Load(bytes);
        Assert.Equal(Svg, VectorOf(reloaded, Picture(reloaded).ResourceId));
        Assert.Equal(bytes, Save(reloaded));
    }

    [Fact]
    public void A_copied_svg_keeps_its_drawing_in_another_document()
    {
        var source = Load(SaveValid(WithSvg()));
        var copied = source.Copy(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(0), 1));
        foreach (var target in new[] { Blank(), source })
        {
            var pasted = Load(SaveValid(target.Paste(target.Start()!.Value, copied).Document));
            Assert.All(pasted.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>(), i => Assert.Equal(Svg, VectorOf(pasted, i.ResourceId)));
        }
    }

    [Fact]
    public void An_svg_inside_a_group_or_a_fill_travels_with_it()
    {
        var document = WithSvg();
        var id = Picture(document).ResourceId;
        var (w, h) = (Length.FromInches(1), Length.FromInches(0.5));
        var group = new Shape(w, w, [])
        {
            Children = [new Shape(w, h, []) { Picture = id, Line = null, Fill = null }, new Shape(w, h, []) { Y = h, FillPicture = id }],
            Line = null,
            Fill = null,
        };
        var bytes = SaveValid(document.InsertInline(new TextPosition(BlockPath.Top(0), 1), new PreservedInline("r:drawing", string.Empty) { Shape = group }).Document);
        Assert.Equal(3, Count(DocumentXml(bytes), "<asvg:svgBlip"));

        // En otro documento, sus relaciones son otras.
        var reloaded = Load(bytes);
        var inline = Assert.Single(reloaded.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>());
        var clipping = new Clipping([new Paragraph(null, [inline])]) { Styles = reloaded.Styles, Resources = reloaded.Resources, Source = reloaded.Source };
        var target = Blank();
        var pasted = Load(SaveValid(target.Paste(target.Start()!.Value, clipping).Document));
        var parts = Assert.Single(pasted.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>()).Shape!.Children;
        Assert.Equal([Svg, Svg], parts.Select(p => VectorOf(pasted, p.Picture ?? p.FillPicture!)));
    }

    [Theory]
    [InlineData("data:image/svg+xml;base64,{0}")]
    [InlineData("data:image/svg+xml;charset=utf-8,{1}")]
    public void An_svg_pasted_from_the_web_becomes_a_picture(string source)
    {
        var address = source.Replace("{0}", Convert.ToBase64String(Encoding.UTF8.GetBytes(Svg)), StringComparison.Ordinal).Replace("{1}", Uri.EscapeDataString(Svg), StringComparison.Ordinal);
        var clipping = HtmlClipboard.Read($"<p>Logo: <img src=\"{address}\"></p>")!;
        Headless.Run(() =>
        {
            var editor = new DocumentEditor(Blank());
            editor.Paste(clipping);
            var image = Picture(editor.Document);
            Assert.Equal((Length.FromInches(200 / 96.0), Length.FromInches(100 / 96.0)), (image.Width, image.Height));
            Assert.Equal(Svg, VectorOf(editor.Document, image.ResourceId));
            SaveValid(editor.Document);
        });
    }

    [Fact]
    public void Pictures_other_programs_cannot_read_are_copied_as_png()
    {
        var tiff = File.ReadAllBytes(Path.Combine(TiffTests.Folder, "lzw.tif"));
        var resources = ResourceSet.Empty;
        (resources, var first) = resources.Add(new Resource("image/svg+xml", Encoding.UTF8.GetBytes(Svg)), "svg");
        (resources, var second) = resources.Add(new Resource("image/tiff", tiff), "tif");
        var clipping = new Clipping([new Paragraph(null, [new Image(first, Length.FromInches(1), Length.FromInches(1)), new Image(second, Length.FromInches(1), Length.FromInches(1))])]) { Resources = resources };
        Headless.Run(() =>
        {
            Assert.Equal(2, Count(RtfClipboard.Write(clipping, Pictures.ToPng), @"\pngblip"));
            Assert.Equal(2, Count(HtmlClipboard.Write(clipping, windowsHeader: false, Pictures.ToPng), "data:image/png;base64,iVBOR"));
        });
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;
}
