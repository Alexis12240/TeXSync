using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Traduce una ecuación de Word (<c>m:oMath</c> o <c>m:oMathPara</c>) a LaTeX (ADR-0024). Si encuentra una
/// estructura que no sabe traducir devuelve <c>null</c> y la ecuación se conserva sin editar.
/// </summary>
internal static class OmmlToLatex
{
    public const string MathNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/math";

    private static readonly XNamespace M = MathNamespace;
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>LaTeX de la ecuación, o <c>null</c> si contiene algo que aún no se traduce.</summary>
    public static string? Convert(XElement math)
    {
        try
        {
            var output = new Latex();
            if (math.Name == M + "oMathPara")
            {
                var lines = math.Elements(M + "oMath").ToList();
                if (lines.Count == 1)
                {
                    Sequence(lines[0], output);
                }
                else
                {
                    output.Append("\\begin{gathered}");
                    for (var i = 0; i < lines.Count; i++)
                    {
                        output.Append(i == 0 ? " " : " \\\\ ");
                        Sequence(lines[i], output);
                    }

                    output.Append(" \\end{gathered}");
                }
            }
            else
            {
                Sequence(math, output);
            }

            return LatexText.TrimFormula(output.ToString());
        }
        catch (UnsupportedMathException)
        {
            return null;
        }
    }

    /// <summary>Lado al que Word lleva una ecuación de bloque; <c>null</c> si va centrada.</summary>
    public static ParagraphAlignment? SideOf(XElement math) => math.Element(M + "oMathParaPr")?.Element(M + "jc")?.Attribute(M + "val")?.Value switch
    {
        "left" => ParagraphAlignment.Left,
        "right" => ParagraphAlignment.Right,
        _ => null,
    };

    /// <summary>
    /// Quita de una ecuación de bloque sus números (lo que sigue a <c>#</c> en cada renglón de una matriz de ecuación) y
    /// los devuelve, uno por renglón; vacío si no tiene ninguno.
    /// </summary>
    public static ImmutableArray<EquationNumber?> TakeNumbers(XElement math)
    {
        if (math.Name != M + "oMathPara")
        {
            return [];
        }

        var numbers = ImmutableArray.CreateBuilder<EquationNumber?>();
        foreach (var line in math.Elements(M + "oMath").ToList())
        {
            var content = line.Elements().Where(e => e.Name.Namespace == M).ToList();
            if (content is not [var array] || array.Name != M + "eqArr")
            {
                numbers.Add(null);
                continue;
            }

            var rows = array.Elements(M + "e").ToList();
            var taken = rows.Select(TakeNumber).ToList();
            if (rows.Count == 1 && taken[0] is not null)
            {
                array.ReplaceWith(rows[0].Elements());
            }

            numbers.AddRange(rows.Count > 1 && taken.TrueForAll(n => n is null) ? [null] : taken);
        }

        return numbers.Any(n => n is not null) ? numbers.ToImmutable() : [];
    }

    private static EquationNumber? TakeNumber(XElement row)
    {
        if (row.Elements(M + "r").FirstOrDefault(r => r.Elements(M + "t").Any(t => t.Value.Contains('#'))) is not { } hash)
        {
            return null;
        }

        var split = hash.Elements(M + "t").First(t => t.Value.Contains('#'));
        var at = split.Value.IndexOf('#');
        var text = new StringBuilder(split.Value[(at + 1)..]);
        var instruction = new StringBuilder();
        var marks = new List<(string Id, string Name, int Start, int End)>();
        var inInstruction = false;
        foreach (var node in hash.ElementsAfterSelf().ToList())
        {
            foreach (var e in node.DescendantsAndSelf())
            {
                if (e.Name == M + "t" && !inInstruction)
                {
                    text.Append(e.Value);
                }
                else if (e.Name == W + "fldChar")
                {
                    inInstruction = e.Attribute(W + "fldCharType")?.Value == "begin";
                }
                else if (e.Name == W + "instrText")
                {
                    instruction.Append(e.Value);
                }
                else if (e.Name == W + "bookmarkStart" && e.Attribute(W + "name")?.Value is { } name)
                {
                    marks.Add((e.Attribute(W + "id")?.Value ?? string.Empty, name, text.Length, -1));
                }
                else if (e.Name == W + "bookmarkEnd" && marks.FindLastIndex(m => m.Id == e.Attribute(W + "id")?.Value) is >= 0 and var open)
                {
                    marks[open] = marks[open] with { End = text.Length };
                }
            }

            node.Remove();
        }

        if (at == 0)
        {
            hash.Remove();
        }
        else
        {
            split.Value = split.Value[..at];
        }

        static string Bare(string text) => text.Trim().TrimStart('(').TrimEnd(')');
        var visible = text.ToString();
        var number = Bare(visible);
        var field = FieldCode.Parse(instruction.ToString())!;
        var automatic = instruction.ToString().Contains("SEQ", StringComparison.OrdinalIgnoreCase);
        var part = automatic && number.Length > 1 && number[^1] is >= 'a' and <= 'z' && char.IsDigit(number[^2]) ? number[^1] - 'a' + 1 : 0;
        string? Mark(string marked) => marks.Find(m => Bare(visible[m.Start..(m.End < 0 ? visible.Length : m.End)]) == marked).Name;
        return new EquationNumber(number, Mark(number))
        {
            Automatic = automatic,
            Within = field.Value('s') is { } level && int.TryParse(level, NumberStyles.Integer, CultureInfo.InvariantCulture, out var within) ? Math.Clamp(within, 0, 9) : 0,
            Part = part,
            Group = part > 0 ? Mark(number[..^1]) : null,
        };
    }

    /// <summary>Escribe los hijos de un argumento (<c>m:e</c>, <c>m:num</c>...) o de <c>m:oMath</c>.</summary>
    private static void Sequence(XElement parent, Latex output, bool alignment = false)
    {
        foreach (var child in parent.Elements())
        {
            Element(child, output, alignment);
        }
    }

    private static void Element(XElement e, Latex output, bool alignment)
    {
        if (e.Name.Namespace != M)
        {
            // Propiedades de Word, marcas de revisión, marcadores: no son parte de la fórmula.
            if (e.Name == W + "r" || e.Name.LocalName is "ins" or "smartTag" or "customXml")
            {
                throw new UnsupportedMathException();
            }

            return;
        }

        switch (e.Name.LocalName)
        {
            case "r":
                Run(e, output, alignment);
                break;
            case "f":
                Fraction(e, output);
                break;
            case "sSup":
                Base(Arg(e, "e"), output);
                Superscript(e, output);
                break;
            case "sSub":
                Base(Arg(e, "e"), output);
                output.Append("_").Append(Group(Arg(e, "sub")));
                break;
            case "sSubSup":
                Base(Arg(e, "e"), output);
                output.Append("_").Append(Group(Arg(e, "sub")));
                Superscript(e, output);
                break;
            case "sPre":
                output.Append("{}_").Append(Group(Arg(e, "sub"))).Append("^").Append(Group(Arg(e, "sup")));
                output.Append(Group(Arg(e, "e")));
                break;
            case "rad":
                Radical(e, output);
                break;
            case "nary":
                Nary(e, output);
                break;
            case "d":
                Delimiter(e, output);
                break;
            case "m":
                Matrix(e, "matrix", output);
                break;
            case "eqArr":
                Rows(e, "aligned", output);
                break;
            case "func":
                Function(e, output);
                break;
            case "limLow":
                Limit(e, output, lower: true);
                break;
            case "limUpp":
                Limit(e, output, lower: false);
                break;
            case "acc":
                Accent(e, output);
                break;
            case "bar":
                output.Append(Property(e, "barPr", "pos") == "top" ? "\\overline" : "\\underline").Append(Group(Arg(e, "e"), always: true));
                break;
            case "groupChr":
                GroupCharacter(e, output);
                break;
            case "borderBox":
                output.Append("\\boxed").Append(Group(Arg(e, "e"), always: true));
                break;
            case "box":
                output.Append(Group(Arg(e, "e"), always: true));
                break;
            case "phant":
                output.Append(Property(e, "phantPr", "show") is "1" or "on" or "true" ? Group(Arg(e, "e"), always: true) : "\\phantom" + Group(Arg(e, "e"), always: true));
                break;
            case "e" or "oMath":
                Sequence(e, output, alignment);
                break;
            case "ctrlPr" or "argPr" or "oMathParaPr":
                break;
            default:
                throw new UnsupportedMathException();
        }
    }

    /// <summary>Texto de un <c>m:r</c>, con su estilo (<c>\mathrm</c>, <c>\mathbf</c>, <c>\text</c>...).</summary>
    private static void Run(XElement run, Latex output, bool alignment)
    {
        var text = string.Concat(run.Elements(M + "t").Select(t => t.Value));
        if (run.Elements().Any(c => c.Name.Namespace == W && c.Name.LocalName is "br" or "tab" or "drawing"))
        {
            throw new UnsupportedMathException();
        }

        if (text.Length == 0)
        {
            return;
        }

        var properties = run.Element(M + "rPr");
        if (properties?.Element(M + "nor") is { } normal && normal.Attribute(M + "val")?.Value is not ("0" or "off" or "false"))
        {
            output.Append("\\text{").Append(EscapeText(text)).Append("}");
            return;
        }

        var style = properties?.Element(M + "sty")?.Attribute(M + "val")?.Value;
        var script = properties?.Element(M + "scr")?.Attribute(M + "val")?.Value;
        var wrapper = script switch
        {
            "double-struck" => "\\mathbb",
            "script" => "\\mathcal",
            "fraktur" => "\\mathfrak",
            "sans-serif" => style is "b" or "bi" ? "\\mathbf" : "\\mathsf",
            "monospace" => "\\mathtt",
            _ => style switch
            {
                "p" when text.Any(char.IsLetter) => "\\mathrm",
                "b" => "\\mathbf",
                "bi" => "\\boldsymbol",
                _ => null,
            },
        };

        // Una palabra en romana que LaTeX tiene como función (lim, max...) se escribe como tal.
        if (style == "p" && script is null && MathSymbols.Functions.Contains(text))
        {
            output.Append("\\" + text);
            return;
        }

        if (wrapper == "\\mathrm")
        {
            // Los signos y espacios de los extremos van fuera: dentro del grupo pierden el espacio que los separa de lo de al lado.
            var (from, to) = (0, text.Length);
            while (IsSign(text[from]))
            {
                from++;
            }

            while (IsSign(text[to - 1]))
            {
                to--;
            }

            output.Append(Escape(text[..from], alignment)).Append(wrapper).Append("{").Append(Escape(text[from..to], alignment)).Append("}").Append(Escape(text[to..], alignment));
        }
        else if (wrapper is not null)
        {
            output.Append(wrapper).Append("{").Append(Escape(text, alignment)).Append("}");
        }
        else
        {
            output.Append(Escape(text, alignment));
        }
    }

    private static bool IsSign(char c) => c is ' ' or '+' or '-' or '−' or '=' or '·' or '⋅' or '∙' or '×' or '≈' or '±' or ',' or ';';

    private static void Fraction(XElement e, Latex output)
    {
        var numerator = Group(Arg(e, "num"), always: true);
        var denominator = Group(Arg(e, "den"), always: true);
        switch (Property(e, "fPr", "type"))
        {
            case "lin":
                output.Append(Group(Arg(e, "num"))).Append("/").Append(Group(Arg(e, "den")));
                break;
            case "skw":
                output.Append("{}^").Append(numerator).Append("/_").Append(denominator);
                break;
            case "noBar":
                output.Append("\\genfrac{}{}{0pt}{}").Append(numerator).Append(denominator);
                break;
            default:
                output.Append("\\frac").Append(numerator).Append(denominator);
                break;
        }
    }

    private static void Radical(XElement e, Latex output)
    {
        output.Append("\\sqrt");
        var degree = Arg(e, "deg");
        if (!IsOn(e.Element(M + "radPr")?.Element(M + "degHide")) && Render(degree) is { Length: > 0 } index)
        {
            output.Append("[").Append(index).Append("]");
        }

        output.Append(Group(Arg(e, "e"), always: true));
    }

    private static void Nary(XElement e, Latex output)
    {
        var properties = e.Element(M + "naryPr");
        var symbol = properties?.Element(M + "chr")?.Attribute(M + "val")?.Value ?? "∫";
        if (!MathSymbols.Nary.TryGetValue(symbol, out var command))
        {
            throw new UnsupportedMathException();
        }

        output.Append("\\" + command);
        var integral = command.Contains("int", StringComparison.Ordinal);
        var location = properties?.Element(M + "limLoc")?.Attribute(M + "val")?.Value;
        if (location == "undOvr" && integral)
        {
            output.Append("\\limits");
        }
        else if (location == "subSup" && !integral)
        {
            output.Append("\\nolimits");
        }

        if (!IsOn(properties?.Element(M + "subHide")) && Render(Arg(e, "sub")) is { Length: > 0 } sub)
        {
            output.Append("_").Append(Wrap(sub));
        }

        if (!IsOn(properties?.Element(M + "supHide")) && Render(Arg(e, "sup")) is { Length: > 0 } sup)
        {
            output.Append("^").Append(Wrap(sup));
        }

        output.Append(Group(Arg(e, "e"), always: true));
    }

    private static void Delimiter(XElement e, Latex output)
    {
        var properties = e.Element(M + "dPr");
        var open = properties?.Element(M + "begChr")?.Attribute(M + "val")?.Value ?? "(";
        var close = properties?.Element(M + "endChr")?.Attribute(M + "val")?.Value ?? ")";
        var separator = properties?.Element(M + "sepChr")?.Attribute(M + "val")?.Value ?? "|";
        var items = e.Elements(M + "e").ToList();

        // Las matrices y los casos de Word son un delimitador alrededor de una matriz o de un eqArr.
        if (items.Count == 1 && items[0].Elements().Where(c => c.Name.Namespace == M && c.Name.LocalName != "ctrlPr").ToList() is [var only])
        {
            var environment = (open, close) switch
            {
                ("(", ")") => "pmatrix",
                ("[", "]") => "bmatrix",
                ("{", "}") => "Bmatrix",
                ("|", "|") => "vmatrix",
                ("‖", "‖") => "Vmatrix",
                _ => null,
            };
            if (only.Name == M + "m" && environment is not null)
            {
                Matrix(only, environment, output);
                return;
            }

            if (only.Name == M + "eqArr" && open == "{" && close == "")
            {
                Rows(only, "cases", output);
                return;
            }
        }

        if (!MathSymbols.Delimiters.TryGetValue(open, out var left) || !MathSymbols.Delimiters.TryGetValue(close, out var right)
            || !MathSymbols.Delimiters.TryGetValue(separator, out var middle))
        {
            throw new UnsupportedMathException();
        }

        // Sin nada alto dentro, los paréntesis son caracteres normales: (x) y no \left( x \right), que añade espacio.
        if (!items.Any(Tall))
        {
            output.Append(left == "." ? string.Empty : left);
            for (var i = 0; i < items.Count; i++)
            {
                if (i > 0)
                {
                    output.Append(middle == "." ? string.Empty : middle);
                }

                Sequence(items[i], output);
            }

            output.Append(right == "." ? string.Empty : right);
            return;
        }

        output.Append("\\left").Append(left).Append(" ");
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
            {
                output.Append(" \\middle").Append(middle).Append(" ");
            }

            Sequence(items[i], output);
        }

        output.Append(" \\right").Append(right);
    }

    /// <summary>Verdadero si el argumento tiene algo más alto que una línea de texto con índices.</summary>
    private static bool Tall(XElement argument) =>
        argument.Descendants().Any(d => d.Name.Namespace == M && d.Name.LocalName is "f" or "nary" or "m" or "eqArr" or "rad"
            or "limLow" or "limUpp" or "groupChr" or "borderBox" or "sSubSup" or "sPre");

    private static void Matrix(XElement m, string environment, Latex output)
    {
        output.Append("\\begin{" + environment + "} ");
        var first = true;
        foreach (var row in m.Elements(M + "mr"))
        {
            if (!first)
            {
                output.Append(" \\\\ ");
            }

            first = false;
            var cell = true;
            foreach (var e in row.Elements(M + "e"))
            {
                if (!cell)
                {
                    output.Append(" & ");
                }

                cell = false;
                Sequence(e, output);
            }
        }

        output.Append(" \\end{" + environment + "}");
    }

    /// <summary>Filas de un <c>m:eqArr</c>; los <c>&amp;</c> de su texto son los puntos de alineación.</summary>
    private static void Rows(XElement array, string environment, Latex output)
    {
        output.Append("\\begin{" + environment + "} ");
        var first = true;
        foreach (var row in array.Elements(M + "e"))
        {
            if (!first)
            {
                output.Append(" \\\\ ");
            }

            first = false;
            Sequence(row, output, alignment: true);
        }

        output.Append(" \\end{" + environment + "}");
    }

    private static void Function(XElement e, Latex output)
    {
        var name = Arg(e, "fName");
        var plain = PlainText(name);
        if (plain is not null && MathSymbols.Functions.Contains(plain))
        {
            output.Append("\\" + plain);
        }
        else if (plain is { Length: > 0 } && plain.All(char.IsLetter))
        {
            output.Append("\\operatorname{" + plain + "}");
        }
        else
        {
            // lim con su límite debajo, u otra construcción: se escribe tal cual.
            Sequence(name!, output);
        }

        output.Append(Group(Arg(e, "e"), always: true));
    }

    private static void Limit(XElement e, Latex output, bool lower)
    {
        var body = Arg(e, "e");
        var limit = Render(Arg(e, "lim")) ?? string.Empty;
        var plain = PlainText(body);
        if (plain is not null && MathSymbols.Functions.Contains(plain))
        {
            output.Append("\\" + plain).Append(lower ? "_" : "^").Append(Wrap(limit));
            return;
        }

        // Las llaves de Word con texto encima o debajo: \underbrace{x}_{texto}.
        if (body?.Elements().Where(c => c.Name.Namespace == M && c.Name.LocalName != "ctrlPr").ToList() is [{ Name.LocalName: "groupChr" } group]
            && GroupCommand(group) is { } brace && brace == (lower ? "\\underbrace" : "\\overbrace"))
        {
            output.Append(brace).Append(Group(Arg(group, "e"), always: true)).Append(lower ? "_" : "^").Append(Wrap(limit));
            return;
        }

        output.Append(lower ? "\\underset" : "\\overset").Append(Wrap(limit)).Append(Group(body, always: true));
    }

    private static void Accent(XElement e, Latex output)
    {
        var symbol = Property(e, "accPr", "chr") ?? "̂";
        var body = Group(Arg(e, "e"), always: true);
        if (!MathSymbols.Accents.TryGetValue(symbol, out var command))
        {
            output.Append("\\overset{").Append(Escape(symbol, false)).Append("}").Append(body);
            return;
        }

        // Sobre más de una letra Word estira el acento: \widehat y \widetilde.
        var wide = (Render(Arg(e, "e")) ?? string.Empty).Length > 1;
        output.Append(command switch
        {
            "hat" when wide => "\\widehat",
            "tilde" when wide => "\\widetilde",
            "bar" when wide => "\\overline",
            _ => "\\" + command,
        }).Append(body);
    }

    private static void GroupCharacter(XElement e, Latex output)
    {
        if (GroupCommand(e) is { } command)
        {
            output.Append(command).Append(Group(Arg(e, "e"), always: true));
            return;
        }

        var symbol = Property(e, "groupChrPr", "chr") ?? "⏟";
        var top = Property(e, "groupChrPr", "pos") == "top";
        output.Append(top ? "\\overset{" : "\\underset{").Append(Escape(symbol, false)).Append("}").Append(Group(Arg(e, "e"), always: true));
    }

    private static string? GroupCommand(XElement group)
    {
        var symbol = Property(group, "groupChrPr", "chr") ?? "⏟";
        var top = Property(group, "groupChrPr", "pos") == "top";
        return (symbol, top) switch
        {
            ("⏟", false) => "\\underbrace",
            ("⏞", true) => "\\overbrace",
            ("⏞", false) => "\\underbrace",
            ("⏟", true) => "\\overbrace",
            _ => null,
        };
    }

    /// <summary>El índice superior; las primas van sin <c>^</c>, que ya lo llevan dentro.</summary>
    private static void Superscript(XElement e, Latex output)
    {
        var text = Render(Arg(e, "sup")) ?? string.Empty;
        var primes = text.Length - text.TrimStart('\'').Length;
        output.Append(text[..primes]);
        if (primes == 0 || primes < text.Length)
        {
            output.Append("^").Append(Wrap(text[primes..].TrimStart()));
        }
    }

    /// <summary>Base de un índice: sin llaves si es un solo símbolo.</summary>
    private static void Base(XElement? argument, Latex output)
    {
        var text = Render(argument) ?? string.Empty;
        output.Append(text.Length == 0 ? "{}" : IsAtom(text) ? text : "{" + text + "}");
    }

    /// <summary>Un argumento como grupo de LaTeX: <c>{…}</c>, o sin llaves si es un solo carácter.</summary>
    private static string Group(XElement? argument, bool always = false)
    {
        var text = Render(argument) ?? string.Empty;
        return always ? "{" + text + "}" : Wrap(text);
    }

    private static string Wrap(string text) => text.Length == 1 && text != "\\" ? text : "{" + text + "}";

    private static bool IsAtom(string text)
    {
        if (text.Length == 1 || (text[0] == '{' && text[^1] == '}' && Balanced(text[1..^1])))
        {
            return true;
        }

        // \alpha o \mathbb{R}: un comando con, como mucho, un grupo que llega hasta el final.
        if (text[0] != '\\')
        {
            return false;
        }

        var end = 1;
        while (end < text.Length && char.IsAsciiLetter(text[end]))
        {
            end++;
        }

        return end > 1 && (end == text.Length || (text[end] == '{' && text[^1] == '}' && Balanced(text[(end + 1)..^1]) && OneGroup(text[end..])));
    }

    /// <summary>Verdadero si <paramref name="text"/> es un único grupo <c>{…}</c> (no <c>{a}{b}</c>).</summary>
    private static bool OneGroup(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            depth += text[i] == '{' ? 1 : text[i] == '}' ? -1 : 0;
            if (depth == 0 && i < text.Length - 1)
            {
                return false;
            }
        }

        return true;
    }

    private static bool Balanced(string text)
    {
        var depth = 0;
        foreach (var c in text)
        {
            depth += c == '{' ? 1 : c == '}' ? -1 : 0;
            if (depth < 0)
            {
                return false;
            }
        }

        return depth == 0;
    }

    private static string? Render(XElement? argument)
    {
        if (argument is null)
        {
            return null;
        }

        var output = new Latex();
        Sequence(argument, output);
        return LatexText.TrimFormula(output.ToString());
    }

    /// <summary>Texto de un argumento que solo tiene texto (para reconocer nombres de función).</summary>
    private static string? PlainText(XElement? argument)
    {
        if (argument is null)
        {
            return null;
        }

        var children = argument.Elements().Where(c => c.Name.Namespace == M && c.Name.LocalName != "ctrlPr").ToList();
        return children.All(c => c.Name == M + "r")
            ? string.Concat(children.SelectMany(r => r.Elements(M + "t")).Select(t => t.Value)).Trim()
            : null;
    }

    private static XElement? Arg(XElement e, string name) => e.Element(M + name);

    private static string? Property(XElement e, string properties, string name) =>
        e.Element(M + properties)?.Element(M + name)?.Attribute(M + "val")?.Value;

    private static bool IsOn(XElement? flag) =>
        flag is not null && flag.Attribute(M + "val")?.Value is null or "1" or "on" or "true";

    /// <summary>Texto matemático: símbolos a comandos y caracteres especiales escapados.</summary>
    private static string Escape(string text, bool alignment)
    {
        var output = new Latex();
        for (var i = 0; i < text.Length;)
        {
            var s = Rune.TryGetRuneAt(text, i, out var rune) ? rune.ToString() : text[i].ToString();
            i += s.Length;
            if (i < text.Length && text[i] == '\u0338')
            {
                i++; // La barra que tacha el símbolo va detrás en Unicode y delante en LaTeX.
                output.Append("\\not");
            }

            if (char.IsWhiteSpace(s, 0) && !MathSymbols.ToCommand.ContainsKey(s))
            {
                // Un espacio que Word guardó dentro de la ecuación se ve: en LaTeX es un espacio explícito.
                output.Append(s == " " ? "\\ " : string.Empty);
                continue;
            }

            output.Append(s switch
            {
                "&" when alignment => " & ",
                "−" => "-",
                "′" => "'",
                "″" => "''",
                "{" or "}" or "#" or "$" or "%" or "&" or "_" => "\\" + s,
                "\\" => "\\backslash ",
                "~" => "\\sim ",
                "^" => "\\wedge ",
                "°" => "^{\\circ}",
                "∗" => "*",
                _ => MathSymbols.ToCommand.TryGetValue(s, out var command) ? "\\" + command : s,
            });
        }

        return output.ToString();
    }

    private static string EscapeText(string text)
    {
        var builder = new StringBuilder();
        foreach (var (at, c) in text.Index())
        {
            builder.Append(c switch
            {
                '-' when at > 0 && text[at - 1] == '-' => "{}-", // Dos guiones de Word no son una raya.
                '–' => "--",
                '—' => "---",
                '‘' => "`",
                '’' => "'",
                '“' => "``",
                '”' => "''",
                '{' or '}' or '#' or '$' or '%' or '&' or '_' => "\\" + c,
                '\\' => "\\textbackslash{}",
                '~' => "\\textasciitilde{}",
                '^' => "\\textasciicircum{}",
                '\u2009' => "\\,",
                '\u00A0' => "~",
                '\u202F' => "\\,",
                '\u2005' => "\\;",
                '\u2002' => "\\enspace{}",
                '\u2003' => "\\quad{}",
                _ => c.ToString(CultureInfo.InvariantCulture),
            });
        }

        return builder.ToString();
    }

    /// <summary>Texto LaTeX que separa un comando de la letra siguiente (<c>\alpha x</c>, no <c>\alphax</c>).</summary>
    private sealed class Latex
    {
        private readonly StringBuilder _text = new();

        public Latex Append(string part)
        {
            if (part.Length == 0)
            {
                return this;
            }

            // K_p e, no K_pe: el índice de un carácter no se pega a la letra siguiente.
            var afterScript = _text.Length >= 2 && _text[^2] is '_' or '^';
            if (char.IsAsciiLetter(part[0]) && (EndsWithCommand() || afterScript))
            {
                _text.Append(' ');
            }

            _text.Append(part);
            return this;
        }

        private bool EndsWithCommand()
        {
            var i = _text.Length - 1;
            while (i >= 0 && char.IsAsciiLetter(_text[i]))
            {
                i--;
            }

            return i >= 0 && i < _text.Length - 1 && _text[i] == '\\';
        }

        public override string ToString() => _text.ToString();
    }

    private sealed class UnsupportedMathException : Exception;
}
