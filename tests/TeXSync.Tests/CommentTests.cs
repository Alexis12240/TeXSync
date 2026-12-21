using System.IO.Compression;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Comentarios de revisión: se ponen sobre un tramo, se ven, se cambian, se quitan y pasan por Word.</summary>
public sealed class CommentTests
{
    public CommentTests() => Headless.Start();

    private static Document Blank(string text) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(text)])] };

    private static TextPosition At(int offset) => new(BlockPath.Top(0), offset);

    private static string Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    /// <summary>«uno dos tres» con «dos» comentado por Ana y «tres» por Luis.</summary>
    private static Document Commented()
    {
        var (document, _) = Blank("uno dos tres").AddComment(At(4), At(7), "Revisar esta palabra.", "Ana López", "AL", DateTimeOffset.UnixEpoch);
        (document, _) = document.AddComment(At(8), At(12), "Otra.", "Luis", "L", DateTimeOffset.UnixEpoch);
        return document;
    }

    [Fact]
    public void A_comment_marks_its_span_and_can_be_changed_and_removed()
    {
        var document = Commented();
        var comments = document.Comments().ToList();
        Assert.Equal(2, comments.Count);
        Assert.Equal((At(4), At(7)), (comments[0].From, comments[0].To));
        Assert.Equal("Revisar esta palabra.", comments[0].Comment.Text);
        Assert.Equal("Ana López", comments[0].Comment.Author);
        Assert.Equal("1970-01-01T00:00:00Z", comments[0].Comment.Date);
        Assert.NotEqual(comments[0].Comment.Id, comments[1].Comment.Id);
        Assert.Equal("uno dos tres", document.Blocks[0].PlainText);

        var changed = document.ChangeComment(comments[0].Comment.Id, "Mejor otra.\nY una línea más.");
        Assert.Equal("Mejor otra.\nY una línea más.", changed.Comments().First().Comment.Text);
        Assert.Same(document, document.ChangeComment(comments[0].Comment.Id, "Revisar esta palabra."));

        var removed = changed.RemoveComment(comments[0].Comment.Id);
        Assert.Single(removed.Comments());
        Assert.DoesNotContain(((Paragraph)removed.Blocks[0]).Inlines, i => i is CommentMark { Id: "0" });
        Assert.Equal("uno dos tres", removed.Blocks[0].PlainText);
    }

    [Fact]
    public void The_editor_highlights_comments_puts_a_marker_in_the_margin_and_undoes_them()
    {
        var editor = new DocumentEditor(Blank("uno dos tres"));
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveHorizontal(1, extend: false);
        editor.MoveHorizontal(1, extend: false); // Dentro de «uno»: sin selección se comenta la palabra.
        var comment = editor.AddComment("Hola.", "Ana", "A");

        Assert.NotNull(comment);
        var (_, from, to) = Assert.Single(editor.AllComments);
        Assert.Equal((0, 3), (from.Offset, to.Offset));
        Assert.NotEmpty(editor.CommentBoxes(0));
        var (marker, marked) = Assert.Single(editor.CommentMarkers(0));
        Assert.Equal(comment!.Id, marked.Id);
        Assert.True(marker.Left >= editor.Pages[0].Content.Right);
        Assert.Equal(comment.Id, editor.CommentAt(0, marker.Center)?.Id);
        Assert.Equal(comment.Id, editor.CommentAtCaret()?.Id);

        editor.ChangeComment(comment, "Adiós.");
        Assert.Equal("Adiós.", editor.AllComments[0].Comment.Text);

        editor.Undo();
        editor.Undo();
        Assert.Empty(editor.AllComments);
    }

    [Fact]
    public void New_comments_are_saved_to_Word_and_read_back()
    {
        var package = Save(Commented());
        var xml = DocumentXml(package);
        Assert.Contains("<w:commentRangeStart w:id=\"0\"/>dos", xml.Replace("<w:r><w:t>", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("commentReference w:id=\"1\"", xml, StringComparison.Ordinal);
        var comments = Part(package, "word/comments.xml");
        Assert.Contains("w:author=\"Ana López\"", comments, StringComparison.Ordinal);
        Assert.Contains("w:initials=\"AL\"", comments, StringComparison.Ordinal);
        Assert.Contains("Revisar esta palabra.", comments, StringComparison.Ordinal);
        Assert.Contains("<w:annotationRef/>", comments, StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(package));

        var loaded = Load(package);
        var read = loaded.Comments().ToList();
        Assert.Equal(2, read.Count);
        Assert.Equal(("Ana López", "AL", "Revisar esta palabra."), (read[0].Comment.Author, read[0].Comment.Initials, read[0].Comment.Text));
        Assert.Equal((At(4), At(7)), (read[0].From, read[0].To));
        Assert.Equal(package, Save(loaded));
    }

    [Fact]
    public void Editing_or_removing_an_imported_comment_leaves_the_others_byte_for_byte()
    {
        var package = Save(Commented());
        var before = Part(package, "word/comments.xml");
        var other = before[before.IndexOf("<w:comment xmlns:w", before.IndexOf("Revisar", StringComparison.Ordinal), StringComparison.Ordinal)..before.LastIndexOf("</w:comments>", StringComparison.Ordinal)];

        var loaded = Load(package);
        var first = loaded.Comments().First().Comment;
        var edited = Save(loaded.ChangeComment(first.Id, "Cambiado."));
        var comments = Part(edited, "word/comments.xml");
        Assert.Contains("Cambiado.", comments, StringComparison.Ordinal);
        Assert.DoesNotContain("Revisar", comments, StringComparison.Ordinal);
        Assert.Contains("w:author=\"Ana López\"", comments, StringComparison.Ordinal);
        Assert.Contains(other, comments, StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(edited));

        var removed = Save(loaded.RemoveComment(first.Id));
        Assert.DoesNotContain("Revisar", Part(removed, "word/comments.xml"), StringComparison.Ordinal);
        Assert.Contains(other, Part(removed, "word/comments.xml"), StringComparison.Ordinal);
        Assert.DoesNotContain($"w:id=\"{first.Id}\"", DocumentXml(removed), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(removed));
        Assert.Single(Load(removed).Comments());
    }

    [Fact]
    public void Comments_stay_out_of_LaTeX_and_copies()
    {
        var document = Commented();
        var tex = LatexFile.Export(document).Tex;
        Assert.Contains("uno dos tres", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("Revisar", tex, StringComparison.Ordinal);

        var (pasted, _) = Blank(string.Empty).Paste(At(0), document.Copy(At(0), At(12)));
        Assert.Empty(pasted.Comments());
        Assert.Equal("uno dos tres", pasted.Blocks[0].PlainText);
    }
}
