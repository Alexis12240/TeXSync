using Avalonia;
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
        Assert.Equal(96 + 48, lines[0].Origin.X, 1); // 72 pt − 36 pt = 48 DIP desde el margen.
        Assert.All(lines.Skip(1), l => Assert.Equal(96 + 96, l.Origin.X, 1));
        Assert.All(lines, l => Assert.Equal(new Rect(96, l.Origin.Y, 624, l.Line.Height), l.Box)); // La franja es la columna.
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

    [Fact]
    public void At_least_and_contextual_spacing_are_read_and_written()
    {
        var document = Load("<w:pPr><w:contextualSpacing/><w:spacing w:line=\"300\" w:lineRule=\"atLeast\"/></w:pPr><w:r><w:t>x</w:t></w:r>");
        var paragraph = Single(document);
        Assert.Equal((15d, true), (paragraph.Format.MinimumLineHeight!.Value, paragraph.Format.ContextualSpacing!.Value));
        Assert.Null(paragraph.Format.ExactLineHeight);

        var edited = document.ReplaceBlock(0, paragraph with { Format = paragraph.Format with { MinimumLineHeight = 20, ContextualSpacing = false } });
        var bytes = Packages.Save(edited);
        var xml = Packages.DocumentXml(bytes);

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Contains("<w:contextualSpacing w:val=\"0\" />", xml, StringComparison.Ordinal);
        Assert.Contains("w:line=\"400\" w:lineRule=\"atLeast\"", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void Multiple_spacing_scales_the_natural_height_and_puts_the_extra_below()
    {
        Paragraph P(ParagraphFormat format) => new(null, [new TextRun("Línea")]) { Format = format };
        var single = PageLayout.Paginate(new Document([P(ParagraphFormat.None), P(ParagraphFormat.None)]))[0].Items.OfType<TextPrimitive>().ToList();
        var doubled = PageLayout.Paginate(new Document([P(new ParagraphFormat(LineSpacing: 2)), P(new ParagraphFormat(LineSpacing: 2))]))[0].Items.OfType<TextPrimitive>().ToList();

        var natural = single[1].Origin.Y - single[0].Origin.Y;
        Assert.Equal(natural, single[0].Line.Height, 1);
        Assert.Equal(2 * natural, doubled[1].Origin.Y - doubled[0].Origin.Y, 1);
        Assert.Equal(single[0].Origin.Y, doubled[0].Origin.Y, 1); // El espacio de más va debajo, como en Word.
    }

    [Fact]
    public void At_least_only_grows_short_lines()
    {
        Paragraph P(double minimum) => new(null, [new TextRun("Línea")]) { Format = new ParagraphFormat { MinimumLineHeight = minimum } };
        double Step(double minimum)
        {
            var lines = PageLayout.Paginate(new Document([P(minimum), P(minimum)]))[0].Items.OfType<TextPrimitive>().ToList();
            return lines[1].Origin.Y - lines[0].Origin.Y;
        }

        Assert.Equal(40, Step(30), 1); // 30 pt = 40 DIP, más que la línea natural.
        Assert.True(Step(1) > 10 && Step(1) < 20, $"{Step(1)}"); // Mínimo pequeño: la altura natural.
    }

    [Fact]
    public void Contextual_spacing_removes_space_only_between_paragraphs_of_the_same_style()
    {
        var style = ParagraphStyle.Default with { SpaceAfter = 30, ContextualSpacing = true };
        var styles = StyleSheet.Empty with { DefaultParagraph = style, Paragraphs = StyleSheet.Empty.Paragraphs.Add("Lista", style with { Id = "Lista" }) };
        Paragraph P(string? id) => new(id, [new TextRun("Línea")]);
        var lines = PageLayout.Paginate(new Document([P(null), P(null), P("Lista")]) { Styles = styles })[0].Items.OfType<TextPrimitive>().ToList();

        Assert.Equal(lines[0].Line.Height, lines[1].Origin.Y - lines[0].Origin.Y, 1); // Mismo estilo: sin espacio.
        Assert.Equal(lines[1].Line.Height + 40, lines[2].Origin.Y - lines[1].Origin.Y, 1); // Otro estilo: 30 pt.
    }

    private static Paragraph Single(Document document) => Assert.IsType<Paragraph>(Assert.Single(document.Blocks));

    private static Document Load(string paragraphContent) => Packages.Load(Package(paragraphContent));

    private static byte[] Package(string paragraphContent) => Packages.WithDocumentXml(Base,
        $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body><w:p>{paragraphContent}</w:p><w:sectPr/></w:body></w:document>");
}
