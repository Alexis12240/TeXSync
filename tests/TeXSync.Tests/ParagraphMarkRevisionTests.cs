using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Finales de párrafo insertados y eliminados con el control de cambios, y su paso por Word.</summary>
public sealed class ParagraphMarkRevisionTests
{
    public ParagraphMarkRevisionTests() => Headless.Start();

    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static Document Blank(params string[] paragraphs) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [.. paragraphs.Select(p => new Paragraph(null, [new TextRun(p)]))] };

    private static DocumentEditor Tracked(Document document, string author = "Ana")
    {
        var editor = new DocumentEditor(document) { Author = author };
        editor.TrackChanges = true;
        editor.MoveToDocumentEdge(end: false, extend: false);
        return editor;
    }

    private static string[] Texts(Document document) => [.. document.Blocks.Select(b => b.PlainText)];

    [Fact]
    public void Enter_inserts_a_tracked_paragraph_mark_that_can_be_rejected_or_accepted()
    {
        var editor = Tracked(Blank("uno dos"));
        editor.MoveHorizontal(3, extend: false);
        editor.Enter();
        Assert.Equal(["uno", " dos"], Texts(editor.Document));
        var mark = ((Paragraph)editor.Document.Blocks[0]).MarkRevision;
        Assert.Equal((Wrapper.Insertion, "Ana"), (mark?.Kind, mark?.Author));
        Assert.Null(((Paragraph)editor.Document.Blocks[1]).MarkRevision);
        var (revision, from, to) = Assert.Single(editor.Document.Revisions());
        Assert.Equal((Wrapper.Insertion, 3, 0), (revision.Kind, from.Offset, to.Offset));
        Assert.NotEmpty(editor.RevisionBars(0));

        Assert.Equal(["uno dos"], Texts(editor.Document.ResolveAllRevisions(accept: false)));
        var accepted = editor.Document.ResolveAllRevisions(accept: true);
        Assert.Equal(["uno", " dos"], Texts(accepted));
        Assert.Empty(accepted.Revisions());

        // Borrar el final recién insertado por uno mismo lo quita de verdad.
        editor.Backspace();
        Assert.Equal(["uno dos"], Texts(editor.Document));
        Assert.Empty(editor.Document.Revisions());
    }

    [Fact]
    public void Deleting_a_paragraph_break_marks_it_until_the_change_is_resolved()
    {
        var editor = Tracked(Blank("uno", "dos", "tres"), "Luis");
        editor.MoveVertical(1, extend: false);
        editor.Backspace();
        Assert.Equal(["uno", "dos", "tres"], Texts(editor.Document));
        Assert.Equal(Wrapper.Deletion, ((Paragraph)editor.Document.Blocks[0]).MarkRevision?.Kind);
        Assert.Equal((0, 3), (editor.Caret!.Value.Paragraph.Index, editor.Caret.Value.Offset));

        // Supr al final del segundo, y aceptar el del cursor.
        editor.MoveVertical(1, extend: false);
        editor.MoveToLineEdge(end: true, extend: false);
        editor.DeleteForward();
        Assert.Equal(Wrapper.Deletion, ((Paragraph)editor.Document.Blocks[1]).MarkRevision?.Kind);
        Assert.Equal(["unodostres"], Texts(editor.Document.ResolveAllRevisions(accept: true)));
        Assert.Equal(["uno", "dos", "tres"], Texts(editor.Document.ResolveAllRevisions(accept: false)));

        var range = Blank("uno", "dos").TrackDelete(new TextPosition(BlockPath.Top(0), 1), new TextPosition(BlockPath.Top(1), 1), Editing.Revision(Wrapper.Deletion, "Luis", DateTimeOffset.UnixEpoch)).Document;
        Assert.Equal(Wrapper.Deletion, ((Paragraph)range.Blocks[0]).MarkRevision?.Kind);
        Assert.Equal(["uos"], Texts(range.ResolveAllRevisions(accept: true)));
    }

    [Fact]
    public void Paragraph_mark_revisions_are_saved_to_Word_and_read_back()
    {
        var editor = Tracked(Blank("uno dos"));
        editor.MoveHorizontal(3, extend: false);
        editor.Enter();
        var package = Save(editor.Document);
        Assert.Empty(SchemaErrorList(package));
        Assert.Contains("<w:pPr><w:rPr><w:ins ", DocumentXml(package), StringComparison.Ordinal);
        var loaded = Load(package);
        Assert.Equal((Wrapper.Insertion, "Ana"), (((Paragraph)loaded.Blocks[0]).MarkRevision?.Kind, ((Paragraph)loaded.Blocks[0]).MarkRevision?.Author));
        Assert.Equal(package, Save(loaded));

        const string Body = "<w:p><w:pPr><w:jc w:val=\"center\"/><w:rPr><w:b/><w:del w:id=\"3\" w:author=\"Luis\" w:date=\"2026-01-01T00:00:00Z\"/></w:rPr></w:pPr><w:r><w:t>uno</w:t></w:r></w:p><w:p><w:r><w:t>dos</w:t></w:r></w:p>";
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body>{Body}<w:sectPr/></w:body></w:document>";
        var word = Load(WithDocumentXml(package, xml));
        Assert.Equal(("Luis", Wrapper.Deletion), (((Paragraph)word.Blocks[0]).MarkRevision?.Author, ((Paragraph)word.Blocks[0]).MarkRevision?.Kind));

        var rejected = Save(word.ResolveAllRevisions(accept: false));
        Assert.Contains("<w:rPr><w:b /></w:rPr>", DocumentXml(rejected), StringComparison.Ordinal);
        Assert.DoesNotContain("w:del ", DocumentXml(rejected), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(rejected));
        var accepted = Save(word.ResolveAllRevisions(accept: true));
        Assert.Equal(["unodos"], Texts(Load(accepted)));
        Assert.Empty(SchemaErrorList(accepted));
    }
}
