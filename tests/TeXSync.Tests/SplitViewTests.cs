using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Formats.Pptx;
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
        window.ChooseSide(MainWindow.SideKind.Code);
        Until(() => window.CodePane.TopOffset > 0);
        Assert.Contains("Párrafo 121", window.CodePane.Text[window.CodePane.TopOffset..][..200], StringComparison.Ordinal);
        Assert.Equal(120, window.Pages.TopBlock);

        window.ChooseSide(MainWindow.SideKind.Apart);
        Until(() => window.SideHost.Child is DocumentView { TopBlock: 120 });
        Assert.Equal(120, window.Pages.TopBlock);

        // Las diapositivas llegan después de convertirlas, y son más anchas que la hoja.
        window.ChooseSide(MainWindow.SideKind.Converted);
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

    /// <summary>Con el puntero de verdad: un clic cambia de vista, arrastrar divide la pantalla poco a poco y un borde cierra un lado.</summary>
    [Fact]
    public void The_place_of_a_sheet_follows_its_zoom() => Headless.Run(() =>
    {
        var view = new DocumentView { Document = DocxFile.New(PageSetup.Default, "es-ES") };
        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var (page, before) = view.SheetInView!.Value;
        view.Zoom = 0.5;
        Dispatcher.UIThread.RunJobs();
        var after = view.PlaceOf(page)!.Value;
        Assert.Equal(before.Width / 2, after.Width, 1.0);
        Assert.Equal(before.Center.X, after.Center.X, 1.0);
        Assert.Null(view.PlaceOf(page + 1));
        window.Close();
    });

    /// <summary>Con Windows a otra escala, la foto de lo que se va mide lo mismo que lo que se cerró y se ve entera.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public void What_leaves_looks_as_it_did_at_any_scale(double scale) => Headless.Run(() =>
    {
        var half = new Avalonia.Controls.Border { Width = 100, Margin = new Thickness(40, 20), HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Red };
        var sheet = new Avalonia.Controls.Border { BoxShadow = BoxShadows.Parse("0 2 8 0 #40000000"), Child = half }; // Como las hojas y las tarjetas del inicio.
        var pane = new Avalonia.Controls.Border { Width = 200, Height = 120, Background = Brushes.Blue, Child = sheet, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        var main = new MainWindow { Width = Wide, Height = 800 };
        var desk = new Panel { Children = { pane } };
        var window = new Window { Width = 400, Height = 300, Content = desk };
        main.Show();
        main.SetRenderScaling(scale);
        window.Show();
        window.SetRenderScaling(scale);
        Dispatcher.UIThread.RunJobs();
        var before = Reds();
        desk.Children.Add(main.Photo(pane)!);
        desk.Children.Remove(pane);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(((int)(40 * scale), (int)(140 * scale) - 1), before);
        Assert.Equal(before, Reds());
        window.Close();
        main.Close();

        // De dónde a dónde va lo rojo, en un renglón por la mitad.
        (int First, int Last) Reds()
        {
            using var frame = window.CaptureRenderedFrame()!;
            using var pixels = frame.Lock();
            var row = new int[pixels.Size.Width];
            System.Runtime.InteropServices.Marshal.Copy(pixels.Address + (pixels.RowBytes * (int)(60 * scale)), row, 0, row.Length);
            var red = row[(int)(90 * scale)];
            return (Array.IndexOf(row, red), Array.LastIndexOf(row, red));
        }
    });

    [Fact]
    public void What_closes_leaves_nothing_behind_even_when_hurried() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = Wide, Height = 800 };
        window.Show();
        window.Show(DocxFile.New(PageSetup.Default, "es-ES"), null, "Prisas.docx");
        window.Views.Mode = ViewMode.Edit;
        Dispatcher.UIThread.RunJobs();
        for (var i = 0; i < 3; i++)
        {
            window.HistoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Views.Mode = ViewMode.Split;
            window.SetRibbon(RibbonMode.Tabs);
            Dispatcher.UIThread.RunJobs();
            window.Views.Mode = ViewMode.Preview;
            window.SetRibbon(RibbonMode.Full);
            window.HistoryButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(window.SideBar.IsVisible); // Lo cerrado está cerrado desde el primer momento: lo que se va es una foto.
            window.Views.Mode = ViewMode.Edit;
            Dispatcher.UIThread.RunJobs();
        }

        Until(() => window.RibbonScale.ZIndex == 5 && !window.Stage.Children.Concat(window.Desk.Children).OfType<Avalonia.Controls.Image>().Any());
        Assert.True(window.WritePane.IsVisible && !window.SidePane.IsVisible);
        window.Close();
    });

    [Fact]
    public void The_switch_and_the_divider_split_the_screen_as_they_move() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = Wide, Height = 800 };
        window.Show();
        window.Show(PptxFile.New("es-ES"), null, "Clase.pptx");
        window.Views.Mode = ViewMode.Edit;
        Draw();

        Point Choice(double at) => window.Views.TranslatePoint(new Point(window.Views.Bounds.Width * (at + 0.5) / 3, 17), window)!.Value;
        void Draw()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }

        void Click(double at)
        {
            window.MouseDown(Choice(at), MouseButton.Left);
            window.MouseUp(Choice(at), MouseButton.Left);
            Draw();
        }

        Click(1);
        Assert.Equal(ViewMode.Split, window.Views.Mode);
        Click(2);
        Assert.Equal(ViewMode.Preview, window.Views.Mode);
        Click(0);
        Assert.Equal(ViewMode.Edit, window.Views.Mode);

        window.MouseDown(Choice(0), MouseButton.Left);
        window.MouseMove(Choice(0.5));
        Draw();
        Assert.Equal(ViewMode.Split, window.Views.Mode);
        Assert.InRange(window.MainHost.Bounds.Width / window.Desk.Bounds.Width, 0.7, 0.78);
        window.MouseMove(Choice(1.2));
        window.MouseUp(Choice(1.2), MouseButton.Left);
        Draw();
        Assert.Equal(ViewMode.Split, window.Views.Mode);
        Assert.InRange(window.MainHost.Bounds.Width / window.Desk.Bounds.Width, 0.45, 0.5);

        var divider = window.DeskSplitter.TranslatePoint(new Point(6, 200), window)!.Value;
        window.MouseDown(divider, MouseButton.Left);
        window.MouseMove(divider.WithX(800));
        window.MouseMove(divider.WithX(Wide - 2));
        window.MouseUp(divider.WithX(Wide - 2), MouseButton.Left);
        Draw();
        Assert.Equal(ViewMode.Edit, window.Views.Mode);
        window.Close();
    });

    [Fact]
    public void A_presentation_shows_one_slide_at_a_time_until_it_is_far() => Headless.Run(() =>
    {
        var view = new DocumentView { OneSlide = true, Document = PptxFile.New("es-ES") };
        for (var i = 0; i < 4; i++)
        {
            view.AddSlide();
        }

        var window = new Window { Width = 1000, Height = 700, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        view.GoToSlide(0);
        view.ZoomToPage();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, view.TopBlock);
        window.MouseWheel(new Point(500, 350), new Vector(0, -1));
        window.MouseWheel(new Point(500, 350), new Vector(0, -0.5));
        window.MouseWheel(new Point(500, 350), new Vector(0, -0.5));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, view.TopBlock);
        Assert.Equal(3, view.ShownPage);
        window.Height = 600;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, view.TopBlock);
        Assert.Equal(0.5, view.Progress, 3);

        view.Zoom = 0.1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, view.TopBlock); // Caben todas.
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

    [Fact]
    public void Speaker_notes_belong_to_the_slide_that_is_shown() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = Wide, Height = 800 };
        window.Show();
        var deck = PptxFile.New("es-ES");
        window.Show(deck.AddSlide(0, deck.SlideLayouts[1]).WithNotes(0, "Primera"), null, "Notas.pptx");
        window.Views.Mode = ViewMode.Edit;
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.NotesPane.IsVisible);
        Assert.Equal("Primera", window.NotesBox.Text);

        window.Pages.GoToSlide(1);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(string.Empty, window.NotesBox.Text ?? string.Empty);
        window.NotesBox.Text = "Segunda";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Primera", "Segunda"], Enumerable.Range(0, 2).Select(window.Pages.Document!.NotesOf));

        window.Pages.Undo();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(["Primera", ""], Enumerable.Range(0, 2).Select(window.Pages.Document!.NotesOf));
        Assert.Equal(string.Empty, window.NotesBox.Text ?? string.Empty);

        // En la vista previa no hay notas y la diapositiva se ve entera.
        window.Views.Mode = ViewMode.Preview;
        Until(() => window.SideHost.Child is DocumentView { Document: { } shown } side && side.Zoom != window.Pages.Zoom
            && shown.PageOf(0).Height.Inches * 96 * side.Zoom <= window.SideHost.Bounds.Height);
        Assert.False(window.NotesBox.IsEffectivelyVisible);
        window.Close();
    });

    /// <summary>El PDF que se consulta se ve como es, y la vista previa sigue siendo la del documento abierto.</summary>
    [Fact]
    public void Another_file_is_seen_beside_and_the_preview_stays_with_this_one() => Headless.Run(() =>
    {
        var folder = Directory.CreateTempSubdirectory("texsync-lado-");
        try
        {
            var path = Path.Combine(folder.FullName, "Otro.pdf");
            using (var output = File.Create(path))
            {
                var export = PdfExport.WriteAsync(DocxFile.New(PageSetup.Default, "es-ES"), output);
                Until(() => export.IsCompleted);
            }

            var window = new MainWindow { Width = Wide, Height = 800 };
            window.Show();
            window.Show(PptxFile.New("es-ES"), null, "Clase.pptx");
            window.Views.Mode = ViewMode.Split;
            Until(() => window.SideHost.Child is DocumentView { AsPrinted: true } own && ReferenceEquals(own.Document, window.Pages.Document));

            window.ChooseSide(path);
            Until(() => window.SideHost.Child is PdfView { ReadOnly: true, PageCount: 1 });
            window.Views.Mode = ViewMode.Preview;
            Until(() => window.SideHost.Child is DocumentView own && ReferenceEquals(own.Document, window.Pages.Document));

            // Junto a un PDF también cabe otro archivo.
            window.ShowPdf(PdfView.Open(File.ReadAllBytes(path), out _)!, path, "Otro.pdf");
            window.ChooseSide(path);
            Until(() => window.SideHost.Child is PdfView && window.Views.Mode == ViewMode.Split && window.PdfPages!.IsEffectivelyVisible);
            window.Close();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    /// <summary>De cada pestaña del lado se trae lo seleccionado con su formato, a las páginas o al código, y se deshace.</summary>
    [Fact]
    public void What_is_selected_beside_comes_with_its_format() => Headless.Run(() =>
    {
        var folder = Directory.CreateTempSubdirectory("texsync-traer-");
        try
        {
            string Save(string name, string text)
            {
                var path = Path.Combine(folder.FullName, name);
                DocxFile.Save(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [new Paragraph(null, [new TextRun(text, new RunFormat { Bold = true })])] }, path);
                return path;
            }

            var window = new MainWindow { Width = Wide, Height = 800 };
            window.Show();
            window.Show(DocxFile.New(PageSetup.Default, "es-ES"), null, "Informe.docx");
            DocumentView Side() => (DocumentView)window.SideHost.Child!;
            void Open(string path, string text)
            {
                window.ChooseSide(path);
                Until(() => window.SideHost.Child is DocumentView { Document: { } shown } && shown.PlainText.Contains(text, StringComparison.Ordinal));
            }

            var (one, two) = (Save("Uno.docx", "mareas"), Save("Dos.docx", "corrientes"));
            Open(one, "mareas");
            Open(two, "corrientes");
            Assert.Equal(3, window.SideTabs.Children.Count);
            Open(one, "mareas");
            Assert.Equal(3, window.SideTabs.Children.Count);

            Side().SelectAll();
            window.Bring();
            Assert.Contains(window.Pages.Document!.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>(), r => r is { Text: "mareas", Format.Bold: true });
            window.Pages.Undo();
            Assert.DoesNotContain("mareas", window.Pages.Document!.PlainText, StringComparison.Ordinal);

            window.Show(LatexFile.Load("\\documentclass{article}\n\\begin{document}\nHola.\n\\end{document}\n"u8.ToArray()), null, "Articulo.tex");
            Open(two, "corrientes");
            Side().SelectAll();
            window.Bring();
            Until(() => window.CodePane.Text.Contains("\\textbf{corrientes}", StringComparison.Ordinal));
            window.Close();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    });

    /// <summary>El código de un Word tiene otros bloques, y quien lee no para entre un desplazamiento y el siguiente.</summary>
    [Fact]
    public void The_code_beside_a_word_ends_where_its_pages_do() => Headless.Run(() =>
    {
        var window = new MainWindow { Width = Wide, Height = 800 };
        window.Show();
        window.Show(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [.. Enumerable.Range(1, 200).SelectMany(i => Enumerable.Range(0, i < 60 ? 2 : 1).Select(k => (Block)new Paragraph(null, k == 0 ? [new TextRun($"Párrafo {i}")] : [])))] }, null, "Largo.docx");
        window.Views.Mode = ViewMode.Split;
        window.ChooseSide(MainWindow.SideKind.Code);
        Until(() => window.CodePane.Text.Contains("Párrafo 200", StringComparison.Ordinal));
        for (var watch = Stopwatch.StartNew(); watch.ElapsedMilliseconds < 400; Thread.Sleep(5))
        {
            Dispatcher.UIThread.RunJobs(); // Lo que se coloca al abrir ya no cuenta.
        }

        for (var paragraph = 40; paragraph <= 120; paragraph += 40)
        {
            window.Pages.ShowBlock(paragraph - 1 + Math.Min(paragraph - 1, 59));
            Dispatcher.UIThread.RunJobs();
        }

        Until(() => window.CodePane.TopOffset > 0);
        Assert.Contains("Párrafo 120", window.CodePane.Text[window.CodePane.TopOffset..][..120], StringComparison.Ordinal);
        window.CloseWithoutAsking();
    });

    [Fact]
    public void The_lines_of_a_pdf_come_back_as_paragraphs() => Assert.Equal(
        "Objetivo\nMedir la altura del agua en cada punto.\n1. Preparar el equipo.",
        MainWindow.Paragraphs("Objetivo\r\nMedir la altu-\r\nra del agua\r\nen cada punto.\r\n1. Preparar el equipo."));
}
