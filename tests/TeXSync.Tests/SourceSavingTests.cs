using System.IO.Compression;
using System.Text;
using TeXSync.Formats.Docx;
using TeXSync.Formats.Latex;
using TeXSync.Model;

namespace TeXSync.Tests;

/// <summary>Las fuentes se guardan con el documento: en Word, en su lista de fuentes; en LaTeX, en el .bib.</summary>
public sealed class SourceSavingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("texsync-fuentes-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly Work Article = new("perez2010", WorkType.Article)
    {
        Authors = [new("Pérez", "Ana"), new("Banco Mundial")],
        Title = "Un estudio",
        Container = "Revista",
        Year = "2010",
        Pages = "45–67",
        Doi = "10.1000/xyz",
    };

    private static readonly Work Book = new("li2019", WorkType.Book) { Authors = [new("Li", "Dan")], Editors = [new("Soto", "Jorge")], Title = "Otro libro", Year = "2019", Publisher = "Editorial", Place = "Madrid" };

    [Fact]
    public void Word_keeps_its_sources_and_style()
    {
        var document = DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Texto.")])] };
        var saved = Packages.Save(document.WithWorks([Article, Book]).WithCitationStyle(CitationStyle.Ieee));

        using (var zip = new ZipArchive(new MemoryStream(saved)))
        {
            var part = zip.Entries.Single(e => Encoding.UTF8.GetString(PackageBytes(e)).Contains("bibliography\" ", StringComparison.Ordinal) || Encoding.UTF8.GetString(PackageBytes(e)).Contains("<b:Sources", StringComparison.Ordinal));
            var xml = Encoding.UTF8.GetString(PackageBytes(part));
            Assert.Contains("IEEE2006OfficeOnline.xsl", xml, StringComparison.Ordinal);
            Assert.Contains(zip.Entries, e => Encoding.UTF8.GetString(PackageBytes(e)).Contains("datastoreItem", StringComparison.Ordinal));
        }

        var again = DocxFile.Load(new MemoryStream(saved));
        Assert.Equal([Article, Book], again.Works);
        Assert.Equal(CitationStyle.Ieee, again.CitationStyle);

        // Sin cambios se guarda igual; con otro estilo se reescribe la misma parte, sin crear otra.
        Assert.Equal(saved, Packages.Save(again));
        var restyled = DocxFile.Load(new MemoryStream(Packages.Save(again.WithCitationStyle(CitationStyle.Apa))));
        Assert.Equal(CitationStyle.Apa, restyled.CitationStyle);
        Assert.Equal([Article, Book], restyled.Works);
    }

    private static byte[] PackageBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private const string Bib = "% Mis fuentes\n@string{rev = {Revista}}\n\n@article{perez2010,\n  author = {P{\\'e}rez, Ana and {Banco Mundial}},\n  title  = {Un estudio},\n  journal = rev, year = 2010, pages = {45--67}, doi = {10.1000/xyz}\n}\n\n@book{viejo, title = {Se va}, year = {1900}}\n";

    private const string Tex = "\\documentclass{article}\n\\begin{document}\nComo dice \\cite{perez2010}.\n\n\\bibliographystyle{plain}\n\\bibliography{fuentes}\n\\end{document}\n";

    [Fact]
    public void Latex_saves_the_changes_in_its_bib_and_nothing_else()
    {
        File.WriteAllText(Path.Combine(_folder, "fuentes.bib"), Bib);
        var path = Path.Combine(_folder, "articulo.tex");
        File.WriteAllText(path, Tex);
        var document = LatexFile.Load(path);
        Assert.Equal(["perez2010", "viejo"], document.Works.Select(w => w.Key));
        Assert.Equal(CitationStyle.Vancouver, document.CitationStyle);
        Assert.Equal("Revista", document.Works[0].Container);

        // Sin cambios no se toca el .bib.
        LatexFile.Save(document, path);
        Assert.Equal(Bib, File.ReadAllText(Path.Combine(_folder, "fuentes.bib")));
        Assert.Equal(Tex, File.ReadAllText(path));

        // Se quita una, se añade otra y se cambia el estilo: la que sigue igual queda letra por letra.
        var edited = document.WithWorks([document.Works[0], Book]).WithCitationStyle(CitationStyle.Apa);
        LatexFile.Save(edited, path);
        var bib = File.ReadAllText(Path.Combine(_folder, "fuentes.bib"));
        Assert.StartsWith("% Mis fuentes\n@string{rev = {Revista}}\n\n@article{perez2010,\n  author = {P{\\'e}rez, Ana and {Banco Mundial}},", bib, StringComparison.Ordinal);
        Assert.DoesNotContain("viejo", bib, StringComparison.Ordinal);
        Assert.Contains("@book{li2019,", bib, StringComparison.Ordinal);
        Assert.Equal(Tex.Replace("{plain}", "{apalike}", StringComparison.Ordinal), File.ReadAllText(path));
        Assert.Equal(["perez2010", "li2019"], LatexFile.Load(path).Works.Select(w => w.Key));
    }

    [Fact]
    public void A_new_citation_in_latex_is_a_cite_command()
    {
        File.WriteAllText(Path.Combine(_folder, "fuentes.bib"), Bib);
        var path = Path.Combine(_folder, "articulo.tex");
        File.WriteAllText(path, Tex);
        var document = LatexFile.Load(path);
        var end = new TextPosition(BlockPath.Top(0), document.Blocks[0].PlainText.Length - 1);
        var (cited, _) = document.InsertCitation(end, new CitationRequest(["viejo"], Pages: "3", Prefix: "y"));
        LatexFile.Save(cited, path);
        Assert.Contains("Como dice \\cite{perez2010}y~\\cite[p.~3]{viejo}.", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void A_word_document_with_sources_becomes_latex_with_bibtex()
    {
        var document = DocxFile.New(PageSetup.Default, "es-MX") with { Blocks = [new Paragraph(null, [new TextRun("Texto.")])] };
        document = document.WithWorks([Article, Book]);
        (document, _) = document.InsertCitation(new TextPosition(BlockPath.Top(0), 5), new CitationRequest([Article.Key], Pages: "45-47"));
        (document, _) = document.InsertBibliography(new TextPosition(BlockPath.Top(0), document.Blocks[0].PlainText.Length), "Referencias");
        var export = LatexFile.Export(document with { Source = null });

        Assert.Contains("\\usepackage{natbib}", export.Tex, StringComparison.Ordinal);
        Assert.Contains("Texto\\citep[pp.~45--47]{perez2010}.", export.Tex, StringComparison.Ordinal);
        Assert.Contains("\\renewcommand{\\refname}{Referencias}\n\\bibliographystyle{apalike}\n\\bibliography{referencias}", export.Tex, StringComparison.Ordinal);
        var bib = Assert.Single(export.Figures, f => f.Path == "referencias.bib");
        Assert.Equal([Article, Book], BibFile.Read(Encoding.UTF8.GetString(bib.Bytes.Span)));
    }
}
