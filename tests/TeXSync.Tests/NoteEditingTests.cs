using System.IO.Compression;
using Avalonia;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Notas al pie y al final: se insertan, su texto se edita en la página y pasan a Word y LaTeX.</summary>
public sealed class NoteEditingTests
{
    public NoteEditingTests() => Headless.Start();

    private static Document Blank(string text) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(text)])] };

    private static DocumentEditor EditorAtEnd(Document document)
    {
        var editor = new DocumentEditor(document);
        editor.MoveToDocumentEdge(end: true, extend: false);
        return editor;
    }

    private static string NoteText(Document document, int index = 0) =>
        string.Join("\n", document.Notes().ElementAt(index).Note.Blocks.Select(b => b.PlainText));

    private static string Part(byte[] package, string name)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    /// <summary>Un punto en medio de la primera línea del texto de una nota, en su página.</summary>
    private static (int Page, Point Point) NotePoint(DocumentEditor editor)
    {
        for (var page = 0; page < editor.Pages.Length; page++)
        {
            if (editor.Pages[page].Items.OfType<NotesPrimitive>().SelectMany(n => n.Items).OfType<TextPrimitive>().FirstOrDefault() is { } line)
            {
                return (page, line.Bounds.Center);
            }
        }

        throw new InvalidOperationException("No hay notas en la página.");
    }

    [Fact]
    public void A_new_footnote_takes_the_footnote_style_and_its_text_goes_back_to_its_call()
    {
        var document = Blank("Texto");
        var (inserted, note) = document.InsertNote(new TextPosition(BlockPath.Top(0), 5), atEnd: false);
        var call = Assert.Single(inserted.Notes());
        Assert.Same(note, call.Note);
        Assert.Equal(Editing.FootnoteTextStyle, ((Paragraph)note.Blocks[0]).StyleId);

        var text = inserted.NoteDocument(note);
        var (typed, _) = text.InsertText(text.Start()!.Value, "Fuente: INEGI.");
        var (whole, edited) = inserted.WithNote(note, typed);
        Assert.Equal("Fuente: INEGI.", NoteText(whole));
        Assert.Same(edited, whole.Notes().Single().Note);
        Assert.Equal("Texto", whole.Blocks[0].PlainText);
    }

    [Fact]
    public void The_editor_inserts_a_note_types_in_it_and_clicks_in_and_out_of_it()
    {
        var editor = EditorAtEnd(Blank("Texto con nota"));
        editor.InsertNote(atEnd: false);
        Assert.True(editor.InNote);

        editor.Type("Fuente: INEGI.");
        Assert.Equal("Fuente: INEGI.", NoteText(editor.Whole));
        Assert.Equal("Texto con nota", editor.Whole.Blocks[0].PlainText);

        // La nota se ve al pie, marcada como suya para editarla en la página.
        var notes = Assert.Single(editor.Pages[0].Items.OfType<NotesPrimitive>());
        Assert.Same(editor.Whole.Notes().Single().Note, Assert.Single(notes.Owners).Note);

        // Un clic en el cuerpo vuelve a él; uno en el texto de la nota entra otra vez.
        editor.Press(0, new Point(200, 110), extend: false);
        editor.Release();
        Assert.False(editor.InNote);
        var (page, point) = NotePoint(editor);
        editor.Press(page, point, extend: false);
        editor.Release();
        Assert.True(editor.InNote);
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Type(" 2020");
        Assert.Equal("Fuente: INEGI. 2020", NoteText(editor.Whole));

        // Deshacer también sale de la nota cuando se deshace su creación.
        editor.Undo();
        Assert.Equal("Fuente: INEGI.", NoteText(editor.Whole));
        editor.Undo();
        editor.Undo();
        Assert.Empty(editor.Whole.Notes());
        Assert.False(editor.InNote);
    }

    [Fact]
    public void An_endnote_goes_at_the_end_and_breaks_are_not_allowed_in_notes()
    {
        var editor = EditorAtEnd(Blank("Texto"));
        editor.InsertNote(atEnd: true);
        editor.Type("Al final.");
        editor.PageBreak();
        Assert.Equal("Al final.", NoteText(editor.Whole));
        Assert.True(editor.Whole.Notes().Single().Note.AtEnd);
        Assert.Equal(Editing.EndnoteTextStyle is var style && editor.Whole.Styles.Paragraphs.ContainsKey(style) ? style : null,
            ((Paragraph)editor.Whole.Notes().Single().Note.Blocks[0]).StyleId);
    }

    [Fact]
    public void New_and_edited_notes_are_saved_to_Word()
    {
        var editor = EditorAtEnd(Blank("Texto"));
        editor.InsertNote(atEnd: false);
        editor.Type("Primera versión.");
        var package = Save(editor.Whole);
        Assert.Empty(SchemaErrorList(package));
        Assert.Contains("Primera versión.", Part(package, "word/footnotes.xml"), StringComparison.Ordinal);

        // Abierta de nuevo, se edita en la página y se guarda sin dejar la versión vieja.
        var loaded = Load(package);
        Assert.Equal("Primera versión.", NoteText(loaded).Trim());
        var again = new DocumentEditor(loaded);
        again.EnterNote(loaded.Notes().Single().Note);
        again.MoveToDocumentEdge(end: false, extend: false);
        for (var i = 0; i < "Primera".Length; i++)
        {
            again.MoveHorizontal(1, extend: true);
        }

        again.Type("Segunda");
        Assert.Equal("Segunda versión.", NoteText(again.Whole).Trim());
        var saved = Save(again.Whole);
        Assert.Empty(SchemaErrorList(saved));
        var footnotes = Part(saved, "word/footnotes.xml");
        Assert.Contains("Segunda", footnotes, StringComparison.Ordinal);
        Assert.DoesNotContain("Primera", footnotes, StringComparison.Ordinal);
        Assert.Equal("Segunda versión.", NoteText(Load(saved)).Trim());
    }

    [Fact]
    public void Editing_one_imported_note_leaves_the_others_byte_for_byte()
    {
        var editor = EditorAtEnd(Blank("Uno"));
        editor.InsertNote(atEnd: false);
        editor.Type("Nota uno.");
        editor.CloseNote();
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Type(" dos");
        editor.InsertNote(atEnd: false);
        editor.Type("Nota dos.");
        var package = Save(editor.Whole);
        var before = Part(package, "word/footnotes.xml");
        var second = before[before.IndexOf("<w:footnote xmlns:w", before.IndexOf("Nota uno.", StringComparison.Ordinal), StringComparison.Ordinal)..before.LastIndexOf("</w:footnotes>", StringComparison.Ordinal)];
        Assert.Contains("Nota dos.", second, StringComparison.Ordinal);

        var loaded = Load(package);
        var again = new DocumentEditor(loaded);
        again.EnterNote(loaded.Notes().First().Note);
        again.Type(" Editada.");
        var after = Part(Save(again.Whole), "word/footnotes.xml");
        Assert.Contains("Nota uno. Editada.", after, StringComparison.Ordinal);
        Assert.Contains(second, after, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_note_goes_to_LaTeX_as_a_footnote()
    {
        var editor = EditorAtEnd(Blank("Texto"));
        editor.InsertNote(atEnd: false);
        editor.Type("Una nota.");
        Assert.Contains("Texto\\footnote{Una nota.}", LatexFile.Export(editor.Whole).Tex, StringComparison.Ordinal);
    }
}
