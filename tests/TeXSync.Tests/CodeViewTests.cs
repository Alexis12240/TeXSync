using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using Avalonia.Headless;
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
    public void A_search_in_the_code_follows_what_is_written_in_the_pages_and_the_view() => Headless.Run(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.Show(Read(Source), null, "Prueba.tex");
        Dispatcher.UIThread.RunJobs();
        window.CodePane.Focus();
        window.FindButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        window.SearchBox.Text = "párrafo";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("2 resultados", window.SearchStatus.Text);

        // Desde las páginas se borra el final, donde estaba lo encontrado.
        window.Pages.Focus();
        window.Pages.SelectAll();
        window.KeyTextInput("Un párrafo");
        Until(() => !window.CodePane.Text.Contains("Segundo", StringComparison.Ordinal));
        Assert.Equal("1 resultado", window.SearchStatus.Text);
        window.ReplaceBox.Text = "texto";
        window.ReplaceAllButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        Assert.Contains("Un texto", window.CodePane.Text, StringComparison.Ordinal);
        Until(() => window.Pages.Document!.PlainText.Contains("Un texto", StringComparison.Ordinal));

        window.SearchBox.Text = "texto";
        Dispatcher.UIThread.RunJobs();
        window.Views.Mode = ViewMode.Preview;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 resultado", window.SearchStatus.Text);
        window.CloseWithoutAsking();
    });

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
    public void The_pages_follow_the_code_on_their_own_and_what_LaTeX_writes_is_not_kept() => Headless.Run(() =>
    {
        var window = new MainWindow();
        window.Show();
        window.Show(Read(Source.Replace("\\section", "\\tableofcontents\n\\section", StringComparison.Ordinal)), null, "Prueba.tex");
        var pages = window.Pages;
        window.CodePane.Replace(window.CodePane.Text.IndexOf("Segundo", StringComparison.Ordinal), 7, "Tercer");
        Until(() => TextOf(pages.Document!).Contains("Tercer párrafo.", StringComparison.Ordinal));
        pages.Undo();
        Assert.Contains("Segundo párrafo.", TextOf(pages.Document!), StringComparison.Ordinal);
        Until(() => window.CodePane.Text.Contains("Segundo", StringComparison.Ordinal));

        // El título del índice no está en el código: se avisa de que no se guarda.
        var code = window.CodePane.Text;
        pages.Focus();
        pages.PlaceCaret(0, string.Empty);
        pages.TypeText("x");
        Until(() => window.Status.Text!.Contains("no se guarda", StringComparison.Ordinal));
        Assert.Equal(code, window.CodePane.Text);
        window.CloseWithoutAsking();
    });

    [Fact]
    public void The_contents_of_a_presentation_have_no_title_of_their_own()
    {
        const string Slides = "\\documentclass{beamer}\n\\begin{document}\n\\begin{frame}{Contenido}\n\\tableofcontents\n\\end{frame}\n\\begin{frame}{Uno}\nTexto.\n\\end{frame}\n\\end{document}\n";
        var document = Read(Slides);
        Assert.DoesNotContain(document.Blocks, b => b.PlainText is "Índice" or "Contents");
        Assert.Equal(Slides, LatexCode.Of(document));
        Assert.Contains("\\tableofcontents", LatexCode.Of(document with { Source = null }), StringComparison.Ordinal);
    }

    private static void Until(Func<bool> done)
    {
        for (var watch = Stopwatch.StartNew(); !done() && watch.Elapsed < TimeSpan.FromSeconds(20);)
        {
            var frame = new DispatcherFrame();
            _ = Task.Delay(20).ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }

        Assert.True(done());
    }

    [Fact]
    public void Tidying_indents_environments_but_not_literal_text() =>
        Assert.Equal(
            "\\begin{document}\nTexto\n\\begin{itemize}\n  \\item Uno\n  \\begin{verbatim}\n   tal  cual\n\\end{verbatim}\n  \\item Dos % \\begin{x}\n\\end{itemize}\n\\end{document}\n",
            MainWindow.Tidy("\\begin{document}\n  Texto\n\\begin{itemize}\n\\item Uno\n\\begin{verbatim}\n   tal  cual\n\\end{verbatim}\n    \\item Dos % \\begin{x}\n\\end{itemize}\n\\end{document}\n"));

    [Fact]
    public void The_outline_counts_sections_and_environments()
    {
        var outline = CodeOutline.Of("\\begin{document}\n\\section{Uno [a]} x\n\\begin{itemize}\n    \\item % \\begin{no}\n\\end{itemize}\n\\subsection{Dos}\n\\begin{verbatim}\n\\section{no}\n\\end{verbatim}\n\\section{Tres}\n\\end{document}");
        Assert.Equal([0, 1, 2, 2, 2, 2, 3, 3, 3, 1, 0], outline.Depths);
        Assert.Equal([0, 1, 1, 1, 2, 2, 0], outline.Marks.All.Select(m => m.Level));
        Assert.Equal("\\section{Uno [a]}".Length, outline.Marks.All[0].Length);
        Assert.Equal(4, outline.IndentUnit);
    }

    /// <summary>Todos los presets se leen, también lo que cambió en una comparación y un color propio que no se vería.</summary>
    [Fact]
    public void Every_code_preset_is_readable() => Headless.Run(() =>
    {
        foreach (var theme in CodeColors.All)
        {
            var colors = Enumerable.Range(0, CodeColors.Levels).Select(i => CodeColors.Level(i, theme)).Append(CodeColors.Part(0, theme)).Append(CodeColors.Part(1, theme));
            Assert.All(colors, c => Assert.True(CodeColors.Contrast(c, theme.Ground) >= 4.5, $"{theme.Name}: {c}"));
            foreach (var ground in new[] { theme.Added, theme.Removed })
            {
                Assert.True(CodeColors.Contrast(theme.Ink, ground) >= 4, $"{theme.Name}: {ground}");
            }

            Assert.NotEqual(theme.Ground, CodeColors.Readable(theme.Ground, theme));
        }
    });

    [Fact]
    public void A_comparison_of_code_marks_what_changed_inside_a_line()
    {
        var lines = TeXSync.Model.Comparison.Lines("uno\nllega en 51 segundos\ntres", "uno\nllega en 42 segundos\ntres\ncuatro");
        Assert.Equal([0, -1, 1, 0, 1], lines.Select(l => l.Kind));
        Assert.Equal((9, 2), Assert.Single(lines[1].Changed));
        Assert.Equal((9, 2), Assert.Single(lines[2].Changed));
    }
}
