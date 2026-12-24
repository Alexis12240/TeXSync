using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using TextRun = TeXSync.Model.TextRun;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Tabulaciones: posiciones de estilo y de párrafo, predeterminadas, alineación y relleno.</summary>
public sealed class TabTests
{
    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static readonly byte[] Base = TeXSync.Fidelity.CorpusGenerator.Features();

    public TabTests() => Headless.Start();

    [Fact]
    public void Paragraph_tabs_are_read_with_alignment_and_leader()
    {
        var document = Packages.Load(Packages.WithDocumentXml(Base,
            $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document {Namespaces}><w:body><w:p><w:pPr><w:tabs><w:tab w:val=\"right\" w:leader=\"dot\" w:pos=\"9350\"/><w:tab w:val=\"clear\" w:pos=\"720\"/><w:tab w:val=\"bar\" w:pos=\"100\"/></w:tabs></w:pPr><w:r><w:t>x</w:t></w:r></w:p><w:sectPr/></w:body></w:document>"));
        var paragraph = Assert.IsType<Paragraph>(Assert.Single(document.Blocks));

        Assert.Equal([new TabStop(467.5, TabAlignment.Right, TabLeader.Dot), new TabStop(36, TabAlignment.Clear)], paragraph.Format.Tabs);
    }

    [Fact]
    public void Paragraph_tabs_add_to_the_style_and_clear_removes_one()
    {
        var style = ParagraphStyle.Default with { Tabs = [new TabStop(36), new TabStop(72)] };
        var format = new ParagraphFormat { Tabs = [new TabStop(36, TabAlignment.Clear), new TabStop(100, TabAlignment.Center)] };

        Assert.Equal([new TabStop(72), new TabStop(100, TabAlignment.Center)], format.Over(style).Tabs);
    }

    [Fact]
    public void Without_stops_a_tab_goes_to_the_next_default_stop()
    {
        var (line, origin) = Line(new Paragraph(null, [new TextRun("a\tb")]));

        Assert.Equal(48, X(line, 2), 1); // 36 pt = 48 DIP.
        Assert.Equal(96, origin);
    }

    [Fact]
    public void The_default_stop_distance_comes_from_the_document()
    {
        var paragraph = new Paragraph(null, [new TextRun("a\tb")]);
        var document = new Document([paragraph]) { Styles = StyleSheet.Empty with { DefaultTabStop = 72 } };
        var line = PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().Single().Line;

        Assert.Equal(96, X(line, 2), 1);
    }

    [Fact]
    public void Right_and_center_tabs_align_the_following_text()
    {
        var right = new Paragraph(null, [new TextRun("Izquierda\tDerecha")]) { Format = new ParagraphFormat { Tabs = [new TabStop(468, TabAlignment.Right)] } };
        var (line, _) = Line(right);
        Assert.Equal(624, X(line, "Izquierda\tDerecha".Length), 1);

        var center = new Paragraph(null, [new TextRun("\tCentro")]) { Format = new ParagraphFormat { Tabs = [new TabStop(234, TabAlignment.Center)] } };
        (line, _) = Line(center);
        Assert.Equal(312, (X(line, 1) + X(line, 7)) / 2, 1);
    }

    [Fact]
    public void Dot_leaders_fill_the_gap_of_a_tab()
    {
        var paragraph = new Paragraph(null, [new TextRun("Capítulo 1\t7")])
        {
            Format = new ParagraphFormat { Tabs = [new TabStop(468, TabAlignment.Right, TabLeader.Dot)] },
        };
        var items = PageLayout.Paginate(new Document([paragraph]))[0].Items;

        var leader = Assert.Single(items.OfType<LeaderPrimitive>());
        Assert.Equal('.', leader.Fill);
        Assert.True(leader.Box.Width > 400, $"{leader.Box}");
    }

    [Fact]
    public void A_hanging_indent_is_a_stop_for_the_first_line()
    {
        var item = new Paragraph(null, [new TextRun("1.\tTexto")]) { Format = new ParagraphFormat(LeftIndent: 36, FirstLineIndent: -18) };
        var (line, origin) = Line(item);

        Assert.Equal(96 + 24, origin, 1);
        Assert.Equal(48, origin - 96 + X(line, 3), 1); // "Texto" empieza en la sangría izquierda.
    }

    private static (TextLine Line, double Origin) Line(Paragraph paragraph)
    {
        var primitive = PageLayout.Paginate(new Document([paragraph]))[0].Items.OfType<TextPrimitive>().First();
        return (primitive.Line, primitive.Origin.X);
    }

    private static double X(TextLine line, int position) => line.GetDistanceFromCharacterHit(new CharacterHit(position));
}
