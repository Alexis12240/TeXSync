using System.Xml.Linq;
using TeXSync.Formats.OpenXml;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Las letras de un WordArt: sus curvados y el detalle de su relleno, su contorno y sus efectos.</summary>
public sealed class WordArtTests
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    public WordArtTests() => Headless.Start();

    private static DrawingReader Reader() => new(new Dictionary<string, string>(), (_, _) => null, (_, shape) => shape);

    [Fact]
    public void Todos_los_curvados_de_Office_tienen_sus_curvas()
    {
        foreach (var warp in Enum.GetValues<TextWarp>().Where(w => w != TextWarp.None))
        {
            var preset = DrawingWriter.Parse(DrawingWriter.Warp(new Shape(default, default, []) { Warp = warp })).Single();
            var body = new XElement(A + "sp", new XElement(A + "spPr"), new XElement(A + "txBody", new XElement(A + "bodyPr", preset)));
            var shape = Reader().Shape(body, Length.FromInches(2), Length.FromInches(1));
            Assert.Equal(warp, shape.Warp);
            Assert.True(shape.WarpCurves.Length is 1 or 2 or 3 or 4 or 6, $"{warp}: {shape.WarpCurves.Length}");
            Assert.All(shape.WarpCurves, c => Assert.All(c.Steps, s => Assert.InRange(s.Y, -0.01, 1.01)));
        }
    }

    [Theory]
    [InlineData(TextWarp.ArchUp)]
    [InlineData(TextWarp.ArchDown)]
    [InlineData(TextWarp.Wave)]
    [InlineData(TextWarp.SlantUp)]
    [InlineData(TextWarp.SlantDown)]
    public void Los_curvados_del_menu_son_los_de_Office(TextWarp warp)
    {
        var known = ShapeGeometries.Custom(PresetShapes.Custom(DrawingWriter.Parse(DrawingWriter.Warp(new Shape(default, default, []) { Warp = warp })).Single()), Length.FromInches(2), Length.FromInches(1));
        var own = ShapeOutlines.Curves(warp);
        Assert.Equal(known.Length, own.Length);
        foreach (var (a, b) in known.Zip(own))
        {
            Assert.Equal((a.Steps[0].X, a.Steps[^1].X), (b.Steps[0].X, b.Steps[^1].X), (x, y) => Math.Abs(x.Item1 - y.Item1) + Math.Abs(x.Item2 - y.Item2) < 0.01);
            Assert.Equal((a.Steps[0].Y, a.Steps[^1].Y), (b.Steps[0].Y, b.Steps[^1].Y), (x, y) => Math.Abs(x.Item1 - y.Item1) + Math.Abs(x.Item2 - y.Item2) < 0.01);
        }
    }

    [Fact]
    public void Un_curvado_conserva_sus_ajustes()
    {
        var shape = Reader().Shape(
            new XElement(A + "sp", new XElement(A + "spPr"), new XElement(A + "txBody", new XElement(A + "bodyPr", DrawingWriter.Parse("<a:prstTxWarp prst=\"textFadeUp\"><a:avLst><a:gd name=\"adj\" fmla=\"val 20000\"/></a:avLst></a:prstTxWarp>")))),
            Length.FromInches(1),
            Length.FromInches(1));
        Assert.Equal(0.2, shape.WarpCurves[0].Steps[0].X, 3);
        Assert.Contains("fmla=\"val 20000\"", DrawingWriter.Warp(shape), StringComparison.Ordinal);
    }

    private const string Effects = "xmlns:w14=\"http://schemas.microsoft.com/office/word/2010/wordml\"";

    /// <summary>Un documento con ese cuerpo.</summary>
    private static byte[] Package(string body)
    {
        var blank = Save(TeXSync.Formats.Docx.DocxFile.New(PageSetup.ForRegion("US"), "en-US"));
        var xml = DocumentXml(blank);
        var start = xml.IndexOf("<w:body>", StringComparison.Ordinal) + "<w:body>".Length;
        return WithDocumentXml(blank, string.Concat(xml.AsSpan(0, start), body, xml.AsSpan(xml.IndexOf("<w:sectPr", start, StringComparison.Ordinal))));
    }

    private static Document Styled() => Load(Package(
        "<w:p><w:r><w:rPr><w:b/><w:color w:val=\"4472C4\"/><w:sz w:val=\"144\"/>"
        + $"<w14:shadow {Effects} w14:blurRad=\"0\" w14:dist=\"127000\" w14:dir=\"0\" w14:sx=\"100000\" w14:sy=\"100000\" w14:kx=\"0\" w14:ky=\"0\" w14:algn=\"tl\"><w14:srgbClr w14:val=\"FF0000\"><w14:alpha w14:val=\"0\"/></w14:srgbClr></w14:shadow>"
        + $"<w14:textOutline {Effects} w14:w=\"25400\"><w14:solidFill><w14:srgbClr w14:val=\"00B050\"/></w14:solidFill><w14:prstDash w14:val=\"solid\"/><w14:round/></w14:textOutline>"
        + $"<w14:textFill {Effects}><w14:noFill/></w14:textFill>"
        + "</w:rPr><w:t>III</w:t></w:r></w:p>"));

    private static RunFormat Format(Document document) => document.Blocks.OfType<Paragraph>().First().Inlines.OfType<TextRun>().First().Format;

    [Fact]
    public void El_detalle_de_las_letras_se_lee_y_se_ve()
    {
        var document = Styled();
        var format = Format(document);
        Assert.Equal(("00B050", TextEffects.Shadow), (format.Outline, format.Effects));
        var look = TextPaint.Of(format, format.Color)!;
        Assert.Null(look.Fill);
        Assert.Equal((2d, 10d, "FF0000", 1d), (look.LineWidth, look.Effects!.Shadow!.Distance, look.Effects.Shadow.Color, look.Effects.Shadow.Opacity));
        Headless.Run(() =>
        {
            using var bitmap = PageImages.Draw(document);
            var colors = Enumerable.Range(0, 400).SelectMany(x => Enumerable.Range(0, 30).Select(y => PageImages.Pixel(bitmap, 0.8 + (x / 200.0), 1 + (y / 25.0)))).ToList();
            Assert.Contains(colors, c => c is { Red: < 40, Green: > 150, Blue: > 50 and < 110 });
            Assert.Contains(colors, c => c is { Red: > 200, Green: < 60, Blue: < 60 });
            Assert.DoesNotContain(colors, c => c is { Red: > 50 and < 90, Blue: > 170 });
        });
    }

    [Fact]
    public void Lo_que_se_cambia_de_las_letras_deja_el_resto_como_estaba()
    {
        var format = Format(Styled());
        var look = TextPaint.Of(format with { Outline = "7030A0" }, format.Color)!;
        Assert.Equal(("7030A0", 0.75, 10d), (look.Line, look.LineWidth, look.Effects!.Shadow!.Distance));
        Assert.Null(TextPaint.Of(format with { Outline = null }, format.Color)!.Line);
        Assert.Equal("4472C4", TextPaint.Of(new RunFormat(Color: "4472C4", Outline: "000000"), "4472C4")!.Fill);
    }

    [Fact]
    public void El_detalle_de_las_letras_pasa_a_un_texto_nuevo()
    {
        var format = Format(Styled());
        var blank = Load(Package("<w:p/>"));
        var saved = Save(blank.ReplaceBlock(0, new Paragraph(null, [new TextRun("Nuevo", format)])));
        using (var package = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(new MemoryStream(saved), false))
        {
            // Con el esquema de Word 2010, que es el que conoce estos efectos.
            var errors = new DocumentFormat.OpenXml.Validation.OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2010).Validate(package.MainDocumentPart!, TestContext.Current.CancellationToken).Select(e => e.Description).ToList();
            Assert.True(errors.Count == 0, string.Join("\n", errors));
        }

        Assert.Equal(format, Format(Load(saved)));
    }

    /// <summary>Medido en el PDF de PowerPoint: el reflejo sale de la línea base, no de donde acaban las letras que bajan de ella.</summary>
    [Fact]
    public void El_reflejo_de_las_letras_sale_de_la_linea_base()
    {
        var document = Load(Package(
            $"<w:p><w:r><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\"/><w:b/><w:color w:val=\"FF0000\"/><w:sz w:val=\"144\"/><w14:reflection {Effects} w14:blurRad=\"0\" w14:stA=\"100000\" w14:stPos=\"0\" w14:endA=\"100000\" w14:endPos=\"50000\" w14:dist=\"0\" w14:dir=\"5400000\" w14:fadeDir=\"5400000\" w14:sx=\"100000\" w14:sy=\"-100000\" w14:kx=\"0\" w14:ky=\"0\" w14:algn=\"bl\"/></w:rPr><w:t>IIIg</w:t></w:r></w:p>"));
        Headless.Run(() =>
        {
            var text = PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().First(t => t.Bounds.Width > 0);
            var baseline = (text.Origin.Y + text.Line.Baseline) / 96;
            using var bitmap = PageImages.Draw(document);
            var under = Enumerable.Range(0, 40).Select(x => PageImages.Pixel(bitmap, (text.Origin.X / 96) + (x / 100.0), baseline + 0.05)).ToList();
            Assert.Contains(under, c => c is { Red: > 200, Green: < 100 });
        });
    }

    /// <summary>También medido: el degradado de las letras va de lo más alto a lo más bajo de la fuente, no de estas letras.</summary>
    [Fact]
    public void El_degradado_de_las_letras_abarca_el_alto_de_la_fuente()
    {
        var document = Load(Package(
            $"<w:p><w:r><w:rPr><w:rFonts w:ascii=\"Calibri\" w:hAnsi=\"Calibri\"/><w:b/><w:sz w:val=\"144\"/><w14:textFill {Effects}><w14:gradFill><w14:gsLst><w14:gs w14:pos=\"0\"><w14:srgbClr w14:val=\"FF0000\"/></w14:gs><w14:gs w14:pos=\"100000\"><w14:srgbClr w14:val=\"0000FF\"/></w14:gs></w14:gsLst><w14:lin w14:ang=\"5400000\" w14:scaled=\"0\"/></w14:gradFill></w14:textFill></w:rPr><w:t>III</w:t></w:r></w:p>"));
        Headless.Run(() =>
        {
            var text = PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().First(t => t.Bounds.Width > 0);
            var baseline = (text.Origin.Y + text.Line.Baseline) / 96;
            using var bitmap = PageImages.Draw(document);
            var low = Enumerable.Range(0, 40).Select(x => PageImages.Pixel(bitmap, (text.Origin.X / 96) + (x / 100.0), baseline - 0.05)).MinBy(c => c.Green);
            Assert.InRange(low.Red, 45, 85);
        });
    }
}
