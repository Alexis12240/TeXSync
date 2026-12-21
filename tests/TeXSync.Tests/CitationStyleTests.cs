using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Las citas y la bibliografía en cada estilo, y que al cambiar de estilo se recomponen todas.</summary>
public sealed class CitationStyleTests
{
    private static readonly Work Article = new("perez2010", WorkType.Article)
    {
        Authors = [new("Pérez", "Ana María"), new("Gómez", "Beatriz"), new("Ruiz", "Carlos")],
        Title = "Un estudio de las citas",
        Container = "Revista de Pruebas",
        Year = "2010",
        Volume = "12",
        Issue = "3",
        Pages = "45-67",
        Doi = "10.1000/xyz",
    };

    private static readonly Work Book = new("li2019", WorkType.Book)
    {
        Authors = [new("Li", "Dan")],
        Title = "Otro libro",
        Year = "2019",
        Edition = "2",
        Publisher = "Editorial Abierta",
        Place = "Madrid",
    };

    private static readonly Dictionary<string, Work> Works = new() { [Article.Key] = Article, [Book.Key] = Book };

    private static string Cite(CitationStyle style, CitationRequest request) =>
        Citations.Cite(style, request, Works, k => k == Book.Key ? 1 : 2);

    private static string Entry(CitationStyle style, Work work, int number = 1) => string.Concat(Citations.Entry(style, work, number).Select(p => p.Italic ? "*" + p.Text + "*" : p.Text));

    [Theory]
    [InlineData(CitationStyle.Apa, "(Pérez et al., 2010, pp. 45–47)")]
    [InlineData(CitationStyle.Chicago, "(Pérez, Gómez y Ruiz 2010, 45–47)")]
    [InlineData(CitationStyle.Harvard, "(Pérez, Gómez y Ruiz, 2010, pp. 45–47)")]
    [InlineData(CitationStyle.Mla, "(Pérez et al. 45–47)")]
    [InlineData(CitationStyle.Vancouver, "(2, p. 45–47)")]
    [InlineData(CitationStyle.Ieee, "[2, pp. 45–47]")]
    public void A_citation_with_pages_in_each_style(CitationStyle style, string expected) =>
        Assert.Equal(expected, Cite(style, new CitationRequest([Article.Key], Pages: "45-47")));

    [Fact]
    public void Several_works_and_numbers_in_a_row()
    {
        Assert.Equal("(véase Li, 2019; Pérez et al., 2010)", Cite(CitationStyle.Apa, new CitationRequest([Book.Key, Article.Key], Prefix: "véase")));
        Assert.Equal("(2010)", Cite(CitationStyle.Apa, new CitationRequest([Article.Key], NoAuthor: true)));
        Assert.Equal("[1], [2]", Cite(CitationStyle.Ieee, new CitationRequest([Book.Key, Article.Key])));
        Assert.Equal("(1–3)", Citations.Cite(CitationStyle.Vancouver, new CitationRequest(["a", "b", "c"]), new Dictionary<string, Work> { ["a"] = Book, ["b"] = Book, ["c"] = Book }, k => k[0] - 'a' + 1));
        Assert.Equal("(?nadie?)", Cite(CitationStyle.Apa, new CitationRequest(["nadie"])));
    }

    [Fact]
    public void Bibliography_entries_in_each_style()
    {
        Assert.Equal("Pérez, A. M., Gómez, B., & Ruiz, C. (2010). Un estudio de las citas. *Revista de Pruebas*, *12*(3), 45–67. https://doi.org/10.1000/xyz", Entry(CitationStyle.Apa, Article));
        Assert.Equal("Li, D. (2019). *Otro libro* (2.ª ed.). Editorial Abierta.", Entry(CitationStyle.Apa, Book));
        Assert.Equal("2. Pérez AM, Gómez B, Ruiz C. Un estudio de las citas. Revista de Pruebas. 2010;12(3):45-67. doi:10.1000/xyz", Entry(CitationStyle.Vancouver, Article, 2));
        Assert.Equal("[1]\tA. M. Pérez, B. Gómez, and C. Ruiz, “Un estudio de las citas,” *Revista de Pruebas*, vol. 12, no. 3, pp. 45–67, 2010, doi: 10.1000/xyz.", Entry(CitationStyle.Ieee, Article));
        Assert.Equal("Pérez, Ana María, Beatriz Gómez, y Carlos Ruiz. 2010. “Un estudio de las citas.” *Revista de Pruebas* 12 (3): 45–67. https://doi.org/10.1000/xyz.", Entry(CitationStyle.Chicago, Article));
        Assert.Equal("Pérez, A.M., Gómez, B. y Ruiz, C. (2010) ‘Un estudio de las citas’, *Revista de Pruebas*, 12(3), pp. 45–67. https://doi.org/10.1000/xyz.", Entry(CitationStyle.Harvard, Article));
        Assert.Equal("Pérez, Ana María, et al. “Un estudio de las citas.” *Revista de Pruebas*, vol. 12, no. 3, 2010, pp. 45–67. https://doi.org/10.1000/xyz.", Entry(CitationStyle.Mla, Article));
    }

    [Fact]
    public void The_field_says_the_same_as_word()
    {
        var request = new CitationRequest([Article.Key, Book.Key], Pages: "5", Prefix: "véase");
        Assert.Equal("CITATION perez2010 \\m li2019 \\p \"5\" \\f \"véase\"", request.Field);
        Assert.Equal(request, CitationRequest.Parse(request.Field));
        Assert.Null(CitationRequest.Parse("REF uno \\h"));
    }

    [Fact]
    public void Changing_the_style_rewrites_every_citation_and_the_bibliography()
    {
        Paragraph Cited(string key) => new(null, [new TextRun("Texto "), new TextRun("?") { Field = new CitationRequest([key]).Field }, new TextRun(".")]);
        var bibliography = new Paragraph(Fields.BibliographyStyle, [new TextRun("?")]) { Field = FieldCode.Bibliography };
        var document = new Document([Cited(Article.Key), Cited(Book.Key), bibliography]) { Works = [Book, Article] };

        var apa = Fields.UpdateCitations(document);
        Assert.Equal("Texto (Pérez et al., 2010).", apa.Blocks[0].PlainText);
        Assert.Equal(["Li", "Pérez"], apa.Blocks.Skip(2).Select(b => b.PlainText.Split(',')[0]));
        Assert.All(apa.Blocks.Skip(2), b => Assert.Equal(FieldCode.Bibliography, b.Field));
        Assert.Same(apa, Fields.UpdateCitations(apa));

        var ieee = Fields.UpdateCitations(apa with { CitationStyle = CitationStyle.Ieee });
        Assert.Equal("Texto [1].", ieee.Blocks[0].PlainText);
        Assert.Equal("Texto [2].", ieee.Blocks[1].PlainText);
        Assert.StartsWith("[1]\tA. M. Pérez", ieee.Blocks[2].PlainText, StringComparison.Ordinal);
        Assert.StartsWith("[2]\tD. Li", ieee.Blocks[3].PlainText, StringComparison.Ordinal);

        // Sin obras no se toca nada: las citas de Word se quedan como las dejó.
        var bare = document with { Works = [] };
        Assert.Same(bare, Fields.UpdateCitations(bare));
    }
}
