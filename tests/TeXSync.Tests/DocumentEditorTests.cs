using Avalonia;
using TeXSync.Fidelity;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Edición sobre la página: clic, teclado, selección, deshacer y arrastre de imágenes.</summary>
public sealed class DocumentEditorTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    public DocumentEditorTests() => Headless.Start();

    private static DocumentEditor Open() => new(Load(Features));

    [Fact]
    public void The_caret_starts_at_the_beginning_and_a_click_moves_it()
    {
        var editor = Open();
        Assert.Equal(new TextPosition(BlockPath.Top(0), 0), editor.Caret);

        var heading = editor.Pages[0].Items.OfType<TextPrimitive>().First(l => l.Path.SequenceEqual([1]));
        editor.Press(0, new Point(heading.Bounds.Right + 50, heading.Bounds.Center.Y), extend: false);

        Assert.Equal(new TextPosition(BlockPath.Top(1), "Introducción".Length), editor.Caret);
    }

    [Fact]
    public void Equations_are_inserted_found_under_the_pointer_edited_and_undone()
    {
        var editor = new DocumentEditor(new Document([new Paragraph(null, [new TextRun("ab")]), new Paragraph(null, [])]));

        // Dentro del texto va en línea; en un párrafo vacío, de bloque.
        editor.MoveHorizontal(1, extend: false, word: false);
        editor.InsertEquation("x^2");
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertEquation("\\frac{a}{b}");

        var inline = Assert.Single(((Paragraph)editor.Document.Blocks[0]).Inlines.OfType<Equation>());
        var display = Assert.Single(((Paragraph)editor.Document.Blocks[1]).Inlines.OfType<Equation>());
        Assert.Equal(("x^2", false), (inline.Latex, inline.Display));
        Assert.Equal(("\\frac{a}{b}", true), (display.Latex, display.Display));
        Assert.Equal("ab", editor.Document.Blocks[0].PlainText);

        var box = editor.Pages[0].Items.OfType<EquationPrimitive>().First(e => e.Path.SequenceEqual([1])).Box;
        var (path, index, found) = editor.EquationAt(0, box.Center)!.Value;
        Assert.Equal(display, found);

        editor.ReplaceEquation(path, index, "\\sqrt{2}");
        Assert.Equal("\\sqrt{2}", Assert.Single(((Paragraph)editor.Document.Blocks[1]).Inlines.OfType<Equation>()).Latex);

        editor.Undo();
        Assert.Equal("\\frac{a}{b}", Assert.Single(((Paragraph)editor.Document.Blocks[1]).Inlines.OfType<Equation>()).Latex);
    }

    [Fact]
    public void An_inserted_image_appears_on_the_page_fits_the_column_and_undoes()
    {
        var editor = Open();
        var original = editor.Document;
        var png = original.Resources.Find(original.Resources.Ids.First())!.Bytes.ToArray();

        Assert.False(editor.InsertImage([1, 2, 3], "image/png", "png"));
        Assert.True(editor.InsertImage(png, "image/png", "png"));

        var image = Assert.Single(editor.Document.Blocks[0] is Paragraph p ? p.Inlines.OfType<Image>() : []);
        Assert.StartsWith("new/", image.ResourceId, StringComparison.Ordinal);
        Assert.True(Units.Dip(image.Width) <= editor.Pages[0].Content.Width);
        Assert.Contains(editor.Pages[0].Items.OfType<ImagePrimitive>(), i => i.Source == image && i.Bitmap is not null);
        Assert.Equal(new TextPosition(BlockPath.Top(0), 0), editor.Caret);

        editor.Undo();
        Assert.Same(original, editor.Document);
    }

    [Fact]
    public void Typing_is_one_undo_step_and_redo_brings_it_back()
    {
        var editor = Open();
        var original = editor.Document;

        foreach (var c in "Hola ")
        {
            editor.Type(c.ToString());
        }

        Assert.StartsWith("Hola Control", editor.Document.Blocks[0].PlainText, StringComparison.Ordinal);
        editor.Undo();
        Assert.Same(original, editor.Document);
        Assert.Equal(new TextPosition(BlockPath.Top(0), 0), editor.Caret);
        editor.Redo();
        Assert.StartsWith("Hola Control", editor.Document.Blocks[0].PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void Arrows_cross_paragraph_boundaries_and_lines()
    {
        var editor = Open();
        var title = editor.Document.Blocks[0].PlainText.Length;

        editor.MoveToLineEdge(end: true, extend: false);
        Assert.Equal(title, editor.Caret!.Value.Offset);
        editor.MoveHorizontal(1, extend: false);
        Assert.Equal(new TextPosition(BlockPath.Top(1), 0), editor.Caret);
        editor.MoveHorizontal(-1, extend: false);
        Assert.Equal(new TextPosition(BlockPath.Top(0), title), editor.Caret);

        editor.MoveVertical(1, extend: false);
        Assert.Equal(BlockPath.Top(1), editor.Caret!.Value.Paragraph);
        editor.MoveVertical(1, extend: false);
        Assert.Equal(BlockPath.Top(2), editor.Caret!.Value.Paragraph);
        editor.MoveVertical(-1, extend: false);
        Assert.Equal(BlockPath.Top(1), editor.Caret!.Value.Paragraph);
    }

    [Fact]
    public void Arrow_down_walks_into_a_table_cell_by_cell_column()
    {
        var editor = Open();
        var table = editor.Document.Blocks.IndexOf(editor.Document.Blocks.First(b => b is Table));
        var cell = editor.Pages[0].Items.OfType<TextPrimitive>().First(l => l.Path.SequenceEqual([table, 0, 1, 0]));
        editor.Press(0, cell.Bounds.Center, extend: false);

        editor.MoveVertical(1, extend: false);

        Assert.Equal(new BlockPath([table, 1, 1, 0]), editor.Caret!.Value.Paragraph);
    }

    [Fact]
    public void Shift_selection_is_replaced_by_typing_and_can_be_copied()
    {
        var editor = Open();
        for (var i = 0; i < 7; i++)
        {
            editor.MoveHorizontal(1, extend: true);
        }

        Assert.Equal("Control", editor.SelectedText());
        Assert.NotEmpty(editor.SelectionBoxes(0));
        editor.Type("Regulador");

        Assert.Equal("Regulador PID en motor DC", editor.Document.Blocks[0].PlainText);
        Assert.False(editor.HasSelection);
    }

    [Fact]
    public void Bold_shortcut_formats_the_selection()
    {
        var editor = Open();
        editor.MoveVertical(1, extend: false);
        editor.MoveToLineEdge(end: true, extend: true);

        editor.ToggleFormat(FormatToggle.Bold);

        Assert.All(((Paragraph)editor.Document.Blocks[1]).Inlines.OfType<TextRun>(), r => Assert.True(r.Format.Bold));
        Assert.Equal(0, SchemaErrors(Save(editor.Document)));
    }

    [Fact]
    public void Enter_and_backspace_undo_each_other_and_the_file_stays_valid()
    {
        var editor = Open();
        var text = editor.Document.PlainText;
        editor.MoveHorizontal(1, extend: false, word: true);

        editor.Enter();
        Assert.Equal(new TextPosition(BlockPath.Top(1), 0), editor.Caret);
        editor.Backspace();

        Assert.Equal(text, editor.Document.PlainText);
        Assert.Equal(0, SchemaErrors(Save(editor.Document)));
    }

    [Fact]
    public void Dragging_a_corner_resizes_an_image_keeping_its_proportion()
    {
        var editor = Open();
        var image = editor.Pages[0].Items.OfType<ImagePrimitive>().First(i => i.Source.Floating is null);
        var original = editor.Document;

        Assert.Equal(ImageHandle.Body, editor.Press(0, image.Box.Center, extend: false));
        Assert.Equal(ImageHandle.BottomRight, editor.Press(0, image.Box.BottomRight, extend: false));
        editor.Drag(0, image.Box.BottomRight + new Vector(48, 10));
        editor.Release();

        var resized = editor.Pages[0].Items.OfType<ImagePrimitive>().First(i => i.Source.Floating is null);
        Assert.Equal(new Size(144, 144), resized.Box.Size);
        Assert.Equal(Length.FromInches(1.5), resized.Source.Width);
        var bytes = Save(editor.Document);
        Assert.Equal(0, SchemaErrors(bytes));

        editor.Undo();
        Assert.Same(original, editor.Document);
    }

    [Fact]
    public void Dragging_a_floating_image_moves_it_and_saves_its_new_offsets()
    {
        var editor = Open();
        var image = editor.Pages[0].Items.OfType<ImagePrimitive>().Single(i => i.Source.Floating is not null);

        editor.Press(0, image.Box.Center, extend: false);
        editor.Drag(0, image.Box.Center + new Vector(48, 24));
        editor.Release();

        var moved = editor.Pages[0].Items.OfType<ImagePrimitive>().Single(i => i.Source.Floating is not null);
        Assert.Equal(image.Box.Translate(new Vector(48, 24)), moved.Box);
        var reloaded = Load(Save(editor.Document));
        var placement = reloaded.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>().Single(i => i.Floating is not null).Floating!;
        Assert.Equal(Length.FromInches((200 + 48) / 96.0), placement.OffsetX);
        Assert.Equal(Length.FromInches(24 / 96.0), placement.OffsetY);
        Assert.Equal(TextWrap.Square, placement.Wrap);
    }

    [Fact]
    public void An_inline_image_can_float_and_go_back_in_line_where_it_was()
    {
        var editor = Open();
        var image = editor.Pages[0].Items.OfType<ImagePrimitive>().First(i => i.Source.Floating is null);
        editor.Press(0, image.Box.Center, extend: false);

        editor.WrapImage(TextWrap.InFrontOfText);

        var floating = editor.CurrentImage!.Floating!;
        Assert.Equal((AnchorFrame.Column, AnchorFrame.Paragraph, TextWrap.InFrontOfText), (floating.HorizontalFrame, floating.VerticalFrame, floating.Wrap));
        var placed = editor.Pages[0].Items.OfType<ImagePrimitive>().Single(i => i.Source == editor.CurrentImage);
        Assert.Equal(image.Box.X, placed.Box.X, 1);
        Assert.Equal(image.Box.Y, placed.Box.Y, 3); // Medida desde la primera línea del párrafo.

        var bytes = Save(editor.Document);
        Assert.Equal(0, SchemaErrors(bytes));
        var reloaded = Load(bytes).Paragraphs().Select(p => Load(bytes).ParagraphAt(p)).SelectMany(p => p.Inlines).OfType<Image>().ToList();
        Assert.Equal(2, reloaded.Count(i => i.Floating is not null));
        Assert.Contains("descr=\"Texto alternativo\"", DocumentXml(bytes), StringComparison.Ordinal);

        editor.WrapImage(null);
        Assert.Null(editor.CurrentImage!.Floating);
        Assert.Equal(0, SchemaErrors(Save(editor.Document)));
    }

    [Fact]
    public void Changing_the_wrap_and_the_order_is_saved()
    {
        var editor = Open();
        var original = editor.Pages[0].Items.OfType<ImagePrimitive>().Single(i => i.Source.Floating is not null).Source;
        var inline = editor.Pages[0].Items.OfType<ImagePrimitive>().First(i => i.Source.Floating is null);
        editor.Press(0, inline.Box.Center, extend: false);
        editor.WrapImage(TextWrap.Square);
        var raised = editor.CurrentImage!.Floating!.Order;
        var floating = editor.Pages[0].Items.OfType<ImagePrimitive>().Single(i => i.Source == original);

        editor.Press(0, floating.Box.Center, extend: false);
        editor.WrapImage(TextWrap.BehindText);
        editor.Arrange(Arrangement.BringToFront);

        var order = editor.CurrentImage!.Floating!.Order;
        Assert.True(order > raised, $"{order} > {raised}");
        Assert.IsType<ImagePrimitive>(editor.Pages[0].Items[0]); // Detrás del texto: se dibuja primero.

        var bytes = Save(editor.Document);
        Assert.Equal(0, SchemaErrors(bytes));
        var reloaded = Load(bytes);
        var images = reloaded.Paragraphs().Select(reloaded.ParagraphAt).SelectMany(p => p.Inlines).OfType<Image>().Select(i => i.Floating!).ToList();
        Assert.Contains(images, f => f.Wrap == TextWrap.BehindText && f.Order == order);

        editor.Arrange(Arrangement.SendBackward);
        Assert.True(editor.CurrentImage!.Floating!.Order < raised + 1);
    }

    [Fact]
    public void Delete_removes_a_selected_image()
    {
        var editor = Open();
        var image = editor.Pages[0].Items.OfType<ImagePrimitive>().First(i => i.Source.Floating is null);
        editor.Press(0, image.Box.Center, extend: false);

        editor.DeleteForward();

        Assert.Single(editor.Pages[0].Items.OfType<ImagePrimitive>());
        Assert.Equal(0, SchemaErrors(Save(editor.Document)));
    }

    [Fact]
    public void Select_all_then_delete_leaves_one_empty_paragraph()
    {
        var editor = Open();

        editor.SelectAll();
        editor.DeleteForward();

        var paragraph = Assert.IsType<Paragraph>(Assert.Single(editor.Document.Blocks));
        Assert.Equal(string.Empty, paragraph.PlainText);
        Assert.Equal(0, SchemaErrors(Save(editor.Document)));
    }
}
