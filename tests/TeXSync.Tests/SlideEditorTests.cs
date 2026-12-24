using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Editar diapositivas: escribir en sus objetos, insertarlos y añadir, mover o quitar diapositivas.</summary>
public sealed class SlideEditorTests
{
    public SlideEditorTests() => Headless.Start();

    private static DocumentEditor New() => new(PptxFile.New("es-MX")) { AutoCorrecting = false };

    private static Shape At(DocumentEditor editor, int slide, int number) => editor.Document.ObjectsOf(slide).ElementAt(number).Shape;

    [Fact]
    public void Typing_on_a_new_slide_fills_its_first_empty_placeholder()
    {
        var editor = New();
        Assert.Null(editor.CaretBox());

        editor.Type("Informe");

        Assert.Equal("Informe", At(editor, 0, 0).Blocks[0].PlainText);
        Assert.NotNull(editor.CaretBox());

        Assert.True(editor.LeaveObject());
        Assert.NotNull(editor.SelectedImage);
        Assert.True(editor.LeaveObject());
        editor.Type("Anual");
        Assert.Equal("Anual", At(editor, 0, 1).Blocks[0].PlainText);
    }

    [Fact]
    public void Typing_with_no_free_placeholder_makes_a_text_box_and_keeps_the_caret_in_it()
    {
        var editor = New();
        editor.AddSlide(editor.Document.SlideLayouts[^1]);

        editor.Type("a");
        editor.Type("b");
        editor.Enter();
        editor.Type("c");

        Assert.Equal(2, editor.Document.Blocks.Length);
        Assert.Equal(["ab", "c"], At(editor, 1, 0).Blocks.Select(b => b.PlainText));
        while (editor.CanUndo)
        {
            editor.Undo();
        }

        Assert.Single(editor.Document.Blocks);
    }

    /// <summary>Sin sitio propio solo se veía en PowerPoint: en las páginas y en el PDF quedaba fuera de la diapositiva.</summary>
    [Fact]
    public void An_inserted_picture_is_an_object_in_the_middle_of_the_slide()
    {
        var editor = New();
        editor.AddSlide();
        Assert.True(editor.InsertImage(System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' width='4000' height='2000'><rect width='4000' height='2000' fill='red'/></svg>"), "image/svg+xml", "svg"));

        var (inline, picture) = editor.Document.ObjectsOf(1).Last();
        var page = editor.Document.PageOf(1);
        Assert.NotNull(picture.Picture);
        Assert.Equal(new ImageSelection(BlockPath.Top(1), inline), editor.SelectedImage);
        Assert.Equal((page.Width.Emu - picture.Width.Emu) / 2, picture.Floating!.OffsetX!.Value.Emu);
        Assert.True(picture.Width.Emu <= page.Width.Emu && picture.Height.Emu <= page.Height.Emu);
        Assert.True(PageImages.Pixel(PageImages.Draw(editor.Document with { Blocks = [editor.Document.Blocks[1]] }), 0.5, 0.5) is { Red: > 200, Green: < 60 });
    }

    [Fact]
    public void Keys_that_join_or_split_paragraphs_never_join_or_split_slides()
    {
        var editor = New();
        editor.AddSlide();
        editor.Backspace();
        editor.DeleteForward();
        editor.Enter();
        editor.PageBreak();
        editor.SectionBreak(SectionStart.NextPage);

        Assert.Equal(2, editor.Document.Blocks.Length);
        Assert.Equal(2, editor.Pages.Length);
    }

    [Fact]
    public void Inserted_tables_shapes_and_pasted_blocks_become_objects_of_the_slide()
    {
        var editor = New();
        editor.Type("Título");
        editor.InsertTable(2, 3);
        Assert.Equal("Título", At(editor, 0, 0).Blocks[0].PlainText);
        Assert.Equal(2, Assert.IsType<Table>(At(editor, 0, 2).Blocks[0]).Rows.Length);

        editor.InsertShape(Editing.NewShape(ShapeGeometry.Ellipse));
        Assert.Equal(ShapeGeometry.Ellipse, At(editor, 0, 3).Geometry);
        Assert.Equal(3, editor.SelectedImage!.Inline);

        editor.GoToSlide(0);
        editor.InsertTable(1, 1);
        Assert.IsType<Table>(At(editor, 0, 4).Blocks[0]);
        Assert.Single(editor.Document.Blocks);

        using var output = new MemoryStream();
        PptxFile.Save(editor.Whole, output);
        output.Position = 0;
        Assert.Equal(5, PptxFile.Load(output).ObjectsOf(0).Count());
    }

    [Fact]
    public void Formatting_a_selected_object_formats_all_its_text()
    {
        var editor = New();
        editor.Type("Informe");
        editor.LeaveObject();

        editor.ToggleFormat(FormatToggle.Bold);
        editor.SetAlignment(ParagraphAlignment.Right);

        var paragraph = (Paragraph)At(editor, 0, 0).Blocks[0];
        Assert.True(((TextRun)paragraph.Inlines[0]).Format.Bold);
        Assert.Equal(ParagraphAlignment.Right, paragraph.Alignment);
        Assert.NotNull(editor.SelectedImage);
    }

    [Fact]
    public void Empty_placeholders_invite_to_write_only_until_they_have_text()
    {
        var editor = New();
        Assert.Equal(2, editor.Pages[0].Prompts.Length);

        editor.Type("Informe");

        Assert.Single(editor.Pages[0].Prompts);
    }

    [Fact]
    public void Changing_the_page_changes_every_slide_and_not_the_kind()
    {
        var editor = New();
        editor.AddSlide();

        editor.SetPage(p => p.WithPaper(Length.FromInches(10), Length.FromInches(7.5)));

        Assert.All(editor.Document.SlidesOf(), s => Assert.Equal(Length.FromInches(10), s.Page.Width));
        Assert.Equal(DocumentKind.Presentation, editor.Document.Kind);
    }

    [Fact]
    public void Slides_are_moved_and_removed_with_undo()
    {
        var editor = New();
        editor.Type("A");
        editor.AddSlide();
        editor.Type("B");

        editor.MoveSlide(-1);
        Assert.Equal((0, "B"), (editor.CurrentSlide, At(editor, 0, 0).Blocks[0].PlainText));
        editor.RemoveSlide();
        Assert.Equal("A", At(editor, 0, 0).Blocks[0].PlainText);
        editor.Undo();
        Assert.Equal(2, editor.Pages.Length);
    }
}
