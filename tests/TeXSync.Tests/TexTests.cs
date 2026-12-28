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

        Assert.Equal("tools", LiveManager.PackageOf(answer, "array.sty"));
        Assert.Null(LiveManager.PackageOf(answer, "ray.sty"));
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

        var packages = LiveManager.Read(database.Split('\n').Select(l => l.TrimEnd('\r')));

        Assert.Equal(["dibujos", "lm", "pgf", "pgfplots", "xetex"], packages.Select(p => p.Name));
        Assert.Equal(["lm", "xetex"], packages.Where(p => p.IsBase).Select(p => p.Name));
        Assert.Equal(100 * 4096, packages.Single(p => p.Name == "xetex").Size);
        Assert.Equal(["dibujos", "pgfplots"], TexPackages.NeededBy(packages, "pgf").Select(p => p.Name));
        Assert.Empty(TexPackages.NeededBy(packages, "dibujos"));
        Assert.Equal(["pgf", "pgfplots"], TexPackages.Search(packages, "pgf").Select(p => p.Name));
        Assert.Equal(["lm"], TexPackages.Search(packages, "latin").Select(p => p.Name));
    }

    /// <summary>Un MiKTeX, un TeX Live y el pequeño de TeXSync en el mismo equipo: se encuentran todos y cada documento usa el suyo.</summary>
    [Fact]
    public void Each_document_uses_the_LaTeX_chosen_for_it_and_a_foreign_one_is_not_changed_without_permission()
    {
        var home = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            var exe = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
            string Programs(params string[] files)
            {
                foreach (var file in files)
                {
                    var path = Path.Combine(home, file.EndsWith('*') ? file[..^1] + exe : file);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, "TeX Live version 2025");
                }

                return Path.GetDirectoryName(Path.Combine(home, files[0]))!;
            }

            var own = Path.Combine(home, "propio", "TinyTeX");
            Programs("propio/TinyTeX/bin/x/pdflatex*", "propio/TinyTeX/tlpkg/texlive.tlpdb");
            var live = Programs("texlive/2025/bin/x/pdflatex*", "texlive/2025/bin/x/xelatex*", "texlive/2025/tlpkg/texlive.tlpdb", "texlive/2025/release-texlive.txt");
            var tiny = Programs("TinyTeX/bin/x/pdflatex*", "TinyTeX/tlpkg/texlive.tlpdb");
            var miktex = Programs("miktex/pdflatex*", "miktex/miktex*");
            var system = Programs("sistema/pdflatex*");

            var all = TexEngine.Distributions(own, [tiny, live], string.Join(Path.PathSeparator, system, miktex, tiny, Path.Combine(home, "nada")));

            Assert.Equal([TexKind.Own, TexKind.TinyTeX, TexKind.TeXLive, TexKind.MiKTeX, TexKind.TeXLive], all.Select(t => t.Kind));
            Assert.Equal([true, true, false, true, true], all.Select(t => t.CanManage));
            Assert.Equal("TeX Live 2025", all[^1].Name);
            Assert.Null(all[^1].Find("lualatex"));

            var choices = new TexChoices(live, new Dictionary<string, string> { ["tesis.tex"] = miktex, ["vieja.tex"] = "ya no está" }, new HashSet<string> { tiny });
            Assert.Equal([TexKind.MiKTeX, TexKind.TeXLive, TexKind.TeXLive], new[] { "tesis.tex", "vieja.tex", null }.Select(d => TexEngine.Choose(all, choices, d)!.Kind));
            Assert.Equal(TexKind.Own, TexEngine.Choose(all, TexChoices.None, "tesis.tex")!.Kind);
            Assert.Null(TexEngine.Choose([], choices, null));
            Assert.Equal([true, false, false, false, false], all.Select(TexEngine.MayChange));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>TinyTeX trae la lista de los que se pueden agregar: TeXSync no guarda la suya, ni hay carpeta donde estaría.</summary>
    [Fact]
    public async Task Updating_the_packages_ends_well_when_no_list_of_them_was_saved()
    {
        var home = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            var programs = Path.Combine(home, "bin", "x");
            Directory.CreateDirectory(programs);
            Directory.CreateDirectory(Path.Combine(home, "tlpkg"));
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(Path.Combine(programs, "tlmgr.bat"), "@exit /b 0\r\n");
            }
            else
            {
                File.WriteAllText(Path.Combine(programs, "tlmgr"), "#!/bin/sh\nexit 0\n");
                File.SetUnixFileMode(Path.Combine(programs, "tlmgr"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
            }

            await TexManager.For(new TexDistribution(TexKind.TinyTeX, programs, home, null)).UpdateAsync();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public void The_LaTeX_of_a_document_is_remembered_by_its_file_and_follows_it_to_another_name()
    {
        try
        {
            TexSettings.Choose("C:\\tesis = final.tex", "C:\\MiKTeX");
            TexSettings.Choose("C:\\otra.tex", TexDistribution.OwnId);
            TexSettings.Follow("C:\\TESIS = final.tex", "D:\\tesis.tex");
            TexSettings.Follow("C:\\sin elegir.tex", "D:\\nada.tex");
            TexSettings.Choose("C:\\otra.tex", string.Empty);

            Assert.Equal(["C:\\tesis = final.tex", "D:\\tesis.tex"], TexSettings.Read().Documents.Where(d => d.Value == "C:\\MiKTeX").Select(d => d.Key));
            Assert.Equal(2, TexSettings.Read().Documents.Count);

            var tex = new TexDistribution(TexKind.MiKTeX, "C:\\MiKTeX", null, null);
            TexSettings.Allow(tex, true);
            Assert.Equal(["C:\\MiKTeX"], TexSettings.Read().Allowed);
            TexSettings.Allow(tex, false);
            Assert.Empty(TexSettings.Read().Allowed);
        }
        finally
        {
            (Settings.LatexOfDocuments, Settings.LatexAllowed) = (string.Empty, string.Empty);
        }
    }

    /// <summary>Lo que contesta un MiKTeX 23.10 de verdad.</summary>
    [Fact]
    public void The_packages_of_MiKTeX_are_read_with_their_files_and_its_reasons()
    {
        const string list = "miktex: security risk: running with elevated privileges\nbooktabs\tfalse\tfalse\t319266\tPublication quality tables in LaTeX\r\natbegshi\ttrue\ttrue\t24708\tExecute stuff at \\shipout time\nmiktex-dvips\ttrue\ttrue\t17891\tMiKTeX-specific dvips files\n";
        var all = MiktexManager.Read(MiktexManager.Lines(list, 5));
        Assert.Equal([("atbegshi", true, false), ("booktabs", false, false), ("miktex-dvips", true, true)], all.Select(p => (p.Package.Name, p.Installed, p.Package.IsBase)));
        Assert.Equal((319266, "Publication quality tables in LaTeX"), (all[1].Package.Size, all[1].Package.Description));

        const string files = "latex-tools-dev\ttexmf/tex/latex-dev/tools/array.sty\nlatex-tools\ttexmf/tpm/packages/latex-tools.tpm:texmf/tex/latex/tools/array.sty\nbooktabs\ttexmf\\tpm\\packages\\booktabs.tpm;texmf\\tex\\latex\\booktabs\\booktabs.sty";
        Assert.Equal(["booktabs", "latex-tools"], MiktexManager.With(MiktexManager.Lines(files, 2), ["array.sty", "booktabs.sty", "tabs.sty"]));
        Assert.Equal("Dice: booktabs: package is not installed", MiktexManager.Reason("Removing package ...\n\nSorry, but: booktabs: package is not installed\n"));
    }

    [Fact]
    public void The_packages_a_document_asks_for_are_known_without_compiling() => Assert.Equal(
        ["beamer.cls", "babel.sty", "amsmath.sty", "siunitx.sty"],
        TexPackages.AskedBy("\\documentclass[12pt]{beamer}\n\\usepackage[spanish]{babel} \\usepackage{amsmath,\n siunitx}\n% \\usepackage{nada}\n\\usepackage{amsmath}\n\\begin{document}"));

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
            var result = await compiler.CompileAsync(new("\\documentclass{article}\n\\begin{document}\n\\input{parte}\n\\section{Fin}\\label{fin}\n\\input{suelta}\n\\cite{knuth}\n\\bibliographystyle{plain}\n\\bibliography{obras}\n\\end{document}", [("suelta.tex", "Suelta"u8.ToArray())], folder), token: TestContext.Current.CancellationToken);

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
            var result = await compiler.CompileAsync(new(code, [], null), token: token);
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
