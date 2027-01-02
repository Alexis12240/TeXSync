using System.Collections.Immutable;
using TeXSync.App;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;
using Xunit;

namespace TeXSync.Tests;

/// <summary>Proyectos .tsync y versiones: nada de lo que había en un archivo se pierde al guardar encima.</summary>
public sealed class ProjectFileTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("texsync-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string At(string name) => Path.Combine(_folder, name);

    private static Document Word(params string[] texts) =>
        DocxFile.New(PageSetup.Default, "es-ES") is var document ? document with { Blocks = [.. texts.Select(t => new Paragraph(null, [new TextRun(t)]))] } : throw new InvalidOperationException();

    private static string Text(Document document) => string.Join('\n', document.Blocks.Select(b => b.PlainText));

    [Fact]
    public void A_project_carries_its_document_its_images_and_its_versions_when_it_moves() => Headless.Run(() =>
    {
        // Un .tex con una imagen de su carpeta, guardado como proyecto y llevado a otro sitio.
        Directory.CreateDirectory(At("origen"));
        File.WriteAllBytes(At("origen/foto.png"), Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        File.WriteAllText(At("origen/a.tex"), "\\documentclass{article}\n\\usepackage{graphicx}\n\\begin{document}\nUno\n\n\\includegraphics{foto}\n\\end{document}\n");
        using (var file = ProjectFile.New(At("a.tsync")))
        {
            file.Save(LatexFile.Load(At("origen/a.tex")), [new SideComment("1", "Ana", "2026-12-24T10:00:00Z", "Uno", "¿Seguro?")], "Ana", "Primera", marked: true);
        }

        Directory.Delete(At("origen"), recursive: true);
        Directory.CreateDirectory(At("otra"));
        File.Move(At("a.tsync"), At("otra/b.tsync"));

        using var opened = ProjectFile.Open(At("otra/b.tsync"));
        var document = opened.Load();
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(opened.DocumentPath)!, "foto.png")));
        Assert.Equal("¿Seguro?", Assert.Single(opened.Index.Comments).Text);
        opened.Save(LatexCode.Apply(document, LatexCode.Of(document).Replace("Uno", "Dos", StringComparison.Ordinal), opened.DocumentPath)!, [], "Ana");
        Assert.Equal(["Tus cambios", "Primera"], opened.Index.Versions.Select(v => v.Name));
        Assert.Contains("Uno", Text(opened.Load(opened.Index.Versions[1])), StringComparison.Ordinal);
        Assert.Contains("Dos", Text(DocumentFile.Load(At("otra/b.tsync"))), StringComparison.Ordinal);
    });

    [Fact]
    public void A_file_from_another_program_is_kept_whole_before_writing_over_it() => Headless.Run(() =>
    {
        var path = At("informe.docx");
        DocumentFile.Save(Word("Original"), path);
        var parts = Parts(path);
        using var file = ProjectFile.Open(path);
        file.Load();
        file.Save(Word("Cambiado"), [], "Ana", automatic: true);
        file.Save(Word("Cambiado otra vez"), [], "Ana", automatic: true);

        // Lo guardado seguido es una sola versión; el original, otra, byte por byte.
        Assert.Equal([SavedVersion.Own, SavedVersion.Opened], file.Index.Versions.Select(v => v.Name));
        Assert.Equal("Original", Text(file.Load(file.Index.Versions[1])).Trim());
        Assert.Equal(parts, file.Index.Versions[1].Parts.Select(p => (p.Name.Split("!/")[1], p.Hash)).ToHashSet());
        Assert.Equal("Cambiado otra vez", Text(DocumentFile.Load(path)).Trim());

        // Al cambiarle el nombre, sus versiones van con él.
        file.Move(At("otro.docx"));
        using var moved = ProjectFile.Open(At("otro.docx"));
        Assert.Equal(2, moved.Index.Versions.Length);

        static HashSet<(string, string)> Parts(string path)
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(path);
            return [.. zip.Entries.Select(e =>
            {
                using var stream = e.Open();
                return (e.FullName, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)));
            })];
        }
    });

    [Fact]
    public void A_project_cannot_write_outside_its_folder()
    {
        using (var zip = System.IO.Compression.ZipFile.Open(At("malo.tsync"), System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var index = new StreamWriter(zip.CreateEntry("proyecto.json").Open()))
            {
                index.Write("""{"format":1,"document":"documento.docx","versions":[],"comments":[]}""");
            }

            using var bad = new StreamWriter(zip.CreateEntry("documento/../../fuera.txt").Open());
            bad.Write("x");
        }

        Assert.Throws<InvalidDataException>(() => ProjectFile.Open(At("malo.tsync")));
    }

    [Fact]
    public void Changes_between_versions_are_marked_word_by_word()
    {
        var before = Word("Uno dos tres", "Se queda", "Se quita entero");
        var changes = Comparison.Changes(before, Word("Uno cuatro tres", "Se queda", "Nuevo"))!;
        var first = (Paragraph)changes.Blocks[0];
        Assert.Equal([("Uno ", null), ("dos", Wrapper.Deletion), ("cuatro", Wrapper.Insertion), (" tres", null)], first.Inlines.Select(i => (i.PlainText, i.Wrapper?.Kind)));
        Assert.Equal(4, changes.Blocks.Length);
        Assert.Null(Comparison.Changes(before, before));
    }

    [Fact]
    public void A_file_deleted_from_a_project_can_be_recovered_from_its_history() => Headless.Run(() =>
    {
        File.WriteAllText(At("datos.csv"), "a,b");
        using var file = ProjectFile.New(At("a.tsync"));
        file.Save(Word("Uno"), [], "Ana");
        var document = file.Load();
        file.AddFile(At("datos.csv"));
        file.RenameFile("datos.csv", "medidas.csv");
        Assert.Equal("a,b", File.ReadAllText(Path.Combine(file.Home, "medidas.csv")));
        file.DeleteFile(document, "medidas.csv", "Ana");
        Assert.False(File.Exists(Path.Combine(file.Home, "medidas.csv")));
        Assert.Contains(file.Index.Versions, v => v.Parts.Any(p => p.Name.EndsWith("medidas.csv", StringComparison.Ordinal)));
    });

    [Fact]
    public void A_damaged_history_does_not_stop_saving_and_a_copy_of_it_is_kept() => InOwnHistory(() =>
    {
        var path = At("informe.docx");
        DocumentFile.Save(Word("Original"), path);
        using (var file = ProjectFile.Open(path))
        {
            file.Save(Word("Uno"), [], "Ana");
        }

        byte[] damaged = [1, 2, 3];
        File.WriteAllBytes(Assert.Single(Directory.GetFiles(ProjectFile.HistoryFolder)), damaged);
        using var again = ProjectFile.Open(path);
        again.Save(Word("Dos"), [], "Ana", automatic: true);
        again.Save(Word("Tres"), [], "Ana", automatic: true);

        Assert.Equal("Tres", Text(DocumentFile.Load(path)).Trim());
        Assert.Equal("Uno", Text(again.Load(again.Index.Versions[^1])).Trim());
        Assert.Equal(damaged, File.ReadAllBytes(Assert.Single(Directory.GetFiles(Path.Combine(ProjectFile.HistoryFolder, "Dañados")))));
    });

    [Fact]
    public void A_project_damaged_while_it_is_open_is_saved_again() => InOwnHistory(() =>
    {
        using var file = ProjectFile.New(At("a.tsync"));
        file.Save(Word("Uno"), [], "Ana", "Primera", marked: true);
        File.WriteAllBytes(At("a.tsync"), [1, 2, 3]);
        file.Save(Word("Dos"), [], "Ana");
        Assert.Equal("Dos", Text(DocumentFile.Load(At("a.tsync"))).Trim());
    });

    [Fact]
    public void Saving_a_copy_over_the_first_file_does_not_repeat_its_versions() => InOwnHistory(() =>
    {
        using var first = ProjectFile.New(At("a.tsync"));
        first.Save(Word("Uno"), [], "Ana", "Primera", marked: true);
        using var copy = ProjectFile.New(At("b.tsync"), first);
        copy.Save(Word("Dos"), [], "Ana", "Segunda", marked: true);

        // Sobre el primero, que ya tenía una de las dos.
        using var target = ProjectFile.Open(At("a.tsync"));
        using var back = ProjectFile.New(At("c.docx"), copy);
        back.Save(Word("Tres"), [], "Ana");
        using var over = ProjectFile.New(At("c.docx"), back);
        Assert.Equal(over.Index.Versions.Length, over.Index.Versions.Select(v => v.Id).Distinct().Count());
    });

    [Fact]
    public void A_save_that_fails_leaves_the_file_as_it_was_and_nothing_beside_it()
    {
        File.WriteAllText(At("a.docx"), "antes");
        Assert.Throws<InvalidOperationException>(() => SafeFile.Write(At("a.docx"), stream =>
        {
            stream.WriteByte(1);
            throw new InvalidOperationException();
        }));
        Assert.Equal("antes", File.ReadAllText(Assert.Single(Directory.GetFiles(_folder))));
    }

    [Fact]
    public void What_was_written_in_a_file_beside_the_document_is_saved_when_the_window_closes() => InOwnHistory(() =>
    {
        DocumentFile.Save(Word("Uno"), At("a.docx"));
        File.WriteAllText(At("notas.txt"), "antes");
        var window = new MainWindow();
        window.Show();
        window.Show(DocumentFile.Load(At("a.docx")), At("a.docx"));
        window.OpenEntry(new FileEntry(FileKind.Text, "notas.txt", "notas.txt", At("notas.txt"), 5, 0, null));
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            return window.FileViewHost.Child is CodeEditor;
        }, TimeSpan.FromSeconds(10)));
        ((CodeEditor)window.FileViewHost.Child!).Replace(0, 5, "después");
        window.Close();
        Assert.Equal("después", File.ReadAllText(At("notas.txt")));
        Assert.False(window.IsVisible);
    });

    private void InOwnHistory(Action test) => Headless.Run(() =>
    {
        var before = ProjectFile.HistoryFolder;
        ProjectFile.HistoryFolder = Directory.CreateDirectory(At("historial")).FullName;
        try
        {
            test();
        }
        finally
        {
            ProjectFile.HistoryFolder = before;
        }
    });
}
