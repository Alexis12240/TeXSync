using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Las fórmulas pasan al modelo sin nada que dependa del documento: ni macros suyas ni programación de TeX.
internal sealed partial class LatexReader
{
    /// <summary>Contenido de una fórmula: sin etiquetas ni comentarios y con las macros del usuario expandidas.</summary>
    private string Formula(int at, int end)
    {
        var latex = new StringBuilder(end - at);
        while (at < end)
        {
            if (_s[at] == '%')
            {
                at = LatexLexer.Comment(_s, at, end);
                continue;
            }

            var from = at;
            at = _s[at] == '\\' ? Math.Min(end, at + 2) : at + 1;
            latex.Append(_s, from, at - from);
        }

        return LatexText.TrimFormula(Neutral(Expand(latex.ToString(), 0), math: true));
    }

    /// <summary>
    /// Quita lo que solo significa algo para TeX: las condiciones de modo, los contadores y las órdenes de texto con un
    /// nombre estándar equivalente.
    /// </summary>
    private static string Neutral(string latex, bool math)
    {
        if (!OnlyForTex().IsMatch(latex))
        {
            return latex;
        }

        var result = new StringBuilder(latex.Length);
        for (var at = 0; at < latex.Length;)
        {
            if (latex[at] != '\\')
            {
                math ^= latex[at] == '$';
                result.Append(latex[at++]);
                continue;
            }

            var from = at;
            var name = LatexLexer.Command(latex, at, latex.Length, out at);
            switch (name)
            {
                case "ifmmode":
                    var (alternative, close) = Branches(latex, at);
                    result.Append(Neutral(math ? latex[at..alternative] : alternative < close ? latex[(alternative + "\\else".Length)..close] : string.Empty, math));
                    at = Math.Min(latex.Length, close + "\\fi".Length);
                    break;
                case "label" or "tag" or "nonumber" or "notag" or "xspace" or "-" or "addtocounter" or "setcounter" or "refstepcounter" or "stepcounter" or "linebreak" or "nolinebreak" when math:
                    LatexLexer.Arguments(latex, ref at, latex.Length, name switch
                    {
                        "label" or "refstepcounter" or "stepcounter" => "m",
                        "tag" => "*m",
                        "addtocounter" or "setcounter" => "mm",
                        "linebreak" or "nolinebreak" => "o",
                        _ => string.Empty,
                    });
                    break;
                case "eqno" or "leqno" when math: // Lo que queda es el número.
                    return result.ToString();
                case "mbox" or "hbox" or "text" or "textrm" or "textnormal" or "textbf" or "textit" or "textsf" when math:
                    result.Append(name is "mbox" or "hbox" ? "\\text" : "\\" + name);
                    if (LatexLexer.Arguments(latex, ref at, latex.Length, "m")[0] is { } text)
                    {
                        result.Append('{').Append(Neutral(latex[text], math: false)).Append('}');
                    }

                    break;
                case "ensuremath" when math:
                    break; // Su argumento se queda entre llaves.
                case "ensuremath":
                    result.Append('$').Append(LatexLexer.Arguments(latex, ref at, latex.Length, "m")[0] is { } formula ? Neutral(latex[formula], math: true) : string.Empty).Append('$');
                    break;
                case "multicolumn" when math:
                    var cell = LatexLexer.Arguments(latex, ref at, latex.Length, "mmm");
                    result.Append(cell[2] is { } content ? Neutral(latex[content], math) : string.Empty);
                    if (cell[0] is { } span && int.TryParse(latex[span], out var columns))
                    {
                        result.Insert(result.Length, " & ", Math.Clamp(columns - 1, 0, 50));
                    }

                    break;
                default:
                    result.Append(latex, from, at - from);
                    break;
            }
        }

        return result.ToString();
    }

    /// <summary>Dónde están el <c>\else</c> y el <c>\fi</c> de una condición; sin <c>\else</c>, los dos son el <c>\fi</c>.</summary>
    private static (int Else, int End) Branches(string latex, int at)
    {
        int? alternative = null;
        var depth = 0;
        while (at < latex.Length)
        {
            if (latex[at] != '\\')
            {
                at++;
                continue;
            }

            var from = at;
            var name = LatexLexer.Command(latex, at, latex.Length, out at);
            if (name == "else" && depth == 0)
            {
                alternative ??= from;
            }
            else if (name == "fi" && depth-- == 0)
            {
                return (alternative ?? from, from);
            }
            else if (name.StartsWith("if", StringComparison.Ordinal) && name != "iff")
            {
                depth++;
            }
        }

        return (alternative ?? latex.Length, latex.Length);
    }

    [GeneratedRegex(@"\\(?:ifmmode|label|tag|nonumber|notag|xspace|-|addtocounter|setcounter|refstepcounter|stepcounter|nolinebreak|linebreak|eqno|leqno|mbox|hbox|text(?:rm|normal|bf|it|sf)?|ensuremath|multicolumn)(?![a-zA-Z])")]
    private static partial Regex OnlyForTex();

    /// <summary>La fórmula que es todo el contenido de una macro (<c>\newcommand\pt{\ensuremath{p_T}}</c>); <c>null</c> si tiene algo más.</summary>
    private static string? WholeFormula(string expanded)
    {
        var text = expanded.Trim();
        text = text.EndsWith("\\xspace", StringComparison.Ordinal) ? text[..^"\\xspace".Length].TrimEnd() : text;
        const string ensure = "\\ensuremath{";
        var content = text.StartsWith(ensure, StringComparison.Ordinal) && LatexLexer.CloseBrace(text, ensure.Length - 1, text.Length) == text.Length - 1 ? text[ensure.Length..^1]
            : text.Length > 2 && text[0] == '$' && text[1] != '$' && text.IndexOf('$', 1) == text.Length - 1 ? text[1..^1] : null;
        return string.IsNullOrWhiteSpace(content) ? null : LatexText.TrimFormula(Neutral(content, math: true));
    }

    /// <summary>Una macro corta con texto y fórmula (<c>fb$^{-1}$</c>) como una sola fórmula, para que se vean los índices.</summary>
    private static string? MixedFormula(string expanded)
    {
        var parts = expanded.Length is > 2 and < 200 && !expanded.Contains("\\$", StringComparison.Ordinal) ? expanded.Split('$') : [];
        if (parts.Length < 3 || parts.Length % 2 == 0 || parts.Where((part, i) => i % 2 == 1 && string.IsNullOrWhiteSpace(part)).Any())
        {
            return null;
        }

        var latex = new StringBuilder();
        for (var i = 0; i < parts.Length; i++)
        {
            var text = i % 2 == 1 ? parts[i] : LatexLexer.PlainText(parts[i], 0, parts[i].Length);
            latex.Append(i % 2 == 1 ? text : text.Length == 0 ? string.Empty
                : "\\text{" + (char.IsWhiteSpace(parts[i][0]) ? " " : string.Empty) + LatexWriter.Escape(text) + (char.IsWhiteSpace(parts[i][^1]) ? " " : string.Empty) + "}");
        }

        return latex.ToString();
    }

    /// <summary>
    /// Macros de los paquetes que acompañan al documento en su carpeta. Solo las que son una abreviatura: la programación
    /// de los estilos de revista redefine órdenes que el lector ya conoce.
    /// </summary>
    private void ReadLocalPackages()
    {
        if (_source.Directory is not { } directory)
        {
            return;
        }

        foreach (var name in Packages().Matches(_s).SelectMany(m => m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Distinct(StringComparer.Ordinal))
        {
            if (name.AsSpan().ContainsAnyExcept(PackageName) || Path.Combine(directory, name + ".sty") is var path && (!File.Exists(path) || new FileInfo(path).Length > 1_000_000))
            {
                continue;
            }

            var other = new LatexReader(Decode(File.ReadAllBytes(path)).Text, _source.Encoding, null);
            other.ReadDefinitions();
            foreach (var (macro, definition) in other._macros)
            {
                if (!Programming().IsMatch(definition.Body))
                {
                    Define(macro, definition);
                }
            }

            foreach (var (color, value) in other._colors)
            {
                _colors[color] = value;
            }
        }
    }

    private static readonly System.Buffers.SearchValues<char> PackageName =
        System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_./");

    [GeneratedRegex(@"(?m)^[^%\n]*\\(?:usepackage|RequirePackage)\s*(?:\[[^\]]*\])?\s*\{([^}]*)\}")]
    private static partial Regex Packages();

    [GeneratedRegex(@"@|\\(?:def|gdef|edef|let|csname|expandafter|global|begingroup|par|vskip|newpage|clearpage|halign|begin|end|if(?!mmode|f(?![a-zA-Z])))(?![a-z]*mmode)")]
    private static partial Regex Programming();
}
