using System.Collections.Immutable;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Bibliography;

/// <summary>
/// Archivos RIS, los que exportan Zotero, Mendeley, EndNote, Scopus, Web of Science y casi todas las revistas: una
/// etiqueta de dos letras por línea (<c>AU  - Pérez, Ana</c>) y <c>ER  -</c> al final de cada obra.
/// </summary>
public static class RisFile
{
    /// <summary>Las obras del archivo; a cada una sin clave se le pone una como las de BibTeX (<c>perez2010</c>).</summary>
    public static ImmutableArray<Work> Read(string ris)
    {
        ArgumentNullException.ThrowIfNull(ris);
        var works = ImmutableArray.CreateBuilder<Work>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var fields = new List<(string Tag, string Value)>();
        foreach (var raw in ris.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 2 || !char.IsAsciiLetterUpper(line[0]) || !char.IsAsciiLetterOrDigit(line[1]))
            {
                // Una línea que sigue a la anterior (resúmenes largos).
                if (fields.Count > 0 && line.Trim().Length > 0)
                {
                    fields[^1] = (fields[^1].Tag, fields[^1].Value + " " + line.Trim());
                }

                continue;
            }

            var tag = line[..2];
            var dash = line.IndexOf('-', 2);
            var value = dash >= 0 ? line[(dash + 1)..].Trim() : string.Empty;
            if (tag == "ER")
            {
                if (fields.Count > 0)
                {
                    works.Add(ToWork(fields, keys));
                }

                fields.Clear();
            }
            else
            {
                fields.Add((tag, value));
            }
        }

        if (fields.Exists(f => f.Tag == "TY"))
        {
            works.Add(ToWork(fields, keys));
        }

        return works.ToImmutable();
    }

    private static Work ToWork(List<(string Tag, string Value)> fields, HashSet<string> keys)
    {
        string? One(params string[] tags) => tags.Select(t => fields.Find(f => f.Tag == t).Value).FirstOrDefault(v => !string.IsNullOrEmpty(v));
        ImmutableArray<PersonName> People(params string[] tags) => [.. fields.Where(f => tags.Contains(f.Tag) && f.Value.Length > 0).Select(f => PersonName.Parse(f.Value))];

        var kind = One("TY") ?? "GEN";
        var type = kind switch
        {
            "JOUR" or "JFULL" or "MGZN" or "NEWS" or "EJOUR" => WorkType.Article,
            "BOOK" or "EBOOK" or "EDBOOK" => WorkType.Book,
            "CHAP" or "ECHAP" => WorkType.Chapter,
            "CONF" or "CPAPER" => WorkType.Conference,
            "THES" => WorkType.Thesis,
            "RPRT" => WorkType.Report,
            "ELEC" or "WEB" or "BLOG" => WorkType.Web,
            _ => WorkType.Other,
        };
        var authors = People("AU", "A1");
        var editors = People("ED", "A2", "A3");
        var year = One("PY", "Y1", "DA")?.Split('/', '-')[0].Trim();
        var start = One("SP");
        var end = One("EP");
        var pages = start is null ? null : end is null || start.Contains('-', StringComparison.Ordinal) ? start.Replace("-", "–", StringComparison.Ordinal) : start + "–" + end;
        var doi = One("DO")?.Replace("https://doi.org/", string.Empty, StringComparison.OrdinalIgnoreCase);
        var title = One("TI", "T1", "CT");
        var work = new Work(UniqueKey(One("ID"), authors.IsEmpty ? editors : authors, year, title, keys), type)
        {
            Authors = authors,
            Editors = editors,
            Title = title,
            Container = One("T2", "JO", "JF", "JA", "BT", "T3"),
            Year = string.IsNullOrEmpty(year) ? null : year,
            Volume = One("VL"),
            Issue = One("IS"),
            Pages = pages,
            Edition = One("ET"),
            Publisher = One("PB"),
            Place = One("CY", "PP"),
            Doi = doi,
            Url = One("UR", "L2"),
            Accessed = One("Y2"),
        };
        var extra = ImmutableDictionary<string, string>.Empty;
        if (One("AB", "N2") is { } summary)
        {
            extra = extra.Add("abstract", summary);
        }

        if (fields.Where(f => f.Tag == "KW").Select(f => f.Value).ToList() is { Count: > 0 } keywords)
        {
            extra = extra.Add("keywords", string.Join(", ", keywords));
        }

        if (One("SN") is { } issn)
        {
            extra = extra.Add(type == WorkType.Book ? "isbn" : "issn", issn);
        }

        return work with { Extra = extra };
    }

    /// <summary>Una clave como las de BibTeX: apellido sin acentos y año, con letra si ya existe.</summary>
    internal static string UniqueKey(string? given, ImmutableArray<PersonName> people, string? year, string? title, HashSet<string> keys)
    {
        var key = given is { Length: > 0 } ? given : Ascii(people.IsEmpty ? (title ?? "obra").Split(' ')[0] : people[0].Family) + year;
        var unique = key;
        for (var letter = 'a'; !keys.Add(unique) && letter <= 'z'; letter++)
        {
            unique = key + letter;
        }

        return unique;
    }

    private static string Ascii(string text)
    {
        var key = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                key.Append(char.ToLowerInvariant(c));
            }
        }

        return key.Length > 0 ? key.ToString() : "obra";
    }

    /// <summary>Las obras como RIS, para llevarlas a otro gestor.</summary>
    public static string Write(IEnumerable<Work> works)
    {
        ArgumentNullException.ThrowIfNull(works);
        var ris = new StringBuilder();
        foreach (var w in works)
        {
            void Tag(string tag, string? value)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    ris.Append(tag).Append("  - ").Append(value).Append("\r\n");
                }
            }

            Tag("TY", w.Type switch
            {
                WorkType.Article => "JOUR",
                WorkType.Book => "BOOK",
                WorkType.Chapter => "CHAP",
                WorkType.Conference => "CONF",
                WorkType.Thesis => "THES",
                WorkType.Report => "RPRT",
                WorkType.Web => "ELEC",
                _ => "GEN",
            });
            Tag("ID", w.Key);
            foreach (var author in w.Authors)
            {
                Tag("AU", author.Given.Length > 0 ? author.Family + ", " + author.Given : author.Family);
            }

            foreach (var editor in w.Editors)
            {
                Tag("ED", editor.Given.Length > 0 ? editor.Family + ", " + editor.Given : editor.Family);
            }

            Tag("TI", w.Title);
            Tag("T2", w.Container);
            Tag("PY", w.Year);
            Tag("VL", w.Volume);
            Tag("IS", w.Issue);
            if (w.Pages?.Split('–', '-') is [var first, .. var rest])
            {
                Tag("SP", first.Trim());
                Tag("EP", rest.LastOrDefault()?.Trim());
            }

            Tag("ET", w.Edition);
            Tag("PB", w.Publisher);
            Tag("CY", w.Place);
            Tag("DO", w.Doi);
            Tag("UR", w.Url);
            Tag("Y2", w.Accessed);
            Tag("AB", w.Extra.GetValueOrDefault("abstract"));
            foreach (var keyword in w.Extra.GetValueOrDefault("keywords")?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries) ?? [])
            {
                Tag("KW", keyword);
            }

            ris.Append("ER  - \r\n\r\n");
        }

        return ris.ToString();
    }
}
