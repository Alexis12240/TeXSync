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
}
