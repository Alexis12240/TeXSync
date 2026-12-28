using System.Collections.Immutable;
using System.Text.RegularExpressions;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Con qué tipo de letra se ve en el documento cada uno del PDF. Un PDF casi nunca lleva sus letras completas, así que se busca el
/// mismo por su nombre entre los del equipo. Si no está, se toma el que más se parece por el ancho de cada letra, y las suyas se
/// estrechan o ensanchan lo justo para que los renglones midan lo que medían.
/// </summary>
internal sealed partial class FontMatcher
{
    /// <summary>Letras de Windows y de Office, que se quedan como están; el nombre en el PDF no lleva espacios.</summary>
    private static readonly string[] Office =
    [
        "Aptos", "Arial", "Arial Black", "Arial Narrow", "Bahnschrift", "Book Antiqua", "Bookman Old Style", "Calibri", "Calibri Light", "Cambria", "Candara", "Century Gothic", "Century", "Century Schoolbook", "Comic Sans MS", "Consolas", "Constantia", "Corbel",
        "Courier New", "Franklin Gothic Book", "Garamond", "Georgia", "Gill Sans MT", "Impact", "Lucida Console", "Palatino Linotype", "Rockwell", "Segoe UI", "Segoe UI Light", "Segoe UI Semibold", "Tahoma", "Times New Roman", "Trebuchet MS", "Verdana",
    ];

    /// <summary>Las que se prueban para sustituir a otra: las de adorno y las más anchas o estrechas que lo corriente no.</summary>
    private static readonly string[] Substitutes =
    [
        "Arial", "Calibri", "Aptos", "Segoe UI", "Verdana", "Tahoma", "Trebuchet MS", "Century Gothic", "Corbel", "Candara", "Gill Sans MT", "Franklin Gothic Book", "Arial Narrow",
        "Times New Roman", "Cambria", "Georgia", "Garamond", "Book Antiqua", "Palatino Linotype", "Bookman Old Style", "Century", "Century Schoolbook", "Constantia",
    ];

    private static readonly HashSet<string> Serifs = new(StringComparer.Ordinal) { "Times New Roman", "Cambria", "Georgia", "Garamond", "Book Antiqua", "Palatino Linotype", "Bookman Old Style", "Century", "Century Schoolbook", "Constantia" };

    /// <summary>Las letras que mandan al comparar anchos: un subconjunto muy pequeño no dice nada.</summary>
    private const int LeastLetters = 8;

    /// <summary>Una diferencia de ancho menor no se nota, y no merece un formato aparte.</summary>
    private const double SameWidth = 0.015;

    private readonly PdfFonts? _installed;
    private readonly Dictionary<string, string> _names;
    private readonly ILookup<PdfFont, PdfGlyph> _letters;
    private readonly Dictionary<PdfFont, (string Family, double? Scale)> _known = [];
    private readonly Dictionary<(string, bool, bool), PdfFontMeasure?> _measures = [];
    private readonly Dictionary<string, string> _missing = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="installed">Las letras del equipo; <c>null</c> si no se saben: entonces solo cuenta el nombre.</param>
    /// <param name="letters">Las del PDF.</param>
    public FontMatcher(PdfFonts? installed, IEnumerable<PdfGlyph> letters)
    {
        _installed = installed;
        _names = (installed?.Families ?? []).Concat(Office).GroupBy(Bare, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _letters = installed is null ? Array.Empty<PdfGlyph>().ToLookup(g => g.Font) : letters.ToLookup(g => g.Font);
    }

    /// <summary>Las letras del PDF que no están en el equipo, con la que se ven.</summary>
    public ImmutableDictionary<string, string> Missing => _missing.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>El tipo de letra con el que se ve uno del PDF.</summary>
    public string Family(PdfFont font) => Match(font).Family;

    /// <summary>Lo que se ensanchan o estrechan las letras para medir lo que en el PDF; <c>null</c> si ya lo miden.</summary>
    public double? Scale(PdfFont font) => Match(font).Scale;

    /// <summary>Lo que mide de alto una fórmula al componerla, en veces su letra; <c>null</c> si no se sabe.</summary>
    public double? FormulaHeight(string latex) => _installed?.FormulaHeight?.Invoke(latex);

    /// <summary>¿Tiene nombre propio, o es uno que puso el programa que hizo el PDF?</summary>
    public static bool IsNamed(PdfFont font) => Bare(font.Name).Length > 4 && !Anonymous.IsMatch(font.Name);

    /// <summary>Lo que un renglón sencillo sube y baja de su línea base, respecto al tamaño de la letra.</summary>
    public (double Above, double Below) MetricsOf(string? family, bool bold) =>
        family is not null && !FontMetrics.Knows(family) && Measure(family, bold, false) is { } own ? (own.Above, own.Below) : FontMetrics.Of(family, bold);

    private (string Family, double? Scale) Match(PdfFont font)
    {
        if (_known.TryGetValue(font, out var known))
        {
            return known;
        }

        if (TeXFonts.Of(font) is { } modern)
        {
            return _known[font] = (modern.Family, null);
        }

        return _known[font] = Named(font) is { } own ? (own, null) : Similar(font);
    }

    private PdfFontMeasure? Measure(string family, bool bold, bool italic) =>
        _measures.TryGetValue((family, bold, italic), out var known) ? known : _measures[(family, bold, italic)] = _installed?.Measure(family, bold, italic);

    /// <summary>La misma letra, por su nombre: entero o sin lo que dice su estilo.</summary>
    private string? Named(PdfFont font)
    {
        var name = Bare(font.Name);
        for (var before = string.Empty; before != name;)
        {
            if (_names.TryGetValue(name, out var family))
            {
                return family;
            }

            before = name;
            name = Style.Replace(name, string.Empty);
        }

        // «Helvetica» es la Arial de otros programas, y estas de Linux son copias exactas de las de Office.
        return name.ToUpperInvariant() switch
        {
            "HELVETICA" or "LIBERATIONSANS" or "ARIMO" or "NIMBUSSANL" or "NIMBUSSANS" or "TEXGYREHEROS" => "Arial",
            "TIMES" or "LIBERATIONSERIF" or "TINOS" or "NIMBUSROMNO9L" or "NIMBUSROMAN" or "TEXGYRETERMES" or "TIMESNEWROMANPS" => "Times New Roman",
            "COURIER" or "LIBERATIONMONO" or "COUSINE" or "NIMBUSMONL" or "NIMBUSMONOPS" or "TEXGYRECURSOR" or "COURIERNEWPS" => "Courier New",
            "CARLITO" => "Calibri",
            "CALADEA" => "Cambria",
            "GELASIO" => "Georgia",
            _ => null,
        };
    }

    /// <summary>La que más se parece. Se sabe por el ancho de sus letras; si son pocas o no se saben las del equipo, por su nombre.</summary>
    private (string Family, double? Scale) Similar(PdfFont font)
    {
        var usual = Usual(font);
        var widths = _letters[font].Where(g => g.Text.Length == 1 && g.Size > 0 && char.IsLetterOrDigit(g.Text[0])).GroupBy(g => g.Text, StringComparer.Ordinal)
            .Select(g => (Letter: g.Key, Count: Math.Sqrt(g.Count()), Width: g.Select(l => (l.Right - l.Left) / l.Size).Order().ElementAt(g.Count() / 2))).ToList();
        var all = _letters[font].Where(g => g.Text.Length == 1 && g.Size > 0 && !char.IsWhiteSpace(g.Text[0])).GroupBy(g => g.Text, StringComparer.Ordinal)
            .Select(g => (Letter: g.Key, Count: g.Count(), Width: g.Sum(l => (l.Right - l.Left) / l.Size))).ToList();
        var best = (Family: usual, Scale: 1d, Error: double.MaxValue);
        if (!font.Monospaced && widths.Count >= LeastLetters)
        {
            foreach (var family in Substitutes.Where(f => Serifs.Contains(f) == Serifs.Contains(usual)))
            {
                if (Measure(family, font.Bold, font.Italic) is not { } measure)
                {
                    continue;
                }

                var pairs = widths.Select(w => (w.Count, w.Width, Own: measure.Advance(w.Letter))).Where(w => w.Own > 0).ToList();
                if (pairs.Count < widths.Count * 0.8)
                {
                    continue;
                }

                // El ancho sale de todo lo escrito, con sus signos y tantas veces como está: un renglón tiene que medir lo mismo.
                var known = all.Select(a => (a.Width, Own: a.Count * measure.Advance(a.Letter))).Where(a => a.Own > 0).ToList();
                var scale = known.Sum(a => a.Width) / known.Sum(a => a.Own!.Value);
                var error = (pairs.Sum(p => p.Count * Math.Abs(p.Width - (p.Own!.Value * scale))) / pairs.Sum(p => p.Count * p.Width)) + (Math.Abs(1 - scale) * 0.5);
                if (error < best.Error)
                {
                    best = (family, scale, error);
                }
            }
        }

        if (_installed is not null && IsNamed(font) && !ParagraphReader.MathFont.IsMatch(font.Name))
        {
            _missing[Readable(Style.Replace(Bare(font.Name), string.Empty))] = best.Family;
        }

        // Word guarda el ancho en un tanto por ciento entero.
        return (best.Family, Math.Abs(1 - best.Scale) > SameWidth && best.Scale is > 0.75 and < 1.35 ? Math.Round(best.Scale, 2) : null);
    }

    /// <summary>La que se pone cuando solo se sabe el nombre.</summary>
    private static string Usual(PdfFont font)
    {
        bool Has(params ReadOnlySpan<string> words)
        {
            foreach (var word in words)
            {
                if (font.Name.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        return Has("Charter", "Utopia") ? "Cambria"
            : Has("Palatino", "Pagella", "Palladio") ? "Palatino Linotype"
            : Has("Bookman", "Bonum") ? "Bookman Old Style"
            : font.Monospaced ? "Courier New"
            : font.Serif || TeXRoman.IsMatch(font.Name) ? "Times New Roman" : "Arial";
    }

    private static string Bare(string name) => string.Concat(name.Where(char.IsLetterOrDigit));

    /// <summary>«OpenSans» como se escribe: «Open Sans».</summary>
    private static string Readable(string name) => Words.Replace(name, " ");

    /// <summary>Lo que un nombre dice del peso, la inclinación y el formato de la letra.</summary>
    [GeneratedRegex("(PSMT|MT|PS|Std|Pro|Roman|Regular|Normal|Book|Medium|Demi|Semi|Extra|Ultra|Bold|Light|Thin|Black|Heavy|Italic|Oblique|Ital|VariableFont|wght)$", RegexOptions.IgnoreCase)]
    private static partial Regex Style { get; }

    [GeneratedRegex(@"^(CIDFont|Font|F|T|TT|C\d_|R|g_|Type3|Unnamed|cid)[\W_]*[\dF+]*$", RegexOptions.IgnoreCase)]
    private static partial Regex Anonymous { get; }

    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
    private static partial Regex Words { get; }

    [GeneratedRegex("^(CM(?!SS|TT)|LMR|SFR|SFB|KaTeX|NimbusRom)", RegexOptions.IgnoreCase)]
    private static partial Regex TeXRoman { get; }
}
