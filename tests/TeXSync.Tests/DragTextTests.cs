using Avalonia;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Arrastrar texto seleccionado: moverlo, copiarlo con Ctrl y soltarlo sobre sí mismo.</summary>
public sealed class DragTextTests
{
    public DragTextTests() => Headless.Start();

    private static Document Two() => new([
        new Paragraph(null, [new TextRun("Uno "), new TextRun("dos", new RunFormat(Bold: true)), new TextRun(" tres")]),
        new Paragraph(null, [new TextRun("Cuatro cinco")]),
    ]);

    private static TextPosition At(int block, int offset) => new(BlockPath.Top(block), offset);

    private static string[] Texts(Document document) => [.. document.Blocks.Select(b => b.PlainText)];

    [Fact]
    public void Text_moves_forward_and_backward_with_its_format()
    {
        // «dos» al final del segundo párrafo.
        var (forward, from, to) = Two().MoveText(At(0, 4), At(0, 7), At(1, 12), copy: false);
        Assert.Equal(["Uno  tres", "Cuatro cincodos"], Texts(forward));
        Assert.Equal((At(1, 12), At(1, 15)), (from, to));
        Assert.Contains(((Paragraph)forward.Blocks[1]).Inlines, i => i is TextRun { Text: "dos", Format.Bold: true });

        // Dentro del mismo párrafo, hacia delante: las posiciones se corren lo que medía lo movido.
        var (same, start, end) = Two().MoveText(At(0, 0), At(0, 4), At(0, 8), copy: false);
        Assert.Equal("dos Uno tres", same.Blocks[0].PlainText);
        Assert.Equal((At(0, 4), At(0, 8)), (start, end));

        // Hacia atrás, desde el segundo párrafo.
        var (backward, _, _) = Two().MoveText(At(1, 0), At(1, 7), At(0, 0), copy: false);
        Assert.Equal(["Cuatro Uno dos tres", "cinco"], Texts(backward));
    }

    [Fact]
    public void Moving_several_paragraphs_forward_keeps_later_positions_right()
    {
        var document = new Document([
            new Paragraph(null, [new TextRun("A1")]), new Paragraph(null, [new TextRun("B2")]), new Paragraph(null, [new TextRun("C3")]), new Paragraph(null, [new TextRun("D4")]),
        ]);
        var (moved, from, to) = document.MoveText(At(0, 1), At(1, 1), At(3, 2), copy: false);
        Assert.Equal(["A2", "C3", "D41", "B"], Texts(moved));
        Assert.Equal("1\nB", moved.TextBetween(from, to));
    }

    [Fact]
    public void Copy_keeps_the_original_and_dropping_on_itself_does_nothing()
    {
        var (copied, from, to) = Two().MoveText(At(0, 4), At(0, 7), At(1, 0), copy: true);
        Assert.Equal(["Uno dos tres", "dosCuatro cinco"], Texts(copied));
        Assert.Equal("dos", copied.TextBetween(from, to));

        var document = Two();
        Assert.Same(document, document.MoveText(At(0, 4), At(0, 7), At(0, 5), copy: false).Document);
    }

    [Fact]
    public void The_editor_drags_the_selection_with_the_mouse_and_a_click_without_moving_places_the_caret()
    {
        var editor = new DocumentEditor(Two());
        editor.MoveHorizontal(4, extend: false, word: false);
        editor.MoveHorizontal(3, extend: true, word: false);
        var box = editor.SelectionBoxes(0).First();
        var target = editor.Pages[0].Items.OfType<TextPrimitive>().First(l => l.Path.SequenceEqual([1]));

        editor.Press(0, box.Center, extend: false);
        editor.Drag(0, box.Center + new Point(10, 0));
        editor.Drag(0, new Point(target.Bounds.Right + 30, target.Bounds.Center.Y));
        Assert.NotNull(editor.DropBox());
        editor.Release();

        Assert.Null(editor.DropBox());
        Assert.Equal(["Uno  tres", "Cuatro cincodos"], Texts(editor.Document));
        Assert.Equal("dos", editor.SelectedText());

        // Un paso de deshacer lo devuelve.
        editor.Undo();
        Assert.Equal(["Uno dos tres", "Cuatro cinco"], Texts(editor.Document));

        // Un clic sobre la selección sin moverse deja el cursor ahí.
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveHorizontal(3, extend: true, word: false);
        var selected = editor.SelectionBoxes(0).First();
        editor.Press(0, selected.Center, extend: false);
        editor.Release();
        Assert.False(editor.HasSelection);
    }
}
