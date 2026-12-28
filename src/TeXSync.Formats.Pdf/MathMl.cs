using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Traduce a LaTeX una fórmula en MathML, que es como las guarda Word en sus PDF. Lo que no sabe traducir no se inventa: no hay
/// fórmula.
/// </summary>
internal static class MathMl
{
    public static string? ToLatex(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1 << 20 });
            var latex = Read(XElement.Load(reader, LoadOptions.PreserveWhitespace)).Trim();
            return latex.Length > 0 ? latex : null;
        }
        catch (Exception exception) when (exception is XmlException or UnknownException)
        {
            return null;
        }
    }

    private sealed class UnknownException : Exception;

    private static string Read(XElement e)
    {
        var parts = e.Elements().ToList();
        string At(int i) => i < parts.Count ? Read(parts[i]) : throw new UnknownException();
        string Group(int i) => "{" + At(i).Trim() + "}";
        string All() => string.Concat(parts.Select(Read));
        string Is(string name) => e.Attribute(name)?.Value.Trim() ?? string.Empty;
        switch (e.Name.LocalName)
        {
            case "math" or "mrow" or "mstyle" or "mpadded" or "mtd":
                return Fenced(parts);
            case "semantics":
                return parts.Find(p => p.Name.LocalName == "annotation" && p.Attribute("encoding")?.Value is "application/x-tex" or "TeX" or "LaTeX")?.Value ?? At(0);
            case "mi":
                return Letter(e.Value.Trim(), Is("mathvariant"));
            case "mn":
                return Text(e.Value.Trim());
            case "mo":
                return Text(e.Value.Trim());
            case "mtext" or "ms":
                return string.IsNullOrWhiteSpace(e.Value) ? "\\ " : $"\\text{{{Escape(e.Value)}}}";
            case "mspace":
                return e.Attribute("linebreak") is not null ? string.Empty : "\\ ";
            case "msup":
                return Base(parts, 0) + (At(1).Trim() is ("'" or "''" or "'''") and var prime ? prime : "^" + Group(1));
            case "msub":
                return Base(parts, 0) + "_" + Group(1);
            case "msubsup":
                return Base(parts, 0) + "_" + Group(1) + "^" + Group(2);
            case "munderover":
                return IsLimits(parts[0]) ? Base(parts, 0) + "_" + Group(1) + "^" + Group(2) : $"\\underset{Group(1)}{{\\overset{Group(2)}{Group(0)}}}";
            case "munder":
                return IsLimits(parts[0]) ? Base(parts, 0) + "_" + Group(1)
                    : parts[1].Value.Trim() switch { "_" or "\u0332" or "\u00AF" or "\u005F" => "\\underline" + Group(0), "⏟" => "\\underbrace" + Group(0), _ => $"\\underset{Group(1)}{Group(0)}" };
            case "mover":
                return IsLimits(parts[0]) ? Base(parts, 0) + "^" + Group(1)
                    : parts[1].Value.Trim() switch
                    {
                        "¯" or "‾" or "\u0305" => (At(0).Trim().Length == 1 ? "\\bar" : "\\overline") + Group(0),
                        "⏞" => "\\overbrace" + Group(0),
                        "→" or "⃗" => (At(0).Trim().Length == 1 ? "\\vec" : "\\overrightarrow") + Group(0),
                        "^" or "ˆ" or "\u0302" => (At(0).Trim().Length == 1 ? "\\hat" : "\\widehat") + Group(0),
                        "~" or "˜" or "\u0303" => (At(0).Trim().Length == 1 ? "\\tilde" : "\\widetilde") + Group(0),
                        "." or "˙" or "\u0307" => "\\dot" + Group(0),
                        ".." or "¨" or "\u0308" => "\\ddot" + Group(0),
                        _ => $"\\overset{Group(1)}{Group(0)}",
                    };
            case "mfrac":
                return Is("linethickness") is "0" or "0pt" or "0px" ? $"\\genfrac{{}}{{}}{{0pt}}{{}}{Group(0)}{Group(1)}" : Is("bevelled") == "true" ? $"{Group(0)}/{Group(1)}" : $"\\frac{Group(0)}{Group(1)}";
            case "msqrt":
                return $"\\sqrt{{{All().Trim()}}}";
            case "mroot":
                return $"\\sqrt[{At(1).Trim()}]{Group(0)}";
            case "mfenced":
                var (open, close) = (e.Attribute("open")?.Value ?? "(", e.Attribute("close")?.Value ?? ")");
                var marks = e.Attribute("separators")?.Value ?? ",";
                return Between(open, close, string.Join(marks.Length > 0 ? Text(marks[..1]) : string.Empty, parts.Select(Read)), parts);
            case "mtable":
                return $"\\begin{{matrix}} {Rows(e)} \\end{{matrix}}";
            case "mphantom":
                return $"\\phantom{{{All().Trim()}}}";
            case "menclose" when Is("notation") is "box" or "roundedbox":
                return $"\\boxed{{{All().Trim()}}}";
            default:
                throw new UnknownException();
        }
    }

    /// <summary>Unas piezas seguidas; las que van entre paréntesis altos los llevan del alto de lo que encierran.</summary>
    private static string Fenced(List<XElement> parts)
    {
        // Word pone cada par de paréntesis en su fila: el primero y el último son los suyos.
        if (parts is [{ Name.LocalName: "mo" } open, .. { Count: > 0 } inside, { Name.LocalName: "mo" } close] && IsFence(open.Value.Trim(), "([{|‖⌊⌈⟨") && IsFence(close.Value.Trim(), ")]}|‖⌋⌉⟩"))
        {
            return Between(open.Value.Trim(), close.Value.Trim(), string.Concat(inside.Select(Read)), inside);
        }

        // Una llave sola abre una función a trozos.
        return parts is [{ Name.LocalName: "mo" } brace, var only] && brace.Value.Trim() == "{" && (only.DescendantsAndSelf().FirstOrDefault(d => d.Name.LocalName == "mtable") is { } rows)
            ? $"\\begin{{cases}} {Rows(rows)} \\end{{cases}}" : string.Concat(parts.Select(Read));

        static bool IsFence(string text, string known) => text.Length == 1 && known.Contains(text[0], StringComparison.Ordinal);
    }

    private static string Between(string open, string close, string inside, List<XElement> parts)
    {
        var flat = parts;
        while (flat is [{ Name.LocalName: "mrow" or "mstyle" or "mpadded" } own])
        {
            flat = [.. own.Elements()];
        }

        var kind = (open, close) switch { ("(", ")") => "pmatrix", ("[", "]") => "bmatrix", ("{", "}") => "Bmatrix", ("|", "|") => "vmatrix", ("‖", "‖") => "Vmatrix", ("{", "") => "cases", _ => null };
        if (kind is not null && flat is [{ Name.LocalName: "mtable" } table])
        {
            return $"\\begin{{{kind}}} {Rows(table)} \\end{{{kind}}}";
        }

        var isTall = parts.SelectMany(p => p.DescendantsAndSelf()).Any(d => d.Name.LocalName is "mfrac" or "mtable" or "munderover" or "munder" or "msqrt" or "mroot" or "msubsup");
        return isTall ? $"\\left{Mark(open)}{inside}\\right{Mark(close)}" : (open.Length > 0 ? Text(open) : string.Empty) + inside + (close.Length > 0 ? Text(close) : string.Empty);

        static string Mark(string text) => text.Length == 0 ? "." : text is "⟨" ? "\\langle " : text is "⟩" ? "\\rangle " : text is "‖" ? "\\| " : Text(text);
    }

    private static string Rows(XElement table) => string.Join(@" \\ ", table.Elements().Where(r => r.Name.LocalName is "mtr" or "mlabeledtr").Select(r => string.Join(" & ", r.Elements().Select(c => Read(c).Trim()))));

    private static bool IsLimits(XElement e) => e.Value.Trim() is var text && (FormulaReader.Operators.ContainsKey(text) || text is "lim" or "max" or "min" or "sup" or "inf" or "det" or "gcd");

    /// <summary>Lo que lleva un índice: entre llaves si es más de una pieza.</summary>
    private static string Base(List<XElement> parts, int at)
    {
        if (parts.Count <= at)
        {
            throw new UnknownException();
        }

        var text = Read(parts[at]).Trim();
        return text.Length == 1 || parts[at].Name.LocalName is "mi" or "mn" or "mo" ? text : "{" + text + "}";
    }

    private static string Letter(string text, string variant)
    {
        if (FormulaReader.Functions.Contains(text))
        {
            return $"\\{text} ";
        }

        var (runes, plain) = (text.EnumerateRunes().Count(), Text(text));
        return (variant, runes) switch
        {
            ("normal", 1) when char.IsAsciiLetter(text[0]) => $"\\mathrm{{{plain}}}",
            ("bold", _) => $"\\mathbf{{{plain}}}",
            ("bold-italic", _) => $"\\boldsymbol{{{plain}}}",
            ("double-struck", _) => $"\\mathbb{{{plain}}}",
            ("script", _) => $"\\mathcal{{{plain}}}",
            ("fraktur", _) => $"\\mathfrak{{{plain}}}",
            ("sans-serif", _) => $"\\mathsf{{{plain}}}",
            ("monospace", _) => $"\\mathtt{{{plain}}}",
            (_, > 1) => $"\\mathrm{{{plain}}}",
            _ => plain,
        };
    }

    /// <summary>Unos signos en LaTeX.</summary>
    private static string Text(string text)
    {
        var latex = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            latex.Append(FormulaReader.LatexOf(rune) ?? throw new UnknownException());
        }

        return latex.ToString();
    }

    private static string Escape(string text) => string.Concat(text.Select(c => c is '{' or '}' or '#' or '$' or '%' or '&' or '_' ? "\\" + c : c == '\\' ? "\\textbackslash{}" : c == '^' ? "\\textasciicircum{}" : c == '~' ? "\\textasciitilde{}" : c == '\u00A0' ? "~" : c.ToString()));
}
