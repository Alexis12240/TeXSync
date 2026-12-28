using System.Collections.Immutable;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Pdf;
using TeXSync.Model;
using TeXSync.Pdfium;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Que un PDF abierto se vea como el original: su letra, sus renglones y la altura de cada cosa (ADR-0034).</summary>
public sealed class PdfLookTests
{
    private const string Filler = "Los experimentos extraordinariamente cortos demuestran que la caracterización termodinámica del propulsor depende de la temperatura ambiente y de la configuración geométrica de la tobera durante todo el funcionamiento. ";

    public PdfLookTests() => Headless.Start();

    private static async Task<byte[]> Export(Document document)
    {
        using var output = new MemoryStream();
        await PdfExport.WriteAsync(document, output, "Prueba");
        return output.ToArray();
    }

    /// <summary>Un documento como los de LaTeX: con su letra, justificado y con las palabras partidas.</summary>
    private static Document TeX(params Block[] blocks)
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-ES");
        var normal = document.Styles.DefaultParagraph with { FontFamily = "LM Roman 10", FontSize = 10.91, Alignment = ParagraphAlignment.Justify, LineSpacing = 0.876, SpaceAfter = 4, KernFrom = 1 };
        return document with { Blocks = [.. blocks], Hyphenation = Hyphenation.Off with { Automatic = true }, Styles = document.Styles with { DefaultParagraph = normal, Paragraphs = document.Styles.Paragraphs.SetItem("Normal", normal) } };
    }

    private static Paragraph Text(string text, ParagraphFormat? format = null) => new(null, [new TextRun(text)]) { Format = format ?? ParagraphFormat.None };

    /// <summary>Los renglones de un PDF: su texto, dónde empiezan y a qué altura.</summary>
    private static List<(string Text, double Left, double Baseline, int Page)> Lines(byte[] pdf)
    {
        using var file = PdfFile.Open(pdf, out _)!;
        var lines = new List<(string, double, double, int)>();
        for (var i = 1; i <= file.PageCount; i++)
        {
            using var page = file.Page(i)!;
            lines.AddRange(page.Glyphs().GroupBy(g => Math.Round(g.Baseline)).OrderBy(g => g.Key).Select(g => (string.Concat(g.OrderBy(l => l.Left).Select(l => l.Text)).Replace(" ", string.Empty, StringComparison.Ordinal), g.Min(l => l.Left), g.First().Baseline, i)));
        }

        return lines;
    }

    private static void AssertSame(byte[] original, byte[] result, double tolerance)
    {
        var (before, after) = (Lines(original), Lines(result));
        Assert.Equal(before.Select(l => (l.Text, l.Page)), after.Select(l => (l.Text, l.Page)));
        Assert.All(before.Zip(after), p => Assert.True(Math.Abs(p.First.Left - p.Second.Left) < tolerance && Math.Abs(p.First.Baseline - p.Second.Baseline) < tolerance, $"{p.First} → {p.Second}"));
    }

    [Fact]
    public async Task A_TeX_document_keeps_its_font_its_lines_and_its_place()
    {
        var original = await Export(TeX(Text(Filler + Filler), Text(Filler, ParagraphFormat.None with { SpaceBefore = 17 }), Text(Filler + Filler + Filler)));
        var read = PdfImport.Load(original);

        Assert.Equal("LM Roman 10", read.Styles.DefaultParagraph.FontFamily);
        Assert.Equal(10.91, read.Styles.DefaultParagraph.FontSize, 0.02);
        Assert.Equal((Filler + Filler).Trim(), read.Blocks[0].PlainText);
        Assert.Contains(((Paragraph)read.Blocks[0]).Breaks!.Ends, e => e.IsDivided);
        AssertSame(original, await Export(read), 0.6);
    }

    /// <summary>Word dibuja la fórmula sobre el párrafo siguiente si el espacio que la separa del anterior es suyo.</summary>
    [Fact]
    public async Task The_space_above_a_formula_belongs_to_the_paragraph_before_it()
    {
        var formula = new Paragraph(null, [new Equation(@"E=\frac{m}{n}", Display: true)]) { Alignment = ParagraphAlignment.Center, Format = ParagraphFormat.None with { SpaceBefore = 20 } };
        var original = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => Export(TeX(Text(Filler + Filler), formula, Text(Filler + Filler)))); // Las fórmulas se dibujan en el hilo de interfaz.
        var read = PdfImport.Load(original);

        var at = read.Blocks.IndexOf(read.Blocks.First(b => b is Paragraph { Inlines: [Equation] }));
        Assert.Null(((Paragraph)read.Blocks[at]).Format.SpaceBefore);
        Assert.True(((Paragraph)read.Blocks[at - 1]).Format.SpaceAfter > 10);

        // Word no deja aire alrededor: el alto se le da con un mínimo, que aquí no la agranda.
        Assert.InRange(((Paragraph)read.Blocks[at]).Format.MinimumLineHeight ?? 0, 20, 45);
    }

    [Fact]
    public async Task The_lines_survive_saving_as_Word()
    {
        var original = await Export(TeX(Text(Filler + Filler), Text(Filler)));
        using var file = new MemoryStream();
        DocxFile.Save(PdfImport.Load(original), file);
        file.Position = 0;
        var word = DocxFile.Load(file);

        Assert.Equal(Lines(original).Select(l => l.Text), Lines(await Export(word)).Select(l => l.Text));

        // Y se vuelven a guardar con lo que se cambie después.
        var changed = word with { Blocks = [Text("Nuevo."), .. word.Blocks] };
        using var again = new MemoryStream();
        DocxFile.Save(changed, again);
        again.Position = 0;
        Assert.Equal(((Paragraph)word.Blocks[0]).Breaks!.Ends.AsEnumerable(), ((Paragraph)DocxFile.Load(again).Blocks[1]).Breaks!.Ends);
    }

    /// <summary>Word no usa una letra incrustada con trazos de PostScript, como la de los archivos de Latin Modern.</summary>
    [Fact]
    public void The_LaTeX_font_goes_inside_the_Word_file()
    {
        using var file = new MemoryStream();
        DocxFile.Save(Pictures.WithPixels(TeX(Text("Texto normal.")) with { Source = null }), file);
        using var zip = new System.IO.Compression.ZipArchive(file);
        using var table = new StreamReader(zip.GetEntry("word/fontTable.xml")!.Open());
        var xml = table.ReadToEnd();

        Assert.Contains("w:name=\"LM Roman 10\"><w:altName w:val=\"Cambria\"/>", xml, StringComparison.Ordinal);
        var key = Convert.FromHexString(System.Text.RegularExpressions.Regex.Match(xml, "w:fontKey=\"{([^}]+)}").Groups[1].Value.Replace("-", string.Empty, StringComparison.Ordinal));
        using var font = new MemoryStream();
        using (var hidden = zip.Entries.Single(e => e.FullName.EndsWith(".odttf", StringComparison.Ordinal)).Open())
        {
            hidden.CopyTo(font);
        }

        Assert.Equal([0, 1, 0, 0], font.ToArray().Take(4).Select((b, i) => (byte)(b ^ key[15 - i]))); // La marca de una letra TrueType.
    }

    /// <summary>Un rótulo que se repite donde las demás páginas tienen su texto es texto, no un encabezado que lo bajaría en todas.</summary>
    [Fact]
    public async Task A_title_repeated_among_the_text_is_not_a_header()
    {
        Paragraph Page(string text) => Text(text, ParagraphFormat.None with { PageBreakBefore = true });
        var read = PdfImport.Load(await Export(TeX([Text(Filler), .. Enumerable.Range(1, 8).SelectMany(i => new[] { Page(i % 3 == 0 ? "Anexo del contrato" : $"Parte {(char)('a' + i)} del texto, que es distinta"), Text(Filler) })])));

        Assert.Null(read.Headers[HeaderSlot.Header]);
        Assert.Equal(2, read.Blocks.Count(b => b.PlainText == "Anexo del contrato"));
    }

    [Fact]
    public async Task The_second_line_of_a_numbered_title_goes_under_its_text()
    {
        var title = new Paragraph("Heading2", [new TextRun("II.1.\tConfiguración documentada que sustituye los supuestos anteriores del reactor y de la fuente")])
        {
            Format = ParagraphFormat.None with { LeftIndent = 50, FirstLineIndent = -50, Tabs = [new TabStop(50)] },
        };
        var document = TeX(Text(Filler), title, Text(Filler + Filler), title, Text(Filler));
        var heading = document.Styles.Paragraphs["Heading2"] with { FontFamily = "LM Roman 12", FontSize = 14.35, Bold = true };
        var read = PdfImport.Load(await Export(document with { Styles = document.Styles with { Paragraphs = document.Styles.Paragraphs.SetItem("Heading2", heading) } }));

        Assert.Equal(5, read.Blocks.Length);
        var own = Assert.IsType<Paragraph>(read.Blocks[1]);
        Assert.Equal(title.PlainText, own.PlainText);
        Assert.Equal(50, own.Format.LeftIndent!.Value, 1.0);
        Assert.Equal(-50, own.Format.FirstLineIndent!.Value, 1.0);
    }

    /// <summary>Un renglón que se sale del margen, como una dirección larga, no ensancha los demás párrafos de su página.</summary>
    [Fact]
    public async Task One_overlong_line_does_not_move_the_margin()
    {
        // El margen lo dicen las demás páginas.
        Paragraph Page() => Text(string.Concat(Enumerable.Repeat(Filler, 8)), ParagraphFormat.None with { PageBreakBefore = true });
        var read = PdfImport.Load(await Export(TeX(
            Text(Filler + Filler), Text("Registrar " + new string('m', 48) + ".", ParagraphFormat.None with { RightIndent = -60 }), Text(Filler + Filler + Filler), Page(), Page())));

        Assert.All(read.Blocks.Cast<Paragraph>(), p => Assert.True(p.Format.RightIndent is null && p.Breaks is not null, $"{p.Format.RightIndent} {p.PlainText}"));
    }

    /// <summary>Word solo admite medios puntos: a 11, un renglón lleno de letras de 10,91 no cabría.</summary>
    [Fact]
    public async Task Saving_in_Word_and_opening_again_keeps_a_full_line()
    {
        var full = Text(new string('m', 25) + " " + new string('m', 24) + "nnii");
        var document = TeX(full, new Paragraph(null, [new TextRun("Letra menor.") { Format = new RunFormat { Size = 9.96 } }]));
        using var file = new MemoryStream();
        DocxFile.Save(document with { Source = null }, file);
        file.Position = 0;
        var word = DocxFile.Load(file);

        Assert.Equal(2, Lines(await Export(document)).Count);
        AssertSame(await Export(document), await Export(word), 0.5);
        Assert.Equal(1, ((TextRun)((Paragraph)word.Blocks[1]).Inlines[0]).Format.LetterScale); // No hereda el ancho del texto normal.
    }

    /// <summary>
    /// Word recoloca una tabla a su gusto si no lleva columnas fijas, y parte con guion las palabras de sus celdas; y un renglón que
    /// llena el ancho salta al siguiente en cuanto mide una letra una pizca más ancha.
    /// </summary>
    [Fact]
    public async Task A_PDF_saved_in_Word_leaves_no_room_for_other_columns_or_lines()
    {
        var line = new Border(BorderStyle.Solid, 0.5);
        TableRow Row(string a, string b) => new([new TableCell([Text(a)]), new TableCell([Text(b)])]);
        var table = new Table(null, [Length.FromPoints(120), Length.FromPoints(200)], new BorderSet(line, line, line, line, line, line), [Row("Dato", "Valor"), Row("Volumen", "Agua"), Row("Fuente", "Red")]);
        var full = Text(new string('m', 25) + " " + new string('m', 24) + "nnii");
        var read = PdfImport.Load(await Export(TeX(Text(Filler), table, full, table, Text("Corto."))));
        using var file = new MemoryStream();
        DocxFile.Save(read, file);

        Assert.All(read.Blocks.OfType<Table>().SelectMany(t => t.Rows).SelectMany(r => r.Cells).SelectMany(c => c.Blocks).Cast<Paragraph>(), p => Assert.True(p.Format.SuppressHyphenation));
        using var zip = new System.IO.Compression.ZipArchive(file);
        using var xml = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
        Assert.Matches("<w:tblLayout w:type=\"fixed\" ?/>", await xml.ReadToEndAsync(TestContext.Current.CancellationToken));
        Paragraph Of(string start) => read.Blocks.OfType<Paragraph>().Single(p => p.PlainText.StartsWith(start, StringComparison.Ordinal));
        Assert.Equal(-9.4, Of("mmm").Format.RightIndent!.Value, 1d); // El 2 % del ancho.
        Assert.Null(Of("Corto").Format.RightIndent);
    }

    /// <summary>Un título que en el PDF es lo último de su página se queda en ella, aunque los demás vayan con lo que sigue.</summary>
    [Fact]
    public async Task A_title_that_closes_its_page_stays_there()
    {
        var read = PdfImport.Load(await Export(TeX(
            new Paragraph("Heading1", [new TextRun("Primero")]), Text(Filler), new Paragraph("Heading1", [new TextRun("Segundo")]),
            Text(Filler, ParagraphFormat.None with { PageBreakBefore = true }))));
        bool? Keeps(string title) => read.Blocks.OfType<Paragraph>().Single(p => p.PlainText == title).Format.KeepWithNext;

        Assert.Null(Keeps("Primero"));
        Assert.False(Keeps("Segundo"));
    }

    /// <summary>En un PDF que no parte palabras, el guion con el que acaba un renglón es de la palabra.</summary>
    [Fact]
    public async Task A_hyphen_of_the_word_stays_at_the_end_of_a_line()
    {
        var text = new string('m', 25) + " " + new string('m', 21) + " high-quality steel has a quality that others do not.";
        var original = await Export(TeX(Text(text)));

        Assert.EndsWith("high-", Lines(original)[0].Text, StringComparison.Ordinal);
        Assert.Equal(text, PdfImport.Load(original).Blocks[0].PlainText);
    }

    /// <summary>Los estilos que Word no trae se guardan en él: el título de una diapositiva la empieza en su página.</summary>
    [Fact]
    public void Slides_saved_in_Word_keep_their_pages()
    {
        var normal = TeX().Styles.DefaultParagraph;
        var slides = new Document([new Paragraph(Slides.TitleStyle, [new TextRun("Uno")]), Text("a"), new Paragraph(Slides.TitleStyle, [new TextRun("Dos")]), Text("b")])
        {
            Kind = DocumentKind.Presentation,
            Styles = new StyleSheet(Slides.FlowStyles(normal), System.Collections.Immutable.ImmutableDictionary<string, BorderSet>.Empty, normal),
        };
        using var file = new MemoryStream();
        DocxFile.Save(slides, file);
        file.Position = 0;
        var word = DocxFile.Load(file);

        Assert.Equal([true, false, true, false], word.Blocks.Cast<Paragraph>().Take(4).Select(p => word.Styles.Resolve(p).PageBreakBefore));
    }

    /// <summary>
    /// Las rayas de dentro de una fila combinada no son otra tabla, ni el hueco entre dos renglones de una celda es su interlineado, ni
    /// dos tablas seguidas son una: con cualquiera de las tres cosas el texto saldría repetido o en más páginas.
    /// </summary>
    [Fact]
    public async Task Merged_cells_do_not_add_text_or_pages()
    {
        TableCell Cell(string text, VerticalMerge merge = VerticalMerge.None) => new([.. text.Split('|').Select(t => Text(t, ParagraphFormat.None with { SpaceBefore = 0, SpaceAfter = t.Length == 0 ? 22 : 0 }))]) { Merge = merge };
        IEnumerable<TableRow> Pair(int i) =>
        [
            new([Cell($"Obra{i}", VerticalMerge.Restart), Cell($"Partida{i}||Unidad{i}", VerticalMerge.Restart), Cell($"Total{i}"), Cell($"Mano{i}"), Cell($"Resto{i}")]),
            new([Cell(string.Empty, VerticalMerge.Continue), Cell(string.Empty, VerticalMerge.Continue), Cell($"Suma{i}"), Cell($"Pago{i}"), Cell($"Saldo{i}")]),
        ];
        var line = new Border(BorderStyle.Solid, 0.5);
        Table Costs(int from) => new(null, [.. Enumerable.Repeat(Length.FromPoints(85), 5)], new BorderSet(line, line, line, line, line, line), [.. Enumerable.Range(from, 14).SelectMany(Pair)]);
        var original = await Export(TeX(Text(Filler), Costs(100), Text(string.Empty), Costs(200), Text(Filler)));
        var read = PdfImport.Load(original);

        Assert.DoesNotContain(read.Blocks.Zip(read.Blocks.Skip(1)), p => p is { First: Table, Second: Table });
        var result = await Export(read);
        static IEnumerable<string> Words(byte[] pdf) => System.Text.RegularExpressions.Regex.Matches(string.Concat(Lines(pdf).Select(l => l.Text)), "[A-Z][a-z]+[0-9]{3}").Select(m => m.Value).Order();
        Assert.Equal(Words(original), Words(result));
        Assert.Equal(Lines(original)[^1].Page, Lines(result)[^1].Page);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.5)] // PDFium da para esta raya una caja de 3 pt.
    public async Task Merged_cells_come_back_merged(double thickness)
    {
        TableCell Cell(string text, int span = 1, VerticalMerge merge = VerticalMerge.None) => new([Text(text)], span, merge);
        var line = new Border(BorderStyle.Solid, thickness);
        var table = new Table(null, [.. Enumerable.Repeat(Length.FromPoints(90), 4)], new BorderSet(line, line, line, line, line, line),
        [
            new([Cell("Obra", merge: VerticalMerge.Restart), Cell("Importe de la obra", 2), Cell("Nota", merge: VerticalMerge.Restart)]),
            new([Cell(string.Empty, merge: VerticalMerge.Continue), Cell("Mano"), Cell("Total"), Cell(string.Empty, merge: VerticalMerge.Continue)]),
            new([Cell("Muro"), Cell("12"), Cell("34"), Cell("Hecho")]),
            new([Cell("Suma de todas las obras", 3), Cell("46")]),
        ]);
        var read = Assert.Single(PdfImport.Load(await Export(TeX(Text(Filler), table, Text(Filler)))).Blocks.OfType<Table>());

        static IEnumerable<(string, int, VerticalMerge)> Shape(Table table) => table.Rows.SelectMany(r => r.Cells).Select(c => (c.PlainText, c.GridSpan, c.Merge));
        Assert.Equal(Shape(table), Shape(read));
    }

    [Fact]
    public async Task A_table_that_goes_on_in_the_next_page_does_not_repeat_its_rows()
    {
        var line = new Border(BorderStyle.Solid, 0.5);
        var table = new Table(null, [Length.FromPoints(200), Length.FromPoints(200)], new BorderSet(line, line, line, line, line, line),
            [.. Enumerable.Range(100, 90).Select(i => new TableRow([new([Text($"Partida {i}")]), new([Text($"Importe {i}")])]))]);
        var original = await Export(TeX(table));
        var read = PdfImport.Load(original);

        Assert.Equal(table.Rows.Select(r => r.PlainText), Assert.Single(read.Blocks.OfType<Table>()).Rows.Select(r => r.PlainText));
        Assert.Equal(Lines(original).Select(l => l.Text), Lines(await Export(read)).Select(l => l.Text));
    }

    [Fact]
    public async Task Two_columns_of_text_are_still_two()
    {
        var document = TeX([Text(Filler), .. Enumerable.Range(0, 14).Select(_ => Text(Filler + Filler))]);
        var page = document.Page!;
        var ends = (Paragraph)document.Blocks[0] with { Section = new Section(page, HeaderSet.Empty) };
        var original = await Export(document with { Blocks = document.Blocks.SetItem(0, ends), Page = page with { Columns = new TextColumns(2, Length.FromPoints(20)) }, LastSectionStart = SectionStart.Continuous });
        var read = PdfImport.Load(original);

        Assert.Null(read.Blocks.OfType<Paragraph>().First(p => p.Section is not null).Section!.Page!.Columns);
        Assert.Equal((2, SectionStart.Continuous), (read.Page!.Columns?.Count, read.LastSectionStart));
        Assert.Equal(Lines(original)[^1].Page, Lines(await Export(read))[^1].Page);
    }

    /// <summary>
    /// Las dos columnas empiezan a la misma altura, separadas del título lo que en el PDF, y lo que abría la segunda la sigue abriendo
    /// aunque quepa al final de la primera.
    /// </summary>
    [Fact]
    public async Task Each_column_starts_where_it_did()
    {
        var gap = ParagraphFormat.None with { SpaceAfter = 30 };
        var last = Text(Filler.Trim() + '\v', ParagraphFormat.None with { SpaceBefore = 15 });
        var document = TeX([Text(Filler, gap), .. Enumerable.Range(0, 2).Select(_ => Text(Filler + Filler)), last, .. Enumerable.Range(0, 3).Select(_ => Text(Filler, gap))]);
        var page = document.Page!;
        var title = (Paragraph)document.Blocks[0] with { Section = new Section(page, HeaderSet.Empty) };
        var original = await Export(document with { Blocks = document.Blocks.SetItem(0, title), Page = page with { Columns = new TextColumns(2, Length.FromPoints(20)) }, LastSectionStart = SectionStart.Continuous });

        AssertSame(original, await Export(PdfImport.Load(original)), 1.5);
    }

    /// <summary>
    /// Word parte palabras siempre que puede: un párrafo que en el PDF no parte ninguna lo dice. Y el número de un apartado se separa
    /// de su texto con una tabulación.
    /// </summary>
    [Fact]
    public async Task A_paragraph_keeps_its_words_whole_and_its_number_apart()
    {
        var whole = ParagraphFormat.None with { SuppressHyphenation = true };
        var numbered = whole with { Tabs = [new TabStop(40)] };
        var read = PdfImport.Load(await Export(TeX(Text(Filler + Filler), Text(Filler + Filler, whole), Text("7.4.\t" + Filler + Filler, numbered))));
        var texts = read.Blocks.Cast<Paragraph>().ToList();

        Assert.Equal([null, true, true], texts.Select(p => p.Format.SuppressHyphenation));
        Assert.StartsWith("7.4.\tLos", texts[2].PlainText, StringComparison.Ordinal);
        Assert.Equal(40, Assert.Single(texts[2].Format.Tabs).Position, 0.5);
    }

    private static readonly Border Rule = new(BorderStyle.Solid, 0.5);

    private static Table Ruled(double[] widths, params TableRow[] rows) => new(null, [.. widths.Select(Length.FromPoints)], new BorderSet(Rule, Rule, Rule, Rule, Rule, Rule), [.. rows]);

    private static TableCell Cell(params string[] texts) => new([.. texts.Select(t => Text(t, ParagraphFormat.None with { SpaceAfter = 0 }))]);

    [Fact]
    public async Task An_empty_cell_is_as_tall_as_the_letters_of_its_row()
    {
        static TableCell Small(string text) => new([new Paragraph(null, [new TextRun(text) { Format = new RunFormat(Size: 7) }]) { Mark = new RunFormat(Size: 7) }]);
        var table = Ruled([90, 90, 90], [.. Enumerable.Range(1, 5).Select(i => new TableRow([Small($"Dato {i}"), Small(string.Empty), Small("12")]))]);
        var read = PdfImport.Load(await Export(TeX(Text(Filler), table, Text(Filler))));
        using var file = new MemoryStream();
        DocxFile.Save(read, file);
        file.Position = 0;

        var empty = DocxFile.Load(file).Blocks.OfType<Table>().Single().Rows.Select(r => Assert.IsType<Paragraph>(r.Cells[1].Blocks[0])).ToList();
        Assert.All(empty, p => Assert.Equal(7, p.Mark.Size!.Value, 0.5));
    }

    [Fact]
    public async Task A_table_wider_than_the_text_keeps_its_width_and_its_place()
    {
        var wide = Ruled([170, 170, 170], [.. Enumerable.Range(1, 4).Select(i => new TableRow([Cell($"Partida {i}"), Cell("Unidad"), Cell("Importe")]))]) with { Indent = Length.FromPoints(-20) };
        var original = await Export(TeX(Text(Filler + Filler), wide, Text(Filler + Filler)));
        var read = PdfImport.Load(original);

        Assert.Equal(510, read.Blocks.OfType<Table>().Single().Grid.Sum(c => c.Points), 2d);
        AssertSame(original, await Export(read), 2);
    }

    [Fact]
    public async Task A_cell_halfway_down_its_row_stays_there()
    {
        static TableCell Middle(string text) => Cell(text) with { VerticalAlignment = CellAlignment.Center };
        string[] data = ["Tipo: uno.", "Peso: dos.", "Alto: tres.", "Ancho: cuatro."];
        var table = Ruled([120, 200], new TableRow([Middle("Primero"), Cell(data)]), new TableRow([Middle("Segundo"), Cell(data)]));
        var original = await Export(TeX(Text(Filler), table, Text(Filler)));
        var read = PdfImport.Load(original);

        // Cada fila sigue siendo una, y cada dato, un párrafo.
        var rows = read.Blocks.OfType<Table>().Single().Rows;
        Assert.Equal([CellAlignment.Center, CellAlignment.Center], rows.Select(r => r.Cells[0].VerticalAlignment));
        Assert.All(rows, r => Assert.Equal(data, r.Cells[1].Blocks.Select(b => b.PlainText)));
        AssertSame(original, await Export(read), 2);
    }

    /// <summary>El aire es el de casi todas las celdas, no el de la más llena, y al guardar en Word lo conserva.</summary>
    [Fact]
    public async Task The_air_of_the_cells_is_the_usual_one()
    {
        var air = new CellMargins(Left: Length.FromPoints(9), Right: Length.FromPoints(9));
        TableRow Row(int i) => new([Cell($"Partida {i}"), Cell("Unidad " + new string('m', i % 5)), Cell(new string('n', 1 + (i % 4)))]);
        var tight = Row(100) with { Cells = Row(100).Cells.SetItem(2, Cell("Muy justo") with { Margins = new CellMargins(Left: Length.FromPoints(1), Right: Length.FromPoints(1)) }) };
        var table = Ruled([120, 120, 90], [tight, .. Enumerable.Range(101, 9).Select(Row)]) with { Margins = air };
        var read = PdfImport.Load(await Export(TeX(Text(Filler), table, Text(Filler))));

        Assert.Equal(9, read.Blocks.OfType<Table>().Single().Margins.Left!.Value.Points, 0.6);
    }

    [Fact]
    public void A_new_cell_with_its_own_air_keeps_it_in_Word()
    {
        var own = new CellMargins(Left: Length.FromPoints(3), Right: Length.FromPoints(4));
        using var file = new MemoryStream();
        DocxFile.Save(TeX(Ruled([90, 90], new TableRow([Cell("Uno") with { Margins = own }, Cell("Dos")]))), file);
        file.Position = 0;

        Assert.Equal([own, default], DocxFile.Load(file).Blocks.OfType<Table>().Single().Rows[0].Cells.Select(c => c.Margins));
    }

    [Fact]
    public async Task Rows_that_do_not_split_between_pages_still_do_not()
    {
        string[] data = [.. Enumerable.Range(1, 12).Select(i => $"Dato {i}.")];
        var table = Ruled([120, 200], [.. Enumerable.Range(100, 12).Select(i => new TableRow([Cell($"Partida {i}"), Cell(data)]) { KeepTogether = true })]);
        var original = await Export(TeX([.. Enumerable.Range(0, 24).Select(_ => Text(Filler + Filler)), table])); // El texto dice dónde acaban las páginas.
        var read = PdfImport.Load(original);
        using var file = new MemoryStream();
        DocxFile.Save(read, file);
        file.Position = 0;

        Assert.All(DocxFile.Load(file).Blocks.OfType<Table>().Single().Rows, r => Assert.True(r.KeepTogether));
        Assert.Equal(Lines(original).Select(l => (l.Text, l.Page)), Lines(await Export(read)).Select(l => (l.Text, l.Page)));
    }

    [Fact]
    public async Task Each_section_keeps_its_margins()
    {
        var document = TeX([.. Enumerable.Range(0, 100).Select(i => Text($"{new string((char)('a' + (i % 26)), 3 + (i % 11))} {Filler}{Filler}"))]);
        var tall = document.Page! with { Margins = document.Page!.Margins with { Top = Length.FromPoints(60), Left = Length.FromPoints(60) } };
        var wide = tall with { Width = tall.Height, Height = tall.Width, Orientation = PageOrientation.Landscape };
        var other = tall with { Margins = tall.Margins with { Top = Length.FromPoints(100), Left = Length.FromPoints(90) } };
        Paragraph Ends(int at, PageSetup page) => (Paragraph)document.Blocks[at] with { Section = new Section(page, HeaderSet.Empty) };
        var read = PdfImport.Load(await Export(document with { Blocks = document.Blocks.SetItem(44, Ends(44, tall)).SetItem(46, Ends(46, wide)), Page = other }));

        var pages = read.Blocks.OfType<Paragraph>().Where(p => p.Section is not null).Select(p => p.Section!.Page!).Append(read.Page!).ToList();
        Assert.Equal(3, pages.Count);
        Assert.Equal(60, pages[0].Margins.Left.Points, 1d);
        Assert.Equal(90, pages[2].Margins.Left.Points, 1d);
        Assert.Equal(40, pages[2].Margins.Top.Points - pages[0].Margins.Top.Points, 1d);
    }

    [Fact]
    public async Task Lines_against_the_right_margin_are_not_one_paragraph()
    {
        static Paragraph Right(string text) => Text(text, ParagraphFormat.None with { SpaceAfter = 0 }) with { Alignment = ParagraphAlignment.Right };
        var read = PdfImport.Load(await Export(TeX(Right("Anexo 1"), Right("del pliego de condiciones"), Text(Filler + Filler))));

        Assert.Equal(["Anexo 1", "del pliego de condiciones"], read.Blocks.Take(2).Select(b => b.PlainText));
    }

    /// <summary>La f asoma por encima del espacio que la sigue, y si es estrecho parece casi nada.</summary>
    [Fact]
    public async Task A_letter_over_its_space_does_not_join_two_words()
    {
        const string text = "chef total of the staff and half a sheaf again";
        var read = PdfImport.Load(await Export(TeX(new Paragraph(null, [new TextRun(text) { Format = new RunFormat { LetterSpacing = -0.7 } }]))));

        Assert.Equal(text, read.Blocks[0].PlainText);
    }

    /// <summary>Word no abre página para un párrafo vacío que solo cierra una sección: hacen falta dos.</summary>
    [Fact]
    public async Task An_empty_page_before_another_section_stays()
    {
        var document = TeX(Text(Filler), Text(string.Empty, ParagraphFormat.None with { PageBreakBefore = true }), Text(string.Empty), Text(Filler));
        var tall = document.Page!;
        var wide = tall with { Width = tall.Height, Height = tall.Width, Orientation = PageOrientation.Landscape };
        var read = PdfImport.Load(await Export(document with { Blocks = document.Blocks.SetItem(2, (Paragraph)document.Blocks[2] with { Section = new Section(tall, HeaderSet.Empty) }), Page = wide }));

        var blank = Assert.Single(read.Blocks.OfType<Paragraph>(), p => p.PlainText.Length == 0 && p.Section is null);
        Assert.True(blank.Format.PageBreakBefore);
        Assert.Contains(read.Blocks.OfType<Paragraph>(), p => p.PlainText.Length == 0 && p.Section is not null);
    }

    [Fact]
    public async Task An_empty_page_is_not_an_error()
    {
        var read = PdfImport.Load(await Export(TeX(Text(Filler), Text(string.Empty, ParagraphFormat.None with { PageBreakBefore = true }), Text(Filler, ParagraphFormat.None with { PageBreakBefore = true }))));

        Assert.Equal(2, read.Blocks.Count(b => b.PlainText.Length > 0));
    }

    [Fact]
    public async Task An_empty_page_stays_where_it_was()
    {
        var next = ParagraphFormat.None with { PageBreakBefore = true };
        var original = await Export(TeX(Text("Uno. " + Filler), Text(string.Empty, next), Text("Dos. " + Filler, next)));

        Assert.Equal(Lines(original).Select(l => (l.Text, l.Page)), Lines(await Export(PdfImport.Load(original))).Select(l => (l.Text, l.Page)));
    }

    [Fact]
    public void An_image_of_one_pixel_is_a_fill()
    {
        // Así pintan algunos programas las rayas y los fondos, también los blancos.
        var pdf = System.Text.Encoding.ASCII.GetBytes("""
            %PDF-1.4
            1 0 obj <</Type/Catalog/Pages 2 0 R>> endobj
            2 0 obj <</Type/Pages/Count 1/Kids[3 0 R]>> endobj
            3 0 obj <</Type/Page/Parent 2 0 R/MediaBox[0 0 300 300]/Contents 4 0 R/Resources<</XObject<</X 5 0 R>>>>>> endobj
            4 0 obj <</Length 29>> stream
            q 200 0 0 100 50 50 cm /X Do Q
            endstream endobj
            5 0 obj <</Type/XObject/Subtype/Image/Width 1/Height 1/BitsPerComponent 8/ColorSpace/DeviceRGB/Filter/ASCIIHexDecode/Length 7>> stream
            FF8000>
            endstream endobj
            trailer <</Root 1 0 R>>
            %%EOF
            """);
        using var file = PdfFile.Open(pdf, out _)!;
        using var page = file.Page(1)!;

        var fill = Assert.Single(page.Objects());
        Assert.Equal((PdfObjectKind.Path, "FF8000"), (fill.Kind, fill.Fill));
        Assert.Equal((50, 200), (Math.Round(fill.Box.Left), Math.Round(fill.Box.Width)));
    }

    [Fact]
    public async Task A_table_before_a_page_of_another_shape_leaves_the_break_to_the_section()
    {
        var line = new Border(BorderStyle.Solid, 0.5);
        var table = new Table(null, [Length.FromPoints(200), Length.FromPoints(200)], new BorderSet(line, line, line, line, line, line),
            [.. Enumerable.Range(1, 4).Select(i => new TableRow([new([Text($"Partida {i}")]), new([Text($"Importe {i}")])]))]);
        var document = TeX(Text(Filler), table, Text(string.Empty), Text(Filler));
        var page = document.Page!;
        var original = await Export(document with
        {
            Blocks = document.Blocks.SetItem(2, (Paragraph)document.Blocks[2] with { Section = new Section(page, HeaderSet.Empty) }),
            Page = page with { Width = page.Height, Height = page.Width, Orientation = PageOrientation.Landscape },
        });
        var read = PdfImport.Load(original);
        var last = (Paragraph)Assert.Single(read.Blocks.OfType<Table>()).Rows[^1].Cells[^1].Blocks[^1];

        // Con las dos marcas se pasaría de página dos veces.
        Assert.Null(last.Breaks!.Ends[^1].Room);
        Assert.Single(read.Blocks.OfType<Paragraph>(), p => p.Section is not null);
        Assert.Equal(2, Lines(await Export(read))[^1].Page);
    }

    [Fact]
    public async Task Editing_a_line_leaves_the_ones_above_where_they_were()
    {
        var original = await Export(TeX(Text(Filler + Filler)));
        var read = PdfImport.Load(original);
        var paragraph = (Paragraph)read.Blocks[0];
        var text = paragraph.PlainText;
        var at = paragraph.Breaks!.Ends.Take(3).Sum(e => e.Length) + 5;
        var edited = paragraph with { Inlines = [new TextRun(text.Insert(at, " y algunas palabras más "))] };

        Assert.Equal(3, edited.Breaks!.Valid(edited, read.Styles.Resolve(edited)).Count());
        var (before, after) = (Lines(original), Lines(await Export(read with { Blocks = [edited] })));
        Assert.Equal(before.Take(3).Select(l => l.Text), after.Take(3).Select(l => l.Text));
        Assert.Equal(edited.PlainText.Replace(" ", string.Empty, StringComparison.Ordinal), string.Concat(after.Select(l => l.Text)).Replace("-", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void Another_width_font_or_text_leaves_the_lines_without_effect()
    {
        var style = ParagraphStyle.Default;
        var paragraph = Text("uno dos tres cuatro");
        var breaks = new LineBreaks(200, [new WrittenLine(8), new WrittenLine(11)]).Sealed(paragraph, style);

        Assert.Equal([8, 19], breaks.Valid(paragraph, style).Select(v => v.End));
        Assert.Empty(breaks.Valid(paragraph, style with { FontSize = style.FontSize + 2 }));
        Assert.Empty(breaks.Valid(Text("Uno dos tres cuatro"), style));
        Assert.Single(breaks.Valid(Text("uno dos tres cinco!"), style));

        // Partir el texto en dos tramos iguales no lo cambia.
        Assert.Equal(2, breaks.Valid(new Paragraph(null, [new TextRun("uno d"), new TextRun("os tres cuatro")]), style).Count());
    }

    [Theory]
    [InlineData("LMRoman10-Regular", false, "LM Roman 10", false)]
    [InlineData("LMRoman8-Italic", false, "LM Roman 8", true)]
    [InlineData("CMR10", false, "LM Roman 10", false)]
    [InlineData("CMBX12", true, "LM Roman 12", false)]
    [InlineData("CMTI10", false, "LM Roman 10", true)]
    [InlineData("CMSL10", false, "LM Roman Slanted 10", false)]
    [InlineData("CMCSC10", false, "LM Roman Caps 10", false)]
    [InlineData("SFRM1095", false, "LM Roman 10", false)]
    [InlineData("SFTT0900", false, "LM Mono 9", false)]
    [InlineData("LMSans10-Bold", true, "LM Sans 10", false)]
    [InlineData("LMMonoLt10-Bold", true, "LM Mono 10", false)]
    public void TeX_fonts_are_their_Latin_Modern(string name, bool bold, string family, bool italic) =>
        Assert.Equal((family, italic), TeXFonts.Of(new PdfFont(name, bold, name.Contains("Ital", StringComparison.Ordinal) || name.Contains("TI", StringComparison.Ordinal), false, true)));

    [Theory]
    [InlineData("Times-Roman")]
    [InlineData("CMSY10")]
    [InlineData("Cambria")]
    public void Other_fonts_are_not_TeX(string name) => Assert.Null(TeXFonts.Of(new PdfFont(name, false, false, false, true)));

    /// <summary>Una barra de color y un recuadro son el fondo y los bordes de sus párrafos, no un resaltado de cada palabra.</summary>
    [Fact]
    public async Task A_colour_bar_and_a_box_stay_as_paragraphs()
    {
        var line = new Border(BorderStyle.Solid, 1, "6F1D3A") { Space = 5 };
        var bar = new Border(BorderStyle.Solid, 0.5, "1F5C4D") { Space = 4 };
        var boxed = ParagraphFormat.None with { LeftIndent = 80, RightIndent = 80, SpaceBefore = 20, Borders = new BorderSet(line, line, line, line) };
        var title = new Paragraph(null, [new TextRun("Datos del pago", new RunFormat(Bold: true, Color: "FFFFFF"))]) { Format = ParagraphFormat.None with { SpaceBefore = 20, SpaceAfter = 20, Shading = "1F5C4D", Borders = new BorderSet(bar, bar, bar, bar) } };
        var original = await Export(TeX(Text(Filler + Filler), title, Text(Filler + Filler), Text("Clave de ejemplo", boxed) with { Alignment = ParagraphAlignment.Center }, Text(Filler, ParagraphFormat.None with { SpaceBefore = 20 })));
        var read = PdfImport.Load(original);

        var paragraphs = read.Blocks.Cast<Paragraph>().ToList();
        Assert.Equal(5, paragraphs.Count);
        Assert.Equal("1F5C4D", paragraphs[1].Format.Shading);
        Assert.Equal("Datos del pago", paragraphs[1].PlainText);
        Assert.Equal("FFFFFF", Assert.IsType<TextRun>(Assert.Single(paragraphs[1].Inlines)).Format.Color);
        Assert.Equal("6F1D3A", paragraphs[3].Format.Borders?.Left?.Color);
        Assert.Null(paragraphs[3].Format.Shading);
        Assert.All(paragraphs.SelectMany(p => p.Inlines).OfType<TextRun>(), r => Assert.Null(r.Format.Highlight));
        AssertSame(original, await Export(read), 1.5);
    }

    /// <summary>Un logotipo al lado del texto se queda a su lado, con sus píxeles y su transparencia.</summary>
    [Fact]
    public async Task A_picture_beside_the_text_stays_beside_it()
    {
        var pixels = new byte[40 * 40 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 3]) = (200, (byte)(i / 4 % 40 < 20 ? 255 : 0));
        }

        var document = TeX(Text(Filler));
        var (resources, id) = document.Resources.Add(new Resource("image/png", Png.Encode(40, 40, pixels)), "png");
        var place = new FloatingPlacement(AnchorFrame.Column, default(Length), PositionAlignment.None, AnchorFrame.Paragraph, default(Length), PositionAlignment.None, TextWrap.Square);
        var beside = ParagraphFormat.None with { LeftIndent = 90, SpaceAfter = 0 };
        var first = Text("Instituto de ejemplo", beside);
        var original = await Export(document with { Resources = resources, Blocks = [first with { Inlines = [.. first.Inlines, new Image(id, Length.FromPoints(60), Length.FromPoints(60), place)] }, Text("Calle inventada", beside), Text("Ciudad", beside), Text(Filler + Filler, ParagraphFormat.None with { SpaceBefore = 40 })] });
        var read = PdfImport.Load(original);

        var picture = Assert.Single(read.Blocks.Cast<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
        Assert.NotNull(picture.Floating);
        Assert.Equal(60, picture.Width.Points, 1);
        var resource = read.Resources.Find(picture.ResourceId)!;
        Assert.Equal("image/png", resource.ContentType);
        using (var bitmap = SkiaSharp.SKBitmap.Decode(resource.Bytes.ToArray()))
        {
            Assert.Equal((40, 40), (bitmap.Width, bitmap.Height));
            Assert.Equal((255, 0), (bitmap.GetPixel(5, 5).Alpha, bitmap.GetPixel(35, 5).Alpha));
        }

        AssertSame(original, await Export(read), 1.5);
    }

    /// <summary>Si el equipo no tiene la letra, se usa la que más se parece por el ancho de sus signos, y el documento dice cuál falta.</summary>
    [Fact]
    public void A_missing_font_gives_way_to_the_one_with_the_closest_widths()
    {
        const string Letters = "abcdefghijklmnopqrstuvwxyz";
        double Width(string letter, bool wide) => 0.4 + ((letter[0] - 'a') * (wide ? 0.004 : 0.01));
        PdfFonts fonts = new(["Arial", "Verdana"], (family, _, _) => family is "Arial" or "Verdana" ? new PdfFontMeasure(0.9, 0.2, l => Width(l, family == "Verdana")) : null);
        PdfFont own = new("Inventada-Regular", false, false, false, false), bold = own with { Name = "Verdana-Bold", Bold = true };
        var matcher = new FontMatcher(fonts, Letters.Select(l => new PdfGlyph(l.ToString(), 0, Width(l.ToString(), wide: true) * 10 * 1.1, 0, 10, own, "000000")));

        Assert.Equal(("Verdana", 1.1), (matcher.Family(own), matcher.Scale(own)));
        Assert.Equal(("Verdana", null), (matcher.Family(bold), matcher.Scale(bold)));
        Assert.Equal(new KeyValuePair<string, string>("Inventada", "Verdana"), Assert.Single(matcher.Missing));
    }

    /// <summary>Cada renglón de código es suyo, con sus huecos: no se junta en un párrafo ni se reparte en columnas.</summary>
    [Fact]
    public async Task Code_keeps_its_lines_and_its_gaps()
    {
        string[] lines = ["mov eax, 1        // guarda el primer valor", "add eax, ebx      // suma el segundo", "    jne salida    // vuelve si no es cero", "push eax          // guarda el resultado", "call escribir     // lo escribe todo", "ret               // termina aquí mismo"];
        static Paragraph Code(string line) => new(null, [new TextRun(line) { Format = new RunFormat(Font: "Courier New", Size: 9) }]) { Alignment = ParagraphAlignment.Left, Format = ParagraphFormat.None with { SpaceAfter = 0 } };
        var read = PdfImport.Load(await Export(TeX([Text(Filler + Filler), .. lines.Select(Code), Text(Filler + Filler, ParagraphFormat.None with { SpaceBefore = 12 })])));

        Assert.Equal(lines.Select(l => l.TrimStart()), read.Blocks.Skip(1).Take(lines.Length).Select(b => Assert.IsType<Paragraph>(b).PlainText));
    }

    /// <summary>Lo escrito en blanco sobre el papel no se ve en el PDF, y aquí no puede hacer de texto.</summary>
    [Fact]
    public async Task White_text_on_the_paper_is_not_read()
    {
        var hidden = new Paragraph(null, [new TextRun("1 2 3") { Format = new RunFormat(Color: "FFFFFF") }]);
        var read = PdfImport.Load(await Export(TeX(Text(Filler), hidden, Text(Filler))));

        Assert.DoesNotContain(read.Blocks, b => b.PlainText.Contains("1 2 3", StringComparison.Ordinal));
        Assert.Equal(2, read.Blocks.Count(b => b.PlainText.Length > 0));
    }

    /// <summary>En un libro, el margen de dentro y el de fuera se cambian de lado en las páginas pares.</summary>
    [Fact]
    public async Task A_book_keeps_its_mirrored_margins()
    {
        var document = TeX([.. Enumerable.Repeat(Text(Filler + Filler + Filler), 70)]);
        var margins = document.Page!.Margins with { Left = Length.FromPoints(90), Right = Length.FromPoints(60) };
        var read = PdfImport.Load(await Export(document with { Page = document.Page with { Margins = margins }, Binding = new PageBinding(Mirrored: true) }));

        Assert.True(read.Binding.Mirrored);
        Assert.Equal((90, 60), (Math.Round(read.Page!.Margins.Left.Points), Math.Round(read.Page.Margins.Right.Points)));
    }

    /// <summary>
    /// Word 2013 encoge los espacios de un renglón justificado para que quepa otra palabra, y con la justificación baja y una sangría
    /// derecha no. Solo se usa si el original tampoco los encoge.
    /// </summary>
    [Fact]
    public async Task Justified_text_whose_spaces_never_shrink_is_told_so_to_Word()
    {
        var document = TeX([.. Enumerable.Range(1, 12).Select(i => Text($"{new string('a', i)} {Filler}{Filler}"))]) with { Hyphenation = Hyphenation.Off };
        var original = await Export(document with { Styles = document.Styles with { JustifiesLow = true } });
        using var file = new MemoryStream();
        DocxFile.Save(PdfImport.Load(original), file);
        using (var zip = new System.IO.Compression.ZipArchive(file, System.IO.Compression.ZipArchiveMode.Read, leaveOpen: true))
        using (var styles = new StreamReader(zip.GetEntry("word/styles.xml")!.Open()))
        {
            Assert.Matches("<w:ind [^>]*w:right=\"1\"[^>]*/><w:jc w:val=\"lowKashida\"/>", styles.ReadToEnd());
        }

        file.Position = 0;
        var word = DocxFile.Load(file);
        Assert.True(word.Styles.JustifiesLow);
        Assert.Equal(ParagraphAlignment.Justify, word.Styles.DefaultParagraph.Alignment);
        Assert.Equal(Lines(original).Select(l => l.Text), Lines(await Export(word)).Select(l => l.Text));
        Assert.False(PdfImport.Load(await Export(document)).Styles.JustifiesLow);
    }

    /// <summary>Una página con el texto más ancho que las demás, como un artículo pegado, no cabe con los márgenes de las otras.</summary>
    [Fact]
    public async Task A_page_with_wider_text_keeps_its_own_margins()
    {
        var document = TeX([.. Enumerable.Range(0, 66).Select(i => Text($"{new string((char)('a' + (i % 26)), 3 + (i % 11))} {Filler}{Filler}"))]);
        var usual = document.Page! with { Margins = document.Page!.Margins with { Left = Length.FromPoints(90), Right = Length.FromPoints(90) } };
        var wide = usual with { Margins = usual.Margins with { Left = Length.FromPoints(50), Right = Length.FromPoints(50) } };
        Paragraph Ends(int at, PageSetup page) => (Paragraph)document.Blocks[at] with { Section = new Section(page, HeaderSet.Empty) };
        var original = await Export(document with { Blocks = document.Blocks.SetItem(25, Ends(25, usual)).SetItem(34, Ends(34, wide)), Page = usual });
        var read = PdfImport.Load(original);

        var pages = read.Blocks.OfType<Paragraph>().Where(p => p.Section is not null).Select(p => p.Section!.Page!).Append(read.Page!).ToList();
        Assert.Equal([90, 50, 90], pages.Select(p => (int)Math.Round(p.Margins.Left.Points)));
        Assert.Equal(Lines(original).Select(l => (l.Text, l.Page)), Lines(await Export(read)).Select(l => (l.Text, l.Page)));
    }

    /// <summary>Se nota que el original acerca unas letras a otras en que empiezan antes; la «f» se sale siempre y no cuenta.</summary>
    [Theory]
    [InlineData(-0.7, true)]
    [InlineData(0, false)]
    public void Letters_closer_together_are_kerning(double kern, bool expected)
    {
        PdfFont font = new("Inventada", false, false, false, true);
        Word Of(string text)
        {
            var (at, letters) = (0d, new List<Letter>());
            for (var i = 0; i < text.Length; i++)
            {
                letters.Add(new Letter(new PdfGlyph(text[i].ToString(), at, at + (text[i] == 'f' ? 7 : 6), 0, 12, font, "000000"), null));
                at += 6 + (text[i] == 'T' && i + 1 < text.Length && text[i + 1] == 'a' ? kern : 0);
            }

            return new Word(letters);
        }

        Assert.Equal(expected, DocumentBuilder.HasKerning(Enumerable.Repeat(new Row("Tarde Tabla Tomo Tren Tuna sofa gafas".Split(' ').Select(Of)), 30)));
    }
}
