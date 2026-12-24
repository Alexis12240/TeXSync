using TeXSync.App;
using TeXSync.Formats.Latex;
using TeXSync.Tex;

namespace TeXSync.Tests;

/// <summary>El LaTeX del equipo: qué dice al compilar y qué le falta. Las que compilan se saltan si no hay ninguno.</summary>
public sealed class TexTests
{
    [Fact]
    public void Missing_files_of_packages_are_found_in_the_log_and_files_of_the_document_are_not()
    {
        const string log = """
            ! LaTeX Error: File `tikz-cd.sty' not found.
            ! LaTeX Error: File `foto.png' not found.
            ! LaTeX Error: File `../../otro.sty' not found.
            ! Font T1/cmr/m/n/10=ecrm1000 at 10.0pt not loadable: Metric (TFM) file not found.
            Package babel Error: Unknown option 'spanish'. Either you misspelled it
            ! I can't find file `pgfplots.code.tex'.
            """;

        Assert.Equal(["tikz-cd.sty", "pgfplots.code.tex", "ecrm1000.tfm", "spanish.ldf"], TexPackages.Missing(log));
    }

    [Fact]
    public void The_package_of_a_file_is_the_one_that_brings_it_and_not_its_test_version()
    {
        const string answer = "tlmgr: package repository https://tlnet.yihui.org (verified)\r\nlatex-tools-dev:\r\n\ttexmf-dist/tex/latex-dev/tools/array.sty\r\nnicearray:\r\n\ttexmf-dist/tex/latex/nicearray/nicearray.sty\r\ntools:\r\n\ttexmf-dist/tex/latex/tools/array.sty\r\n";

        Assert.Equal("tools", TexPackages.PackageOf(answer, "array.sty"));
        Assert.Null(TexPackages.PackageOf(answer, "ray.sty"));
    }

    [Theory]
    [InlineData("\\documentclass{article}\n% \\usepackage{fontspec}", "pdflatex")]
    [InlineData("\\documentclass{article}\n\\usepackage{amsmath,fontspec}", "xelatex")]
    [InlineData("% !TeX program = LuaLaTeX\n\\documentclass{article}", "lualatex")]
    public void The_program_is_the_one_the_document_asks_for(string code, string program) => Assert.Equal(program, TexCompiler.ProgramFor(code));

    [Fact]
    public async Task Errors_say_in_which_line_they_are_and_what_to_do()
    {
        var result = await CheckAsync("\\documentclass{article}\n\\begin{document}\nHola \\secion{Uno}\n\nTexto $a^2\n\nMás & más\n\\begin{itemize}\n\\item a\n\\end{enumerate}\n\\end{document}");

        Assert.Contains(result.Issues, i => i is { IsError: true, Line: 3, Near: "\\secion", Title: "La orden «\\secion» no existe" });
        Assert.Contains(result.Issues, i => i is { Line: 6, Title: "Falta un «$»" });
        Assert.Contains(result.Issues, i => i is { Line: 7, Title: "«&» fuera de una tabla" });
        Assert.Contains(result.Issues, i => i is { Line: 10, Title: "Se abrió «itemize» y se cierra «enumerate»" });
    }

    [Fact]
    public async Task A_document_compiles_with_its_references_its_files_and_nothing_left_in_its_folder()
    {
        Skip();
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "parte.tex"), "Ver la sección \\ref{fin}.");
            File.WriteAllText(Path.Combine(folder, "obras.bib"), "@book{knuth, author={Donald Knuth}, title={The TeXbook}, year={1984}, publisher={AW}}");
            using var compiler = TexCompiler.Create();
            var result = await compiler.CompileAsync(new("\\documentclass{article}\n\\begin{document}\n\\input{parte}\n\\section{Fin}\\label{fin}\n\\input{suelta}\n\\cite{knuth}\n\\bibliographystyle{plain}\n\\bibliography{obras}\n\\end{document}", [("suelta.tex", "Suelta"u8.ToArray())], folder), TestContext.Current.CancellationToken);

            Assert.Empty(result.Issues);
            using var pdf = TeXSync.Pdfium.PdfFile.Open(result.Pdf!, out _)!;
            Assert.Equal(2, Directory.GetFiles(folder).Length);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void What_LaTeX_says_is_marked_in_its_place_unless_the_checker_already_has_that_error()
    {
        const string code = "uno\n  \\foo y \\foa{x}\ntres";
        var known = new LatexProblem(LatexSeverity.Error, 0, 3, 1, "Ya dicho", "", null);
        var problems = MainWindow.FromTex(code, [new(true, 2, "\\foa", "A", ""), new(true, 1, "", "B", ""), new(false, 3, "", "C", ""), new(true, 90, "", "D", "Algo.", "otro.tex")], [known]).ToList();

        Assert.Equal(["\\foa", "tres"], problems.Select(p => code.Substring(p.Start, p.Length)));
        Assert.Equal([LatexSeverity.Error, LatexSeverity.Suggestion], problems.Select(p => p.Severity));
    }

    private static async Task<TexResult> CheckAsync(string code)
    {
        Skip();
        using var compiler = TexCompiler.Create();
        return (await compiler.CheckAsync(new(code, [], null), TestContext.Current.CancellationToken))!;
    }

    private static void Skip()
    {
        if (TexEngine.Find("pdflatex") is null)
        {
            Assert.Skip("No hay LaTeX instalado.");
        }
    }
}
