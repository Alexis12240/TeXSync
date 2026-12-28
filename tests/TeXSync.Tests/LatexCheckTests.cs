using System.Collections.Immutable;
using TeXSync.App;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using Xunit;

namespace TeXSync.Tests;

/// <summary>El revisor de LaTeX: encuentra lo que está mal, lo arregla y no molesta con lo que está bien.</summary>
public sealed class LatexCheckTests
{
    private static string Whole(string body, string preamble = "") => $"\\documentclass{{article}}\n{preamble}\\begin{{document}}\n{body}\n\\end{{document}}\n";

    [Theory]
    [InlineData("\\textbf{hola a todos", "Falta cerrar una llave", "\\textbf{hola a todos}")]
    [InlineData("Uno} dos", "Sobra una llave", "Uno dos")]
    [InlineData("Con $x+1 y más.\n\nOtro", "Falta cerrar una fórmula", "Con $x+1$ y más.\n\nOtro")]
    [InlineData("\\begin{itemize}\n\\item Uno\n\\section{Dos}", "Falta cerrar «itemize»", "\\begin{itemize}\n\\item Uno\n\\end{itemize}\n\\section{Dos}")]
    [InlineData("\\begin{center}\nUno\n\\end{centre}", "Se abrió «center» y se cierra «centre»", "\\begin{center}\nUno\n\\end{center}")]
    [InlineData("Uno\\end{center}", "Sobra \\end{center}", "Uno")]
    [InlineData("\\secton{Uno}", "«\\secton» no existe", "\\section{Uno}")]
    [InlineData("\\begin{itemise}\n\\item Uno\n\\end{itemise}", "El entorno «itemise» no existe", "\\begin{itemize}\n\\item Uno\n\\end{itemize}")]
    [InlineData("La tabla_1 dice", "«_» solo funciona dentro de una fórmula", "La tabla\\_1 dice")]
    [InlineData("Pérez & Ruiz", "«&» solo funciona dentro de una tabla", "Pérez \\& Ruiz")]
    [InlineData("Subió 9 % en total", "Este texto no va a salir en la página", "Subió 9 \\% en total")]
    [InlineData("\\label{fig:nivel} Ver \\ref{fig:nivle}", "No existe la etiqueta «fig:nivle»", "\\label{fig:nivel} Ver \\ref{fig:nivel}")]
    public void A_mistake_is_explained_and_fixed(string body, string title, string right)
    {
        var problems = LatexCheck.Of(Whole(body));
        Assert.Contains(title, problems.Select(p => p.Title));
        Assert.Equal(Whole(right), LatexCheck.FixAll(Whole(body)).Code);
    }

    [Fact]
    public void A_missing_package_is_added_after_the_others()
    {
        var code = Whole("\\includegraphics{a}\n\\begin{align}\nx &= 1\n\\end{align}", "\\usepackage{babel}\n");
        Assert.Equal(["«\\includegraphics» necesita el paquete graphicx", "«align» necesita el paquete amsmath"], LatexCheck.Of(code).Select(p => p.Title));
        Assert.StartsWith("\\documentclass{article}\n\\usepackage{babel}\n\\usepackage{graphicx}\n\\usepackage{amsmath}\n\\begin{document}", LatexCheck.FixAll(code).Code, StringComparison.Ordinal);
    }

    [Fact]
    public void Correct_code_is_left_alone()
    {
        var code = Whole(
            """
            \be a_1^2 = \text{si $x_1$ es par} \ee
            \[ \left\{ \begin{array}{l@{\,}r} a & b \\[2pt] c_1 & d \end{array} \right. \]
            $$x_1$$ \(y^2\) y \verb|a_b & $| cuesta 5\,\% o \$3. % una nota
            \begin{tabular}{>{$}l<{$}|c} \multicolumn{2}{c}{Uno \& dos} \\ \hline x_1 & 2 \end{tabular}
            \begin{verbatim}
            \begin{nada} $ { a_b & %
            \end{verbatim}
            \begin{tikzpicture} \draw[->] (0,0) -- (1,1) node {$x_1$}; \foreach \x in {1,2} \fill (\x_1) circle (2pt); \end{tikzpicture}
            {\large Un párrafo

            y otro} con \url{http://a.b/c_d&e%20f} y \href{http://a_b}{un vínculo}, \mio{x}, \label{a_b}\ref{a_b} y \num{3e-4}.
            \begin{caja} a_b \end{caja}
            """,
            "\\usepackage{amsmath,tikz,hyperref,siunitx,array}\n\\newcommand{\\be}{\\begin{equation}}\n\\newcommand{\\ee}{\\end{equation}}\n\\def\\mio#1{#1}\n\\newenvironment{caja}{}{}\n");
        Assert.Empty(LatexCheck.Of(code).Select(p => $"{p.Line} {p.Title}: {code.Substring(p.Start, Math.Min(20, p.Length))}"));
        foreach (var file in new[] { "tests/latex/articulo.tex", "tests/latex/apuntes.tex", "tests/latex/trozo.tex", "tests/paginacion/tesis.tex", "docs/architecture/TeXSync_Arquitectura.tex" })
        {
            var path = Path.Combine(AppContext.BaseDirectory, "../../../..", file);
            Assert.Empty(LatexCheck.Of(File.ReadAllText(path), LatexFile.Load(path), suggestions: false).Where(p => !p.Title.StartsWith("No se encuentra", StringComparison.Ordinal)).Select(p => $"{file}:{p.Line} {p.Title}"));
        }
    }

    /// <summary>La imagen de un gráfico recién puesto se escribe al guardar: hasta entonces no falta.</summary>
    [Fact]
    public void A_figure_that_will_be_written_on_saving_is_not_missing()
    {
        var folder = Directory.CreateTempSubdirectory("texsync");
        try
        {
            var path = Path.Combine(folder.FullName, "plano.tex");
            File.WriteAllText(path, Whole("Hola."));
            var document = LatexFile.Load(path) with
            {
                Blocks = [new Paragraph(null, [new Image("img1", Length.FromPoints(100), Length.FromPoints(50))])],
                Resources = new ResourceSet(ImmutableDictionary<string, Resource>.Empty.Add("img1", new Resource("image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47 }))),
            };
            var (code, figures, _) = LatexCode.With(document, path);
            Assert.Contains(LatexCheck.Of(code, document), p => p.Title.StartsWith("No se encuentra la imagen", StringComparison.Ordinal));
            Assert.DoesNotContain(LatexCheck.Of(code, document, unsaved: figures), p => p.Title.StartsWith("No se encuentra la imagen", StringComparison.Ordinal));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Primitives_that_take_an_order_leave_the_braces_alone()
    {
        var code = Whole("Uno {\\let\\a@b\\centering} dos {\\let\\c=\\relax} tres {\\futurelet\\d\\e x} cuatro {\\let\\f\\g}", "\\makeatletter\\pgfkeys{/a/.code={\\let\\objeto@alinea\\centering},/b/.code={\\let\\objeto@x\\@empty}}\\makeatother\n");
        Assert.Empty(LatexCheck.Of(code));
        Assert.Contains("Falta cerrar una llave", LatexCheck.Of(Whole("{\\let\\a\\b")).Select(p => p.Title));
    }

    /// <summary>Lo que escribe TeXSync compila: ni un aviso falso, ni un arreglo que lo cambie.</summary>
    [Fact]
    public void The_templates_in_LaTeX_have_nothing_to_fix()
    {
        Headless.Start();
        var wrong = new List<string>();
        foreach (var template in Templates.All)
        {
            var code = LatexFile.Export(template.Create("Prueba"), "figuras", DocumentFile.Painter).Tex;
            wrong.AddRange(LatexCheck.Of(code).Where(p => p.Severity != LatexSeverity.Suggestion && !p.Title.StartsWith("No se encuentra la imagen", StringComparison.Ordinal)).Select(p => $"{template.Name} ({template.Format}), {p.Line}: {p.Title}"));
            if (LatexCheck.FixAll(code).Code != code)
            {
                wrong.Add($"{template.Name} ({template.Format}): «Arreglar todo» lo cambia");
            }
        }

        Assert.Empty(wrong);
    }
}
