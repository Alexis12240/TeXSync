using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Espaciado y sangría de párrafo (<c>w:spacing</c>, <c>w:ind</c>): lectura, escritura y maquetación.</summary>
public sealed class ParagraphFormatTests
{
    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static readonly byte[] Base = TeXSync.Fidelity.CorpusGenerator.Features();

    public ParagraphFormatTests() => Headless.Start();

    [Fact]
    public void Direct_spacing_and_indent_are_read_in_points()
    {
        var paragraph = Single(Load("<w:pPr><w:spacing w:before=\"240\" w:after=\"120\" w:line=\"360\" w:lineRule=\"auto\"/><w:ind w:left=\"720\" w:right=\"360\" w:hanging=\"360\"/></w:pPr><w:r><w:t>x</w:t></w:r>"));

        Assert.Equal(new ParagraphFormat(12, 6, 1.5, null, 36, 18, -18), paragraph.Format);
    }

    [Fact]
    public void Exact_line_height_and_start_end_indents_are_understood()
    {
        var paragraph = Single(Load("<w:pPr><w:spacing w:line=\"280\" w:lineRule=\"exact\"/><w:ind w:start=\"1440\" w:firstLine=\"720\"/></w:pPr><w:r><w:t>x</w:t></w:r>"));

        Assert.Equal(new ParagraphFormat(ExactLineHeight: 14, LeftIndent: 72, FirstLineIndent: 36), paragraph.Format);
    }

    [Fact]
    public void Direct_values_win_over_the_style()
    {
        var style = ParagraphStyle.Default with { SpaceAfter = 8, LineSpacing = 1.08, LeftIndent = 10 };
        var resolved = new ParagraphFormat(SpaceAfter: 0, ExactLineHeight: 20).Over(style);

        Assert.Equal((0d, 20d, 10d), (resolved.SpaceAfter, resolved.ExactLineHeight!.Value, resolved.LeftIndent));
    }

    [Fact]
    public void Unchanged_paragraph_properties_are_written_byte_for_byte()
    {
        var package = Package("<w:pPr><w:spacing w:before=\"240\" w:beforeAutospacing=\"0\"/><w:ind w:left=\"720\"/></w:pPr><w:r><w:t>x</w:t></w:r>");
        Assert.Equal(Packages.DocumentXml(package), Packages.DocumentXml(Packages.Save(Packages.Load(package))));
    }

    [Fact]
    public void Edited_values_replace_only_their_attributes()
    {
        var document = Load("<w:pPr><w:spacing w:before=\"240\" w:beforeAutospacing=\"0\" w:after=\"200\" w:afterLines=\"50\"/><w:ind w:left=\"720\" w:hanging=\"360\"/></w:pPr><w:r><w:t>x</w:t></w:r>");
        var paragraph = Single(document);
        var edited = document.ReplaceBlock(0, paragraph with { Format = paragraph.Format with { SpaceAfter = 0, LineSpacing = 2, FirstLineIndent = 18 } });

        var bytes = Packages.Save(edited);
        var xml = Packages.DocumentXml(bytes);

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Contains("w:before=\"240\" w:beforeAutospacing=\"0\" w:after=\"0\" w:line=\"480\" w:lineRule=\"auto\"", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("afterLines", xml, StringComparison.Ordinal);
        Assert.Contains("<w:ind w:left=\"720\" w:firstLine=\"360\" />", xml, StringComparison.Ordinal);
        Assert.Equal(new ParagraphFormat(12, 0, 2, null, 36, null, 18), Single(Packages.Load(bytes)).Format);
    }

    [Fact]
    public void New_paragraph_properties_follow_the_schema_order()
    {
        var document = Load("<w:pPr><w:pStyle w:val=\"Title\"/><w:jc w:val=\"center\"/></w:pPr><w:r><w:t>x</w:t></w:r>");
        var edited = document.ReplaceBlock(0, Single(document) with { Format = new ParagraphFormat(SpaceBefore: 6, RightIndent: 12) });

        var bytes = Packages.Save(edited);

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Contains("<w:pStyle w:val=\"Title\" /><w:spacing w:before=\"120\" /><w:ind w:right=\"240\" /><w:jc w:val=\"center\" />", Packages.DocumentXml(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_every_value_drops_the_elements()
    {
        var document = Load("<w:pPr><w:spacing w:after=\"200\"/><w:ind w:left=\"720\"/></w:pPr><w:r><w:t>x</w:t></w:r>");
        var bytes = Packages.Save(document.ReplaceBlock(0, Single(document) with { Format = ParagraphFormat.None }));
        var xml = Packages.DocumentXml(bytes);

        Assert.DoesNotContain("w:spacing", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("w:ind", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Indents_move_the_lines_and_the_first_line_hangs()
    {
        var text = string.Join(' ', Enumerable.Repeat("palabra", 60));
        var plain = new Paragraph(null, [new TextRun(text)]);
        var indented = plain with { Format = new ParagraphFormat(LeftIndent: 72, RightIndent: 36, FirstLineIndent: -36) };

        var lines = PageLayout.Paginate(new Document([indented]))[0].Items.OfType<TextPrimitive>().ToList();

        Assert.True(lines.Count > 2);
        Assert.Equal(96 + 48, lines[0].Box.Left, 1); // 72 pt − 36 pt = 48 DIP desde el margen.
        Assert.Equal(624 - 96 - 48 + 48, lines[0].Box.Width, 1);
        Assert.All(lines.Skip(1), l => Assert.Equal(96 + 96, l.Box.Left, 1));
        Assert.All(lines.Skip(1), l => Assert.Equal(624 - 96 - 48, l.Box.Width, 1));
        Assert.All(lines, l => Assert.True(l.Bounds.Right <= 96 + 624 - 48 + 0.5, $"{l.Bounds}"));
    }

    [Fact]
    public void Direct_spacing_separates_paragraphs()
    {
        Paragraph P(ParagraphFormat format) => new(null, [new TextRun("Línea")]) { Format = format };
        var lines = PageLayout.Paginate(new Document([P(ParagraphFormat.None), P(new ParagraphFormat(SpaceBefore: 24))]))[0]
            .Items.OfType<TextPrimitive>().ToList();

        Assert.Equal(32, lines[1].Bounds.Top - lines[0].Bounds.Bottom, 1);
    }

    [Fact]
    public void Increase_indent_steps_to_the_next_half_inch()
    {
        var document = new Document([new Paragraph(null, [new TextRun("Hola")]) { Format = new ParagraphFormat(LeftIndent: 10) }]);
        var at = new TextPosition(BlockPath.Top(0), 0);

        var once = document.FormatParagraphs(at, at, (style, format) => format with { LeftIndent = (Math.Floor(style.LeftIndent / 36) + 1) * 36 });

        Assert.Equal(36, Assert.IsType<Paragraph>(once.Blocks[0]).Format.LeftIndent);
    }

    private static Paragraph Single(Document document) => Assert.IsType<Paragraph>(Assert.Single(document.Blocks));

    private static Document Load(string paragraphContent) => Packages.Load(Package(paragraphContent));

    private static byte[] Package(string paragraphContent) => Packages.WithDocumentXml(Base,
        $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body><w:p>{paragraphContent}</w:p><w:sectPr/></w:body></w:document>");
}
