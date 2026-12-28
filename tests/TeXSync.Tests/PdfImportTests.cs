using System.Collections.Immutable;
using System.Text;
using Avalonia.Threading;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pdf;
using TeXSync.Model;
using TeXSync.Pdfium;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Abrir un PDF como documento (ADR-0034): se exporta uno y se comprueba lo que se deduce de él.</summary>
public sealed class PdfImportTests
{
    private const string Filler = "Este párrafo es lo bastante largo como para ocupar varios renglones de la página, porque así se comprueba que al leerlo vuelve a quedar en uno solo y no en tantos como renglones tenía. ";

    public PdfImportTests() => Headless.Start();

    private static async Task<byte[]> Export(Document document)
    {
        using var output = new MemoryStream();
        await PdfExport.WriteAsync(document, output, "Prueba");
        return output.ToArray();
    }

    private static Document New(params Block[] blocks) => DocxFile.New(PageSetup.ForRegion("ES"), "es-ES") with { Blocks = [.. blocks] };

    private static Paragraph Text(string text, string? style = null, RunFormat format = default) => new(style, [new TextRun(text, format)]);

    private static async Task<Document> RoundTrip(params Block[] blocks) => PdfImport.Load(await Export(New(blocks)));

    [Fact]
    public async Task Paragraphs_come_back_whole_and_headings_keep_their_order()
    {
        var read = await RoundTrip(Text("Introducción", "Heading1"), Text(Filler + Filler), Text("Detalles", "Heading2"), Text(Filler), Text("Final", "Heading1"), Text("Adiós."));

        Assert.Equal(DocumentKind.Article, read.Kind);
        Assert.Equal((Filler + Filler).Trim(), read.Blocks[1].PlainText);
        var headings = read.Blocks.OfType<Paragraph>().Where(p => p.StyleId is not null).ToList();
        Assert.Equal(["Introducción", "Detalles", "Final"], headings.Select(h => h.PlainText));
        Assert.Equal(headings[2].StyleId == "Heading1" ? "Heading2" : "Heading1", headings[1].StyleId);
    }

    [Theory]
    [InlineData("El péndulo es un problema de la teoría de control que se usa en las clases.", "es-ES")]
    [InlineData("The pendulum is one of the problems that are used in the study of control.", "en-US")]
    public async Task The_language_is_told_by_the_text(string text, string language)
    {
        var read = await RoundTrip(Text("Uno", "Heading1"), Text(text));

        Assert.All(read.Blocks, b => Assert.Equal(language, read.Styles.Resolve((Paragraph)b).Language));
    }

    [Fact]
    public async Task Page_size_and_character_format_are_kept()
    {
        var page = PageSetup.ForRegion("MX");
        var read = PdfImport.Load(await Export(New(new Paragraph(null,
        [
            new TextRun("normal "), new TextRun("negrita", new RunFormat(Bold: true)), new TextRun(" y "), new TextRun("cursiva", new RunFormat(Italic: true)),
            new TextRun(" y "), new TextRun("rojo", new RunFormat(Color: "C00000")), new TextRun(", x"), new TextRun("2", new RunFormat(Script: ScriptPosition.Superscript)), new TextRun("."),
        ])) with { Page = page }));

        Assert.Equal(page.Width.Points, read.Page!.Width.Points, 0.6);
        Assert.Equal(page.Height.Points, read.Page!.Height.Points, 0.6);
        var runs = Assert.IsType<Paragraph>(Assert.Single(read.Blocks)).Inlines.OfType<TextRun>().ToList();
        Assert.Equal("normal negrita y cursiva y rojo, x2.", string.Concat(runs.Select(r => r.Text)));
        Assert.Equal("negrita", Assert.Single(runs, r => r.Format.Bold).Text.Trim());
        Assert.Equal("cursiva", Assert.Single(runs, r => r.Format.Italic).Text.Trim());
        Assert.Equal("rojo", Assert.Single(runs, r => r.Format.Color == "C00000").Text.Trim());
        Assert.Equal("2", Assert.Single(runs, r => r.Format.Script == ScriptPosition.Superscript).Text);
    }

    [Fact]
    public async Task A_page_without_a_size_opens_as_a_letter_and_can_be_exported()
    {
        var read = PdfImport.Load("%PDF-1.4\n1 0 obj<</Type/Catalog/Pages 2 0 R>>endobj 2 0 obj<</Type/Pages/Kids[3 0 R]/Count 1>>endobj 3 0 obj<</Type/Page/Parent 2 0 R/MediaBox[0 0 600 800]/CropBox[600 800 1000 1000]>>endobj trailer<</Root 1 0 R>>"u8.ToArray());

        Assert.Equal((612, 792), (read.Page!.Width.Points, read.Page.Height.Points));
        Assert.NotEmpty(await Export(read));
    }

    [Fact]
    public async Task Lists_come_back_with_their_levels()
    {
        var document = New(Text("Antes de la lista."), Item("Uno", 1, 0), Item("Dentro", 1, 1), Item("Dos", 1, 0), Text("Y los pasos:"), Item("Primero", 2, 0), Item("Segundo", 2, 0));
        document = document with
        {
            Styles = document.Styles with
            {
                Lists = ImmutableDictionary<int, ListDefinition>.Empty.Add(1, ListDefinition.Default(numbered: false, 1)).Add(2, ListDefinition.Default(numbered: true, 2)),
            },
        };
        var read = PdfImport.Load(await Export(document));

        var items = read.Blocks.OfType<Paragraph>().Where(p => p.List is not null).ToList();
        Assert.Equal([("Uno", 0), ("Dentro", 1), ("Dos", 0), ("Primero", 0), ("Segundo", 0)], items.Select(p => (p.PlainText, p.List!.Value.Level)));
        Assert.False(read.Styles.Lists[items[0].List!.Value.List].IsNumbered(0));
        Assert.True(read.Styles.Lists[items[3].List!.Value.List].IsNumbered(0));

        static Paragraph Item(string text, int list, int level) => Text(text) with { List = new ListItem(list, level) };
    }

    [Fact]
    public async Task A_table_that_goes_on_without_repeating_its_heading_is_only_one()
    {
        var line = new Border(BorderStyle.Solid, 0.5, null);
        var rows = Enumerable.Range(1, 70).Select(i => new TableRow([new TableCell([Text($"Pieza {i}")]), new TableCell([Text($"{i * 3} kg")])]));
        var read = await RoundTrip(Text("Antes."), new Table(null, [Length.FromPoints(180), Length.FromPoints(90)], new BorderSet(line, line, line, line, line, line), [.. rows]), Text("Después."));

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal(70, table.Rows.Length);
        Assert.DoesNotContain(table.Rows, r => r.RepeatHeader);
    }

    [Fact]
    public async Task What_only_a_few_pages_repeat_is_not_a_footer()
    {
        var pages = Enumerable.Range(0, 14).SelectMany(i => new[] { Text($"Anexo {(char)('A' + i)}", ParagraphFormat.None with { PageBreakBefore = i > 0 }) }
            .Concat(i % 5 == 1 ? [Text("Suma y sigue", ParagraphFormat.None with { SpaceBefore = 650 })] : []));
        var read = await RoundTrip([.. pages]);

        Assert.Equal(3, read.Blocks.Count(b => b.PlainText == "Suma y sigue"));
        Assert.DoesNotContain(read.Headers.Footer?.Blocks ?? [], b => b.PlainText.Contains("Suma", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Text_between_two_tables_is_not_a_row()
    {
        var line = new Border(BorderStyle.Solid, 0.5, null);
        Table Grid(string name) => new(null, [Length.FromPoints(180), Length.FromPoints(90)], new BorderSet(line, line, line, line, line, line),
            [.. Enumerable.Range(1, 3).Select(i => new TableRow([new TableCell([Text($"{name} {i}")]), new TableCell([Text($"{i * 3} kg")])]))]);
        var read = await RoundTrip(Grid("Pieza"), Text("Suma y sigue."), Text("Total: 18 kg."), Grid("Tornillo"));

        Assert.Equal([3, 3], read.Blocks.OfType<Table>().Select(t => t.Rows.Length));
        Assert.Equal("Suma y sigue. Total: 18 kg.", string.Join(' ', read.Blocks.OfType<Paragraph>().Select(p => p.PlainText).Where(t => t.Length > 0)));
    }

    [Fact]
    public async Task Tables_with_rules_come_back_cell_by_cell()
    {
        var line = new Border(BorderStyle.Solid);
        string[][] cells = [["Método", "Error"], ["Una red pequeña con un nombre largo que ocupa dos renglones", "0,11"], ["PID", "0,32"]];
        var read = await RoundTrip(Text("Antes."), new Table(null, [Length.FromPoints(180), Length.FromPoints(90)], new BorderSet(line, line, line, line, line, line),
            [.. cells.Select(row => new TableRow([.. row.Select(c => new TableCell([Text(c)]))]))]), Text("Después."));

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal(cells, table.Rows.Select(r => r.Cells.Select(c => c.PlainText).ToArray()));
        Assert.Equal(["Antes.", "Después."], read.Blocks.OfType<Paragraph>().Select(p => p.PlainText));
    }

    private static Paragraph Text(string text, ParagraphFormat format, string? style = null) => Text(text, style) with { Format = format };

    [Fact]
    public async Task Headers_and_footers_stay_out_of_the_text_and_keep_the_page_number()
    {
        var none = ParagraphFormat.None;
        var pages = Enumerable.Range(1, 4).SelectMany(i => new Block[] { Text($"Parte {(char)('A' + i)}", none with { PageBreakBefore = i > 1 }, "Heading1"), Text(Filler) });
        var document = New([.. pages]) with
        {
            Headers = new HeaderSet(
                Header: new HeaderFooter([Text("Memoria del proyecto")]),
                Footer: new HeaderFooter([new Paragraph(null, [new TextRun("Versión 3 "), new TextRun("1") { Field = "PAGE" }])])),
        };
        var read = PdfImport.Load(await Export(document));

        Assert.DoesNotContain(read.Blocks, b => b.PlainText.Contains("Memoria", StringComparison.Ordinal) || b.PlainText.Contains("Versión", StringComparison.Ordinal));
        Assert.Equal("Memoria del proyecto", read.Headers.Header!.Blocks[0].PlainText.Trim());
        Assert.Equal("PAGE", Assert.Single(read.Headers.Footer!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>(), r => r.Field is not null).Field);
        Assert.False(read.Headers.TitlePage);
    }

    [Fact]
    public async Task A_page_left_half_empty_is_a_page_break_and_a_large_gap_is_kept()
    {
        var read = await RoundTrip(Text("Uno", "Heading1"), Text(Filler), Text(Filler, ParagraphFormat.None with { SpaceBefore = 90 }), Text("Dos", ParagraphFormat.None with { PageBreakBefore = true }, "Heading1"), Text(Filler));

        var paragraphs = read.Blocks.OfType<Paragraph>().ToList();
        Assert.Same(paragraphs[3], Assert.Single(paragraphs, p => p.Format.PageBreakBefore == true));
        Assert.InRange(paragraphs[2].Format.SpaceBefore ?? 0, 75, 105);
        Assert.Null(paragraphs[4].Format.SpaceBefore);
    }

    /// <summary>Lo que Word lee del archivo: sus estilos, el sitio de un capítulo y el número de cada página.</summary>
    [Fact]
    public async Task Saved_as_Word_it_keeps_the_look_the_chapter_starts_and_the_page_numbers()
    {
        var none = ParagraphFormat.None;
        var chapters = Enumerable.Range(1, 4).SelectMany(i => new Block[]
        {
            new Paragraph(null, []) { Format = none with { PageBreakBefore = i > 1, ExactLineHeight = i == 1 ? 1 : 80, SpaceAfter = 0 } },
            Text($"Resultados {(char)('A' + i)}", none with { SpaceBefore = 0 }, "Heading1"),
            Text(Filler), Text(Filler + Filler), Text(Filler),
        });
        var document = New([.. chapters]);
        document = document with
        {
            Page = document.Page! with { Numbering = new PageNumbering(Start: 0) },
            Headers = new HeaderSet(Footer: new HeaderFooter([new Paragraph(null, [new TextRun("Hoja "), new TextRun("1") { Field = "PAGE" }])])),
        };
        var read = PdfImport.Load(await Export(document));
        using var file = new MemoryStream();
        DocxFile.Save(read, file);
        file.Position = 0;
        var word = DocxFile.Load(file);

        Assert.Equal(0, word.Page!.Numbering.Start);
        var title = word.Blocks.OfType<Paragraph>().Last(p => p.StyleId is not null);
        Assert.Equal(read.Styles.Paragraphs[title.StyleId!].FontSize, word.Styles.Resolve(title).FontSize);
        Assert.Equal(read.Styles.DefaultParagraph.FontSize, word.Styles.DefaultParagraph.FontSize);
        Assert.Equal(read.Styles.DefaultParagraph.FontFamily, word.Styles.DefaultParagraph.FontFamily);

        // El salto y el sitio van en un párrafo vacío: Word quita el espacio anterior de un título con salto de página.
        Assert.Null(title.Format.PageBreakBefore);
        var above = (Paragraph)word.Blocks[word.Blocks.IndexOf(title) - 1];
        Assert.True(above.Format.PageBreakBefore);
        Assert.Equal(document.Page.Margins.Top.Points + 80, word.Page.Margins.Top.Points + above.Format.ExactLineHeight!.Value, 5.0);
    }

    [Fact]
    public void A_document_of_another_format_keeps_its_last_section_in_Word()
    {
        var page = PageSetup.ForRegion("ES") with { Columns = new TextColumns(2, Length.FromPoints(20)), Numbering = new PageNumbering(NumberFormat.LowerRoman, 5) };
        using var file = new MemoryStream();
        DocxFile.Save(new Document([Text(Filler)]) { Page = page, Styles = New().Styles, LastSectionStart = SectionStart.OddPage }, file);
        file.Position = 0;
        var word = DocxFile.Load(file);

        Assert.Equal(2, word.Page!.Columns!.Count);
        Assert.Equal(page.Numbering, word.Page.Numbering);
        Assert.Equal(SectionStart.OddPage, word.LastSectionStart);
    }

    [Fact]
    public async Task Portrait_and_landscape_pages_are_two_sections()
    {
        var page = PageSetup.ForRegion("ES");
        var wide = page with { Width = page.Height, Height = page.Width, Orientation = PageOrientation.Landscape };
        var read = PdfImport.Load(await Export(New(Text("Vertical. " + Filler) with { Section = new Section(page, HeaderSet.Empty) }, Text("Apaisada. " + Filler)) with { Page = wide }));

        Assert.Equal(PageOrientation.Portrait, Assert.IsType<Paragraph>(read.Blocks[0]).Section!.Page!.Orientation);
        Assert.Equal(PageOrientation.Landscape, read.Page!.Orientation);
        Assert.Equal(2, read.Blocks.Length);
        Assert.NotEqual(true, ((Paragraph)read.Blocks[1]).Format.PageBreakBefore);
    }

    [Fact]
    public async Task A_contents_list_comes_back_as_one_and_not_as_a_table()
    {
        var page = PageSetup.ForRegion("ES");
        string[] entries = ["Introducción\t3", "Resultados\t12", "Final\t20"];
        ImmutableArray<TabStop> tabs = [new TabStop((page.Width - page.Margins.Left - page.Margins.Right).Points, TabAlignment.Right, TabLeader.Dot)];
        var read = await RoundTrip([Text("Índice", "Heading1"), .. entries.Select(t => Text(t, ParagraphFormat.None with { Tabs = tabs })), Text("Introducción", "Heading1"), Text(Filler)]);

        Assert.Empty(read.Blocks.OfType<Table>());
        var found = read.Blocks.OfType<Paragraph>().Where(p => p.Field is not null).ToList();
        Assert.Equal(entries, found.Select(p => p.PlainText));
        Assert.All(found, e => Assert.Equal(TabLeader.Dot, e.Format.Tabs[^1].Leader));
    }

    [Fact]
    public async Task A_table_with_three_rules_does_not_get_a_grid()
    {
        var line = new Border(BorderStyle.Solid);
        string[][] cells = [["Método", "Error"], ["PID", "0,32"], ["LQR", "0,21"], ["Red", "0,11"]];
        var rows = cells.Select((row, i) => new TableRow([.. row.Select(c => new TableCell([Text(c)], Borders: new BorderSet(Top: i < 2 ? line : null, Bottom: i == 3 ? line : null)))]));
        var read = await RoundTrip(Text("Antes. " + Filler), new Table(null, [Length.FromPoints(180), Length.FromPoints(90)], default, [.. rows]), Text("Después."));

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal(cells, table.Rows.Select(r => r.Cells.Select(c => c.PlainText).ToArray()));
        Assert.Null(table.Borders.InsideHorizontal);
        Assert.All(table.Rows.Index(), r => Assert.Equal(r.Index < 2, r.Item.Cells[0].Borders.Top is not null));
        Assert.NotNull(table.Rows[^1].Cells[0].Borders.Bottom);
        Assert.All(table.Rows.SelectMany(r => r.Cells), c => Assert.Null(c.Borders.Left));
    }

    [Fact]
    public async Task Justified_lines_stretch_their_spaces_and_not_the_place_after_a_hyphen_or_a_slash()
    {
        var text = string.Concat(Enumerable.Repeat("El propulsor Hidro-boil alcanza una velocidad de 40 km/h en todas las pruebas extraordinariamente cortas. ", 8));
        using var file = PdfFile.Open(await Export(New(Text(text) with { Alignment = ParagraphAlignment.Justify })), out _)!;
        using var page = file.Page(1)!;

        var glyphs = page.Glyphs();
        var after = glyphs.Zip(glyphs.Skip(1)).Where(p => p.First.Text is "-" or "/" && p.Second.Baseline == p.First.Baseline).ToList();
        Assert.True(after.Count > 8);
        Assert.All(after, p => Assert.InRange(p.Second.Left - p.First.Right, -1, 1));
        var rights = glyphs.GroupBy(g => Math.Round(g.Baseline)).Select(l => l.Max(g => g.Right)).SkipLast(1).ToList();
        Assert.InRange(rights.Max() - rights.Min(), 0, 1.5);
    }

    [Fact]
    public async Task A_presentation_comes_back_slide_by_slide()
    {
        var talk = LatexFile.Load(Encoding.UTF8.GetBytes("""
            \documentclass[aspectratio=169]{beamer}
            \begin{document}
            \begin{frame}{Resultados} Todo va bien. \end{frame}
            \begin{frame}{Final} Gracias. \end{frame}
            \end{document}
            """));
        var read = PdfImport.Load(await Export(talk));

        Assert.Equal(DocumentKind.Presentation, read.Kind);
        Assert.Equal(["Resultados", "Final"], read.Blocks.OfType<Paragraph>().Where(p => p.StyleId == Slides.TitleStyle).Select(p => p.PlainText));
        Assert.Contains("\\begin{frame}", LatexFile.Export(read).Tex, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_degree_sign_of_TeX_is_a_letter_and_not_a_raised_circle()
    {
        var circle = new RunFormat(Font: "Cambria Math", Script: ScriptPosition.Superscript);
        var read = await RoundTrip(new Paragraph(null, [new TextRun("Agua a 25 "), new TextRun("∘", circle), new TextRun("C y nada más.")]));

        var run = Assert.IsType<TextRun>(Assert.Single(Assert.IsType<Paragraph>(Assert.Single(read.Blocks)).Inlines));
        Assert.Equal("Agua a 25 °C y nada más.", run.Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_link_without_a_line_below_looks_like_the_text(bool isPlain)
    {
        var link = new Wrapper(Wrapper.Link) { Target = "https://example.org/a", IsPlain = isPlain };
        var written = New(new Paragraph(null, [new TextRun("Ver el "), new TextRun("archivo original") { Wrapper = link }, new TextRun(" en la red.")]));
        var read = PdfImport.Load(await Dispatcher.UIThread.InvokeAsync(() => Export(written)));

        var run = Assert.Single(((Paragraph)Assert.Single(read.Blocks)).Inlines.OfType<TextRun>(), r => r.Wrapper is not null);
        Assert.Equal("https://example.org/a", run.Wrapper!.Target);
        Assert.True(isPlain == run.Wrapper.IsPlain, "leído " + run);
        using var word = new MemoryStream();
        DocxFile.Save(read, word);
        word.Position = 0;
        var saved = Assert.Single(((Paragraph)DocxFile.Load(word).Blocks[0]).Inlines.OfType<TextRun>(), r => r.Wrapper is not null);
        Assert.True(isPlain == saved.Format.Style is null, "guardado " + saved);
    }

    [Fact]
    public async Task A_numbered_equation_stays_in_the_middle_with_its_number_at_the_margin()
    {
        var page = PageSetup.ForRegion("ES");
        var width = (page.Width - page.Margins.Left - page.Margins.Right).Points;
        var read = await RoundTrip(Text(Filler), new Paragraph(null, [new TextRun("\tCátodo: a + b = c\t(III.1)")])
        {
            Format = ParagraphFormat.None with { Tabs = [new TabStop(width / 2, TabAlignment.Center), new TabStop(width, TabAlignment.Right)] },
        }, Text(Filler));

        var equation = Assert.IsType<Paragraph>(read.Blocks[1]);
        Assert.Equal("\tCátodo: a + b = c\t(III.1)", equation.PlainText);
        Assert.Equal([TabAlignment.Center, TabAlignment.Right], equation.Format.Tabs.Select(t => t.Alignment));
        Assert.Equal(width / 2, equation.Format.Tabs[0].Position, 1.5);
        Assert.Equal(width, equation.Format.Tabs[1].Position, 1.5);
    }

    [Fact]
    public void A_formula_with_accented_letters_is_cut_whole()
    {
        // El punto de «V̇» viene en la letra del texto y no en la de las fórmulas.
        var roman = new PdfFont("LMRoman10-Regular", false, false, false, true);
        var math = new PdfFont("LMMathItalic10-Regular", false, true, false, true);
        static Word Of(string text, double left, double baseline, double size, params PdfFont[] fonts) =>
            new([.. text.Select((c, i) => new Letter(new PdfGlyph(c.ToString(), left + (i * 5), left + (i * 5) + 5, baseline, size, fonts[Math.Min(i, fonts.Length - 1)], "000000"), null))]);
        var rows = PageReader.Rows(
        [
            Of("caudal", 62, 250, 11, roman), Of("húmedo:", 100, 250, 11, roman),
            Of("Pabs", 291, 285.8, 11, math), Of("Tref", 373, 285.8, 11, math),
            Of("˙Vrefseco", 215, 293.2, 11, roman, math), Of("=", 262, 293.2, 11, roman), Of("(8)", 520, 293.2, 11, roman),
            Of("Pref", 320, 300.7, 11, math), Of("Tmed", 372, 300.7, 11, math),
            Of("Se", 62, 323.8, 11, roman), Of("presupone", 80, 323.8, 11, roman),
        ]);
        PdfBox? box = null;
        var pieces = new ParagraphReader(1.2, new PageContent(612, 792, rows, IsPicture: false), Declared.Of([], []), b => (box = b) is null ? null : [1]).Read(new Column(rows, 62, 550));

        Assert.IsType<FigurePiece>(pieces[1]);
        Assert.Equal(3, pieces.Count);
        Assert.True(box is { Left: < 216, Right: > 534, Top: < 278, Bottom: > 301 });
    }

    [Fact]
    public async Task What_was_read_can_be_saved_as_Word_and_LaTeX()
    {
        var read = await RoundTrip(Text("Introducción", "Heading1"), Text(Filler));
        using var word = new MemoryStream();
        DocxFile.Save(read, word);
        word.Position = 0;

        Assert.Equal(read.Blocks.Select(b => b.PlainText), DocxFile.Load(word).Blocks.Select(b => b.PlainText));
        Assert.Contains("section", LatexFile.Export(read).Tex, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no es un PDF")]
    [InlineData("%PDF-1.7\nroto")]
    public void Damaged_files_say_so(string content)
    {
        var error = Assert.Throws<InvalidDataException>(() => PdfImport.Load(Encoding.ASCII.GetBytes(content)));
        Assert.Contains("dañado", error.Message, StringComparison.Ordinal);
    }
}
