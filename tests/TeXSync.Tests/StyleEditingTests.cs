using System.IO.Compression;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Crear y modificar estilos de párrafo, con la herencia como en Word, y su paso por styles.xml.</summary>
public sealed class StyleEditingTests
{
    public StyleEditingTests() => Headless.Start();

    private static Document Blank() =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Hola mundo")])] };

    private static string StylesXml(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package));
        using var reader = new StreamReader(zip.GetEntry("word/styles.xml")!.Open());
        return reader.ReadToEnd();
    }

    /// <summary>Un estilo basado en el Normal que no redefine el tamaño.</summary>
    private static ParagraphStyle Derived(Document document)
    {
        var normal = document.Styles.DefaultParagraph;
        return document.Styles.Paragraphs.Values.OrderBy(s => s.Id, StringComparer.Ordinal)
            .First(s => s.BasedOn == normal.Id && (s.Own & StyleProperties.Size) == 0 && s.Id != normal.Id);
    }

    [Fact]
    public void Modifying_a_style_changes_what_the_styles_based_on_it_inherit()
    {
        var document = Blank();
        var normal = document.Styles.DefaultParagraph;
        Assert.NotNull(normal.Id);
        var derived = Derived(document);
        var title = document.Styles.Paragraphs.Values.First(s => s.BasedOn == normal.Id && !s.FontSize.Equals(normal.FontSize));

        var changed = document.ModifyStyle(normal with { FontSize = 15, Alignment = ParagraphAlignment.Center });
        Assert.Equal(15, changed.Styles.DefaultParagraph.FontSize);
        Assert.Equal(15, changed.Styles.Paragraphs[normal.Id!].FontSize);
        Assert.Equal(15, changed.Styles.Paragraphs[derived.Id!].FontSize);
        Assert.Equal(title.FontSize, changed.Styles.Paragraphs[title.Id!].FontSize);
        Assert.Equal(ParagraphAlignment.Center, changed.Styles.Resolve((Paragraph)changed.Blocks[0]).Alignment);
    }

    [Fact]
    public void A_style_that_sets_its_own_size_keeps_it_when_the_one_it_is_based_on_changes()
    {
        // El Subtítulo de la plantilla escribe su tamaño (11 pt), igual al del Normal: como en Word, no lo hereda.
        var document = Blank();
        var normal = document.Styles.DefaultParagraph;
        var subtitle = document.Styles.Paragraphs["Subtitle"];
        Assert.Equal((normal.Id, normal.FontSize), (subtitle.BasedOn, subtitle.FontSize));
        Assert.NotEqual(StyleProperties.None, subtitle.Own & StyleProperties.Size);

        var changed = document.ModifyStyle(normal with { FontSize = 15, Bold = true });
        Assert.Equal(normal.FontSize, changed.Styles.Paragraphs["Subtitle"].FontSize);
        Assert.True(changed.Styles.Paragraphs["Subtitle"].Bold);

        var package = Save(changed);
        Assert.Empty(SchemaErrorList(package));
        var xml = StylesXml(package);
        var subtitleXml = System.Text.RegularExpressions.Regex.Match(xml, "<w:style [^>]*w:styleId=\"Subtitle\".*?</w:style>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.DoesNotContain("w:val=\"30\"", subtitleXml, StringComparison.Ordinal);
        Assert.Equal(normal.FontSize, Load(package).Styles.Paragraphs["Subtitle"].FontSize);
    }

    [Fact]
    public void A_new_style_gets_an_id_from_its_name_and_shows_in_the_gallery()
    {
        var document = Blank();
        var (created, id) = document.CreateStyle("Mi cita ñ", document.Styles.DefaultParagraph with { Italic = true }, document.Styles.DefaultParagraph.Id);
        Assert.Equal("Micitan", id);
        var style = created.Styles.Paragraphs[id];
        Assert.Equal(("Mi cita ñ", true, true, document.Styles.DefaultParagraph.Id), (style.Name, style.Quick, style.Italic, style.BasedOn));
        Assert.Contains(created.Styles.Gallery(), s => s.Id == id);
        Assert.Equal("Micitan1", created.CreateStyle("Mi cita ñ", style, null).Id);
    }

    [Fact]
    public void The_editor_creates_a_style_from_the_selection_and_updates_one_to_match()
    {
        var editor = new DocumentEditor(Blank());
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveToLineEdge(end: true, extend: true);
        editor.ToggleFormat(FormatToggle.Bold);
        var id = editor.CreateStyleFromSelection("Destacado");
        Assert.NotNull(id);
        Assert.Equal(id, ((Paragraph)editor.Document.Blocks[0]).StyleId);
        Assert.True(editor.StyleById(id)!.Bold);

        editor.SetStyle(null);
        editor.UpdateStyleToMatchSelection();
        Assert.True(editor.Document.Styles.DefaultParagraph.Bold);
        editor.Undo();
        Assert.False(editor.Document.Styles.DefaultParagraph.Bold);
    }

    [Fact]
    public void Created_and_modified_styles_are_saved_to_Word()
    {
        var document = Blank();
        var normal = document.Styles.DefaultParagraph;
        var derived = Derived(document);
        document = document.ModifyStyle(normal with { FontSize = 15, Bold = true, SpaceAfter = 18, FirstLineIndent = -18 });
        (document, var id) = document.CreateStyle("Nota", normal with { Color = "C00000", FontSize = 9 }, normal.Id);
        var package = Save(document);
        Assert.Empty(SchemaErrorList(package));
        var xml = StylesXml(package);
        Assert.Contains("w:styleId=\"Nota\"", xml, StringComparison.Ordinal);
        Assert.Contains("<w:hanging", xml.Replace("w:hanging=", "<w:hanging", StringComparison.Ordinal), StringComparison.Ordinal);

        // El estilo basado en el Normal no recibe el tamaño escrito: lo sigue heredando.
        var derivedXml = System.Text.RegularExpressions.Regex.Match(xml, $"<w:style [^>]*w:styleId=\"{derived.Id}\".*?</w:style>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
        Assert.DoesNotContain("w:val=\"30\"", derivedXml, StringComparison.Ordinal);

        var loaded = Load(package);
        var reread = loaded.Styles.Paragraphs[normal.Id!];
        Assert.Equal((15d, true, 18d, -18d), (reread.FontSize, reread.Bold, reread.SpaceAfter, reread.FirstLineIndent));
        Assert.Equal(15, loaded.Styles.Paragraphs[derived.Id!].FontSize);
        var note = loaded.Styles.Paragraphs[id];
        Assert.Equal(("Nota", "C00000", 9d, normal.Id), (note.Name, note.Color, note.FontSize, note.BasedOn));
        Assert.Equal(package, Save(loaded));
    }
}
