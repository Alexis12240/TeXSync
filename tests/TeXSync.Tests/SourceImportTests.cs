using TeXSync.Formats.Bibliography;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Fuentes traídas de otros gestores (RIS) y de Crossref (CSL-JSON).</summary>
public sealed class SourceImportTests
{
    [Fact]
    public void Ris_from_a_reference_manager()
    {
        const string ris = "TY  - JOUR\r\nAU  - Pérez, Ana\r\nAU  - Gómez, Beatriz\r\nTI  - Un estudio\r\nT2  - Revista de Pruebas\r\nPY  - 2010/05/01\r\n"
            + "VL  - 12\r\nIS  - 3\r\nSP  - 45\r\nEP  - 67\r\nDO  - https://doi.org/10.1000/xyz\r\nKW  - citas\r\nKW  - pruebas\r\nER  - \r\n\r\n"
            + "TY  - BOOK\r\nAU  - Pérez, Ana\r\nTI  - Otro\r\nPY  - 2010\r\nPB  - Editorial\r\nER  - \r\n";
        var works = RisFile.Read(ris);

        Assert.Equal(["perez2010", "perez2010a"], works.Select(w => w.Key));
        var article = works[0];
        Assert.Equal(WorkType.Article, article.Type);
        Assert.Equal([new PersonName("Pérez", "Ana"), new PersonName("Gómez", "Beatriz")], article.Authors);
        Assert.Equal(("Un estudio", "Revista de Pruebas", "2010", "45–67", "10.1000/xyz"), (article.Title, article.Container, article.Year, article.Pages, article.Doi));
        Assert.Equal("citas, pruebas", article.Extra["keywords"]);
        Assert.Equal(WorkType.Book, works[1].Type);

        var again = RisFile.Read(RisFile.Write(works));
        Assert.Equal(works, again);
    }

    [Fact]
    public void Crossref_answer_for_a_doi()
    {
        const string json = """
            {"status":"ok","message":{"DOI":"10.1000/XYZ","type":"journal-article","title":["Un <i>estudio</i> de las citas"],
             "container-title":["Revista de Pruebas"],"author":[{"given":"Ana","family":"Pérez"},{"name":"Grupo de Trabajo"}],
             "issued":{"date-parts":[[2010,5]]},"volume":"12","issue":"3","page":"45-67","publisher":"Editorial"}}
            """;
        var work = Assert.Single(CslJson.Read(json));

        Assert.Equal("perez2010", work.Key);
        Assert.Equal(WorkType.Article, work.Type);
        Assert.Equal("Un estudio de las citas", work.Title);
        Assert.Equal([new PersonName("Pérez", "Ana"), new PersonName("Grupo de Trabajo")], work.Authors);
        Assert.Equal(("2010", "45–67", "10.1000/XYZ"), (work.Year, work.Pages, work.Doi));
        Assert.Equal("https://api.crossref.org/works/10.1000%2FXYZ", CslJson.CrossrefUri("https://doi.org/10.1000/XYZ").AbsoluteUri);
    }
}
