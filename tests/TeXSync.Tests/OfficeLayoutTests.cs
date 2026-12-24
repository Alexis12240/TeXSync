using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Reglas de maquetación medidas en Word 16: estilos de tabla y de carácter, espaciado y corte de filas.</summary>
public sealed class OfficeLayoutTests
{
    public OfficeLayoutTests() => Headless.Start();

    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    internal static Document Load(string body, string styles = "", int mode = 15, string numbering = "", string settings = "", string background = "", string fonts = "")
    {
        var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml);
            }

            const string Word = "application/vnd.openxmlformats-officedocument.wordprocessingml.";
            const string Relation = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
            Add("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
                + $"<Override PartName=\"/word/document.xml\" ContentType=\"{Word}document.main+xml\"/><Override PartName=\"/word/styles.xml\" ContentType=\"{Word}styles+xml\"/><Override PartName=\"/word/settings.xml\" ContentType=\"{Word}settings+xml\"/><Override PartName=\"/word/fontTable.xml\" ContentType=\"{Word}fontTable+xml\"/><Override PartName=\"/word/numbering.xml\" ContentType=\"{Word}numbering+xml\"/></Types>");
            Add("_rels/.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"{Relation}officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Add("word/_rels/document.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"{Relation}styles\" Target=\"styles.xml\"/><Relationship Id=\"r2\" Type=\"{Relation}settings\" Target=\"settings.xml\"/><Relationship Id=\"r4\" Type=\"{Relation}fontTable\" Target=\"fontTable.xml\"/><Relationship Id=\"r3\" Type=\"{Relation}numbering\" Target=\"numbering.xml\"/></Relationships>");
            Add("word/fontTable.xml", $"<w:fonts {W}>{fonts}</w:fonts>");
            Add("word/numbering.xml", $"<w:numbering {W}>{numbering}</w:numbering>");
            Add("word/settings.xml", $"<w:settings {W}>{settings}<w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"{mode.ToString(CultureInfo.InvariantCulture)}\"/></w:compat></w:settings>");
            Add("word/styles.xml", $"<w:styles {W}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Arial\" w:hAnsi=\"Arial\"/><w:sz w:val=\"20\"/></w:rPr></w:rPrDefault><w:pPrDefault/></w:docDefaults>"
                + $"<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>{styles}</w:styles>");
            Add("word/document.xml", $"<w:document {W}>{background}<w:body>{body}<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr></w:body></w:document>");
        }

        stream.Position = 0;
        return DocxFile.Load(stream);
    }

    internal static string P(string text, string properties = "") => $"<w:p><w:pPr>{properties}</w:pPr>{(text.Length == 0 ? "" : $"<w:r><w:t>{text}</w:t></w:r>")}</w:p>";

    private static string Table(string properties, params string[] rows) =>
        $"<w:tbl><w:tblPr>{properties}</w:tblPr><w:tblGrid><w:gridCol w:w=\"4000\"/></w:tblGrid>{string.Concat(rows.Select(r => $"<w:tr><w:tc><w:tcPr><w:tcW w:w=\"4000\" w:type=\"dxa\"/></w:tcPr>{r}</w:tc></w:tr>"))}</w:tbl>";

    private static TextPosition At(int offset) => new(BlockPath.Top(0), offset);

    private static List<TextPrimitive> Lines(Document document, int page = 0) => [.. PageLayout.Paginate(document)[page].Items.OfType<TextPrimitive>()];

    private static double Baseline(TextPrimitive line) => line.Origin.Y + line.Line.Baseline;

    /// <summary>Distancia en puntos entre las líneas base de los dos primeros renglones con texto.</summary>
    private static double Step(string body, string styles = "")
    {
        var lines = Lines(Load(body, styles)).Where(l => l.Line.TextRuns.Any(r => r.Text.ToString().Contains("texto", StringComparison.Ordinal))).ToList();
        return (Baseline(lines[1]) - Baseline(lines[0])) * 72 / 96;
    }

    private static string TextOf(TextPrimitive line) => string.Concat(line.Line.TextRuns.Select(r => r.Text.ToString()));

    [Fact]
    public void Justified_lines_shrink_their_spaces_to_fit_one_more_word_since_Word_2013()
    {
        const string Justified = "<w:jc w:val=\"both\"/>";
        var words = string.Join(' ', Enumerable.Repeat("palabra", 40));
        var gained = 0;
        for (var n = 1; n < 20; n++)
        {
            var text = new string('i', n) + " " + words;
            var natural = Lines(Load(P(text)))[0].Line.Length;
            var line = Lines(Load(P(text, Justified)))[0].Line;

            Assert.Equal(624, line.Width, 1);
            Assert.Equal(natural, Lines(Load(P(text, Justified), mode: 14))[0].Line.Length);
            gained += line.Length > natural ? 1 : 0;
        }

        Assert.InRange(gained, 1, 10);
    }

    [Fact]
    public void Lines_break_at_spaces_and_not_after_a_slash()
    {
        for (var n = 1; n < 20; n++)
        {
            var text = new string('i', n) + " " + string.Join(' ', Enumerable.Repeat("entrada/salida .docx", 20));
            var lines = Lines(Load(P(text)));

            Assert.All(lines.SkipLast(1), l => Assert.EndsWith(" ", TextOf(l), StringComparison.Ordinal));
            Assert.Equal(text, string.Concat(lines.Select(TextOf)));
        }
    }

    [Fact]
    public void Justified_text_with_an_equation_further_on_is_laid_out()
    {
        const string Math = "<m:oMath xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"><m:r><m:t>x</m:t></m:r></m:oMath>";
        var words = string.Join(' ', Enumerable.Repeat("palabra entrada/salida", 30));
        var body = $"<w:p><w:pPr><w:jc w:val=\"both\"/></w:pPr><w:r><w:t xml:space=\"preserve\">{words} </w:t></w:r>{Math}<w:r><w:t xml:space=\"preserve\"> {words}</w:t></w:r></w:p>";

        Assert.InRange(Lines(Load(body)).Count, 8, 14);
    }

    [Fact]
    public void Letter_pairs_are_kerned_only_when_the_style_asks()
    {
        const string Kerned = "<w:style w:type=\"paragraph\" w:styleId=\"K\"><w:name w:val=\"K\"/><w:rPr><w:kern w:val=\"20\"/></w:rPr></w:style>";
        double Width(string style) => Lines(Load(P("AVAVAV", style), Kerned))[0].Line.Width;

        Assert.True(Width("<w:pStyle w:val=\"K\"/>") < Width("") - 1);
    }

    [Fact]
    public void A_subscript_is_smaller_but_takes_the_height_of_its_whole_letter()
    {
        string With(string properties) => P("texto") + $"<w:p><w:r><w:t>texto</w:t></w:r><w:r><w:rPr><w:sz w:val=\"32\"/>{properties}</w:rPr><w:t>2</w:t></w:r></w:p>";

        Assert.Equal(Step(With("")), Step(With("<w:vertAlign w:val=\"subscript\"/>")), 1);
        Assert.Equal(10.5 * 96 / 72, Lines(Load(With("<w:vertAlign w:val=\"subscript\"/>")))[1].Line.TextRuns[1].Properties!.FontRenderingEmSize, 2);
    }

    [Fact]
    public void The_extra_line_spacing_of_the_last_line_can_leave_the_page()
    {
        const string Double = "<w:spacing w:line=\"480\" w:lineRule=\"auto\"/>";
        var body = string.Concat(Enumerable.Repeat(P("texto", Double), 60));
        var single = Step(P("texto") + P("texto"));

        Assert.Equal((int)((648 + single) / (2 * single)), Lines(Load(body)).Count);
    }

    [Fact]
    public void A_tab_does_not_make_its_line_taller()
    {
        const string Small = "<w:rPr><w:sz w:val=\"12\"/></w:rPr>";
        string With(string tab) => $"<w:p><w:r>{Small}<w:t>texto</w:t></w:r>{tab}</w:p><w:p><w:r>{Small}<w:t>texto</w:t></w:r></w:p>";

        Assert.Equal(Step(With("")), Step(With($"<w:r><w:tab/></w:r><w:r>{Small}<w:t>a</w:t></w:r>")), 1);
    }

    [Fact]
    public void An_automatic_table_wider_than_the_text_shrinks_to_fit()
    {
        double Right(string width) => PageLayout.Paginate(Load(Table(width + "<w:tblBorders><w:top w:val=\"single\" w:sz=\"4\"/></w:tblBorders>", P("texto")).Replace("4000", "12000", StringComparison.Ordinal)))[0]
            .Items.OfType<LinePrimitive>().Max(l => l.To.X);

        Assert.Equal(96 + 624, Right("<w:tblW w:w=\"0\" w:type=\"auto\"/>"), 0);
        Assert.Equal(96 + 800, Right("<w:tblW w:w=\"12000\" w:type=\"dxa\"/>"), 0);
    }

    [Fact]
    public void An_empty_paragraph_is_as_tall_as_its_mark()
    {
        double With(int size) => Step(P("texto") + P("", $"<w:rPr><w:sz w:val=\"{size.ToString(CultureInfo.InvariantCulture)}\"/></w:rPr>") + P("texto"));

        Assert.Equal(With(20) * 1.5, With(40), 1);
    }

    [Fact]
    public void Web_spacing_is_14_points_except_at_the_top_and_inside_lists()
    {
        const string Auto = "<w:spacing w:before=\"100\" w:beforeAutospacing=\"1\" w:after=\"100\" w:afterAutospacing=\"1\"/>";
        var plain = Step(P("texto") + P("texto"));

        Assert.Equal(plain + 14, Step(P("texto", Auto) + P("texto", Auto)), 1);
        Assert.Equal(Baseline(Lines(Load(P("texto")))[0]), Baseline(Lines(Load(P("texto", Auto)))[0]), 1);
    }

    [Fact]
    public void A_table_style_gives_its_spacing_its_margins_and_its_header_look()
    {
        const string Styles = """
            <w:style w:type="table" w:styleId="T"><w:name w:val="T"/><w:pPr><w:spacing w:after="200"/></w:pPr>
            <w:tblPr><w:tblStyleRowBandSize w:val="1"/><w:tblCellMar><w:top w:w="100" w:type="dxa"/><w:left w:w="200" w:type="dxa"/></w:tblCellMar></w:tblPr>
            <w:tblStylePr w:type="firstRow"><w:rPr><w:b/></w:rPr><w:tcPr><w:shd w:val="clear" w:fill="FF0000"/></w:tcPr></w:tblStylePr>
            <w:tblStylePr w:type="band2Horz"><w:tcPr><w:shd w:val="clear" w:fill="00FF00"/></w:tcPr></w:tblStylePr></w:style>
            """;
        var document = Load(Table("<w:tblStyle w:val=\"T\"/><w:tblLook w:val=\"0420\"/>", P("texto"), P("texto"), P("texto")), Styles);
        var items = PageLayout.Paginate(document)[0].Items;
        var lines = items.OfType<TextPrimitive>().ToList();

        Assert.Equal(96 + (10 * 96 / 72.0), lines[0].Origin.X, 1);
        Assert.Equal(Step(P("texto") + P("texto")) + 10 + 5, (Baseline(lines[1]) - Baseline(lines[0])) * 72 / 96, 1);
        Assert.Equal(2, items.OfType<FillPrimitive>().Count()); // El encabezado y la segunda banda, que es la tercera fila.
        Assert.Equal(Avalonia.Media.FontWeight.Bold, lines[0].Line.TextRuns[0].Properties!.Typeface.Weight);
        Assert.NotEqual(Avalonia.Media.FontWeight.Bold, lines[1].Line.TextRuns[0].Properties!.Typeface.Weight);
    }

    [Fact]
    public void Borders_add_their_width_to_the_rows()
    {
        const string Borders = "<w:tblBorders><w:top w:val=\"single\" w:sz=\"24\"/><w:insideH w:val=\"single\" w:sz=\"24\"/></w:tblBorders>";

        Assert.Equal(Step(Table("", P("texto"), P("texto"))) + 3, Step(Table(Borders, P("texto"), P("texto"))), 1);
    }

    [Fact]
    public void Cells_with_spacing_have_their_own_box()
    {
        const string Boxed = "<w:tblBorders><w:insideH w:val=\"single\" w:sz=\"8\"/></w:tblBorders>";
        double Step(string spacing)
        {
            var lines = Lines(Load(Table(spacing, P("texto"), P("texto"))
                .Replace("w:type=\"dxa\"/></w:tcPr>", "w:type=\"dxa\"/><w:tcBorders><w:top w:val=\"single\" w:sz=\"8\"/><w:bottom w:val=\"single\" w:sz=\"8\"/></w:tcBorders></w:tcPr>", StringComparison.Ordinal)));
            return (Baseline(lines[1]) - Baseline(lines[0])) * 72 / 96;
        }

        // Compartido, el borde cuenta una vez; con espacio (aunque sea cero), el de abajo de una celda y el de arriba de la otra.
        Assert.Equal(1, Step("<w:tblCellSpacing w:w=\"0\" w:type=\"dxa\"/>") - Step(Boxed), 1);
        Assert.Equal(5, Step("<w:tblCellSpacing w:w=\"40\" w:type=\"dxa\"/>") - Step(Boxed), 1);
    }

    [Fact]
    public void Hidden_text_takes_no_room_and_is_kept()
    {
        const string Hidden = "<w:r><w:rPr><w:vanish/></w:rPr><w:t>oculto</w:t></w:r>";
        var plain = Lines(Load(P("texto") + P("texto")));
        var document = Load(P("texto") + $"<w:p><w:pPr><w:rPr><w:vanish/></w:rPr></w:pPr>{Hidden}</w:p>" + P("texto").Replace("</w:p>", Hidden + "</w:p>", StringComparison.Ordinal));
        var shown = Lines(document).Where(l => TextOf(l).Contains("texto", StringComparison.Ordinal)).ToList();
        Assert.Equal(Baseline(plain[1]), Baseline(shown[1]), 1);
        Assert.DoesNotContain(Lines(document), l => TextOf(l).Contains("oculto", StringComparison.Ordinal));

        var edited = document.InsertText(At(0), "x").Document;
        var again = Packages.Load(Packages.Save(edited));
        Assert.True(((Paragraph)again.Blocks[1]).Inlines.OfType<TextRun>().Single().Format.Hidden);
    }

    [Fact]
    public void Line_spacing_multiplies_the_letters_and_not_the_drawing_of_their_line()
    {
        const string Rule = "<w:r><w:pict xmlns:v=\"urn:schemas-microsoft-com:vml\" xmlns:o=\"urn:schemas-microsoft-com:office:office\"><v:rect style=\"width:0;height:40pt\" o:hr=\"t\" fillcolor=\"gray\" stroked=\"f\"/></w:pict></w:r>";
        double Below(string spacing) => Baseline(Lines(Load(P("", spacing).Replace("</w:p>", Rule + "</w:p>", StringComparison.Ordinal) + P("texto"))).Single(l => TextOf(l).Contains("texto", StringComparison.Ordinal))) * 72 / 96;
        double Letters(string spacing) => Baseline(Lines(Load(P("texto", spacing) + P("texto")))[1]) * 72 / 96;
        const string Double = "<w:spacing w:line=\"480\" w:lineRule=\"auto\"/>";
        Assert.Equal(Letters(Double) - Letters(string.Empty), Below(Double) - Below(string.Empty), 1);
    }

    [Theory]
    [InlineData(14, 1)]
    [InlineData(15, 2)]
    public void Rows_of_old_documents_leave_single_lines_on_the_next_page(int mode, int expected)
    {
        // Una celda más alta que la hoja, con párrafos de tres renglones: el corte cae dentro de uno.
        var counts = Enumerable.Range(0, 3).Select(n => Lines(Load(Table("", string.Concat(Enumerable.Repeat(P("x"), n))
            + string.Concat(Enumerable.Repeat("<w:p><w:r><w:t>uno</w:t><w:br/><w:t>dos</w:t><w:br/><w:t>tres</w:t></w:r></w:p>", 30))), mode: mode), 1).TakeWhile(l => !TextOf(l).Contains("uno", StringComparison.Ordinal)).Count());
        Assert.Equal(expected == 1, counts.Contains(1));
    }

    [Fact]
    public void The_empty_paragraph_after_a_nested_table_takes_no_room()
    {
        double Next(string cell) => Baseline(Lines(Load(Table("", cell) + P("texto"))).Last(l => TextOf(l).Contains("texto", StringComparison.Ordinal)));
        Assert.Equal(Next(P("a")), Next(Table("", P("a")) + P("", "<w:spacing w:before=\"200\" w:after=\"200\"/>")), 1);
        Assert.True(Next(Table("", P("a")) + P("") + P("")) > Next(P("a")) + 20);
    }

    [Fact]
    public void A_framed_page_number_floats_beside_its_footer()
    {
        var paragraph = new Paragraph(null, [new TextRun("pie", default)]);
        var frame = new ParagraphFrame(null, FrameAnchor.Margin, PositionAlignment.End, Length.Zero, FrameAnchor.Text, Length.Zero);
        var document = Load(P("texto")) with { Headers = new HeaderSet(Footer: new HeaderFooter([paragraph with { Frame = frame }, paragraph])) };
        var lines = PageLayout.Paginate(document)[0].Footer.Items.OfType<TextPrimitive>().Select(l => l.Origin.Y).ToList();
        Assert.Equal(lines[0], lines[1], 1);
    }

    [Fact]
    public void A_margin_tab_ignores_the_tabs_of_its_paragraph()
    {
        const string Tab = "<w:p><w:pPr><w:tabs><w:tab w:val=\"center\" w:pos=\"4680\"/></w:tabs></w:pPr><w:r><w:t>uno</w:t></w:r><w:r><w:ptab w:relativeTo=\"margin\" w:alignment=\"right\" w:leader=\"none\"/></w:r><w:r><w:t>dos</w:t></w:r></w:p>";
        Assert.Equal(468 * 96 / 72d, Lines(Load(Tab))[0].Line.Width, 0);
    }

    [Fact]
    public void A_justified_line_that_ends_in_a_break_is_stretched()
    {
        const string Broken = "<w:p><w:pPr><w:jc w:val=\"both\"/></w:pPr><w:r><w:t>dos palabras</w:t><w:br/><w:t>dos palabras</w:t></w:r></w:p>";
        var lines = Lines(Load(Broken));
        Assert.Equal(468 * 96 / 72d, lines[0].Line.Width, 0);
        Assert.True(lines[1].Line.Width < 200);
    }

    [Fact]
    public void A_tall_row_continues_on_the_next_page_unless_it_is_kept_together()
    {
        var tall = string.Concat(Enumerable.Range(0, 100).Select(i => P("texto")));
        var document = Load(Table("", tall));
        var pages = PageLayout.Paginate(document);

        Assert.Equal(2, pages.Length);
        Assert.Equal(100, pages.Sum(p => p.Items.OfType<TextPrimitive>().Count()));
        Assert.All(pages.SelectMany(p => p.Items.OfType<TextPrimitive>()), l => Assert.InRange(l.Origin.Y, 95, 960));

        // También si no pudo empezar en el hueco que quedaba en la página anterior.
        var full = string.Concat(Enumerable.Range(0, 55).Select(i => P("texto")));
        var moved = PageLayout.Paginate(Load(full + Table("", tall + tall)));
        Assert.Equal(255, moved.Sum(p => p.Items.OfType<TextPrimitive>().Count()));
        Assert.All(moved.SelectMany(p => p.Items.OfType<TextPrimitive>()), l => Assert.InRange(l.Origin.Y, 95, 960));

        var start = string.Concat(Enumerable.Range(0, 50).Select(i => P("texto")));
        var row = string.Concat(Enumerable.Range(0, 10).Select(i => P("texto")));
        string Whole(string flag) => start + Table("", row).Replace("<w:tr>", $"<w:tr><w:trPr>{flag}</w:trPr>", StringComparison.Ordinal);
        Assert.Equal(50, Lines(Load(Whole("<w:cantSplit/>"))).Count);
        Assert.True(Lines(Load(Whole(string.Empty))).Count > 50);
    }

    [Fact]
    public void Character_styles_and_switched_off_bold_are_shown_and_kept()
    {
        const string Styles = """
            <w:style w:type="paragraph" w:styleId="H"><w:name w:val="H"/><w:rPr><w:b/><w:caps/></w:rPr></w:style>
            <w:style w:type="character" w:styleId="C"><w:name w:val="C"/><w:rPr><w:i/><w:color w:val="FF0000"/><w:sz w:val="40"/></w:rPr></w:style>
            """;
        const string Body = "<w:p><w:pPr><w:pStyle w:val=\"H\"/></w:pPr><w:r><w:rPr><w:rStyle w:val=\"C\"/><w:b w:val=\"0\"/></w:rPr><w:t>texto</w:t></w:r></w:p>";
        var document = Load(Body, Styles);
        var run = Lines(document)[0].Line.TextRuns[0];

        Assert.Equal("TEXTO", run.Text.ToString());
        Assert.Equal((Avalonia.Media.FontWeight.Normal, Avalonia.Media.FontStyle.Italic), (run.Properties!.Typeface.Weight, run.Properties.Typeface.Style));
        Assert.Equal(20 * 96 / 72.0, run.Properties.FontRenderingEmSize, 2);

        var bold = document.ChangeFormat(At(0), At(5), f => f.Set(FormatToggle.Bold, true));
        var saved = ((Paragraph)Packages.Load(Packages.Save(bold)).Blocks[0]).Inlines.OfType<TextRun>().Single().Format;
        Assert.Equal((true, "C", RunToggles.None), (saved.Bold, saved.Style, saved.Off));
    }
}
