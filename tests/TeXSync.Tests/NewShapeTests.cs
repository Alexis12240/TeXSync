using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using Avalonia;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Insertar › Formas y Cuadro de texto: formas flotantes nuevas que se guardan en Word y se vuelven a abrir.</summary>
public sealed class NewShapeTests
{
    public NewShapeTests() => Headless.Start();

    private static Document Blank() =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Texto del documento.")])] };

    private static List<Shape> Shapes(Document document) =>
        [.. document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>()];

    [Fact]
    public void An_inserted_shape_is_selected_and_survives_saving_to_Word()
    {
        var editor = new DocumentEditor(Blank());
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertShape(Editing.NewShape(ShapeGeometry.Ellipse));
        Assert.NotNull(editor.CurrentDrawing);

        editor.InsertShape(Editing.NewShape(ShapeGeometry.Line));
        editor.InsertShape(Editing.NewTextBox());
        var package = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(package));

        var shapes = Shapes(Load(package));
        Assert.Equal(3, shapes.Count);
        Assert.Equal(ShapeGeometry.Ellipse, shapes[0].Geometry);
        Assert.Equal(Editing.ShapeFill, shapes[0].Fill);
        Assert.Equal(TextWrap.InFrontOfText, shapes[0].Floating?.Wrap);
        Assert.Equal(ShapeGeometry.Line, shapes[1].Geometry);
        Assert.Null(shapes[1].Fill);
        Assert.Equal(TextWrap.Square, shapes[2].Floating?.Wrap);
        Assert.Equal(2, shapes[2].Width.Inches, 2);
        Assert.Single(shapes[2].Blocks);

        editor.Undo();
        Assert.Equal(2, Shapes(editor.Whole).Count);
    }

    [Fact]
    public void Every_text_box_of_the_gallery_keeps_its_look_in_Word()
    {
        var editor = new DocumentEditor(Blank());
        foreach (var style in Editing.TextBoxStyles)
        {
            editor.MoveToDocumentEdge(end: true, extend: false);
            editor.InsertShape(style.Shape);
        }

        var package = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(package));
        var shapes = Shapes(Load(package));
        Assert.Equal(Editing.TextBoxStyles.Select(s => (s.Shape.Fill, s.Shape.Line, s.Shape.Geometry, s.Shape.TextAngle)), shapes.Select(s => (s.Fill, s.Line, s.Geometry, s.TextAngle)));
        Assert.NotNull(shapes[3].Effects?.Shadow);
    }

    [Fact]
    public void Repainting_a_shape_from_a_Word_file_rewrites_only_its_fill_and_outline()
    {
        var (start, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 0), Editing.NewTextBox() with { Blocks = [new Paragraph(null, [new TextRun("Nota")])] });
        var package = Save(start);
        var loaded = Load(package);
        Assert.Equal(package, Save(loaded));

        var paragraph = (Paragraph)loaded.Blocks[0];
        var drawing = paragraph.Inlines.OfType<PreservedInline>().Single();
        Document With(Func<Shape, Shape> change) => loaded.ReplaceBlock(0, paragraph.ReplaceInline(paragraph.Inlines.IndexOf(drawing), drawing with { Shape = change(drawing.Shape!) }));

        var saved = Save(With(s => ShapePaint.Dash(ShapePaint.LineWidth(ShapePaint.Line(ShapePaint.Fill(s, "FFC000", fade: true), "C00000"), 3), LineDash.Dash)));
        Assert.Empty(SchemaErrorList(saved));
        var shape = Assert.Single(Shapes(Load(saved)));
        Assert.Equal(("FFC000", "C00000", 3, LineDash.Dash), (shape.Gradient!.Stops[^1].Color, shape.Line, shape.LineWidth, shape.Dash));
        Assert.Equal("Nota", shape.Blocks.OfType<Paragraph>().Single().PlainText);

        var bare = Save(With(s => ShapePaint.Line(ShapePaint.Fill(s, null), null)));
        Assert.Empty(SchemaErrorList(bare));
        shape = Assert.Single(Shapes(Load(bare)));
        Assert.Equal((null, null), (shape.Fill, shape.Line));
    }

    [Fact]
    public void Painting_shapes_changes_every_selected_shape_of_a_group_and_can_be_undone()
    {
        var group = new Shape(Length.FromInches(3), Length.FromInches(1), [])
        {
            Fill = null,
            Line = null,
            Children = [Editing.NewShape(ShapeGeometry.Ellipse), Editing.NewShape(ShapeGeometry.Line) with { X = Length.FromInches(2) }],
            Floating = Editing.NewShape(ShapeGeometry.Ellipse).Floating,
        };
        var (start, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 0), group);
        var loaded = Load(Save(start));
        var paragraph = (Paragraph)loaded.Blocks[0];
        var drawing = paragraph.Inlines.OfType<PreservedInline>().Single();
        var painted = loaded.ReplaceBlock(0, paragraph.ReplaceInline(paragraph.Inlines.IndexOf(drawing), drawing with { Shape = ShapePaint.Line(ShapePaint.Fill(drawing.Shape!, "70AD47"), "000000") }));
        var saved = Save(painted);
        Assert.Empty(SchemaErrorList(saved));
        var leaves = Assert.Single(Shapes(Load(saved))).Leaves();
        Assert.Equal([("70AD47", "000000"), (null, "000000")], leaves.Select(s => (s.Fill, s.Line)));

        var editor = new DocumentEditor(Blank());
        editor.InsertShape(Editing.NewShape(ShapeGeometry.Star5));
        editor.PaintShapes(s => ShapePaint.Fill(s, "FFC000"));
        Assert.Equal("FFC000", editor.CurrentPaint?.Fill);
        editor.Undo();
        Assert.Equal(Editing.ShapeFill, Assert.Single(Shapes(editor.Whole)).Fill);
    }

    /// <summary>Escribiendo en una forma se pinta esa, aunque esté en un grupo, y el cursor sigue en su texto.</summary>
    [Fact]
    public void The_shape_being_written_in_can_be_painted()
    {
        var box = Editing.NewTextBox() with { Blocks = [new Paragraph(null, [new TextRun("Nota")])] };
        var group = new Shape(Length.FromInches(5), Length.FromInches(2), [])
        {
            Fill = null,
            Line = null,
            Children = [Editing.NewShape(ShapeGeometry.Ellipse), box with { X = Length.FromInches(3), Floating = null }],
            Floating = Editing.NewShape(ShapeGeometry.Ellipse).Floating,
        };
        var (document, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 0), group);
        var editor = new DocumentEditor(document);
        var text = editor.Pages[0].Items.OfType<ShapePrimitive>().SelectMany(s => s.Lines()).Last();
        editor.PressSecondary(0, text.Bounds.Center);
        Assert.Equal("Nota", editor.WrittenShape?.Blocks[0].PlainText);

        var caret = editor.Caret;
        editor.PaintShapes(s => ShapePaint.Fill(s, "FFC000"));
        Assert.Equal((caret, "FFC000"), (editor.Caret, editor.CurrentPaint?.Fill));
        Assert.Equal([Editing.ShapeFill, "FFC000"], Assert.Single(Shapes(editor.Whole)).Leaves().Select(s => s.Fill));
        editor.SelectWrittenShape();
        Assert.True(editor.CurrentDrawing is not null && editor.WrittenShape is null);
    }

    [Fact]
    public void Text_typed_into_a_new_text_box_is_saved()
    {
        var box = Editing.NewTextBox() with { Blocks = [new Paragraph(null, [new TextRun("Nota al margen")])] };
        var (document, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 5), box);
        var reloaded = Load(Save(document));
        Assert.Equal("Nota al margen", Assert.Single(Shapes(reloaded)).Blocks.OfType<Paragraph>().Single().PlainText);
        Assert.Equal("Texto del documento.", reloaded.Blocks.OfType<Paragraph>().First().PlainText);
    }

    [Fact]
    public void A_shape_drawn_by_dragging_takes_the_dragged_box_on_the_page()
    {
        var editor = new DocumentEditor(Blank());
        editor.DrawShape(0, new Point(300, 400), new Point(100, 250), Editing.NewShape(ShapeGeometry.Star5));
        var shape = Assert.Single(Shapes(editor.Document));
        Assert.Equal((200 / 96.0, 150 / 96.0), (shape.Width.Inches, shape.Height.Inches), new ToleranceComparer());
        Assert.Equal((AnchorFrame.Page, AnchorFrame.Page), (shape.Floating!.HorizontalFrame, shape.Floating.VerticalFrame));
        Assert.NotNull(editor.CurrentDrawing);

        var drawn = Assert.Single(editor.Pages[0].Items.OfType<ShapePrimitive>());
        Assert.Equal(new Rect(100, 250, 200, 150), drawn.Box, new RectComparer());

        // Una línea arrastrada hacia arriba a la derecha va de esquina a esquina al revés.
        editor.DrawShape(0, new Point(100, 500), new Point(300, 450), Editing.NewShape(ShapeGeometry.Line));
        Assert.True(Shapes(editor.Document).Single(s => s.Geometry == ShapeGeometry.Line).FlipHorizontal);

        // Un clic sin arrastrar la pone con su tamaño de siempre.
        editor.DrawShape(0, new Point(100, 600), new Point(101, 600), Editing.NewTextBox());
        Assert.Equal(2, Shapes(editor.Document).Last().Width.Inches, 2);
    }

    [Fact]
    public void Every_new_outline_is_drawn_and_saved_to_Word_and_RTF()
    {
        var added = Enum.GetValues<ShapeGeometry>().Where(g => g > ShapeGeometry.Line).ToList();
        Assert.All(added, g => Assert.NotEmpty(ShapeOutlines.Preset(g, 100, 100)));

        var document = Blank();
        foreach (var geometry in added)
        {
            (document, _) = document.InsertShape(new TextPosition(BlockPath.Top(0), 0), Editing.NewShape(geometry));
        }

        var package = Save(document);
        Assert.Empty(SchemaErrorList(package));
        Assert.Contains("prst=\"star5\"", DocumentXml(package), StringComparison.Ordinal);
        Assert.Equal(added, Shapes(Load(package)).Select(s => s.Geometry));
        Assert.Equal(added.Count, PageLayout.Paginate(document)[0].Items.OfType<ShapePrimitive>().Count(s => !s.Paths.IsEmpty));

        // En RTF van como contorno libre, y vuelven como tal.
        var rtf = RtfClipboard.Write(new Clipping(document.Blocks));
        var pasted = RtfClipboard.Read(Encoding.ASCII.GetBytes(rtf))!;
        var star = pasted.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<PreservedInline>().Select(i => i.Shape).OfType<Shape>().ToList();
        Assert.Equal(added.Count, star.Count);
        Assert.All(star, s => Assert.NotEmpty(s.Paths));
    }

    private sealed class ToleranceComparer : IEqualityComparer<(double, double)>
    {
        public bool Equals((double, double) x, (double, double) y) => Math.Abs(x.Item1 - y.Item1) < 0.01 && Math.Abs(x.Item2 - y.Item2) < 0.01;

        public int GetHashCode((double, double) obj) => 0;
    }

    private sealed class RectComparer : IEqualityComparer<Rect>
    {
        public bool Equals(Rect x, Rect y) => Math.Abs(x.X - y.X) < 1 && Math.Abs(x.Y - y.Y) < 1 && Math.Abs(x.Width - y.Width) < 1 && Math.Abs(x.Height - y.Height) < 1;

        public int GetHashCode(Rect obj) => 0;
    }
}
