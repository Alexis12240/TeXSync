using Avalonia;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Sombreado y bordes de párrafo: leerlos de Word, editarlos, guardarlos y dibujarlos.</summary>
public sealed class ParagraphBorderTests
{
    private static readonly byte[] Features = TeXSync.Fidelity.CorpusGenerator.Features();

    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    public ParagraphBorderTests() => Headless.Start();

    private static Document Three() => Packages.Load(Features) with
    {
        Blocks = [new Paragraph(null, [new TextRun("Uno")]), new Paragraph(null, [new TextRun("Dos")]), new Paragraph(null, [new TextRun("Tres")])],
    };

    private static TextPosition At(int block, int offset = 0) => new(BlockPath.Top(block), offset);

    [Fact]
    public void Borders_and_shading_are_saved_in_word_and_removed()
    {
        var document = Three().SetParagraphBorders(At(0), At(1), BorderPreset.Outside).SetParagraphShading(At(1), At(1), "FFF2CC");
        var saved = Packages.Save(document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        var xml = Packages.DocumentXml(saved);
        Assert.Contains("<w:pBdr>", xml, StringComparison.Ordinal);
        Assert.Contains("w:fill=\"FFF2CC\"", xml, StringComparison.Ordinal);

        var reloaded = Packages.Load(saved);
        var line = new Border(BorderStyle.Solid, 0.5);
        Assert.Equal(new BorderSet(line, line, line, line), ((Paragraph)reloaded.Blocks[0]).Format.Borders);
        Assert.Equal("FFF2CC", ((Paragraph)reloaded.Blocks[1]).Format.Shading);
        Assert.Null(((Paragraph)reloaded.Blocks[2]).Format.Borders);

        // Sin cambios se guarda igual; al quitarlos no queda rastro.
        Assert.Equal(saved, Packages.Save(reloaded));
        var cleared = reloaded.SetParagraphBorders(At(0), At(2), BorderPreset.None).SetParagraphShading(At(0), At(2), null);
        var plain = Packages.DocumentXml(Packages.Save(cleared));
        Assert.DoesNotContain("pBdr", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("FFF2CC", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void Word_borders_between_paragraphs_and_shading_are_read()
    {
        const string Framed = "<w:pPr><w:pBdr><w:top w:val=\"single\" w:sz=\"12\" w:space=\"1\" w:color=\"0F766E\"/><w:bottom w:val=\"double\" w:sz=\"4\" w:space=\"1\" w:color=\"auto\"/><w:between w:val=\"dotted\" w:sz=\"4\" w:space=\"1\" w:color=\"auto\"/></w:pBdr><w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"e6f2f0\"/></w:pPr>";
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body><w:p>{Framed}<w:r><w:t>Uno</w:t></w:r></w:p><w:p>{Framed}<w:r><w:t>Dos</w:t></w:r></w:p><w:sectPr/></w:body></w:document>";
        var package = Packages.WithDocumentXml(Features, xml);
        var document = Packages.Load(package);
        var format = ((Paragraph)document.Blocks[0]).Format;
        Assert.Equal(new Border(BorderStyle.Solid, 1.5, "0F766E"), format.Borders!.Value.Top);
        Assert.Equal(BorderStyle.DoubleLine, format.Borders!.Value.Bottom!.Value.Style);
        Assert.Equal(BorderStyle.Dotted, format.Borders!.Value.InsideHorizontal!.Value.Style);
        Assert.Equal("E6F2F0", format.Shading);

        // Lo leído se guarda letra por letra.
        Assert.Equal(Packages.DocumentXml(package), Packages.DocumentXml(Packages.Save(document)));

        // Se dibujan en un solo marco: una raya arriba, una de puntos en medio y una doble abajo, con su fondo.
        var items = PageLayout.Paginate(document)[0].Items;
        var lines = items.OfType<LinePrimitive>().Where(l => Math.Abs(l.From.Y - l.To.Y) < 0.01).ToList();
        Assert.Equal([BorderStyle.Solid, BorderStyle.Dotted, BorderStyle.DoubleLine], lines.OrderBy(l => l.From.Y).Select(l => l.Border.Style));
        Assert.True(items.OfType<FillPrimitive>().Count() >= 2);
        var top = lines.Min(l => l.From.Y);
        var text = items.OfType<TextPrimitive>().Min(t => t.Bounds.Top);
        Assert.True(text > top, "El texto va dentro del marco, bajo la raya de arriba.");
    }

    [Fact]
    public void Outside_borders_frame_the_selection_as_one_box()
    {
        var document = Three().SetParagraphBorders(At(0), At(1), BorderPreset.Outside);
        var horizontal = PageLayout.Paginate(document)[0].Items.OfType<LinePrimitive>().Where(l => Math.Abs(l.From.Y - l.To.Y) < 0.01).ToList();
        Assert.Equal(2, horizontal.Count); // Arriba del primero y abajo del segundo, nada en medio.

        var all = Three().SetParagraphBorders(At(0), At(1), BorderPreset.All);
        Assert.Equal(3, PageLayout.Paginate(all)[0].Items.OfType<LinePrimitive>().Count(l => Math.Abs(l.From.Y - l.To.Y) < 0.01));
    }
}
