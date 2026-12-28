using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Un <c>.tex</c> se ve en las páginas y en Word como en el PDF que hace LaTeX. Los datos son inventados.</summary>
public sealed class LatexLookTests
{
    private const string Report = """
        \documentclass[11pt,letterpaper]{article}
        \usepackage[spanish]{babel}
        \usepackage[table]{xcolor}
        \usepackage{setspace,titlesec,caption,enumitem,float,fancyhdr,lastpage}
        \setstretch{1.15}
        \definecolor{gris}{HTML}{D9D9D9}
        \captionsetup{font={small,it},labelfont={bf,normalfont},skip=6pt}
        \titleformat{\subsection}{\normalfont\large\bfseries}{\thesubsection}{0.6em}{}
        \newcommand{\cabecera}{%
          \fancyhf{}%
          \renewcommand{\headrulewidth}{0pt}%
          \fancyhead[R]{\textbf{Taller de ejemplo}}%
          \fancyfoot[R]{Hoja \thepage\ de \pageref{LastPage}}}
        \pagestyle{fancy}
        \cabecera
        \fancypagestyle{plain}{\cabecera}
        \begin{document}
        \begin{table}[H]
        \centering\small
        \renewcommand{\arraystretch}{1.3}
        \begin{tabular}{|>{\columncolor{gris}\bfseries}p{4cm}|p{6cm}|}
        \hline
        Alumno & Rosa Lima \\ \hline
        Grupo & 2.º~B \\ \hline
        \end{tabular}
        \end{table}
        \begin{table}[H]
        \centering
        \begin{tabular}{|c|c|}
        \hline
        \rowcolor{gris} Uno & Dos \\ \hline
        \end{tabular}
        \caption{Valores de muestra.}
        \end{table}
        \section{Objetivo}
        Medir a 20~kHz con un 5\,\% de error.
        \subsection{Lista}
        \begin{itemize}[label={}]
        \item Una obra.
        \end{itemize}
        \end{document}

        """;

    private static Document Load(string tex) => LatexFile.Load(Encoding.UTF8.GetBytes(tex));

    private static string Save(Document document) => LatexFile.Export(document).Tex;

    private static List<Table> Tables(Document document) => [.. document.Blocks.OfType<Table>()];

    private static string Text(HeaderFooter? story) => string.Concat(story!.Blocks.Select(b => b.PlainText));

    [Fact]
    public void A_header_set_inside_a_macro_is_shown()
    {
        var document = Load(Report);

        Assert.Contains("Taller de ejemplo", Text(document.Headers.Header), StringComparison.Ordinal);
        Assert.Contains("Hoja ", Text(document.Headers.Footer), StringComparison.Ordinal);
        Assert.Contains(document.Headers.Footer!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>(), r => r.Field == "NUMPAGES");
    }

    [Fact]
    public void Text_uses_the_font_of_Latex()
    {
        Assert.StartsWith("LM Roman", Load(Report).Styles.DefaultParagraph.FontFamily, StringComparison.Ordinal);
        Assert.Equal("Times New Roman", Load("\\documentclass{article}\\usepackage{mathptmx}\\begin{document}a\\end{document}").Styles.DefaultParagraph.FontFamily);
    }

    [Fact]
    public void Tables_keep_their_colours_widths_and_bold()
    {
        var document = Load(Report);
        var (first, second) = (Tables(document)[0], Tables(document)[1]);

        Assert.All(first.Rows, r => Assert.Equal(["D9D9D9", null], r.Cells.Select(c => c.Shading)));
        Assert.All(second.Rows[0].Cells, c => Assert.Equal("D9D9D9", c.Shading));
        Assert.True(((Paragraph)first.Rows[0].Cells[0].Blocks[0]).Inlines.OfType<TextRun>().All(r => r.Format.Bold));
        Assert.Equal(ParagraphAlignment.Center, first.Alignment);
        Assert.Equal((4 * 72 / 2.54) + 12, first.Grid[0].Points, 0);
        Assert.All(second.Rows[^1].Cells, c => Assert.True(((Paragraph)c.Blocks[0]).Format.KeepWithNext)); // Va con su leyenda.
        Assert.Null(((Paragraph)first.Rows[^1].Cells[0].Blocks[0]).Format.KeepWithNext);
        Assert.IsType<Paragraph>(document.Blocks[document.Blocks.IndexOf(first) + 1]); // Sin él, Word las uniría.
    }

    [Fact]
    public void A_table_placed_here_keeps_the_spacing_of_the_text()
    {
        // Con [H] no es un flotante, y setspace solo pone a los flotantes el interlineado sencillo.
        static double Pitch(string place) => ((Paragraph)Tables(Load(Report.Replace("[H]", place, StringComparison.Ordinal)))[0].Rows[0].Cells[0].Blocks[0]).Format.LineSpacing!.Value * 10 * Fonts.LineHeight("LM Roman 10");

        Assert.Equal(12 * 1.15, Pitch("[H]"), 1);
        Assert.Equal(12, Pitch("[ht]"), 1);
    }

    [Fact]
    public void Captions_take_the_look_of_captionsetup()
    {
        var document = Load(Report);
        var caption = document.Blocks.OfType<Paragraph>().Single(p => p.StyleId == "Caption");
        var style = document.Styles.Resolve(caption);

        Assert.False(style.Italic);
        Assert.False(caption.Inlines.OfType<PreservedInline>().First().Format.Bold); // \normalfont anula el \bf de antes.
        Assert.True(caption.Inlines.OfType<TextRun>().Last().Format.Italic);
        Assert.Equal(10, style.FontSize);
        var edited = document.ReplaceBlock(document.Blocks.IndexOf(caption), caption.ReplaceInline(caption.Inlines.Length - 1, caption.Inlines[^1] is TextRun run ? run with { Text = "Otros valores." } : caption.Inlines[^1]));
        Assert.Equal(Report.Replace("Valores de muestra.", "Otros valores.", StringComparison.Ordinal), Save(edited));
    }

    [Fact]
    public void Titles_lists_and_hard_spaces_measure_as_in_Latex()
    {
        var document = Load(Report);
        var levels = document.Styles.Lists[document.Blocks.OfType<Paragraph>().Single(p => p.StyleId == "Heading2").List!.Value.List].Levels;
        Assert.True(-levels[1].FirstLineIndent < 32); // 0.6em de separación, y no un cuadratín.

        var item = document.Blocks.OfType<Paragraph>().Single(p => p.PlainText == "Una obra.");
        Assert.Equal(string.Empty, document.Styles.Lists[item.List!.Value.List].Levels[item.List.Value.Level].Text);
        Assert.Contains(document.Blocks, b => b.PlainText == "Medir a 20\u00A0kHz con un 5\u202F% de error.");
        Assert.True(document.Hyphenation.Automatic);
        Assert.False(Load("\\documentclass{article}\\hyphenpenalty=10000\\begin{document}a\\end{document}").Hyphenation.Automatic);
    }

    [Fact]
    public void Nothing_that_is_only_look_reaches_the_file()
    {
        var document = Load(Report);
        Assert.Equal(Report, Save(document with { Blocks = [.. document.Blocks] }));

        var at = document.Blocks.ToList().FindIndex(b => b.PlainText.StartsWith("Medir", StringComparison.Ordinal));
        var paragraph = (Paragraph)document.Blocks[at];
        var run = (TextRun)paragraph.Inlines[0];
        var edited = document.ReplaceBlock(at, paragraph.ReplaceInline(0, run with { Text = run.Text.Replace("Medir", "Calcular", StringComparison.Ordinal) }));
        Assert.Equal(Report.Replace("Medir", "Calcular", StringComparison.Ordinal), Save(edited));
    }

    [Fact]
    public void Text_written_between_two_tables_is_kept()
    {
        var document = Load(Report);
        var at = document.Blocks.IndexOf(Tables(document)[0]) + 1;
        var tex = Save(document.ReplaceBlock(at, (Paragraph)document.Blocks[at] with { Inlines = [new TextRun("Entre las dos.")] }));

        Assert.Contains("Entre las dos.", tex, StringComparison.Ordinal);
        Assert.Contains(Load(tex).Blocks, b => b.PlainText == "Entre las dos.");
    }

    [Fact]
    public void Chapters_long_tables_and_descriptions()
    {
        var document = Load("""
            \documentclass{report}
            \usepackage[spanish]{babel}
            \usepackage[dvipsnames,table]{xcolor}
            \usepackage{longtable}
            \begin{document}
            \tableofcontents
            \chapter{Planteamiento}
            \begin{longtable}{|l|r|}
            \hline
            \rowcolor{NavyBlue}\color{white}Etapa & \color{white}Horas \\ \hline
            \endhead
            Primera & 40 \\ \hline
            \end{longtable}
            \begin{description}
            \item[Entrada] Valores altos.
            \end{description}
            \end{document}
            """);

        Assert.StartsWith("Índice general", document.Blocks[0].PlainText, StringComparison.Ordinal);
        var chapter = document.Blocks.OfType<Paragraph>().Single(p => p.StyleId == "Heading1");
        Assert.Equal("Capítulo %1", document.Styles.Lists[chapter.List!.Value.List].Levels[0].Text);
        Assert.True(document.Styles.Resolve(chapter).SpaceBefore > 40);
        var table = Assert.Single(Tables(document));
        Assert.Equal("0F75FF", table.Rows[0].Cells[0].Shading);
        Assert.True(((Paragraph)document.Blocks[^1]).Format.FirstLineIndent < -20);
    }

    [Theory]
    [InlineData("textnormal")]
    [InlineData("hbox")]
    [InlineData("textsf")]
    public void The_dollar_inside_the_text_of_a_formula_does_not_close_it(string command)
    {
        var document = LatexFile.Load(System.Text.Encoding.UTF8.GetBytes($$"""
            \documentclass{article}
            \begin{document}
            Queda $a\{{command}}{ si $b$ crece}$ siempre.
            \end{document}
            """));

        Assert.Single(Assert.Single(document.Blocks.OfType<Paragraph>()).Inlines.OfType<Equation>());
    }

    /// <summary>También sin fancyhdr: cada capítulo, índice o bibliografía va en su página, con su espacio encima.</summary>
    [Fact]
    public void Chapters_start_a_page_with_the_plain_page_style()
    {
        const string Tex = """
            \documentclass{report}
            \begin{document}
            \tableofcontents
            \chapter{Uno}
            Texto.
            \chapter{Dos}
            Texto.
            \begin{thebibliography}{9}
            \bibitem{a} Libro.
            \end{thebibliography}
            \end{document}

            """;
        var document = Load(Tex);
        Assert.Equal(3, document.Blocks.OfType<Paragraph>().Count(p => p.Section is not null));
        Assert.All(document.Blocks.OfType<Paragraph>().Where(p => p.StyleId == "Heading1"), p => Assert.True(document.Styles.Resolve(p).SpaceBefore > 55));
        Assert.Equal(Tex, Save(document));
    }

    [Fact]
    public void The_title_the_abstract_a_rule_and_a_heading_without_number()
    {
        const string Tex = """
            \documentclass[11pt]{article}
            \usepackage{xcolor,titlesec}
            \definecolor{tono}{HTML}{1E3A8A}
            \titleformat{\section}{\large\bfseries\color{tono}}{}{0pt}{}[\titlerule]
            \title{Título}
            \author{Autora}
            \date{Hoy}
            \begin{document}
            \maketitle
            \begin{abstract}
            En pocas palabras.
            \end{abstract}

            {\color{tono}\rule{\textwidth}{2pt}\par}

            \section{Perfil}
            Texto.
            \end{document}

            """;
        var document = Load(Tex);
        ParagraphStyle Look(string text) => document.Styles.Resolve(document.Blocks.OfType<Paragraph>().Single(p => p.PlainText == text));
        Assert.InRange(Look("Título").SpaceBefore, 34, 42); // Un renglón y dos emes.
        var summary = document.Blocks.OfType<Paragraph>().Single(p => p.PlainText == "En pocas palabras.");
        Assert.Equal(10, summary.Inlines.OfType<TextRun>().First().Format.Size);
        var rule = Assert.Single(document.Blocks.OfType<Paragraph>(), p => p.Format.Borders is not null);
        Assert.Equal(new Border(BorderStyle.Solid, 2, "1E3A8A"), rule.Format.Borders!.Value.Bottom);
        var section = document.Blocks.OfType<Paragraph>().Single(p => p.StyleId == "Heading1");
        Assert.False(document.Styles.Lists.GetValueOrDefault(document.Styles.ListOf(section)?.List ?? 0)?.IsNumbered(0) ?? false);
        Assert.Equal("1E3A8A", document.Styles.Resolve(section).Borders.Bottom?.Color);
        Assert.Equal(Tex, Save(document));
    }

    /// <summary>Word deja la primera letra junto a «Capítulo 1» si entre los dos no hay dónde cortar el renglón.</summary>
    [Fact]
    public void A_numbered_chapter_can_break_after_its_number_in_Word()
    {
        const string Tex = "\\documentclass{report}\n\\begin{document}\n\\chapter*{Resumen}\n\\chapter{Uno}\n\\section{Parte}\n\\appendix\n\\chapter{Datos}\n\\end{document}\n";
        var document = Load(Tex);
        using var word = new MemoryStream();
        DocxFile.Save(document, word);
        Assert.Equal(["Resumen", " Uno", "Parte", " Datos"], DocxFile.Load(new MemoryStream(word.ToArray())).Blocks.OfType<Paragraph>().Select(p => p.PlainText).Where(t => t.Length > 0));
        Assert.Equal(["Resumen", "Uno", "Parte", "Datos"], document.Blocks.OfType<Paragraph>().Select(p => p.PlainText).Where(t => t.Length > 0));
        Assert.Contains("{Uno}", Save(DocxFile.Load(new MemoryStream(word.ToArray()))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_long_number_has_room_in_the_contents()
    {
        var document = LatexFile.Load(System.Text.Encoding.UTF8.GetBytes("\\documentclass[12pt]{article}\n\\begin{document}\n\\tableofcontents\n" + string.Concat(Enumerable.Repeat("\\section{Uno}\n", 100)) + "\\end{document}\n"));
        var entries = document.Blocks.OfType<Paragraph>().Where(p => p.StyleId == "TOC1").ToList();
        double Gap(Paragraph entry) => document.Styles.Resolve(entry).Tabs[0].Position;
        Assert.Equal(100, entries.Count);
        Assert.Equal(18, Gap(entries[98]));
        Assert.InRange(Gap(entries[99]), 21, 30);
        Assert.Equal(2, document.Styles.Resolve(entries[99]).Tabs.Length);
    }
}
