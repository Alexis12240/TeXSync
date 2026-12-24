using System.Text;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Rtf;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Tipos de subrayado, tachado doble, mayúsculas y cambiar mayúsculas y minúsculas.</summary>
public sealed class FontEffectTests
{
    private static readonly byte[] Features = TeXSync.Fidelity.CorpusGenerator.Features();

    private const string Namespaces = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";

    private static Document One(string text) => Packages.Load(Features) with { Blocks = [new Paragraph(null, [new TextRun(text)])] };

    private static TextPosition At(int offset) => new(BlockPath.Top(0), offset);

    private static RunFormat FormatOf(Document document, int inline = 0) => ((TextRun)((Paragraph)document.Blocks[0]).Inlines[inline]).Format;

    public static TheoryData<UnderlineKind> Kinds => [.. Enum.GetValues<UnderlineKind>()];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Underline_kinds_survive_word_latex_and_rtf(UnderlineKind kind)
    {
        var format = new RunFormat(Underline: true, UnderlineKind: kind);
        var document = One("Hola mundo").ChangeFormat(At(0), At(10), f => f with { Underline = true, UnderlineKind = kind });
        Assert.Equal(format, FormatOf(document));

        var saved = Packages.Save(document);
        Assert.Empty(Packages.SchemaErrorList(saved));
        Assert.Equal(format, FormatOf(Packages.Load(saved)));

        var rtf = RtfClipboard.Read(Encoding.ASCII.GetBytes(RtfClipboard.Write(new Clipping(document.Blocks))))!;
        var pasted = ((TextRun)((Paragraph)rtf.Blocks[0]).Inlines[0]).Format;
        Assert.Equal(format, pasted with { Size = null }); // RTF lleva siempre el tamaño.

        // LaTeX: los que tiene ulem vuelven iguales; el grueso y el de palabras, como subrayado sencillo.
        var tex = LatexFile.Export(document).Tex;
        var back = LatexFile.Load(Encoding.UTF8.GetBytes(tex));
        var expected = kind is UnderlineKind.Thick or UnderlineKind.Words ? UnderlineKind.Line : kind;
        var run = ((Paragraph)back.Blocks.First(b => b.PlainText.Contains("Hola", StringComparison.Ordinal))).Inlines.OfType<TextRun>().First(r => r.Text.Contains("Hola", StringComparison.Ordinal));
        Assert.True(run.Format.Underline);
        Assert.Equal(expected, run.Format.UnderlineKind);
    }

    [Fact]
    public void Double_strike_and_all_caps_are_read_written_and_exported()
    {
        const string Xml = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><w:document " + Namespaces + "><w:body><w:p><w:r><w:rPr><w:caps/><w:dstrike/><w:u w:val=\"dashLong\"/></w:rPr><w:t>Texto</w:t></w:r></w:p><w:sectPr/></w:body></w:document>";
        var package = Packages.WithDocumentXml(Features, Xml);
        var document = Packages.Load(package);
        Assert.Equal(new RunFormat(Underline: true, UnderlineKind: UnderlineKind.Dashed, DoubleStrike: true, AllCaps: true), FormatOf(document));

        // Sin cambios se guarda igual, con su «dashLong» original.
        Assert.Equal(Packages.DocumentXml(package), Packages.DocumentXml(Packages.Save(document)));

        // Quitar el tachado doble y poner el sencillo.
        var edited = document.ChangeFormat(At(0), At(5), f => f with { DoubleStrike = false, Strike = true });
        var xml = Packages.DocumentXml(Packages.Save(edited));
        Assert.DoesNotContain("dstrike", xml, StringComparison.Ordinal);
        Assert.Contains("<w:strike />", xml.Replace("<w:strike/>", "<w:strike />", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("dashLong", xml, StringComparison.Ordinal);

        var tex = LatexFile.Export(document).Tex;
        Assert.Contains("\\MakeUppercase{", tex, StringComparison.Ordinal);
        Assert.Contains("\\xout{", tex, StringComparison.Ordinal);
        var back = LatexFile.Load(Encoding.UTF8.GetBytes(tex));
        var run = ((Paragraph)back.Blocks.First(b => b.PlainText.Contains("Texto", StringComparison.Ordinal))).Inlines.OfType<TextRun>().First();
        Assert.True(run.Format.AllCaps);
        Assert.True(run.Format.DoubleStrike);
    }

    [Theory]
    [InlineData(TextCase.Sentence, "hola MUNDO. ¿qué TAL? bien", "Hola mundo. ¿Qué tal? Bien")]
    [InlineData(TextCase.Lower, "Hola MUNDO", "hola mundo")]
    [InlineData(TextCase.Upper, "Hola mundo ñandú", "HOLA MUNDO ÑANDÚ")]
    [InlineData(TextCase.Words, "el CAMINO de la vida", "El Camino De La Vida")]
    [InlineData(TextCase.Toggle, "Hola Mundo", "hOLA mUNDO")]
    public void Recase_matches_word(TextCase kind, string text, string expected) =>
        Assert.Equal(expected, Editing.Recase(text, kind));

    [Fact]
    public void Change_case_keeps_each_run_format_and_spans_paragraphs()
    {
        var document = Packages.Load(Features) with
        {
            Blocks =
            [
                new Paragraph(null, [new TextRun("uno "), new TextRun("DOS", new RunFormat(Bold: true))]),
                new Paragraph(null, [new TextRun("tres cuatro")]),
            ],
        };
        var changed = document.ChangeCase(new TextPosition(BlockPath.Top(0), 2), new TextPosition(BlockPath.Top(1), 4), TextCase.Upper);
        var first = (Paragraph)changed.Blocks[0];
        Assert.Equal("unO DOS", first.PlainText);
        Assert.True(((TextRun)first.Inlines.Last()).Format.Bold);
        Assert.Equal("TRES cuatro", changed.Blocks[1].PlainText);
    }
}
