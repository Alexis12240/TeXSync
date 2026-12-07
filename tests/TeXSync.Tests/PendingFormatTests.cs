using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Formato elegido sin selección: se aplica a lo que se escribe a continuación, como en Word.</summary>
public sealed class PendingFormatTests
{
    public PendingFormatTests() => Headless.Start();

    private static DocumentEditor Open() => new(new Document([new Paragraph(null, [new TextRun("Hola")])]));

    [Fact]
    public void Font_size_and_bold_chosen_without_selection_apply_to_the_next_typed_text()
    {
        var editor = Open();
        editor.MoveHorizontal(1, extend: false, word: true);
        var end = new TextPosition(BlockPath.Top(0), 4);
        Assert.Equal(end, editor.Caret);

        editor.SetFont("Consolas");
        editor.SetSize(20);
        editor.ToggleFormat(FormatToggle.Bold);

        // Nada cambia hasta escribir, pero la cinta ya muestra el formato elegido.
        Assert.Equal("Hola", editor.Document.Blocks[0].PlainText);
        Assert.Equal(new RunFormat(Bold: true, Font: "Consolas", Size: 20), editor.CurrentFormat);

        editor.Type(" mundo");
        editor.Type("!");

        var runs = ((Paragraph)editor.Document.Blocks[0]).Inlines.OfType<TextRun>().ToList();
        Assert.Equal(["Hola", " mundo!"], runs.Select(r => r.Text));
        Assert.Equal(default, runs[0].Format);
        Assert.Equal(new RunFormat(Bold: true, Font: "Consolas", Size: 20), runs[1].Format);
    }

    [Fact]
    public void Moving_the_caret_forgets_the_pending_format()
    {
        var editor = Open();
        editor.MoveHorizontal(1, extend: false, word: true);
        editor.ToggleFormat(FormatToggle.Italic);

        editor.MoveHorizontal(-1, extend: false);
        editor.MoveHorizontal(1, extend: false);
        editor.Type("s");

        var run = Assert.Single(((Paragraph)editor.Document.Blocks[0]).Inlines.OfType<TextRun>());
        Assert.Equal("Holas", run.Text);
        Assert.False(run.Format.Italic);
    }
}
