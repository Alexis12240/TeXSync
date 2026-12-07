using TeXSync.Fidelity;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Listas de Word (<c>numbering.xml</c>, <c>w:numPr</c>): lectura, numeración, dibujo y escritura.</summary>
public sealed class ListTests
{
    public ListTests() => Headless.Start();

    private static Document Lists() => Packages.Load(CorpusGenerator.Lists());

    [Fact]
    public void Numbering_definitions_and_list_items_are_read()
    {
        var document = Lists();
        var lists = document.Styles.Lists;

        Assert.Equal(new ListLevel(NumberFormat.Bullet, "•") { LeftIndent = 36, FirstLineIndent = -18 }, lists[1].Levels[0]);
        Assert.Equal(("o", "Courier New"), (lists[1].Levels[1].Text, lists[1].Levels[1].Font));
        Assert.Equal("▪", lists[1].Levels[2].Text);
        Assert.Equal((NumberFormat.LowerLetter, "%2)"), (lists[2].Levels[1].Format, lists[2].Levels[1].Text));
        Assert.Equal(1, lists[2].Sequence);
        Assert.NotEqual(lists[2].Sequence, lists[3].Sequence);
        Assert.Equal(new ListItem(1, 1), Assert.IsType<Paragraph>(document.Blocks[2]).List);
    }

    [Fact]
    public void Items_are_counted_in_document_order_like_word()
    {
        var document = Lists();
        var counter = new ListCounter(document.Styles);
        var labels = document.Blocks.OfType<Paragraph>().Select(p => counter.Next(p)?.Label).ToList();

        Assert.Equal(
            [null, "•", "o", "▪", "•", null, "1.", "a)", "b)", "2.", null, "3.", null, "1.", "i.", "2.", null],
            labels);
    }

    [Theory]
    [InlineData(NumberFormat.UpperLetter, 28, "BB")]
    [InlineData(NumberFormat.LowerRoman, 14, "xiv")]
    [InlineData(NumberFormat.UpperRoman, 1994, "MCMXCIV")]
    [InlineData(NumberFormat.DecimalZero, 7, "07")]
    public void Counters_are_written_in_each_format(NumberFormat format, int value, string expected) =>
        Assert.Equal(expected, ListCounter.Format(format, value));

    [Fact]
    public void Labels_hang_in_the_indent_and_text_starts_at_the_left_indent()
    {
        var page = PageLayout.Paginate(Lists())[0];
        var labels = page.Items.OfType<LabelPrimitive>().ToList();
        var lines = page.Items.OfType<TextPrimitive>().ToList();

        Assert.Equal(12, labels.Count);
        Assert.Equal(96 + 24, labels[0].Box.X, 1); // 0,5 in − 0,25 in de sangría francesa.
        Assert.Equal(96 + 48, lines[1].Origin.X, 1); // "Motor…" empieza en la sangría izquierda.
        Assert.Equal(96 + 96 - 24, labels[1].Box.X, 1); // Segundo nivel: 1 in − 0,25 in.
        Assert.Equal(0, lines[1].First); // El número no forma parte del texto del párrafo.
    }

    [Fact]
    public void List_items_are_written_back_and_new_ones_get_num_pr()
    {
        var document = Lists();
        var plain = Assert.IsType<Paragraph>(document.Blocks[0]);
        var item = Assert.IsType<Paragraph>(document.Blocks[1]);
        var edited = document
            .ReplaceBlock(0, plain with { List = new ListItem(2, 0) })
            .ReplaceBlock(1, item with { List = ListItem.None });

        var bytes = Packages.Save(edited);
        var reread = Packages.Load(bytes);

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Equal(new ListItem(2, 0), Assert.IsType<Paragraph>(reread.Blocks[0]).List);
        Assert.Equal(ListItem.None, Assert.IsType<Paragraph>(reread.Blocks[1]).List);
        Assert.Equal("1.", new ListCounter(reread.Styles).Next(Assert.IsType<Paragraph>(reread.Blocks[0]))?.Label);
    }

    [Fact]
    public void Unchanged_lists_are_written_byte_for_byte()
    {
        var package = CorpusGenerator.Lists();
        Assert.Equal(Packages.DocumentXml(package), Packages.DocumentXml(Packages.Save(Packages.Load(package))));
    }

    [Fact]
    public void Splitting_a_list_item_keeps_the_new_paragraph_in_the_list()
    {
        var (split, _) = Lists().SplitParagraph(new TextPosition(BlockPath.Top(1), "Motor".Length));

        Assert.Equal(new ListItem(1, 0), Assert.IsType<Paragraph>(split.Blocks[2]).List);
    }
}
