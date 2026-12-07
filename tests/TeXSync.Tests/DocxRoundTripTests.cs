using System.IO.Compression;
using System.Text;
using TeXSync.Fidelity;
using TeXSync.Formats.Docx;
using TeXSync.Model;

namespace TeXSync.Tests;

public sealed class DocxRoundTripTests
{
    private static readonly byte[] Features = CorpusGenerator.Features();

    [Fact]
    public void Untouched_document_is_saved_byte_for_byte()
    {
        var document = DocxFile.Load(new MemoryStream(Features));

        Assert.Equal(Features, Save(document));
    }

    [Fact]
    public void Features_document_passes_the_fidelity_check()
    {
        var report = FidelityCheck.Run("features.docx", Features);

        Assert.Null(report.Failure);
        Assert.True(report.Passed, report.ToString());
    }

    [Fact]
    public void Reads_text_formatting_and_preserved_constructs()
    {
        var document = DocxFile.Load(new MemoryStream(Features));
        var paragraphs = document.Blocks.OfType<Paragraph>().ToList();

        Assert.Equal("Title", paragraphs[0].StyleId);
        Assert.Equal("Control PID en motor DC", paragraphs[0].PlainText);

        var formatted = paragraphs[2].Inlines.OfType<TextRun>().ToList();
        Assert.Contains(formatted, r => r.Text == "negritas" && r.Format.Bold);
        Assert.Contains(formatted, r => r.Text == "cursiva con color" && r.Format.Italic);
        Assert.Contains(formatted, r => r.Text == "subrayado" && r.Format.Underline);
        Assert.EndsWith("Escapes: <a & b> \"c\".", paragraphs[2].PlainText, StringComparison.Ordinal);

        Assert.Contains(paragraphs[3].Inlines, i => i is PreservedInline { Kind: "hyperlink", Text: "un enlace" });
        Assert.Contains(paragraphs[3].Inlines, i => i is PreservedInline { Kind: "bookmarkStart" });
        Assert.Contains(paragraphs[4].Inlines, i => i is PreservedInline { Kind: "ins", Text: " Texto insertado." });
        Assert.Contains(document.Blocks, b => b is PreservedBlock { Kind: "tbl" });
    }

    [Fact]
    public void Editing_one_run_keeps_every_other_byte_of_the_document()
    {
        var document = DocxFile.Load(new MemoryStream(Features));
        var paragraph = (Paragraph)document.Blocks[2];
        var run = (TextRun)paragraph.Inlines[1];
        var edited = document.ReplaceBlock(2, paragraph.ReplaceInline(1, run with { Text = "NEGRITAS" }));

        var before = DocumentXml(Features);
        var after = DocumentXml(Save(edited));

        // Todo lo anterior y lo posterior al fragmento editado sigue idéntico.
        var start = before.IndexOf(">negritas<", StringComparison.Ordinal);
        Assert.Equal(before[..start], after[..start]);
        Assert.Equal(before[(start + 10)..], after[(start + 10)..]);
        Assert.Equal(">NEGRITAS<", after[start..(start + 10)]);
    }

    [Fact]
    public void Format_changes_survive_a_reload_and_keep_other_properties()
    {
        var document = DocxFile.Load(new MemoryStream(Features));
        var paragraph = (Paragraph)document.Blocks[2];
        var italicIndex = paragraph.Inlines.IndexOf(paragraph.Inlines.First(i => i is TextRun { Format.Italic: true }));
        var italic = (TextRun)paragraph.Inlines[italicIndex];
        var edited = document.ReplaceBlock(2, paragraph.ReplaceInline(italicIndex, italic with { Format = new RunFormat(Bold: true) }));

        var bytes = Save(edited);
        var reloaded = (TextRun)((Paragraph)DocxFile.Load(new MemoryStream(bytes)).Blocks[2]).Inlines[italicIndex];

        Assert.Equal(new RunFormat(Bold: true), reloaded.Format);
        Assert.Contains("<w:rPr><w:b /><w:color w:val=\"1F4E79\" /></w:rPr>", DocumentXml(bytes), StringComparison.Ordinal);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Paragraph_style_change_and_new_paragraphs_round_trip()
    {
        var document = DocxFile.Load(new MemoryStream(Features));
        var heading = (Paragraph)document.Blocks[1];
        var blocks = document.Blocks
            .SetItem(1, heading with { StyleId = "Heading2" })
            .Insert(2, new Paragraph("Heading1", [new TextRun("Nuevo\tpárrafo  "), new TextRun("en cursiva", new RunFormat(Italic: true))]));
        var edited = document with { Blocks = blocks };

        var bytes = Save(edited);
        var reloaded = DocxFile.Load(new MemoryStream(bytes));

        Assert.Equal(edited.PlainText, reloaded.PlainText);
        Assert.Equal("Heading2", ((Paragraph)reloaded.Blocks[1]).StyleId);
        var added = (Paragraph)reloaded.Blocks[2];
        Assert.Equal("Heading1", added.StyleId);
        Assert.True(((TextRun)added.Inlines[1]).Format.Italic);
        Assert.Equal(0, SchemaErrors(bytes));
    }

    [Fact]
    public void Deleting_a_block_keeps_the_rest_intact()
    {
        var document = DocxFile.Load(new MemoryStream(Features));
        var edited = document with { Blocks = document.Blocks.RemoveAt(3) };

        var reloaded = DocxFile.Load(new MemoryStream(Save(edited)));

        Assert.Equal(edited.PlainText, reloaded.PlainText);
    }

    [Fact]
    public void Long_document_of_1000_pages_is_lossless()
    {
        var package = CorpusGenerator.LongDocument(1000);
        var report = FidelityCheck.Run("long-1000.docx", package, validateSchema: false);

        Assert.True(report.Passed, report.ToString());
        Assert.Equal(8100, report.Paragraphs);
    }

    private static byte[] Save(Document document)
    {
        using var output = new MemoryStream();
        DocxFile.Save(document, output);
        return output.ToArray();
    }

    private static string DocumentXml(byte[] package)
    {
        using var zip = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int SchemaErrors(byte[] package)
    {
        using var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(new MemoryStream(package), false);
        return new DocumentFormat.OpenXml.Validation.OpenXmlValidator().Validate(doc.MainDocumentPart!).Count();
    }
}
