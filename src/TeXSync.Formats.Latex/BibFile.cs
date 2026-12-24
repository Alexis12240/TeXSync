using System.Collections.Immutable;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Bases de datos de BibTeX (<c>.bib</c>): sus entradas como obras del modelo y de vuelta. Los campos que el modelo no usa
/// van y vuelven en <see cref="Work.Extra"/>.
/// </summary>
public static class BibFile
{
    /// <summary>Las obras de un <c>.bib</c>, en su orden; las órdenes de LaTeX de los valores (<c>{\'e}</c>) pasan a texto.</summary>
    public static ImmutableArray<Work> Read(string bib)
    {
        ArgumentNullException.ThrowIfNull(bib);
        var entries = new Dictionary<string, BibEntry>(StringComparer.Ordinal);
        BibEntry.Read(bib, entries);
        return [.. entries.Values.Select(e => e.ToWork())];
    }

    /// <summary>Las obras como un <c>.bib</c>.</summary>
    public static string Write(IEnumerable<Work> works)
    {
        ArgumentNullException.ThrowIfNull(works);
        var bib = new StringBuilder();
        foreach (var work in works)
        {
            Write(bib, work);
            bib.Append('\n');
        }

        return bib.ToString();
    }

    /// <summary>Una entrada de BibTeX.</summary>
    public static void Write(StringBuilder bib, Work work)
    {
        ArgumentNullException.ThrowIfNull(bib);
        ArgumentNullException.ThrowIfNull(work);
        var kind = work.Extra.GetValueOrDefault(KindField) ?? work.Type switch
        {
            WorkType.Article => "article",
            WorkType.Book => "book",
            WorkType.Chapter => "incollection",
            WorkType.Conference => "inproceedings",
            WorkType.Thesis => "phdthesis",
            WorkType.Report => "techreport",
            WorkType.Web => "online",
            _ => "misc",
        };
        bib.Append('@').Append(kind).Append('{').Append(work.Key).Append(",\n");
        void Field(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value))
            {
                bib.Append("  ").Append(name).Append(" = {").Append(Escape(value)).Append("},\n");
            }
        }

        static string Names(ImmutableArray<PersonName> names) =>
            string.Join(" and ", names.Select(n => n.Given.Length == 0 ? "{" + n.Family + "}" : n.Family + ", " + n.Given));

        Field("author", Names(work.Authors));
        Field("editor", Names(work.Editors));
        Field("title", work.Title);
        Field(work.Type switch
        {
            WorkType.Article => "journal",
            WorkType.Chapter or WorkType.Conference => "booktitle",
            WorkType.Thesis => "school",
            WorkType.Report => "institution",
            _ => "howpublished",
        }, work.Container);
        Field("year", work.Year);
        Field("volume", work.Volume);
        Field("number", work.Issue);
        Field("pages", work.Pages?.Replace("–", "--", StringComparison.Ordinal));
        Field("edition", work.Edition);
        Field("publisher", work.Publisher);
        Field("address", work.Place);
        Field("doi", work.Doi);
        Field("url", work.Url);
        Field("urldate", work.Accessed);
        foreach (var (name, value) in work.Extra.Where(e => e.Key != KindField).OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            bib.Append("  ").Append(name).Append(" = {").Append(value).Append("},\n");
        }

        bib.Length -= 2;
        bib.Append("\n}\n");
    }

    /// <summary>
    /// El <c>.bib</c> con las obras de ahora: las entradas que no cambiaron quedan como estaban, letra por letra, con
    /// los comentarios y las <c>@string</c>; las cambiadas se reescriben en su sitio, las quitadas se van y las nuevas
    /// van al final.
    /// </summary>
    public static string Update(string original, IEnumerable<Work> works)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(works);
        var entries = new Dictionary<string, BibEntry>(StringComparer.Ordinal);
        BibEntry.Read(original, entries);
        var now = new Dictionary<string, Work>(StringComparer.Ordinal);
        foreach (var work in works)
        {
            now.TryAdd(work.Key, work);
        }

        var bib = new StringBuilder(original.Length + 256);
        var at = 0;
        foreach (var entry in entries.Values.OrderBy(e => e.Start))
        {
            bib.Append(original, at, entry.Start - at);
            at = entry.End;
            if (!now.TryGetValue(entry.Key, out var work))
            {
                // Quitada: también su salto de línea.
                at += original.AsSpan(at).StartsWith("\r\n") ? 2 : original.AsSpan(at).StartsWith("\n") ? 1 : 0;
                continue;
            }

            if (work.Equals(entry.ToWork()))
            {
                bib.Append(original, entry.Start, entry.End - entry.Start);
            }
            else
            {
                var written = new StringBuilder();
                Write(written, work);
                bib.Append(written.ToString().TrimEnd('\n'));
            }
        }

        bib.Append(original, at, original.Length - at);
        foreach (var work in now.Values.Where(w => !entries.ContainsKey(w.Key)))
        {
            if (bib.Length > 0 && bib[^1] != '\n')
            {
                bib.Append('\n');
            }

            bib.Append('\n');
            Write(bib, work);
        }

        return bib.ToString();
    }

    /// <summary>El estilo de citas que corresponde a un estilo de BibTeX (<c>\bibliographystyle</c>).</summary>
    public static CitationStyle StyleOf(string bst)
    {
        ArgumentNullException.ThrowIfNull(bst);
        var name = bst.ToLowerInvariant();
        return name switch
        {
            _ when name.StartsWith("ieee", StringComparison.Ordinal) => CitationStyle.Ieee,
            _ when name.Contains("vancouver", StringComparison.Ordinal) || name is "unsrt" or "unsrtnat" or "plain" or "plainnat" or "abbrv" or "alpha" or "splncs04" => CitationStyle.Vancouver,
            _ when name.StartsWith("chicago", StringComparison.Ordinal) => CitationStyle.Chicago,
            _ when name is "agsm" or "dcu" or "kluwer" or "jmr" or "jphysicsb" || name.Contains("harvard", StringComparison.Ordinal) => CitationStyle.Harvard,
            _ when name.StartsWith("mla", StringComparison.Ordinal) => CitationStyle.Mla,
            _ => CitationStyle.Apa,
        };
    }

    /// <summary>El estilo de BibTeX que da cada estilo de citas, entre los que trae TeX Live.</summary>
    public static string BstOf(CitationStyle style) => style switch
    {
        CitationStyle.Ieee => "IEEEtran",
        CitationStyle.Vancouver => "vancouver",
        CitationStyle.Chicago => "chicago",
        CitationStyle.Harvard => "agsm",
        CitationStyle.Mla => "plainnat",
        _ => "apalike",
    };

    /// <summary>La clase de entrada original (<c>@inbook</c>), para volver a escribirla igual.</summary>
    internal const string KindField = "@";

    /// <summary>Los caracteres especiales de LaTeX en un valor de texto.</summary>
    private static string Escape(string value)
    {
        var text = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            text.Append(c switch
            {
                '&' => "\\&",
                '%' => "\\%",
                '$' => "\\$",
                '#' => "\\#",
                '_' => "\\_",
                _ => c.ToString(),
            });
        }

        return text.ToString();
    }

    /// <summary>Un valor de BibTeX como texto: sin llaves de protección ni órdenes de acentos.</summary>
    internal static string Plain(string value) => value.Contains('\\', StringComparison.Ordinal) || value.Contains('{', StringComparison.Ordinal)
        ? LatexLexer.PlainText(value, 0, value.Length).Trim()
        : value;

    /// <summary>Clase de obra de una entrada de BibTeX.</summary>
    internal static WorkType TypeOf(string kind) => kind switch
    {
        "article" => WorkType.Article,
        "book" or "booklet" or "mvbook" or "proceedings" or "manual" => WorkType.Book,
        "inbook" or "incollection" or "bookinbook" => WorkType.Chapter,
        "inproceedings" or "conference" => WorkType.Conference,
        "phdthesis" or "mastersthesis" or "thesis" => WorkType.Thesis,
        "techreport" or "report" => WorkType.Report,
        "online" or "electronic" or "www" => WorkType.Web,
        _ => WorkType.Other,
    };

    /// <summary>Lo que sigue en el año de una fecha <c>2010-05-01</c>.</summary>
    internal static string? Year(string? date) => date is null ? null : date.Split('-', '/')[0].Trim() is { Length: > 0 } year ? year : null;
}
