using System.Collections.Immutable;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pdf;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Abrir un PDF como documento (ADR-0034): se exporta uno y se comprueba lo que se deduce de él.</summary>
public sealed class PdfImportTests
{
    private const string Filler = "Este párrafo es lo bastante largo como para ocupar varios renglones de la página, porque así se comprueba que al leerlo vuelve a quedar en uno solo y no en tantos como renglones tenía. ";

    public PdfImportTests() => Headless.Start();

    private static async Task<byte[]> Export(Document document)
    {
        using var output = new MemoryStream();
        await PdfExport.WriteAsync(document, output, "Prueba");
        return output.ToArray();
    }

    private static Document New(params Block[] blocks) => DocxFile.New(PageSetup.ForRegion("ES"), "es-ES") with { Blocks = [.. blocks] };

    private static Paragraph Text(string text, string? style = null, RunFormat format = default) => new(style, [new TextRun(text, format)]);

    private static async Task<Document> RoundTrip(params Block[] blocks) => PdfImport.Load(await Export(New(blocks)));

    [Fact]
    public async Task Paragraphs_come_back_whole_and_headings_keep_their_order()
    {
        var read = await RoundTrip(Text("Introducción", "Heading1"), Text(Filler + Filler), Text("Detalles", "Heading2"), Text(Filler), Text("Final", "Heading1"), Text("Adiós."));

        Assert.Equal(DocumentKind.Article, read.Kind);
        Assert.Equal((Filler + Filler).Trim(), read.Blocks[1].PlainText);
        var headings = read.Blocks.OfType<Paragraph>().Where(p => p.StyleId is not null).ToList();
        Assert.Equal(["Introducción", "Detalles", "Final"], headings.Select(h => h.PlainText));
        Assert.Equal(headings[2].StyleId == "Heading1" ? "Heading2" : "Heading1", headings[1].StyleId);
    }

    [Theory]
    [InlineData("El péndulo es un problema de la teoría de control que se usa en las clases.", "es-ES")]
    [InlineData("The pendulum is one of the problems that are used in the study of control.", "en-US")]
    public async Task The_language_is_told_by_the_text(string text, string language)
    {
        var read = await RoundTrip(Text("Uno", "Heading1"), Text(text));

        Assert.All(read.Blocks, b => Assert.Equal(language, read.Styles.Resolve((Paragraph)b).Language));
    }

    [Fact]
    public async Task Page_size_and_character_format_are_kept()
    {
        var page = PageSetup.ForRegion("MX");
        var read = PdfImport.Load(await Export(New(new Paragraph(null,
        [
            new TextRun("normal "), new TextRun("negrita", new RunFormat(Bold: true)), new TextRun(" y "), new TextRun("cursiva", new RunFormat(Italic: true)),
            new TextRun(" y "), new TextRun("rojo", new RunFormat(Color: "C00000")), new TextRun(", x"), new TextRun("2", new RunFormat(Script: ScriptPosition.Superscript)), new TextRun("."),
        ])) with { Page = page }));

        Assert.Equal(page.Width.Points, read.Page!.Width.Points, 0.6);
        Assert.Equal(page.Height.Points, read.Page!.Height.Points, 0.6);
        var runs = Assert.IsType<Paragraph>(Assert.Single(read.Blocks)).Inlines.OfType<TextRun>().ToList();
        Assert.Equal("normal negrita y cursiva y rojo, x2.", string.Concat(runs.Select(r => r.Text)));
        Assert.Equal("negrita", Assert.Single(runs, r => r.Format.Bold).Text.Trim());
        Assert.Equal("cursiva", Assert.Single(runs, r => r.Format.Italic).Text.Trim());
        Assert.Equal("rojo", Assert.Single(runs, r => r.Format.Color == "C00000").Text.Trim());
        Assert.Equal("2", Assert.Single(runs, r => r.Format.Script == ScriptPosition.Superscript).Text);
    }

    [Fact]
    public async Task Lists_come_back_with_their_levels()
    {
        var document = New(Text("Antes de la lista."), Item("Uno", 1, 0), Item("Dentro", 1, 1), Item("Dos", 1, 0), Text("Y los pasos:"), Item("Primero", 2, 0), Item("Segundo", 2, 0));
        document = document with
        {
            Styles = document.Styles with
            {
                Lists = ImmutableDictionary<int, ListDefinition>.Empty.Add(1, ListDefinition.Default(numbered: false, 1)).Add(2, ListDefinition.Default(numbered: true, 2)),
            },
        };
        var read = PdfImport.Load(await Export(document));

        var items = read.Blocks.OfType<Paragraph>().Where(p => p.List is not null).ToList();
        Assert.Equal([("Uno", 0), ("Dentro", 1), ("Dos", 0), ("Primero", 0), ("Segundo", 0)], items.Select(p => (p.PlainText, p.List!.Value.Level)));
        Assert.False(read.Styles.Lists[items[0].List!.Value.List].IsNumbered(0));
        Assert.True(read.Styles.Lists[items[3].List!.Value.List].IsNumbered(0));

        static Paragraph Item(string text, int list, int level) => Text(text) with { List = new ListItem(list, level) };
    }

    [Fact]
    public async Task Tables_with_rules_come_back_cell_by_cell()
    {
        var line = new Border(BorderStyle.Solid);
        string[][] cells = [["Método", "Error"], ["Una red pequeña con un nombre largo que ocupa dos renglones", "0,11"], ["PID", "0,32"]];
        var read = await RoundTrip(Text("Antes."), new Table(null, [Length.FromPoints(180), Length.FromPoints(90)], new BorderSet(line, line, line, line, line, line),
            [.. cells.Select(row => new TableRow([.. row.Select(c => new TableCell([Text(c)]))]))]), Text("Después."));

        var table = Assert.Single(read.Blocks.OfType<Table>());
        Assert.Equal(cells, table.Rows.Select(r => r.Cells.Select(c => c.PlainText).ToArray()));
        Assert.Equal(["Antes.", "Después."], read.Blocks.OfType<Paragraph>().Select(p => p.PlainText));
    }

    [Fact]
    public async Task A_presentation_comes_back_slide_by_slide()
    {
        var talk = LatexFile.Load(Encoding.UTF8.GetBytes("""
            \documentclass[aspectratio=169]{beamer}
            \begin{document}
            \begin{frame}{Resultados} Todo va bien. \end{frame}
            \begin{frame}{Final} Gracias. \end{frame}
            \end{document}
            """));
        var read = PdfImport.Load(await Export(talk));

        Assert.Equal(DocumentKind.Presentation, read.Kind);
        Assert.Equal(["Resultados", "Final"], read.Blocks.OfType<Paragraph>().Where(p => p.StyleId == Slides.TitleStyle).Select(p => p.PlainText));
        Assert.Contains("\\begin{frame}", LatexFile.Export(read).Tex, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_was_read_can_be_saved_as_Word_and_LaTeX()
    {
        var read = await RoundTrip(Text("Introducción", "Heading1"), Text(Filler));
        using var word = new MemoryStream();
        DocxFile.Save(read, word);
        word.Position = 0;

        Assert.Equal(read.Blocks.Select(b => b.PlainText), DocxFile.Load(word).Blocks.Select(b => b.PlainText));
        Assert.Contains("section", LatexFile.Export(read).Tex, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no es un PDF")]
    [InlineData("%PDF-1.7\nroto")]
    public void Damaged_files_say_so(string content)
    {
        var error = Assert.Throws<InvalidDataException>(() => PdfImport.Load(Encoding.ASCII.GetBytes(content)));
        Assert.Contains("dañado", error.Message, StringComparison.Ordinal);
    }
}
