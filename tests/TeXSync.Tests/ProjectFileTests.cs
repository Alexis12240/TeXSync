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
}
