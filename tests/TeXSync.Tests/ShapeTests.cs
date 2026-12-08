using Avalonia;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Formas de dibujo: cuadros de texto, formas con texto, conectores y grupos, flotantes o en línea.</summary>
public sealed class ShapeTests
{
    private static readonly byte[] Package = TeXSync.Fidelity.CorpusGenerator.Shapes();

    public ShapeTests() => Headless.Start();

    private static List<Shape> Read(Document document) =>
        [.. document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(p => p.Shape).OfType<Shape>()];

    [Fact]
    public void Shapes_are_read_with_their_geometry_colors_and_placement()
    {
        var shapes = Read(Packages.Load(Package));

        Assert.Equal(5, shapes.Count);
        var (box, ellipse, arrow, connector, group) = (shapes[0], shapes[1], shapes[2], shapes[3], shapes[4]);
        Assert.Equal((ShapeGeometry.Rectangle, "FFFFFF", "000000", 1d), (box.Geometry, box.Fill, box.Line, box.LineWidth));
        Assert.Equal(TextWrap.Square, box.Floating!.Wrap);
        Assert.Equal("Cuadro flotante", Assert.IsType<Paragraph>(Assert.Single(box.Blocks)).PlainText);

        Assert.Equal((ShapeGeometry.Ellipse, ShapeTextAnchor.Center, "FFFFFF"), (ellipse.Geometry, ellipse.TextAnchor, ellipse.TextColor));
        Assert.Null(ellipse.Line);

        // Sin colores propios, los del estilo de la forma: relleno y contorno a media sombra, de 1 pt.
        Assert.Equal((ShapeGeometry.RightArrow, "4472C4", "223962", 1d), (arrow.Geometry, arrow.Fill, arrow.Line, arrow.LineWidth));

        Assert.Equal((ShapeGeometry.Line, "C00000", true, false), (connector.Geometry, connector.Line, connector.TailArrow, connector.HeadArrow));
        Assert.Null(connector.Fill);

        // El grupo escala a su caja el sistema de coordenadas de sus formas (el doble de grande).
        Assert.Equal(2, group.Children.Length);
        Assert.Equal(Length.FromInches(1), group.Children[1].X);
        Assert.Equal(Length.FromInches(1), group.Children[1].Width);
        Assert.Equal("FFC000", group.Children[1].Fill);
    }

    [Fact]
    public void Theme_colors_and_their_modifiers_are_resolved()
    {
        var theme = new Dictionary<string, string> { ["accent1"] = "4472C4", ["dk1"] = "000000", ["lt1"] = "FFFFFF" };
        const string Xml =
            "<w:drawing xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
            "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:wps=\"http://schemas.microsoft.com/office/word/2010/wordprocessingShape\">" +
            "<wp:inline><wp:extent cx=\"914400\" cy=\"914400\"/><wp:docPr id=\"1\" name=\"x\"/><a:graphic><a:graphicData uri=\"x\"><wps:wsp><wps:spPr>" +
            "<a:solidFill><a:schemeClr val=\"accent1\"><a:lumMod val=\"50000\"/></a:schemeClr></a:solidFill>" +
            "<a:ln><a:solidFill><a:schemeClr val=\"bg1\"><a:lumMod val=\"85000\"/></a:schemeClr></a:solidFill></a:ln></wps:spPr><wps:bodyPr/></wps:wsp>" +
            "</a:graphicData></a:graphic></wp:inline></w:drawing>";

        var shape = Shapes.Read(Xml, theme, _ => [])!;

        Assert.Equal(("203864", "D9D9D9"), (shape.Fill, shape.Line));
        Assert.Null(shape.Floating);
    }

    [Fact]
    public void Floating_shapes_are_drawn_in_place_above_the_text_and_push_it_aside()
    {
        var page = PageLayout.Paginate(Packages.Load(Package))[0];
        var shapes = page.Items.OfType<ShapePrimitive>().ToList();

        Assert.Equal(5, shapes.Count);
        Assert.All(shapes, s => Assert.True(page.Items.IndexOf(s) > page.Items.IndexOf(page.Items.OfType<TextPrimitive>().Last())));
        var box = shapes[0];
        Assert.Equal(new Rect(96, 96, 192, 48), box.Box);
        Assert.Equal(2, shapes[4].Items.OfType<ShapePrimitive>().Count());

        // El texto del primer párrafo empieza a la derecha del cuadro (ajuste cuadrado).
        var first = page.Items.OfType<TextPrimitive>().First();
        Assert.True(first.Origin.X >= box.Box.Right, $"{first.Origin.X} >= {box.Box.Right}");

        // La elipse lleva su texto en medio.
        var label = shapes[1].Items.OfType<TextPrimitive>().Single();
        Assert.Equal(shapes[1].Box.Center.Y, label.Origin.Y + (label.Line.Height / 2), 1);
    }

    [Fact]
    public void Documents_with_shapes_are_saved_unchanged()
    {
        Assert.Equal(Packages.DocumentXml(Package), Packages.DocumentXml(Packages.Save(Packages.Load(Package))));
    }
}
