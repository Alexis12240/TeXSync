using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>La vista dividida: los dos lados se abren por donde se iba leyendo, y sus páginas caben en su lado.</summary>
public sealed class SplitViewTests
{
    private const double Wide = 1280;

    private static void Until(Func<bool> done)
    {
        for (var watch = Stopwatch.StartNew(); !done() && watch.Elapsed < TimeSpan.FromSeconds(20); Thread.Sleep(5))
        {
            Dispatcher.UIThread.RunJobs();
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(done());
    }

    private static void Choose(MainWindow window, string side) =>
        window.SideBox.SelectedItem = window.SideBox.Items.OfType<ComboBoxItem>().Single(i => (string?)i.Content == side);

    [Fact]
    public void Both_sides_open_where_the_reader_was_and_fit_their_side() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = Wide, Height = 800 };
        window.Show();
        window.Show(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [.. Enumerable.Range(1, 200).Select(i => (Block)new Paragraph(null, [new TextRun($"Párrafo {i}")]))] }, null, "Largo.docx");
        window.Views.Mode = ViewMode.Edit;
        Dispatcher.UIThread.RunJobs();
        window.Pages.ShowBlock(120);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(120, window.Pages.TopBlock);

        window.Views.Mode = ViewMode.Split;
        Choose(window, "Código LaTeX");
        Until(() => window.CodePane.TopOffset > 0);
        Assert.Contains("Párrafo 121", window.CodePane.Text[window.CodePane.TopOffset..][..200], StringComparison.Ordinal);
        Assert.Equal(120, window.Pages.TopBlock);

        Choose(window, "Página");
        Until(() => window.SideHost.Child is DocumentView { TopBlock: 120 });
        Assert.Equal(120, window.Pages.TopBlock);

        // Las diapositivas llegan después de convertirlas, y son más anchas que la hoja.
        Choose(window, "Como presentación");
        Until(() => window.SideHost.Child is DocumentView { Document: not null });
        var side = (DocumentView)window.SideHost.Child!;
        void Fits() => Assert.True(Units.Dip(side.Document!.PageOf(0).Width) * side.Zoom <= window.SideHost.Bounds.Width);
        Fits();
        var zoom = side.Zoom;
        window.Width = 1000;
        Until(() => side.Zoom < zoom);
        Fits();

        // El zoom que alguien pone se queda.
        side.Zoom = 1;
        window.Width = Wide;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, side.Zoom);
        window.Close();
    });

    /// <summary>Al abrir, la hoja se ajusta antes de tener sitio y crece después: agrandarla desde el centro la dejaba por el final.</summary>
    [Fact]
    public void Fitting_the_width_keeps_the_beginning_in_sight() => Headless.Run(() =>
    {
        var view = new DocumentView { Document = DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [.. Enumerable.Range(1, 12).Select(i => (Block)new Paragraph(null, [new TextRun($"Párrafo {i}")]))] } };
        var window = new Window { Width = 620, Height = 540, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.Zoom = 0;
        view.ZoomToWidth();
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.Zoom > 0.5);
        Assert.Equal(0, view.TopBlock);
        window.Close();
    });

    /// <summary>LaTeX no entiende un SVG ni un GIF: en el código va una copia que sí sale en las páginas y en el PDF.</summary>
    [Fact]
    public void A_picture_latex_does_not_read_goes_in_as_a_copy_that_it_does()
    {
        var folder = Directory.CreateTempSubdirectory("texsync").FullName;
        try
        {
            var (path, picture) = (Path.Combine(folder, "Uno.tex"), Path.Combine(folder, "logo.svg"));
            File.WriteAllText(path, "\\documentclass{article}\n\\begin{document}\nHola.\n\\end{document}\n");
            File.WriteAllText(picture, "<svg xmlns='http://www.w3.org/2000/svg' width='40' height='20'><rect width='40' height='20'/></svg>");
            Headless.Run(() =>
            {
                var window = new MainWindow();
                window.Show();
                window.Show(DocumentFile.Load(path), path);
                var entry = new FileEntry(FileKind.Image, "logo.svg", "logo.svg", picture, 1, 0, () => File.ReadAllBytes(picture));
                window.InsertEntry(entry);
                window.InsertEntry(entry);
                window.FlushCode();
                Assert.Equal(2, window.Pages.Document!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TeXSync.Model.Image>().Count());
                window.Close();
                Dispatcher.UIThread.RunJobs();
            });
            Assert.Single(Directory.GetFiles(folder, "*.png"));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
