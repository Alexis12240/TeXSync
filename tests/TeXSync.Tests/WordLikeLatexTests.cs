using System.Collections.Immutable;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>De Word a LaTeX y de vuelta: el aspecto que antes se perdía por el camino.</summary>
public class WordLikeLatexTests
{
    private static Document Word(params ReadOnlySpan<Block> blocks) => DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [.. blocks] };

    private static Paragraph Text(string text, string? style = null) => new(style, [new TextRun(text)]);

    private static Document Back(Document word) => LatexFile.Load(Encoding.UTF8.GetBytes(LatexFile.Export(word).Tex));

    [Fact]
    public void A_paragraph_keeps_its_borders_and_its_shading()
    {
        var note = Text("Cuidado.") with
        {
            Format = new ParagraphFormat { Shading = "FDF3C7", Borders = new BorderSet(Left: new Border(BorderStyle.Solid, 3, "D97706") { Space = 6 }) },
        };
        var line = new Paragraph(null, []) { Format = new ParagraphFormat { Borders = new BorderSet(Top: new Border(BorderStyle.Solid, 1, "0F4C5C")) } };

        var back = Back(Word(Text("Antes."), note, line, Text("Después."))).Blocks.OfType<Paragraph>().ToList();

        Assert.Equal(["Antes.", "Cuidado.", "Después."], back.Where(p => p.PlainText.Length > 0).Select(p => p.PlainText));
        var framed = back.Single(p => p.PlainText == "Cuidado.").Format;
        Assert.Equal("FDF3C7", framed.Shading);
        Assert.Equal((3d, 6d, "D97706"), framed.Borders!.Value.Left is { } side ? (side.WidthPoints, side.Space!.Value, side.Color) : default);
        Assert.Equal(1, Assert.Single(back, p => p.PlainText.Length == 0 && p.Format.Borders is not null).Format.Borders!.Value.Top!.Value.WidthPoints);
    }

    [Fact]
    public void Headings_keep_the_word_that_goes_with_their_number()
    {
        var word = Word(Text("Método", "Heading1"), Text("Materiales", "Heading2"));
        var numbers = new ListDefinition(7, [new ListLevel(NumberFormat.Arabic, "Capítulo %1.") { Suffix = ListSuffix.Space }, new ListLevel(NumberFormat.Arabic, "%1.%2") { Suffix = ListSuffix.Space }]);
        word = word with
        {
            Blocks = [.. word.Blocks.Cast<Paragraph>().Select((p, i) => (Block)(p with { List = new ListItem(7, i) }))],
            Styles = word.Styles with { Lists = ImmutableDictionary<int, ListDefinition>.Empty.Add(7, numbers) },
        };

        var back = Back(word);

        var labels = new ListCounter(back.Styles);
        Assert.Equal(["Capítulo 1.", "1.1"], back.Blocks.OfType<Paragraph>().Select(p => labels.Next(p)?.Label.Trim()));
    }

    [Fact]
    public void The_table_of_contents_keeps_the_section_break_that_closes_it()
    {
        var section = new Section(PageSetup.Default, HeaderSet.Empty, SectionStart.NextPage);
        const string field = "TOC \\o \"1-3\" \\h \\z \\u";
        var word = Word(new Paragraph("TOC1", [new TextRun("viejo")]) { Field = field, Section = section }, Text("Uno", "Heading1"), Text("Dos", "Heading1"));

        var (updated, _) = Fields.Update(word, contentsOnly: true);

        var entries = updated.Blocks.OfType<Paragraph>().Where(p => p.Field == field).ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal([null, section], entries.Select(e => e.Section));
    }

    [Fact]
    public void What_a_tab_pushes_to_the_right_margin_comes_back_there()
    {
        var page = PageSetup.Default;
        var width = page.TextWidth().Points;
        var dated = Text("Puesto\t2024") with { Format = new ParagraphFormat { Tabs = [new TabStop(width, TabAlignment.Right)] } };

        var back = Assert.Single(Back(Word(dated)).Blocks.OfType<Paragraph>());

        var stop = Assert.Single(back.Format.Tabs);
        Assert.Equal((TabAlignment.Right, TabLeader.None), (stop.Alignment, stop.Leader));
        Assert.Equal(width, stop.Position, 0);
    }
}
