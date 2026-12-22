using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Cambios de formato con el control de cambios: se marcan, se aceptan o rechazan y pasan por Word (w:rPrChange).</summary>
public sealed class FormatRevisionTests
{
    public FormatRevisionTests() => Headless.Start();

    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static Document Blank(string text) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(text)])] };

    private static TextPosition At(int offset) => new(BlockPath.Top(0), offset);

    private static TextRun[] Runs(Document document) => [.. ((Paragraph)document.Blocks[0]).Inlines.OfType<TextRun>()];

    private static readonly Wrapper Ana = Editing.Revision(Wrapper.Formatting, "Ana", DateTimeOffset.UnixEpoch);

    [Fact]
    public void A_tracked_format_change_remembers_the_old_format_until_accepted_or_rejected()
    {
        var plain = Blank("uno dos");
        var bold = plain.ToggleFormat(At(0), At(3), FormatToggle.Bold).MarkFormatChanges(plain, At(0), At(3), Ana);
        var run = Runs(bold)[0];
        Assert.Equal(("uno", true), (run.Text, run.Format.Bold));
        Assert.Equal(new FormatRevision(default) { Author = "Ana", Date = "1970-01-01T00:00:00Z" }, run.FormatChange);
        Assert.Null(Runs(bold)[1].FormatChange);
        var (revision, from, to) = Assert.Single(bold.Revisions());
        Assert.Equal((Wrapper.Formatting, "Ana", 0, 3), (revision.Kind, revision.Author, from.Offset, to.Offset));

        // Un segundo cambio conserva el formato del principio; volver a él quita el cambio.
        var italic = bold.ToggleFormat(At(0), At(3), FormatToggle.Italic).MarkFormatChanges(bold, At(0), At(3), Ana);
        Assert.Equal(default, Runs(italic)[0].FormatChange!.Previous);
        var undone = italic.SetFormat(At(0), At(3), default);
        Assert.Null(Runs(undone.MarkFormatChanges(italic, At(0), At(3), Ana))[0].FormatChange);

        var accepted = bold.ResolveAllRevisions(accept: true);
        Assert.Equal((true, (FormatRevision?)null), (Runs(accepted)[0].Format.Bold, Runs(accepted)[0].FormatChange));
        var rejected = bold.ResolveRevisions(At(0), At(3), accept: false);
        Assert.Equal((false, (FormatRevision?)null), (Runs(rejected)[0].Format.Bold, Runs(rejected)[0].FormatChange));
        Assert.Empty(rejected.Revisions());
    }

    [Fact]
    public void The_editor_tracks_formatting_and_shows_a_change_bar()
    {
        var editor = new DocumentEditor(Blank("uno dos")) { Author = "Ana" };
        editor.TrackChanges = true;
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveHorizontal(3, extend: true);
        Assert.Empty(editor.RevisionBars(0));
        editor.ToggleFormat(FormatToggle.Bold);
        Assert.Equal("Ana", Runs(editor.Document)[0].FormatChange?.Author);
        var bar = Assert.Single(editor.RevisionBars(0));
        Assert.True(bar.Right < editor.Pages[0].Content.Left);
        Assert.Equal(Wrapper.Formatting, editor.RevisionAtCaret()?.Revision.Kind);
    }

    [Fact]
    public void Format_changes_are_saved_to_Word_and_read_back()
    {
        var plain = Blank("uno dos");
        var package = Save(plain.ToggleFormat(At(0), At(3), FormatToggle.Bold).MarkFormatChanges(plain, At(0), At(3), Ana));
        Assert.Empty(SchemaErrorList(package));
        Assert.Contains("<w:rPrChange", DocumentXml(package), StringComparison.Ordinal);

        var loaded = Load(package);
        Assert.Equal((true, "Ana"), (Runs(loaded)[0].Format.Bold, Runs(loaded)[0].FormatChange?.Author));
        Assert.Equal(package, Save(loaded));

        var accepted = Save(loaded.ResolveAllRevisions(accept: true));
        Assert.DoesNotContain("rPrChange", DocumentXml(accepted), StringComparison.Ordinal);
        Assert.Contains("<w:b />", DocumentXml(accepted), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(accepted));
    }

    [Fact]
    public void A_word_format_change_is_read_and_can_be_rejected()
    {
        const string Run = "<w:r><w:rPr><w:b/><w:rPrChange w:id=\"7\" w:author=\"Luis\" w:date=\"2026-01-01T00:00:00Z\"><w:rPr><w:i/></w:rPr></w:rPrChange></w:rPr><w:t>hola</w:t></w:r>";
        var xml = $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document {Namespaces}><w:body><w:p>{Run}<w:r><w:t xml:space=\"preserve\"> mundo</w:t></w:r></w:p><w:sectPr/></w:body></w:document>";
        var package = WithDocumentXml(Save(Blank(string.Empty)), xml);
        var loaded = Load(package);
        var run = Runs(loaded)[0];
        Assert.Equal((true, false), (run.Format.Bold, run.Format.Italic));
        Assert.Equal((true, "Luis", "2026-01-01T00:00:00Z"), (run.FormatChange!.Previous.Italic, run.FormatChange.Author, run.FormatChange.Date));
        Assert.Equal("hola mundo", loaded.Blocks[0].PlainText);

        var rejected = Save(loaded.ResolveAllRevisions(accept: false));
        var written = DocumentXml(rejected);
        Assert.DoesNotContain("rPrChange", written, StringComparison.Ordinal);
        Assert.Contains("<w:rPr><w:i /></w:rPr><w:t>hola", written, StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(rejected));
    }
}
