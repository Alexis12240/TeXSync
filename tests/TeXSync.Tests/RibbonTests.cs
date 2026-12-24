using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TeXSync.App;

namespace TeXSync.Tests;

/// <summary>La cinta de opciones, en la ventana de verdad y sin pantalla.</summary>
public sealed class RibbonTests
{
    /// <summary>Ningún botón ni rótulo pisa el nombre de su grupo ni se sale del panel.</summary>
    [Fact]
    public void Every_button_fits_above_the_name_of_its_group() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = 3000 };
        window.Show();
        var ribbon = window.FindControl<TabControl>("Ribbon")!;
        List<string> wrong = [];
        foreach (var tab in ribbon.Items.OfType<TabItem>())
        {
            tab.IsVisible = true;
            ribbon.SelectedItem = tab;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var panel = Assert.IsType<Border>(tab.Content);
            foreach (var group in panel.GetVisualDescendants().OfType<DockPanel>().Where(d => d.Classes.Contains("group") && d.IsEffectivelyVisible))
            {
                var name = group.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Classes.Contains("groupName"));
                var limit = name?.TranslatePoint(default, panel)!.Value.Y ?? panel.Bounds.Height;
                foreach (var text in group.GetVisualDescendants().OfType<TextBlock>().Where(t => t != name && t.IsEffectivelyVisible && t.Text is { Length: > 0 } && t.FindAncestorOfType<Button>()?.Classes.Contains("launcher") != true))
                {
                    var top = text.TranslatePoint(default, panel)!.Value.Y;
                    var bottom = top + Math.Max(text.Bounds.Height, text.TextLayout.Height);
                    if (top < -0.5 || bottom > limit + 0.5)
                    {
                        wrong.Add($"{tab.Header} / {name?.Text} / {text.Text!.ReplaceLineEndings(" ")}: {top:0.#}-{bottom:0.#}, límite {limit:0.#}");
                    }
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    });

    /// <summary>Con la ventana en su tamaño de siempre, las flechas llevan a los grupos que no caben y se quitan al llegar.</summary>
    [Fact]
    public void Arrows_reach_the_groups_that_do_not_fit() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var ribbon = window.FindControl<TabControl>("Ribbon")!;
        var find = window.FindControl<Button>("FindButton")!;
        var arrows = ribbon.GetVisualDescendants().OfType<RepeatButton>().Where(b => b.Classes.Contains("ribbonArrow")).ToArray();
        Assert.Equal([false, true], arrows.Select(a => a.IsVisible));
        Assert.True(Right(find) > window.Bounds.Width);

        for (var i = 0; i < 20 && arrows[1].IsVisible; i++)
        {
            arrows[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Equal([true, false], arrows.Select(a => a.IsVisible));
        Assert.True(Right(find) <= window.Bounds.Width);

        window.Width = 3000;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal([false, false], arrows.Select(a => a.IsVisible));

        double Right(Control control) => control.TranslatePoint(new Point(control.Bounds.Width, 0), window)!.Value.X;
    });

    [Fact]
    public void A_file_open_elsewhere_is_explained_in_plain_words()
    {
        var path = Path.GetTempFileName();
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = Assert.ThrowsAny<Exception>(() => File.WriteAllText(path, "x"));
                Assert.Contains("abierto en otro programa", FileErrors.Explain(error, path), StringComparison.Ordinal);
            }

            File.SetAttributes(path, FileAttributes.ReadOnly);
            var denied = Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(path, "x"));
            Assert.Contains("solo lectura", FileErrors.Explain(denied, path), StringComparison.Ordinal);
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }
}
