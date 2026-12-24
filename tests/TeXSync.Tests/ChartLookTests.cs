using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Formats.Docx;
using TeXSync.Formats.OpenXml;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Los gráficos se ven con las letras, los ejes, los colores y la escala de Office, también los de 2016.</summary>
public sealed class ChartLookTests
{
    private const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string C = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private const string Cx = "http://schemas.microsoft.com/office/drawing/2014/chartex";

    private static readonly ImmutableDictionary<string, string> Theme = ImmutableDictionary<string, string>.Empty
        .Add("accent1", "4472C4").Add("accent2", "ED7D31").Add("tx1", "000000").Add("dk1", "000000").Add("lt1", "FFFFFF");

    public ChartLookTests() => Headless.Start();

    private static string Series(int index, string name, params double[] values) =>
        $"<c:ser><c:idx val=\"{index}\"/><c:order val=\"{index}\"/><c:tx><c:v>{name}</c:v></c:tx><c:cat><c:strLit><c:ptCount val=\"{values.Length}\"/>"
        + string.Concat(values.Select((_, i) => $"<c:pt idx=\"{i}\"><c:v>C{i + 1}</c:v></c:pt>")) + $"</c:strLit></c:cat><c:val><c:numLit><c:formatCode>0.0</c:formatCode><c:ptCount val=\"{values.Length}\"/>"
        + string.Concat(values.Select((v, i) => string.Create(CultureInfo.InvariantCulture, $"<c:pt idx=\"{i}\"><c:v>{v}</c:v></c:pt>"))) + "</c:numLit></c:val></c:ser>";

    private static Chart Read(string plot, string rest = "") => Charts.Read(
        Encoding.UTF8.GetBytes($"<c:chartSpace xmlns:c=\"{C}\" xmlns:a=\"{A}\"><c:chart><c:autoTitleDeleted val=\"1\"/><c:plotArea><c:layout/>{plot}</c:plotArea>{rest}</c:chart></c:chartSpace>"), Theme, new DrawingStyles(null))!;

    private static Chart Extended(string layout, string data, string series = "", string axes = "") => ExtendedCharts.Read(
        Encoding.UTF8.GetBytes(ExtendedXml(layout, data, series, axes)), Theme, new DrawingStyles(null), false)!;

    private static string ExtendedXml(string layout, string data, string series = "", string axes = "") =>
        $"<cx:chartSpace xmlns:cx=\"{Cx}\" xmlns:a=\"{A}\"><cx:chartData><cx:data id=\"0\">{data}</cx:data></cx:chartData><cx:chart><cx:plotArea><cx:plotAreaRegion>"
        + $"<cx:series layoutId=\"{layout}\"><cx:dataId val=\"0\"/>{series}</cx:series></cx:plotAreaRegion>{axes}</cx:plotArea></cx:chart></cx:chartSpace>";

    private static string Numbers(string type, params double[] values) =>
        $"<cx:numDim type=\"{type}\"><cx:lvl ptCount=\"{values.Length}\">" + string.Concat(values.Select((v, i) => string.Create(CultureInfo.InvariantCulture, $"<cx:pt idx=\"{i}\">{v}</cx:pt>"))) + "</cx:lvl></cx:numDim>";

    private static string Names(params string[][] levels) =>
        "<cx:strDim type=\"cat\">" + string.Concat(levels.Select(l => $"<cx:lvl ptCount=\"{l.Length}\">" + string.Concat(l.Select((v, i) => $"<cx:pt idx=\"{i}\">{v}</cx:pt>")) + "</cx:lvl>")) + "</cx:strDim>";

    /// <summary>El gráfico dibujado a 96 ppp en una caja de 400 × 300.</summary>
    private static RenderTargetBitmap Drawn(Chart chart)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(400, 300), new Vector(96, 96));
        using var context = bitmap.CreateDrawingContext();
        context.FillRectangle(Brushes.White, new Rect(0, 0, 400, 300));
        new ChartPrimitive(chart, new Rect(0, 0, 400, 300)).Draw(context);
        return bitmap;
    }

    private static int Count(Bitmap bitmap, (int, int, int) color) =>
        Enumerable.Range(0, 75).Sum(y => Enumerable.Range(0, 100).Count(x => PageImages.Pixel(bitmap, x * 4 / 96.0, y * 4 / 96.0) == color));

    [Theory]
    [InlineData(37261, "m/d/yyyy", "1/5/2002")]
    [InlineData(0.256, "0%", "26%")]
    [InlineData(1234.5, "#,##0.00", "1,234.50")]
    [InlineData(-3, "0;(0)", "(3)")]
    [InlineData(1500000, "0.0,,\"M\"", "1.5M")]
    [InlineData(0.1 + 0.2, "General", "0.3")]
    public void Un_numero_se_escribe_con_su_formato_de_celda(double value, string code, string expected) =>
        Assert.Equal(expected, CellFormat.Format(value, code, CultureInfo.InvariantCulture));

    [Theory]
    [InlineData(0, 4.5, 10, 0, 5, 0.5)]
    [InlineData(0, 90, 10, 0, 100, 10)]
    [InlineData(0, 5, 10, 0, 6, 1)]
    [InlineData(-3, 4, 10, -4, 5, 1)]
    public void La_escala_deja_aire_y_avanza_de_uno_dos_o_cinco(double min, double max, int most, double low, double high, double step)
    {
        var scale = ChartScale.For(min, max, most, new ChartAxis());
        Assert.Equal((low, high, step), (scale.Low, scale.High, scale.Step));
    }

    [Fact]
    public void Se_leen_la_letra_los_ejes_y_los_colores()
    {
        var chart = Read(
            $"<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>{Series(0, "Uno", 1, 2)}<c:gapWidth val=\"80\"/><c:overlap val=\"-20\"/></c:barChart>"
            + "<c:catAx><c:axId val=\"1\"/><c:delete val=\"1\"/></c:catAx><c:valAx><c:axId val=\"2\"/><c:scaling><c:max val=\"8\"/><c:min val=\"2\"/></c:scaling><c:majorGridlines/><c:numFmt formatCode=\"0%\" sourceLinked=\"0\"/>"
            + "<c:txPr><a:bodyPr/><a:p><a:pPr><a:defRPr sz=\"1200\" b=\"1\"/></a:pPr></a:p></c:txPr><c:majorUnit val=\"3\"/></c:valAx>",
            "<c:legend><c:legendPos val=\"t\"/></c:legend>");
        var look = chart.Look!;
        Assert.Equal((0.8, -0.2), (look.Gap, look.Overlap));
        Assert.True(look.Categories.Deleted);
        Assert.Equal((2d, 8d, 3d), (look.Values.Min, look.Values.Max, look.Values.Step));
        Assert.Equal("0%", look.Values.Format);
        Assert.Equal((12d, true), (look.Values.Text.Size, look.Values.Text.Bold));
        Assert.NotNull(look.Values.Grid);
        Assert.Equal(ChartSide.Top, look.Legend);
    }

    [Fact]
    public void Un_grafico_combinado_lleva_sus_lineas_y_su_segundo_eje()
    {
        var chart = Read(
            $"<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>{Series(0, "Uno", 1, 2)}<c:axId val=\"1\"/><c:axId val=\"2\"/></c:barChart><c:lineChart><c:grouping val=\"standard\"/>{Series(1, "Dos", 100, 300)}<c:axId val=\"3\"/><c:axId val=\"4\"/></c:lineChart>"
            + "<c:catAx><c:axId val=\"1\"/><c:crossAx val=\"2\"/></c:catAx><c:valAx><c:axId val=\"2\"/><c:crossAx val=\"1\"/></c:valAx><c:catAx><c:axId val=\"3\"/><c:delete val=\"1\"/><c:crossAx val=\"4\"/></c:catAx><c:valAx><c:axId val=\"4\"/><c:crossAx val=\"3\"/><c:crosses val=\"max\"/></c:valAx>");
        Assert.Equal(2, chart.Series.Length);
        Assert.Equal(ChartKind.Line, chart.Look!.Series[1].Kind);
        Assert.True(chart.Look.Series[1].Secondary);
        Assert.NotNull(chart.Look.SecondValues);
    }

    [Fact]
    public void Las_barras_se_dibujan_con_su_color_y_su_alto() => Headless.Run(() =>
    {
        using var bitmap = Drawn(Read($"<c:barChart><c:barDir val=\"col\"/><c:grouping val=\"clustered\"/>{Series(0, "Uno", 1, 4)}</c:barChart><c:catAx/><c:valAx/>"));
        var counts = Count(bitmap, (0x44, 0x72, 0xC4));
        Assert.True(counts is > 500 and < 4000, counts.ToString(CultureInfo.InvariantCulture));
    });

    [Theory]
    [InlineData("<c:radarChart><c:radarStyle val=\"marker\"/>{0}</c:radarChart><c:catAx/><c:valAx/>")]
    [InlineData("<c:areaChart><c:grouping val=\"percentStacked\"/>{0}</c:areaChart><c:catAx/><c:valAx/>")]
    [InlineData("<c:pieChart>{0}</c:pieChart>")]
    [InlineData("<c:pie3DChart>{0}</c:pie3DChart>")]
    [InlineData("<c:doughnutChart>{0}<c:holeSize val=\"60\"/></c:doughnutChart>")]
    [InlineData("<c:stockChart>{0}<c:hiLowLines/></c:stockChart><c:catAx/><c:valAx/>")]
    [InlineData("<c:bar3DChart><c:barDir val=\"bar\"/>{0}</c:bar3DChart><c:catAx/><c:valAx/>")]
    public void Cada_clase_de_grafico_se_dibuja(string plot) => Headless.Run(() =>
    {
        ArgumentNullException.ThrowIfNull(plot);
        using var bitmap = Drawn(Read(plot.Replace("{0}", Series(0, "Uno", 3, 1, 2, 5) + Series(1, "Dos", 1, 2, 4, 2), StringComparison.Ordinal), "<c:legend/>"));
        Assert.True(Count(bitmap, (255, 255, 255)) < 7500);
    });

    [Fact]
    public void Los_intervalos_de_un_histograma_se_cuentan_como_en_office()
    {
        var chart = Extended("clusteredColumn", Numbers("val", 1, 2, 2, 3, 7, 9, 10), "<cx:layoutPr><cx:binning intervalClosed=\"r\"><cx:binSize val=\"3\"/></cx:binning></cx:layoutPr>");
        Assert.Equal(ChartVariant.Histogram, chart.Look!.Variant);
        Assert.Equal(["[1, 4]", "(4, 7]", "(7, 10]"], chart.Categories);
        Assert.Equal([4, 1, 2], chart.Series[0].Values);
    }

    [Fact]
    public void Un_pareto_ordena_sus_grupos_y_acumula()
    {
        var chart = ExtendedCharts.Read(
            Encoding.UTF8.GetBytes(ExtendedXml("clusteredColumn", Names(["a", "b", "a"]) + Numbers("val", 1, 6, 1), "<cx:layoutPr><cx:aggregation/></cx:layoutPr>").Replace("</cx:plotAreaRegion>", "<cx:series layoutId=\"paretoLine\" ownerIdx=\"0\"/></cx:plotAreaRegion>", StringComparison.Ordinal)), Theme, null, false)!;
        Assert.Equal(["b", "a"], chart.Categories);
        Assert.Equal([6, 2], chart.Series[0].Values);
        Assert.Equal([0.75, 1], chart.Series[1].Values);
    }

    [Fact]
    public void Un_grafico_jerarquico_agrupa_sus_niveles()
    {
        var chart = Extended("sunburst", Names(["x", "y", "z"], ["A", "B", "A"]) + Numbers("size", 1, 5, 2));
        Assert.Equal([("B", 5d), ("A", 3d)], chart.Look!.Branches.Select(b => (b.Name, b.Value)));
        Assert.Equal(["z", "x"], chart.Look.Branches[1].Parts.Select(p => p.Name));
    }

    [Theory]
    [InlineData("waterfall")]
    [InlineData("funnel")]
    [InlineData("treemap")]
    [InlineData("sunburst")]
    [InlineData("boxWhisker")]
    [InlineData("clusteredColumn")]
    public void Los_graficos_de_2016_se_dibujan(string layout) => Headless.Run(() =>
    {
        var type = layout is "treemap" or "sunburst" ? "size" : "val";
        using var bitmap = Drawn(Extended(layout, Names(layout == "boxWhisker" ? ["x", "x", "x", "x"] : ["x", "y", "z", "w"], ["A", "A", "B", "B"]) + Numbers(type, 4, 5, 2, 3)));
        var blue = Count(bitmap, (0x44, 0x72, 0xC4));
        Assert.True(blue > 100, blue.ToString(CultureInfo.InvariantCulture));
    });

    /// <summary>Un documento con un gráfico de 2016 y su imagen de reserva, como lo escribe Word.</summary>
    private static byte[] Package(string layout)
    {
        var blank = Save(DocxFile.New(PageSetup.ForRegion("US"), "en-US"));
        var xml = DocumentXml(blank);
        string Inline(string graphic) => "<w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"><wp:extent cx=\"3657600\" cy=\"2743200\"/><wp:docPr id=\"3\" name=\"Gráfico 3\"/><wp:cNvGraphicFramePr/>" + graphic + "</wp:inline></w:drawing>";
        var choice = Inline($"<a:graphic><a:graphicData uri=\"{Cx}\"><cx:chart r:id=\"rIdCx\"/></a:graphicData></a:graphic>");
        var fallback = Inline("<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:pic xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><pic:nvPicPr><pic:cNvPr id=\"3\" name=\"Gráfico 3\"/><pic:cNvPicPr/></pic:nvPicPr>"
            + "<pic:blipFill><a:blip r:embed=\"rIdPic\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill><pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"3657600\" cy=\"2743200\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic></a:graphicData></a:graphic>");
        var body = "<w:p><w:r><mc:AlternateContent><mc:Choice Requires=\"cx1\">" + choice + "</mc:Choice><mc:Fallback>" + fallback + "</mc:Fallback></mc:AlternateContent></w:r></w:p>";
        var start = xml.IndexOf("<w:body>", StringComparison.Ordinal) + "<w:body>".Length;
        var package = WithDocumentXml(blank, "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" "
            + $"xmlns:a=\"{A}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" xmlns:mc=\"http://schemas.openxmlformats.org/markup-compatibility/2006\" xmlns:cx=\"{Cx}\" xmlns:cx1=\"http://schemas.microsoft.com/office/drawing/2015/9/8/chartex\"><w:body>"
            + body + xml[xml.IndexOf("<w:sectPr", start, StringComparison.Ordinal)..]);
        using var output = new MemoryStream();
        output.Write(package);
        using (var zip = new ZipArchive(output, ZipArchiveMode.Update, leaveOpen: true))
        {
            Change(zip, "word/_rels/document.xml.rels", "</Relationships>", "<Relationship Id=\"rIdCx\" Type=\"http://schemas.microsoft.com/office/2014/relationships/chartEx\" Target=\"charts/chartEx1.xml\"/><Relationship Id=\"rIdPic\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/reserva.png\"/>");
            Change(zip, "[Content_Types].xml", "</Types>", "<Default Extension=\"png\" ContentType=\"image/png\"/><Override PartName=\"/word/charts/chartEx1.xml\" ContentType=\"application/vnd.ms-office.chartex+xml\"/>");
            using (var part = zip.CreateEntry("word/charts/chartEx1.xml").Open())
            {
                part.Write(Encoding.UTF8.GetBytes(ExtendedXml(layout, Names(["a", "b"]) + Numbers("val", 3, -1))));
            }

            using var picture = zip.CreateEntry("word/media/reserva.png").Open();
            picture.Write(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        }

        return output.ToArray();
    }

    private static void Change(ZipArchive zip, string name, string before, string added)
    {
        var entry = zip.GetEntry(name)!;
        string text;
        using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
        {
            text = reader.ReadToEnd();
        }

        entry.Delete();
        using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
        writer.Write(text.Replace(before, added + before, StringComparison.Ordinal));
    }

    private static PreservedInline Only(Document document) =>
        document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Single(i => i.Shape is not null);

    [Fact]
    public void Un_grafico_de_2016_ocupa_su_sitio_y_se_guarda_entero()
    {
        var package = Package("waterfall");
        var document = Load(package);
        var shape = Only(document).Shape!;
        Assert.Equal(ChartVariant.Waterfall, shape.Chart!.Look!.Variant);
        Assert.Equal((Length.FromInches(4), Length.FromInches(3)), (shape.Width, shape.Height));
        Assert.Equal(DocumentXml(package), DocumentXml(Save(document)));

        // Con otro tamaño siguen el gráfico, su parte y su imagen de reserva.
        var paragraph = document.Blocks.OfType<Paragraph>().First();
        var changed = paragraph with { Inlines = [.. paragraph.Inlines.Select(i => i is PreservedInline p ? p with { Shape = p.Shape! with { Width = Length.FromInches(5) } } : i)] };
        var saved = Save(document.ReplaceAt(BlockPath.Top(0), changed));
        var again = Only(Load(saved)).Shape!;
        Assert.Equal(Length.FromInches(5), again.Width);
        Assert.Equal(ChartVariant.Waterfall, again.Chart!.Look!.Variant);
        Assert.Contains("rIdPic", DocumentXml(saved), StringComparison.Ordinal);
        using var zip = new ZipArchive(new MemoryStream(saved));
        Assert.NotNull(zip.GetEntry("word/charts/chartEx1.xml"));
    }

    [Fact]
    public void De_una_clase_que_no_se_dibuja_se_ve_la_imagen_de_reserva()
    {
        var package = Package("regionMap");
        var document = Load(package);
        var shape = Only(document).Shape!;
        Assert.Null(shape.Chart);
        Assert.Equal("word/media/reserva.png", shape.Picture);
        Assert.Equal(DocumentXml(package), DocumentXml(Save(document)));
    }
}
