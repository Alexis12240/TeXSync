using System.Text;
using TeXSync.Fidelity;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Model;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>HTML del portapapeles: pegar con formato desde la web o Word, y copiar hacia ellos.</summary>
public sealed class HtmlClipboardTests
{
    [Fact]
    public void Web_html_becomes_paragraphs_headings_lists_and_formatted_runs()
    {
        var clipping = HtmlClipboard.Read("""
            <html><head><style>p { color: red }</style><title>t</title></head><body>
            <h2>Resultados</h2>
            <p style="text-align:center">Texto <b>en negrita</b>, <em>cursiva</em> y <span style="font-family:'Georgia', serif; font-size:16px; color:#1f4e79">azul</span>.<br>Otra&nbsp;línea &amp; más</p>
            <ul><li>uno</li><li>dos<ol><li>a</li></ol></li></ul>
            <script>alert(1)</script>
            </body></html>
            """)!;

        var paragraphs = clipping.Blocks.Cast<Paragraph>().ToList();
        Assert.Equal(["Resultados", "Texto en negrita, cursiva y azul.\nOtra línea & más", "uno", "dos", "a"], paragraphs.Select(p => p.PlainText));
        Assert.Equal("Heading2", paragraphs[0].StyleId);
        Assert.Equal(ParagraphAlignment.Center, paragraphs[1].Alignment);
        var runs = paragraphs[1].Inlines.Cast<TextRun>().ToList();
        Assert.Contains(runs, r => r is { Text: "en negrita", Format.Bold: true });
        Assert.Contains(runs, r => r is { Text: "cursiva", Format.Italic: true });
        Assert.Contains(runs, r => r is { Text: "azul", Format: { Font: "Georgia", Size: 12, Color: "1F4E79" } });

        var bullets = clipping.Styles.Lists[paragraphs[2].List!.Value.List];
        Assert.False(bullets.IsNumbered(0));
        Assert.Equal(paragraphs[2].List, paragraphs[3].List);
        Assert.Equal(1, paragraphs[4].List!.Value.Level);
        Assert.True(clipping.Styles.Lists[paragraphs[4].List!.Value.List].IsNumbered(1));
    }

    [Fact]
    public void Word_html_with_its_header_lists_and_merged_table_cells_is_understood()
    {
        const string Fragment = """
            <p class=MsoListParagraphCxSpFirst style='text-indent:-.25in;mso-list:l0 level1 lfo1'><![if !supportLists]><span>1.<span style='font:7.0pt "Times New Roman"'>&nbsp;&nbsp; </span></span><![endif]>Primero<o:p></o:p></p>
            <p class=MsoListParagraphCxSpLast style='mso-list:l0 level1 lfo1'><![if !supportLists]><span>2.</span><![endif]>Segundo</p>
            <p class=MsoNormal><o:p>&nbsp;</o:p></p>
            <table class=MsoTableGrid border=1>
             <tr><td rowspan=2><p class=MsoNormal>A</p></td><td><p class=MsoNormal>B</p></td></tr>
             <tr><td><p class=MsoNormal>C</p></td></tr>
            </table>
            """;
        var clipping = HtmlClipboard.Read(WindowsHtml(Fragment))!;

        var first = Assert.IsType<Paragraph>(clipping.Blocks[0]);
        var second = Assert.IsType<Paragraph>(clipping.Blocks[1]);
        Assert.Equal(("Primero", "Segundo"), (first.PlainText, second.PlainText));
        Assert.Equal(first.List, second.List);
        Assert.True(clipping.Styles.Lists[first.List!.Value.List].IsNumbered(0));
        Assert.Equal(string.Empty, clipping.Blocks[2].PlainText);

        var table = Assert.IsType<Table>(clipping.Blocks[3]);
        Assert.Equal(2, table.Grid.Length);
        Assert.Equal(VerticalMerge.Restart, table.Rows[0].Cells[0].Merge);
        Assert.Equal(VerticalMerge.Continue, table.Rows[1].Cells[0].Merge);
        Assert.Equal("C", table.Rows[1].Cells[1].PlainText);
    }

    [Fact]
    public void Embedded_images_are_kept_and_pasted_html_saves_as_valid_word()
    {
        var features = Load(CorpusGenerator.Features());
        var png = Convert.ToBase64String(features.Resources.Find(features.Resources.Ids.First())!.Bytes.Span);
        var clipping = HtmlClipboard.Read($"<p>Foto: <img src=\"data:image/png;base64,{png}\" width=\"96\"></p><h1>Fin</h1>")!;
        var image = Assert.Single(((Paragraph)clipping.Blocks[0]).Inlines.OfType<Image>());
        Assert.Equal(1, image.Width.Inches, 3);

        var target = DocxFile.New(PageSetup.ForRegion("ES"), "es-ES");
        var (pasted, _) = target.Paste(target.Start()!.Value, clipping);
        var saved = Save(pasted);
        Assert.Equal(0, SchemaErrors(saved));
        var reopened = Load(saved);
        Assert.Single(reopened.Resources.Ids);
        Assert.Contains(reopened.Blocks.OfType<Paragraph>(), p => p.StyleId == "Heading1" && p.PlainText == "Fin");
    }

    [Fact]
    public void Written_html_has_a_valid_windows_header_and_reads_back()
    {
        var document = Load(CorpusGenerator.Features());
        var clipping = document.Copy(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(document.Blocks.Length - 1), 0));

        var html = HtmlClipboard.Write(clipping, windowsHeader: true);

        var bytes = Encoding.UTF8.GetBytes(html);
        int Offset(string name) => int.Parse(html.Split(name + ":")[1][..10], System.Globalization.CultureInfo.InvariantCulture);
        Assert.StartsWith("<html>", Encoding.UTF8.GetString(bytes[Offset("StartHTML")..]), StringComparison.Ordinal);
        Assert.StartsWith("<!--EndFragment-->", Encoding.UTF8.GetString(bytes[Offset("EndFragment")..]), StringComparison.Ordinal);
        Assert.Equal(bytes.Length, Offset("EndHTML"));

        var back = HtmlClipboard.Read(html)!;
        Assert.Contains("Control PID en motor DC", back.PlainText, StringComparison.Ordinal);
        Assert.Equal(2, back.Blocks.OfType<Table>().Count());
        Assert.Contains(back.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines), i => i is TextRun { Text: "negritas", Format.Bold: true });
        Assert.NotEmpty(back.Resources.Ids);
    }

    private static string WindowsHtml(string fragment) =>
        HtmlClipboard.Write(new Clipping([]), windowsHeader: true).Replace("<!--StartFragment-->", "<!--StartFragment-->" + fragment, StringComparison.Ordinal);
}
