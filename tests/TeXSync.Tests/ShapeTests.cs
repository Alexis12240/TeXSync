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

        // Sin colores propios, los del estilo de la forma: relleno y contorno a media sombra (en luz, como Office: 2F528F), de 1 pt.
        Assert.Equal((ShapeGeometry.RightArrow, "4472C4", "2F528F", 1d), (arrow.Geometry, arrow.Fill, arrow.Line, arrow.LineWidth));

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

        var shape = Shapes.Read(Xml, theme, _ => ([], null), (_, _) => null)!;

        Assert.Equal(("203864", "D9D9D9"), (shape.Fill, shape.Line));
        Assert.Null(shape.Floating);
    }

    [Fact]
    public void Floating_shapes_are_drawn_in_place_above_the_text_and_push_it_aside()
    {
        var document = Packages.Load(Package);
        var page = PageLayout.Paginate(document)[0];
        var shapes = page.Items.OfType<ShapePrimitive>().ToList();

        Assert.Equal(5, shapes.Count);
        Assert.All(shapes, s => Assert.True(page.Items.IndexOf(s) > page.Items.IndexOf(page.Items.OfType<TextPrimitive>().Last())));
        var box = shapes[0];
        Assert.Equal(new Rect(96, 96, 192, 48), box.Box);
        Assert.Equal(2, shapes[4].Items.OfType<ShapePrimitive>().Count());

        // El texto del primer párrafo empieza a la derecha del cuadro (ajuste cuadrado).
        var first = page.Items.OfType<TextPrimitive>().First();
        Assert.True(first.Origin.X >= box.Box.Right, $"{first.Origin.X} >= {box.Box.Right}");

        // La elipse lleva su texto en medio, con el espacio que deja debajo: el del párrafo y el de su interlineado.
        var label = shapes[1].Items.OfType<TextPrimitive>().Single();
        var style = document.Styles.DefaultParagraph;
        var below = (label.Line.Height * (style.LineSpacing - 1)) + (style.SpaceAfter * 96 / 72);
        Assert.Equal(shapes[1].Box.Center.Y, label.Origin.Y + ((label.Line.Height + below) / 2), 1.0);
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
        // Las formas editadas rehacen su copia VML con los cambios; la que no cambia (la flecha) conserva la suya.
        Assert.Equal(Packages.DocumentXml(Package).Split("<mc:Fallback>").Length, xml.Split("<mc:Fallback>").Length);
        Assert.Contains("margin-left:216pt;", xml, StringComparison.Ordinal);
        Assert.Contains("width:180pt;", xml, StringComparison.Ordinal);
        Assert.Contains("<w10:wrap type=\"topAndBottom\"/>", xml, StringComparison.Ordinal);
        Assert.Contains("<v:textbox", xml, StringComparison.Ordinal);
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

        // Un cuadro de texto se agarra por el borde; dentro se escribe.
        var border = new Point(box.Box.Left + 2, box.Box.Center.Y);
        Assert.Equal(ImageHandle.Body, editor.Press(0, border, extend: false));
        Assert.IsType<PreservedInline>(editor.CurrentDrawing);
        editor.Drag(0, border + new Vector(48, 24));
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

    /// <summary>Sustituye las formas de los párrafos con <paramref name="change"/> (por su orden en el documento).</summary>
    private static Document EditShapes(Document document, Func<int, PreservedInline, IEnumerable<Inline>> change)
    {
        var index = 0;
        return document with
        {
            Blocks = [.. document.Blocks.Select(block => block is Paragraph paragraph
                ? paragraph with { Inlines = [.. paragraph.Inlines.SelectMany(i => i is PreservedInline { Shape: not null } p ? change(index++, p) : [i])] }
                : block)],
        };
    }

    [Fact]
    public void Text_edited_inside_a_text_box_is_saved_and_the_rest_is_kept()
    {
        var document = Packages.Load(Package);
        var edited = EditShapes(document, (i, p) =>
        [
            i == 0
                ? p with { Shape = p.Shape! with { Blocks = [((Paragraph)p.Shape.Blocks[0]).ReplaceInline(0, new TextRun("Texto nuevo"))] } }
                : p,
        ]);

        var saved = Packages.Save(edited);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        var shapes = Read(Packages.Load(saved));
        Assert.Equal("Texto nuevo", shapes[0].Blocks[0].PlainText);
        Assert.Equal("Elipse", shapes[1].Blocks[0].PlainText);
        Assert.Equal(Read(document)[0].Floating, shapes[0].Floating);
    }

    [Fact]
    public void Shapes_grouped_and_ungrouped_in_the_model_are_saved_as_new_drawings()
    {
        var document = Packages.Load(Package);
        var shapes = Read(document);
        var (box, ellipse) = (shapes[0], shapes[1]);
        var group = new Shape(Length.FromInches(4), Length.FromInches(2), [])
        {
            Floating = box.Floating,
            Children =
            [
                box with { Floating = null, X = default, Y = default },
                ellipse with { Floating = null, X = Length.FromInches(2), Y = Length.FromInches(1), Blocks = [new Paragraph(null, [new TextRun("Dentro")])] },
            ],
        };
        var edited = EditShapes(document, (i, p) => i switch
        {
            0 => [new PreservedInline("r:drawing", "") { Shape = group }],
            1 => [],
            4 => shapes[4].Children.Select(c => (Inline)new PreservedInline("r:drawing", "") { Shape = c with { Floating = shapes[4].Floating, X = default, Y = default } }),
            _ => [p],
        });

        var saved = Packages.Save(edited);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        var reloaded = Read(Packages.Load(saved));

        Assert.Equal(5, reloaded.Count); // El grupo nuevo, flecha, conector y las dos formas del grupo deshecho.
        var made = reloaded[0];
        Assert.Equal((2, Length.FromInches(4)), (made.Children.Length, made.Width));
        Assert.Equal("Cuadro flotante", made.Children[0].Blocks[0].PlainText);
        Assert.Equal("Dentro", made.Children[1].Blocks[0].PlainText);
        Assert.Equal((Length.FromInches(2), Length.FromInches(1)), (made.Children[1].X, made.Children[1].Y));
        Assert.Equal(ShapeGeometry.Ellipse, made.Children[1].Geometry);
        Assert.Equal(shapes[4].Children[1].Fill, reloaded[4].Fill);
        Assert.Empty(reloaded[3].Children);
    }

    [Fact]
    public void Typing_inside_a_text_box_edits_its_own_paragraphs()
    {
        var editor = new DocumentEditor(Packages.Load(Package));
        var box = editor.Pages[0].Items.OfType<ShapePrimitive>().First();
        var line = box.Lines().Single();

        // Un clic sobre el texto pone el cursor dentro; en el borde, selecciona la forma.
        Assert.Null(editor.Press(0, new Point(line.Bounds.Right - 1, line.Bounds.Center.Y), extend: false));
        Assert.Null(editor.CurrentDrawing);
        Assert.Equal(ImageHandle.Body, editor.HandleAt(0, new Point(box.Box.Left + 1, box.Box.Center.Y)));

        editor.MoveToLineEdge(end: true, extend: false);
        editor.Type(" editado");
        editor.Enter();
        editor.Type("Segunda línea");
        editor.MoveVertical(-1, extend: false);
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.Type("¡");

        var shape = Read(editor.Document)[0];
        Assert.Equal(["¡Cuadro flotante editado", "Segunda línea"], shape.Blocks.Select(b => b.PlainText));
        Assert.Equal(2, editor.Pages[0].Items.OfType<ShapePrimitive>().First().Lines().Count());

        var saved = Packages.Save(editor.Document);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        Assert.Equal(["¡Cuadro flotante editado", "Segunda línea"], Read(Packages.Load(saved))[0].Blocks.Select(b => b.PlainText));

        // El texto del documento no cambió.
        Assert.Equal(Packages.Load(Package).Blocks.OfType<Paragraph>().First().Inlines.OfType<TextRun>().First().Text,
            Packages.Load(saved).Blocks.OfType<Paragraph>().First().Inlines.OfType<TextRun>().First().Text);
    }

    [Fact]
    public void The_text_of_a_shape_does_not_count_in_the_paragraph_that_anchors_it()
    {
        var document = Packages.Load(Package);
        var anchor = document.Blocks.OfType<Paragraph>().First(p => p.Inlines.Any(i => i is PreservedInline { Shape: not null }));
        var line = PageLayout.Paginate(document)[0].Items.OfType<TextPrimitive>().First();

        Assert.Equal("Texto que rodea el cuadro de texto flotante de la izquierda.", anchor.PlainText);
        Assert.Equal(anchor.PlainText.Length, line.Last);
    }

    [Fact]
    public void Shapes_selected_with_shift_are_grouped_moved_and_ungrouped()
    {
        var editor = new DocumentEditor(Packages.Load(Package));
        var drawn = editor.Pages[0].Items.OfType<ShapePrimitive>().ToList();
        var (arrow, connector) = (drawn[2], drawn[3]);

        editor.Press(0, arrow.Box.Center, extend: false);
        Assert.False(editor.CanGroup);
        editor.Press(0, connector.Box.Center, extend: true);
        Assert.True(editor.CanGroup);
        Assert.Single(editor.AlsoSelectedBoxes(0));

        editor.Group();

        var group = Assert.IsType<PreservedInline>(editor.CurrentDrawing).Shape!;
        Assert.Equal(2, group.Children.Length);
        Assert.True(editor.CanUngroup);
        var box = editor.SelectedImageBox(0)!.Value;
        var union = arrow.Box.Union(connector.Box);
        Assert.Equal(new[] { union.X, union.Y, union.Right, union.Bottom }.Select(v => Math.Round(v, 6)), new[] { box.X, box.Y, box.Right, box.Bottom }.Select(v => Math.Round(v, 6)));
        Assert.Equal(4, Read(editor.Document).Count);

        // El grupo se mueve entero: su posición (medida desde el párrafo) baja media pulgada.
        var top = editor.CurrentPlacement!.OffsetY!.Value;
        editor.Press(0, box.Center, extend: false);
        editor.Drag(0, box.Center + new Vector(0, 48));
        editor.Release();
        Assert.Equal(Length.FromInches(0.5), editor.CurrentPlacement!.OffsetY!.Value - top);
        var shift = editor.SelectedImageBox(0)!.Value.Y - box.Y;

        var saved = Packages.Save(editor.Document);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        var reloaded = Read(Packages.Load(saved));
        Assert.Equal(4, reloaded.Count);
        Assert.Contains(reloaded, s => s.Children.Length == 2 && s.Children.Any(c => c.Geometry == ShapeGeometry.RightArrow) && s.Children.Any(c => c.Geometry == ShapeGeometry.Line));

        editor.Ungroup();
        Assert.Equal(5, Read(editor.Document).Count);
        var pieces = editor.Pages[0].Items.OfType<ShapePrimitive>().Where(s => s.Items.IsEmpty || s.Items.All(i => i is not ShapePrimitive)).Select(s => s.Box).ToList();
        Assert.Contains(pieces, b => Math.Abs(b.X - arrow.Box.X) < 1 && Math.Abs(b.Y - (arrow.Box.Y + shift)) < 1);
        Assert.Contains(pieces, b => Math.Abs(b.X - connector.Box.X) < 1 && Math.Abs(b.Y - (connector.Box.Y + shift)) < 1);
        Assert.Single(editor.AlsoSelectedBoxes(0));
        Assert.Equal(0, Packages.SchemaErrors(Packages.Save(editor.Document)));

        editor.Undo();
        Assert.Equal(4, Read(editor.Document).Count);
    }

    [Fact]
    public void Images_and_groups_nest_inside_new_groups_and_ungroup_one_level_at_a_time()
    {
        // Una imagen en línea al final del primer párrafo.
        var features = Packages.Load(TeXSync.Fidelity.CorpusGenerator.Features());
        var png = features.Resources.Find(features.Resources.Ids.First())!;
        var document = Packages.Load(Package);
        var (resources, id) = document.Resources.Add(new Resource("image/png", png.Bytes.ToArray()), "png");
        var first = (Paragraph)document.Blocks[0];
        document = (document with { Resources = resources }).ReplaceAt(BlockPath.Top(0), first with { Inlines = first.Inlines.Add(new Image(id, Length.FromInches(0.5), Length.FromInches(0.5))) });
        var editor = new DocumentEditor(document);
        var image = editor.Pages[0].Items.OfType<ImagePrimitive>().Single();
        var drawn = editor.Pages[0].Items.OfType<ShapePrimitive>().ToList();
        var (arrow, connector) = (drawn[2], drawn[3]);

        // Conector + imagen en línea: el grupo flota donde el conector y la imagen pasa a ser parte de él.
        editor.Press(0, connector.Box.Center, extend: false);
        editor.Press(0, image.Box.Center, extend: true);
        Assert.True(editor.CanGroup);
        editor.Group();
        var inner = Assert.IsType<PreservedInline>(editor.CurrentDrawing).Shape!;
        Assert.Contains(inner.Children, c => c.Picture == id);
        Assert.Empty(editor.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());

        // Ese grupo + la flecha: queda anidado, no se aplana.
        var box = editor.SelectedImageBox(0)!.Value;
        arrow = editor.Pages[0].Items.OfType<ShapePrimitive>().Single(s => s.Geometry == ShapeGeometry.RightArrow);
        Assert.False(box.Contains(arrow.Box.Center), $"{box} {arrow.Box}");
        editor.Press(0, arrow.Box.Center, extend: true);
        Assert.True(editor.CanGroup);
        editor.Group();
        var outer = Assert.IsType<PreservedInline>(editor.CurrentDrawing).Shape!;
        Assert.Equal(2, outer.Children.Length);
        Assert.Contains(outer.Children, c => c.Children.Length == 2);
        Assert.Equal(3, outer.Leaves().Length);
        Assert.Contains(editor.Pages[0].Items.OfType<ShapePrimitive>().SelectMany(Flatten).OfType<ImagePrimitive>(), i => i.Bitmap is not null);

        var saved = Packages.Save(editor.Document);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        var reloaded = Packages.Load(saved);

        // Con su copia VML para Word 2007: el grupo dentro del grupo y la imagen con su relación.
        var vml = Packages.DocumentXml(saved);
        Assert.Equal(2, vml.Split("<v:group ").Length - 1);
        Assert.Matches(@"<v:imagedata r:id=""rId\w+""", vml);
        var group = Read(reloaded).Single(s => s.Children.Length == 2 && s.Children.Any(c => !c.Children.IsEmpty));
        var picture = group.Leaves().Single(l => l.Picture is not null);
        Assert.NotNull(reloaded.Resources.Find(picture.Picture!));

        // Desagrupar quita un nivel: vuelve el grupo del conector y la imagen; después, la imagen es una imagen.
        editor.Ungroup();
        var pieces = Read(editor.Document);
        Assert.Contains(pieces, s => s.Children.Length == 2 && s.Children.Any(c => c.Picture == id));
        Assert.Equal(0, Packages.SchemaErrors(Packages.Save(editor.Document)));

        editor.Press(0, box.Center, extend: false);
        Assert.True(editor.CanUngroup);
        editor.Ungroup();
        var restored = Assert.Single(editor.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
        Assert.Equal((id, Length.FromInches(0.5)), (restored.ResourceId, restored.Width));
        Assert.NotNull(restored.Floating);
        saved = Packages.Save(editor.Document);
        Assert.Equal(0, Packages.SchemaErrors(saved));
        Assert.Single(Packages.Load(saved).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
    }

    private static IEnumerable<Primitive> Flatten(ShapePrimitive shape) =>
        shape.Items.SelectMany(i => i is ShapePrimitive inner ? Flatten(inner) : [i]);
}
