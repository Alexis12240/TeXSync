using TeXSync.Fidelity;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Tipo y tamaño de letra directos: edición, guardado en Word y maquetación.</summary>
public sealed class FontTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    public FontTests() => Headless.Start();

    [Fact]
    public void Font_and_size_of_a_selection_are_saved_to_Word_and_read_back()
    {
        var document = Load(Features);
        var paragraph = BlockPath.Top(2);
        var text = document.Blocks[2].PlainText;
        var start = text.IndexOf("negritas", StringComparison.Ordinal);
        var (from, to) = (new TextPosition(paragraph, start), new TextPosition(paragraph, start + "negritas".Length));

        var edited = document.SetFont(from, to, "Consolas").SetSize(from, to, 14.5);
        var bytes = Save(edited);

        Assert.Equal(0, SchemaErrors(bytes));
        var xml = DocumentXml(bytes);
        Assert.Contains("<w:rFonts w:ascii=\"Consolas\" w:hAnsi=\"Consolas\" w:eastAsia=\"Consolas\" w:cs=\"Consolas\" />", xml.Replace("\"/>", "\" />", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("w:val=\"29\"", xml, StringComparison.Ordinal);

        var reloaded = Load(bytes);
        var run = ((Paragraph)reloaded.Blocks[2]).Inlines.OfType<TextRun>().Single(r => r.Text == "negritas");
        Assert.Equal(new RunFormat(Bold: true, Font: "Consolas", Size: 14.5), run.Format);
        Assert.Equal(run.Format, reloaded.FormatAt(new TextPosition(paragraph, start + 3)));

        // El resto del documento no cambia.
        Assert.Equal(text, reloaded.Blocks[2].PlainText);
    }

    [Fact]
    public void A_bigger_size_makes_a_taller_line()
    {
        Document Line(double? size) => new([new Paragraph(null, [new TextRun("Texto", new RunFormat(Size: size))])]);

        var normal = PageLayout.Paginate(Line(null))[0].Items.OfType<TextPrimitive>().Single().Line.Height;
        var big = PageLayout.Paginate(Line(36))[0].Items.OfType<TextPrimitive>().Single().Line.Height;

        Assert.True(big > normal * 2, $"{big} frente a {normal}");
    }
}
