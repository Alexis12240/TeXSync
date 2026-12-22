using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Rtf;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>
/// Color de fuente, resaltado, tachado, subíndice, superíndice y Copiar formato: se editan, se ven y pasan por Word,
/// LaTeX, HTML y RTF.
/// </summary>
public sealed class TextFormatTests
{
    public TextFormatTests() => Headless.Start();

    private static readonly RunFormat Rich = new(Color: "C00000", Strike: true, Highlight: "FFFF00", Script: ScriptPosition.Subscript);

    private static TextPosition At(int offset) => new(BlockPath.Top(0), offset);

    private static Document Blank(params Inline[] inlines) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [.. inlines])] };

    private static List<TextRun> Runs(Document document, int block = 0) => [.. ((Paragraph)document.Blocks[block]).Inlines.OfType<TextRun>()];

    [Fact]
    public void Subscript_and_superscript_exclude_each_other_and_strike_toggles()
    {
        var document = Blank(new TextRun("H2O"));

        var sub = document.ToggleFormat(At(1), At(2), FormatToggle.Subscript);
        Assert.Equal(ScriptPosition.Subscript, Runs(sub)[1].Format.Script);

        var super = sub.ToggleFormat(At(1), At(2), FormatToggle.Superscript);
        Assert.Equal(ScriptPosition.Superscript, Runs(super)[1].Format.Script);

        var back = super.ToggleFormat(At(1), At(2), FormatToggle.Superscript);
        Assert.Equal(ScriptPosition.Normal, Runs(back)[1].Format.Script);

        var struck = document.ToggleFormat(At(0), At(3), FormatToggle.Strike);
        Assert.True(Assert.Single(Runs(struck)).Format.Strike);
        Assert.False(Assert.Single(Runs(struck.ToggleFormat(At(0), At(3), FormatToggle.Strike))).Format.Strike);
    }

    [Fact]
    public void Color_and_highlight_apply_to_the_selection_and_can_be_cleared()
    {
        var document = Blank(new TextRun("rojo y amarillo"));

        var colored = document.SetColor(At(0), At(4), "FF0000").SetHighlight(At(7), At(15), "FFFF00");
        var runs = Runs(colored);
        Assert.Equal(["rojo", " y ", "amarillo"], runs.Select(r => r.Text));
        Assert.Equal("FF0000", runs[0].Format.Color);
        Assert.Equal("FFFF00", runs[2].Format.Highlight);

        var cleared = colored.SetColor(At(0), At(15), null).SetHighlight(At(0), At(15), null);
        Assert.All(Runs(cleared), r => Assert.Equal(default, r.Format));
    }

    [Fact]
    public void Unformatted_text_keeps_its_fingerprint()
    {
        // Lo ya importado no debe parecer cambiado solo porque el formato tiene atributos nuevos.
        Assert.Equal(new TextRun("a").Fingerprint, new TextRun("a", new RunFormat(Strike: false, Highlight: null)).Fingerprint);
        Assert.NotEqual(new TextRun("a").Fingerprint, new TextRun("a", new RunFormat(Strike: true)).Fingerprint);
        Assert.NotEqual(new TextRun("a").Fingerprint, new TextRun("a", new RunFormat(Script: ScriptPosition.Superscript)).Fingerprint);
    }

    [Fact]
    public void Word_saves_and_reads_back_every_new_attribute_without_schema_errors()
    {
        var document = Blank(
            new TextRun("H"),
            new TextRun("2", Rich),
            new TextRun("O"),
            new TextRun("x", new RunFormat(Script: ScriptPosition.Superscript, Highlight: "123456")));

        var package = Save(document);
        var xml = DocumentXml(package);
        Assert.Contains("<w:vertAlign w:val=\"subscript\" />", xml, StringComparison.Ordinal);
        Assert.Contains("<w:vertAlign w:val=\"superscript\" />", xml, StringComparison.Ordinal);
        Assert.Contains("<w:strike />", xml, StringComparison.Ordinal);
        Assert.Contains("<w:highlight w:val=\"yellow\" />", xml, StringComparison.Ordinal);

        // Un color que no es de resaltado de Word va como sombreado del texto.
        Assert.Contains("w:fill=\"123456\"", xml, StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(package));

        var runs = Runs(Load(package));
        Assert.Equal(Rich, runs.Single(r => r.Text == "2").Format);
        Assert.Equal(new RunFormat(Script: ScriptPosition.Superscript, Highlight: "123456"), runs.Single(r => r.Text == "x").Format);
    }

    [Fact]
    public void Word_double_strike_and_highlight_names_are_read()
    {
        var package = Save(Blank(new TextRun("doble")));
        var xml = DocumentXml(package);
        var edited = WithDocumentXml(package, xml.Replace(
            "<w:t>doble</w:t>",
            "<w:rPr><w:dstrike /><w:highlight w:val=\"cyan\" /><w:shd w:val=\"clear\" w:fill=\"FF0000\" /></w:rPr><w:t>doble</w:t>",
            StringComparison.Ordinal));
        Assert.NotEqual(xml, DocumentXml(edited));

        var format = Assert.Single(Runs(Load(edited))).Format;
        Assert.True(format.DoubleStrike);
        Assert.False(format.Strike);

        // El resaltado se ve por encima del sombreado.
        Assert.Equal("00FFFF", format.Highlight);
    }

    [Fact]
    public void Editing_the_format_of_an_imported_run_changes_only_those_properties()
    {
        var package = Save(Blank(new TextRun("texto", new RunFormat(Bold: true))));
        var loaded = Load(package);
        var edited = loaded.ToggleFormat(At(0), At(5), FormatToggle.Strike).SetHighlight(At(0), At(5), "00FF00");

        var saved = Save(edited);
        var xml = DocumentXml(saved);
        Assert.Contains("<w:b />", xml, StringComparison.Ordinal);
        Assert.Contains("<w:strike />", xml, StringComparison.Ordinal);
        Assert.Contains("<w:highlight w:val=\"green\" />", xml, StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(saved));

        var removed = DocumentXml(Save(Load(saved).ToggleFormat(At(0), At(5), FormatToggle.Strike).SetHighlight(At(0), At(5), null)));
        Assert.DoesNotContain("strike", removed, StringComparison.Ordinal);
        Assert.DoesNotContain("highlight", removed, StringComparison.Ordinal);
    }

    [Fact]
    public void Html_copies_and_pastes_the_new_attributes()
    {
        var clipping = new Clipping([new Paragraph(null, [new TextRun("H"), new TextRun("2", Rich), new TextRun("n", new RunFormat(Script: ScriptPosition.Superscript))])]);

        var back = HtmlClipboard.Read(HtmlClipboard.Write(clipping, windowsHeader: true))!;
        var runs = back.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).ToList();
        var two = runs.Single(r => r.Text == "2").Format;
        Assert.True(two.Strike);
        Assert.Equal(ScriptPosition.Subscript, two.Script);
        Assert.Equal("FFFF00", two.Highlight);
        Assert.Equal("C00000", two.Color);
        Assert.Equal(ScriptPosition.Superscript, runs.Single(r => r.Text == "n").Format.Script);
    }

    [Fact]
    public void Html_from_word_and_the_web_brings_highlight_strike_and_scripts()
    {
        var clipping = HtmlClipboard.Read(
            "<p><span style='background:yellow;mso-highlight:yellow'>Word</span> <mark>web</mark> <del>no</del>"
            + " <span style='text-decoration:line-through'>css</span> x<sup>2</sup> CO<sub>2</sub></p>"
            + "<div style='background:#EEEEEE'>fondo de bloque</div>")!;
        var runs = clipping.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).ToList();

        Assert.Equal("FFFF00", runs.Single(r => r.Text == "Word").Format.Highlight);
        Assert.Equal("FFFF00", runs.Single(r => r.Text == "web").Format.Highlight);
        Assert.True(runs.Single(r => r.Text == "no").Format.Strike);
        Assert.True(runs.Single(r => r.Text == "css").Format.Strike);
        Assert.Equal([ScriptPosition.Superscript, ScriptPosition.Subscript], runs.Where(r => r.Text == "2").Select(r => r.Format.Script));
        Assert.Null(runs.Single(r => r.Text.Contains("fondo", StringComparison.Ordinal)).Format.Highlight);
    }

    [Fact]
    public void Rtf_copies_and_pastes_the_new_attributes()
    {
        var clipping = new Clipping([new Paragraph(null, [new TextRun("H"), new TextRun("2", Rich), new TextRun("n", new RunFormat(Script: ScriptPosition.Superscript))])]);

        var back = RtfClipboard.Read(Encoding.Latin1.GetBytes(RtfClipboard.Write(clipping)))!;
        var runs = back.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).ToList();
        var two = runs.Single(r => r.Text == "2").Format;
        Assert.True(two.Strike);
        Assert.Equal(ScriptPosition.Subscript, two.Script);
        Assert.Equal("FFFF00", two.Highlight);
        Assert.Equal("C00000", two.Color);
        Assert.Equal(ScriptPosition.Superscript, runs.Single(r => r.Text == "n").Format.Script);
    }

    [Fact]
    public void Latex_export_writes_compilable_commands()
    {
        var export = LatexFile.Export(Blank(new TextRun("H"), new TextRun("2", Rich), new TextRun("O"), new TextRun("n", new RunFormat(Script: ScriptPosition.Superscript))));

        Assert.Contains("\\IfFileExists{ulem.sty}{\\usepackage[normalem]{ulem}}{\\providecommand{\\sout}{}}", export.Tex, StringComparison.Ordinal);
        Assert.Contains("\\usepackage{xcolor}", export.Tex, StringComparison.Ordinal);
        Assert.Contains("H\\colorbox[HTML]{FFFF00}{\\textsubscript{\\sout{\\textcolor[HTML]{C00000}{2}}}}O\\textsuperscript{n}", export.Tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Latex_reads_the_commands_as_editable_format_and_keeps_the_source()
    {
        const string tex = "\\documentclass{article}\n\\usepackage[normalem]{ulem}\n\\usepackage{xcolor}\n\\begin{document}\n"
            + "H\\textsubscript{2}O, x\\textsuperscript{2}, \\sout{no} y \\colorbox{yellow}{ojo}.\n\\end{document}\n";
        var document = LatexFile.Load(Encoding.UTF8.GetBytes(tex));
        var runs = document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).ToList();

        Assert.Equal(ScriptPosition.Subscript, runs.Single(r => r.Text == "2" && r.Format.Script == ScriptPosition.Subscript).Format.Script);
        Assert.Contains(runs, r => r.Text == "2" && r.Format.Script == ScriptPosition.Superscript);
        Assert.True(runs.Single(r => r.Text == "no").Format.Strike);
        Assert.NotNull(runs.Single(r => r.Text == "ojo").Format.Highlight);

        // Sin cambios, el archivo sale igual.
        Assert.Equal(tex, LatexFile.Export(document).Tex);
    }

    [Fact]
    public void Format_painter_carries_the_format_to_the_next_selection_once_or_until_escape()
    {
        var editor = new DocumentEditor(Blank(new TextRun("uno", Rich), new TextRun(" dos tres")));
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveHorizontal(1, extend: false);
        editor.PickFormat();
        Assert.True(editor.Painting);

        // Seleccionar " dos" y soltar: se aplica una vez y la brocha se descarga.
        editor.MoveHorizontal(2, extend: false);
        for (var i = 0; i < 4; i++)
        {
            editor.MoveHorizontal(1, extend: true);
        }

        editor.Release();
        Assert.False(editor.Painting);
        Assert.Equal(Rich, Runs(editor.Document).Single(r => r.Text.Contains("dos", StringComparison.Ordinal)).Format);
        Assert.Contains(Runs(editor.Document), r => r.Text == " tres" && r.Format == default);

        // Con doble clic sigue cargada hasta Esc.
        editor.PickFormat(sticky: true);
        editor.Release();
        Assert.True(editor.Painting);
        Assert.True(editor.CancelPaint());
        Assert.False(editor.Painting);
    }

    [Fact]
    public void Copy_and_paste_format_with_the_keyboard_commands()
    {
        var editor = new DocumentEditor(Blank(new TextRun("uno", Rich), new TextRun(" dos")));
        editor.MoveToDocumentEdge(end: false, extend: false);
        editor.MoveHorizontal(1, extend: false);
        editor.CopyFormat();

        editor.MoveToDocumentEdge(end: true, extend: false);
        for (var i = 0; i < 3; i++)
        {
            editor.MoveHorizontal(-1, extend: true);
        }

        editor.PasteFormat();
        Assert.Equal(Rich, Runs(editor.Document).Single(r => r.Text == "dos").Format);
    }

    [Fact]
    public void Small_caps_pass_through_word_latex_html_and_rtf()
    {
        var caps = new RunFormat(SmallCaps: true);
        var document = Blank(new TextRun("Versalitas", caps));

        var package = Save(document);
        Assert.Contains("<w:smallCaps />", DocumentXml(package), StringComparison.Ordinal);
        Assert.Empty(SchemaErrorList(package));
        Assert.Equal(caps, Assert.Single(Runs(Load(package))).Format);

        Assert.Contains("\\textsc{Versalitas}", LatexFile.Export(document).Tex, StringComparison.Ordinal);
        var tex = LatexFile.Load(Encoding.UTF8.GetBytes("\\documentclass{article}\n\\begin{document}\n\\textsc{Hola} {\\scshape mundo}\n\\end{document}\n"));
        Assert.All(tex.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).Where(r => r.Text.Trim().Length > 0), r => Assert.True(r.Format.SmallCaps));

        var clipping = new Clipping([new Paragraph(null, [new TextRun("Versalitas", caps)])]);
        Assert.True(HtmlClipboard.Read(HtmlClipboard.Write(clipping, windowsHeader: true))!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).Single().Format.SmallCaps);
        Assert.True(RtfClipboard.Read(Encoding.Latin1.GetBytes(RtfClipboard.Write(clipping)))!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>()).Single().Format.SmallCaps);

        // Las minúsculas se dibujan como mayúsculas más pequeñas: más ancho que en minúsculas, menos que en mayúsculas.
        var drawn = Width(PageLayout.Paginate(document)[0]);
        Assert.InRange(drawn, Width(PageLayout.Paginate(Blank(new TextRun("Versalitas")))[0]), Width(PageLayout.Paginate(Blank(new TextRun("VERSALITAS")))[0]));
    }

    [Fact]
    public void Clear_formatting_removes_direct_format_and_returns_to_normal()
    {
        var document = Blank(new TextRun("todo", Rich with { Bold = true }));
        var styled = document.SetStyle(At(0), At(0), "Heading1").SetAlignment(At(0), At(0), ParagraphAlignment.Center);

        var cleared = styled.ClearFormatting(At(0), At(4));
        var paragraph = (Paragraph)cleared.Blocks[0];
        Assert.Null(paragraph.StyleId);
        Assert.Null(paragraph.Alignment);
        Assert.Equal(default, Assert.Single(Runs(cleared)).Format);

        var editor = new DocumentEditor(styled);
        editor.SelectAll();
        editor.ClearCharacterFormat();
        Assert.Equal(default, Assert.Single(Runs(editor.Document)).Format);
        Assert.Equal("Heading1", ((Paragraph)editor.Document.Blocks[0]).StyleId);
    }

    [Fact]
    public void Superscript_text_is_laid_out_smaller_than_the_line()
    {
        var plain = PageLayout.Paginate(Blank(new TextRun("xxxxxxxxxx")))[0];
        var raised = PageLayout.Paginate(Blank(new TextRun("xxxxxxxxxx", new RunFormat(Script: ScriptPosition.Superscript))))[0];
        Assert.True(Width(raised) < Width(plain) * 0.8, $"{Width(raised)} vs {Width(plain)}");
    }

    private static double Width(LaidOutPage page) => page.Items.OfType<TextPrimitive>().Single().Line.WidthIncludingTrailingWhitespace;
}
