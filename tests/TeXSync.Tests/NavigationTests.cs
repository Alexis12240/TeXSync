using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Latex;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>El índice del documento, la búsqueda que flota y lo que cambia según el lado en el que se trabaja.</summary>
public sealed class NavigationTests
{
    private static readonly string Parts = string.Join("\n\n", Enumerable.Range(1, 12).Select(i => $"\\section{{Parte {i}}}\n\\subsection{{Detalle {i}}}\nTexto.\\newpage"));

    private static MainWindow Open()
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.Show(LatexFile.Load(System.Text.Encoding.UTF8.GetBytes($"\\documentclass{{article}}\n\\begin{{document}}\n\\section*{{Prólogo}}\n\n{Parts}\n\\end{{document}}\n")), null, "Partes.tex");
        window.Views.Mode = ViewMode.Split;
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    [Fact]
    public void Find_opens_the_index_and_the_results_and_a_heading_leads_to_its_page() => Headless.Run(() =>
    {
        var before = Settings.Navigation;
        Settings.Navigation = true;
        var window = Open();
        window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.FindIsland.IsVisible && window.NavigationPane.IsVisible && window.IndexList.IsVisible);
        Assert.Equal(25, window.IndexList.ItemCount); // También el que no lleva número.

        window.IndexList.SelectedIndex = 19;
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(window.Pages.ShownPage, 9, 10);

        window.SearchBox.Text = "Detalle 1";
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.MatchList.IsVisible);
        Assert.Equal((4, "4 resultados"), (window.MatchList.ItemCount, window.SearchStatus.Text));

        // Quien cierra el panel se queda solo con la barra la próxima vez.
        window.CloseNavigationButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(Settings.Navigation);
        Assert.True(window.FindIsland.IsVisible);
        window.Close();
        Settings.Navigation = before;
    });

    [Fact]
    public void The_ribbon_is_the_one_of_the_side_in_use() => Headless.Run(() =>
    {
        var window = Open();
        Assert.True(window.LatexHomeTab.IsVisible, "al abrir");
        window.Pages.Focus();
        Assert.Equal((false, true), (window.LatexHomeTab.IsVisible, window.HomeTab.IsVisible));
        Assert.NotEmpty(window.StyleGallery.Children);
        window.CodePane.FocusText();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((true, false), (window.LatexHomeTab.IsVisible, window.HomeTab.IsVisible));
        window.Close();
    });

    [Fact]
    public void A_double_click_on_a_margin_or_the_ruler_sets_up_the_page() => Headless.Run(() =>
    {
        var asked = 0;
        var view = new DocumentView { Document = LatexFile.Load("\\documentclass{article}\n\\begin{document}\nTexto.\n\\end{document}\n"u8.ToArray()), ShowRuler = true, SetUpPage = () => asked++ };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var tabs = view.CurrentParagraphStyle!.Tabs.Length;
        foreach (var (at, expected) in new[] { (new Point(500, 12), 1), (new Point(130, 400), 2), (new Point(500, 400), 2) })
        {
            for (var i = 0; i < 2; i++)
            {
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
            }

            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expected, asked);
        }

        Assert.Equal(tabs, view.CurrentParagraphStyle!.Tabs.Length); // El primer clic no deja una tabulación.
        window.Close();
    });
}
