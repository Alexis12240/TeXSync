using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Lo que se guarda de cada bloque para no recorrer el documento entero a cada tecla.</summary>
public class BlockFactsTests
{
    [Fact]
    public void Words_comments_and_changes_follow_every_edit_also_inside_tables()
    {
        var cell = new TableCell([new Paragraph(null, [new TextRun("tres palabras más")])]);
        var document = Document.Empty with { Blocks = [new Paragraph(null, [new TextRun("Hola mundo")]), new Table(null, [Length.FromPoints(200)], default, [new TableRow([cell])])] };
        Assert.Equal(5, document.Words(shapes: false));
        Assert.Empty(document.Comments());
        Assert.Empty(document.Revisions());

        var inside = document.Paragraphs().Last();
        var (typed, _) = document.InsertText(new TextPosition(inside, 0), "otras ");
        Assert.Equal(6, typed.Words(shapes: false));
        Assert.Equal(5, document.Words(shapes: false));

        var (commented, comment) = typed.AddComment(new TextPosition(inside, 0), new TextPosition(inside, 5), "nota", null, null, DateTimeOffset.UnixEpoch);
        Assert.Equal((comment, inside), Assert.Single(commented.Comments().Select(c => (c.Comment, c.From.Paragraph))));

        var marked = typed.ReplaceAt(inside, new Paragraph(null, [new TextRun("nuevo") { Wrapper = new Wrapper(Wrapper.Insertion) }]));
        Assert.Equal(inside, Assert.Single(marked.Revisions()).From.Paragraph);
    }
}
