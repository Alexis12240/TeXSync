using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using Mark = TeXSync.Rendering.DocumentEditor.FormattingMark;

namespace TeXSync.Tests;

/// <summary>Marcas de formato: dónde van el punto de cada espacio, la flecha de cada tabulación y el ¶ de cada párrafo.</summary>
public sealed class FormattingMarkTests
{
    public FormattingMarkTests() => Headless.Start();

    [Fact]
    public void Spaces_tabs_and_paragraph_ends_get_a_mark_each()
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with
        {
            Blocks = [new Paragraph(null, [new TextRun("uno dos\ttres")]), new Paragraph(null, [new TextRun(string.Empty)])],
        };
        var editor = new DocumentEditor(document);
        var marks = editor.FormattingMarks(0).ToList();

        Assert.Equal([Mark.Space, Mark.Tab, Mark.Paragraph, Mark.Paragraph], marks.Select(m => m.Mark));
        var (space, tab, end) = (marks[0].Box, marks[1].Box, marks[2].Box);
        Assert.True(space.Left < tab.Left && tab.Right <= end.Left);
        Assert.True(marks[3].Box.Top > end.Top); // El ¶ del párrafo vacío va en su propia línea.
    }

    [Fact]
    public void A_wrapped_paragraph_has_a_single_paragraph_mark_on_its_last_line()
    {
        var long_ = string.Join(' ', Enumerable.Repeat("palabra", 60));
        var editor = new DocumentEditor(DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(long_)])] });
        var marks = editor.FormattingMarks(0).ToList();

        Assert.Equal(59, marks.Count(m => m.Mark == Mark.Space));
        var end = Assert.Single(marks, m => m.Mark == Mark.Paragraph);
        Assert.Equal(marks.Max(m => m.Box.Top), end.Box.Top);
    }
}
