using Avalonia;
using TeXSync.Fidelity;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Secciones, encabezados y pies: lectura, edición alrededor del salto de sección y maquetación.</summary>
public sealed class SectionTests
{
    private static readonly byte[] Original = CorpusGenerator.Sections();

    public SectionTests() => Headless.Start();

    [Fact]
    public void Sections_headers_footers_and_page_fields_are_read()
    {
        var document = Load(Original);

        var end = Assert.IsType<Paragraph>(document.Blocks[1]);
        var section = Assert.IsType<Section>(end.Section);
        Assert.Equal(PageOrientation.Portrait, section.Page!.Orientation);
        Assert.Equal(PageOrientation.Landscape, document.Page!.Orientation);
        Assert.Null(((Paragraph)document.Blocks[0]).Section);

        var header = Assert.IsType<Paragraph>(Assert.Single(section.Headers.Header!.Blocks));
        Assert.Equal("Página 1 de 1", header.PlainText);
        Assert.Equal(["PAGE", "NUMPAGES"], header.Inlines.Where(i => i.Field is not null).Select(i => i.Field));
        Assert.Equal("Pie de página", section.Headers.Footer!.Blocks[0].PlainText);

        // La última sección no define encabezados: los hereda al maquetar.
        Assert.Null(document.Headers.Header);
    }

    [Fact]
    public void An_untouched_document_with_sections_saves_byte_for_byte()
    {
        Assert.Equal(DocumentXml(Original), DocumentXml(Save(Load(Original))));
    }

    [Fact]
    public void Splitting_the_paragraph_that_ends_a_section_keeps_the_break_on_its_mark()
    {
        var (edited, _) = Load(Original).SplitParagraph(new TextPosition(BlockPath.Top(1), 3));

        var bytes = Save(edited);

        Assert.Equal(2, Count(DocumentXml(bytes), "<w:sectPr"));
        Assert.Equal(0, SchemaErrors(bytes));
        var reloaded = Load(bytes);
        Assert.Null(((Paragraph)reloaded.Blocks[1]).Section);
        Assert.NotNull(((Paragraph)reloaded.Blocks[2]).Section);
        Assert.Equal("Fin", reloaded.Blocks[1].PlainText);
    }

    [Fact]
    public void Joining_across_a_section_break_moves_it_to_the_joined_paragraph()
    {
        var document = Load(Original);
        var first = document.Blocks[0].PlainText.Length;
        var (edited, _) = document.Delete(new TextPosition(BlockPath.Top(0), first), new TextPosition(BlockPath.Top(1), 0));

        var bytes = Save(edited);

        Assert.Equal(2, Count(DocumentXml(bytes), "<w:sectPr"));
        Assert.Equal(0, SchemaErrors(bytes));
        var reloaded = Load(bytes);
        var joined = (Paragraph)reloaded.Blocks[0];
        Assert.NotNull(joined.Section);
        Assert.NotNull(joined.Section!.Headers.Header);
        Assert.Equal(2, reloaded.Blocks.Length);
    }

    [Fact]
    public void Each_section_gets_its_own_page_and_inherited_headers_with_page_numbers()
    {
        var pages = PageLayout.Paginate(Load(Original));

        Assert.Equal(2, pages.Length);
        Assert.Equal(new Size(816, 1056), pages[0].Size);
        Assert.Equal(new Size(1056, 816), pages[1].Size);
        for (var i = 0; i < pages.Length; i++)
        {
            var page = pages[i];
            var texts = page.Decorations.OfType<TextPrimitive>().Select(Text).ToList();
            Assert.Equal([$"Página {i + 1} de 2", "Pie de página"], texts);

            // Encabezado a 0,5 in del borde superior y pie terminando a 0,5 in del inferior, fuera del cuerpo.
            var (header, footer) = (page.Header.Items[0].Bounds, page.Footer.Items[^1].Bounds);
            Assert.Equal(48, header.Top, 1);
            Assert.True(header.Bottom <= page.Content.Top);
            Assert.True(footer.Top >= page.Content.Bottom);
            Assert.True(footer.Bottom <= page.Size.Height - 48 + 0.5);
        }
    }

    [Fact]
    public void A_section_break_in_the_last_section_gets_a_copy_of_its_properties()
    {
        var (edited, caret) = Load(Original).InsertSectionBreak(new TextPosition(BlockPath.Top(2), 3), SectionStart.EvenPage);

        Assert.Equal(new TextPosition(BlockPath.Top(3), 0), caret);
        var bytes = Save(edited);
        Assert.Equal(0, SchemaErrors(bytes));
        Assert.Equal(3, Count(DocumentXml(bytes), "<w:sectPr"));

        var reloaded = Load(bytes);
        Assert.Equal(4, reloaded.Blocks.Length);
        var created = ((Paragraph)reloaded.Blocks[2]).Section!;
        Assert.Equal(PageOrientation.Landscape, created.Page!.Orientation);
        Assert.Equal(SectionStart.NextPage, created.Start);
        Assert.Equal(SectionStart.EvenPage, reloaded.LastSectionStart);

        // Una página por sección; la última pide página par, así que la 3 queda en blanco.
        var pages = PageLayout.Paginate(reloaded);
        Assert.Equal(4, pages.Length);
    }

    [Fact]
    public void A_continuous_break_in_the_first_section_keeps_its_headers_on_both_parts()
    {
        var (edited, _) = Load(Original).InsertSectionBreak(new TextPosition(BlockPath.Top(0), 4), SectionStart.Continuous);

        var bytes = Save(edited);
        Assert.Equal(0, SchemaErrors(bytes));

        var reloaded = Load(bytes);
        var (first, second) = (((Paragraph)reloaded.Blocks[0]).Section!, ((Paragraph)reloaded.Blocks[2]).Section!);
        Assert.Equal(SectionStart.NextPage, first.Start);
        Assert.Equal(SectionStart.Continuous, second.Start);
        Assert.Equal("Página 1 de 1", first.Headers.Header!.Blocks[0].PlainText);
        Assert.NotNull(second.Headers.Header);
        Assert.Equal(2, PageLayout.Paginate(reloaded).Length);
    }

    [Fact]
    public void A_section_break_inside_a_table_is_ignored()
    {
        var document = Load(Original);
        var inCell = new TextPosition(new BlockPath([0, 0, 0, 0]), 0);

        Assert.Same(document, document.InsertSectionBreak(inCell, SectionStart.NextPage).Document);
    }

    private static string Text(TextPrimitive line) =>
        string.Concat(line.Line.TextRuns.Select(r => r.Text.ToString())).TrimEnd('\r', '\n');

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
