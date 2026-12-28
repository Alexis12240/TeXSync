using System.Text;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pptx;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Los dibujos que solo LaTeX sabe hacer, en las páginas, en Word y en PowerPoint, y de vuelta a su código (ADR-0038).</summary>
public sealed class LatexDrawingTests
{
    private const string Diagram = "\\begin{tikzpicture}\\node[caja] (a) {Entrada};\\draw[->] (a)--(3,0);\\end{tikzpicture}";

    private const string Preamble = """
        \usepackage{tikz}
        \usepackage{amsthm}
        \definecolor{vino}{HTML}{7A1E3A}
        \definecolor{otro}{HTML}{00FF00}
        \tikzset{caja/.style={draw=vino}}

        """;

    public LatexDrawingTests() => Headless.Start();

    private static Document Read(string body, string preamble = Preamble, string kind = "article") =>
        LatexFile.Load(Encoding.UTF8.GetBytes("\\documentclass{" + kind + "}\n" + preamble + "\\begin{document}\n" + body + "\n\\end{document}\n"));

    private static List<Image> Images(Document document) => [.. document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>()];

    private static LatexDrawing DrawingOf(Document document, Image image) => document.Resources.Find(image.ResourceId)!.Drawing!;

    [Fact]
    public void A_drawing_carries_its_code_and_only_what_it_needs()
    {
        var document = Read("Antes.\n\n" + Diagram + "\n\nDespués.");
        var drawing = DrawingOf(document, Assert.Single(Images(document)));

        Assert.Equal(Diagram, drawing.Code);
        Assert.Equal(["\\usepackage{tikz}", "\\definecolor{vino}{HTML}{7A1E3A}", "\\tikzset{caja/.style={draw=vino}}"], drawing.Preamble);
    }

    [Theory]
    [InlineData("\\newcommand{\\mio}{\\begin{tikzpicture}\\draw (0,0)--(1,1);\\end{tikzpicture}}", "\\mio", "\\mio")]
    [InlineData("", "\\resizebox{3cm}{!}{\\begin{tikzpicture}\\draw (0,0)--(1,1);\\end{tikzpicture}}", null)]
    [InlineData("", "\\tikz[baseline]\\draw (0,0) circle (1ex);", null)]
    [InlineData("\\usepackage{tikz-cd}", "\\[\\begin{tikzcd} A \\arrow[r] & B \\end{tikzcd}\\]", null)]
    public void Drawings_are_found_however_they_are_written(string preamble, string body, string? code)
    {
        var document = Read(body, "\\usepackage{tikz}\n" + preamble + "\n");
        Assert.Equal(code ?? body, DrawingOf(document, Assert.Single(Images(document))).Code);
    }

    [Fact]
    public void The_code_travels_inside_the_picture()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var drawing = new LatexDrawing(Diagram, ["\\usepackage{tikz}"], 120.5, 40);
        var read = LatexDrawing.Read(drawing.Embed(png));

        Assert.NotNull(read);
        Assert.Equal((drawing.Code, 120.5, 40d), (read.Code, read.Width, read.Height));
        Assert.Equal(drawing.Preamble, read.Preamble);
        Assert.Null(LatexDrawing.Read(png));
    }

    [Fact]
    public void A_text_box_over_the_page_is_seen_when_its_LaTeX_is_opened_again()
    {
        var box = new Shape(Length.FromPoints(100), Length.FromPoints(50), [new Paragraph(null, [new TextRun("dentro")])])
        {
            TextBox = new InnerBox(0, 0.5, 1, 1),
            Floating = new FloatingPlacement(AnchorFrame.Page, Length.FromPoints(80), PositionAlignment.None, AnchorFrame.Paragraph, Length.FromPoints(30), PositionAlignment.None, TextWrap.InFrontOfText),
        };
        var tex = LatexFile.Export(Document.Empty with { Blocks = [new Paragraph(null, [new PreservedInline("wsp", string.Empty) { Shape = box }, new TextRun("fuera")])] }).Tex;
        var document = LatexFile.Load(Encoding.UTF8.GetBytes(tex));
        var image = Assert.Single(Images(document));

        // Su texto empieza a media altura, sin justificar, y el dibujo queda donde estaba.
        Assert.Contains("at (7.2,28.6) {\\begin{minipage}{85.6bp}\\normalfont\\normalsize\\raggedright", tex, StringComparison.Ordinal);
        Assert.Contains("dentro", DrawingOf(document, image).Code, StringComparison.Ordinal);
        Assert.DoesNotContain("remember picture", DrawingOf(document, image).Code, StringComparison.Ordinal);
        Assert.Equal((80, 30, TextWrap.InFrontOfText), (image.Floating!.OffsetX!.Value.Points, image.Floating.OffsetY!.Value.Points, image.Floating.Wrap));
        Assert.Equal(tex, LatexFile.Export(document).Tex);
    }

    [Theory]
    [InlineData("Word")]
    [InlineData("PowerPoint")]
    public void A_drawing_goes_to_Office_and_comes_back_as_its_code(string format)
    {
        var name = format == "Word" ? "a.docx" : "a.pptx";
        using var file = new MemoryStream();
        DocumentFile.Save(Read("\\section{Uno}\nAntes.\n\n" + Diagram + "\n\nDespués."), file, name);
        file.Position = 0;
        var tex = LatexFile.Export(format == "Word" ? DocxFile.Load(file) : PptxFile.Load(file)).Tex;

        Assert.Contains(Diagram, tex, StringComparison.Ordinal);
        Assert.Contains("\\tikzset{caja/.style={draw=vino}}", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("\\includegraphics", tex, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("blue!50", "8080FF")]
    [InlineData("vino!10", "F2E9EB")]
    [InlineData("red!50!black", "800000")]
    public void Mixed_colours_reach_the_cells(string colour, string expected)
    {
        var table = Read("\\begin{tabular}{cc}\\cellcolor{" + colour + "}1&2\\\\\\end{tabular}", Preamble + "\\usepackage[table]{xcolor}\n").Blocks.OfType<Table>().Single();
        Assert.Equal(expected, table.Rows[0].Cells[0].Shading);
    }

    [Fact]
    public void Slide_columns_stay_side_by_side_in_PowerPoint_and_back()
    {
        var talk = Read("\\begin{frame}{Dos}\\begin{columns}\\begin{column}{0.4\\textwidth}\\begin{itemize}\\item Uno\\end{itemize}\\end{column}\\begin{column}{0.5\\textwidth}Texto a la derecha\\end{column}\\end{columns}\\end{frame}", kind: "beamer");
        var slides = talk.AsSlides(PptxFile.New("es-ES"));
        var (left, right) = (Find("Uno"), Find("derecha"));

        Assert.Equal(left.Floating!.OffsetY, right.Floating!.OffsetY);
        Assert.True((left.Floating.OffsetX!.Value + left.Width).Emu <= right.Floating.OffsetX!.Value.Emu);
        Assert.Equal(2, LatexFile.Export(slides).Tex.Split("\\begin{column}{").Length - 1);

        Shape Find(string text) => slides.ObjectsOf(0).Select(o => o.Shape).Single(s => s.Blocks.Any(b => b.PlainText.Contains(text, StringComparison.Ordinal)));
    }

    [Fact]
    public void An_article_whose_class_becomes_beamer_has_a_slide_for_each_section()
    {
        var talk = Read("\\section{Uno}\nTexto.\n\n\\subsection{Dos}\nMás.", kind: "beamer");
        Assert.Equal(["Uno", "Dos"], talk.Blocks.OfType<Paragraph>().Where(p => p.StyleId == Slides.TitleStyle).Select(p => p.PlainText));
        Assert.Equal(2, talk.AsSlides(PptxFile.New("es-ES")).Blocks.Length);
        Assert.Contains("\\section{Uno}", LatexFile.Export(talk).Tex, StringComparison.Ordinal);
    }

    [Fact]
    public void LaTeX_draws_what_is_missing_and_it_does_not_count_as_a_change()
    {
        Assert.SkipUnless(TexDrawings.IsAvailable, "LaTeX no está instalado.");
        var document = Read("Antes.\n\n\\begin{tikzpicture}\\draw (0,0) rectangle (2,1);\\end{tikzpicture}\n\n\\begin{tikzpicture}\\ordenquenoexiste\\draw (0,0)--(1,0);\\end{tikzpicture}");
        var drawn = TexDrawings.Complete(document);
        var image = Images(drawn)[0];

        Assert.Equal("application/pdf", drawn.Resources.Find(image.ResourceId)!.ContentType);
        Assert.Equal(57.1, image.Width.Points, 0.5); // 2 cm y el grosor de la línea.
        Assert.Empty(LatexDrawings.Pending(drawn));
        Assert.Equal(LatexFile.Export(document).Tex, LatexFile.Export(drawn).Tex);
    }

    [Fact]
    public void A_drawing_appears_in_the_open_window_without_a_step_in_the_history()
    {
        Assert.SkipUnless(TexDrawings.IsAvailable, "LaTeX no está instalado.");
        Headless.Run(() =>
        {
            var window = new MainWindow();
            window.Show();
            var document = Read("\\begin{tikzpicture}\\draw (0,0) rectangle (3,1);\\end{tikzpicture}");
            window.Show(document, null, "Dibujo.tex");
            var code = window.CodePane.Text;
            TexDrawings.Draw(document, null);
            Assert.True(window.DrawAsync().IsCompletedSuccessfully);

            var shown = window.Pages.Document!;
            Assert.Equal("application/pdf", shown.Resources.Find(Assert.Single(Images(shown)).ResourceId)!.ContentType);
            Assert.Equal(code, window.CodePane.Text);
            Assert.False(window.Pages.CanUndo);
            window.Close();
        });
    }
}
