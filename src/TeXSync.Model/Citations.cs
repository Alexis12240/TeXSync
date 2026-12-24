using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>Estilo de las citas y de la bibliografía.</summary>
public enum CitationStyle
{
    /// <summary>APA 7.ª edición: (Pérez et al., 2010).</summary>
    Apa,

    /// <summary>Vancouver (ICMJE): (1), numeradas por orden de aparición.</summary>
    Vancouver,

    /// <summary>IEEE: [1], numeradas por orden de aparición.</summary>
    Ieee,

    /// <summary>Chicago autor-fecha, 17.ª edición: (Pérez, Gómez y Ruiz 2010).</summary>
    Chicago,

    /// <summary>Harvard (Cite Them Right): (Pérez, Gómez y Ruiz, 2010).</summary>
    Harvard,

    /// <summary>MLA 9.ª edición: (Pérez et al. 45).</summary>
    Mla,
}

/// <summary>Lo que dice una cita: qué obras, con qué páginas y qué texto antes y después.</summary>
/// <param name="Keys">Claves de las obras, en orden.</param>
/// <param name="Pages">Páginas citadas (<c>45-47</c>), a las que el estilo pone «p.» o «pp.».</param>
/// <param name="Prefix">Texto delante (<c>véase</c>).</param>
/// <param name="Suffix">Texto detrás.</param>
/// <param name="NoAuthor">Sin autor, cuando ya se nombró en la frase: (2010).</param>
/// <param name="NoYear">Sin año: (Pérez et al.).</param>
public sealed record CitationRequest(ImmutableArray<string> Keys, string? Pages = null, string? Prefix = null, string? Suffix = null, bool NoAuthor = false, bool NoYear = false)
{
    /// <summary>Nombre del campo de cita, el mismo que usa Word.</summary>
    public const string FieldName = "CITATION";

    /// <summary>Lee un campo <c>CITATION clave \m otra \p 45 \f "véase" \s "texto" \n \y</c>; <c>null</c> si no es una cita.</summary>
    public static CitationRequest? Parse(string? field)
    {
        if (FieldCode.Parse(field) is not { Name: FieldName } code || code.Argument.Length == 0)
        {
            return null;
        }

        return new CitationRequest([code.Argument, .. code.Values('m')], code.Value('p'), code.Value('f'), code.Value('s'), code.Has('n'), code.Has('y'));
    }

    /// <summary>La instrucción del campo, que Word también entiende.</summary>
    public string Field
    {
        get
        {
            var text = new StringBuilder(FieldName).Append(' ').Append(Keys[0]);
            foreach (var key in Keys.Skip(1))
            {
                text.Append(" \\m ").Append(key);
            }

            static string Quoted(string text) => "\"" + text.Replace("\"", "'", StringComparison.Ordinal) + "\"";
            if (!string.IsNullOrEmpty(Pages))
            {
                text.Append(" \\p ").Append(Quoted(Pages));
            }

            if (!string.IsNullOrEmpty(Prefix))
            {
                text.Append(" \\f ").Append(Quoted(Prefix));
            }

            if (!string.IsNullOrEmpty(Suffix))
            {
                text.Append(" \\s ").Append(Quoted(Suffix));
            }

            return text.Append(NoAuthor ? " \\n" : string.Empty).Append(NoYear ? " \\y" : string.Empty).ToString();
        }
    }

    public bool Equals(CitationRequest? other) => other is not null && Keys.SequenceEqual(other.Keys) && (Pages, Prefix, Suffix, NoAuthor, NoYear) == (other.Pages, other.Prefix, other.Suffix, other.NoAuthor, other.NoYear);

    public override int GetHashCode() => HashCode.Combine(Keys.Length > 0 ? Keys[0] : null, Pages, Prefix, Suffix);
}

/// <summary>
/// Compone citas y entradas de bibliografía en cada estilo, sin motor externo: lo que antes hacía el autor a mano o
/// BibTeX al compilar. Es el único sitio que sabe cómo se escribe una obra en cada estilo.
/// </summary>
public static class Citations
{
    /// <summary>Los estilos que numeran por orden de aparición; los demás van por autor y año.</summary>
    public static bool IsNumeric(CitationStyle style) => style is CitationStyle.Vancouver or CitationStyle.Ieee;

    /// <summary>Nombre del estilo para mostrar.</summary>
    public static string Name(CitationStyle style) => style switch
    {
        CitationStyle.Apa => "APA (7.ª ed.)",
        CitationStyle.Vancouver => "Vancouver",
        CitationStyle.Ieee => "IEEE",
        CitationStyle.Chicago => "Chicago (autor-fecha)",
        CitationStyle.Harvard => "Harvard",
        _ => "MLA (9.ª ed.)",
    };

    /// <summary>
    /// El texto de una cita. <paramref name="number"/> da el número de una obra en los estilos numéricos; una clave que
    /// no está en <paramref name="works"/> se muestra tal cual, entre signos de interrogación como en LaTeX.
    /// </summary>
    public static string Cite(CitationStyle style, CitationRequest request, IReadOnlyDictionary<string, Work> works, Func<string, int> number, string language = "es")
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(number);
        var words = Words.For(language);
        var pages = request.Pages is { Length: > 0 } p ? PageNote(style, p, words) : null;
        string inside;
        if (IsNumeric(style))
        {
            var numbers = request.Keys.Select(k => works.ContainsKey(k) ? number(k) : 0).ToList();
            inside = Ranges(numbers, style == CitationStyle.Ieee ? "], [" : ",", style == CitationStyle.Ieee ? "]–[" : "–", request.Keys);
            inside += pages is null ? string.Empty : style == CitationStyle.Ieee ? ", " + pages : ", " + pages;
            var (open, close) = style == CitationStyle.Ieee ? ("[", "]") : ("(", ")");
            return Join(request.Prefix, open + inside + close, request.Suffix);
        }

        var cited = new List<string>();
        for (var i = 0; i < request.Keys.Length; i++)
        {
            if (!works.TryGetValue(request.Keys[i], out var work))
            {
                cited.Add("?" + request.Keys[i] + "?");
                continue;
            }

            var author = request.NoAuthor ? null : ShortAuthors(style, work, words);
            var year = request.NoYear || style == CitationStyle.Mla ? null : work.Year ?? words.NoDate;
            var one = style switch
            {
                CitationStyle.Chicago or CitationStyle.Mla => string.Join(" ", new[] { author, year }.Where(s => s is not null)),
                _ => string.Join(", ", new[] { author, year }.Where(s => s is not null)),
            };
            if (i == request.Keys.Length - 1 && pages is not null)
            {
                one += (style is CitationStyle.Chicago or CitationStyle.Mla ? (one.Length > 0 && style == CitationStyle.Chicago ? ", " : " ") : ", ") + pages;
            }

            cited.Add(one.Trim());
        }

        inside = string.Join("; ", cited);
        return "(" + Join(request.Prefix, inside, request.Suffix) + ")";
    }

    /// <summary>Un texto con lo de antes y lo de después, separados como en APA: «véase Pérez, 2010, para más».</summary>
    private static string Join(string? prefix, string text, string? suffix) =>
        (string.IsNullOrEmpty(prefix) ? string.Empty : prefix + " ") + text + (string.IsNullOrEmpty(suffix) ? string.Empty : ", " + suffix);

    /// <summary>Números seguidos como intervalo: 1, 2, 3 y 5 dan «1–3,5».</summary>
    private static string Ranges(List<int> numbers, string separator, string dash, ImmutableArray<string> keys)
    {
        var parts = new List<string>();
        for (var i = 0; i < numbers.Count; i++)
        {
            if (numbers[i] == 0)
            {
                parts.Add("?" + keys[i] + "?");
                continue;
            }

            var j = i;
            while (j + 1 < numbers.Count && numbers[j + 1] == numbers[j] + 1)
            {
                j++;
            }

            parts.Add(j - i >= 2 ? numbers[i].ToString(CultureInfo.InvariantCulture) + dash + numbers[j].ToString(CultureInfo.InvariantCulture)
                : string.Join(separator, numbers.Skip(i).Take(j - i + 1).Select(n => n.ToString(CultureInfo.InvariantCulture))));
            i = j;
        }

        return string.Join(separator, parts);
    }

    private static string PageNote(CitationStyle style, string pages, Words words)
    {
        pages = pages.Replace("--", "–", StringComparison.Ordinal).Replace('-', '–');
        var many = pages.Contains('–', StringComparison.Ordinal) || pages.Contains(',', StringComparison.Ordinal);
        return style switch
        {
            CitationStyle.Chicago or CitationStyle.Mla => pages,
            CitationStyle.Vancouver => "p. " + pages,
            _ => (many ? words.Pages : words.Page) + " " + pages,
        };
    }

    /// <summary>Los autores como van en la cita: «Pérez», «Pérez y Gómez», «Pérez et al.».</summary>
    private static string ShortAuthors(CitationStyle style, Work work, Words words)
    {
        var names = work.Creators;
        if (names.IsEmpty)
        {
            return Quoted(style, work.Title ?? work.Key);
        }

        var and = style == CitationStyle.Apa ? "&" : words.And;
        return names.Length switch
        {
            1 => names[0].Family,
            2 => names[0].Family + " " + and + " " + names[1].Family,
            3 when style is CitationStyle.Chicago or CitationStyle.Harvard => names[0].Family + ", " + names[1].Family + " " + words.And + " " + names[2].Family,
            _ => names[0].Family + " et al.",
        };
    }

    /// <summary>Un título sin autor, como lo pone el estilo en la cita.</summary>
    private static string Quoted(CitationStyle style, string title) => style == CitationStyle.Harvard || style == CitationStyle.Apa ? title : "«" + title + "»";

    // ---------------------------------------------------------------- Bibliografía

    /// <summary>
    /// Las obras de la bibliografía, en su orden: por aparición en los estilos numéricos y por autor, año y título en los
    /// demás.
    /// </summary>
    public static List<Work> Order(CitationStyle style, IEnumerable<Work> works, Func<string, int> number)
    {
        ArgumentNullException.ThrowIfNull(works);
        return IsNumeric(style)
            ? [.. works.OrderBy(w => number(w.Key))]
            : [.. works.OrderBy(w => SortKey(w), StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace))];
    }

    private static string SortKey(Work work) =>
        string.Join(" ", work.Creators.Select(n => n.Family + " " + n.Given)) + " " + (work.Creators.IsEmpty ? work.Title : null) + " " + work.Year + " " + work.Title;

    /// <summary>Un tramo de la entrada: texto y si va en cursiva.</summary>
    public readonly record struct Piece(string Text, bool Italic = false);

    /// <summary>La entrada de una obra en la bibliografía, en tramos para poner las cursivas.</summary>
    public static List<Piece> Entry(CitationStyle style, Work work, int number, string language = "es")
    {
        ArgumentNullException.ThrowIfNull(work);
        var words = Words.For(language);
        var e = new EntryBuilder();
        switch (style)
        {
            case CitationStyle.Apa: Apa(e, work, words); break;
            case CitationStyle.Vancouver: Vancouver(e, work, number, words); break;
            case CitationStyle.Ieee: Ieee(e, work, number, words); break;
            case CitationStyle.Chicago: Chicago(e, work, words); break;
            case CitationStyle.Harvard: Harvard(e, work, words); break;
            default: Mla(e, work, words); break;
        }

        return e.Pieces;
    }

    private static string? Doi(Work work) => work.Doi is { Length: > 0 } doi ? "https://doi.org/" + doi.Replace("https://doi.org/", string.Empty, StringComparison.OrdinalIgnoreCase) : null;

    private static string? Link(Work work) => Doi(work) ?? work.Url;

    private static string Dash(string? pages) => (pages ?? string.Empty).Replace("--", "–", StringComparison.Ordinal).Replace('-', '–');

    /// <summary>Lista de nombres con comas y la conjunción antes del último: «A, B y C».</summary>
    private static string List(List<string> names, string and, bool serialComma)
    {
        return names.Count switch
        {
            0 => string.Empty,
            1 => names[0],
            2 => names[0] + " " + and + " " + names[1],
            _ => string.Join(", ", names.Take(names.Count - 1)) + (serialComma ? ", " : " ") + and + " " + names[^1],
        };
    }

    private static string Ends(string text) => text.Length > 0 && ".?!".Contains(text[^1], StringComparison.Ordinal) ? text : text + ".";

    private static void Apa(EntryBuilder e, Work w, Words words)
    {
        var names = w.Creators.Select(n => n.Given.Length > 0 ? n.Family + ", " + n.Initials() : n.Family).ToList();
        if (names.Count > 20)
        {
            names = [.. names.Take(19), "…", names[^1]];
        }

        var authors = names.Count == 0 ? null : names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + ", & " + names[^1];
        var editorsOnly = w.Authors.IsEmpty && !w.Editors.IsEmpty;
        if (authors is not null)
        {
            e.Add(Ends(authors + (editorsOnly ? " (" + (w.Editors.Length > 1 ? words.Eds : words.Ed) + ")" : string.Empty)) + " ");
        }
        else if (w.Title is not null)
        {
            e.Add(Ends(w.Title) + " ", italic: w.Type is not (WorkType.Article or WorkType.Chapter or WorkType.Conference));
        }

        e.Add("(" + (w.Year ?? words.NoDate) + "). ");
        var titled = authors is not null && w.Title is not null;
        switch (w.Type)
        {
            case WorkType.Article:
                if (titled)
                {
                    e.Add(Ends(w.Title!) + " ");
                }

                if (w.Container is not null)
                {
                    e.Add(w.Container, italic: true);
                    if (w.Volume is not null)
                    {
                        e.Add(", ");
                        e.Add(w.Volume, italic: true);
                    }

                    e.Add((w.Issue is not null ? "(" + w.Issue + ")" : string.Empty) + (w.Pages is not null ? ", " + Dash(w.Pages) : string.Empty) + ". ");
                }

                break;

            case WorkType.Chapter or WorkType.Conference:
                if (titled)
                {
                    e.Add(Ends(w.Title!) + " ");
                }

                if (w.Container is not null)
                {
                    var editors = w.Editors.Select(n => (n.Given.Length > 0 ? n.Initials() + " " : string.Empty) + n.Family).ToList();
                    e.Add(words.In + " " + (editors.Count > 0 && !editorsOnly ? List(editors, "&", serialComma: editors.Count > 2) + " (" + (editors.Count > 1 ? words.Eds : words.Ed) + "), " : string.Empty));
                    e.Add(w.Container, italic: true);
                    var details = new[] { w.Edition is not null ? Edition(w.Edition, words) : null, w.Pages is not null ? words.Pages + " " + Dash(w.Pages) : null }.Where(s => s is not null).ToList();
                    e.Add((details.Count > 0 ? " (" + string.Join(", ", details) + ")" : string.Empty) + ". ");
                }

                if (w.Publisher is not null)
                {
                    e.Add(Ends(w.Publisher) + " ");
                }

                break;

            default:
                if (titled)
                {
                    e.Add(w.Title!, italic: true);
                    var details = new[] { w.Edition is not null ? Edition(w.Edition, words) : null, w.Type == WorkType.Report && w.Issue is not null ? "No. " + w.Issue : null }.Where(s => s is not null).ToList();
                    e.Add((details.Count > 0 ? " (" + string.Join(", ", details) + ")" : string.Empty) + (w.Type == WorkType.Thesis ? " [" + words.Thesis + "]" : string.Empty) + ". ");
                }

                if ((w.Publisher ?? w.Container) is { } publisher)
                {
                    e.Add(Ends(publisher) + " ");
                }

                break;
        }

        if (Link(w) is { } link)
        {
            e.Add(link);
        }

        e.Trim();
    }

    private static string Edition(string edition, Words words) =>
        int.TryParse(edition, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n.ToString(CultureInfo.InvariantCulture) + words.Ordinal(n) + " " + words.Edition : edition;

    private static void Vancouver(EntryBuilder e, Work w, int number, Words words)
    {
        e.Add(number.ToString(CultureInfo.InvariantCulture) + ". ");
        var names = w.Creators.Select(n => n.Given.Length > 0 ? n.Family + " " + n.Initials(string.Empty, dots: false) : n.Family).ToList();
        if (names.Count > 6)
        {
            names = [.. names.Take(6), "et al"];
        }

        if (names.Count > 0)
        {
            e.Add(string.Join(", ", names) + (w.Authors.IsEmpty && !w.Editors.IsEmpty ? ", " + (w.Editors.Length > 1 ? "editors" : "editor") : string.Empty) + ". ");
        }

        if (w.Title is not null)
        {
            e.Add(Ends(w.Title) + " ");
        }

        switch (w.Type)
        {
            case WorkType.Article:
                e.Add((w.Container is not null ? Ends(w.Container) + " " : string.Empty) + (w.Year ?? string.Empty)
                    + (w.Volume is not null ? ";" + w.Volume : string.Empty) + (w.Issue is not null ? "(" + w.Issue + ")" : string.Empty)
                    + (w.Pages is not null ? ":" + w.Pages.Replace("--", "-", StringComparison.Ordinal) : string.Empty) + ". ");
                break;

            case WorkType.Web:
                e.Add((w.Container is not null ? Ends(w.Container) + " " : string.Empty) + (w.Year is not null ? w.Year + ". " : string.Empty));
                break;

            default:
                if (w.Type is WorkType.Chapter or WorkType.Conference && w.Container is not null)
                {
                    e.Add(words.In + ": " + (w.Editors.IsEmpty ? string.Empty : string.Join(", ", w.Editors.Select(n => n.Family + " " + n.Initials(string.Empty, dots: false))) + ", " + (w.Editors.Length > 1 ? "editors" : "editor") + ". ") + Ends(w.Container) + " ");
                }

                if (w.Edition is not null)
                {
                    e.Add(Edition(w.Edition, words) + ". ");
                }

                e.Add((w.Place is not null ? w.Place + ": " : string.Empty) + (w.Publisher is not null ? w.Publisher + "; " : string.Empty) + (w.Year ?? string.Empty) + ". ");
                if (w.Type is WorkType.Chapter or WorkType.Conference && w.Pages is not null)
                {
                    e.Add("p. " + w.Pages.Replace("--", "-", StringComparison.Ordinal) + ". ");
                }

                break;
        }

        if (w.Doi is not null)
        {
            e.Add("doi:" + w.Doi);
        }
        else if (w.Url is not null)
        {
            e.Add(w.Url);
        }

        e.Trim();
    }

    private static void Ieee(EntryBuilder e, Work w, int number, Words words)
    {
        e.Add("[" + number.ToString(CultureInfo.InvariantCulture) + "]\t");
        var names = w.Creators.Select(n => (n.Given.Length > 0 ? n.Initials() + " " : string.Empty) + n.Family).ToList();
        if (names.Count > 6)
        {
            names = [names[0] + " et al."];
        }

        var parts = new List<string>();
        if (names.Count > 0)
        {
            e.Add(List(names, words.And, serialComma: names.Count > 2 && !words.Spanish) + (w.Authors.IsEmpty && !w.Editors.IsEmpty ? ", " + (w.Editors.Length > 1 ? "Eds." : "Ed.") : string.Empty) + ", ");
        }

        switch (w.Type)
        {
            case WorkType.Article or WorkType.Chapter or WorkType.Conference or WorkType.Web:
                if (w.Title is not null)
                {
                    e.Add("“" + w.Title + ",” ");
                }

                if (w.Container is not null)
                {
                    e.Add(w.Type is WorkType.Chapter or WorkType.Conference ? words.In.ToLowerInvariant() + " " : string.Empty);
                    e.Add(w.Container, italic: true);
                }

                parts.Add(string.Empty);
                if (w.Volume is not null)
                {
                    parts.Add("vol. " + w.Volume);
                }

                if (w.Issue is not null)
                {
                    parts.Add("no. " + w.Issue);
                }

                if (w.Pages is not null)
                {
                    parts.Add((Dash(w.Pages).Contains('–', StringComparison.Ordinal) ? "pp. " : "p. ") + Dash(w.Pages));
                }

                if (w.Year is not null)
                {
                    parts.Add(w.Year);
                }

                e.Add(string.Join(", ", parts));
                break;

            default:
                if (w.Title is not null)
                {
                    e.Add(w.Title, italic: true);
                }

                e.Add((w.Edition is not null ? ", " + Edition(w.Edition, words) : string.Empty) + ". "
                    + (w.Place is not null ? w.Place + ": " : string.Empty) + (w.Publisher is not null ? w.Publisher : string.Empty) + (w.Year is not null ? ", " + w.Year : string.Empty));
                break;
        }

        if (w.Doi is not null)
        {
            e.Add(", doi: " + w.Doi);
        }
        else if (w.Url is not null)
        {
            e.Add(". [Online]. Available: " + w.Url);
        }

        e.Add(".");
        e.Trim();
    }

    /// <summary>Nombres como Chicago, Harvard y MLA: el primero al revés y los demás al derecho.</summary>
    private static List<string> Inverted(Work w, bool initials)
    {
        string Given(PersonName n) => initials ? n.Initials(string.Empty) : n.Given;
        return [.. w.Creators.Select((n, i) => n.Given.Length == 0 ? n.Family : i == 0 ? n.Family + ", " + Given(n) : Given(n) + " " + n.Family)];
    }

    private static void Chicago(EntryBuilder e, Work w, Words words)
    {
        var names = Inverted(w, initials: false);
        if (names.Count > 10)
        {
            names = [.. names.Take(7), "et al."];
        }

        if (names.Count > 0)
        {
            e.Add(Ends(List(names, words.And, serialComma: true)) + " ");
        }

        e.Add((w.Year ?? words.NoDate) + ". ");
        AuthorTitle(e, w, words, quoted: true);
        switch (w.Type)
        {
            case WorkType.Article:
                if (w.Container is not null)
                {
                    e.Add(w.Container, italic: true);
                }

                e.Add((w.Volume is not null ? " " + w.Volume : string.Empty) + (w.Issue is not null ? " (" + w.Issue + ")" : string.Empty) + (w.Pages is not null ? ": " + Dash(w.Pages) : string.Empty) + ". ");
                break;

            case WorkType.Chapter or WorkType.Conference:
                if (w.Container is not null)
                {
                    e.Add(words.In + " ");
                    e.Add(w.Container, italic: true);
                    e.Add((w.Editors.IsEmpty ? string.Empty : ", " + words.EditedBy + " " + List([.. w.Editors.Select(n => (n.Given + " " + n.Family).Trim())], words.And, serialComma: true))
                        + (w.Pages is not null ? ", " + Dash(w.Pages) : string.Empty) + ". ");
                }

                e.Add((w.Place is not null ? w.Place + ": " : string.Empty) + (w.Publisher is not null ? Ends(w.Publisher) + " " : string.Empty));
                break;

            default:
                e.Add((w.Edition is not null ? Edition(w.Edition, words) + ". " : string.Empty) + (w.Place is not null ? w.Place + ": " : string.Empty) + (w.Publisher is not null ? Ends(w.Publisher) + " " : string.Empty));
                break;
        }

        if (Link(w) is { } link)
        {
            e.Add(Ends(link));
        }

        e.Trim();
    }

    /// <summary>El título: entre comillas lo que va dentro de otra obra y en cursiva lo que se publica solo.</summary>
    private static void AuthorTitle(EntryBuilder e, Work w, Words words, bool quoted)
    {
        if (w.Title is null)
        {
            return;
        }

        if (w.Type is WorkType.Article or WorkType.Chapter or WorkType.Conference || (w.Type == WorkType.Web && w.Container is not null))
        {
            e.Add(quoted ? "“" + Ends(w.Title) + "” " : "‘" + w.Title + "’, ");
        }
        else
        {
            e.Add(w.Title, italic: true);
            e.Add(w.Type == WorkType.Thesis ? ". " + words.Thesis + ". " : quoted ? ". " : ". ");
        }
    }

    private static void Harvard(EntryBuilder e, Work w, Words words)
    {
        var names = w.Creators.Select(n => n.Given.Length > 0 ? n.Family + ", " + n.Initials(string.Empty) : n.Family).ToList();
        if (names.Count > 0)
        {
            e.Add(List(names, words.And, serialComma: false) + (w.Authors.IsEmpty && !w.Editors.IsEmpty ? " (" + (w.Editors.Length > 1 ? "eds." : "ed.") + ")" : string.Empty) + " ");
        }

        e.Add("(" + (w.Year ?? words.NoDate) + ") ");
        AuthorTitle(e, w, words, quoted: false);
        switch (w.Type)
        {
            case WorkType.Article:
                if (w.Container is not null)
                {
                    e.Add(w.Container, italic: true);
                }

                e.Add((w.Volume is not null ? ", " + w.Volume : string.Empty) + (w.Issue is not null ? "(" + w.Issue + ")" : string.Empty) + (w.Pages is not null ? ", " + (Dash(w.Pages).Contains('–', StringComparison.Ordinal) ? "pp. " : "p. ") + Dash(w.Pages) : string.Empty) + ". ");
                break;

            case WorkType.Chapter or WorkType.Conference:
                if (w.Container is not null)
                {
                    e.Add(words.In + " " + (w.Editors.IsEmpty ? string.Empty : List([.. w.Editors.Select(n => n.Family + ", " + n.Initials(string.Empty))], words.And, serialComma: false) + " (" + (w.Editors.Length > 1 ? "eds." : "ed.") + ") "));
                    e.Add(w.Container, italic: true);
                    e.Add(". ");
                }

                e.Add((w.Place is not null ? w.Place + ": " : string.Empty) + (w.Publisher is not null ? w.Publisher : string.Empty) + (w.Pages is not null ? ", pp. " + Dash(w.Pages) : string.Empty) + ". ");
                break;

            default:
                e.Add((w.Edition is not null ? Edition(w.Edition, words) + ". " : string.Empty) + (w.Place is not null ? w.Place + ": " : string.Empty) + (w.Publisher is not null ? Ends(w.Publisher) + " " : string.Empty));
                break;
        }

        if (Doi(w) is { } doi)
        {
            e.Add(Ends(doi));
        }
        else if (w.Url is not null)
        {
            e.Add(words.Available + ": " + w.Url + (w.Accessed is not null ? " (" + words.AccessedOn + ": " + w.Accessed + ")" : string.Empty) + ".");
        }

        e.Trim();
    }

    private static void Mla(EntryBuilder e, Work w, Words words)
    {
        var names = Inverted(w, initials: false);
        if (names.Count > 0)
        {
            e.Add(Ends(names.Count > 2 ? names[0] + ", et al" : List(names, words.And, serialComma: false)) + " ");
        }

        if (w.Title is not null)
        {
            if (w.Type is WorkType.Book or WorkType.Thesis or WorkType.Report or WorkType.Other)
            {
                e.Add(w.Title, italic: true);
                e.Add(". ");
            }
            else
            {
                e.Add("“" + Ends(w.Title) + "” ");
            }
        }

        var parts = new List<string>();
        if (w.Container is not null && w.Type is not (WorkType.Book or WorkType.Thesis or WorkType.Report or WorkType.Other))
        {
            e.Add(w.Container, italic: true);
            parts.Add(string.Empty);
        }

        if (w.Type is WorkType.Chapter or WorkType.Conference && !w.Editors.IsEmpty)
        {
            parts.Add(words.EditedBy + " " + List([.. w.Editors.Select(n => (n.Given + " " + n.Family).Trim())], words.And, serialComma: false));
        }

        if (w.Edition is not null)
        {
            parts.Add(Edition(w.Edition, words));
        }

        if (w.Volume is not null)
        {
            parts.Add("vol. " + w.Volume);
        }

        if (w.Issue is not null)
        {
            parts.Add("no. " + w.Issue);
        }

        if (w.Publisher is not null)
        {
            parts.Add(w.Publisher);
        }

        if (w.Year is not null)
        {
            parts.Add(w.Year);
        }

        if (w.Pages is not null)
        {
            parts.Add((Dash(w.Pages).Contains('–', StringComparison.Ordinal) ? "pp. " : "p. ") + Dash(w.Pages));
        }

        var text = string.Join(", ", parts);
        e.Add(parts.Count > 0 && parts[0].Length == 0 ? text : text.TrimStart(',', ' '));
        e.Add(". ");
        if (w.Doi is not null)
        {
            e.Add(Ends("https://doi.org/" + w.Doi));
        }
        else if (w.Url is not null)
        {
            e.Add(Ends(w.Url.Replace("https://", string.Empty, StringComparison.Ordinal).Replace("http://", string.Empty, StringComparison.Ordinal)));
        }

        e.Trim();
    }

    /// <summary>Junta tramos y une los seguidos con el mismo formato.</summary>
    private sealed class EntryBuilder
    {
        public List<Piece> Pieces { get; } = [];

        public void Add(string text, bool italic = false)
        {
            if (text.Length == 0)
            {
                return;
            }

            if (Pieces.Count > 0 && Pieces[^1].Italic == italic)
            {
                Pieces[^1] = new Piece(Pieces[^1].Text + text, italic);
            }
            else
            {
                Pieces.Add(new Piece(text, italic));
            }
        }

        /// <summary>Sin espacios al final ni signos dobles.</summary>
        public void Trim()
        {
            for (var i = 0; i < Pieces.Count; i++)
            {
                Pieces[i] = Pieces[i] with { Text = Pieces[i].Text.Replace(". .", ".", StringComparison.Ordinal).Replace("..", ".", StringComparison.Ordinal).Replace(" ,", ",", StringComparison.Ordinal) };
            }

            if (Pieces.Count > 0)
            {
                Pieces[^1] = Pieces[^1] with { Text = Pieces[^1].Text.TrimEnd() };
            }
        }
    }

    /// <summary>Las palabras que ponen los estilos, en español o en inglés.</summary>
    private sealed record Words(string And, string In, string Ed, string Eds, string Page, string Pages, string NoDate, string Edition, string Thesis, string EditedBy, string Available, string AccessedOn, bool Spanish)
    {
        private static readonly Words English = new("and", "In", "Ed.", "Eds.", "p.", "pp.", "n.d.", "ed.", "Doctoral dissertation", "edited by", "Available at", "Accessed", false);
        private static readonly Words SpanishWords = new("y", "En", "Ed.", "Eds.", "p.", "pp.", "s. f.", "ed.", "Tesis doctoral", "editado por", "Disponible en", "Consultado", true);

        public static Words For(string language) => language.StartsWith("es", StringComparison.OrdinalIgnoreCase) ? SpanishWords : English;

        public string Ordinal(int n) => Spanish ? ".ª" : (n % 100) is 11 or 12 or 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };
    }
}
