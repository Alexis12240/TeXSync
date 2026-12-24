using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using TeXSync.Model;

namespace TeXSync.Formats.Bibliography;

/// <summary>
/// CSL-JSON, el formato de Crossref (lo que devuelve al pedir un DOI), Zotero y casi todos los gestores: una obra o una
/// lista. También entiende la respuesta de la API de Crossref (<c>{"message": {...}}</c>).
/// </summary>
public static class CslJson
{
    /// <summary>La dirección de la que Crossref da los datos abiertos (CC0) de un DOI.</summary>
    public static Uri CrossrefUri(string doi)
    {
        ArgumentNullException.ThrowIfNull(doi);
        return new Uri("https://api.crossref.org/works/" + Uri.EscapeDataString(CleanDoi(doi)));
    }

    /// <summary>El DOI sin la dirección delante: <c>https://doi.org/10.1/x</c> da <c>10.1/x</c>.</summary>
    public static string CleanDoi(string doi)
    {
        ArgumentNullException.ThrowIfNull(doi);
        doi = doi.Trim();
        foreach (var prefix in new[] { "https://doi.org/", "http://doi.org/", "https://dx.doi.org/", "http://dx.doi.org/", "doi:" })
        {
            if (doi.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return doi[prefix.Length..].Trim();
            }
        }

        return doi;
    }

    /// <summary>Las obras del JSON; las que no tienen clave reciben una como las de BibTeX.</summary>
    public static ImmutableArray<Work> Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("message", out var message))
        {
            root = message.TryGetProperty("items", out var items) ? items : message;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        return root.ValueKind == JsonValueKind.Array
            ? [.. root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => ToWork(e, keys))]
            : root.ValueKind == JsonValueKind.Object ? [ToWork(root, keys)] : [];
    }

    private static Work ToWork(JsonElement item, HashSet<string> keys)
    {
        string? Text(string name)
        {
            if (!item.TryGetProperty(name, out var value))
            {
                return null;
            }

            // Crossref da título y revista como listas.
            if (value.ValueKind == JsonValueKind.Array)
            {
                value = value.EnumerateArray().FirstOrDefault();
            }

            var text = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null,
            };
            return string.IsNullOrWhiteSpace(text) ? null : Tags(text.Trim());
        }

        ImmutableArray<PersonName> People(string name) => item.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Select(p =>
                p.TryGetProperty("literal", out var literal) ? new PersonName(literal.GetString() ?? string.Empty)
                : p.TryGetProperty("name", out var whole) ? new PersonName(whole.GetString() ?? string.Empty)
                : new PersonName(p.TryGetProperty("family", out var family) ? family.GetString() ?? string.Empty : string.Empty, p.TryGetProperty("given", out var given) ? given.GetString() ?? string.Empty : string.Empty))
                .Where(n => n.Family.Length > 0)]
            : [];

        string? Year(params string[] names)
        {
            foreach (var name in names)
            {
                if (item.TryGetProperty(name, out var date) && date.TryGetProperty("date-parts", out var parts) && parts.ValueKind == JsonValueKind.Array
                    && parts.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Array } first && first.EnumerateArray().FirstOrDefault() is { } year
                    && year.ValueKind is JsonValueKind.Number or JsonValueKind.String)
                {
                    return year.ValueKind == JsonValueKind.Number ? year.GetInt32().ToString(CultureInfo.InvariantCulture) : year.GetString();
                }
            }

            return null;
        }

        var type = Text("type") switch
        {
            "article-journal" or "journal-article" or "article-magazine" or "article-newspaper" or "article" => WorkType.Article,
            "book" or "monograph" or "edited-book" or "reference-book" => WorkType.Book,
            "chapter" or "book-chapter" or "book-section" or "entry-encyclopedia" => WorkType.Chapter,
            "paper-conference" or "proceedings-article" => WorkType.Conference,
            "thesis" or "dissertation" => WorkType.Thesis,
            "report" => WorkType.Report,
            "webpage" or "post-weblog" or "post" => WorkType.Web,
            _ => WorkType.Other,
        };
        var authors = People("author");
        var editors = People("editor");
        var year = Year("issued", "published-print", "published-online", "created");
        var title = Text("title");
        var key = RisFile.UniqueKey(Text("id") is { } id && !id.Contains('/', StringComparison.Ordinal) && !id.Contains(' ', StringComparison.Ordinal) ? id : null, authors.IsEmpty ? editors : authors, year, title, keys);
        var extra = ImmutableDictionary<string, string>.Empty;
        foreach (var (name, field) in new[] { ("abstract", "abstract"), ("ISSN", "issn"), ("ISBN", "isbn") })
        {
            if (Text(name) is { } value)
            {
                extra = extra.Add(field, value);
            }
        }

        return new Work(key, type)
        {
            Authors = authors,
            Editors = editors,
            Title = title,
            Container = Text("container-title"),
            Year = year,
            Volume = Text("volume"),
            Issue = Text("issue"),
            Pages = (Text("page") ?? Text("article-number"))?.Replace("-", "–", StringComparison.Ordinal),
            Edition = Text("edition"),
            Publisher = Text("publisher"),
            Place = Text("publisher-place") ?? Text("publisher-location"),
            Doi = Text("DOI") is { } doi ? CleanDoi(doi) : null,
            Url = Text("URL"),
            Extra = extra,
        };
    }

    /// <summary>Sin las marcas de HTML o JATS que Crossref deja en títulos y resúmenes (<c>&lt;i&gt;</c>, <c>&lt;jats:p&gt;</c>).</summary>
    private static string Tags(string text)
    {
        if (!text.Contains('<', StringComparison.Ordinal))
        {
            return text;
        }

        var plain = new System.Text.StringBuilder(text.Length);
        var inside = false;
        foreach (var c in text)
        {
            if (c == '<')
            {
                inside = true;
            }
            else if (c == '>')
            {
                inside = false;
            }
            else if (!inside)
            {
                plain.Append(c);
            }
        }

        return string.Join(' ', plain.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
