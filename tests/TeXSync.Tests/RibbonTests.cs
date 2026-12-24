using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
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

    /// <summary>En una ventana estrecha los grupos de la derecha se recogen en su botón, y vuelven al ensancharla.</summary>
    [Fact]
    public void Groups_that_do_not_fit_fold_into_a_button() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = 900 };
        window.Show();
        window.SetRibbon(RibbonMode.Full, remember: false);
        window.ShowScreen(window.Main);
        Settle();
        var folded = window.Ribbon.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("folded")).ToList();
        Assert.Contains(folded, b => (b.Flyout as Flyout)?.Content is Border { Child: { } group } && group.IsLogicalAncestorOf(window.FindButton));
        Assert.All(folded, b => Assert.True(b.TranslatePoint(new Point(b.Bounds.Width, 0), window)!.Value.X <= window.Bounds.Width));

        window.Width = 3000;
        Settle();
        Assert.True(window.FindButton.IsEffectivelyVisible);
        window.Close();

        void Settle()
        {
            for (var i = 0; i < 3; i++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        }
    });

    [Fact]
    public void A_collapsed_ribbon_leaves_its_room_to_the_document() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = 1280, Height = 800 };
        window.Show();
        window.ShowScreen(window.Main);
        var heights = new[] { RibbonMode.Full, RibbonMode.Line, RibbonMode.Tabs, RibbonMode.Hidden }.Select(mode =>
        {
            window.SetRibbon(mode, remember: false);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            return window.Desk.Bounds.Height;
        }).ToArray();
        Assert.Equal(heights.Order(), heights);
        Assert.Equal(4, heights.Distinct().Count());
        window.Close();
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
