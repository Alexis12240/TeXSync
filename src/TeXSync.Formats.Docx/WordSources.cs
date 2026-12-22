using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Las fuentes de Word (Referencias › Administrar fuentes): una parte de datos propios (<c>customXml</c>) con
/// <c>b:Sources</c>, el estilo elegido y una <c>b:Source</c> por obra. Lo que el modelo no usa de cada fuente se conserva
/// tal cual.
/// </summary>
internal static class WordSources
{
    public const string Namespace = "http://schemas.openxmlformats.org/officeDocument/2006/bibliography";
    public const string Relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXml";
    public const string PropertiesRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/customXmlProps";
    public const string PropertiesContentType = "application/vnd.openxmlformats-officedocument.customXmlProperties+xml";

    private static readonly XNamespace B = Namespace;

    /// <summary>Lo que no es un campo del modelo se guarda con este nombre en <see cref="Work.Extra"/>, como XML.</summary>
    private const string Kept = "word:xml";

    /// <summary>La hoja de estilo de Word de cada estilo, su nombre y su versión.</summary>
    private static readonly (CitationStyle Style, string Sheet, string Name, string Version)[] Styles =
    [
        (CitationStyle.Apa, "\\APASixthEditionOfficeOnline.xsl", "APA", "6"),
        (CitationStyle.Ieee, "\\IEEE2006OfficeOnline.xsl", "IEEE", "2006"),
        (CitationStyle.Chicago, "\\ChicagoXVI.xsl", "Chicago", "16"),
        (CitationStyle.Harvard, "\\HarvardAnglia2008OfficeOnline.xsl", "Harvard - Anglia", "2008"),
        (CitationStyle.Mla, "\\MLASeventhEditionOfficeOnline.xsl", "MLA", "7"),
        (CitationStyle.Vancouver, "\\ISO690Nmerical.xsl", "ISO 690 - Numerical Reference", "1987"),
    ];

    private static readonly (WorkType Type, string Word)[] Types =
    [
        (WorkType.Article, "JournalArticle"),
        (WorkType.Book, "Book"),
        (WorkType.Chapter, "BookSection"),
        (WorkType.Conference, "ConferenceProceedings"),
        (WorkType.Report, "Report"),
        (WorkType.Web, "InternetSite"),
        (WorkType.Other, "Misc"),
        (WorkType.Thesis, "Report"),
    ];

    /// <summary>Es una parte de fuentes de Word.</summary>
    public static bool IsSources(string xml) => xml.Contains(Namespace, StringComparison.Ordinal) && XDocument.Parse(xml).Root?.Name == B + "Sources";

    /// <summary>Las obras y el estilo de una parte <c>b:Sources</c>.</summary>
    public static (ImmutableArray<Work> Works, CitationStyle Style) Read(string xml)
    {
        var root = XDocument.Parse(xml).Root!;
        var sheet = (string?)root.Attribute("SelectedStyle") ?? string.Empty;
        var name = (string?)root.Attribute("StyleName") ?? string.Empty;
        var style = Array.Find(Styles, s => sheet.EndsWith(s.Sheet.TrimStart('\\'), StringComparison.OrdinalIgnoreCase)).Sheet is not null
            ? Array.Find(Styles, s => sheet.EndsWith(s.Sheet.TrimStart('\\'), StringComparison.OrdinalIgnoreCase)).Style
            : name.Contains("IEEE", StringComparison.OrdinalIgnoreCase) ? CitationStyle.Ieee
            : name.Contains("Chicago", StringComparison.OrdinalIgnoreCase) ? CitationStyle.Chicago
            : name.Contains("Harvard", StringComparison.OrdinalIgnoreCase) ? CitationStyle.Harvard
            : name.Contains("MLA", StringComparison.OrdinalIgnoreCase) ? CitationStyle.Mla
            : name.Contains("690", StringComparison.OrdinalIgnoreCase) || name.Contains("Vancouver", StringComparison.OrdinalIgnoreCase) ? CitationStyle.Vancouver
            : CitationStyle.Apa;
        var works = ImmutableArray.CreateBuilder<Work>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in root.Elements(B + "Source"))
        {
            if (ToWork(source) is { } work && keys.Add(work.Key))
            {
                works.Add(work);
            }
        }

        return (works.ToImmutable(), style);
    }

    /// <summary>Los campos de Word que pasan a la obra; los demás se conservan.</summary>
    private static readonly HashSet<string> Modeled = new(StringComparer.Ordinal)
    {
        "Tag", "SourceType", "Author", "Title", "JournalName", "BookTitle", "ConferenceName", "InternetSiteTitle", "PeriodicalTitle",
        "Year", "Volume", "Issue", "Pages", "Publisher", "City", "Edition", "DOI", "URL", "Institution", "ThesisType",
        "YearAccessed", "MonthAccessed", "DayAccessed",
    };

    private static Work? ToWork(XElement source)
    {
        string? Text(string name) => source.Element(B + name)?.Value is { Length: > 0 } value ? value.Trim() : null;
        ImmutableArray<PersonName> People(string role)
        {
            var list = source.Element(B + "Author")?.Element(B + role);
            if (list is null)
            {
                return [];
            }

            if (list.Element(B + "Corporate")?.Value is { Length: > 0 } corporate)
            {
                return [new PersonName(corporate.Trim())];
            }

            return [.. list.Descendants(B + "Person").Select(p => new PersonName(
                p.Element(B + "Last")?.Value.Trim() ?? string.Empty,
                string.Join(" ", new[] { p.Element(B + "First")?.Value, p.Element(B + "Middle")?.Value }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()))))
                .Where(n => n.Family.Length > 0)];
        }

        if (Text("Tag") is not { } key)
        {
            return null;
        }

        var kind = Text("SourceType") ?? "Misc";
        var type = Text("ThesisType") is not null && kind == "Report" ? WorkType.Thesis
            : Array.Find(Types, t => t.Word == kind).Word is not null ? Array.Find(Types, t => t.Word == kind).Type
            : kind is "ArticleInAPeriodical" ? WorkType.Article
            : kind is "DocumentFromInternetSite" or "ElectronicSource" ? WorkType.Web
            : WorkType.Other;
        var accessed = Text("YearAccessed") is { } year
            ? string.Join("-", new[] { year, Text("MonthAccessed"), Text("DayAccessed") }.Where(s => s is not null))
            : null;
        var kept = string.Concat(source.Elements().Where(e => e.Name.Namespace == B && !Modeled.Contains(e.Name.LocalName) && e.Name.LocalName != "Guid")
            .Concat(source.Element(B + "Author")?.Elements().Where(e => e.Name.LocalName is not ("Author" or "Editor")).Select(e => new XElement(B + "Author", e)) ?? [])
            .Select(e => e.ToString(SaveOptions.DisableFormatting)));
        var extra = ImmutableDictionary<string, string>.Empty;
        if (kept.Length > 0)
        {
            extra = extra.Add(Kept, kept);
        }

        if (kind is not ("JournalArticle" or "Book" or "BookSection" or "ConferenceProceedings" or "Report" or "InternetSite" or "Misc"))
        {
            extra = extra.Add("word:type", kind);
        }

        return new Work(key, type)
        {
            Authors = People("Author"),
            Editors = People("Editor"),
            Title = Text("Title"),
            Container = Text("JournalName") ?? Text("BookTitle") ?? Text("ConferenceName") ?? Text("InternetSiteTitle") ?? Text("PeriodicalTitle") ?? (type == WorkType.Thesis ? Text("Institution") : null),
            Year = Text("Year"),
            Volume = Text("Volume"),
            Issue = Text("Issue"),
            Pages = Text("Pages"),
            Publisher = Text("Publisher") ?? (type != WorkType.Thesis ? Text("Institution") : null),
            Place = Text("City"),
            Edition = Text("Edition"),
            Doi = Text("DOI"),
            Url = Text("URL"),
            Accessed = accessed,
            Extra = extra,
        };
    }

    /// <summary>La parte <c>b:Sources</c> con las obras y el estilo; con la original, lo que no es de las fuentes sigue igual.</summary>
    public static string Write(IEnumerable<Work> works, CitationStyle style, string? original)
    {
        var document = original is null ? new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), new XElement(B + "Sources", new XAttribute(XNamespace.Xmlns + "b", Namespace), new XAttribute("xmlns", Namespace))) : XDocument.Parse(original);
        var root = document.Root!;
        var (_, sheet, name, version) = Array.Find(Styles, s => s.Style == style);
        root.SetAttributeValue("SelectedStyle", sheet);
        root.SetAttributeValue("StyleName", name);
        root.SetAttributeValue("Version", version);
        root.Elements(B + "Source").Remove();
        foreach (var work in works)
        {
            root.Add(ToXml(work));
        }

        return document.Declaration + document.ToString(SaveOptions.DisableFormatting);
    }

    private static XElement ToXml(Work work)
    {
        var kind = work.Extra.GetValueOrDefault("word:type") ?? Array.Find(Types, t => t.Type == work.Type).Word;
        var source = new XElement(B + "Source", new XElement(B + "Tag", work.Key), new XElement(B + "SourceType", kind),
            new XElement(B + "Guid", Guid(work.Key)));
        static XElement Names(string role, ImmutableArray<PersonName> names) => names is [{ Given.Length: 0 } corporate]
            ? new XElement(B + role, new XElement(B + "Corporate", corporate.Family))
            : new XElement(B + role, new XElement(B + "NameList", names.Select(n => new XElement(B + "Person", new XElement(B + "Last", n.Family), n.Given.Length > 0 ? new XElement(B + "First", n.Given) : null))));

        var kept = work.Extra.GetValueOrDefault(Kept) is { } xml ? XElement.Parse("<k xmlns=\"" + Namespace + "\">" + xml + "</k>").Elements().ToList() : [];
        var author = new XElement(B + "Author");
        if (!work.Authors.IsEmpty)
        {
            author.Add(Names("Author", work.Authors));
        }

        if (!work.Editors.IsEmpty)
        {
            author.Add(Names("Editor", work.Editors));
        }

        foreach (var role in kept.Where(e => e.Name == B + "Author").ToList())
        {
            author.Add(role.Elements());
            kept.Remove(role);
        }

        if (author.HasElements)
        {
            source.Add(author);
        }

        void Add(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                source.Add(new XElement(B + name, value));
            }
        }

        Add("Title", work.Title);
        Add(work.Type switch
        {
            WorkType.Article => "JournalName",
            WorkType.Chapter => "BookTitle",
            WorkType.Conference => "ConferenceName",
            WorkType.Web => "InternetSiteTitle",
            WorkType.Thesis => "Institution",
            _ => "PeriodicalTitle",
        }, work.Container);
        Add("Year", work.Year);
        Add("Volume", work.Volume);
        Add("Issue", work.Issue);
        Add("Pages", work.Pages);
        Add(work.Type == WorkType.Report ? "Institution" : "Publisher", work.Publisher);
        Add("City", work.Place);
        Add("Edition", work.Edition);
        if (work.Type == WorkType.Thesis)
        {
            Add("ThesisType", "Tesis");
        }

        if (work.Accessed?.Split('-') is [var year, .. var rest])
        {
            Add("YearAccessed", year);
            Add("MonthAccessed", rest.ElementAtOrDefault(0));
            Add("DayAccessed", rest.ElementAtOrDefault(1));
        }

        Add("DOI", work.Doi);
        Add("URL", work.Url);
        source.Add(kept);
        return source;
    }

    /// <summary>Un identificador fijo para cada clave, para que guardar dos veces dé lo mismo.</summary>
    private static string Guid(string key) => new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)).ToString("B").ToUpperInvariant();

    /// <summary>Las propiedades de la parte de datos, que le dan un identificador y dicen de qué esquema es.</summary>
    public static string Properties(string seed) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?><ds:datastoreItem ds:itemID=\"{Guid(seed)}\" xmlns:ds=\"http://schemas.openxmlformats.org/officeDocument/2006/customXml\"><ds:schemaRefs><ds:schemaRef ds:uri=\"{Namespace}\"/></ds:schemaRefs></ds:datastoreItem>";
}
