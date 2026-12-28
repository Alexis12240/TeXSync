using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Editar un párrafo de un <c>.tex</c> no se lleva nada de lo demás, aunque TeXSync no lo entienda del todo.</summary>
public sealed class LatexKeepTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("texsync-tex-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("\\title{Uno}\\author{Ana}\\date{Hoy}\n\\begin{document}\n\\maketitle\nTexto.\n\n\\title{Dos}\n\\maketitle\n\nFinal.\n\\end{document}\n")]
    [InlineData("\\title{Uno}\n\\begin{document}\n\\maketitle\n\\maketitle\n\nFinal.\n\\end{document}\n")]
    [InlineData("\\usepackage{imakeidx}\n\\begin{document}\nTexto.\n\n\\printindex\n\\printindex[personas]\n\nFinal.\n\\end{document}\n")]
    [InlineData("\\usepackage{imakeidx}\n\\begin{document}\nTexto\\index{a}.\n\n\\printindex\n\n\\printindex[personas]\n\n\\printindex[lugares]\n\nFinal.\n\\end{document}\n")]
    public void An_edit_elsewhere_changes_nothing_else(string rest)
    {
        var tex = "\\documentclass{article}\n" + rest;
        var document = Load(tex);
        var last = document.Blocks.Length - 1;
        Assert.Equal("Final.", document.Blocks[last].PlainText);

        var edited = document.InsertText(new TextPosition(BlockPath.Top(last), 0), "Al ").Document;

        Assert.Equal(tex.Replace("Final.", "Al Final.", StringComparison.Ordinal), Save(edited));
    }

    [Fact]
    public void The_title_of_another_file_is_edited_in_it()
    {
        File.WriteAllText(Path.Combine(_folder, "portada.tex"), "\\title{Uno}\n\\author{Ana}\n");
        var path = Path.Combine(_folder, "a.tex");
        File.WriteAllText(path, "\\documentclass{article}\n\\input{portada}\n\\begin{document}\n\\maketitle\nTexto.\n\\end{document}\n");
        var document = LatexFile.Load(path);

        LatexFile.Save(document.InsertText(new TextPosition(BlockPath.Top(0), 0), "Capítulo ").Document, path);

        Assert.Equal("\\title{Capítulo Uno}\n\\author{Ana}\n", File.ReadAllText(Path.Combine(_folder, "portada.tex")));
    }

    [Theory]
    [InlineData("\\newcommand{\\tema}{Redes}\n\\title{\\tema}")]
    [InlineData("\\newcommand{\\tema}{Redes}\n\\title{Las \\tema}")]
    [InlineData("\\newcommand{\\tema}[1]{\\textbf{#1}}\n\\title{\\tema{Redes}}")]
    [InlineData("\\title{Redes\\thanks{Gracias.}}")]
    [InlineData("\\title{% nota\n Redes % otra\n}")]
    [InlineData("\\title{\\textbf{Redes}\\\\ \\large y grafos}")]
    [InlineData("\\title{Redes}\\author{Ana \\address{Mérida}}")]
    [InlineData("\\title{Redes}\\author{Ana\\affil{Uno} \\and Eva\\affil{Dos}}\\date{\\today}")]
    [InlineData("\\title{Redes}\\author{Ana}\\date{}")]
    [InlineData("\\title{\\includegraphics{logo}\\\\ Redes}")]
    [InlineData("\\title{Redes $x^2$}")]
    [InlineData("\\title{Redes\\label{redes} y \\cite{otra}}")]
    public void Every_line_of_the_title_can_be_edited(string preamble)
    {
        var tex = "\\documentclass{article}\n" + preamble + "\n\\begin{document}\n\\maketitle\nFinal.\n\\end{document}\n";
        var document = Load(tex);
        for (var b = 0; b < document.Blocks.Length - 1; b++)
        {
            for (var at = 0; at <= document.Blocks[b].PlainText.Length; at++)
            {
                var saved = Save(document.InsertText(new TextPosition(BlockPath.Top(b), at), "W").Document);
                Assert.True(saved.Contains('W', StringComparison.Ordinal), $"{b}, {at}: {saved}");
                Assert.EndsWith("\\begin{document}\n\\maketitle\nFinal.\n\\end{document}\n", saved, StringComparison.Ordinal);
            }
        }
    }

    private Document Load(string tex)
    {
        var path = Path.Combine(_folder, "a.tex");
        File.WriteAllText(path, tex);
        return LatexFile.Load(path);
    }

    private static string Save(Document document)
    {
        using var stream = new MemoryStream();
        LatexFile.Save(document, stream);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
