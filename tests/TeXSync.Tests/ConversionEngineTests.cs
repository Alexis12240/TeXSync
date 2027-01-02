using TeXSync.App;
using TeXSync.Conversion;
using TeXSync.Fidelity;
using TeXSync.Formats.Docx;
using TeXSync.Formats.OpenXml;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>El motor de conversión: qué pasa de un formato a otro y qué se dice de lo que no (ADR-0052).</summary>
public sealed class ConversionEngineTests
{
    private static readonly ConversionDefaults Defaults = new(PageSetup.Default, "es-MX");

    public ConversionEngineTests() => Headless.Start();

    private static Document Article(params Block[] blocks) => DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [.. blocks] };

    private static Paragraph Text(string text, string? style = null) => new(style, [new TextRun(text)]);

    private static TableCell Cell(params Block[] blocks) => new([.. blocks]);

    private static Table Grid(params TableCell[][] rows) =>
        new(null, [.. Enumerable.Repeat(Length.FromPoints(100), rows[0].Length)], default, [.. rows.Select(r => new TableRow([.. r]))]);

    private static PreservedInline Box(params Block[] blocks) =>
        new PreservedInline("wsp", string.Empty) { Shape = new Shape(Length.FromPoints(120), Length.FromPoints(40), [.. blocks]) };

    private static ConversionResult To(FileFormat target, Document document) => Converter.Convert(document, target, Defaults);

    [Theory]
    [InlineData(FileFormat.Word)]
    [InlineData(FileFormat.PowerPoint)]
    [InlineData(FileFormat.Latex)]
    public void An_article_keeps_its_content_in_every_format(FileFormat target)
    {
        var result = To(target, Article(
            Text("Introducción", "Heading1"),
            Text("Un párrafo con palabras."),
            new Paragraph(null, [new Equation("x^2", true)]),
            Grid([Cell(Text("Nombre")), Cell(Text("Valor"))], [Cell(Text("Masa")), Cell(Text("Doce"))])));

        Assert.Empty(result.Losses);
        Assert.NotEmpty(result.Content);
    }

    [Fact]
    public void What_is_inside_a_cell_or_a_box_reaches_the_slide()
    {
        var inner = Grid([Cell(Text("Norte")), Cell(Text("Sur"))], [Cell(Text("Este")), Cell(Text("Oeste"))]);
        var result = To(FileFormat.PowerPoint, Article(
            Text("Datos", "Heading1"),
            Grid([Cell(Text("Zonas"), inner), Cell(new Paragraph(null, [Box(Text("Aviso"))]))], [Cell(Text("Pie")), Cell(Text("Fin"))])));

        Assert.Empty(result.Losses);
        Assert.Equal(2, DocumentContents.Of(result.Document)[ContentKind.Tables]);
        Assert.Empty(PptxTests.Errors(result.Content));
    }

    [Fact]
    public void A_table_of_one_cell_around_other_things_is_only_a_frame()
    {
        var result = To(FileFormat.PowerPoint, Article(
            Text("Marco", "Heading1"),
            Grid([Cell(Text("Antes"), Grid([Cell(Text("Uno")), Cell(Text("Dos"))], [Cell(Text("Tres")), Cell(Text("Cuatro"))]))])));

        Assert.Equal(1, DocumentContents.Of(result.Document)[ContentKind.Tables]);
        Assert.DoesNotContain(result.Losses, l => l.Kind == ContentKind.Words);
    }

    [Fact]
    public void A_box_anchored_in_a_heading_keeps_its_text_in_LaTeX()
    {
        var heading = new Paragraph("Heading1", [new TextRun("Solicitud"), Box(Text("Anclado aquí"))]);

        var tex = System.Text.Encoding.UTF8.GetString(To(FileFormat.Latex, Article(heading, Text("Cuerpo."))).Content);

        Assert.Contains("Anclado aquí", tex, StringComparison.Ordinal);
        Assert.Contains("\\section{Solicitud}", tex, StringComparison.Ordinal); // El cuadro no va dentro: saldría en el índice.
    }

    [Fact]
    public void Speaker_notes_survive_a_trip_through_Word()
    {
        var slides = To(FileFormat.PowerPoint, Article(Text("Avance", "Heading1"), Text("Lo hecho."))).Document;
        var index = slides.Blocks.Select((b, i) => (b, i)).First(x => x.b is Paragraph { Inlines.Length: > 0 }).i;
        slides = slides.ReplaceBlock(index, (Paragraph)slides.Blocks[index] with { Notes = "Saludar primero\nDecir la fecha" });

        var word = To(FileFormat.Word, slides);
        Assert.Empty(word.Losses);
        Assert.Contains(word.Document.Blocks, b => b is Paragraph { StyleId: Slides.NotesStyle, PlainText: "Saludar primero" });

        var back = To(FileFormat.PowerPoint, word.Document).Document;
        Assert.Contains(back.Blocks, b => b is Paragraph { Notes: "Saludar primero\nDecir la fecha" });
        Assert.DoesNotContain("Saludar", string.Concat(back.AllParagraphs().Select(p => back.ParagraphAt(p).PlainText)), StringComparison.Ordinal);
    }

    [Fact]
    public void Saving_in_another_format_says_what_did_not_pass()
    {
        var document = Article(
            Text("Notas", "Heading1"),
            new Paragraph(null, [new TextRun("Texto"), new Note([Text("Al pie")]), new Comment("0", [Text("Revisar")])]));

        using var stream = new MemoryStream();
        var slides = DocumentFile.Save(document, stream, "copia.pptx");
        Assert.Equal(["la nota al pie va entre paréntesis en el texto", "el comentario no pasó"], slides);

        using var word = new MemoryStream();
        Assert.Empty(DocumentFile.Save(document, word, "copia.docx"));

        using var tex = new MemoryStream();
        Assert.Contains("el comentario no pasó", DocumentFile.Save(document, tex, "copia.tex"));
    }

    [Fact]
    public void The_inventory_ignores_what_is_recalculated_or_deleted()
    {
        var before = DocumentContents.Of(Article(
            Text("Título", "Heading1"),
            new Paragraph(null, [new TextRun("queda"), new TextRun("borrado") { Wrapper = new Wrapper(Wrapper.Deletion) }, new TextRun("oculto", new RunFormat { Hidden = true })])));

        Assert.Equal(2, before[ContentKind.Words]);
        Assert.Equal(1, before[ContentKind.Headings]);
        var loss = Assert.Single(before.MissingFrom(DocumentContents.Of(Article(Text("Título", "Heading1")))));
        Assert.Equal("1 de 2 palabras", loss.Text);
        Assert.Equal("QUEDA", loss.Example);
    }

    /// <summary>Una ecuación puede declarar su prefijo en su propio párrafo: al unirlo con otro, el archivo se tiene que poder abrir.</summary>
    [Fact]
    public void An_equation_moved_out_of_the_paragraph_that_declares_its_prefix_can_be_read_again()
    {
        var document = Load(CorpusGenerator.Features());
        var at = document.Blocks.Select((b, i) => (b, i)).First(x => x.b is Paragraph p && p.Inlines.Any(i => i is Equation)).i;
        var from = new TextPosition(BlockPath.Top(at - 2), 0);
        var (edited, caret) = document.Delete(from, new TextPosition(BlockPath.Top(at), 3));
        edited = edited.InsertText(caret, "nuevo").Document;

        var saved = Save(edited);

        Assert.Contains(Load(saved).Blocks.OfType<Paragraph>(), p => p.PlainText.StartsWith("nuevo", StringComparison.Ordinal) && p.Inlines.Any(i => i is Equation));
        Assert.Equal(0, SchemaErrors(saved));
    }

    [Fact]
    public void A_file_with_an_undeclared_prefix_opens_and_is_saved_well()
    {
        var good = CorpusGenerator.Features();
        const string Declared = " xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"";
        var xml = DocumentXml(good);
        Assert.Contains(Declared, xml, StringComparison.Ordinal);
        var broken = WithDocumentXml(good, xml.Replace(Declared, string.Empty, StringComparison.Ordinal));

        var document = Load(broken);

        Assert.Contains(document.Blocks.OfType<Paragraph>(), p => p.Inlines.Any(i => i is Equation));
        Assert.Equal(0, SchemaErrors(Save(document)));
    }

    [Theory]
    [InlineData("<a xmlns:x=\"u\"><x:b/></a>", "<a xmlns:x=\"u\"><x:b/></a>")]
    [InlineData("<a><b xmlns:x=\"u\"><x:c/></b></a>", "<a><b xmlns:x=\"u\"><x:c/></b></a>")]
    [InlineData("<a><b xmlns:x=\"u\"/><x:c/></a>", "<a xmlns:x=\"u\"><b xmlns:x=\"u\"/><x:c/></a>")]
    public void Only_a_prefix_used_out_of_its_scope_is_declared_in_the_root(string xml, string expected) =>
        Assert.Equal(expected, Namespaces.Hoist(xml));

    [Fact]
    public void Two_copies_of_a_tracked_change_get_their_own_id()
    {
        var document = Load(CorpusGenerator.Features());
        var at = document.Blocks.Select((b, i) => (b, i)).First(x => x.b.PlainText.Contains("Texto insertado", StringComparison.Ordinal)).i;
        var start = document.Blocks[at].PlainText.IndexOf("insertado", StringComparison.Ordinal);

        var saved = Save(document.SplitParagraph(new TextPosition(BlockPath.Top(at), start)).Document);

        Assert.Equal(0, SchemaErrors(saved));
        Assert.Contains("insertado", string.Concat(Load(saved).Blocks.Select(b => b.PlainText)), StringComparison.Ordinal);
    }
}
