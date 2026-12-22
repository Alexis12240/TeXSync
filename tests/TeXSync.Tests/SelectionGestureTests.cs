using Avalonia;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Doble clic selecciona la palabra, triple clic el párrafo y arrastrar después crece por unidades.</summary>
public sealed class SelectionGestureTests
{
    public SelectionGestureTests() => Headless.Start();

    private static DocumentEditor Open() => new(new Document(
    [
        new Paragraph(null, [new TextRun("Hola mundo, adiós")]),
        new Paragraph(null, [new TextRun("Segundo párrafo aquí")]),
    ]));

    /// <summary>Punto en medio del carácter <paramref name="offset"/> del párrafo <paramref name="paragraph"/>.</summary>
    private static Point At(DocumentEditor editor, int paragraph, int offset)
    {
        var line = editor.Pages[0].Items.OfType<TextPrimitive>().First(l => l.Path.SequenceEqual([paragraph]));
        return new Point((line.XOf(offset) + line.XOf(offset + 1)) / 2, line.Bounds.Center.Y);
    }

    /// <summary>Punto justo en el hueco anterior al carácter <paramref name="offset"/>.</summary>
    private static Point Edge(DocumentEditor editor, int paragraph, int offset)
    {
        var line = editor.Pages[0].Items.OfType<TextPrimitive>().First(l => l.Path.SequenceEqual([paragraph]));
        return new Point(line.XOf(offset), line.Bounds.Center.Y);
    }

    [Fact]
    public void Double_click_selects_the_word_and_its_trailing_space()
    {
        var editor = Open();

        editor.Press(0, At(editor, 0, 1), extend: false, clicks: 2);
        Assert.Equal("Hola ", editor.SelectedText());

        // Sin espacio detrás (la sigue una coma), solo la palabra.
        editor.Press(0, At(editor, 0, 7), extend: false, clicks: 2);
        Assert.Equal("mundo", editor.SelectedText());

        // Sobre un signo, el signo.
        editor.Press(0, At(editor, 0, 10), extend: false, clicks: 2);
        Assert.Equal(",", editor.SelectedText());
    }

    [Fact]
    public void Triple_click_selects_the_whole_paragraph()
    {
        var editor = Open();

        editor.Press(0, At(editor, 1, 4), extend: false, clicks: 3);

        Assert.Equal("Segundo párrafo aquí", editor.SelectedText());
    }

    [Fact]
    public void Dragging_after_a_double_click_extends_by_whole_words()
    {
        var editor = Open();

        editor.Press(0, At(editor, 0, 7), extend: false, clicks: 2);
        editor.Drag(0, At(editor, 1, 2));
        Assert.Equal("mundo, adiós\nSegundo ", editor.SelectedText());

        // Hacia atrás, desde el final de la palabra inicial hasta el principio de la que queda bajo el puntero.
        editor.Drag(0, At(editor, 0, 2));
        Assert.Equal("Hola mundo", editor.SelectedText());
        editor.Release();
    }

    [Fact]
    public void Shift_click_still_extends_and_a_single_click_collapses()
    {
        var editor = Open();

        editor.Press(0, Edge(editor, 0, 0), extend: false);
        editor.Press(0, Edge(editor, 1, 0), extend: true);
        Assert.Equal("Hola mundo, adiós\n", editor.SelectedText());

        // Dentro de la selección el clic podría empezar a arrastrarla: se reduce al soltar sin moverse, como en Word.
        editor.Press(0, At(editor, 0, 3), extend: false);
        editor.Release();
        Assert.False(editor.HasSelection);
    }

    [Fact]
    public void Right_click_on_the_selection_keeps_it_and_elsewhere_moves_the_caret()
    {
        var editor = Open();
        editor.Press(0, At(editor, 0, 7), extend: false, clicks: 2);

        editor.PressSecondary(0, At(editor, 0, 8));
        Assert.Equal("mundo", editor.SelectedText());

        editor.PressSecondary(0, Edge(editor, 1, 3));
        Assert.False(editor.HasSelection);
        Assert.Equal(new TextPosition(BlockPath.Top(1), 3), editor.Caret);
    }

    [Fact]
    public void Double_click_in_the_header_area_still_enters_the_header()
    {
        var editor = Open();
        var header = editor.Pages[0].AreaOf(footer: false);

        Assert.True(editor.DoubleClick(0, header.Center));
        Assert.True(editor.InHeaderFooter);
        Assert.False(editor.DoubleClick(0, header.Center));

        // En el cuerpo, el doble clic sale del encabezado; ya en el cuerpo, selecciona la palabra.
        Assert.True(editor.DoubleClick(0, At(editor, 0, 1)));
        Assert.False(editor.InHeaderFooter);
        Assert.False(editor.DoubleClick(0, At(editor, 0, 1)));
        editor.Press(0, At(editor, 0, 1), extend: false, clicks: 2);
        Assert.Equal("Hola ", editor.SelectedText());
    }
}
