using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Latex;

namespace TeXSync.Tests;

/// <summary>La ortografía del código: se revisa lo que se lee, no las órdenes, y se señala donde está escrito.</summary>
public sealed class LatexSpellingTests
{
    private static List<string> Wrong(string code) =>
        [.. LatexProse.Of(code).SelectMany(p => App.Spelling.Find(p.Text, "es-MX").Select(w => p.InCode(w.Start, w.Length))).Select(w => code.Substring(w.Start, w.Length))];

    [Theory]
    [InlineData("Una palavra mal.", "palavra")]
    [InlineData("La canci\\'on y la canci{\\'o}n, y una equivocasi\\'on.", "equivocasi\\'on")]
    [InlineData("Una \\textbf{ne}gra y \\emph{otrra}.", "otrra")]
    [InlineData("Véase \\ref{fig:xqwz}, \\cite{xqwz99} y \\miorden[xqwz]{xqwz}.")]
    [InlineData("El $xqwz_n$-ésimo, \\(xqwz\\) y \\[ xqwz \\] están.")]
    [InlineData("Texto % xqwz\ny \\verb|xqwz| y \\texttt{xqwz}.")]
    [InlineData("\\begin{lstlisting}\nxqwz\n\\end{lstlisting}\n\\begin{align*}xqwz\\end{align*}\n\\begin{tikzpicture}\\node{xqwz};\\end{tikzpicture}")]
    [InlineData("\\begin{tabular}{p{3cm}lcr}\nUno & errorr \\\\\n\\end{tabular}", "errorr")]
    [InlineData("\\begin{figure}[htbp]\n\\includegraphics[width=3cm]{xqwz.png}\n\\caption{Montage finall}\n\\end{figure}", "Montage", "finall")]
    [InlineData("\\begin{wrapfigure}{r}{0.4\\textwidth}\nTexto.\n\\end{wrapfigure}")]
    [InlineData("La palabra\\footnote{Otra cossa.} sigue.", "cossa")]
    [InlineData("Una pala\\-bra y {\\bfseries otra} con \\textcolor{red}{color}.")]
    [InlineData("\\documentclass{xqwz}\n\\newcommand{\\xqwz}{xqwz}\n\\title{Un tittulo}\n\\author{Xqwz}\n\\begin{document}\n\\section{Métodoo}\nBien.\n\\end{document}\nxqwz", "tittulo", "Métodoo")]
    [InlineData("\\begin{itemize}\n\\item Uno\n\\item doss\n\\end{itemize}", "doss")]
    [InlineData("Una fórmula $x sin cerrar\n\ny otrra cosa.", "otrra")]
    public void Only_what_is_read_is_checked(string code, params string[] wrong) => Assert.Equal(wrong, Wrong(code));

    [Theory]
    [InlineData("ne}gra", "negra}")]
    [InlineData("canci{\\'on", "{canción")]
    [InlineData("canci{\\'o}n", "canción")]
    public void A_correction_keeps_the_braces_of_others(string written, string expected) =>
        Assert.Equal(expected, LatexProse.Instead(written, expected.Trim('{', '}')));

    [Fact]
    public void A_half_written_file_never_fails()
    {
        const string Code = "\\title{a\\begin{document}\\section{b $c \\begin{tabular}{l \\verb|d \\[e \\begin{figure}[h \\'{o \\cite[";
        for (var i = 0; i <= Code.Length; i++)
        {
            LatexProse.Of(Code[..i]);
            LatexProse.Of(Code[i..]);
        }
    }

    [Fact]
    public void A_book_is_read_in_an_instant()
    {
        var code = string.Concat(Enumerable.Repeat("\\section{Un título}\nUna frase con $x^2$, \\emph{énfasis} y una cita \\cite{a}. Otra frase más para llenar.\n\n", 10000));
        LatexProse.Of(code[..1000]);
        var clock = Stopwatch.StartNew();
        Assert.NotEmpty(LatexProse.Of(code));
        Assert.True(clock.ElapsedMilliseconds < 1500, $"{clock.ElapsedMilliseconds} ms");
        TestContext.Current.TestOutputHelper?.WriteLine($"{code.Length} letras: {clock.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void The_code_underlines_it_and_the_setting_turns_it_off() => Headless.Run(() =>
    {
        const string Source = "\\documentclass{article}\n\\usepackage[spanish]{babel}\n\\begin{document}\nEste es un texto con una palavra mal escrita.\n\\end{document}\n";
        var before = Settings.Spelling;
        var window = new MainWindow();
        try
        {
            Settings.Spelling = true;
            window.Show();
            window.Show(LatexFile.Load(Encoding.UTF8.GetBytes(Source)), null, "Prueba.tex");
            Assert.True(Wait(() => window.CodePane.Problems.Any(p => p.Title.Contains("«palavra»", StringComparison.Ordinal))));
            var mark = window.CodePane.Problems.Single(p => p.Title.Contains("«palavra»", StringComparison.Ordinal));
            Assert.Equal("palavra", Source.Substring(mark.Start, mark.Length));

            // El clic derecho la corrige ahí mismo.
            window.CodePane.Select(mark.Start + 2, 0);
            var menu = (Flyout)window.CodePane.ContextFlyout!;
            menu.ShowAt(window.CodePane);
            Dispatcher.UIThread.RunJobs();
            var word = ((Control)menu.Content!).GetLogicalDescendants().OfType<Button>().First(b => b.GetLogicalDescendants().OfType<TextBlock>().Any(t => t.Text == "palabra"));
            word.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Source.Replace("palavra", "palabra", StringComparison.Ordinal), window.CodePane.Text);
            window.CodePane.Undo();
            Assert.Equal(Source, window.CodePane.Text);
            menu.Hide();
            Settings.Spelling = false;
            Assert.True(Wait(() => window.CodePane.Problems.All(p => !p.Title.Contains("diccionario", StringComparison.Ordinal))));
        }
        finally
        {
            Settings.Spelling = before;
            window.CloseWithoutAsking();
        }
    });

    private static bool Wait(Func<bool> done)
    {
        for (var clock = Stopwatch.StartNew(); !done() && clock.Elapsed < TimeSpan.FromSeconds(15); Thread.Sleep(20))
        {
            Dispatcher.UIThread.RunJobs();
        }

        return done();
    }
}
