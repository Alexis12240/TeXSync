using System.Text;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Lo que se ofrece al escribir LaTeX: qué, dónde y cómo queda escrito.</summary>
public sealed class LatexCompletionTests
{
    private const string Head = "\\documentclass{article}\n\\usepackage{graphicx}\n\\begin{document}\n";

    /// <summary>Lo que se ofrece con el cursor en «|».</summary>
    private static LatexCompletions? At(string code, Document? document = null)
    {
        var at = code.IndexOf('|', StringComparison.Ordinal);
        return LatexCompletion.At(code.Remove(at, 1), at, document);
    }

    private static string[] Names(string code, Document? document = null) => At(code, document) is { } offer ? [.. offer.Matching(offer.Typed).Select(s => s.Name)] : [];

    [Fact]
    public void Commands_come_from_the_document_and_then_the_usual_ones()
    {
        var names = Names("\\documentclass{article}\n\\newcommand{\\secreto}[2]{#1#2}\n\\begin{document}\n\\sec|");
        Assert.Equal(["sec", "secreto", "section"], names[..3]); // La que ya está entera, primero: Intro no la cambia por otra.
        Assert.Equal("secreto{|}{}", At("\\newcommand{\\secreto}[2]{#1#2} \\secr|")!.Matching("secr")[0].Code);
        Assert.Contains("alpha", Names(Head + "$\\al|$"));
        Assert.Equal("booktabs", At(Head + "\\topr|")!.Matching("topr")[0].Package);
        Assert.Null(At("\\documentclass{article}\n\\usepackage{booktabs}\n\\topr|")!.Matching("topr")[0].Package);
    }

    [Theory]
    [InlineData("Hola % \\sec|")]
    [InlineData("uno \\\\sec|")]
    [InlineData("\\begin{verbatim}\n\\sec|\n\\end{verbatim}")]
    [InlineData("texto|")]
    [InlineData("\\textbf{al|}")]
    public void Nothing_is_offered_where_it_makes_no_sense(string code) => Assert.Null(At(code));

    [Fact]
    public void Labels_say_what_they_are()
    {
        const string Body = Head + "\\section{Método}\\label{sec:m}\n\\begin{figure}\n\\caption{Montaje \\textbf{final}}\n\\label{fig:uno}\n\\end{figure}\n% \\label{no}\n\\begin{equation}\na=b\\label{eq:ab}\n\\end{equation}\n";
        var offer = At(Body + "Ver \\ref{|}")!;
        Assert.Equal(["sec:m", "fig:uno", "eq:ab"], offer.All.Select(s => s.Name));
        Assert.Equal(["Método", "Montaje \\textbf{final}", "a=b"], offer.All.Select(s => s.Detail));
        Assert.Equal(["fig:uno"], offer.Matching("monta").Select(s => s.Name));
        Assert.Equal(["eq:ab"], Names(Body + "\\cref{sec:m, eq|}"));
    }

    [Fact]
    public void Citations_files_and_packages_come_from_the_folder()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-completar-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "img"));
            File.WriteAllText(Path.Combine(folder, "img", "foto.png"), "x");
            File.WriteAllText(Path.Combine(folder, "cap1.tex"), "\\section{Uno}\\label{sec:uno}");
            File.WriteAllText(Path.Combine(folder, "f.bib"), "@book{garcia2020, author={García, Ana and Ruiz, Luis}, title={Señales}, year={2020}}\n@book{lopez, author={López, Eva}, title={Redes}}");
            var main = Path.Combine(folder, "a.tex");
            File.WriteAllText(main, Head + "\\cite{garcia2020}\n\\input{cap1}\n\\bibliography{f}\n\\end{document}");
            var document = LatexFile.Load(main);
            var offer = At(Head + "\\citep[p.~3]{lopez,gar|}", document)!;
            Assert.Equal("garcia2020", Assert.Single(offer.Matching(offer.Typed)).Name);
            Assert.Equal("García y Ruiz (2020). Señales", offer.Matching("senales")[0].Detail);
            Assert.Equal(["img/foto.png"], Names(Head + "\\includegraphics[width=3cm]{|}", document));
            Assert.Equal(["foto.png"], Names(Head + "\\graphicspath{{img/}}\\includegraphics{fo|}", document));
            Assert.Equal(["cap1"], Names(Head + "\\input{|}", document));
            Assert.Contains("sec:uno", Names(Head + "\\ref{|}", document));
            Assert.DoesNotContain("graphicx", Names(Head + "\\usepackage{graph|}"));
            Assert.Equal("booktabs", Names(Head + "\\usepackage{amsmath,bookt|}")[0]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Environments_come_with_their_end_unless_they_have_it()
    {
        Assert.Equal("itemize}\n  \\item |\n\\end{itemize}", At(Head + "\\begin{ite|\n\\end{document}")!.Matching("ite")[0].Code);
        Assert.Equal("itemize", At(Head + "\\begin{ite|}\n\\item a\n\\end{enumerate}\n\\end{document}")!.Matching("ite")[0].Code);
        Assert.Equal(["center", "document"], Names(Head + "\\begin{center}\\begin{quote}\\end{quote}\n\\end{|}"));
        Assert.Equal("\\end{center}", LatexCompletion.EndFor(Head + "\\begin{center}\n\\end{document}", Head.Length + 14));
        Assert.Null(LatexCompletion.EndFor(Head + "\\begin{center}\n\\end{center}\n\\end{document}", Head.Length + 14));
    }

    [Fact]
    public void Writing_in_the_editor_completes_with_the_keyboard() => Headless.Run(() =>
    {
        const string Source = Head + "\\section{Uno}\\label{sec:uno}\n\n\n\\end{document}\n";
        var window = new MainWindow();
        window.Show();
        window.Show(LatexFile.Load(Encoding.UTF8.GetBytes(Source)), null, "Prueba.tex");
        Dispatcher.UIThread.RunJobs();
        var code = window.CodePane;
        code.FocusText();
        code.Select(Source.IndexOf("\n\n\\end", StringComparison.Ordinal) + 1, 0);
        Dispatcher.UIThread.RunJobs();

        Type("\\autor");
        Assert.Equal("autoref", code.Suggested[0].Name);
        Press(Key.Enter, PhysicalKey.Enter);
        Assert.True(code.IsSuggesting); // Las etiquetas, seguidas.
        Press(Key.Tab, PhysicalKey.Tab);
        Assert.Contains("\\autoref{sec:uno}\n", code.Text, StringComparison.Ordinal);
        Assert.False(code.IsSuggesting);
        Type("} $\\fra");
        Press(Key.Enter, PhysicalKey.Enter);
        Type("a");
        Press(Key.Tab, PhysicalKey.Tab);
        Type("b");
        Press(Key.Tab, PhysicalKey.Tab);
        Type("$");
        Assert.Contains("\\autoref{sec:uno} $\\frac{a}{b}$\n", code.Text, StringComparison.Ordinal);

        // Escape la cierra y deja lo escrito; Intro tras \begin{…} pone el final.
        Type(" \\al");
        Assert.True(code.IsSuggesting);
        Press(Key.Escape, PhysicalKey.Escape);
        Assert.False(code.IsSuggesting);
        Press(Key.Enter, PhysicalKey.Enter);
        Type("\\begin{center}");
        Press(Key.Enter, PhysicalKey.Enter);
        Type("x");
        Assert.Contains("\\al\n\\begin{center}\n  x\n\\end{center}\n", code.Text, StringComparison.Ordinal);
        window.CloseWithoutAsking();

        void Type(string text)
        {
            foreach (var letter in text)
            {
                window.KeyTextInput(letter.ToString());
                Dispatcher.UIThread.RunJobs();
            }
        }

        void Press(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
    });
}
