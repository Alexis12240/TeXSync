using System.Collections.Immutable;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using static TeXSync.Tests.Packages;

namespace TeXSync.Tests;

/// <summary>Lo que traen los artículos reales: varios archivos, macros propias, autores de revista y figuras que se mueven.</summary>
public sealed class PaperTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private static readonly string Long = string.Join(' ', Enumerable.Repeat("Texto que rodea la figura.", 30));

    public PaperTests() => Headless.Start();

    private static string Wrap(string body, string preamble = "") => "\\documentclass{article}\n" + preamble + "\\begin{document}\n" + body + "\n\\end{document}\n";

    private static Document Read(string body, string preamble = "") => LatexFile.Load(Encoding.UTF8.GetBytes(Wrap(body, preamble)));

    private static string Tex(Document document) => LatexFile.Export(document).Tex;

    private static Document Word(Document document)
    {
        using var stream = new MemoryStream();
        DocxFile.Save(document, stream);
        Assert.Equal(0, SchemaErrors(stream.ToArray()));
        return DocxFile.Load(new MemoryStream(stream.ToArray()));
    }

    private static IEnumerable<T> All<T>(Document document) where T : Inline => document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<T>();

    private static void InFolder(Action<string> test)
    {
        var folder = Directory.CreateTempSubdirectory("texsync").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "foto.png"), Png);
            test(folder);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static Document Open(string folder, string body, string preamble = "")
    {
        var path = Path.Combine(folder, "a.tex");
        File.WriteAllText(path, Wrap(body, preamble));
        return LatexFile.Load(path);
    }

    private static FloatingPlacement Beside(PositionAlignment side, TextWrap wrap = TextWrap.Square) =>
        new(AnchorFrame.Margin, null, side, AnchorFrame.Paragraph, Length.Zero, PositionAlignment.None, wrap);

    private static int IndexOf(Document document, Func<Paragraph, bool> match) =>
        Enumerable.Range(0, document.Blocks.Length).First(i => document.Blocks[i] is Paragraph p && match(p));

    private const string Figure = """
        \begin{figure}[t]
          \centering
          \includegraphics[width=100bp]{foto}
          \caption{Una.}
          \label{fig:una}
        \end{figure}
        """;

    // ---------------------------------------------------------------- Imágenes que se mueven

    [Fact]
    public void A_figure_put_beside_the_text_becomes_a_wrapfigure_with_its_caption_and_back() => InFolder(folder =>
    {
        var document = Open(folder, "Antes.\n\n" + Figure + "\n\nDespués, figura \\ref{fig:una}.");
        var at = IndexOf(document, p => p.Inlines.Any(i => i is Image));
        var paragraph = (Paragraph)document.Blocks[at];
        var moved = document.ReplaceBlock(at, paragraph with { Inlines = [.. paragraph.Inlines.Select(i => i is Image image ? image with { Floating = Beside(PositionAlignment.End) } : i)] });

        var tex = Tex(moved);
        Assert.Contains("\\usepackage{wrapfig}", tex, StringComparison.Ordinal);
        Assert.Contains("\\begin{wrapfigure}{r}{100bp}\n  \\centering", tex, StringComparison.Ordinal);
        Assert.Contains("\\label{fig:una}\n\\end{wrapfigure}", tex, StringComparison.Ordinal);
        Assert.DoesNotContain('\uE002', tex);

        // Se vuelve a leer al lado, y al ponerla en línea vuelve a ser una figura.
        var path = Path.Combine(folder, "b.tex");
        LatexFile.Save(moved, path);
        var again = LatexFile.Load(path);
        Assert.Equal(PositionAlignment.End, All<Image>(again).Single().Floating!.AlignX);
        var beside = (Paragraph)again.Blocks[at];
        var back = again.ReplaceBlock(at, beside with { Inlines = [.. beside.Inlines.Select(i => i is Image image ? image with { Floating = null } : i)] });
        Assert.Contains("\\begin{figure}", Tex(back), StringComparison.Ordinal);
        Assert.DoesNotContain("wrapfigure", Tex(back), StringComparison.Ordinal);
    });

    [Theory]
    [InlineData(PositionAlignment.Start, "{l}")]
    [InlineData(PositionAlignment.End, "{r}")]
    public void An_image_beside_a_paragraph_survives_latex_and_word(PositionAlignment side, string expected) => InFolder(folder =>
    {
        var document = Open(folder, "\\includegraphics[width=100bp]{foto}\n\n" + Long);
        var image = All<Image>(document).Single() with { Floating = Beside(side) };
        var text = (Paragraph)document.Blocks[1];
        var moved = document with { Blocks = [text with { Inlines = text.Inlines.Insert(0, image) }] };

        Assert.Contains("\\begin{wrapfigure}" + expected + "{100bp}\n\\includegraphics[width=100bp,height=100bp]{foto}\n\\end{wrapfigure}\nTexto", Tex(moved), StringComparison.Ordinal);
        LatexFile.Save(moved, Path.Combine(folder, "b.tex"));
        foreach (var read in new[] { LatexFile.Load(Path.Combine(folder, "b.tex")), Word(moved) })
        {
            var paragraph = read.Blocks.OfType<Paragraph>().First(p => p.Inlines.Any(i => i is Image));
            Assert.Equal((side, 100d), (paragraph.Inlines.OfType<Image>().Single().Floating!.AlignX, Math.Round(paragraph.Inlines.OfType<Image>().Single().Width.Points)));
            Assert.StartsWith("Texto que rodea", paragraph.PlainText.TrimStart('\uFFFC'), StringComparison.Ordinal);
        }
    });

    [Fact]
    public void A_moved_figure_takes_its_label_and_is_renumbered() => InFolder(folder =>
    {
        var document = Open(folder, Figure + "\n\nCita \\ref{fig:una} y \\ref{fig:dos}.\n\n" + Figure.Replace("una", "dos", StringComparison.Ordinal).Replace("Una", "Dos", StringComparison.Ordinal) + "\n\nFinal.");
        var at = IndexOf(document, p => p.Inlines.Any(i => i is Image));
        var (image, caption) = (document.Blocks[at], document.Blocks[at + 1]);
        var moved = Fields.Update(document with { Blocks = document.Blocks.RemoveRange(at, 2).Add(image).Add(caption) }).Document;

        Assert.Contains(moved.Blocks, b => b.PlainText.Replace('\u00A0', ' ') == "Cita 2 y 1.");
        var tex = Tex(moved);
        Assert.Equal(1, tex.Split("\\label{fig:una}").Length - 1);
        Assert.Matches(@"Final\.\s+\\begin\{figure\}[^$]*\\centering[^$]*\\caption\{Una\.\}\s*\\label\{fig:una\}\s*\\end\{figure\}", tex);
    });

    [Fact]
    public void Cropping_is_written_as_trim_and_read_back() => InFolder(folder =>
    {
        var document = Open(folder, "\\includegraphics[width=100bp]{foto}");
        var paragraph = (Paragraph)document.Blocks[0];
        var crop = new ImageCrop(0.25, 0.125, 0, 0.5);
        LatexFile.Save(document.ReplaceBlock(0, paragraph with { Inlines = [All<Image>(document).Single() with { Crop = crop }] }), Path.Combine(folder, "b.tex"));

        Assert.Equal("[trim=0.25 0.5 0 0.12,clip,width=100bp,height=100bp]", string.Concat(File.ReadAllText(Path.Combine(folder, "b.tex")).SkipWhile(c => c != '[').TakeWhile(c => c != '{')));
        var read = All<Image>(LatexFile.Load(Path.Combine(folder, "b.tex"))).Single().Crop!.Value;
        Assert.Equal((0.25, 0.5), (read.Left, read.Bottom));
    });

    [Fact]
    public void An_image_that_does_not_fit_takes_its_paragraph_and_heading_to_the_next_page()
    {
        var blank = DocxFile.New(PageSetup.Default, "es-ES");
        var (resources, id) = blank.Resources.Add(new Resource("image/png", Png), "png");
        var image = new Image(id, Length.FromPoints(150), Length.FromPoints(221), Beside(PositionAlignment.End));
        var fill = Enumerable.Range(0, 20).Select(i => (Block)new Paragraph(null, [new TextRun("Relleno")]));
        var document = blank with { Resources = resources, Blocks = [.. fill, new Paragraph("Heading1", [new TextRun("Título")]), new Paragraph(null, [image, new TextRun(Long)])] };

        var pages = PageLayout.Paginate(document);

        Assert.Equal(2, pages.Length);
        var drawn = Assert.Single(pages[1].Items.OfType<ImagePrimitive>());
        Assert.True(drawn.Bounds.Bottom <= pages[1].Content.Bottom + 0.01);
        Assert.Contains(pages[1].Items.OfType<TextPrimitive>(), t => t.Path is [20]);
    }

    // ---------------------------------------------------------------- A Word con su aspecto

    [Fact]
    public void Latex_saved_as_word_keeps_its_look()
    {
        var document = Read("\\section{Uno}\nTexto.\n\n\\paragraph{Cuatro} Más.", "\\usepackage{times}\n");
        var word = Word(document);

        foreach (var id in new[] { "Normal", "Heading1", "Heading4", "Caption", "TOC2", "FootnoteText" })
        {
            var (from, to) = (document.Styles.Paragraphs[id], word.Styles.Paragraphs[id]);
            Assert.Equal((from.FontSize, from.Bold, from.Alignment, from.SpaceBefore, from.SpaceAfter, from.LineSpacing, from.HeadingLevel, from.KeepWithNext),
                (to.FontSize, to.Bold, to.Alignment, to.SpaceBefore, to.SpaceAfter, to.LineSpacing, to.HeadingLevel, to.KeepWithNext));
            Assert.Equal((from.LeftIndent, from.FirstLineIndent), (to.LeftIndent, to.FirstLineIndent));
            Assert.Equal(from.Tabs.AsEnumerable(), to.Tabs.AsEnumerable());
        }

        Assert.Equal("Times New Roman", word.Styles.Resolve((string?)null).FontFamily);
    }

    // ---------------------------------------------------------------- Varios archivos

    [Fact]
    public void Included_files_are_one_document_and_each_is_saved_in_its_place() => InFolder(folder =>
    {
        var part = Path.Combine(folder, "uno.tex");
        File.WriteAllText(part, "\\section{Uno}\nTexto de la parte.\n");
        var document = Open(folder, "Antes.\n\n\\input{uno}\n\nDespués.");
        var main = File.ReadAllText(Path.Combine(folder, "a.tex"));
        Assert.Contains(document.Blocks, b => b.PlainText.Trim() == "Texto de la parte.");

        var at = IndexOf(document, p => p.PlainText.Trim() == "Texto de la parte.");
        var edited = document.ReplaceBlock(at, (Paragraph)document.Blocks[at] with { Inlines = [new TextRun("Cambiado.")] });
        LatexFile.Save(edited, Path.Combine(folder, "a.tex"));
        Assert.Equal(main, File.ReadAllText(Path.Combine(folder, "a.tex")));
        Assert.Equal("\\section{Uno}\nCambiado.\n", File.ReadAllText(part));

        // Con otro nombre, un solo archivo que no toca los demás.
        LatexFile.Save(document, Path.Combine(folder, "b.tex"));
        var joined = File.ReadAllText(Path.Combine(folder, "b.tex"));
        Assert.Contains("Texto de la parte.", joined, StringComparison.Ordinal);
        Assert.DoesNotContain("\\input", joined, StringComparison.Ordinal);
        Assert.Equal("\\section{Uno}\nCambiado.\n", File.ReadAllText(part));
    });

    [Fact]
    public void Saving_in_another_folder_takes_what_the_file_needs_to_compile() => InFolder(folder =>
    {
        File.WriteAllText(Path.Combine(folder, "revista.sty"), "\\RequirePackage{otro}\n\\newcommand{\\raro}{raro}\n");
        File.WriteAllText(Path.Combine(folder, "otro.sty"), "% vacío\n");
        File.WriteAllText(Path.Combine(folder, "refs.bib"), string.Empty);
        File.WriteAllText(Path.Combine(folder, "a.bbl"), "\\begin{thebibliography}{1}\n\\bibitem{x} Autora.\n\\end{thebibliography}\n");
        Directory.CreateDirectory(Path.Combine(folder, "figs"));
        File.WriteAllText(Path.Combine(folder, "figs", "curva.pdf"), "%PDF");
        var document = Open(folder, "\\includegraphics{figs/curva} \\includegraphics{foto} \\cite{x}\n\n\\bibliography{refs}", "\\usepackage{revista}\n");

        var other = Path.Combine(folder, "copia");
        Directory.CreateDirectory(other);
        LatexFile.Save(document, Path.Combine(other, "nuevo.tex"));

        Assert.All(["revista.sty", "otro.sty", "refs.bib", "nuevo.bbl", "figs/curva.pdf", "foto.png"], name => Assert.True(File.Exists(Path.Combine(other, name)), name));
    });

    // ---------------------------------------------------------------- Macros y portada

    [Theory]
    [InlineData("$\\mbox{\\rm máx}$")]
    [InlineData("${\\bf x} \\over y$")]
    [InlineData("$f'^2 + x\\not= y$")]
    [InlineData("\\R^n", "\\newcommand{\\R}{\\ensuremath{\\mathbb{R}}}\n", "$\\R^n$")]
    [InlineData("\\let", "\\let\\eps\\varepsilon\n", "$\\eps_0$")]
    public void Old_and_own_formula_commands_are_editable_in_word(string formula, string preamble = "", string? body = null)
    {
        var document = Read(body ?? formula, preamble);
        var equation = Assert.Single(All<Equation>(document));
        var back = Assert.Single(All<Equation>(Word(document)));

        Assert.NotEmpty(equation.Latex);
        Assert.Equal(Word(Read("$" + back.Latex + "$")).Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Equation>().Single().Latex, back.Latex);
    }

    [Fact]
    public void Macros_of_a_package_next_to_the_document_are_read() => InFolder(folder =>
    {
        File.WriteAllText(Path.Combine(folder, "propio.sty"), "\\newcommand{\\red}{red neuronal}\n");
        var document = Open(folder, "Una \\red{} grande.", "\\usepackage{propio}\n");

        Assert.Equal("Una red neuronal grande.", document.Blocks[0].PlainText);
        Assert.Equal(File.ReadAllText(Path.Combine(folder, "a.tex")), Tex(document with { Blocks = [.. document.Blocks] }));
    });

    [Fact]
    public void Journal_front_matter_shows_title_and_every_author()
    {
        var elsevier = Read("\\begin{frontmatter}\n\\title{Un título}\n\\author{Ana}\n\\author{Luis}\n\\end{frontmatter}\nTexto.");

        Assert.Equal("Un título", elsevier.Blocks.OfType<Paragraph>().First(p => p.StyleId == "Title").PlainText);
        var text = string.Join(' ', elsevier.Blocks.Select(b => b.PlainText));
        Assert.Contains("Ana", text, StringComparison.Ordinal);
        Assert.Contains("Luis", text, StringComparison.Ordinal);
        Assert.Equal(Wrap("\\begin{frontmatter}\n\\title{Un título}\n\\author{Ana}\n\\author{Luis}\n\\end{frontmatter}\nTexto."), Tex(elsevier with { Blocks = [.. elsevier.Blocks] }));
    }

    [Fact]
    public void References_inside_notes_are_renumbered_without_rewriting_the_note()
    {
        const string body = "\\section{Uno}\\label{uno}\nTexto.\n\n\\section{Dos}\\label{dos}\nNota\\footnote{Véase  la sección \\ref{dos}.}.";
        var document = Read(body);
        var without = Fields.Update(document with { Blocks = document.Blocks.RemoveRange(0, 2) }).Document;

        Assert.Contains("\\footnote{Véase  la sección \\ref{dos}.}", Tex(without), StringComparison.Ordinal);
    }
}
