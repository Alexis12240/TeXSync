using System.Collections.Immutable;
using System.Text;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>El código LaTeX a la vista: se escribe en él o en las páginas, y es el mismo documento.</summary>
public sealed class CodeViewTests
{
    private const string Source = "\\documentclass{article}\n\\begin{document}\n\\section{Uno}\nPrimer párrafo. % nota\n\nSegundo párrafo.\n\\end{document}\n";

    private static string TextOf(Document document) => string.Join('\n', document.Blocks.OfType<Paragraph>().Select(p => p.PlainText));

    private static Document Read(string code) => LatexFile.Load(Encoding.UTF8.GetBytes(code));

    [Fact]
    public void The_code_written_is_the_code_saved()
    {
        var edited = Source.Replace("Segundo", "Otro   ", StringComparison.Ordinal);
        var document = LatexCode.Apply(Read(Source), edited)!;
        Assert.Equal(edited, LatexCode.Of(document));
        Assert.Contains("Otro", TextOf(document), StringComparison.Ordinal);
    }

    [Fact]
    public void Code_and_pages_edit_the_same_document() => Headless.Run(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.Show(Read(Source), null, "Prueba.tex");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(ViewMode.Split, window.Views.Mode);
        Assert.Equal(Source, window.CodePane.Text);

        // Lo escrito en el código llega a las páginas, y se deshace desde ellas.
        window.CodePane.Replace(Source.IndexOf("Segundo", StringComparison.Ordinal), 7, "Tercer");
        window.FlushCode();
        Assert.Contains("Tercer párrafo.", TextOf(window.Pages.Document!), StringComparison.Ordinal);

        // Lo escrito en las páginas llega al código, y el resto no cambia: ni el comentario.
        window.Pages.PlaceCaret(1, string.Empty);
        window.Pages.TypeText("Nuevo. ");
        window.Views.Mode = ViewMode.Preview;
        window.Views.Mode = ViewMode.Edit;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("% nota", window.CodePane.Text, StringComparison.Ordinal);
        Assert.Contains("Nuevo. Primer", window.CodePane.Text, StringComparison.Ordinal);
        Assert.Null(window.Pages.Parent);
        window.Close();
    });

    [Fact]
    public void Tidying_indents_environments_but_not_literal_text() =>
        Assert.Equal(
            "\\begin{document}\nTexto\n\\begin{itemize}\n  \\item Uno\n  \\begin{verbatim}\n   tal  cual\n\\end{verbatim}\n  \\item Dos % \\begin{x}\n\\end{itemize}\n\\end{document}\n",
            MainWindow.Tidy("\\begin{document}\n  Texto\n\\begin{itemize}\n\\item Uno\n\\begin{verbatim}\n   tal  cual\n\\end{verbatim}\n    \\item Dos % \\begin{x}\n\\end{itemize}\n\\end{document}\n"));
}
