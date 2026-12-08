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

    [Fact]
    public void Moved_and_rewrapped_shapes_keep_everything_else()
    {
        var document = Packages.Load(Package);
        var edited = document with
        {
            Blocks = [.. document.Blocks.Select(block => block is Paragraph paragraph
                ? paragraph with { Inlines = [.. paragraph.Inlines.Select(Edit)] }
                : block)],
        };

        var saved = Packages.Save(edited);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        var xml = Packages.DocumentXml(saved);
        // Las formas editadas pierden su copia VML; la que no cambia (la flecha) la conserva.
        Assert.Equal(Packages.DocumentXml(Package).Split("<mc:Fallback>").Length - 3, xml.Split("<mc:Fallback>").Length);
        var shapes = Read(Packages.Load(saved));

        Assert.Equal(Length.FromInches(3), shapes[0].Floating!.OffsetX);
        Assert.Equal(Length.FromInches(2.5), shapes[0].Width);
        Assert.Equal(TextWrap.TopAndBottom, shapes[1].Floating!.Wrap);
        Assert.Null(shapes[4].Floating);
        Assert.Equal(2, shapes[4].Children.Length);
        Assert.Equal("Cuadro flotante", Assert.IsType<Paragraph>(Assert.Single(shapes[0].Blocks)).PlainText);
        Assert.Equal(shapes[2], Read(document)[2]);

        Inline Edit(Inline inline)
        {
            var all = Read(document);
            return inline is PreservedInline { Shape: { } shape } preserved
                ? preserved with
                {
                    Shape = all.IndexOf(shape) switch
                    {
                        0 => shape with { Width = Length.FromInches(2.5), Floating = shape.Floating! with { OffsetX = Length.FromInches(3) } },
                        1 => shape with { Floating = shape.Floating! with { Wrap = TextWrap.TopAndBottom } },
                        4 => shape with { Floating = null },
                        _ => shape,
                    },
                }
                : inline;
        }
    }

    [Fact]
    public void Shapes_are_selected_dragged_rewrapped_and_arranged_like_images()
    {
        var editor = new DocumentEditor(Packages.Load(Package));
        var box = editor.Pages[0].Items.OfType<ShapePrimitive>().First();

        Assert.Equal(ImageHandle.Body, editor.Press(0, box.Box.Center, extend: false));
        Assert.IsType<PreservedInline>(editor.CurrentDrawing);
        editor.Drag(0, box.Box.Center + new Vector(48, 24));
        editor.Release();
        var before = Read(Packages.Load(Package))[0].Floating!;
        Assert.Equal(Length.FromInches(0.5), editor.CurrentPlacement!.OffsetX!.Value - (before.OffsetX ?? default));
        Assert.Equal(Length.FromInches(0.25), editor.CurrentPlacement!.OffsetY!.Value - (before.OffsetY ?? default));

        // Una esquina de una forma cambia ancho y alto por separado.
        var moved = editor.SelectedImageBox(0)!.Value;
        editor.Press(0, moved.BottomRight, extend: false);
        editor.Drag(0, moved.BottomRight + new Vector(96, 0));
        editor.Release();
        var shape = Assert.IsType<PreservedInline>(editor.CurrentDrawing).Shape!;
        Assert.Equal((Length.FromInches(3), Length.FromInches(0.5)), (shape.Width, shape.Height));

        editor.WrapDrawing(TextWrap.InFrontOfText);
        editor.Arrange(Arrangement.SendToBack);
        var orders = Read(editor.Document).Where(s => s.Floating is not null).Select(s => s.Floating!.Order).ToList();
        Assert.Equal(orders.Min(), editor.CurrentPlacement!.Order);

        var saved = Packages.Save(editor.Document);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        var reloaded = Read(Packages.Load(saved))[0];
        Assert.Equal((TextWrap.InFrontOfText, Length.FromInches(3)), (reloaded.Floating!.Wrap, reloaded.Width));
        Assert.Equal("Cuadro flotante", Assert.IsType<Paragraph>(Assert.Single(reloaded.Blocks)).PlainText);
    }
}
