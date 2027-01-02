using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Formats.Latex;

/// <summary>Una leyenda que se pone en un código: dónde, qué se escribe y qué paquete hace falta.</summary>
public sealed record LatexCaption(int Start, string Text, string? Package);

/// <summary>Leyendas de figuras y tablas en el código: <c>\caption</c> dentro de su entorno, con su etiqueta para citarla.</summary>
public static partial class LatexCaptions
{
    /// <summary>¿Está ese sitio en una tabla? Para proponer una cosa u otra.</summary>
    public static bool IsTable(string code, int at)
    {
        ArgumentNullException.ThrowIfNull(code);
        return Around(code, at, Tables()) is not null;
    }

    /// <summary>
    /// La leyenda para lo que hay en <paramref name="at"/>: dentro de su <c>figure</c> o <c>table</c> o, si no tiene, detrás de su
    /// párrafo con <c>\captionof</c>. <c>null</c> si ya la tiene.
    /// </summary>
    /// <param name="text">Lo que dice; se escribe como texto, no como código.</param>
    public static LatexCaption? For(string code, int at, bool table, string text, bool above)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(text);
        var newLine = code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        text = text.Trim();
        var label = $"\\label{{{LabelFor(code, table, text)}}}";
        var written = text.Contains('\\', StringComparison.Ordinal) || text.Contains('$', StringComparison.Ordinal) ? text : Special().Replace(text, @"\$0");
        if (Around(code, at, Floats()) is var (open, body, close, name))
        {
            if (Captions().IsMatch(code[body..close]))
            {
                return null;
            }

            // En su propia línea, con la sangría de las de dentro.
            var (start, before) = above ? (AfterCentering(code, body, close), true) : (LineStart(code, close), false);
            var indent = Indent(code, open) + "  ";
            var lines = $"{indent}\\caption{{{written}}}{newLine}{indent}{label}";
            return before ? new(start, newLine + lines, null)
                : string.IsNullOrWhiteSpace(code[start..close]) ? new(start, lines + newLine, null)
                : new(close, newLine + lines + newLine + Indent(code, open), null);
        }

        var line = $"\\captionof{{{(table ? "table" : "figure")}}}{{{written}}}{label}";
        var (first, last) = Paragraph(code, at);
        return above ? new(first, line + newLine, "caption") : new(last, newLine + line, "caption");
    }

    /// <summary><c>fig:montaje-final</c>: las primeras palabras, sin acentos y sin repetir una que ya haya.</summary>
    private static string LabelFor(string code, bool table, string text)
    {
        const int words = 3;
        var plain = string.Concat(text.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).ToLowerInvariant();
        var stem = string.Join('-', Words().Matches(plain).Select(m => m.Value).Where(w => w.Length > 3 || char.IsDigit(w[0])).Take(words));
        stem = (table ? "tab:" : "fig:") + (stem.Length > 0 ? stem : "1");
        var label = stem;
        for (var n = 2; code.Contains($"\\label{{{label}}}", StringComparison.Ordinal); n++)
        {
            label = (stem[^1] is '1' && stem.Length == 5 ? stem[..^1] : stem + "-") + n.ToString(CultureInfo.InvariantCulture);
        }

        return label;
    }

    /// <summary>El entorno más interior de esa clase que contiene un sitio: dónde abre, dónde empieza lo de dentro, dónde cierra y su nombre.</summary>
    private static (int Open, int Body, int Close, string Name)? Around(string code, int at, Regex environments)
    {
        (int, int, int, string)? inner = null;
        var open = new Stack<Match>();
        foreach (Match match in environments.Matches(code))
        {
            if (match.Groups["begin"].Success)
            {
                open.Push(match);
            }
            else if (match.Groups["end"].Success && open.TryPeek(out var begin) && begin.Groups["name"].Value == match.Groups["name"].Value)
            {
                open.Pop();
                if (inner is null && begin.Index <= at && at <= match.Index + match.Length)
                {
                    inner = (begin.Index, begin.Index + begin.Length, match.Index, match.Groups["name"].Value);
                }
            }
        }

        return inner;
    }

    private static int AfterCentering(string code, int body, int close) => Centering().Match(code, body, close - body) is { Success: true } match ? match.Index + match.Length : body;

    private static int LineStart(string code, int at) => at == 0 ? 0 : code.LastIndexOf('\n', at - 1) + 1;

    private static string Indent(string code, int at)
    {
        var start = LineStart(code, at);
        var end = start;
        while (end < at && code[end] is ' ' or '\t')
        {
            end++;
        }

        return code[start..end];
    }

    /// <summary>El párrafo de un sitio, con el entorno entero si el sitio está en una tabla.</summary>
    private static (int Start, int End) Paragraph(string code, int at)
    {
        var (start, end) = Around(code, at, Tables()) is { } table ? (table.Open, table.Close) : (at, at);
        start = LineStart(code, start);
        while (start > 0 && LineStart(code, start - 1) is var previous && !Apart(code[previous..(start - 1)]))
        {
            start = previous;
        }

        while (true)
        {
            var stop = code.IndexOf('\n', end);
            if (stop < 0)
            {
                return (start, code.Length);
            }

            var next = code.IndexOf('\n', stop + 1);
            if (Apart(code[(stop + 1)..(next < 0 ? code.Length : next)]))
            {
                return (start, stop > 0 && code[stop - 1] == '\r' ? stop - 1 : stop);
            }

            end = stop + 1;
        }
    }

    /// <summary>Un renglón que no es del párrafo: vacío, o el principio o el final del documento.</summary>
    private static bool Apart(string line) => string.IsNullOrWhiteSpace(line) || line.Contains("\\begin{document}", StringComparison.Ordinal) || line.Contains("\\end{document}", StringComparison.Ordinal);

    [GeneratedRegex(@"\\[\\%]|%[^\n]*|\\(?:(?<begin>begin)|(?<end>end))\{(?<name>figure\*?|table\*?|sidewaysfigure|sidewaystable|wrapfigure|wraptable|subfigure|subtable)\}(?<options>(?<=\\begin\{[^}]*\})(?:\[[^\]]*\]|\{[^{}]*\})*)?")]
    private static partial Regex Floats();

    [GeneratedRegex(@"\\[\\%]|%[^\n]*|\\(?:(?<begin>begin)|(?<end>end))\{(?<name>table\*?|sidewaystable|wraptable|tabular[xy]?\*?|longtable|tblr)\}")]
    private static partial Regex Tables();

    [GeneratedRegex(@"(?<!\\)\\caption(?:of)?\b")]
    private static partial Regex Captions();

    [GeneratedRegex(@"\G\s*\\centering\b")]
    private static partial Regex Centering();

    [GeneratedRegex(@"[&%#_{}~^]")]
    private static partial Regex Special();

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex Words();
}
