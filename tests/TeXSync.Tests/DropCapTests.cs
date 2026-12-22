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

    private static Shape OnlyShape(Document document) =>
        document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().Single();

    private static RunFormat FirstRun(Shape shape) => shape.Blocks.OfType<Paragraph>().First().Inlines.OfType<TextRun>().First().Format;

    [Fact]
    public void Word_art_outline_gradient_and_warp_are_saved_to_Word_and_read_back()
    {
        var editor = new DocumentEditor(Blank());
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertShape(Editing.NewWordArt("Título", Editing.WordArtStyles[4].Format));
        editor.SetTextWarp(TextWarp.ArchUp);
        editor.SetTextOutline("C00000");
        Assert.Equal(TextWarp.ArchUp, editor.CurrentWarp);

        var package = Save(editor.Whole);
        Assert.True(SchemaErrorList(package).Count == 0, string.Join("\n", SchemaErrorList(package)));
        var xml = DocumentXml(package);
        Assert.Contains("prst=\"textArchUp\"", xml, StringComparison.Ordinal);
        Assert.Contains("w14:textOutline", xml, StringComparison.Ordinal);
        Assert.Contains("w14:gradFill", xml, StringComparison.Ordinal);

        var shape = OnlyShape(Load(package));
        Assert.Equal(TextWarp.ArchUp, shape.Warp);
        Assert.Equal(("C55A11", "FFD966", "C00000"), (FirstRun(shape).Color, FirstRun(shape).Gradient, FirstRun(shape).Outline));
        Assert.Equal(package, Save(Load(package)));
    }

    [Fact]
    public void Changing_the_warp_of_a_word_art_from_a_file_rewrites_only_its_warp()
    {
        var (document, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 0), Editing.NewWordArt("Título") with { Warp = TextWarp.Wave });
        var loaded = Load(Save(document));
        var paragraph = (Paragraph)loaded.Blocks[0];
        var index = paragraph.Inlines.IndexOf(paragraph.Inlines.OfType<PreservedInline>().Single());
        var drawing = (PreservedInline)paragraph.Inlines[index];

        var arched = loaded.ReplaceBlock(0, paragraph.ReplaceInline(index, drawing with { Shape = drawing.Shape! with { Warp = TextWarp.ArchDown } }));
        var saved = Save(arched);
        Assert.Empty(SchemaErrorList(saved));
        Assert.Contains("prst=\"textArchDown\"", DocumentXml(saved), StringComparison.Ordinal);
        Assert.DoesNotContain("textWave1", DocumentXml(saved), StringComparison.Ordinal);
        Assert.Equal(TextWarp.ArchDown, OnlyShape(Load(saved)).Warp);

        var straight = Save(loaded.ReplaceBlock(0, paragraph.ReplaceInline(index, drawing with { Shape = drawing.Shape! with { Warp = TextWarp.None } })));
        Assert.DoesNotContain("prstTxWarp", DocumentXml(straight), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(straight));
    }

    [Fact]
    public void Warped_text_is_drawn_letter_by_letter_along_the_curve()
    {
        var (document, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 0), Editing.NewWordArt("Arco") with { Warp = TextWarp.ArchUp });
        var page = PageLayout.Paginate(document)[0];
        var shape = page.Items.OfType<ShapePrimitive>().Single();
        Assert.Equal(TextWarp.ArchUp, shape.Warp);
        Headless.Run(() =>
        {
            using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize((int)page.Size.Width, (int)page.Size.Height));
            using (var context = bitmap.CreateDrawingContext())
            {
                shape.Draw(context);
            }
        });
    }
}
