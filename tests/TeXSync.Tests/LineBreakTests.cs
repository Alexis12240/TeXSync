using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>
/// Pestaña Líneas y saltos de página: control de líneas viudas y huérfanas, conservar con el siguiente, conservar
/// líneas juntas y salto de página anterior, al leer, al escribir y al paginar.
/// </summary>
public sealed class LineBreakTests
{
    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static readonly byte[] Base = TeXSync.Fidelity.CorpusGenerator.Features();

    public LineBreakTests() => Headless.Start();

    /// <summary>Líneas de 72 pt exactos (96 DIP): caben nueve en una página carta con márgenes de una pulgada.</summary>
    private static readonly ParagraphFormat Tall = new(ExactLineHeight: 72);

    private static Paragraph Filler() => new(null, [new TextRun("x")]) { Format = Tall };

    /// <summary>Párrafo de <paramref name="lines"/> líneas: una palabra corta por línea en una columna muy estrecha.</summary>
    private static Paragraph Lines(int lines, ParagraphFormat? format = null) =>
        new(null, [new TextRun(string.Join(' ', Enumerable.Repeat("nn", lines)))]) { Format = (format ?? Tall) with { ExactLineHeight = 72, RightIndent = 455 } };

    private static int[] PerPage(params IEnumerable<Paragraph>[] blocks) =>
        [.. PageLayout.Paginate(new Document([.. blocks.SelectMany(b => b)])).Select(p => p.Items.OfType<TextPrimitive>().Count())];

    private static IEnumerable<Paragraph> Fillers(int count) => Enumerable.Range(0, count).Select(_ => Filler());

    [Fact]
    public void The_test_paragraphs_have_the_expected_lines()
    {
        Assert.Equal([9, 3], PerPage(Fillers(9), [Lines(3)]));
    }

    [Fact]
    public void A_first_line_alone_at_the_bottom_moves_to_the_next_page()
    {
        Assert.Equal([8, 3], PerPage(Fillers(8), [Lines(3)]));
        Assert.Equal([9, 2], PerPage(Fillers(8), [Lines(3, Tall with { WidowControl = false })]));
    }

    [Fact]
    public void A_last_line_alone_at_the_top_takes_another_line_with_it()
    {
        Assert.Equal([8, 2], PerPage(Fillers(6), [Lines(4)]));
        Assert.Equal([9, 1], PerPage(Fillers(6), [Lines(4, Tall with { WidowControl = false })]));
    }

    [Fact]
    public void Lines_kept_together_move_as_a_whole()
    {
        Assert.Equal([7, 4], PerPage(Fillers(7), [Lines(4, Tall with { KeepLinesTogether = true })]));
    }

    [Fact]
    public void A_paragraph_kept_with_the_next_moves_with_it()
    {
        var heading = Filler() with { Format = Tall with { KeepWithNext = true } };

        Assert.Equal([8, 3], PerPage(Fillers(8), [heading, Lines(2)]));
        Assert.Equal([9, 2], PerPage(Fillers(8), [Filler(), Lines(2)]));
    }

    [Fact]
    public void A_group_taller_than_a_page_is_split()
    {
        Assert.Equal([9, 9, 3], PerPage(Fillers(1), [Lines(20, Tall with { KeepLinesTogether = true })]));
    }

    [Fact]
    public void Page_break_before_starts_a_new_page_but_never_an_empty_one()
    {
        var breaking = Filler() with { Format = Tall with { PageBreakBefore = true } };

        Assert.Equal([1, 1], PerPage([breaking, breaking]));
    }

    [Fact]
    public void Options_are_read_from_paragraphs_and_styles()
    {
        var document = Packages.Load(Package(
            "<w:p><w:pPr><w:keepNext/><w:keepLines w:val=\"1\"/><w:widowControl w:val=\"0\"/><w:pageBreakBefore/></w:pPr><w:r><w:t>x</w:t></w:r></w:p>"));
        var format = Assert.IsType<Paragraph>(document.Blocks[0]).Format;

        Assert.Equal((true, true, false, true), (format.KeepWithNext, format.KeepLinesTogether, format.WidowControl, format.PageBreakBefore));
        Assert.True(document.Styles.DefaultParagraph.WidowControl); // Sin nada que lo quite, Word lo aplica.
    }

    [Fact]
    public void Changed_options_are_written_in_schema_order()
    {
        var document = Packages.Load(Package("<w:p><w:pPr><w:keepNext/><w:jc w:val=\"center\"/></w:pPr><w:r><w:t>x</w:t></w:r></w:p>"));
        var paragraph = Assert.IsType<Paragraph>(document.Blocks[0]);
        var edited = document.ReplaceBlock(0, paragraph with
        {
            Format = paragraph.Format with { KeepWithNext = null, PageBreakBefore = true, WidowControl = false },
        });

        var bytes = Packages.Save(edited);
        var xml = Packages.DocumentXml(bytes);

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Contains("<w:pPr><w:pageBreakBefore /><w:widowControl w:val=\"0\" /><w:jc w:val=\"center\" /></w:pPr>", xml, StringComparison.Ordinal);
        var reloaded = Assert.IsType<Paragraph>(Packages.Load(bytes).Blocks[0]).Format;
        Assert.Equal((null, true, false), (reloaded.KeepWithNext, reloaded.PageBreakBefore, reloaded.WidowControl));
    }

    [Fact]
    public void Table_rows_kept_with_the_next_move_together()
    {
        Table Rows(bool keep) => new(null, [], default,
        [
            .. Enumerable.Range(0, 3).Select(i => new TableRow([new TableCell([Filler() with { Format = Tall with { KeepWithNext = keep && i < 2 } }])])),
        ]);
        int[] Pages(bool keep) =>
            [.. PageLayout.Paginate(new Document([.. Fillers(7), Rows(keep)])).Select(p => p.Items.OfType<TextPrimitive>().Count())];

        Assert.Equal([9, 1], Pages(keep: false));
        Assert.Equal([7, 3], Pages(keep: true));
    }

    [Fact]
    public void The_selection_gives_every_paragraph_it_covers()
    {
        var document = new Document([Filler(), Filler() with { Format = Tall with { KeepWithNext = true } }, Filler()]);

        var selected = document.SelectedParagraphs(new TextPosition(BlockPath.Top(1), 0), new TextPosition(BlockPath.Top(0), 0)).ToList();

        Assert.Equal([false, true], selected.Select(p => document.Styles.Resolve(p).KeepWithNext));
    }

    [Fact]
    public void Format_exceptions_are_read_and_written()
    {
        var document = Packages.Load(Package("<w:p><w:pPr><w:suppressLineNumbers/></w:pPr><w:r><w:t>x</w:t></w:r></w:p>"));
        var paragraph = Assert.IsType<Paragraph>(document.Blocks[0]);
        Assert.Equal(true, paragraph.Format.SuppressLineNumbers);

        var bytes = Packages.Save(document.ReplaceBlock(0, paragraph with { Format = paragraph.Format with { SuppressHyphenation = true } }));

        Assert.Equal(0, Packages.SchemaErrors(bytes));
        Assert.Contains("<w:suppressLineNumbers /><w:suppressAutoHyphens />", Packages.DocumentXml(bytes), StringComparison.Ordinal);
    }

    [Fact]
    public void Line_numbers_go_in_the_left_margin_skipping_suppressed_paragraphs()
    {
        var page = PageSetup.Default with { LineNumbers = new LineNumbering(CountBy: 2) };
        var suppressed = Filler() with { Format = Tall with { SuppressLineNumbers = true } };
        var pages = PageLayout.Paginate(new Document([.. Fillers(2), suppressed, .. Fillers(8)]) { Page = page });

        var labels = pages[0].Items.OfType<LabelPrimitive>().ToList();
        Assert.Equal(4, labels.Count); // Ocho líneas numeradas en la primera página: se ven 2, 4, 6 y 8.
        Assert.All(labels, l => Assert.Equal(96 - 24, l.Box.Right, 1)); // A 0,25 in del texto.
        Assert.Single(pages[1].Items.OfType<LabelPrimitive>()); // Cada página vuelve a empezar: se ve el 2.
    }

    [Fact]
    public void Line_numbering_is_read_and_written()
    {
        var document = Packages.Load(Package("<w:p><w:r><w:t>x</w:t></w:r></w:p>",
            "<w:lnNumType w:countBy=\"5\" w:start=\"9\" w:restart=\"newSection\"/>"));
        Assert.Equal(new LineNumbering(5, 10, LineNumberRestart.NewSection), document.Page!.LineNumbers);

        var saved = Packages.Save(document with { Page = document.Page with { LineNumbers = new LineNumbering(1, 1, LineNumberRestart.Continuous) } });

        Assert.Equal(0, Packages.SchemaErrors(saved));
        Assert.Contains("<w:lnNumType w:countBy=\"1\" w:restart=\"continuous\" />", Packages.DocumentXml(saved), StringComparison.Ordinal);
    }

    private static byte[] Package(string body, string section = "") => Packages.WithDocumentXml(Base,
        $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body>{body}<w:sectPr>{section}</w:sectPr></w:body></w:document>");
}
