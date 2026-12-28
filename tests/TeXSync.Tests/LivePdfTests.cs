using System.Diagnostics;
using System.Runtime.CompilerServices;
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

    /// <summary>Un antivirus abre lo recién escrito y no lo comparte: se espera a que acabe.</summary>
    [Fact]
    public async Task A_file_another_program_holds_for_a_moment_is_waited_for()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "algo");
            foreach (var act in new Action[] { () => Assert.Equal("algo", TexFiles.ReadText(file)), () => TexFiles.Write(file, "otro") })
            {
                var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                var done = Task.Run(act, TestContext.Current.CancellationToken);
                await Task.Delay(300, TestContext.Current.CancellationToken);
                Assert.False(done.IsCompleted);
                held.Dispose();
                await done;
            }

            Assert.Equal("otro", File.ReadAllText(file));
            Assert.Throws<FileNotFoundException>(() => TexFiles.Read(file + "-nada"));
        }
        finally
        {
            File.Delete(file);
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
    /// <param name="others">Con muchos, la fila queda abajo del todo, a medio ver, y el primer clic la tapa con su ficha.</param>
    /// <param name="changes">La carpeta cambia mientras se pulsa: la lista se rehace y el botón se suelta sobre otra fila.</param>
    [Theory]
    [InlineData(30, false)]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(30, true)]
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
            var at = default(Point);
            ScrollViewer List() => window.FilesBar.GetVisualDescendants().OfType<ScrollViewer>().First();
            string State() => $"fila {Row()?.Bounds.Height} px en {Row()?.TranslatePoint(default, List())}, a la vista {List().Viewport} de {List().Extent} desde {List().Offset}, pulsado {at}, al lado {window.SideHost.Child?.GetType().Name}, vista {window.Views.Mode}, estado «{window.Status.Text}»";
            Until(() => List().Extent.Height > 0, State);
            for (var (half, tries) = (others == 0, 0); !half && tries < 20; tries++)
            {
                // Las filas se crean al llegar a ellas. La mitad de la fila, con las medidas de esta máquina: no depende de sus letras.
                List().Offset = new(0, Row() is { } row ? List().Offset.Y + row.TranslatePoint(new Point(0, row.Bounds.Height / 2), List())!.Value.Y - List().Viewport.Height : List().Extent.Height);
                half = Row() is not null;
                Dispatcher.UIThread.RunJobs();
            }

            // Lo que se ve de la fila, y ya dibujado: nadie pulsa lo que no ve.
            Until(() => Row() is { } row && window.InputHitTest(at = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 4), window) ?? default) is Visual hit && row.IsVisualAncestorOf(hit), State);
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
            Until(() => window.SideHost.Child is PdfView { ReadOnly: true, PageCount: 3 } && window.Views.Mode == ViewMode.Split, State);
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
    /// <param name="state">Cómo está todo, para saber por qué no llegó.</param>
    /// <param name="step">Lo que se esperaba, tal como está escrito.</param>
    private static void Until(Func<bool> done, Func<string>? state = null, [CallerArgumentExpression(nameof(done))] string step = "")
    {
        for (var watch = Stopwatch.StartNew(); !done() && watch.Elapsed < TimeSpan.FromSeconds(20);)
        {
            var frame = new DispatcherFrame();
            _ = Task.Delay(20).ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.UIThread.PushFrame(frame);
        }

        Assert.True(done(), $"No llegó a cumplirse: {step}. {state?.Invoke()}");
    }

    private static void Skip()
    {
        if (TexEngine.Find("pdflatex") is null)
        {
            Assert.Skip("No hay LaTeX instalado.");
        }
    }
}
