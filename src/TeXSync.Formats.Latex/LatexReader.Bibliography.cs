using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// La bibliografía que está en otro archivo: la que ya compuso BibTeX (.bbl) o, si no hay, la de la base de datos (.bib).
internal sealed partial class LatexReader
{
    /// <summary>Título y entradas de la bibliografía, que se ven pero se editan en su archivo.</summary>
    private readonly List<Block> _bibliography = [];

    /// <summary>Las obras de los <c>.bib</c> del documento: sus fuentes.</summary>
    private System.Collections.Immutable.ImmutableArray<Work> _works = [];

    /// <summary>El estilo de las citas que dice <c>\bibliographystyle</c>.</summary>
    private CitationStyle CitationStyleOf() => LastArgument("\\bibliographystyle", _s.Length) is { } range ? BibFile.StyleOf(_s[range].Trim()) : CitationStyle.Apa;

    private void FindBibliography(string? name)
    {
        _source.HasBibliographyFiles = BibliographyFiles().IsMatch(_s);
        if ((_source.Directory is null && _source.Loose.Count == 0) || BibliographyFiles().Matches(_s) is not { Count: > 0 } commands)
        {
            return;
        }

        // Las obras de los .bib son las fuentes del documento, aunque la bibliografía ya venga compuesta.
        var entries = new Dictionary<string, BibEntry>(StringComparer.Ordinal);
        var files = 0;
        foreach (var file in commands.SelectMany(m => m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))
        {
            var relative = file.EndsWith(".bib", StringComparison.OrdinalIgnoreCase) ? file : file + ".bib";
            var saved = _source.Directory is { } home && Path.Combine(home, relative) is var path && File.Exists(path) ? path : null;
            if (_source.Loose.TryGetValue(relative, out var loose) || saved is not null)
            {
                var bib = Decode(loose.IsEmpty ? File.ReadAllBytes(saved!) : loose.ToArray()).Text;
                if (files++ == 0)
                {
                    (_source.BibPath, _source.BibText) = (relative, bib);
                }

                BibEntry.Read(bib, entries);
            }
        }

        _source.BibFiles = files;
        _works = [.. entries.Values.Select(e => e.ToWork())];

        string? tex = null;
        if (name is not null && _source.Directory is { } directory && Path.Combine(directory, name + ".bbl") is var composed && File.Exists(composed))
        {
            var (bbl, _) = Decode(File.ReadAllBytes(composed));
            tex = bbl.Contains("\\begin{thebibliography}", StringComparison.Ordinal) ? bbl : null; // biblatex guarda otra cosa.
        }

        tex ??= Compose(entries);

        if (tex.Length == 0)
        {
            return;
        }

        // Se lee como un documento aparte; aquí solo se quedan sus bloques, sin origen: no son de este archivo.
        var other = new LatexReader(tex, _source.Encoding, null) { _language = _language, _fontSize = _fontSize, _parIndent = _parIndent };
        foreach (var (macro, body) in _macros)
        {
            other._macros[macro] = body;
        }

        other._source.HeadingCommands = _source.HeadingCommands;
        other.ReadDefinitions();
        other._source.Body = new Story { Start = 0, End = tex.Length };
        other.ReadStory(other._source.Body, new Frame { Name = string.Empty, Scope = null, Stretch = 1 });
        _references.UnionWith(other._references);
        foreach (var (id, list) in other._lists)
        {
            _lists[id] = list; // Es la primera lista de este documento: aún no hay otras con las que chocar.
        }

        foreach (var block in other._source.Body.Blocks.Select(b => b.Node).OfType<Paragraph>())
        {
            _bibliography.Add(block with { Origin = null, Inlines = [.. block.Inlines.Select(i => i with { Origin = null, Wrapper = i.Wrapper is { } w ? w with { Origin = null } : null })] });
        }
    }

    /// <summary>Las entradas citadas como las compone BibTeX con <c>plain</c>, o en el orden en que se citan.</summary>
    private string Compose(Dictionary<string, BibEntry> entries)
    {
        var all = false;
        var cited = new List<string>();
        foreach (var key in CitedKeys().Matches(_s).SelectMany(m => m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries)))
        {
            all |= key == "*";
            if (entries.ContainsKey(key) && !cited.Contains(key))
            {
                cited.Add(key);
            }
        }

        var shown = (all ? cited.Union(entries.Keys) : cited).Select(k => entries[k]).ToList();
        var style = LastArgument("\\bibliographystyle", _s.Length) is { } range ? _s[range].Trim() : "plain";
        if (!style.Contains("unsrt", StringComparison.OrdinalIgnoreCase) && !style.StartsWith("ieee", StringComparison.OrdinalIgnoreCase))
        {
            shown = [.. shown.OrderBy(e => e.SortKey, StringComparer.InvariantCultureIgnoreCase)];
        }

        if (shown.Count == 0)
        {
            return string.Empty;
        }

        var tex = new StringBuilder("\\begin{thebibliography}{99}\n");
        foreach (var entry in shown)
        {
            tex.Append("\\bibitem{").Append(entry.Key).Append("} ").Append(entry.Compose(Words)).Append("\n\n");
        }

        return tex.Append("\\end{thebibliography}\n").ToString();
    }

    [GeneratedRegex(@"(?<!%[^\n]*)\\(?:bibliography|addbibresource)\s*(?:\[[^\]]*\])?\s*\{([^}]*)\}")]
    private static partial Regex BibliographyFiles();

    [GeneratedRegex(@"\\\w*cite\w*\*?\s*(?:\[[^\]]*\]\s*)*\{([^}]*)\}", RegexOptions.IgnoreCase)]
    private static partial Regex CitedKeys();
}

/// <summary>Entrada de un <c>.bib</c>.</summary>
internal sealed class BibEntry(string kind, string key)
{
    private readonly Dictionary<string, string> _fields = new(StringComparer.OrdinalIgnoreCase);

    public string Key { get; } = key;

    /// <summary>Dónde empieza (la <c>@</c>) y acaba (tras la llave de cierre) en su archivo.</summary>
    public int Start { get; private set; }

    public int End { get; private set; }

    private string? this[string field] => _fields.TryGetValue(field, out var value) && value.Length > 0 ? value : null;

    public string SortKey => string.Concat(Names(this["author"] ?? this["editor"] ?? this["title"] ?? Key).Select(n => n.Last + " " + n.First + " ")) + (this["year"] ?? this["date"]);

    /// <summary>Campos que pasan a propiedades de la obra; los demás van a <see cref="Work.Extra"/>.</summary>
    private static readonly HashSet<string> Modeled = new(StringComparer.OrdinalIgnoreCase)
    {
        "author", "editor", "title", "journal", "journaltitle", "booktitle", "school", "institution", "howpublished", "year", "date",
        "volume", "number", "issue", "pages", "edition", "publisher", "address", "location", "doi", "url", "urldate",
    };

    /// <summary>La entrada como obra del modelo.</summary>
    public Work ToWork()
    {
        string? Text(string field) => this[field] is { } value ? BibFile.Plain(value) : null;
        ImmutableArray<PersonName> People(string field) => this[field] is { } list
            ? [.. list.Split(" and ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(n => n == "others" ? new PersonName("et al.") : n.StartsWith('{') && n.EndsWith('}') ? new PersonName(BibFile.Plain(n)) : PersonName.Parse(BibFile.Plain(n)))]
            : [];

        var type = BibFile.TypeOf(kind);
        var extra = _fields.Where(f => !Modeled.Contains(f.Key)).ToImmutableDictionary(f => f.Key.ToLowerInvariant(), f => f.Value);
        if (BibFile.TypeOf(kind) is var standard && kind != (standard switch { WorkType.Article => "article", WorkType.Book => "book", WorkType.Chapter => "incollection", WorkType.Conference => "inproceedings", WorkType.Thesis => "phdthesis", WorkType.Report => "techreport", WorkType.Web => "online", _ => "misc" }))
        {
            extra = extra.SetItem(BibFile.KindField, kind);
        }

        return new Work(Key, type)
        {
            Authors = People("author"),
            Editors = People("editor"),
            Title = Text("title"),
            Container = Text("journal") ?? Text("journaltitle") ?? Text("booktitle") ?? Text("school") ?? Text("institution") ?? Text("howpublished"),
            Year = Text("year") ?? BibFile.Year(Text("date")),
            Volume = Text("volume"),
            Issue = Text("number") ?? Text("issue"),
            Pages = Text("pages")?.Replace("--", "–", StringComparison.Ordinal),
            Edition = Text("edition"),
            Publisher = Text("publisher"),
            Place = Text("address") ?? Text("location"),
            Doi = this["doi"],
            Url = this["url"],
            Accessed = this["urldate"],
            Extra = extra,
        };
    }

    /// <summary>Lee las entradas de una base de datos; lo que no es una entrada (<c>@comment</c>, texto suelto) se salta.</summary>
    public static void Read(string bib, Dictionary<string, BibEntry> entries)
    {
        var strings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var at = bib.IndexOf('@', StringComparison.Ordinal); at >= 0; at = bib.IndexOf('@', at))
        {
            var open = bib.AsSpan(at).IndexOfAny('{', '(');
            if (open < 0)
            {
                return;
            }

            var start = at;
            var kind = bib.Substring(at + 1, open - 1).Trim().ToLowerInvariant();
            at += open + 1;
            if (kind is "comment" or "preamble" || kind.Any(c => !char.IsAsciiLetter(c)))
            {
                continue;
            }

            var entry = new BibEntry(kind, string.Empty);
            if (kind != "string")
            {
                var comma = bib.AsSpan(at).IndexOfAny(',', '}');
                if (comma < 0)
                {
                    return;
                }

                entry = new BibEntry(kind, bib.Substring(at, comma).Trim()) { Start = start };
                at += comma;
            }

            while (at < bib.Length && bib[at] is not ('}' or ')'))
            {
                if (bib[at] == ',' || char.IsWhiteSpace(bib[at]))
                {
                    at++;
                    continue;
                }

                var equals = bib.IndexOf('=', at);
                if (equals < 0)
                {
                    break;
                }

                var field = bib[at..equals].Trim();
                at = equals + 1;
                (kind == "string" ? strings : entry._fields)[field] = Value(bib, ref at, strings);
            }

            if (kind != "string")
            {
                entry.End = Math.Min(at + 1, bib.Length);
                entries.TryAdd(entry.Key, entry);
            }
        }
    }

    /// <summary>Valor de un campo: entre llaves o comillas, un número o el nombre de una <c>@string</c>, unidos con <c>#</c>.</summary>
    private static string Value(string bib, ref int at, Dictionary<string, string> strings)
    {
        var value = new StringBuilder();
        while (at < bib.Length)
        {
            var c = bib[at];
            if (char.IsWhiteSpace(c) || c == '#')
            {
                at++;
            }
            else if (c is '{' or '"')
            {
                var start = ++at;
                for (var depth = 0; at < bib.Length && (depth > 0 || bib[at] != (c == '{' ? '}' : '"')); at++)
                {
                    depth += bib[at] switch { '{' => 1, '}' => -1, _ => 0 };
                }

                value.Append(bib, start, at - start);
                at = Math.Min(at + 1, bib.Length);
            }
            else if (c is ',' or '}' or ')')
            {
                break;
            }
            else
            {
                var start = at;
                while (at < bib.Length && bib[at] is not (',' or '}' or ')' or '#') && !char.IsWhiteSpace(bib[at]))
                {
                    at++;
                }

                var word = bib[start..at];
                value.Append(strings.GetValueOrDefault(word, word));
            }
        }

        return string.Join(' ', value.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Nombres de una lista separada por <c>and</c>, escritos «Apellido, Nombre» o «Nombre Apellido».</summary>
    private static List<(string First, string Last)> Names(string list) =>
        [.. list.Split(" and ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(name =>
        {
            if (name.IndexOf(',', StringComparison.Ordinal) is > 0 and var comma)
            {
                return (name[(comma + 1)..].Trim(), name[..comma].Trim());
            }

            var space = name.EndsWith('}') ? name.IndexOf(" {", StringComparison.Ordinal) : name.LastIndexOf(' ');
            return space > 0 && name[0] != '{' ? (name[..space], name[(space + 1)..]) : (string.Empty, name);
        })];

    /// <summary>La entrada compuesta, en LaTeX.</summary>
    public string Compose(LatexWords words)
    {
        var sentences = new List<string>();
        void Add(string? sentence)
        {
            if (!string.IsNullOrWhiteSpace(sentence))
            {
                sentences.Add(sentence.Trim().TrimEnd('.'));
            }
        }

        static string? Emphasized(string? text) => text is null ? null : "\\emph{" + text + "}";
        static string List(params ReadOnlySpan<string?> parts)
        {
            var list = new StringBuilder();
            foreach (var part in parts)
            {
                list.Append(part is null || list.Length == 0 ? string.Empty : ", ").Append(part);
            }

            return list.ToString();
        }

        var names = Names(this["author"] ?? this["editor"] ?? string.Empty).ConvertAll(n => n.Last == "others" ? "et~al." : (n.First + " " + n.Last).Trim());
        Add(names.Count switch
        {
            0 => null,
            1 => names[0],
            _ => string.Join(", ", names.SkipLast(1)) + (names[^1] == "et~al." ? " " : $" {words.And} ") + names[^1],
        });
        var year = this["year"] ?? this["date"]?.Split('-')[0];
        var pages = this["pages"] is { } range ? "pp.~" + range.Replace("--", "-", StringComparison.Ordinal).Replace("-", "--", StringComparison.Ordinal) : null;
        switch (kind)
        {
            case "article":
                Add(this["title"]);
                var volume = this["volume"] + (this["number"] is { } number ? $"({number})" : string.Empty);
                Add(List(Emphasized(this["journal"] ?? this["journaltitle"]), volume.Length > 0 ? volume : null, pages, year));
                break;
            case "book" or "inbook" or "proceedings" or "manual" or "booklet":
                Add(Emphasized(this["title"]));
                Add(List(this["publisher"] ?? this["organization"], this["edition"], year));
                break;
            case "inproceedings" or "conference" or "incollection":
                Add(this["title"]);
                Add(words.In + " " + List(Emphasized(this["booktitle"]), pages, this["publisher"], year));
                break;
            default:
                Add(this["title"]);
                Add(List(this["type"], this["school"] ?? this["institution"] ?? this["howpublished"], year));
                break;
        }

        Add(this["note"]);
        if (this["url"] is { } url)
        {
            Add("\\url{" + url + "}");
        }

        return string.Join(". ", sentences) + ".";
    }
}
