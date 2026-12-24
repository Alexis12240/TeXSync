using System.Collections.Immutable;
using System.Text;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

public sealed class LatexReadTests
{
    private static Document Load(string tex) => LatexFile.Load(Encoding.UTF8.GetBytes(tex));

    private static Document Body(string body, string preamble = "") => Load(Wrap(body, preamble));

    private static string Wrap(string body, string preamble = "") => "\\documentclass{article}\n" + preamble + "\\begin{document}\n" + body + "\n\\end{document}\n";

    private static string Save(Document document) => LatexFile.Export(document).Tex;

    private static Paragraph P(Document document, int index) => (Paragraph)document.Blocks[index];

    private static Document Replace(Document document, int block, string before, string after)
    {
        var paragraph = P(document, block);
        var at = paragraph.Inlines.IndexOf(paragraph.Inlines.OfType<TextRun>().First(r => r.Text.Contains(before, StringComparison.Ordinal)));
        var run = (TextRun)paragraph.Inlines[at];
        return document.ReplaceBlock(block, paragraph.ReplaceInline(at, run with { Text = run.Text.Replace(before, after, StringComparison.Ordinal) }));
    }

    private static string Sample(string name)
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "TeXSync.slnx")))
        {
            folder = Path.GetDirectoryName(folder)!;
        }

        return Path.Combine(folder, "tests", "latex", name);
    }

    [Theory]
    [InlineData("articulo.tex")]
    [InlineData("apuntes.tex")]
    [InlineData("trozo.tex")]
    public void Unedited_files_are_rebuilt_byte_for_byte(string name)
    {
        var document = LatexFile.Load(Sample(name));
        var original = File.ReadAllText(Sample(name));

        Assert.Equal(original, Save(document));
        // Con otra matriz de bloques no hay atajo: el archivo se rearma pieza a pieza.
        Assert.Equal(original, Save(document with { Blocks = [.. document.Blocks] }));
    }

    [Fact]
    public void Windows_line_endings_are_kept_and_used_in_new_text()
    {
        const string tex = "Uno.\r\n\r\n\\begin{itemize}\r\n\\item dos tres\r\n\\end{itemize}\r\n";
        var document = Load(tex);

        Assert.Equal(tex, Save(document with { Blocks = [.. document.Blocks] }));
        var split = document.SplitParagraph(new TextPosition(BlockPath.Top(1), 4)).Document;
        Assert.Equal(tex.Replace("dos tres", "dos \r\n\\item tres", StringComparison.Ordinal), Save(split));
    }

    [Fact]
    public void Reads_structure_styles_and_numbering()
    {
        var document = LatexFile.Load(Sample("articulo.tex"));

        Assert.Equal("Title", P(document, 0).StyleId);
        Assert.StartsWith("Control óptimo de un péndulo", P(document, 0).PlainText, StringComparison.Ordinal);
        var section = document.Blocks.OfType<Paragraph>().First(p => p.StyleId == "Heading1");
        Assert.Equal("Introducción", section.PlainText);
        Assert.NotNull(section.List);
        Assert.Null(document.Blocks.OfType<Paragraph>().First(p => p.StyleId == "Heading2").List); // \subsection*
        Assert.Contains(document.Blocks.OfType<Paragraph>(), p => p.List is { Level: 1 } && p.PlainText == "en la CPU;");
        Assert.Equal("es-ES", document.Styles.DefaultParagraph.Language);
        Assert.Equal(11, document.Styles.DefaultParagraph.FontSize);
    }

    [Fact]
    public void Text_keeps_accents_ligatures_and_formats()
    {
        var document = Body("Un caf\\'e ``caro'' ---vale 5\\,\\%--- \\textbf{muy \\emph{bueno}} y {\\it barato}.");

        Assert.Equal("Un café “caro” —vale 5\u2009%— muy bueno y barato.", P(document, 0).PlainText);
        var runs = P(document, 0).Inlines.OfType<TextRun>().ToList();
        Assert.True(runs.Single(r => r.Text == "muy ").Format is { Bold: true, Italic: false });
        Assert.True(runs.Single(r => r.Text == "bueno").Format is { Bold: true, Italic: true });
        Assert.True(runs.Single(r => r.Text == "barato").Format is { Bold: false, Italic: true });
    }

    [Fact]
    public void Correcting_a_word_changes_only_those_letters()
    {
        var body = "El caf\\'e   de\n  la ma\\~nana % a las ocho\n  es \\textbf{bueno} y \\LaTeX{} tambi\\'en.";
        var document = Body(body);

        Assert.Equal(Wrap(body.Replace("bueno", "buenísimo", StringComparison.Ordinal)), Save(Replace(document, 0, "bueno", "buenísimo")));
        Assert.Equal(Wrap(body.Replace("ma\\~nana", "tarde", StringComparison.Ordinal)), Save(Replace(document, 0, "mañana", "tarde")));
    }

    [Fact]
    public void Splitting_a_list_item_adds_an_item()
    {
        var document = Body("\\begin{itemize}\n  \\item uno dos\n  \\item tres\n\\end{itemize}");

        var split = document.SplitParagraph(new TextPosition(BlockPath.Top(0), 4)).Document;

        Assert.Equal(Wrap("\\begin{itemize}\n  \\item uno \n\\item dos\n  \\item tres\n\\end{itemize}"), Save(split));
    }

    [Fact]
    public void Deleting_blocks_closes_and_opens_their_environments()
    {
        var document = Body("Antes.\n\n\\begin{itemize}\n\\item uno\n\\item dos\n\\end{itemize}\n\nDespués.");

        Assert.Equal(["Antes.", "dos", "Después."], Load(Save(document with { Blocks = document.Blocks.RemoveAt(1) })).Blocks.Select(b => b.PlainText));
        Assert.Equal(Wrap("Antes.\n\nDespués."), Save(document with { Blocks = [document.Blocks[0], document.Blocks[3]] }));
    }

    [Fact]
    public void New_format_reuses_the_open_group()
    {
        var document = Body("{\\small Letra peque\\~na aqu\\'i.}");
        var run = (TextRun)P(document, 0).Inlines[0];

        var edited = document.ReplaceBlock(0, P(document, 0) with
        {
            Inlines = [run with { Text = "Letra " }, run with { Text = "pequeña", Format = run.Format with { Bold = true } }, run with { Text = " aquí." }],
        });

        Assert.Equal(Wrap("{\\small Letra \\textbf{pequeña} aqu\\'i.}"), Save(edited));
    }

    [Fact]
    public void Font_size_in_points_is_a_format()
    {
        const string body = "Uno {\\fontsize{9}{10.8}\\selectfont dos} tres.";
        var document = Body(body);

        Assert.Equal(["Uno ", "dos", " tres."], P(document, 0).Inlines.Select(i => ((TextRun)i).Text));
        Assert.Equal(9, ((TextRun)P(document, 0).Inlines[1]).Format.Size);
        Assert.Equal(Wrap(body.Replace("dos", "dos más", StringComparison.Ordinal)), Save(Replace(document, 0, "dos", "dos más")));
    }

    [Fact]
    public void Spaces_after_a_reopened_command_are_kept()
    {
        var document = Body("\\textbf{\\small Ana y Luis}");
        var run = (TextRun)P(document, 0).Inlines[0];

        var edited = document.ReplaceBlock(0, P(document, 0) with
        {
            Inlines = [run with { Text = "Ana " }, run with { Text = "y", Format = run.Format with { Bold = false } }, run with { Text = " Luis" }],
        });

        Assert.Equal("Ana y Luis", Load(Save(edited)).PlainText);
    }

    [Fact]
    public void Straight_quotes_depend_on_the_font_encoding()
    {
        Assert.Contains("''Z''", Save(Replace(Body("X"), 0, "X", "\"Z\"")), StringComparison.Ordinal);
        Assert.Contains("\\textquotedbl{}Z\\textquotedbl{}", Save(Replace(Body("X", "\\usepackage[T1]{fontenc}\n"), 0, "X", "\"Z\"")), StringComparison.Ordinal);
    }

    [Fact]
    public void Formulas_expand_macros_and_keep_labels_when_edited()
    {
        const string preamble = "\\newcommand{\\R}{\\mathbb{R}}\n\\newcommand{\\norma}[1]{\\lVert #1 \\rVert}\n";
        const string body = "Sea $x\\in\\R$.\n\\begin{align}\n  a &= \\norma{b} \\label{eq:a}\\\\\n  c &= d\n\\end{align}";
        var document = Body(body, preamble);

        var equations = P(document, 0).Inlines.OfType<Equation>().ToList();
        Assert.Equal("x\\in\\mathbb{R}", equations[0].Latex);
        Assert.True(equations[1].Display);
        Assert.Contains("\\lVert b \\rVert", equations[1].Latex, StringComparison.Ordinal);
        Assert.DoesNotContain("label", equations[1].Latex, StringComparison.Ordinal);

        var at = P(document, 0).Inlines.IndexOf(equations[1]);
        var tex = Save(document.ReplaceBlock(0, P(document, 0).ReplaceInline(at, equations[1] with { Latex = "\\begin{aligned}a &= 1\\\\ c &= 2\\end{aligned}" })));

        Assert.Contains("\\begin{align}a &= 1\\label{eq:a}\\\\ c &= 2\\end{align}", tex, StringComparison.Ordinal);
        Assert.Contains("$x\\in\\R$", tex, StringComparison.Ordinal);
        Assert.Contains("\\usepackage{amsmath}\n", tex, StringComparison.Ordinal);
    }

    [Fact]
    public void Tables_read_spans_rules_and_edit_cells_and_rows_in_place()
    {
        const string body = "\\begin{tabular}{|l|c|}\n\\hline\n\\multicolumn{2}{|c|}{Título} \\\\ \\hline\n\\multirow{2}{*}{A} & 1 \\\\\n\\hline\n & 2 \\\\ \\hline\n\\end{tabular}";
        var document = Body(body);
        var table = (Table)document.Blocks[0];

        Assert.Equal(2, table.Grid.Length);
        Assert.Equal(2, table.Rows[0].Cells[0].GridSpan);
        Assert.Equal(VerticalMerge.Restart, table.Rows[1].Cells[0].Merge);
        Assert.Equal(VerticalMerge.Continue, table.Rows[2].Cells[0].Merge);
        Assert.NotNull(table.Borders.InsideHorizontal);

        var cell = table.Rows[1].Cells[1];
        var paragraph = (Paragraph)cell.Blocks[0];
        var edited = table.ReplaceCell(1, 1, cell.ReplaceBlock(0, paragraph.ReplaceInline(0, (TextRun)paragraph.Inlines[0] with { Text = "1 & medio" })));
        Assert.Equal(Wrap(body.Replace("& 1 ", "& 1 \\& medio ", StringComparison.Ordinal)), Save(document.ReplaceBlock(0, edited)));

        TableCell New(string text) => new([new Paragraph(null, [new TextRun(text)])]);
        var added = table with { Rows = table.Rows.Add(new TableRow([New("B"), New("3")])) };
        Assert.Contains("& 2 \\\\\n\\hline\nB & 3 \\\\ \\hline\n\\end{tabular}", Save(document.ReplaceBlock(0, added)), StringComparison.Ordinal);
    }

    [Fact]
    public void Title_is_edited_where_it_is_defined()
    {
        var document = Body("\\maketitle\n\nTexto.", "\\title{Mi \\emph{viejo} título}\n\\author{Ana}\n");

        Assert.Equal(["Mi viejo título", "Ana", "Texto."], document.Blocks.Select(b => b.PlainText));
        Assert.Equal(Wrap("\\maketitle\n\nTexto.", "\\title{Mi \\emph{nuevo} título}\n\\author{Ana}\n"), Save(Replace(document, 0, "viejo", "nuevo")));
        Assert.Equal(Wrap("\\maketitle\n\nTexto.", "\\title{Mi \\emph{viejo} título}\n\\author{}\n"), Save(document with { Blocks = document.Blocks.RemoveAt(1) }));
    }

    [Fact]
    public void Unknown_and_broken_input_is_preserved()
    {
        const string body = "\\begin{tikzpicture}\\draw (0,0) -- (1,1);\\end{tikzpicture}\n\n\\raro[x]{visto} sigue. } \\end{nada} $sin cerrar\n\n\\begin{itemize}\n\\item uno \\textbf{abierto\n\nOtro";
        var document = Body(body);

        Assert.IsType<PreservedBlock>(document.Blocks[0]);
        Assert.Contains(P(document, 1).Inlines, i => i is PreservedInline { Kind: "raro", Text: "visto" });
        Assert.Equal(Wrap(body), Save(document with { Blocks = [.. document.Blocks] }));
    }

    [Fact]
    public void Page_headers_and_packages_go_to_the_preamble_once()
    {
        var document = Body("Texto.", "\\usepackage{xcolor}\n");
        var run = (TextRun)P(document, 0).Inlines[0];
        var edited = document.ReplaceBlock(0, P(document, 0).ReplaceInline(0, run with { Format = new RunFormat(Color: "FF0000") })) with
        {
            Page = document.Page!.WithOrientation(PageOrientation.Landscape),
            Headers = HeaderSet.Empty,
        };

        var tex = Save(edited);
        Assert.Contains("\\textcolor[HTML]{FF0000}{Texto.}", tex, StringComparison.Ordinal);
        Assert.Equal(2, tex.Split("{xcolor}").Length);
        Assert.Contains("\\pagestyle{empty}", tex, StringComparison.Ordinal);

        var again = Load(tex);
        Assert.Equal(PageOrientation.Landscape, again.Page!.Orientation);
        Assert.Equal(HeaderSet.Empty, again.Headers);
        var twice = Save(again with { Page = again.Page.WithOrientation(PageOrientation.Portrait) });
        Assert.Equal(2, twice.Split("{geometry}").Length);
    }

    [Fact]
    public void Images_load_from_disk_and_resizing_keeps_other_options()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-latex").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "foto.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
            var path = Path.Combine(folder, "a.tex");
            File.WriteAllText(path, Wrap("\\includegraphics[width=2in,angle=90]{foto}"));

            var document = LatexFile.Load(path);
            var image = Assert.IsType<Image>(P(document, 0).Inlines[0]);
            Assert.Equal(144, image.Width.Points, 1);
            Assert.NotNull(document.Resources.Find(image.ResourceId));

            var tex = Save(document.ReplaceBlock(0, P(document, 0).ReplaceInline(0, image with { Width = Length.FromPoints(72), Height = Length.FromPoints(72) })));
            Assert.Contains("\\includegraphics[width=72bp,height=72bp,angle=90]{foto}", tex, StringComparison.Ordinal);

            var other = Path.Combine(folder, "otra", "b.tex");
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            LatexFile.Save(document, other);
            Assert.True(File.Exists(Path.Combine(folder, "otra", "foto.png")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Latin1_files_stay_latin1_until_they_cannot()
    {
        var tex = Wrap("Año.", "\\usepackage[latin1]{inputenc}\n");
        var document = LatexFile.Load(Encoding.Latin1.GetBytes(tex));
        Assert.Equal("Año.", document.Blocks[0].PlainText);

        var path = Path.GetTempFileName();
        try
        {
            LatexFile.Save(Replace(document, 0, "Año", "Años"), path);
            Assert.Equal(Encoding.Latin1.GetBytes(tex.Replace("Año", "Años", StringComparison.Ordinal)), File.ReadAllBytes(path));
            LatexFile.Save(Replace(document, 0, "Año", "Año → 5"), path);
            Assert.Contains("[utf8]{inputenc}", File.ReadAllText(path, new UTF8Encoding(false, true)), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Nameless_end_and_recursive_macros_are_harmless()
    {
        const string preamble = "\\newcommand{\\a}{\\b\\b\\b}\n\\newcommand{\\b}{\\a\\a\\a}\n";
        var body = "Uno \\end dos \\end{} tres.\n\n" + string.Concat(Enumerable.Repeat("$\\a$ y \\b.\n\n", 300));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        var document = Body(body, preamble);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal(Wrap(body, preamble), Save(document with { Blocks = [.. document.Blocks] }));
    }

    [Fact]
    public void Deep_nesting_does_not_overflow()
    {
        var document = Body(new string('{', 5000) + "x" + new string('}', 5000));

        Assert.Equal("x", document.PlainText);
        Assert.Contains("x", Save(document with { Blocks = ImmutableArray.CreateRange(document.Blocks) }), StringComparison.Ordinal);
    }
}
