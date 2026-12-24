using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Control de cambios: registrar lo escrito y lo borrado, aceptarlo o rechazarlo, y guardarlo en Word.</summary>
public sealed class TrackChangesTests
{
    public TrackChangesTests() => Headless.Start();

    private static DocumentEditor Editor(string text = "uno dos")
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(text)])] };
        return new DocumentEditor(document) { Author = "Ana" };
    }

    private static string Text(DocumentEditor editor) => editor.Document.Blocks[0].PlainText;

    /// <summary>Texto de cada cambio con su clase: «+» insertado, «-» eliminado (los tramos seguidos de la misma clase se juntan).</summary>
    private static string Marked(DocumentEditor editor)
    {
        var text = new System.Text.StringBuilder();
        string? open = null;
        foreach (var inline in ((Paragraph)editor.Document.Blocks[0]).Inlines)
        {
            var kind = Editing.RevisionOf(inline.Wrapper)?.Kind switch { Wrapper.Insertion => "+", Wrapper.Deletion => "-", _ => null };
            if (kind != open)
            {
                text.Append(open is null ? string.Empty : "]").Append(kind is null ? string.Empty : kind + "[");
                open = kind;
            }

            text.Append(inline.PlainText);
        }

        return text.Append(open is null ? string.Empty : "]").ToString();
    }

    [Fact]
    public void Typing_and_deleting_leave_insertions_and_deletions()
    {
        var editor = Editor();
        editor.TrackChanges = true;
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Type(" tres");
        Assert.Equal("uno dos+[ tres]", Marked(editor));

        // Borrar lo propio lo quita de verdad; borrar lo que ya estaba lo tacha.
        editor.Backspace();
        Assert.Equal("uno dos+[ tre]", Marked(editor));
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.DeleteForward();
        editor.DeleteForward();
        Assert.Equal("-[un]o dos+[ tre]", Marked(editor));
        Assert.Equal(new TextPosition(BlockPath.Top(0), 2), editor.Caret);

        // Escribir sobre una selección: lo seleccionado queda eliminado y lo nuevo, insertado.
        editor.MoveHorizontal(1, extend: false);
        editor.MoveHorizontal(1, extend: false);
        editor.MoveHorizontal(1, extend: true);
        editor.MoveHorizontal(1, extend: true);
        editor.MoveHorizontal(1, extend: true);
        editor.Type("X");
        Assert.Equal("-[un]o -[dos]+[X tre]", Marked(editor));
        Assert.All(editor.AllRevisions(), r => Assert.Equal("Ana", r.Revision.Author));
    }

    [Fact]
    public void Accepting_or_rejecting_everything_gives_the_new_or_the_old_text()
    {
        var editor = Editor();
        editor.TrackChanges = true;
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveHorizontal(1, extend: true, word: true);
        editor.Type("UNO");
        Assert.Equal(2, editor.AllRevisions().Count);

        var tracked = editor.Document;
        editor.ResolveAllRevisions(accept: true);
        Assert.Equal("UNOdos", Text(editor)); // La palabra seleccionada lleva su espacio, como en Word.
        Assert.Empty(editor.AllRevisions());

        editor.Undo();
        Assert.Same(tracked, editor.Document);
        editor.ResolveAllRevisions(accept: false);
        Assert.Equal("uno dos", Text(editor));
        Assert.Empty(editor.AllRevisions());
    }

    [Fact]
    public void One_change_is_accepted_at_the_caret_and_the_next_one_is_selected()
    {
        var editor = Editor();
        editor.TrackChanges = true;
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.Type("A");
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Type("Z");
        Assert.Equal("+[A]uno dos+[Z]", Marked(editor));

        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.ResolveRevision(accept: false);
        Assert.Equal("uno dos+[Z]", Marked(editor));
        Assert.True(editor.HasSelection); // Pasa al siguiente cambio, como en Word.

        editor.ResolveRevision(accept: true);
        Assert.Equal("uno dosZ", Marked(editor));
    }

    [Fact]
    public void Changes_and_the_setting_are_saved_to_Word_and_read_back()
    {
        var editor = Editor();
        editor.TrackChanges = true;
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.DeleteForward();
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Type("!");

        var bytes = Save(editor.Document);
        var xml = DocumentXml(bytes);
        Assert.Matches("<w:del w:id=\"\\d+\" w:author=\"Ana\" w:date=\"\\d{4}-\\d\\d-\\d\\dT\\d\\d:\\d\\d:00Z\"><w:r><w:delText>u</w:delText></w:r></w:del>", xml);
        Assert.Matches("<w:ins w:id=\"\\d+\" w:author=\"Ana\"[^>]*><w:r><w:t>!</w:t></w:r></w:ins>", xml);
        Assert.Empty(SchemaErrorList(bytes));

        var loaded = Load(bytes);
        Assert.True(loaded.TrackRevisions);
        var revisions = loaded.Revisions().ToList();
        Assert.Equal([Wrapper.Deletion, Wrapper.Insertion], revisions.Select(r => r.Revision.Kind));
        Assert.All(revisions, r => Assert.Equal("Ana", r.Revision.Author));

        // Aceptarlos todos en el archivo leído deja el texto limpio y sin marcas al guardar.
        var accepted = Save(loaded.ResolveAllRevisions(accept: true) with { TrackRevisions = false });
        Assert.DoesNotContain("<w:ins", DocumentXml(accepted), StringComparison.Ordinal);
        Assert.DoesNotContain("<w:del ", DocumentXml(accepted), StringComparison.Ordinal);
        Assert.Equal("no dos!", Load(accepted).Blocks[0].PlainText);
        Assert.False(Load(accepted).TrackRevisions);
    }
}
