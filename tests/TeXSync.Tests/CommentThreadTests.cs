using System.IO.Compression;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Conversaciones de comentarios: responder, resolver y volver a abrir, y su paso por Word.</summary>
public sealed class CommentThreadTests
{
    public CommentThreadTests() => Headless.Start();

    private static TextPosition At(int offset) => new(BlockPath.Top(0), offset);

    private static Document Conversation()
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("uno dos tres")])] };
        (document, var first) = document.AddComment(At(4), At(7), "¿Esto va?", "Ana", "A", DateTimeOffset.UnixEpoch);
        (document, _) = document.AddComment(At(8), At(12), "Otro.", "Luis", "L", DateTimeOffset.UnixEpoch);
        (document, _) = document.ReplyToComment(first.Id, "Sí, va.", "Luis", "L", DateTimeOffset.UnixEpoch);
        return document;
    }

    private static string Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static byte[] WithPart(byte[] package, string name, string xml)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var input = new ZipArchive(new MemoryStream(package)))
        {
            foreach (var entry in input.Entries)
            {
                using var target = zip.CreateEntry(entry.FullName).Open();
                if (entry.FullName == name)
                {
                    target.Write(Encoding.UTF8.GetBytes(xml));
                }
                else
                {
                    using var source = entry.Open();
                    source.CopyTo(target);
                }
            }
        }

        return output.ToArray();
    }

    [Fact]
    public void Replies_follow_their_comment_and_resolving_closes_the_whole_thread()
    {
        var document = Conversation();
        var comments = document.Comments().Select(c => c.Comment).ToList();
        Assert.Equal(["¿Esto va?", "Sí, va.", "Otro."], comments.Select(c => c.Text));
        Assert.Equal(comments[0].Id, comments[1].ParentId);

        // Responder a una respuesta responde a la conversación.
        (document, var again) = document.ReplyToComment(comments[1].Id, "Gracias.", "Ana", "A", DateTimeOffset.UnixEpoch);
        Assert.Equal(comments[0].Id, again.ParentId);
        Assert.Equal(["¿Esto va?", "Sí, va.", "Gracias.", "Otro."], document.Comments().Select(c => c.Comment.Text));

        var resolved = document.ResolveComment(comments[1].Id, done: true);
        Assert.Equal([true, true, true, false], resolved.Comments().Select(c => c.Comment.Done));
        Assert.Equal([false, false, false, false], resolved.ResolveComment(comments[0].Id, done: false).Comments().Select(c => c.Comment.Done));

        var removed = document.RemoveComment(comments[0].Id);
        Assert.Equal(["Otro."], removed.Comments().Select(c => c.Comment.Text));
        Assert.Equal("uno dos tres", removed.Blocks[0].PlainText);
    }

    [Fact]
    public void The_editor_keeps_one_marker_per_thread_and_dims_resolved_ones()
    {
        var editor = new DocumentEditor(Conversation());
        Assert.Equal(2, editor.CommentMarkers(0).Count());
        var root = editor.AllComments[0].Comment;
        Assert.Equal(["¿Esto va?", "Sí, va."], editor.Thread(editor.AllComments[1].Comment).Select(c => c.Text));

        var boxes = editor.CommentBoxes(0).Count();
        editor.ResolveComment(root, done: true);
        Assert.True(editor.CommentMarkers(0).First().Comment.Done);
        Assert.True(editor.CommentBoxes(0).Count() < boxes);
        editor.Undo();
        Assert.False(editor.AllComments[0].Comment.Done);
    }

    [Fact]
    public void Threads_are_saved_to_Word_and_read_back()
    {
        var package = Save(Conversation().ResolveComment("0", done: true));
        Assert.Empty(SchemaErrorList(package));
        var extended = Part(package, "word/commentsExtended.xml");
        Assert.Contains("paraIdParent", extended, StringComparison.Ordinal);
        Assert.Contains("w15:done=\"1\"", extended, StringComparison.Ordinal);
        Assert.Contains("commentsExtended", Part(package, "word/_rels/document.xml.rels"), StringComparison.Ordinal);
        Assert.Contains("commentsExtended", Part(package, "[Content_Types].xml"), StringComparison.Ordinal);

        var loaded = Load(package);
        var read = loaded.Comments().Select(c => c.Comment).ToList();
        Assert.Equal([null, read[0].Id, null], read.Select(c => c.ParentId));
        Assert.Equal([true, true, false], read.Select(c => c.Done));
        Assert.Equal(package, Save(loaded));

        // Volver a abrir en el archivo ya guardado reescribe solo las marcas de resuelto.
        var reopened = Save(loaded.ResolveComment(read[0].Id, done: false));
        Assert.Empty(SchemaErrorList(reopened));
        var after = Part(reopened, "word/commentsExtended.xml");
        Assert.DoesNotContain("w15:done=\"1\"", after, StringComparison.Ordinal);
        Assert.Equal(System.Text.RegularExpressions.Regex.Matches(extended, "paraId=\"(\\w+)\"").Select(m => m.Value), System.Text.RegularExpressions.Regex.Matches(after, "paraId=\"(\\w+)\"").Select(m => m.Value));
        Assert.All(Load(reopened).Comments(), c => Assert.False(c.Comment.Done));
    }

    [Fact]
    public void A_word_thread_is_read_from_comments_extended()
    {
        var package = Save(Conversation());
        var comments = Part(package, "word/comments.xml");
        var extended = Part(package, "word/commentsExtended.xml");

        // Como lo escribe Word: con el prefijo w15 en la raíz y una entrada de un comentario que ya no existe.
        var word = extended.Replace("w15:done=\"0\"/></w15:commentsEx>", "w15:done=\"0\"/><w15:commentEx w15:paraId=\"0ABCDEF0\" w15:done=\"1\"/></w15:commentsEx>", StringComparison.Ordinal);
        var loaded = Load(WithPart(package, "word/commentsExtended.xml", word));
        Assert.Equal(loaded.Comments().First().Comment.Id, loaded.Comments().ElementAt(1).Comment.ParentId);
        Assert.Contains("paraId", comments, StringComparison.Ordinal);
    }
}
