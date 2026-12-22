using TeXSync.Formats.Docx;
using TeXSync.Model;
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
    public void Text_typed_into_a_new_text_box_is_saved()
    {
        var box = Editing.NewTextBox() with { Blocks = [new Paragraph(null, [new TextRun("Nota al margen")])] };
        var (document, _) = Blank().InsertShape(new TextPosition(BlockPath.Top(0), 5), box);
        var reloaded = Load(Save(document));
        Assert.Equal("Nota al margen", Assert.Single(Shapes(reloaded)).Blocks.OfType<Paragraph>().Single().PlainText);
        Assert.Equal("Texto del documento.", reloaded.Blocks.OfType<Paragraph>().First().PlainText);
    }
}
