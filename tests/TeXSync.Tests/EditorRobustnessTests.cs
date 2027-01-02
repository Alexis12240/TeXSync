using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Órdenes corrientes, una detrás de otra, que cerraban TeXSync o dejaban un documento que no se podía guardar.</summary>
public sealed class EditorRobustnessTests
{
    public EditorRobustnessTests() => Headless.Start();

    private static Document Blank(params string[] texts) =>
        Packages.Load(Packages.Save(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [.. texts.Select(t => new Paragraph(null, [new TextRun(t)]))] }));

    private static DocumentEditor AtEnd(Document document)
    {
        var editor = new DocumentEditor(document) { AutoCorrecting = false };
        editor.MoveToDocumentEdge(end: true, extend: false);
        return editor;
    }

    private static string Text(DocumentEditor editor) => string.Join('\n', editor.Document.Blocks.Select(b => b.PlainText));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_emoji_is_erased_whole_and_the_cursor_never_stops_inside(bool tracking)
    {
        var editor = AtEnd(Blank("a😀"));
        editor.TrackChanges = tracking;
        editor.Type("👨‍👩‍👧");
        editor.Backspace();
        Assert.Equal("a😀", Text(editor));

        editor.MoveHorizontal(-1, extend: false);
        Assert.Equal(1, editor.Caret!.Value.Offset);
        editor.MoveHorizontal(1, extend: false);
        Assert.Equal(3, editor.Caret!.Value.Offset);
        editor.MoveHorizontal(-1, extend: false);
        editor.TrackChanges = false;
        editor.DeleteForward();
        Assert.Equal("a", Text(editor));
    }

    [Fact]
    public void Backspace_takes_only_the_accent_written_apart()
    {
        var editor = AtEnd(Blank("cafe\u0301"));
        editor.Backspace();
        Assert.Equal("cafe", Text(editor));
    }

    [Fact]
    public void A_header_opened_from_a_note_goes_back_to_the_body()
    {
        var editor = AtEnd(Blank("Uno", "Dos"));
        editor.InsertNote(atEnd: false);
        editor.Type("Nota");
        editor.Enter();
        editor.Type("de tres");
        editor.Enter();
        editor.EditHeaderFooter(0, footer: false);
        editor.CloseHeaderFooter();

        Assert.False(editor.InNote);
        editor.Type("!");
        Assert.Equal("Dos", editor.Document.Blocks[1].PlainText[..3]);
        Assert.EndsWith("!", editor.Document.Blocks[1].PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void Undoing_what_was_under_a_header_still_lets_it_close()
    {
        var editor = AtEnd(Blank("Uno"));
        editor.EditHeaderFooter(0, footer: false);
        editor.CloseHeaderFooter();
        editor.Enter();
        editor.Type("Dos");
        editor.EditHeaderFooter(0, footer: false);
        editor.Undo();
        editor.Undo();
        editor.CloseHeaderFooter();
        Assert.Equal("Uno", Text(editor));
    }

    [Fact]
    public void A_table_is_sorted_with_the_cursor_in_a_cell_of_several_paragraphs()
    {
        var editor = new DocumentEditor(Blank(string.Empty)) { AutoCorrecting = false };
        editor.InsertTable(2, 1);
        editor.Type("z");
        editor.Enter();
        editor.Type("z");
        editor.SortTable(0, descending: false, header: false, System.Globalization.CultureInfo.InvariantCulture);

        var table = editor.Document.Blocks.OfType<Table>().Single();
        Assert.Equal(["", "z\nz"], table.Rows.Select(r => string.Join('\n', r.Cells[0].Blocks.Select(b => b.PlainText))));
        editor.Type("a");
    }

    [Fact]
    public void A_drop_cap_without_its_paragraph_is_removed_and_the_table_after_it_stays()
    {
        var capital = new Paragraph(null, [new TextRun("E")]) { Format = ParagraphFormat.None with { DropCap = new DropCap(3) } };
        var table = new Table(null, [Length.FromInches(1)], new BorderSet(), [new TableRow([new TableCell([new Paragraph(null, [new TextRun("dato")])])])]);
        var document = Blank("x") with { Blocks = [capital, table, new Paragraph(null, [])] };
        var at = new TextPosition(BlockPath.Top(0), 1);

        var (without, _) = document.SetDropCap(at, null);
        Assert.Null(((Paragraph)without.Blocks[0]).Format.DropCap);
        Assert.Equal("dato", without.Blocks[1].PlainText.Trim());

        (without, _) = (document with { Blocks = [capital] }).SetDropCap(at, null);
        Assert.Equal("E", Assert.Single(without.Blocks).PlainText);
    }

    [Fact]
    public void Rejecting_everything_takes_away_an_inserted_text_box_with_changes_inside()
    {
        var mark = new Wrapper(Wrapper.Insertion) { Author = "Ana" };
        var editor = AtEnd(Blank("Uno"));
        editor.InsertShape(Editing.NewShape(ShapeGeometry.Rectangle) with { Blocks = [new Paragraph(null, [new TextRun("a") { Wrapper = mark }])] });
        var paragraph = (Paragraph)editor.Document.Blocks[0];
        var document = editor.Document with { Blocks = [paragraph with { Inlines = [.. paragraph.Inlines.Select(i => i is PreservedInline ? i with { Wrapper = mark } : i)] }] };

        var left = (Paragraph)document.ResolveAllRevisions(accept: false).Blocks[0];
        Assert.Equal("Uno", left.PlainText);
        Assert.DoesNotContain(left.Inlines, i => i is PreservedInline);
    }

    [Fact]
    public void Text_copied_between_the_body_and_a_text_box_is_the_text_that_is_saved()
    {
        // Un archivo con varios párrafos y un cuadro: los orígenes de uno no valen en el otro.
        var made = AtEnd(Blank("Cero", "Uno", "Dos", "Tres"));
        made.InsertShape(Editing.NewShape(ShapeGeometry.Rectangle) with { Blocks = [new Paragraph(null, [new TextRun("dentro")])] });
        var document = Packages.Load(Packages.Save(made.Whole));
        var box = document.AllParagraphs().Single(p => p.Steps.Length > 1);

        var body = new TextPosition(BlockPath.Top(3), 0);
        var (into, _) = document.Paste(new TextPosition(box, 6), document.Copy(body, body with { Offset = 4 }));
        Assert.Equal("dentroTres", Saved(into, box));

        var (outside, _) = document.Paste(body, document.Copy(new TextPosition(box, 0), new TextPosition(box, 6)));
        Assert.Equal("dentroTres", Saved(outside, BlockPath.Top(3)));

        static string Saved(Document document, BlockPath path) => Packages.Load(Packages.Save(document)).BlockAt(path).PlainText;
    }

    [Fact]
    public void Updating_an_index_that_is_left_empty_still_leaves_where_to_write()
    {
        var document = Blank("x") with { Blocks = [new Paragraph(null, []) { Field = Editing.DefaultContents }] };
        var editor = new DocumentEditor(document);
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.UpdateContents();
        editor.Type("a");
        Assert.Equal("a", Text(editor));
    }
}
