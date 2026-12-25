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

    [Fact]
    public void The_packages_say_what_they_take_what_needs_them_and_which_ones_LaTeX_cannot_lose()
    {
        const string database = """
            name 00texlive.config
            category TLCore
            depend release/2026

            name xetex
            category TLCore
            depend lm
            depend xetex.ARCH

            name xetex.windows
            category TLCore
            binfiles arch=windows size=100
             bin/windows/xetex.exe

            name lm
            category Package
            shortdesc Latin modern fonts in outline formats
            runfiles size=10

            name pgf
            category Package
            shortdesc Create PostScript and PDF graphics in TeX
            runfiles size=5

            name pgfplots
            category Package
            depend pgf
            runfiles size=3

            name dibujos
            category Package
            depend pgfplots
            runfiles size=1

            name scheme-infraonly
            category Scheme
            """;

        var packages = TexPackages.Read(database.Split('\n').Select(l => l.TrimEnd('\r')));

        Assert.Equal(["dibujos", "lm", "pgf", "pgfplots", "xetex"], packages.Select(p => p.Name));
        Assert.Equal(["lm", "xetex"], packages.Where(p => p.IsBase).Select(p => p.Name));
        Assert.Equal(100 * 4096, packages.Single(p => p.Name == "xetex").Size);
        Assert.Equal(["dibujos", "pgfplots"], TexPackages.NeededBy(packages, "pgf").Select(p => p.Name));
        Assert.Empty(TexPackages.NeededBy(packages, "dibujos"));
        Assert.Equal(["pgf", "pgfplots"], TexPackages.Search(packages, "pgf").Select(p => p.Name));
        Assert.Equal(["lm"], TexPackages.Search(packages, "latin").Select(p => p.Name));
    }

    [Fact]
    public void XeLaTeX_looks_for_fonts_in_the_folders_of_this_computer_and_not_in_those_of_whoever_prepared_it()
    {
        const string settings = "<fontconfig>\n<!-- <dir>C:/ejemplo</dir> -->\n\n<dir>C:/Windows/fonts</dir>\n<dir>C:/Users/otro/TinyTeX/opentype</dir>\n\n<match/>\n</fontconfig>\n";

        var ours = TexFonts.WithFolders(settings, ["D:\\Windows\\Fonts", "C:\\Users\\Ana & Luis\\Fonts"]);

        Assert.Equal("<fontconfig>\n<dir>D:/Windows/Fonts</dir>\n<dir>C:/Users/Ana &amp; Luis/Fonts</dir>\n<!-- <dir>C:/ejemplo</dir> -->\n\n\n<match/>\n</fontconfig>\n", ours);
        Assert.Equal(ours, TexFonts.WithFolders(ours, ["D:\\Windows\\Fonts", "C:\\Users\\Ana & Luis\\Fonts"]));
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

    [Fact]
    public void A_missing_file_is_marked_where_it_was_asked_for()
    {
        const string code = "\\documentclass{article}\n\\usepackage{raro}\n\\begin{document}";
        var issue = Assert.Single(TexLog.Read("! LaTeX Error: File `raro.sty' not found.\n\nType X to quit\n\nEnter file name: \n./a.tex:3: Emergency stop.\n<read *> \n\nl.3 \\begin\n          {document}^^M\n./a.tex:3:  ==> Fatal error occurred", "a"));
        var problem = Assert.Single(MainWindow.FromTex(code, [issue], []));

        Assert.Equal((2, "raro", "No se encuentra «raro.sty»"), (problem.Line, code.Substring(problem.Start, problem.Length), problem.Title));
    }

    /// <summary>Con la red real y unos 75 MB: solo cuando se pide (docs/publicar.md).</summary>
    [Fact]
    public async Task The_small_LaTeX_installs_and_adds_the_packages_a_document_needs()
    {
        if (Environment.GetEnvironmentVariable("TEXSYNC_PROBAR_LATEX") is null)
        {
            Assert.Skip("Solo con TEXSYNC_PROBAR_LATEX.");
        }

        var (token, output) = (TestContext.Current.CancellationToken, TestContext.Current.TestOutputHelper!);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await TexEngine.InstallAsync(null, token);
        output.WriteLine($"Descargado y listo en {clock.Elapsed.TotalSeconds:0} s");
        Assert.Equal(TexSource.Own, TexEngine.Source);

        using var compiler = TexCompiler.Create();
        const string code = "\\documentclass{article}\n\\usepackage[spanish]{babel}\n\\usepackage{pgfplots}\n\\usepackage[most]{tcolorbox}\n\\begin{document}\n\\begin{tcolorbox}Hola\\end{tcolorbox}\n\\begin{tikzpicture}\\begin{axis}\\addplot3[surf]{x*y};\\end{axis}\\end{tikzpicture}\n\\end{document}";
        for (var time = 1; time <= 2; time++)
        {
            clock.Restart();
            var result = await compiler.CompileAsync(new(code, [], null), token);
            output.WriteLine($"Compilado en {clock.Elapsed.TotalSeconds:0.0} s. Agregó: {string.Join(", ", result.Added)}");
            Assert.DoesNotContain(result.Issues, i => i.IsError);
            Assert.NotNull(result.Pdf);
            Assert.Equal(time == 1, result.Added.Length > 0);
        }

        // Un dibujo pide los suyos por su cuenta.
        clock.Restart();
        var drawing = LatexFile.Load(System.Text.Encoding.UTF8.GetBytes("\\documentclass{article}\n\\usepackage{circuitikz}\n\\begin{document}\n\\begin{circuitikz}\\draw (0,0) to[R] (2,0);\\end{circuitikz}\n\\end{document}"));
        var drawn = TexDrawings.Complete(drawing);
        output.WriteLine($"Dibujado en {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.Contains(drawn.Resources.Ids, id => drawn.Resources.Find(id)!.ContentType == "application/pdf");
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
