using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using TeXSync.Rendering;
using TeXSync.Tex;

namespace TeXSync.Tests;

/// <summary>El PDF de LaTeX mientras se escribe (ADR-0043). Las que compilan se saltan si no hay LaTeX.</summary>
public sealed partial class LivePdfTests
{
    private const string Start = "\\documentclass{article}\n\\usepackage{graphicx}\n\\newcommand{\\saludo}{Hola}\n\\begin{document}\n\\tableofcontents\n\\section{Uno}\\label{uno}\n\\saludo, parte \\ref{dos}.\n\\includegraphics[width=5cm]{foto.png}\n";
    private const string End = "\n\\section{Dos}\\label{dos}\nFin.\n\\end{document}\n";

    /// <summary>Lo rápido solo se ve mientras se escribe: lo que queda es lo que hace LaTeX por sí solo, byte por byte.</summary>
    [Fact]
    public async Task What_is_left_at_the_end_is_what_LaTeX_makes_on_its_own()
    {
        Skip();
        var token = TestContext.Current.CancellationToken;
        var folder = Folder();
        try
        {
            using var compiler = TexCompiler.Create();
            await compiler.CompileAsync(new(Start + "Antes." + End, [], folder), token: token);
            var quick = await compiler.GlanceAsync(new(Start + "Texto nuevo.\n\\section{Otra}" + End, [], folder), token);
            Assert.False(quick.Settled);
            Assert.Contains("Texto nuevo.", Text(quick.Pdf!), StringComparison.Ordinal);

            var wrong = await compiler.GlanceAsync(new(Start + "\\nada" + End, [], folder), token);
            Assert.Contains(wrong.Issues, i => i is { IsError: true, Line: 9, Near: "\\nada", File: null });

            var last = await compiler.CompileAsync(new(Start + "Texto nuevo.\n\\section{Otra}" + End, [], folder), token: token);
            Assert.Empty(last.Issues);
            Assert.Contains("parte 3.", Text(last.Pdf!), StringComparison.Ordinal);
            using var alone = TexCompiler.Create();
            var reference = await alone.CompileAsync(new(Start + "Texto nuevo.\n\\section{Otra}" + End, [], folder), token: token);
            Assert.Equal(Undated(reference.Pdf!), Undated(last.Pdf!));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Se ve el PDF de la carpeta mientras sale el primero y, después, el mismo sitio con lo que se va escribiendo.</summary>
    [Fact]
    public void The_pdf_beside_starts_with_the_one_in_the_folder_and_follows_what_is_written() => Headless.Run(() =>
    {
        Skip();
        var folder = Folder();
        try
        {
            var path = Path.Combine(folder, "main.tex");
            File.WriteAllText(path, Start + "Antes." + End);
            WritePdf(Path.Combine(folder, "main.pdf"));
            var window = new MainWindow { Width = 1280, Height = 800 };
            window.Show();
            window = window.OpenFile(path)!;
            window.ChooseSide(MainWindow.SideKind.TexPdf);
            Until(() => Beside(window) is not null);
            var view = Beside(window)!;
            Until(() => view.Outline().Count == 0 && TextOf(view).Contains("Antes.", StringComparison.Ordinal));

            window.CodePane.InsertBlock("Escrito ahora.|");
            Until(() => TextOf(view).Contains("Escrito ahora.", StringComparison.Ordinal));
            Assert.Same(view, Beside(window));
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public void A_new_version_of_a_pdf_keeps_the_place_and_the_zoom() => Headless.Run(() =>
    {
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        try
        {
            var (one, two) = (Path.Combine(folder, "1.pdf"), Path.Combine(folder, "2.pdf"));
            WritePdf(one, 5);
            WritePdf(two, 6);
            using var view = PdfView.Open(File.ReadAllBytes(one), out _, readOnly: true)!;
            var window = new Window { Width = 700, Height = 600, Content = view };
            window.Show();
            Dispatcher.UIThread.RunJobs(); // Al salir se ajusta sola al sitio.
            view.Zoom = 1.3;
            view.GoToPage(3);
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            var place = scroll.Offset;

            var renewed = view.RenewAsync(File.ReadAllBytes(two));
            Until(() => renewed.IsCompleted);
            Assert.True(renewed.Result);
            Assert.Equal((6, 3, 1.3, place), (view.PageCount, view.ShownPage, view.Zoom, scroll.Offset));

            renewed = view.RenewAsync("nada"u8.ToArray());
            Until(() => renewed.IsCompleted);
            Assert.False(renewed.Result);
            Assert.Equal(6, view.PageCount);
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    /// <summary>Dos clics sobre un PDF del panel Archivos lo abren entero al lado, en su pestaña, pase lo que pase entre uno y otro.</summary>
    /// <param name="others">Con muchos, la fila queda abajo y el primer clic la tapa con su ficha.</param>
    /// <param name="changes">La carpeta cambia mientras se pulsa: la lista se rehace y el botón se suelta sobre otra fila.</param>
    [Theory]
    [InlineData(12, false)]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(12, true)]
    public void A_pdf_of_the_folder_opens_beside_with_two_clicks(int others, bool changes) => Headless.Run(() =>
    {
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        var files = Settings.Files;
        try
        {
            var path = Path.Combine(folder, "main.tex");
            File.WriteAllText(path, "\\documentclass{article}\n\\begin{document}\nHola.\n\\end{document}\n");
            WritePdf(Path.Combine(folder, "main.pdf"), 3);
            for (var i = 0; i < others; i++)
            {
                File.WriteAllText(Path.Combine(folder, $"a{i}.bib"), string.Empty);
            }

            Settings.Files = true;
            var window = new MainWindow { Width = 1400, Height = 800 };
            window.Show();
            window = window.OpenFile(path)!;
            Button? Row() => window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b)?.StartsWith("main.pdf", StringComparison.Ordinal) == true && b.IsEffectivelyVisible);
            Until(() => Row() is not null);
            var name = Row()!.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == "main.pdf");
            var at = default(Point);
            Until(() => window.InputHitTest(at = name.TranslatePoint(new Point(0.5, name.Bounds.Height / 2), window) ?? default) is Visual hit && Row()!.IsVisualAncestorOf(hit)); // Ya dibujada: nadie pulsa lo que no ve.
            Headless.Click(window, at, 1000, () =>
            {
                if (changes)
                {
                    var other = Path.Combine(folder, "z.bib");
                    File.WriteAllText(other, string.Empty);
                    window.AddFiles([other]);
                }
            });
            Headless.Click(window, at, 1300);
            Until(() => window.SideHost.Child is PdfView { ReadOnly: true, PageCount: 3 } && window.Views.Mode == ViewMode.Split);
            window.Close();
        }
        finally
        {
            Settings.Files = files;
            Directory.Delete(folder, recursive: true);
        }
    });

    private static PdfView? Beside(MainWindow window) => window.SideHost.GetVisualDescendants().OfType<PdfView>().FirstOrDefault();

    private static string TextOf(PdfView view)
    {
        view.SelectPage();
        return view.SelectedText;
    }

    private static string Text(byte[] pdf)
    {
        using var file = TeXSync.Pdfium.PdfEditor.Open(pdf, out _)!;
        return string.Concat(Enumerable.Range(0, file.PageCount).SelectMany(p => file.Letters(p)).Select(l => l.Text)).ReplaceLineEndings(" ");
    }

    /// <summary>El archivo sin lo que cambia cada vez: la fecha y el identificador que sale de ella.</summary>
    private static string Undated(byte[] pdf) => Dates().Replace(Encoding.Latin1.GetString(pdf), string.Empty);

    [GeneratedRegex(@"/(?:Creation|Mod)Date \([^)]*\)|/ID \[[^\]]*\]")]
    private static partial Regex Dates();

    /// <summary>Una carpeta con una imagen con transparencia, de las que LaTeX vuelve a comprimir.</summary>
    private static string Folder()
    {
        var folder = Directory.CreateTempSubdirectory("texsync-").FullName;
        using var bitmap = new SKBitmap(40, 20, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        bitmap.Erase(new SKColor(200, 40, 40, 128));
        using var file = File.Create(Path.Combine(folder, "foto.png"));
        bitmap.Encode(file, SKEncodedImageFormat.Png, 100);
        return folder;
    }

    private static void WritePdf(string path, int pages = 1)
    {
        var document = DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [.. Enumerable.Range(1, pages).Select(p => new Paragraph(null, [new TextRun($"Hoja {p}", new RunFormat())]) { Format = new ParagraphFormat { PageBreakBefore = p > 1 } })] };
        using var output = File.Create(path);
        var export = PdfExport.WriteAsync(document, output);
        Until(() => export.IsCompleted);
    }

    /// <summary>Con el bucle de mensajes de verdad: aquí mandan los relojes de la ventana, y <c>RunJobs</c> no siempre los atiende.</summary>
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

    private static void Skip()
    {
        if (TexEngine.Find("pdflatex") is null)
        {
            Assert.Skip("No hay LaTeX instalado.");
        }
    }
}
