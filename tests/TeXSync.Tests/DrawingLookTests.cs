using System.Xml.Linq;
using TeXSync.Formats.Docx;
using TeXSync.Formats.OpenXml;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>El aspecto de los dibujos de Office: colores con modificadores, formas predefinidas, líneas, tramas, efectos e imágenes.</summary>
public sealed class DrawingLookTests
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    public DrawingLookTests() => Headless.Start();

    /// <summary>Los colores que da PowerPoint, medidos en su PDF.</summary>
    [Theory]
    [InlineData("4472C4", "tint=50000", "C0C8E3")]
    [InlineData("4472C4", "tint=20000", "E9EBF5")]
    [InlineData("4472C4", "shade=50000", "2E528F")]
    [InlineData("4472C4", "satMod=150000", "2369E3")]
    [InlineData("4472C4", "lumMod=50000", "1F3863")]
    [InlineData("4472C4", "lumMod=60000 lumOff=40000", "8FAADC")]
    [InlineData("4472C4", "tint=65000 satMod=270000", "7A9FFF")]
    [InlineData("4472C4", "shade=45000 satMod=155000", "1346A1")]
    [InlineData("4472C4", "lumMod=110000 satMod=105000 tint=67000", "A8B7DF")]
    [InlineData("4472C4", "satMod=103000 lumMod=102000 tint=94000", "5F83CA")]
    [InlineData("4472C4", "gray", "6D6D6D")]
    [InlineData("4472C4", "inv", "F8EBB3")]
    [InlineData("D19049", "tint=50000", "E9D1C1")]
    [InlineData("000000", "tint=50000", "BBBBBB")]
    [InlineData("FFFFFF", "shade=50000", "BBBBBB")]
    public void Un_color_con_modificadores_es_el_de_Office(string color, string modifiers, string expected)
    {
        var element = new XElement(A + "srgbClr", new XAttribute("val", color), modifiers.Split(' ').Select(m => m.Split('=')).Select(m => new XElement(A + m[0], m.Length > 1 ? new XAttribute("val", m[1]) : null)));
        var read = DrawingColor.Read(element, _ => null)!.Value.Rgb;
        var (actual, wanted) = (Convert.FromHexString(read), Convert.FromHexString(expected));
        Assert.True(actual.Zip(wanted).All(p => Math.Abs(p.First - p.Second) <= 3), $"{read} en vez de {expected}");
    }

    [Theory]
    [InlineData("chevron")]
    [InlineData("cube")]
    [InlineData("cloud")]
    [InlineData("gear6")]
    [InlineData("star32")]
    [InlineData("circularArrow")]
    [InlineData("bracePair")]
    [InlineData("mathNotEqual")]
    [InlineData("round2DiagRect")]
    public void Una_forma_predefinida_tiene_su_contorno(string preset)
    {
        var geometry = PresetShapes.Custom(new XElement(A + "prstGeom", new XAttribute("prst", preset), new XElement(A + "avLst")));
        if (preset == "gear6")
        {
            // Las que no se conocen se quedan en su caja.
            Assert.Null(geometry);
            return;
        }

        var paths = ShapeGeometries.Custom(geometry!, Length.FromInches(2), Length.FromInches(1));
        Assert.NotEmpty(paths);
        Assert.All(paths.SelectMany(p => p.Steps), s => Assert.True(double.IsFinite(s.X) && double.IsFinite(s.Y) && s.X is > -1 and < 2 && s.Y is > -1 and < 2));
    }

    /// <summary>Todas las formas de la tabla se analizan, con sus ajustes normales, en una caja ancha y en una alta.</summary>
    [Fact]
    public void Todas_las_formas_predefinidas_se_pueden_trazar()
    {
        Assert.True(PresetShapes.Names.Count() > 150);
        foreach (var preset in PresetShapes.Names)
        {
            var geometry = PresetShapes.Custom(new XElement(A + "prstGeom", new XAttribute("prst", preset)))!;
            foreach (var (w, h) in new[] { (3.0, 1.0), (1.0, 3.0) })
            {
                var paths = ShapeGeometries.Custom(geometry, Length.FromInches(w), Length.FromInches(h));
                Assert.True(paths.Length > 0 && paths.All(p => p.Steps.Length > 1 && p.Steps.All(s => double.IsFinite(s.X) && double.IsFinite(s.Y))), preset);
                var text = ShapeGeometries.Text(geometry, Length.FromInches(w), Length.FromInches(h));
                Assert.True(text is null or { Left: >= -2, Top: >= -2, Right: <= 3, Bottom: <= 3 }, $"{preset}: {text}");
            }
        }
    }

    private static Shape Rich() => new(Length.FromInches(2), Length.FromInches(1), [])
    {
        Geometry = ShapeGeometry.RoundedRectangle,
        Corner = 0.3,
        Fill = "4472C4",
        FillOpacity = 0.5,
        Line = "203864",
        LineWidth = 3,
        LineOpacity = 0.75,
        Dash = LineDash.DashDot,
        LineBands = [0.6, 0.2, 0.2],
        RoundJoin = false,
        Effects = new ShapeEffects
        {
            Shadow = new ShapeShadow("000000", 0.4, 4, 3, 45) { ScaleY = 0.5, SkewX = 20, AnchorX = 0, AnchorY = 1, Turns = false },
            Reflection = new ShapeReflection(0.5, 0, 0, 0.35, 2, 1),
            Glow = new ShapeGlow("FF0000", 0.6, 5),
            Bevel = new ShapeBevel(6, 6, BevelProfile.Relaxed),
        },
        Floating = new(AnchorFrame.Page, Length.FromInches(1), PositionAlignment.None, AnchorFrame.Page, Length.FromInches(1), PositionAlignment.None, TextWrap.InFrontOfText),
    };

    private static Document Saved(params Inline[] inlines)
    {
        var document = DocxFile.New(PageSetup.ForRegion("US"), "en-US");
        document = document with { Blocks = [new Paragraph(null, [.. inlines])] };
        using var file = new MemoryStream();
        DocxFile.Save(document, file);
        file.Position = 0;
        return DocxFile.Load(file);
    }

    [Fact]
    public void El_aspecto_de_una_forma_nueva_sobrevive_a_guardar_y_abrir()
    {
        var before = Rich();
        var after = Saved(new PreservedInline("r:drawing", string.Empty) { Shape = before }).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Single(i => i.Shape is not null).Shape!;
        Assert.Equal(before.Corner, after.Corner, 4);
        Assert.Equal(before.FillOpacity, after.FillOpacity, 4);
        Assert.Equal(before.LineOpacity, after.LineOpacity, 4);
        Assert.Equal(before.Dash, after.Dash);
        Assert.Equal(before.LineBands, after.LineBands);
        Assert.False(after.RoundJoin);
        Assert.Equal(before.Effects, after.Effects);
    }

    [Fact]
    public void Tramas_degradados_y_puntas_sobreviven_a_guardar_y_abrir()
    {
        var pattern = Rich() with { Pattern = new ShapePattern(0xFF80808080808080, "FF0000", "FFFFFF"), Effects = null };
        var gradient = Rich() with { Fill = "FF0000", FillOpacity = 1, Effects = null, Gradient = new ShapeGradient([new(0, "FF0000", 0.5), new(1, "0000FF")]) { Path = GradientPath.Rectangle, FocusX = 1, FocusY = 0 } };
        var line = Rich() with { Geometry = ShapeGeometry.Line, Fill = null, Effects = null, LineBands = [], TailArrow = true, TailEnd = new LineEnd(LineEndKind.Stealth, 3, 1) };
        var read = Saved([.. new[] { pattern, gradient, line }.Select(s => new PreservedInline("r:drawing", string.Empty) { Shape = s })])
            .Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape!).ToList();
        Assert.Equal(pattern.Pattern, read[0].Pattern);
        Assert.Equal(GradientPath.Rectangle, read[1].Gradient!.Path);
        Assert.Equal((1, 0), (read[1].Gradient!.FocusX, read[1].Gradient!.FocusY));
        Assert.Equal(0.5, read[1].Gradient!.Stops[0].Opacity);
        Assert.Equal(line.TailEnd, read[2].TailEnd);
        Assert.False(read[2].HeadArrow);
    }

    /// <summary>El color de la página en un punto, en pulgadas.</summary>
    private static (int Red, int Green, int Blue) At(Shape shape, double x, double y)
    {
        var document = DocxFile.New(PageSetup.ForRegion("US"), "en-US");
        document = document with { Blocks = [new Paragraph(null, [new PreservedInline("r:drawing", string.Empty) { Shape = shape }])] };
        using var bitmap = PageImages.Draw(document);
        return PageImages.Pixel(bitmap, x, y);
    }

    private static Shape Plain => Rich() with { Geometry = ShapeGeometry.Rectangle, Fill = "FF0000", FillOpacity = 1, Line = null, LineBands = [], Effects = null };

    [Fact]
    public void La_sombra_cae_fuera_de_la_forma()
    {
        var shape = Plain with { Effects = new ShapeEffects { Shadow = new ShapeShadow("000000", 1, 0, 14.4, 0) } };
        Assert.Equal((255, 255, 255), At(Plain, 3.1, 1.5));
        Assert.Equal((0, 0, 0), At(shape, 3.1, 1.5));
        Assert.Equal((255, 0, 0), At(shape, 2, 1.5));
    }

    [Fact]
    public void Los_bordes_suaves_encogen_la_forma()
    {
        var shape = Plain with { Effects = new ShapeEffects { SoftEdge = 14.4 } };
        Assert.True(At(shape, 1.02, 1.5).Green > 240);
        Assert.Equal((255, 0, 0), At(shape, 2, 1.5));
    }

    [Fact]
    public void Dos_colores_se_mezclan_en_luz_lineal()
    {
        // En el centro de un degradado de negro a blanco Office pinta B9B9B9, no 808080.
        var shape = Plain with { Gradient = new ShapeGradient([new(0, "000000"), new(1, "FFFFFF")]) };
        Assert.InRange(At(shape, 2, 1.5).Red, 0xB4, 0xC0);
    }

    [Fact]
    public void El_degradado_en_rectangulos_parte_de_su_foco()
    {
        var shape = Plain with { Gradient = new ShapeGradient([new(0, "FF0000"), new(0.5, "00FF00"), new(1, "0000FF")]) { Path = GradientPath.Rectangle, FocusX = 1, FocusY = 1 } };
        Assert.True(At(shape, 2.97, 1.97).Red > 230);
        Assert.True(At(shape, 1.03, 1.9).Blue > 230);
        Assert.True(At(shape, 2.9, 1.03).Blue > 230);
    }

    [Fact]
    public void Las_correcciones_de_color_se_ven_en_la_imagen()
    {
        var look = new PictureLook { Duotone = ("000000", "4472C4") };
        using var source = PageImages.Solid("FFFFFF");
        using var tinted = PictureColors.Correct(source, look);
        Assert.Equal((0x44, 0x72, 0xC4), PageImages.Pixel(tinted, 0, 0));
        using var red = PageImages.Solid("FF0000");
        using var brighter = PictureColors.Correct(red, new PictureLook { Brightness = 0.4 });
        Assert.Equal((255, 0x66, 0x66), PageImages.Pixel(brighter, 0, 0));
    }
}
