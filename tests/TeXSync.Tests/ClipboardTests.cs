using TeXSync.Fidelity;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Copiar y pegar con formato: dentro del mismo documento, entre documentos y en el editor.</summary>
public sealed class ClipboardTests
{
    public ClipboardTests() => Headless.Start();

    private static TextPosition At(int paragraph, int offset) => new(BlockPath.Top(paragraph), offset);

    [Fact]
    public void Text_copied_inside_a_paragraph_keeps_its_runs_and_takes_the_target_paragraph_format()
    {
        var document = new Document(
        [
            new Paragraph("Heading1", [new TextRun("uno "), new TextRun("dos", new RunFormat(Bold: true, Size: 20)), new TextRun(" tres")]),
            new Paragraph(null, [new TextRun("AB")]) { Alignment = ParagraphAlignment.Center },
        ]);

        var clipping = document.Copy(At(0, 2), At(0, 7));
        Assert.Equal("o dos", clipping.PlainText);

        var (pasted, caret) = document.Paste(At(1, 1), clipping);

        var target = (Paragraph)pasted.Blocks[1];
        Assert.Equal("Ao dosB", target.PlainText);
        Assert.Null(target.StyleId);
        Assert.Equal(ParagraphAlignment.Center, target.Alignment);
        Assert.Contains(target.Inlines, i => i is TextRun { Text: "dos", Format: { Bold: true, Size: 20 } });
        Assert.Equal(At(1, 6), caret);
        Assert.Equal(2, pasted.Blocks.Length);
    }

    [Fact]
    public void Several_paragraphs_split_the_target_and_keep_their_styles()
    {
        var document = new Document(
        [
            new Paragraph("Heading1", [new TextRun("Título")]),
            new Paragraph(null, [new TextRun("cuerpo")]),
            new Paragraph(null, [new TextRun("XY")]),
        ]);

        var clipping = document.Copy(At(0, 0), At(1, 3));
        var (pasted, caret) = document.Paste(At(2, 1), clipping);

        Assert.Equal(["Título", "cuerpo", "XTítulo", "cueY"], pasted.Blocks.Select(b => b.PlainText));
        Assert.Null(((Paragraph)pasted.Blocks[2]).StyleId); // Se une a lo que había a la izquierda.
        Assert.Equal(At(3, 3), caret);

        // Al principio de un párrafo, el primero pegado conserva su estilo.
        var (atStart, _) = document.Paste(At(2, 0), clipping);
        Assert.Equal("Heading1", ((Paragraph)atStart.Blocks[2]).StyleId);
        Assert.Equal(["Título", "cuerpo", "Título", "cueXY"], atStart.Blocks.Select(b => b.PlainText));
    }

    [Fact]
    public void Pasting_into_another_document_brings_lists_images_and_missing_styles()
    {
        var source = Load(CorpusGenerator.Features());
        var lists = Load(CorpusGenerator.Lists());
        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");

        // Todo el documento de funciones: título, tablas, imágenes, vínculo, cambios controlados y ecuación.
        var all = source.Copy(At(0, 0), new TextPosition(BlockPath.Top(source.Blocks.Length - 1), 0));
        var (pasted, _) = target.Paste(target.Start()!.Value, all);

        Assert.Contains(pasted.Blocks, b => b is Table);
        Assert.Equal(source.Resources.Count, pasted.Resources.Count - target.Resources.Count);
        Assert.All(pasted.Paragraphs().SelectMany(p => pasted.ParagraphAt(p).Inlines), i => Assert.Null(i.Origin));
        Assert.DoesNotContain("Texto borrado", pasted.PlainText, StringComparison.Ordinal);
        Assert.Contains("Introducción", pasted.PlainText, StringComparison.Ordinal);

        // Las listas llegan con números nuevos, sin mezclarse con las del documento.
        var items = lists.Copy(At(1, 0), At(4, 5));
        var (listed, _) = pasted.Paste(new TextPosition(BlockPath.Top(pasted.Blocks.Length - 1), 0), items);
        var added = listed.Styles.Lists.Keys.Except(pasted.Styles.Lists.Keys).ToList();
        Assert.NotEmpty(added);
        Assert.Contains(listed.Blocks.OfType<Paragraph>(), p => p.List is { } item && added.Contains(item.List));

        var saved = Save(listed);
        Assert.Equal(0, SchemaErrors(saved));
        var reopened = Load(saved);
        Assert.Contains("Motor de corriente continua", reopened.PlainText, StringComparison.Ordinal);
        Assert.Contains(reopened.Paragraphs().Select(reopened.ParagraphAt), p => reopened.Styles.ListOf(p) is not null);
    }

    [Fact]
    public void A_style_the_target_lacks_becomes_direct_formatting()
    {
        var style = ParagraphStyle.Default with { Id = "Fancy", FontFamily = "Georgia", FontSize = 18, Bold = true, Alignment = ParagraphAlignment.Center, SpaceAfter = 12 };
        var source = new Document([new Paragraph("Fancy", [new TextRun("Hola")])])
        {
            Styles = StyleSheet.Empty with { Paragraphs = StyleSheet.Empty.Paragraphs.Add("Fancy", style) },
        };
        var target = new Document([new Paragraph(null, [new TextRun(string.Empty)]), new Paragraph(null, [new TextRun("fin")])]);

        var clipping = source.Copy(At(0, 0), At(0, 4)) with { Blocks = [.. source.Blocks, new Paragraph(null, [])] };
        var (pasted, _) = target.Paste(At(0, 0), clipping);

        var paragraph = (Paragraph)pasted.Blocks[0];
        Assert.Null(paragraph.StyleId);
        Assert.Equal(ParagraphAlignment.Center, paragraph.Alignment);
        Assert.Equal(12, paragraph.Format.SpaceAfter);
        Assert.Equal(new RunFormat(Bold: true, Font: "Georgia", Size: 18), Assert.IsType<TextRun>(Assert.Single(paragraph.Inlines)).Format);
    }

    [Fact]
    public void Copy_and_paste_in_the_same_file_saves_valid_and_lossless()
    {
        var editor = new DocumentEditor(Load(CorpusGenerator.Features()));
        editor.SelectAll();
        var clipping = editor.SelectedClipping()!;
        editor.MoveToDocumentEdge(end: true, extend: false);

        editor.Paste(clipping);

        var saved = Save(editor.Document);
        Assert.True(SchemaErrorList(saved).Count == 0, string.Join("\n", SchemaErrorList(saved)));
        var reopened = Load(saved);
        Assert.Equal(4, reopened.Blocks.OfType<Table>().Count());
        Assert.Equal(2, CountOf(reopened.PlainText, "Frase comentada."));

        editor.Undo();
        Assert.Equal(1, CountOf(editor.Document.PlainText, "Frase comentada."));
    }

    [Fact]
    public void Copying_from_a_header_into_the_body_drops_the_header_origins()
    {
        var editor = new DocumentEditor(Load(CorpusGenerator.Features()));
        var header = editor.Pages[0].AreaOf(footer: false);
        Assert.True(editor.DoubleClick(0, header.Center));
        editor.SelectAll();
        var clipping = editor.SelectedClipping()!;
        editor.CloseHeaderFooter();

        editor.MoveToDocumentEdge(end: true, extend: false);
        editor.Paste(clipping);

        var last = (Paragraph)editor.Document.Blocks[^1];
        Assert.Equal("Encabezado TeXSync", last.PlainText);
        Assert.All(last.Inlines, i => Assert.Null(i.Origin));
        var saved = Save(editor.Document);
        Assert.Equal(0, SchemaErrors(saved));
        Assert.Contains("Encabezado TeXSync", Load(saved).PlainText, StringComparison.Ordinal);
    }

    private static int CountOf(string text, string part) => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;
}
