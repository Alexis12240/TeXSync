using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Insertar citas y la bibliografía, cambiar de estilo y de fuentes, y que Word lo conserve.</summary>
public sealed class CitationEditingTests
{
    public CitationEditingTests() => Headless.Start();

    private static readonly Work Article = new("perez2010", WorkType.Article)
    {
        Authors = [new("Pérez", "Ana"), new("Gómez", "Beatriz"), new("Ruiz", "Carlos")],
        Title = "Un estudio",
        Container = "Revista",
        Year = "2010",
    };

    private static readonly Work Book = new("li2019", WorkType.Book) { Authors = [new("Li", "Dan")], Title = "Otro libro", Year = "2019", Publisher = "Editorial" };

    private static DocumentEditor Editor()
    {
        var document = DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Como se ha dicho.")])] };
        var editor = new DocumentEditor(document);
        editor.SetWorks([Article, Book]);
        return editor;
    }

    [Fact]
    public void Citations_follow_the_style_and_the_bibliography_follows_them()
    {
        var editor = Editor();
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.MoveHorizontal(-1, extend: false);
        editor.Type(" ");
        editor.InsertCitation(new CitationRequest([Article.Key], Pages: "12"));
        Assert.Equal("Como se ha dicho (Pérez et al., 2010, p. 12).", editor.Document.Blocks[0].PlainText);

        // El cursor sigue tras la cita.
        editor.Type("!");
        Assert.Equal("Como se ha dicho (Pérez et al., 2010, p. 12)!.", editor.Document.Blocks[0].PlainText);
        editor.Backspace();

        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertBibliography("Referencias");
        Assert.Equal(["Referencias", "Pérez, A., Gómez, B., & Ruiz, C. (2010). Un estudio. Revista."], editor.Document.Blocks.Skip(1).Take(2).Select(b => b.PlainText));

        editor.SetCitationStyle(CitationStyle.Ieee);
        Assert.Equal("Como se ha dicho [1, p. 12].", editor.Document.Blocks[0].PlainText);
        Assert.StartsWith("[1]\tA. Pérez, B. Gómez y C. Ruiz", editor.Document.Blocks[2].PlainText, StringComparison.Ordinal);

        // Una fuente corregida cambia la cita y su entrada.
        editor.SetWorks([Article with { Year = "2011" }, Book]);
        editor.SetCitationStyle(CitationStyle.Apa);
        Assert.Contains("2011", editor.Document.Blocks[0].PlainText, StringComparison.Ordinal);
        Assert.Contains("(2011)", editor.Document.Blocks[2].PlainText, StringComparison.Ordinal);

        // Deshacer vuelve atrás de a un paso.
        editor.Undo();
        editor.Undo();
        Assert.Equal("Como se ha dicho [1, p. 12].", editor.Document.Blocks[0].PlainText);
    }

    [Fact]
    public void Word_keeps_the_citation_field_and_its_text()
    {
        var editor = Editor();
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.InsertCitation(new CitationRequest([Book.Key]));
        var word = DocxFile.Load(new MemoryStream(Packages.Save(editor.Whole)));
        var paragraph = (Paragraph)word.Blocks[0];
        Assert.Equal("Como se ha dicho.(Li, 2019)", paragraph.PlainText);
        Assert.Contains(paragraph.Inlines, i => CitationRequest.Parse(i.Field)?.Keys.Single() == Book.Key);
    }
}
