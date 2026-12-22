using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Letra capital y WordArt, como en Insertar de Word.</summary>
public sealed class DropCapTests
{
    public DropCapTests() => Headless.Start();

    private const string Text = "Había una vez un texto bastante largo para ocupar varias líneas junto a la letra capital, con palabras y más palabras que siguen y siguen hasta llenar el renglón varias veces seguidas sin parar, porque una letra capital necesita al menos tres líneas a su lado y una cuarta debajo para ver que el texto vuelve al margen izquierdo de la página como en Word.";

    private static Document Blank() =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(Text)])] };

    [Fact]
    public void A_drop_cap_splits_off_the_first_letter_and_is_saved_to_Word()
    {
        var (document, caret) = Blank().SetDropCap(new TextPosition(BlockPath.Top(0), 10), new DropCap(3));
        var letter = (Paragraph)document.Blocks[0];
        Assert.Equal("H", letter.PlainText);
        Assert.Equal(3, letter.Format.DropCap?.Lines);
        Assert.True(letter.Inlines.OfType<TextRun>().Single().Format.Size > 30);
        Assert.Equal(Text[1..], document.Blocks[1] is Paragraph rest ? rest.PlainText : null);
        Assert.Equal(new TextPosition(BlockPath.Top(1), 9), caret);

        var package = Save(document);
        Assert.Empty(SchemaErrorList(package));
        Assert.Contains("w:dropCap=\"drop\"", DocumentXml(package), StringComparison.Ordinal);
        Assert.Equal(3, ((Paragraph)Load(package).Blocks[0]).Format.DropCap?.Lines);

        // Ninguna: la letra vuelve a su párrafo.
        var (plain, _) = Load(package).SetDropCap(new TextPosition(BlockPath.Top(1), 0), null);
        Assert.Equal(Text, Assert.Single(plain.Blocks.OfType<Paragraph>()).PlainText);
    }

    [Fact]
    public void The_drop_cap_sits_beside_the_first_lines_of_its_paragraph()
    {
        var (document, _) = Blank().SetDropCap(new TextPosition(BlockPath.Top(0), 0), new DropCap(3));
        var page = PageLayout.Paginate(document)[0];
        var lines = page.Items.OfType<TextPrimitive>().ToList();
        var letter = lines.Single(l => l.Path is [0]);
        var text = lines.Where(l => l.Path is [1]).ToList();
        Assert.True(text.Count > 3);

        // Las tres primeras líneas empiezan a la derecha de la letra; la cuarta vuelve al margen.
        Assert.All(text.Take(3), l => Assert.True(l.Bounds.Left >= letter.Bounds.Right - 1, $"{l.Bounds.Left} < {letter.Bounds.Right}"));
        Assert.True(text[3].Bounds.Left < letter.Bounds.Right);
        Assert.True(letter.Bounds.Top < text[1].Bounds.Bottom);
    }

    [Fact]
    public void A_new_word_art_is_a_floating_box_with_large_bold_text()
    {
        var art = Editing.NewWordArt("Título");
        Assert.Null(art.Fill);
        Assert.Null(art.Line);
        var run = art.Blocks.OfType<Paragraph>().Single().Inlines.OfType<TextRun>().Single();
        Assert.True(run.Format.Bold);
        Assert.Equal(36, run.Format.Size);

        var (document, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 0), art);
        var reloaded = Load(Save(document));
        var shape = reloaded.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().Single();
        Assert.Equal("Título", shape.Blocks.OfType<Paragraph>().Single().PlainText);
    }
}
