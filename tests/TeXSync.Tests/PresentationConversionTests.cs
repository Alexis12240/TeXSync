using TeXSync.App;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pptx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>Beamer a PowerPoint y de vuelta, y artículo a presentación y al revés (ADR-0033).</summary>
public sealed class PresentationConversionTests
{
    private const string Talk = """
        \documentclass[aspectratio=169]{beamer}
        \usetheme{Madrid}
        \title{Mi charla}
        \subtitle{Un repaso}
        \author{Ana Ruiz}
        \begin{document}
        \begin{frame}
          \titlepage
        \end{frame}
        \section{Oculta}
        \begin{frame}<1->[t]{Resultados}{En dos partes}
          Texto \alert<2>{importante} y $x^2$.
          \begin{itemize}
            \item<1-> Uno
            \item<2-> Dos
          \end{itemize}
          \pause
          \begin{block}{Nota}
            Dentro del bloque.
          \end{block}
        \end{frame}
        \frame{\frametitle{Final} Gracias.}
        \begin{frame}
          Sin título.
        \end{frame}
        \end{document}

        """;

    public PresentationConversionTests() => Headless.Start();

    private static Document Beamer(string tex) => LatexFile.Load(Encoding.UTF8.GetBytes(tex));

    private static string Tex(Document document) => LatexFile.Export(document).Tex;

    private static string[] Lines(Document document) => [.. document.Blocks.Select(b => b.PlainText.Trim())];

    private static string[] Titles(Document document) => [.. document.Blocks.OfType<Paragraph>().Where(p => p.StyleId == Slides.TitleStyle).Select(p => p.PlainText.Trim())];

    /// <summary>Convierte, guarda como PowerPoint, comprueba el paquete y lo vuelve a abrir.</summary>
    private static Document ToPowerPoint(Document document)
    {
        using var stream = new MemoryStream();
        PptxFile.Save(document.AsSlides(PptxFile.New("es-ES")), stream);
        stream.Position = 0;
        using (var package = PresentationDocument.Open(stream, false))
        {
            Assert.Empty(new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Microsoft365).Validate(package).Select(e => e.Path?.XPath + ": " + e.Description));
        }

        return PptxFile.Load(new MemoryStream(stream.ToArray()));
    }

    private static string TextOf(Document slides, int slide, SlideRole role) =>
        string.Join('|', slides.ObjectsOf(slide).Where(o => o.Shape.Role == role).SelectMany(o => o.Shape.Blocks).Select(b => b.PlainText));

    [Fact]
    public void Beamer_frames_are_slides_with_their_titles()
    {
        var document = Beamer(Talk);
        Assert.Equal(DocumentKind.Presentation, document.Kind);
        Assert.Equal(["", "Resultados", "Final", ""], Titles(document));

        var lines = Lines(document);
        Assert.Contains("Mi charla", lines);
        Assert.Contains("Un repaso", lines);
        Assert.Contains("En dos partes", lines);
        Assert.Contains("Nota", lines);
        Assert.Contains("Dentro del bloque.", lines);
        Assert.Contains("Uno", lines);
        Assert.DoesNotContain(lines, l => l.Contains("Oculta", StringComparison.Ordinal) || l.Contains('<', StringComparison.Ordinal));
    }

    [Fact]
    public void Speaker_notes_go_from_Beamer_to_PowerPoint_and_back()
    {
        const string tex = """
            \documentclass{beamer}
            \begin{document}
            \begin{frame}{Uno}
              Texto \note{Contar el \emph{caso} al 50\%.

              Y seguir.} que sigue.
              \note[item]{Primero}
            \end{frame}
            \begin{frame}
              Dos
            \end{frame}
            \note{De la segunda}
            \end{document}
            """;
        var beamer = Beamer(tex);
        Assert.Equal(["Contar el caso al 50%.\nY seguir.\n• Primero", "De la segunda"], beamer.Blocks.OfType<Paragraph>().Where(p => p.StyleId == Slides.TitleStyle).Select(p => p.Notes));
        Assert.Equal(tex, Tex(beamer));

        var slides = ToPowerPoint(beamer);
        Assert.Equal("Contar el caso al 50%.\nY seguir.\n• Primero", slides.NotesOf(0));
        Assert.Equal("De la segunda", slides.NotesOf(1));
        var back = ToPowerPoint(Beamer(Tex(slides.WithNotes(1, "Una_más\n\n{y} otra"))));
        Assert.Equal(slides.NotesOf(0), back.NotesOf(0));
        Assert.Equal("Una_más\n\n{y} otra", back.NotesOf(1));
    }

    [Fact]
    public void Unedited_Beamer_is_written_byte_for_byte() => Assert.Equal(Talk, Tex(Beamer(Talk)));

    [Fact]
    public void Editing_a_Beamer_title_changes_only_the_title()
    {
        var document = Beamer(Talk);
        var at = Array.FindIndex([.. document.Blocks], b => b.PlainText == "Resultados");
        var edited = document.InsertText(new TextPosition(new BlockPath([at]), 10), " nuevos").Document;
        Assert.Equal(Talk.Replace("{Resultados}", "{Resultados nuevos}", StringComparison.Ordinal), Tex(edited));
    }

    [Fact]
    public void A_slide_without_title_can_be_given_one()
    {
        var document = Beamer(Talk);
        var at = document.Blocks.Length - 1;
        while (document.Blocks[at] is not Paragraph { StyleId: Slides.TitleStyle })
        {
            at--;
        }

        var tex = Tex(document.InsertText(new TextPosition(new BlockPath([at]), 0), "Cierre").Document);
        Assert.Contains("\\frametitle{Cierre}", tex, StringComparison.Ordinal);
        Assert.Equal(["", "Resultados", "Final", "Cierre"], Titles(Beamer(tex)));
    }

    [Fact]
    public void A_page_break_in_Beamer_starts_a_new_slide()
    {
        var document = Beamer(Talk);
        var editor = new DocumentEditor(document);
        editor.SetSearch("Gracias.");
        Assert.True(editor.FindNext());
        editor.MoveHorizontal(1, extend: false);
        editor.PageBreak();
        editor.Type("Preguntas");

        var tex = Tex(editor.Whole);
        Assert.Equal(["", "Resultados", "Final", "Preguntas", ""], Titles(Beamer(tex)));
        Assert.StartsWith(Talk[..Talk.IndexOf("Gracias.", StringComparison.Ordinal)], tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Beamer_goes_to_PowerPoint_slide_by_slide()
    {
        var slides = ToPowerPoint(Beamer(Talk));
        Assert.Equal(DocumentKind.Presentation, slides.Kind);
        Assert.True(slides.ArePlaced());
        Assert.Equal(4, slides.Blocks.Length);
        Assert.Equal("Mi charla", TextOf(slides, 0, SlideRole.Title));
        Assert.Contains("Un repaso", TextOf(slides, 0, SlideRole.Subtitle), StringComparison.Ordinal);
        Assert.Equal("Resultados", TextOf(slides, 1, SlideRole.Title));
        var body = TextOf(slides, 1, SlideRole.Body);
        Assert.Contains("Uno|Dos", body, StringComparison.Ordinal);
        Assert.Contains("importante", body, StringComparison.Ordinal);
        Assert.Contains(slides.ObjectsOf(1).SelectMany(o => o.Shape.Blocks).OfType<Paragraph>().SelectMany(p => p.Inlines), i => i is Equation);
    }

    [Fact]
    public void PowerPoint_goes_to_Beamer_and_back()
    {
        var slides = ToPowerPoint(Beamer(Talk));
        Assert.Equal("es-ES", slides.Styles.DefaultParagraph.Language);
        var tex = Tex(slides);
        Assert.Contains("]{babel}", tex, StringComparison.Ordinal);
        Assert.Contains("{beamer}", tex, StringComparison.Ordinal);
        Assert.Contains("aspectratio=169", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("{geometry}", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("enumitem", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("longtable", tex, StringComparison.Ordinal);
        Assert.Contains("\\titlepage", tex, StringComparison.Ordinal);
        Assert.Equal(4, tex.Split("\\begin{frame}").Length - 1);
        Assert.Equal(4, tex.Split("\\end{frame}").Length - 1);

        var again = Beamer(tex);
        Assert.Equal(DocumentKind.Presentation, again.Kind);
        Assert.Equal(["", "Resultados", "Final", ""], Titles(again));
        var back = ToPowerPoint(again);
        Assert.Equal(4, back.Blocks.Length);
        Assert.Equal("Mi charla", TextOf(back, 0, SlideRole.Title));
        Assert.Contains("Uno|Dos", TextOf(back, 1, SlideRole.Body), StringComparison.Ordinal);
    }

    [Fact]
    public void Numbered_lists_and_tables_of_PowerPoint_use_what_Beamer_supports()
    {
        const string source = """
            \documentclass{beamer}
            \begin{document}
            \begin{frame}{Pasos}
            \begin{enumerate}
            \item Primero
            \item Segundo
            \end{enumerate}
            \begin{tabular}{|l|l|}
            \hline
            a & b \\
            \hline
            \end{tabular}
            \end{frame}
            \end{document}
            """;
        var slides = ToPowerPoint(Beamer(source));
        Assert.Contains(slides.ObjectsOf(0), o => o.Shape.Blocks.Any(b => b is Table));
        var tex = Tex(slides);
        Assert.Contains("\\begin{enumerate}", tex, StringComparison.Ordinal);
        Assert.Contains("\\begin{tabular}", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("longtable", tex, StringComparison.Ordinal);
        Assert.Contains("Segundo", Lines(Beamer(tex)));
    }

    [Theory]
    [InlineData("{T}")]
    [InlineData("")]
    public void Content_that_starts_with_a_group_is_not_taken_for_a_title(string title)
    {
        var source = "\\documentclass{beamer}\n\\begin{document}\n\\begin{frame}" + title + "{}{}\n{\\small Letra} normal.\n\\end{frame}\n\\end{document}\n";
        var expected = Lines(Beamer(source));
        Assert.Equal(expected, Lines(Beamer(Tex(ToPowerPoint(Beamer(source))))));
    }

    [Fact]
    public void A_long_table_of_an_article_continues_on_another_slide_with_its_header()
    {
        var rows = string.Concat(Enumerable.Range(1, 40).Select(i => $"fila {i} & valor \\\\\n"));
        var slides = ToPowerPoint(Beamer("\\documentclass{article}\n\\begin{document}\n\\section{Datos}\n\\begin{tabular}{ll}\nClave & Dato \\\\\n" + rows + "\\end{tabular}\n\\end{document}\n"));

        var tables = Enumerable.Range(0, slides.Blocks.Length).SelectMany(i => slides.ObjectsOf(i)).SelectMany(o => o.Shape.Blocks).OfType<Table>().ToList();
        Assert.True(tables.Count > 1);
        Assert.All(tables, t => Assert.StartsWith("Clave", t.Rows[0].PlainText, StringComparison.Ordinal));
        Assert.Equal(40, tables.Sum(t => t.Rows.Length - 1));
    }

    [Fact]
    public void Text_that_does_not_fit_is_scaled_like_in_PowerPoint()
    {
        var lines = string.Join("\n\n", Enumerable.Repeat("Una línea.", 14));
        var slides = ToPowerPoint(Beamer("\\documentclass{beamer}\n\\begin{document}\n\\begin{frame}{Lleno}\n" + lines + "\n\\end{frame}\n\\end{document}\n"));
        var body = slides.ObjectsOf(0).Select(o => o.Shape).Single(s => s.Role == SlideRole.Body);
        Assert.InRange(body.TextScale, 0.4, 0.95); // Escala guardada en la forma...
        Assert.All(body.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>(), r => Assert.Null(r.Format.Size)); // ...y no en la letra.
    }

    [Fact]
    public void An_article_becomes_a_title_slide_and_one_slide_per_section()
    {
        var filler = string.Join("\n\n", Enumerable.Repeat(string.Concat(Enumerable.Repeat("Una frase de relleno para que no quepa. ", 12)), 6));
        var article = Beamer("\\documentclass{article}\n\\title{Informe}\n\\author{Ana}\n\\begin{document}\n\\maketitle\n\\section{Inicio}\nTexto corto.\n\\section{Larga}\n" + filler + "\n\\end{document}\n");
        Assert.Equal(DocumentKind.Article, article.Kind);

        var slides = ToPowerPoint(article);
        Assert.Equal(DocumentKind.Presentation, slides.Kind);
        Assert.Equal("Informe", TextOf(slides, 0, SlideRole.Title));
        Assert.Contains("Inicio", TextOf(slides, 1, SlideRole.Title), StringComparison.Ordinal);
        Assert.Contains("Texto corto.", TextOf(slides, 1, SlideRole.Body), StringComparison.Ordinal);
        Assert.True(slides.Blocks.Length > 3); // La larga sigue en otra con el mismo título.
        Assert.All(Enumerable.Range(2, slides.Blocks.Length - 2), i => Assert.Contains("Larga", TextOf(slides, i, SlideRole.Title), StringComparison.Ordinal));
        var words = string.Concat(Enumerable.Range(2, slides.Blocks.Length - 2).Select(i => TextOf(slides, i, SlideRole.Body))).Split("relleno").Length - 1;
        Assert.Equal(72, words); // Partida, pero entera.
    }

    [Fact]
    public void A_presentation_becomes_an_article_with_its_titles_as_sections()
    {
        var article = ToPowerPoint(Beamer(Talk)).AsArticle(PageSetup.Default);
        using var stream = new MemoryStream();
        DocxFile.Save(article, stream);
        var word = DocxFile.Load(new MemoryStream(stream.ToArray()));

        Assert.Equal(DocumentKind.Article, word.Kind);
        Assert.Equal(PageSetup.Default.Width, word.Page!.Width);
        Assert.Equal(["Resultados", "Final"], word.Blocks.OfType<Paragraph>().Where(p => word.Styles.Resolve(p).HeadingLevel == 1).Select(p => p.PlainText));
        Assert.Contains("Mi charla", Lines(word));
        Assert.Contains("Dos", Lines(word));
        Assert.Contains("Gracias.", Lines(word));
    }

    [Fact]
    public void A_shaded_table_compiles_without_colortbl_and_its_cells_stay_on_the_same_line()
    {
        var talk = Beamer("\\documentclass{beamer}\n\\begin{document}\n\\begin{frame}{Datos}\n\\begin{tabular}{lr} PID & 0,32 \\\\ Red & 0,11 \\end{tabular}\n\\end{frame}\n\\end{document}\n");
        var tex = Tex(ToPowerPoint(talk).AsFlow());

        Assert.DoesNotContain("xcolor=table", tex, StringComparison.Ordinal);
        Assert.Contains("\\IfFileExists{colortbl.sty}{\\PassOptionsToPackage{table}{xcolor}}{}\n\\documentclass[", tex, StringComparison.Ordinal);
        Assert.Contains("0,32", tex, StringComparison.Ordinal);
        Assert.DoesNotContain("flushright", tex, StringComparison.Ordinal);

        var table = Assert.Single(Beamer(tex).Blocks.OfType<Table>());
        Assert.Equal(["PID", "0,32", "Red", "0,11"], table.Rows.SelectMany(r => r.Cells).Select(c => c.PlainText.Trim()));
        Assert.All(table.Rows, r => Assert.Equal(ParagraphAlignment.Right, ((Paragraph)r.Cells[1].Blocks[0]).Alignment));
    }

    [Fact]
    public void Converting_does_not_touch_what_is_already_of_that_kind()
    {
        var article = Beamer("\\documentclass{article}\n\\begin{document}\nHola.\n\\end{document}\n");
        Assert.Same(article, article.AsArticle(PageSetup.Default));
        var slides = PptxFile.New("es-ES");
        Assert.Same(slides, slides.AsSlides(PptxFile.New("es-ES")));
    }

    /// <summary>Un recuadro de color pierde su fondo en Beamer: su texto blanco toma ese color. Y una tabla no hereda el ancho de la columna de la diapositiva anterior.</summary>
    [Fact]
    public void White_text_and_tables_of_PowerPoint_are_readable_in_Beamer()
    {
        var tex = Tex(Templates.For(DocumentFile.PowerPoint).Single(t => t.Name == "Avance de proyecto").Create("Puente"));
        Assert.Matches(@"relleno=0F766E[^\n]*\n(?:[^\n]*\n)?[^\n]*Terminado", tex); // Blanco sobre su recuadro.
        var widths = System.Text.RegularExpressions.Regex.Matches(tex[tex.IndexOf("\nCronograma", StringComparison.Ordinal)..].Split('\n').First(l => l.Contains("\\begin{tabular}", StringComparison.Ordinal)), @"m\{([\d.]+)bp\}");
        Assert.True(widths.Sum(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)) > 250);
    }
}
