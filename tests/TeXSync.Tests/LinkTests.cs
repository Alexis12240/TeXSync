using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Vínculos: se ponen, se cambian, se quitan, se siguen y pasan a Word, LaTeX y HTML.</summary>
public sealed class LinkTests
{
    public LinkTests() => Headless.Start();

    private const string Address = "https://texsync.org/";

    private static TextPosition At(int offset, int block = 0) => new(BlockPath.Top(block), offset);

    private static Document Blank(params Block[] blocks) => DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [.. blocks] };

    private static Document Text(string text) => Blank(new Paragraph(null, [new TextRun(text, new RunFormat(Bold: true))]));

    private static string Part(byte[] package, string name)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static List<Inline> Inlines(Document document, int block = 0) => [.. ((Paragraph)document.Blocks[block]).Inlines];

    private static void Move(DocumentEditor editor, int steps)
    {
        for (var i = 0; i < Math.Abs(steps); i++)
        {
            editor.MoveHorizontal(Math.Sign(steps), extend: false);
        }
    }

    [Fact]
    public void A_link_wraps_part_of_a_run_and_is_found_from_any_position_in_it()
    {
        var linked = Text("Visita la página hoy").SetLink(At(10), At(16), Address);

        var inlines = Inlines(linked);
        Assert.Equal(["Visita la ", "página", " hoy"], inlines.Select(i => i.PlainText));
        Assert.Equal(Address, inlines[1].Wrapper!.Target);
        Assert.Null(inlines[0].Wrapper);
        Assert.All(inlines.OfType<TextRun>(), r => Assert.True(r.Format.Bold));

        Assert.Equal((At(10), At(16), Address), linked.LinkAt(At(13)));
        Assert.Equal((At(10), At(16), Address), linked.LinkAt(At(16))); // Al final del vínculo.
        Assert.Null(linked.LinkAt(At(5)));

        // Cambiar la dirección de una parte no parte el vínculo en vínculos sueltos del mismo sitio.
        var moved = linked.SetLink(At(10), At(16), "https://otro.org");
        Assert.Equal("https://otro.org", moved.LinkAt(At(12))!.Value.Target);

        var removed = linked.RemoveLink(At(10), At(16));
        Assert.All(Inlines(removed), i => Assert.Null(i.Wrapper));
        Assert.Equal("Visita la página hoy", removed.Blocks[0].PlainText);
    }

    [Fact]
    public void A_new_link_is_saved_to_Word_looking_like_a_link_and_read_back()
    {
        var package = Save(Text("Visita la página hoy").SetLink(At(10), At(16), Address));
        var xml = DocumentXml(package);
        Assert.Contains("<w:hyperlink", xml, StringComparison.Ordinal);
        Assert.Contains("<w:rStyle w:val=\"Hyperlink\" />", xml, StringComparison.Ordinal);
        Assert.DoesNotContain("0563C1", xml, StringComparison.Ordinal);

        // El documento nuevo no tenía el estilo: se añade, como hace Word.
        Assert.Contains("w:styleId=\"Hyperlink\"", Part(package, "word/styles.xml"), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(package));

        var loaded = DocxFile.Load(new MemoryStream(package));
        Assert.Equal((At(10), At(16), Address), loaded.LinkAt(At(11)));
    }

    [Fact]
    public void Removing_an_imported_link_drops_the_hyperlink_and_its_style_and_keeps_the_rest()
    {
        var package = Save(Text("uno dos tres").SetLink(At(4), At(7), Address));
        var loaded = DocxFile.Load(new MemoryStream(package));
        Assert.NotNull(loaded.LinkAt(At(5)));

        var saved = Save(loaded.RemoveLink(At(4), At(7)));
        var after = DocumentXml(saved);
        Assert.DoesNotContain("hyperlink", after, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<w:b />", after, StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(saved));
    }

    [Fact]
    public void Links_go_to_LaTeX_and_HTML()
    {
        var document = Text("Visita la página hoy").SetLink(At(10), At(16), Address);

        Assert.Contains("\\href{https://texsync.org/}{", LatexFile.Export(document).Tex, StringComparison.Ordinal);
        Assert.Contains("href=\"https://texsync.org/\"", HtmlWriter.Write(document.Copy(At(0), At(20))), StringComparison.Ordinal);
    }

    [Fact]
    public void The_editor_inserts_edits_removes_and_follows_links()
    {
        var editor = new DocumentEditor(Blank(
            new Paragraph(null, [new TextRun("Ver ")]),
            new Paragraph(null, [new Bookmark("destino"), new TextRun("Aquí"), new Bookmark("destino", IsEnd: true)])));

        // Sin selección: escribe el texto como vínculo.
        Move(editor, 4);
        Assert.Equal((string.Empty, string.Empty, true), editor.LinkDraft());
        editor.SetLink("el sitio", Address);
        Assert.Equal("Ver el sitio", editor.Document.Blocks[0].PlainText);
        Assert.Equal(Address, editor.LinkAtCaret());

        // Con el cursor en el vínculo, se edita entero: texto y dirección.
        Move(editor, -2);
        Assert.Equal(("el sitio", Address, true), editor.LinkDraft());
        editor.SetLink("la sección", "#destino");
        Assert.Equal("Ver la sección", editor.Document.Blocks[0].PlainText);
        Assert.Equal("#destino", editor.LinkAtCaret());

        Assert.True(editor.GoToBookmark("destino"));
        Assert.Equal(At(0, 1), editor.Caret);
        Assert.False(editor.GoToBookmark("no-existe"));

        editor.MoveToDocumentEdge(end: false, extend: false);
        Move(editor, 6);
        editor.RemoveLink();
        Assert.Null(editor.LinkAtCaret());
        Assert.All(Inlines(editor.Document), i => Assert.Null(i.Wrapper));

        editor.Undo();
        Assert.Equal("#destino", editor.LinkAtCaret());
    }
}
