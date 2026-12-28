using System.Collections.Immutable;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Html;
using TeXSync.Formats.OpenXml;
using TeXSync.Formats.Rtf;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Ecuaciones y comentarios entre TeXSync y Word por el portapapeles, con el HTML tal como lo escribe Word.</summary>
public sealed class WordClipboardTests
{
    /// <summary>Una integral como la deja Word: formato cruzado con las etiquetas de la ecuación, renglones partidos y, detrás, su imagen.</summary>
    private const string WordEquation = """
        <html xmlns:v="urn:schemas-microsoft-com:vml" xmlns:m="http://schemas.microsoft.com/office/2004/12/omml"><body lang=ES-MX>
        <!--StartFragment--><p class=MsoNormal>Sea <!--[if gte msEquation 12]><m:oMath><m:nary><m:naryPr><m:limLoc
         m:val="subSup"/><span style='font-size:14.0pt;font-family:"Cambria Math",serif;
        font-style:italic'><m:ctrlPr></m:ctrlPr></span></m:naryPr><m:sub><b
         style='mso-bidi-font-weight:normal'><span lang=EN-US style='font-family:"Cambria Math",serif'><m:r><m:rPr><m:scr
          m:val="roman"/><m:sty m:val="b"/></m:rPr>0</m:r></span></b></m:sub><m:sup><i><span><m:r>1</m:r></span></i></m:sup><m:e><m:sSup><m:sSupPr><span
          style='font-style:italic'><m:ctrlPr></m:ctrlPr></span></m:sSupPr><m:e><i
          style='mso-bidi-font-style:normal'><span><m:r>x</m:r></span></i></m:e><m:sup><i><span><m:r>2</m:r></span></i></m:sup></m:sSup><m:r>&lt;</m:r></m:e></m:nary></m:oMath><![endif]--><![if !msEquation]><span
        style='font-size:11.0pt'><!--[if gte vml 1]><v:shape id="_x0000_i1025" style='width:30pt'>
         <v:imagedata src="file:///C:/no/clip_image001.png" o:title=""/>
        </v:shape><![endif]--><![if !vml]><img width=40 height=20
        src="file:///C:/no/clip_image002.png" alt="No se ve" v:shapes="_x0000_i1025"><![endif]></span><![endif]> y
        ya.<o:p></o:p></p><!--EndFragment--></body></html>
        """;

    /// <summary>«uno dos tres.» con «dos» comentado por Ana, y la respuesta de Luis, como lo copia Word.</summary>
    private const string WordComment = """
        <html><body><!--StartFragment--><p class=MsoNormal>uno <a
        style='mso-comment-reference:LP_2;mso-comment-date:20261227T2115;mso-comment-parent:
        1'></a><a style='mso-comment-reference:AL_1;mso-comment-date:20261227T2113'><span
        style='mso-comment-continuation:2'><b>dos</b></span></a><span class=MsoCommentReference><span
        style='font-size:8.0pt'><![if !supportAnnotations]><a class=msocomanchor id="_anchor_1"
        onmouseover="msoCommentShow('_anchor_1','_com_1')"
        onmouseout="msoCommentHide('_com_1')" href="#_msocom_1" language=JavaScript
        name="_msoanchor_1">[AL1]</a><![endif]><span style='mso-special-character:comment'>&nbsp;</span></span></span><span
        class=MsoCommentReference><span style='font-size:8.0pt'><![if !supportAnnotations]><a class=msocomanchor id="_anchor_2"
        href="#_msocom_2" language=JavaScript name="_msoanchor_2">[LP2]</a><![endif]><span
        style='mso-special-character:comment'>&nbsp;</span></span></span> tres.<o:p></o:p></p>

        <div style='mso-element:comment-list'><![if !supportAnnotations]>

        <hr class=msocomoff align=left size=1 width="33%">

        <![endif]>

        <div style='mso-element:comment'><![if !supportAnnotations]>

        <div id="_com_1" class=msocomtxt language=JavaScript
        onmouseover="msoCommentShow('_anchor_1','_com_1')"
        onmouseout="msoCommentHide('_com_1')"><![endif]><span style='mso-comment-author:
        "Ana López";mso-comment-providerid:None'><![if !supportAnnotations]><a
        name="_msocom_1"></a><![endif]></span>

        <p class=MsoCommentText><span class=MsoCommentReference><span style='font-size:
        8.0pt'><span style='mso-special-character:comment'>&nbsp;<![if !supportAnnotations]><a
        href="#_msoanchor_1" class=msocomoff>[AL1]</a><![endif]></span></span></span>Revisar
        esto.<o:p></o:p></p>

        <p class=MsoCommentText>Y otra línea.<o:p></o:p></p>

        <![if !supportAnnotations]></div>

        <![endif]></div>

        <div style='mso-element:comment'><![if !supportAnnotations]>

        <div id="_com_2" class=msocomtxt language=JavaScript><![endif]><span style='mso-comment-author:Luis'><![if !supportAnnotations]><a
        name="_msocom_2"></a><![endif]></span>

        <p class=MsoCommentText><span class=MsoCommentReference><span style='font-size:8.0pt'><span
        style='mso-special-character:comment'>&nbsp;<![if !supportAnnotations]><a href="#_msoanchor_2"
        class=msocomoff>[LP2]</a><![endif]></span></span></span>De acuerdo.<o:p></o:p></p>

        <![if !supportAnnotations]></div>

        <![endif]></div>

        </div>

        <!--EndFragment--></body></html>
        """;

    private static Document Blank(string text) =>
        DocxFile.New(PageSetup.ForRegion("MX"), "es-MX") with { Blocks = [new Paragraph(null, [new TextRun(text)])] };

    private static Clipping Copied(params ImmutableArray<Inline> inlines) => new([new Paragraph(null, inlines)]);

    [Fact]
    public void A_Word_equation_is_pasted_as_an_equation_and_not_as_its_picture()
    {
        var paragraph = Assert.IsType<Paragraph>(Assert.Single(HtmlClipboard.Read(WordEquation, OfficeMath.Read)!.Blocks));
        var equation = Assert.Single(paragraph.Inlines.OfType<Equation>());
        Assert.Equal("\\int_{\\mathbf{0}}^1{x^2<}", equation.Latex);
        Assert.False(equation.Display);
        Assert.Equal("Sea  y ya.", paragraph.PlainText);
        Assert.Contains("No se ve", HtmlClipboard.Read(WordEquation)!.PlainText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\\frac{a+b}{2}", false)]
    [InlineData("\\sum_{n=1}^{\\infty}{\\frac{1}{n^2}}=\\frac{\\pi^2}{6}", true)]
    [InlineData("\\sqrt{x}+\\sqrt[3]{y}", false)]
    [InlineData("\\begin{pmatrix} a & b \\\\ c & d \\end{pmatrix}", true)]
    [InlineData("\\mathbb{R}\\to\\mathrm{abc}", false)]
    [InlineData("a<b\\text{ si } c>d", false)]
    public void An_equation_goes_to_Word_as_an_equation_and_comes_back(string latex, bool display)
    {
        // Lo que de verdad cuenta es la ecuación de Word: la ida y la vuelta han de dar la misma.
        var equation = new Equation(latex, display);
        var html = HtmlClipboard.Write(Copied(equation), windowsHeader: true, equation: OfficeMath.Write);
        Assert.Contains("xmlns:m=\"http://schemas.microsoft.com/office/2004/12/omml\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<m:t", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Hide m:val=\"1\"", html, StringComparison.Ordinal);

        var back = Assert.IsType<Equation>(Assert.Single(((Paragraph)Assert.Single(HtmlClipboard.Read(html, OfficeMath.Read)!.Blocks)).Inlines));
        Assert.Equal(display, back.Display);
        Assert.Equal(OfficeMath.Write(equation), OfficeMath.Write(back));

        // Quien no entiende las ecuaciones de Word sigue viendo el código.
        Assert.Contains(latex.Split(' ')[0], HtmlClipboard.Read(html)!.PlainText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_display_equation_goes_to_Word_in_its_own_paragraph()
    {
        var html = HtmlClipboard.Write(Copied(new TextRun("Antes "), new Equation("x", true), new TextRun(" después")), windowsHeader: false, equation: OfficeMath.Write);
        Assert.Equal(3, HtmlClipboard.Read(html, OfficeMath.Read)!.Blocks.Length);
    }

    [Fact]
    public void An_equation_in_RTF_uses_the_words_of_Word()
    {
        var rtf = RtfClipboard.Write(Copied(new Equation("\\sqrt{x}+\\mathrm{d}∈\\mathbb{R}", true)), equation: OfficeMath.Write);
        Assert.Contains(@"{\mmath{\*\moMathPara{\*\moMath{\mrad{\mradPr{\mdegHide on}}{\mdeg}{\me{", rtf, StringComparison.Ordinal);
        Assert.Contains(@"\i {\mr\mscr0\msty2 x}}", rtf, StringComparison.Ordinal);
        Assert.Contains(@"{\mr\mscr3\msty", rtf, StringComparison.Ordinal);
        Assert.Contains(@"\u8712?", rtf, StringComparison.Ordinal);
        Assert.Equal(rtf.Count(c => c == '{'), rtf.Count(c => c == '}'));
    }

    [Fact]
    public void A_commented_Word_text_brings_its_comments_and_not_their_words()
    {
        var clipping = HtmlClipboard.Read(WordComment, OfficeMath.Read)!;
        Assert.Equal("uno dos tres.", clipping.PlainText);

        var (document, comment) = Blank("ya había").AddComment(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(0), 2), "Mío", "Eva", "E", DateTimeOffset.Now);
        (document, _) = document.Paste(new TextPosition(BlockPath.Top(0), 8), clipping);
        Assert.Equal("ya habíauno dos tres.", document.Blocks[0].PlainText);

        var comments = document.Comments().ToList();
        Assert.Equal(["Mío", "Revisar esto.\nY otra línea.", "De acuerdo."], comments.Select(c => c.Comment.Text));
        Assert.Equal(3, comments.Select(c => c.Comment.Id).Distinct().Count());
        var (first, from, to) = comments[1];
        Assert.Equal(("Ana López", "AL", "2026-12-27T21:13:00Z"), (first.Author, first.Initials, first.Date));
        Assert.Equal((12, 15), (from.Offset, to.Offset));
        Assert.Equal((first.Id, "Luis"), (comments[2].Comment.ParentId, comments[2].Comment.Author));
        Assert.Empty(Packages.SchemaErrorList(Packages.Save(document)));
        Assert.Equal(3, Packages.Load(Packages.Save(document)).Comments().Count());
    }

    [Fact]
    public void Pasting_without_comments_leaves_only_the_text()
    {
        var (document, _) = Blank(string.Empty).Paste(new TextPosition(BlockPath.Top(0), 0), HtmlClipboard.Read(WordComment)! with { WithComments = false });
        Assert.Equal("uno dos tres.", document.Blocks[0].PlainText);
        Assert.Empty(document.Comments());
        Assert.DoesNotContain(((Paragraph)document.Blocks[0]).Inlines, i => i is CommentMark);
    }

    [Fact]
    public void A_comment_keeps_the_hour_of_whoever_wrote_it_as_in_Word()
    {
        // 21:13 en Cancún: Word escribe la hora de su reloj, aunque le ponga una Z.
        var when = new DateTimeOffset(2026, 12, 27, 21, 13, 0, TimeSpan.FromHours(-5));
        Assert.Equal("2026-12-27T21:13:00Z", ReviewDate.Write(when));
        Assert.Equal(new DateTime(2026, 12, 27, 21, 13, 0), ReviewDate.Read("2026-12-27T21:13:00Z")!.Value.LocalDateTime);
        Assert.Equal(new DateTime(2026, 12, 27, 21, 13, 0), ReviewDate.Read("2026-12-27T21:13:00-05:00")!.Value.LocalDateTime);
        Assert.Null(ReviewDate.Read("0001-01-01T00:00:00Z"));
        Assert.Null(ReviewDate.Read(null));

        var (document, _) = Blank("uno").AddComment(new TextPosition(BlockPath.Top(0), 0), new TextPosition(BlockPath.Top(0), 3), "Hola", "Ana", "A", when);
        Assert.Contains("w:date=\"2026-12-27T21:13:00Z\"", Encoding.UTF8.GetString(Unzipped(Packages.Save(document))), StringComparison.Ordinal);
    }

    private static byte[] Unzipped(byte[] package)
    {
        using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(package));
        using var part = zip.GetEntry("word/comments.xml")!.Open();
        using var bytes = new MemoryStream();
        part.CopyTo(bytes);
        return bytes.ToArray();
    }
}
