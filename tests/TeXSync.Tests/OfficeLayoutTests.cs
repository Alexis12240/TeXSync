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

    private static Document Load(string body, string styles = "")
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
                + $"<Override PartName=\"/word/document.xml\" ContentType=\"{Word}document.main+xml\"/><Override PartName=\"/word/styles.xml\" ContentType=\"{Word}styles+xml\"/><Override PartName=\"/word/settings.xml\" ContentType=\"{Word}settings+xml\"/></Types>");
            Add("_rels/.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"{Relation}officeDocument\" Target=\"word/document.xml\"/></Relationships>");
            Add("word/_rels/document.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"{Relation}styles\" Target=\"styles.xml\"/><Relationship Id=\"r2\" Type=\"{Relation}settings\" Target=\"settings.xml\"/></Relationships>");
            Add("word/settings.xml", $"<w:settings {W}><w:compat><w:compatSetting w:name=\"compatibilityMode\" w:uri=\"http://schemas.microsoft.com/office/word\" w:val=\"15\"/></w:compat></w:settings>");
            Add("word/styles.xml", $"<w:styles {W}><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii=\"Arial\" w:hAnsi=\"Arial\"/><w:sz w:val=\"20\"/></w:rPr></w:rPrDefault><w:pPrDefault/></w:docDefaults>"
                + $"<w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style>{styles}</w:styles>");
            Add("word/document.xml", $"<w:document {W}><w:body>{body}<w:sectPr><w:pgSz w:w=\"12240\" w:h=\"15840\"/><w:pgMar w:top=\"1440\" w:right=\"1440\" w:bottom=\"1440\" w:left=\"1440\"/></w:sectPr></w:body></w:document>");
        }

        stream.Position = 0;
        return DocxFile.Load(stream);
    }

    private static string P(string text, string properties = "") => $"<w:p><w:pPr>{properties}</w:pPr>{(text.Length == 0 ? "" : $"<w:r><w:t>{text}</w:t></w:r>")}</w:p>";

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
    public void A_tall_row_continues_on_the_next_page_unless_it_is_kept_together()
    {
        var tall = string.Concat(Enumerable.Range(0, 100).Select(i => P("texto")));
        var document = Load(Table("", tall));
        var pages = PageLayout.Paginate(document);

        Assert.Equal(2, pages.Length);
        Assert.Equal(100, pages.Sum(p => p.Items.OfType<TextPrimitive>().Count()));
        Assert.All(pages.SelectMany(p => p.Items.OfType<TextPrimitive>()), l => Assert.InRange(l.Origin.Y, 95, 960));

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
