using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Tabla de contenido: se inserta en el cursor, se actualiza al pedirlo y pasa a Word y LaTeX.</summary>
public sealed class ContentsEditingTests
{
    public ContentsEditingTests() => Headless.Start();

    private static Paragraph P(string? style, string text) => new(style, [new TextRun(text)]);

    private static Document Article() => DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with
    {
        Blocks =
        [
            P(null, "Resumen del trabajo."),
            P("Heading1", "Introducción"),
            P(null, "Texto."),
            P("Heading2", "Antecedentes"),
            P(null, "Más texto.\f"),
            P("Heading1", "Resultados"),
            P(null, "Fin."),
        ],
    };

    private static List<Paragraph> Contents(Document document) =>
        [.. document.Blocks.OfType<Paragraph>().Where(p => FieldCode.Parse(p.Field) is { Name: FieldCode.Contents })];

    [Fact]
    public void Inserting_contents_lists_the_headings_with_their_pages_and_leaves_the_caret_after_it()
    {
        var editor = new DocumentEditor(Article());
        editor.InsertContents();

        var contents = Contents(editor.Whole);
        Assert.Equal(Fields.ContentsHeading, contents[0].StyleId);
        Assert.Equal("Contenido", contents[0].PlainText);
        Assert.Equal(4, contents.Count);
        Assert.StartsWith("Introducción", contents[1].PlainText, StringComparison.Ordinal);
        Assert.EndsWith("1", contents[1].PlainText, StringComparison.Ordinal);
        Assert.Equal("TOC2", contents[2].StyleId);
        Assert.EndsWith("2", contents[3].PlainText, StringComparison.Ordinal); // «Resultados», tras el salto de página.

        // El cursor sigue en el texto que había, ya después de la tabla.
        Assert.Equal("Resumen del trabajo.", editor.Document.BlockAt(editor.Caret!.Value.Paragraph).PlainText);

        editor.Undo();
        Assert.Empty(Contents(editor.Whole));
    }

    [Fact]
    public void Updating_contents_adds_new_headings()
    {
        var editor = new DocumentEditor(Article());
        editor.InsertContents();
        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Enter();
        editor.SetStyle("Heading1");
        editor.Type("Conclusiones");
        Assert.Equal(4, Contents(editor.Whole).Count);

        editor.UpdateContents();
        var contents = Contents(editor.Whole);
        Assert.Equal(5, contents.Count);
        Assert.StartsWith("Conclusiones", contents[4].PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_table_of_contents_is_saved_to_Word_as_a_field_with_bookmarks_on_the_headings()
    {
        var editor = new DocumentEditor(Article());
        editor.InsertContents();
        var package = Save(editor.Whole);
        var xml = DocumentXml(package);
        Assert.Contains("TOC \\o &quot;1-3&quot; \\h \\z \\u", xml.Replace("\"", "&quot;", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("Table of Contents", xml, StringComparison.Ordinal);
        Assert.Contains("w:name=\"_Toc00000001\"", xml, StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(package));

        var loaded = Load(package);
        Assert.Equal(4, Contents(loaded).Count);
    }

    [Fact]
    public void A_new_table_of_contents_goes_to_LaTeX_as_tableofcontents()
    {
        var editor = new DocumentEditor(Article());
        editor.InsertContents();
        Assert.Contains("\\tableofcontents", LatexFile.Export(editor.Whole).Tex, StringComparison.Ordinal);
    }

    [Fact]
    public void The_contents_levels_can_be_chosen_when_inserting_and_changed_later()
    {
        var editor = new DocumentEditor(Article());
        editor.InsertContents(1);
        Assert.Equal(3, Contents(editor.Whole).Count); // El título y los dos títulos 1.
        Assert.Contains("\\o \"1-1\"", Contents(editor.Whole)[0].Field, StringComparison.Ordinal);

        editor.SetContentsLevels(2);
        Assert.Equal(4, Contents(editor.Whole).Count);
        Assert.Contains("\\o \"1-2\"", Contents(editor.Whole)[0].Field, StringComparison.Ordinal);

        var reloaded = Load(Save(editor.Whole));
        Assert.Contains("\\o \"1-2\"", Contents(reloaded)[0].Field, StringComparison.Ordinal);
    }
}
