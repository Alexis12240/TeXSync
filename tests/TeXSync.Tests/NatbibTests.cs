using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Citas de autor y año de natbib: se ven como en el PDF y el archivo no cambia.</summary>
public sealed class NatbibTests
{
    private static string Article(string options = "") => $$"""
        \documentclass{article}
        \usepackage{{options}}{natbib}
        \begin{document}
        Como dice \citet{perez}, y otros \citep[véase][p.~5]{perez,li}. \Citet*{perez} y \citeauthor{li} (\citeyear{li}); también \citealp{li} y \citeyearpar{perez}.

        \begin{thebibliography}{2}
        \bibitem[Pérez et~al.(2010)Pérez, Gómez, y Ruiz]{perez} Pérez, A., Gómez, B. y Ruiz, C. Un libro. 2010.
        \bibitem[Li(2019)]{li} Li, D. Otro libro. 2019.
        \end{thebibliography}
        \end{document}

        """;

    private static Document Read(string tex) => LatexFile.Load(Encoding.UTF8.GetBytes(tex));

    private static string Text(Document document, int block) => document.Blocks[block].PlainText.Replace('\u00A0', ' ');

    [Fact]
    public void Author_year_citations_read_like_the_pdf()
    {
        var document = Read(Article());
        Assert.Equal(
            "Como dice Pérez et al. (2010), y otros (véase Pérez et al., 2010; Li, 2019, p. 5). Pérez, Gómez, y Ruiz (2010) y Li (2019); también Li, 2019 y (2010).",
            Text(document, 0));

        // La bibliografía no lleva números, sino sangría francesa.
        var items = document.Blocks.OfType<Paragraph>().Where(p => p.PlainText.Contains("libro", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, items.Count);
        Assert.All(items, p => Assert.Equal(NumberFormat.Bullet, document.Styles.Lists[document.Styles.ListOf(p)!.Value.List].Level(0)!.Format));
        Assert.All(items, p => Assert.Equal(string.Empty, document.Styles.Lists[document.Styles.ListOf(p)!.Value.List].Level(0)!.Text));

        // El archivo sigue igual: las citas son órdenes de LaTeX que se conservan.
        using var stream = new MemoryStream();
        LatexFile.Save(document with { Blocks = [.. document.Blocks] }, stream);
        Assert.Equal(Article(), Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void With_numbers_natbib_cites_with_numbers()
    {
        var document = Read(Article("[numbers]"));
        Assert.StartsWith("Como dice [1]", Text(document, 0), StringComparison.Ordinal);
    }

    [Fact]
    public void In_Word_the_citation_keeps_its_text()
    {
        var word = DocxFile.Load(new MemoryStream(Packages.Save(Read(Article()) with { Source = null })));
        Assert.StartsWith("Como dice Pérez et al. (2010)", Text(word, 0), StringComparison.Ordinal);
    }
}
