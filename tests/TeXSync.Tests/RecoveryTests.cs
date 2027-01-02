using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>
/// La copia de recuperación se escribe en otra carpeta y se vuelve a abrir con la carpeta del archivo original: tiene que
/// dar el mismo documento, con sus figuras, y guardarse en su archivo igual que si no se hubiera cerrado.
/// </summary>
public sealed class RecoveryTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("texsync-recuperacion-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static Document Edit(Document document) =>
        document.InsertText(new TextPosition(BlockPath.Top(document.Blocks.Length - 1), 0), "Cambio sin guardar. ").Document;

    [Fact]
    public void A_latex_copy_reopens_with_its_figures_and_saves_as_the_original()
    {
        File.WriteAllBytes(Path.Combine(_folder, "foto.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        var path = Path.Combine(_folder, "a.tex");
        File.WriteAllText(path, "\\documentclass{article}\n\\begin{document}\nUno.\n\n\\includegraphics[width=2in]{foto}\n\nDos.\n\\end{document}\n");
        var edited = Edit(LatexFile.Load(path));

        using var copy = new MemoryStream();
        LatexFile.Save(edited, copy);
        var recovered = LatexFile.Load(copy.ToArray(), _folder, "a.tex");

        Assert.Equal(edited.Blocks.Select(b => b.PlainText), recovered.Blocks.Select(b => b.PlainText));
        var image = Assert.Single(recovered.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<Image>());
        Assert.NotNull(recovered.Resources.Find(image.ResourceId));

        LatexFile.Save(edited, path);
        var expected = File.ReadAllText(path);
        File.WriteAllText(path, "otra cosa");
        LatexFile.Save(recovered, path);
        Assert.Equal(expected, File.ReadAllText(path));
        Assert.Contains("Cambio sin guardar. Dos.", expected, StringComparison.Ordinal);
    }

    [Fact]
    public void A_word_copy_reopens_the_same()
    {
        var edited = Edit(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [new Paragraph(null, [new TextRun("Hola.", new RunFormat(Bold: true))])] });
        var recovered = Packages.Load(Packages.Save(edited));
        Assert.Equal("Cambio sin guardar. Hola.", recovered.Blocks[0].PlainText);
        Assert.Equal(Packages.Save(edited), Packages.Save(recovered));
    }

    [Fact]
    public void A_copy_that_does_not_open_is_kept_out_of_the_way() => InOwnFolder(() =>
    {
        byte[] damaged = [1, 2, 3, 4, 5];
        LeaveCopy("dañada", ".docx", damaged);

        new MainWindow().RecoverDocuments();

        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Directory.GetFiles(MainWindow.UnopenedFolder, "Tesis*.docx"))));
        Assert.Empty(Directory.GetFiles(MainWindow.RecoveryFolder));
    });

    [Fact]
    public void A_copy_that_closed_the_app_twice_is_not_opened_again() => InOwnFolder(() =>
    {
        LeaveCopy("cierra", ".docx", Hello);
        File.WriteAllText(Path.Combine(MainWindow.RecoveryFolder, "cierra.intentos"), "2");

        var window = new MainWindow();
        window.RecoverDocuments();

        Assert.Null(window.Pages.Document);
        Assert.Single(Directory.GetFiles(MainWindow.UnopenedFolder, "Tesis*.docx"));
    });

    [Fact]
    public void A_recovered_copy_stays_on_disk_while_it_is_not_saved() => InOwnFolder(() =>
    {
        LeaveCopy("buena", ".docx", Hello);

        var window = new MainWindow();
        window.RecoverDocuments();

        Assert.Equal("Hola.", window.Pages.Document?.Blocks[0].PlainText);
        Assert.Equal(Hello, File.ReadAllBytes(Assert.Single(Directory.GetFiles(MainWindow.RecoveryFolder, "*.docx"))));
        CloseLeavesNothing(window);
    });

    [Fact]
    public void After_an_unexpected_error_there_is_a_copy_and_the_app_goes_on_unless_it_never_stops() => InOwnFolder(() =>
    {
        var window = new MainWindow();
        window.Show(Packages.Load(Hello), null, "Tesis.docx");
        window.Pages.TypeText("x");
        var now = DateTime.UtcNow;

        Assert.True(Faults.Survives([window], now));
        Assert.Single(Directory.GetFiles(MainWindow.RecoveryFolder, "*.docx"));
        Assert.True(Faults.Survives([window], now.AddMinutes(1)));
        Assert.False(Enumerable.Range(0, 20).All(_ => Faults.Survives([window], now.AddMinutes(1))));
        CloseLeavesNothing(window);
    });

    [Fact]
    public void A_good_copy_opens_even_if_the_file_it_came_from_is_damaged() => InOwnFolder(() =>
    {
        var original = Path.Combine(Directory.CreateDirectory(Path.Combine(_folder, "original")).FullName, "Tesis.tsync");
        File.WriteAllBytes(original, [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(_folder, "buena.docx"), Hello);
        File.WriteAllText(Path.Combine(_folder, "buena.origen"), original + "\nTesis.tsync");

        var window = new MainWindow();
        window.RecoverDocuments();

        Assert.Equal("Hola.", window.Pages.Document?.Blocks[0].PlainText);
        Assert.False(Directory.Exists(MainWindow.UnopenedFolder));
        Assert.Equal(3, new FileInfo(original).Length);
        window.CloseWithoutAsking();
    });

    [Fact]
    public void Code_not_compiled_yet_is_in_the_copy() => InOwnFolder(() =>
    {
        const string Source = "\\documentclass{article}\n\\begin{document}\nUno.\n\\end{document}\n";
        var window = new MainWindow();
        window.Show();
        window.Show(LatexFile.Load(System.Text.Encoding.UTF8.GetBytes(Source)), null, "Tesis.tex");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.AutoCompileButton.IsChecked = false;
        window.CodePane.Replace(Source.IndexOf("Uno", StringComparison.Ordinal), 3, "Dos");
        window.WriteRecovery();
        Assert.Contains("Dos.", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder, "*.tex"))), StringComparison.Ordinal);
        window.CloseWithoutAsking();
    });

    /// <summary>Mientras la ventana vive tiene abierto su .lock, y Windows no deja borrar la carpeta: al cerrarla no queda nada suyo.</summary>
    private static void CloseLeavesNothing(MainWindow window)
    {
        Assert.Single(Directory.GetFiles(MainWindow.RecoveryFolder, "*.lock"));
        window.CloseWithoutAsking();
        Assert.Empty(Directory.GetFiles(MainWindow.RecoveryFolder));
    }

    private static byte[] Hello { get; } = Packages.Save(DocxFile.New(PageSetup.Default, "es-ES") with { Blocks = [new Paragraph(null, [new TextRun("Hola.")])] });

    private static void LeaveCopy(string id, string extension, byte[] content)
    {
        File.WriteAllBytes(Path.Combine(MainWindow.RecoveryFolder, id + extension), content);
        File.WriteAllText(Path.Combine(MainWindow.RecoveryFolder, id + ".origen"), "\nTesis" + extension);
    }

    private void InOwnFolder(Action test) => Headless.Run(() =>
    {
        var before = MainWindow.RecoveryFolder;
        MainWindow.RecoveryFolder = _folder;
        try
        {
            test();
        }
        finally
        {
            MainWindow.RecoveryFolder = before;
        }
    });
}
