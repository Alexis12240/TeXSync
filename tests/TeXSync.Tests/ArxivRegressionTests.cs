using System.Text;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Casos que salieron al abrir y editar artículos reales de arXiv.</summary>
public sealed class ArxivRegressionTests
{
    private static Document Load(string tex) => LatexFile.Load(Encoding.UTF8.GetBytes(tex));

    private static int IndexOf(Document document, string text) =>
        document.Blocks.Select((b, i) => (b, i)).First(p => p.b is Paragraph paragraph && paragraph.PlainText.Contains(text, StringComparison.Ordinal)).i;

    [Fact]
    public void Deleting_a_bibliography_entry_keeps_the_citation_command()
    {
        const string Tex = """
            \documentclass{article}
            \begin{document}
            Como dice \cite{uno} y \cite{dos}.

            \begin{thebibliography}{2}
            \bibitem{uno} Ana Pérez. Primero.
            \bibitem{dos} Luis Gómez. Segundo.
            \end{thebibliography}
            \end{document}
            """;
        var document = Load(Tex);
        var edited = Fields.Update(document with { Blocks = document.Blocks.RemoveAt(IndexOf(document, "Luis Gómez")) }).Document;
        var tex = LatexFile.Export(edited).Tex;
        Assert.Contains("\\cite{dos}", tex, StringComparison.Ordinal);
        Assert.Contains("\\cite{uno}", tex, StringComparison.Ordinal);

        // Al volver a abrirlo dice lo mismo que el modelo: la cita sin entrada se ve «??», como en LaTeX.
        var reread = Load(tex);
        Assert.Equal(((Paragraph)edited.Blocks[0]).PlainText, ((Paragraph)reread.Blocks[0]).PlainText);
        Assert.Contains("??", ((Paragraph)reread.Blocks[0]).PlainText, StringComparison.Ordinal);
        Assert.Equal(tex, LatexFile.Export(Fields.Update(reread).Document).Tex);
    }
}
