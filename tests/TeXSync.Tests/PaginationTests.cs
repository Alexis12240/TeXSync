using System.Collections.Immutable;
using System.Diagnostics;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>
/// Paginación por secciones, contra <c>tests/paginacion/tesis.docx</c> (hecho en Word con <c>crear-tesis.ps1</c>; lo
/// que Word muestra en cada página está en <c>tesis.word.txt</c>). Hay una prueba por brecha con Word y LaTeX: las que
/// llevan <c>Skip</c> dicen en qué etapa se cierran.
/// </summary>
public sealed class PaginationTests
{
    /// <summary>El pie de cada página en Word.</summary>
    private static readonly string[] WordFooters = ["", "i", "1", "2", "3", "4", "5", "Página 6 · hoja de 2", "Página 7 · hoja de 2"];

    private static readonly string[] WordHeaders =
        ["", "Índice general", "Paginación por secciones", "Paginación por secciones", "Paginación por secciones", "Paginación por secciones", "Resultados en horizontal", "Anexo a dos columnas", "Anexo a dos columnas"];

    public PaginationTests() => Headless.Start();

    private static string Sample(string name)
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "TeXSync.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return Path.Combine(folder, "tests", "paginacion", name);
    }

    private static Document Thesis() => DocxFile.Load(Sample("tesis.docx"));

    /// <summary>Dibuja los gráficos y las imágenes que LaTeX no admite, como la aplicación.</summary>
    private static readonly LatexPainter Painter = new(Pictures.ToPng, Pictures.Draw);

    private static string Tex(Document document) => LatexFile.Export(document).Tex;

    private static string Text(PageStory story) =>
        string.Concat(story.Items.OfType<TextPrimitive>().SelectMany(l => l.Line.TextRuns).Select(r => r.Text.ToString()))
            .Replace("\u00B6", string.Empty, StringComparison.Ordinal).Trim('\r', '\n', ' ', '\u200B');

    [Fact]
    public void Thesis_has_the_sections_and_the_pages_of_Word()
    {
        var pages = PageLayout.Paginate(Thesis());
        Assert.Equal(WordFooters.Length, pages.Length);
        Assert.Equal([1, 2, 3, 3, 3, 3, 4, 5, 5], pages.Select(p => 1 + pages.Select(q => q.Section).Distinct().ToList().IndexOf(p.Section)));
        Assert.True(pages[6].Size.Width > pages[6].Size.Height);
    }

    // ---- Etapas 1 y 2: numeración por sección en el modelo, en Word y en la página.

    /// <summary>Sin errores de esquema para el Word de ahora (el validador de 2007 no admite los atributos de <c>w:tblLook</c> que Word escribe).</summary>
    private static void AssertValid(byte[] package)
    {
        using var word = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(new MemoryStream(package), false);
        Assert.Empty(new DocumentFormat.OpenXml.Validation.OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365)
            .Validate(word, TestContext.Current.CancellationToken).Select(e => $"{e.Part?.Uri} {e.Path?.XPath}: {e.Description}"));
    }

    /// <summary>Los párrafos que cierran las secciones de la tesis; la última es <c>null</c>.</summary>
    private static int?[] Sections(Document document) => [.. document.SectionHeaders().Select(s => s.Section)];

    [Fact]
    public void Page_numbering_is_read_and_written_per_section()
    {
        var document = Thesis();
        var sections = Sections(document);
        Assert.Equal(
            [PageNumbering.Default, new(NumberFormat.LowerRoman, 1), new(NumberFormat.Arabic, 1), PageNumbering.Default, PageNumbering.Default],
            sections.Select(s => document.PageOf(s).Numbering));

        var chapters = new PageNumbering(NumberFormat.UpperLetter, 4, 1, ChapterSeparator.EnDash);
        var edited = document.SetPageNumbering(sections[1], new PageNumbering(NumberFormat.Dashed)).SetPageNumbering(sections[2], PageNumbering.Default).SetPageNumbering(null, chapters);
        var saved = Save(edited);
        AssertValid(saved);
        var xml = DocumentXml(saved);
        Assert.Contains("<w:pgNumType w:fmt=\"numberInDash\"", xml, StringComparison.Ordinal);
        Assert.Equal(2, xml.Split("<w:pgNumType").Length - 1);
        var reloaded = Load(saved);
        Assert.Equal([PageNumbering.Default, new(NumberFormat.Dashed), PageNumbering.Default, PageNumbering.Default, chapters], sections.Select(s => reloaded.PageOf(s).Numbering));
        Assert.Equal("2\u2013D", chapters.Text(4, "2"));
    }

    [Fact]
    public void Unlinking_a_section_gives_it_a_copy_with_its_table_and_logo()
    {
        // La tercera sección se vincula a la del índice (tabla con el logo) y se desvincula: su copia se edita aparte.
        var document = Thesis();
        var sections = Sections(document);
        Assert.All(sections, s => Assert.False(document.IsLinkedToPrevious(s, HeaderSlot.Header)));
        var linked = document.SetLinkedToPrevious(sections[2], HeaderSlot.Header, true);
        Assert.True(linked.IsLinkedToPrevious(sections[2], HeaderSlot.Header));
        Assert.Contains("Índice general", Text(PageLayout.Paginate(linked)[2].Header), StringComparison.Ordinal);
        var reloaded = Load(Save(linked));
        Assert.Null(reloaded.HeadersOf(sections[2]).Header);

        foreach (var from in (Document[])[linked, reloaded])
        {
            var apart = from.SetLinkedToPrevious(sections[2], HeaderSlot.Header, false);
            var own = apart.HeadersOf(sections[2]).Header!;
            var table = Assert.IsType<Table>(own.Blocks[0]);
            var cell = table.Rows[0].Cells[1];
            var changed = table.ReplaceRow(0, table.Rows[0].ReplaceCell(1, cell with { Blocks = [((Paragraph)cell.Blocks[0]) with { Inlines = [new TextRun("Cuerpo")] }] }));
            apart = apart.WithStory(own, apart.StoryDocument(own).ReplaceBlock(0, changed)).Document;

            var saved = Save(apart);
            AssertValid(saved);
            var pages = PageLayout.Paginate(Load(saved));
            Assert.Contains("Índice general", Text(pages[1].Header), StringComparison.Ordinal);
            Assert.Contains("Cuerpo", Text(pages[2].Header), StringComparison.Ordinal);
            Assert.Equal(2, Load(saved).SectionHeaders().Count(s => s.Headers.Header is { } h && h.Blocks.OfType<Table>().Any(t => t.Rows[0].Cells[0].Blocks.OfType<Paragraph>().Any(p => p.Inlines.Any(i => i is Image)))));
        }
    }

    [Fact]
    public void Removing_a_header_does_not_bring_back_the_previous_one()
    {
        var document = Thesis();
        var sections = Sections(document);
        var removed = document.RemoveStory(sections[2], HeaderSlot.Header);
        var saved = Save(removed);
        AssertValid(saved);
        Assert.All((Document[])[removed, Load(saved)], d => Assert.Equal(
            ["", "Índice general", "", "", "", "", "Resultados en horizontal", "Anexo a dos columnas", "Anexo a dos columnas"],
            PageLayout.Paginate(d).Select(p => Text(p.Header).Trim('\n', '\r'))));

        // El de la primera sección desaparece del todo.
        var first = document.RemoveStory(sections[0], HeaderSlot.Footer);
        Assert.Null(Load(Save(first)).HeadersOf(sections[0]).Footer);
    }

    [Fact]
    public void Footers_show_the_numbers_of_Word() =>
        Assert.Equal(WordFooters, PageLayout.Paginate(Thesis()).Select(p => Text(p.Footer)));

    /// <summary>Lo que hace Word 16 con cada comienzo de la segunda sección (medido exportando a PDF); vacía, una página en blanco.</summary>
    [Theory]
    [InlineData(SectionStart.NextPage, false, 1, 1, "1/1 1/3 2/3 3/3")]
    [InlineData(SectionStart.NextPage, false, 0, 1, "1/1 0/3 1/3 2/3")]
    [InlineData(SectionStart.NextPage, true, 1, 1, "1/1 - 1/3 2/3 3/3")]
    [InlineData(SectionStart.NextPage, true, 1, 2, "1/2 2/2 1/3 2/3 3/3")]
    [InlineData(SectionStart.OddPage, false, 1, 1, "1/1 1/3 2/3 3/3")]
    [InlineData(SectionStart.OddPage, false, 1, 2, "1/2 2/2 1/3 2/3 3/3")]
    [InlineData(SectionStart.OddPage, false, null, 1, "1/1 - 3/3 4/3 5/3")]
    [InlineData(SectionStart.EvenPage, false, 1, 1, "1/1 2/3 3/3 4/3")]
    [InlineData(SectionStart.Continuous, false, 5, 1, "1/1 6/3 7/3")]
    [InlineData(SectionStart.Continuous, false, null, 1, "1/1 2/3 3/3")]
    public void Restarts_parity_and_section_totals_follow_Word(SectionStart kind, bool evenAndOdd, int? start, int firstPages, string expected) =>
        Assert.Equal(expected, string.Join(' ', PageLayout.Paginate(TwoSections(kind, evenAndOdd, start, firstPages)).Select(p => Text(p.Footer) is { Length: > 0 } text ? text : "-")));

    /// <summary>Lo mismo en el PDF de LaTeX.</summary>
    [Theory]
    [InlineData(SectionStart.NextPage, true, 1, 1, "1/1 - 1/3 2/3 3/3")]
    [InlineData(SectionStart.OddPage, false, null, 1, "1/1 - 3/3 4/3 5/3")]
    [InlineData(SectionStart.EvenPage, false, 1, 1, "1/1 2/3 3/3 4/3")]
    [InlineData(SectionStart.Continuous, false, 5, 1, "1/1 6/3 7/3")]
    public void Exported_sections_restart_like_Word(SectionStart kind, bool evenAndOdd, int? start, int firstPages, string expected) =>
        Assert.Equal(expected, string.Join(' ', Compile(TwoSections(kind, evenAndOdd, start, firstPages)).Select(p => string.Concat(p.Text.Where(c => char.IsDigit(c) || c == '/')) is { Length: > 0 } text ? text : "-")));

    private static Document TwoSections(SectionStart kind, bool evenAndOdd, int? start, int firstPages)
    {
        var footer = new HeaderFooter([new Paragraph(null, [new TextRun("1") { Field = "PAGE" }, new TextRun("/"), new TextRun("1") { Field = "SECTIONPAGES" }])]);
        var headers = new HeaderSet(Footer: footer, EvenFooter: footer);
        return DocxFile.New(PageSetup.Default, "es-MX") with
        {
            Blocks =
            [
                new Paragraph(null, [new TextRun(string.Join('\f', Enumerable.Repeat("uno", firstPages)))]) { Section = new Section(PageSetup.Default, headers) },
                new Paragraph(null, [new TextRun("dos\fdos\fdos")]),
            ],
            Page = PageSetup.Default with { Numbering = new PageNumbering(Start: start) },
            LastSectionStart = kind,
            EvenAndOddHeaders = evenAndOdd,
        };
    }

    [Fact]
    public void Field_switches_and_chapter_numbers_format_the_page()
    {
        string[] fields = ["PAGE", "PAGE \\* roman", "PAGE  \\* ROMAN \\* MERGEFORMAT", "PAGE \\* alphabetic", "PAGE \\* ArabicDash", "NUMPAGES \\* Roman"];
        var document = DocxFile.New(PageSetup.Default, "es-MX");
        document = document with
        {
            Styles = document.Styles with { Lists = document.Styles.Lists.Add(77, new ListDefinition(77, [new ListLevel(NumberFormat.UpperRoman, "%1.")])) },
            Blocks =
            [
                new Paragraph("Heading1", [new TextRun("Uno")]) { List = new ListItem(77, 0) },
                new Paragraph(null, [new TextRun("texto\ftexto")]),
                new Paragraph("Heading1", [new TextRun("Dos")]) { List = new ListItem(77, 0), Format = new ParagraphFormat { PageBreakBefore = true } },
            ],
            Page = PageSetup.Default with { Numbering = new PageNumbering(NumberFormat.Arabic, 4, 1, ChapterSeparator.Period) },
            Headers = new HeaderSet(Footer: new HeaderFooter([.. fields.Select(f => new Paragraph(null, [new TextRun("?") { Field = f }]))])),
        };
        var pages = PageLayout.Paginate(document);
        Assert.Equal(["I.4", "I.5", "II.6"], pages.Select(p => p.Number));
        Assert.Equal("II.6viVIf- 6 -III", Text(pages[2].Footer).Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal));
    }

    // ---- Etapa 4: LaTeX de salida.

    [Fact]
    public void Latex_keeps_the_header_of_every_section()
    {
        var tex = Tex(Thesis());
        Assert.All(WordHeaders.Where(h => h.Length > 0), h => Assert.Contains(h, tex, StringComparison.Ordinal));
        Assert.Contains("\\pagenumbering{roman}", tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Latex_keeps_the_first_page_and_the_even_and_odd_headers()
    {
        static HeaderFooter Story(string text) => new([new Paragraph(null, [new TextRun(text)])]);
        var document = DocxFile.New(PageSetup.Default, "es-MX") with
        {
            Blocks = [new Paragraph(null, [new TextRun("Texto.")])],
            EvenAndOddHeaders = true,
            Headers = new HeaderSet(Story("Impar"), Story("Primera"), Story("Par"), TitlePage: true),
        };
        var tex = Tex(document);
        Assert.Contains("\\thispagestyle", tex, StringComparison.Ordinal);
        Assert.All((string[])["Impar", "Primera", "Par"], t => Assert.Contains(t, tex, StringComparison.Ordinal));
        Assert.Contains("[LO]{Impar}", tex, StringComparison.Ordinal);
        Assert.Contains("[LE]{Par}", tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Latex_keeps_the_geometry_of_every_section() => Assert.Contains("\\newgeometry", Tex(Thesis()), StringComparison.Ordinal);

    [Fact]
    public void Latex_keeps_the_columns() => Assert.Contains("\\begin{multicols*}{2}", Tex(Thesis()), StringComparison.Ordinal);

    [Fact]
    public void Exported_thesis_compiles_with_the_numbers_of_Word() => AssertLikeWord(Compile(Thesis()));

    // ---- Etapa 5: LaTeX de entrada.

    [Fact]
    public void Handwritten_thesis_opens_with_its_sections()
    {
        var pages = PageLayout.Paginate(LatexFile.Load(Sample("tesis.tex")));
        Assert.Equal(["", "i", "1", "2", "3", "4", "5", "Página 6", "Página 7"], pages.Select(p => Text(p.Footer)));
        Assert.Equal(WordHeaders, pages.Select(p => Text(p.Header)));
    }

    [Fact]
    public void Exported_thesis_opens_with_the_pages_of_Word()
    {
        var pages = PageLayout.Paginate(Reopen(Thesis()));
        Assert.Equal(WordFooters, pages.Select(p => Text(p.Footer)));
        Assert.Equal(WordHeaders, pages.Select(p => Text(p.Header)));
        Assert.True(pages[6].Size.Width > pages[6].Size.Height);
    }

    [Fact]
    public void Exported_thesis_opens_with_its_sections()
    {
        var (word, latex) = (Thesis(), Reopen(Thesis()));
        static IEnumerable<(int, int, NumberFormat, int?, int?, SectionStart)> Sections(Document d) => d.SectionHeaders().Select(s => (d.PageOf(s.Section), Start: s.Section is { } at ? ((Paragraph)d.Blocks[at]).Section!.Start : d.LastSectionStart))
            .Select(s => ((int)s.Item1.Width.Points, (int)s.Item1.Height.Points, s.Item1.Numbering.Format, s.Item1.Numbering.Start, s.Item1.Columns?.Count, s.Start));
        Assert.Equal(Sections(word), Sections(latex));
        Assert.Equal(WordHeaders.Distinct(), PageLayout.Paginate(latex).Select(p => Text(p.Header)).Distinct());
    }

    private static Document Reopen(Document document)
    {
        var folder = Directory.CreateTempSubdirectory("texsync-pag").FullName;
        try
        {
            LatexFile.Save(document, Path.Combine(folder, "a.tex"), Painter);
            return LatexFile.Load(Path.Combine(folder, "a.tex"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Document Open(string tex) => LatexFile.Load(System.Text.Encoding.UTF8.GetBytes(tex), Path.GetDirectoryName(Sample("tesis.tex")));

    /// <summary>Páginas «encabezado|pie» de un <c>.tex</c> con el preámbulo y el cuerpo dados.</summary>
    private static string Pages(string options, string preamble, string body) =>
        string.Join(' ', PageLayout.Paginate(Open($"\\documentclass{options}\n{preamble}\n\\begin{{document}}\n{body}\n\\end{{document}}\n")).Select(p => Text(p.Header).Replace("\t", string.Empty) + "|" + Text(p.Footer).Trim('\t')));

    [Theory]
    [InlineData("{article}", "", "a\n\n\\newpage b", "|1 |2")]
    [InlineData("{article}", "\\pagestyle{empty}", "a\n\n\\newpage b", "| |")]
    [InlineData("{article}", "", "a\n\n\\clearpage\\pagenumbering{Roman}\\setcounter{page}{4} b\n\n\\newpage c", "|1 |IV |V")]
    [InlineData("{article}", "\\pagenumbering{roman}", "a\n\n\\clearpage\\pagenumbering{arabic} b", "|i |1")]
    [InlineData("{article}", "\\renewcommand{\\thepage}{- \\arabic{page} -}", "a", "|- 1 -")]
    [InlineData("{article}", "\\usepackage{fancyhdr}\\pagestyle{fancy}\\fancyhf{}\\fancyfoot[C]{\\roman{page} de \\pageref{LastPage}}", "a\n\n\\newpage b", "|i de 2 |ii de 2")]
    [InlineData("[twoside]{article}", "\\usepackage{fancyhdr}\\pagestyle{fancy}\\fancyhf{}\\fancyhead[LE,RO]{\\thepage}\\fancyhead[RE]{par}\\fancyhead[LO]{impar}", "a\n\n\\newpage b\n\n\\newpage c", "impar1| 2par| impar3|")]
    [InlineData("{article}", "\\usepackage{fancyhdr}\\pagestyle{fancy}\\fancyhf{}\\fancyhead[LE]{par}\\fancyhead[LO]{impar}", "a\n\n\\newpage b", "impar| impar|")]
    [InlineData("{article}", "\\usepackage{fancyhdr}\\pagestyle{fancy}\\fancyhf{}\\lhead{x}\\title{T}", "\\maketitle a\n\n\\newpage b", "|1 x|")]
    [InlineData("{article}", "\\title{T}", "\\maketitle\\thispagestyle{empty} a\n\n\\newpage b", "| |2")]
    [InlineData("{article}", "", "a\n\n\\newpage\\thispagestyle{empty} b\n\n\\newpage c", "|1 | |3")]
    [InlineData("{article}", "", "\\begin{titlepage}a\\end{titlepage} b\n\n\\newpage c", "| |1 |2")]
    [InlineData("{report}", "\\title{T}", "\\maketitle b", "| |1")]
    [InlineData("[oneside]{book}", "", "\\frontmatter a\n\n\\mainmatter b", "|i |1")]
    [InlineData("{article}", "\\usepackage{fancyhdr}\\fancypagestyle{x}{\\fancyhf{}\\fancyhead[C]{X}}", "a\n\n\\clearpage\\pagestyle{x} b\n\n\\clearpage\\pagestyle{plain} c", "|1 X| |3")]
    public void Page_orders_of_Latex_number_the_pages(string options, string preamble, string body, string expected) => Assert.Equal(expected, Pages(options, preamble, body));

    [Fact]
    public void Columns_and_geometry_of_Latex_make_sections()
    {
        var document = Open("\\documentclass{article}\n\\usepackage[a4paper,margin=2cm]{geometry}\n\\usepackage{multicol,lscape}\n\\setlength{\\columnsep}{20bp}\\setlength{\\columnseprule}{1pt}\n\\begin{document}\nuno\n\n\\begin{multicols}{3}\ndos\n\ntres\n\\end{multicols}\ncuatro\n\n\\begin{landscape}\ncinco\n\\end{landscape}\n\\newgeometry{left=3cm,right=1cm,top=2cm,bottom=2cm}\nseis\n\\end{document}\n");
        var sections = document.Blocks.OfType<Paragraph>().Select(p => p.Section).OfType<Section>().Select(s => (Page: s.Page!, Start: s.Start)).Append((Page: document.Page!, Start: document.LastSectionStart)).ToList();
        Assert.Equal([SectionStart.NextPage, SectionStart.Continuous, SectionStart.Continuous, SectionStart.NextPage, SectionStart.NextPage], sections.Select(s => s.Start));
        Assert.Equal(new TextColumns(3, Length.FromPoints(20), true), sections[1].Page.Columns);
        Assert.Null(sections[2].Page.Columns);
        Assert.Equal([false, false, false, true, false], sections.Select(s => s.Page.Width > s.Page.Height));
        Assert.Equal(3 * 72 / 2.54, sections[4].Page.Margins.Left.Points, 1);
        Assert.Equal(["uno", "dos", "tres", "cuatro", "cinco", "seis"], document.Blocks.OfType<Paragraph>().Select(p => string.Concat(p.Inlines.OfType<TextRun>().Select(r => r.Text))));
    }

    [Theory]
    [InlineData("\\linespread{1.5}", "a", 1.5)]
    [InlineData("\\renewcommand{\\baselinestretch}{1.3}", "a", 1.3)]
    [InlineData("\\usepackage[doublespacing]{setspace}", "a", 1.667)]
    [InlineData("\\usepackage{setspace}\\onehalfspacing", "a", 1.25)]
    [InlineData("\\usepackage{setspace}", "\\setstretch{1.4}a", 1.4)]
    [InlineData("\\usepackage{setspace}", "\\begin{spacing}{2}a\\end{spacing}", 2)]
    [InlineData("\\usepackage{setspace}\\doublespacing", "\\begin{singlespace}a\\end{singlespace}", 1)]
    public void Line_spacing_of_Latex_is_read(string preamble, string body, double expected)
    {
        var document = Open($"\\documentclass{{article}}\n{preamble}\n\\begin{{document}}\n{body}\n\\end{{document}}\n");
        // La línea de LaTeX a 10 puntos mide 12; la de Latin Modern en Word, 14,2.
        Assert.Equal(12 / (10 * Fonts.LineHeight("LM Roman 10")) * expected, document.Styles.Resolve((Paragraph)document.Blocks[0]).LineSpacing, 2);
    }

    [Fact]
    public void Editing_the_text_of_a_tex_keeps_its_sections()
    {
        var document = LatexFile.Load(Sample("tesis.tex"));
        var before = Tex(document);
        Assert.Equal(File.ReadAllText(Sample("tesis.tex")), before);
        var at = document.Blocks.ToList().FindIndex(b => b is Paragraph { Section: not null } p && p.Inlines.OfType<TextRun>().Any(r => r.Text.StartsWith("El esquema", StringComparison.Ordinal)));
        var edited = (Paragraph)document.Blocks[at];
        document = document with { Blocks = document.Blocks.SetItem(at, edited with { Inlines = [((TextRun)edited.Inlines[0]) with { Text = "El dibujo resume el recorrido del documento." }] }) };
        Assert.Equal(before.Replace("El esquema resume", "El dibujo resume", StringComparison.Ordinal), Tex(document));
    }

    [Fact]
    public void Changing_a_section_of_a_tex_rewrites_the_sections()
    {
        var document = LatexFile.Load(Sample("tesis.tex"));
        document = document.SetPageNumbering(document.SectionHeaders().ElementAt(1).Section, new PageNumbering(NumberFormat.UpperLetter, 3));
        var tex = Tex(document);
        Assert.Contains("\\pagestyle{indice}", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("\\end{multicols}\n", tex.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        string[] footers = ["", "C", "1", "2", "3", "4", "5", "Página 6", "Página 7"];
        Assert.Equal(footers, PageLayout.Paginate(Open(tex)).Select(p => Text(p.Footer)));
        Assert.Equal(WordHeaders, PageLayout.Paginate(Open(tex)).Select(p => Text(p.Header)));
        var again = Open(tex);
        Assert.Equal(tex, Tex(again));
        Assert.Equal(1, Tex(again.SetPageNumbering(again.SectionHeaders().ElementAt(1).Section, new PageNumbering(NumberFormat.LowerRoman, 1))).Split("% TeXSync: encabezado y pie").Length - 1);
    }

    [Fact]
    public void A_new_section_break_in_a_tex_compiles()
    {
        var document = Open("\\documentclass{article}\n\\begin{document}\nuno\n\n\\begin{itemize}\n\\item dos\n\\item tres\n\\end{itemize}\n\ncuatro\n\\end{document}\n");
        document = document.InsertSectionBreak(new TextPosition(BlockPath.Top(1), 3), SectionStart.NextPage).Document.SetPageNumbering(null, new PageNumbering(NumberFormat.UpperRoman, 7));
        Assert.Equal(["1", "VII"], Compile(document).Select(p => string.Concat(p.Text.Where(char.IsAsciiLetterUpper)) is { Length: > 0 } roman ? roman : p.Text.Trim()[^1..]));
    }

    // ---- Etapa 6: espaciado y fuentes.

    [Fact]
    public void Latex_keeps_the_line_spacing() => Assert.Matches(@"\\(setstretch|linespread|begin\{spacing\})", Tex(Thesis()));

    [Fact]
    public void Latex_keeps_the_font() => Assert.Contains("{Times New Roman}", Tex(Thesis()), StringComparison.Ordinal);

    // Medido en Word: entre dos párrafos queda el mayor de sus espacios; al principio de una página solo cuenta en el
    // primer párrafo del documento o de una sección.
    [Theory]
    [InlineData(false, 20)]
    [InlineData(true, 26)]
    public void The_space_between_paragraphs_is_the_larger_of_both(bool adds, double expected)
    {
        var styles = StyleSheet.Empty with { AddsParagraphSpacing = adds };
        Paragraph P(string text, double before, double after) => new(null, [new TextRun(text)]) { Format = new ParagraphFormat(SpaceBefore: before, SpaceAfter: after, LineSpacing: 1) };
        var page = PageLayout.Paginate(new Document([P("a", 30, 6), P("b", 20, 0), P("c", 0, 0)]) { Page = PageSetup.Default, Styles = styles })[0];
        var tops = page.Items.OfType<TextPrimitive>().Select(t => t.Bounds.Top * 0.75).ToList();
        Assert.Equal(expected, tops[1] - tops[0] - (tops[2] - tops[1]), 1);
        Assert.Equal(PageSetup.Default.Margins.Top.Points + 30, tops[0], 0.3);
    }

    [Fact]
    public void A_new_page_drops_the_space_before_unless_it_opens_a_section()
    {
        Paragraph P(string text) => new(null, [new TextRun(text)]) { Format = new ParagraphFormat(SpaceBefore: 50, SpaceAfter: 0) };
        var pages = PageLayout.Paginate(new Document([P("a\f"), P("b") with { Section = new Section(PageSetup.Default, HeaderSet.Empty, SectionStart.NextPage) }, P("c")]) { Page = PageSetup.Default });
        double Top(int page) => pages[page].Items.OfType<TextPrimitive>().First().Bounds.Top * 0.75 - PageSetup.Default.Margins.Top.Points;
        Assert.Equal([50, 0, 50], new[] { Top(0), Top(1), Top(2) }.Select(t => Math.Round(t)));
    }

    [Fact]
    public void Spacing_and_fonts_come_back_from_Latex()
    {
        var word = Thesis();
        var latex = Reopen(word);
        ParagraphStyle Style(Document document, string start) => document.Styles.Resolve(document.Blocks.OfType<Paragraph>().First(p => p.StyleId?.StartsWith("TOC", StringComparison.OrdinalIgnoreCase) != true && p.Field is null && p.PlainText.StartsWith(start, StringComparison.Ordinal)));
        foreach (var start in (string[])["Universidad", "Capítulo 1", "Apartado 1.1", "La numeración"])
        {
            var (before, after) = (Style(word, start), Style(latex, start));
            Assert.Equal("Times New Roman", after.FontFamily);
            Assert.Equal(before.LineSpacing, after.LineSpacing, 2);
            Assert.Equal((before.Alignment, before.Bold, before.Color ?? "000000"), (after.Alignment, after.Bold, after.Color ?? "000000"));
        }

        Assert.Equal(16, Style(latex, "Capítulo 1").FontSize);
        Assert.Equal(120, Style(latex, "Universidad").SpaceBefore, 0);
    }

    [Fact]
    public void Fonts_without_the_original_use_one_with_the_same_widths()
    {
        Assert.Equal(["Calibri", "Carlito"], Fonts.WithSubstitutes("Calibri"));
        Assert.Contains("Liberation Serif", Fonts.WithSubstitutes("Times New Roman"));
        Assert.Equal(["Rara"], Fonts.WithSubstitutes("Rara"));
        Assert.Contains("\\IfFontExistsTF{Liberation Serif}{\\setmainfont{Liberation Serif}}", Tex(Thesis()), StringComparison.Ordinal);
    }

    [Fact]
    public void Changing_the_spacing_of_a_tex_writes_it()
    {
        const string source = "\\documentclass{article}\n\\begin{document}\nUno.\n\nDos.\n\nTres.\n\\end{document}\n";
        var document = Open(source);
        var paragraph = (Paragraph)document.Blocks[1];
        var changed = document.ReplaceBlock(1, paragraph with { Format = paragraph.Format with { LineSpacing = 2, SpaceBefore = 18 } });
        var tex = Tex(changed);
        Assert.Contains("\\vspace{18pt}\n{\\setstretch{2.362} Dos.\\par}", tex, StringComparison.Ordinal);
        Assert.Contains("\\usepackage{setspace}", tex, StringComparison.Ordinal);
        var again = (Paragraph)Open(tex).Blocks[1];
        Assert.Equal(2, again.Format.LineSpacing!.Value, 2);
        Assert.Equal(18, again.Format.SpaceBefore!.Value, 0);
    }

    [Fact]
    public void Blank_pages_stay_in_Latex()
    {
        Paragraph P(string text) => new(null, [new TextRun(text)]);
        var document = DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [P("a"), P("\f"), P("\f"), new Paragraph(null, [])] };
        Assert.Equal(3, PageLayout.Paginate(document).Length);
        Assert.Equal(3, Compile(document).Count);
        Assert.Equal(3, PageLayout.Paginate(Reopen(document)).Length);
    }

    // ---- Etapa 7: objetos.

    [Fact]
    public void Latex_puts_the_picture_behind_the_text()
    {
        var export = LatexFile.Export(Thesis());
        Assert.DoesNotContain(export.Warnings, w => w.Contains("imagen suelta", StringComparison.Ordinal));
        Assert.Contains("overlay", export.Tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Latex_draws_the_arrow_of_the_group() => Assert.Matches(@"\\draw\[[^\]]*->", Tex(Thesis()));

    [Fact]
    public void Latex_shows_the_charts()
    {
        var shape = new Shape(Length.FromInches(4), Length.FromInches(2), []) { Chart = Chart.Sample(ChartKind.Column) };
        var export = LatexFile.Export(DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [new Paragraph(null, [new PreservedInline("gráfico", "") { Shape = shape }])] }, painter: Painter);
        Assert.Contains("\\includegraphics", export.Tex, StringComparison.Ordinal);
        Assert.Single(export.Figures);
    }

    [Fact]
    public void Pictures_over_the_page_come_back_from_Latex()
    {
        var (word, latex) = (Thesis(), Reopen(Thesis()));
        static IEnumerable<Image> Loose(IEnumerable<Block> blocks) => blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>().Where(i => i.Floating?.Wrap is TextWrap.BehindText or TextWrap.InFrontOfText);
        var (before, after) = (Loose(word.Blocks).ToList(), Loose(latex.Blocks).ToList());
        Assert.NotEmpty(before);
        Assert.Equal(before.Select(i => i.Floating!.Wrap), after.Select(i => i.Floating!.Wrap));
        Assert.Equal(before.Select(i => Math.Round(i.Width.Points)), after.Select(i => Math.Round(i.Width.Points)));
    }

    [Fact]
    public void Repeated_header_rows_go_to_Latex_and_back()
    {
        static TableRow Row(string text, bool head = false) => new([new TableCell([new Paragraph(null, [new TextRun(text)])])]) { RepeatHeader = head };
        var table = new Table(null, [Length.FromPoints(200)], default, [Row("Título", head: true), .. Enumerable.Range(1, 80).Select(i => Row("fila " + i))]);
        var document = DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [table, new Paragraph(null, [])] };
        Assert.Contains("\\endhead", Tex(document), StringComparison.Ordinal);
        var pages = Compile(document);
        Assert.True(pages.Count > 1);
        Assert.All(pages, p => Assert.Contains("Título", p.Text, StringComparison.Ordinal));

        var latex = Reopen(document);
        var again = latex.Blocks.OfType<Table>().Single();
        Assert.Equal([true, false], again.Rows.Take(2).Select(r => r.RepeatHeader));
        var index = latex.Blocks.IndexOf(again);
        var without = latex.ReplaceBlock(index, again with { Rows = [.. again.Rows.Select(r => r with { RepeatHeader = false })] });
        Assert.DoesNotContain("\\endhead", Tex(without), StringComparison.Ordinal);
    }

    [Fact]
    public void Shapes_of_every_kind_compile()
    {
        Shape Of(ShapeGeometry geometry, int i) => new(Length.FromPoints(60), Length.FromPoints(40), i % 3 == 0 ? [new Paragraph(null, [new TextRun("a & b")])] : [])
        {
            Geometry = geometry, Fill = "DDEEFF", Line = "FF0000", Rotation = i % 2 * 30, X = Length.FromPoints(i % 6 * 70), Y = Length.FromPoints(i / 6 * 60),
            FlipHorizontal = i % 4 == 0, TailArrow = true, Gradient = i % 5 == 0 ? new ShapeGradient([new GradientStop(0, "FFFFFF"), new GradientStop(1, "0000FF")], 45) : null,
        };
        var group = new Shape(Length.FromPoints(420), Length.FromPoints(400), []) { Children = [.. Enum.GetValues<ShapeGeometry>().Select(Of)] };
        var floating = new FloatingPlacement(AnchorFrame.Column, Length.FromPoints(40), PositionAlignment.None, AnchorFrame.Paragraph, Length.FromPoints(10), PositionAlignment.None, TextWrap.InFrontOfText);
        Paragraph P(Shape shape) => new(null, [new TextRun("texto "), new PreservedInline("forma", string.Empty) { Shape = shape }]);
        var pages = Compile(DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [P(group), P(Of(ShapeGeometry.Rectangle, 0) with { Floating = floating })] });
        Assert.Contains("a & b", string.Concat(pages.Select(p => p.Text)), StringComparison.Ordinal);
    }

    /// <summary>Compila con LuaLaTeX en una carpeta temporal; se salta la prueba si no está instalado.</summary>
    internal static List<(double Width, double Height, string Text)> Compile(Document document)
    {
        var folder = Directory.CreateTempSubdirectory("texsync-pag").FullName;
        try
        {
            LatexFile.Save(document, Path.Combine(folder, "a.tex"), Painter);
            for (var pass = 0; pass < 3; pass++)
            {
                Process process;
                try
                {
                    process = Process.Start(new ProcessStartInfo("lualatex", ["-interaction=nonstopmode", "-halt-on-error", "a.tex"]) { WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false })!;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    Assert.Skip("LuaLaTeX no está instalado.");
                    throw;
                }

                using (process)
                {
                    var output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    Assert.True(process.ExitCode == 0, output);
                }
            }

            return PdfText.Pages(File.ReadAllBytes(Path.Combine(folder, "a.pdf")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void AssertLikeWord(List<(double Width, double Height, string Text)> pages)
    {
        static string Squeeze(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        Assert.Equal(WordFooters.Length, pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            Assert.EndsWith(Squeeze(WordFooters[i]), Squeeze(pages[i].Text), StringComparison.Ordinal);
            Assert.Contains(Squeeze(WordHeaders[i]), Squeeze(pages[i].Text), StringComparison.Ordinal);
            Assert.Equal(i == 6, pages[i].Width > pages[i].Height);
        }
    }
}
