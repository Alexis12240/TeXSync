using System.IO.Compression;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Gráficos y SmartArt: se ven con lo que guardan sus partes, se conservan al guardar y se pueden mover.</summary>
public sealed class WholeDrawingTests
{
    public WholeDrawingTests() => Headless.Start();

    private const string Ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" "
        + "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";

    private static string Inline(string uri, string graphic) =>
        $"<w:p><w:r><w:t>Antes </w:t></w:r><w:r><w:drawing><wp:inline><wp:extent cx=\"4572000\" cy=\"2743200\"/><wp:docPr id=\"7\" name=\"Gráfico 7\"/>"
        + $"<a:graphic><a:graphicData uri=\"{uri}\">{graphic}</a:graphicData></a:graphic></wp:inline></w:drawing></w:r><w:r><w:t> después.</w:t></w:r></w:p>";

    private const string ChartXml =
        "<c:chartSpace xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><c:chart>"
        + "<c:title><c:tx><c:rich><a:p><a:r><a:t>Ventas</a:t></a:r></a:p></c:rich></c:tx></c:title><c:plotArea><c:barChart><c:barDir val=\"col\"/><c:grouping val=\"stacked\"/>"
        + "<c:ser><c:tx><c:v>2025</c:v></c:tx><c:spPr><a:solidFill><a:srgbClr val=\"112233\"/></a:solidFill></c:spPr><c:cat><c:strRef><c:strCache><c:ptCount val=\"3\"/><c:pt idx=\"0\"><c:v>Ene</c:v></c:pt><c:pt idx=\"1\"><c:v>Feb</c:v></c:pt><c:pt idx=\"2\"><c:v>Mar</c:v></c:pt></c:strCache></c:strRef></c:cat>"
        + "<c:val><c:numRef><c:numCache><c:ptCount val=\"3\"/><c:pt idx=\"0\"><c:v>4</c:v></c:pt><c:pt idx=\"2\"><c:v>2.5</c:v></c:pt></c:numCache></c:numRef></c:val></c:ser>"
        + "</c:barChart></c:plotArea><c:legend/></c:chart></c:chartSpace>";

    private const string DiagramDrawing =
        "<dsp:drawing xmlns:dsp=\"http://schemas.microsoft.com/office/drawing/2008/diagram\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><dsp:spTree>"
        + "<dsp:sp><dsp:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"1828800\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"roundRect\"/><a:solidFill><a:srgbClr val=\"4F81BD\"/></a:solidFill></dsp:spPr>"
        + "<dsp:txBody><a:bodyPr anchor=\"ctr\"/><a:p><a:pPr algn=\"ctr\"/><a:r><a:rPr sz=\"1800\"/><a:t>Idea</a:t></a:r></a:p></dsp:txBody></dsp:sp>"
        + "<dsp:sp><dsp:spPr><a:xfrm><a:off x=\"2286000\" y=\"0\"/><a:ext cx=\"1828800\" cy=\"914400\"/></a:xfrm><a:prstGeom prst=\"ellipse\"/></dsp:spPr>"
        + "<dsp:txBody><a:bodyPr/><a:p><a:r><a:t>Plan</a:t></a:r></a:p></dsp:txBody></dsp:sp></dsp:spTree></dsp:drawing>";

    /// <summary>Un documento con un dibujo y las partes a las que apunta, por relación.</summary>
    private static byte[] WithParts(string body, params (string Id, string Type, string Part, string Xml)[] parts)
    {
        var blank = Save(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX"));
        var xml = DocumentXml(blank);
        var start = xml.IndexOf("<w:body>", StringComparison.Ordinal) + "<w:body>".Length;
        var package = WithDocumentXml(blank, $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Ns}><w:body>{body}{xml[start..][xml[start..].IndexOf("<w:sectPr", StringComparison.Ordinal)..]}");
        using var output = new MemoryStream();
        output.Write(package);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            var rels = zip.GetEntry("word/_rels/document.xml.rels")!;
            string text;
            using (var reader = new StreamReader(rels.Open(), Encoding.UTF8))
            {
                text = reader.ReadToEnd();
            }

            rels.Delete();
            text = text.Replace("</Relationships>", string.Concat(parts.Select(p => $"<Relationship Id=\"{p.Id}\" Type=\"{p.Type}\" Target=\"{p.Part[5..]}\"/>")) + "</Relationships>", StringComparison.Ordinal);
            using (var writer = new StreamWriter(zip.CreateEntry("word/_rels/document.xml.rels").Open(), new UTF8Encoding(false)))
            {
                writer.Write(text);
            }

            var types = zip.GetEntry("[Content_Types].xml")!;
            using (var reader = new StreamReader(types.Open(), Encoding.UTF8))
            {
                text = reader.ReadToEnd();
            }

            types.Delete();
            text = text.Replace("</Types>", string.Concat(parts.Select(p => $"<Override PartName=\"/{p.Part}\" ContentType=\"{ContentType(p.Type)}\"/>")) + "</Types>", StringComparison.Ordinal);
            using (var writer = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open(), new UTF8Encoding(false)))
            {
                writer.Write(text);
            }

            foreach (var (_, _, part, content) in parts)
            {
                using var writer = new StreamWriter(zip.CreateEntry(part).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return output.ToArray();
    }

    private static string ContentType(string relationship) => relationship[(relationship.LastIndexOf('/') + 1)..] switch
    {
        "chart" => "application/vnd.openxmlformats-officedocument.drawingml.chart+xml",
        "diagramData" => "application/vnd.openxmlformats-officedocument.drawingml.diagramData+xml",
        _ => "application/vnd.ms-office.drawingml.diagramDrawing+xml",
    };

    private static Shape Drawn(Document document) =>
        document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().Single();

    private static byte[] ChartPackage() => WithParts(
        Inline(Charts.Uri, "<c:chart xmlns:c=\"http://schemas.openxmlformats.org/drawingml/2006/chart\" r:id=\"rIdChart\"/>"),
        ("rIdChart", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart", "word/charts/chart1.xml", ChartXml));

    [Fact]
    public void A_chart_is_read_with_its_cached_values()
    {
        var chart = Drawn(Load(ChartPackage())).Chart;
        Assert.NotNull(chart);
        Assert.Equal(ChartKind.Column, chart.Kind);
        Assert.Equal("Ventas", chart.Title);
        Assert.True(chart.Stacked);
        Assert.Equal(["Ene", "Feb", "Mar"], chart.Categories);
        var series = Assert.Single(chart.Series);
        Assert.Equal("2025", series.Name);
        Assert.Equal("112233", series.Color);
        Assert.Equal([4, null, 2.5], series.Values);
    }

    [Fact]
    public void A_chart_is_drawn_and_kept_byte_for_byte_and_can_be_resized()
    {
        var package = ChartPackage();
        var document = Load(package);
        var pages = PageLayout.Paginate(document);
        Assert.NotEmpty(pages[0].Items);
        Assert.Equal(DocumentXml(package), DocumentXml(Save(document)));

        var editor = new DocumentEditor(document);
        var paragraph = (Paragraph)document.Blocks[0];
        var index = paragraph.Inlines.IndexOf(paragraph.Inlines.OfType<PreservedInline>().Single());
        var resized = document.ReplaceAt(BlockPath.Top(0), paragraph with { Inlines = paragraph.Inlines.SetItem(index, ((PreservedInline)paragraph.Inlines[index]) with { Shape = Drawn(document) with { Width = Length.FromInches(3) } }) });
        var saved = Save(resized);
        Assert.Contains("cx=\"2743200\"", DocumentXml(saved), StringComparison.Ordinal);
        Assert.Contains("r:id=\"rIdChart\"", DocumentXml(saved), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(saved));
        Assert.Equal(3, Drawn(Load(saved)).Chart!.Categories.Length);
        Assert.NotNull(editor);
    }

    [Fact]
    public void Smart_art_shows_the_shapes_of_its_drawing()
    {
        const string data = "<dgm:dataModel xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"><dgm:ptLst/>"
            + "<dgm:extLst><a:ext uri=\"http://schemas.microsoft.com/office/drawing/2008/diagram\"><dsp:dataModelExt xmlns:dsp=\"http://schemas.microsoft.com/office/drawing/2008/diagram\" relId=\"rIdDrawing\" minVer=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\"/></a:ext></dgm:extLst></dgm:dataModel>";
        var package = WithParts(
            Inline(Drawings.DiagramUri, "<dgm:relIds xmlns:dgm=\"http://schemas.openxmlformats.org/drawingml/2006/diagram\" r:dm=\"rIdData\" r:lo=\"rIdData\" r:qs=\"rIdData\" r:cs=\"rIdData\"/>"),
            ("rIdData", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/diagramData", "word/diagrams/data1.xml", data),
            ("rIdDrawing", "http://schemas.microsoft.com/office/2007/relationships/diagramDrawing", "word/diagrams/drawing1.xml", DiagramDrawing));
        var document = Load(package);
        var parts = Drawn(document).Diagram;
        Assert.Equal(2, parts.Length);
        Assert.Equal(ShapeGeometry.RoundedRectangle, parts[0].Geometry);
        Assert.Equal("4F81BD", parts[0].Fill);
        Assert.Equal("Idea", parts[0].Blocks.OfType<Paragraph>().Single().PlainText);
        Assert.Equal(ShapeGeometry.Ellipse, parts[1].Geometry);
        Assert.Equal(2.5, parts[1].X.Inches, 2);
        Assert.Equal(DocumentXml(package), DocumentXml(Save(document)));

        // Su texto se ve pero no se edita aquí: no hay líneas que editar fuera del párrafo que lo ancla.
        Assert.NotEmpty(PageLayout.Paginate(document)[0].Items);
    }
}
