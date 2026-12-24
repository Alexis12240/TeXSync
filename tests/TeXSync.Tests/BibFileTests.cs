using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Bases de datos de BibTeX como obras del modelo, y de vuelta.</summary>
public sealed class BibFileTests
{
    private const string Bib = """
        @string{rp = "Revista de Pruebas"}
        @Article{perez2010,
          author = {P{\'e}rez, Ana Mar{\'\i}a and Beatriz G\'omez and {Banco Mundial}},
          title = {Un estudio de las {citas}},
          journal = rp,
          year = 2010, volume = {12}, number = {3}, pages = {45--67},
          doi = {10.1000/xyz}, keywords = {citas, pruebas}
        }
        @inbook{li2019, author = {Li, Dan}, title = {Otro libro}, booktitle = {Obras}, year = {2019}}
        """;

    [Fact]
    public void Entries_become_works_with_plain_text()
    {
        var works = BibFile.Read(Bib);
        Assert.Equal(["perez2010", "li2019"], works.Select(w => w.Key));
        var article = works[0];
        Assert.Equal(WorkType.Article, article.Type);
        Assert.Equal([new PersonName("Pérez", "Ana María"), new PersonName("Gómez", "Beatriz"), new PersonName("Banco Mundial")], article.Authors);
        Assert.Equal("Un estudio de las citas", article.Title);
        Assert.Equal("Revista de Pruebas", article.Container);
        Assert.Equal(("2010", "12", "3", "45–67", "10.1000/xyz"), (article.Year, article.Volume, article.Issue, article.Pages, article.Doi));
        Assert.Equal("citas, pruebas", article.Extra["keywords"]);
        Assert.Equal(WorkType.Chapter, works[1].Type);
    }

    [Fact]
    public void Works_written_and_read_again_stay_the_same()
    {
        var works = BibFile.Read(Bib);
        var bib = BibFile.Write(works);
        Assert.Contains("@inbook{li2019,", bib, StringComparison.Ordinal);
        Assert.Contains("pages = {45--67}", bib, StringComparison.Ordinal);
        Assert.Equal(works, BibFile.Read(bib));
    }
}
