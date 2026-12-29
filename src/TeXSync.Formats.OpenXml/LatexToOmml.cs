using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Traduce LaTeX a una ecuación de Word (OMML) para las ecuaciones nuevas o editadas (ADR-0024). Entiende lo
/// que produce <see cref="OmmlToLatex"/> y el LaTeX habitual; un comando desconocido se escribe como texto,
/// así que nunca se pierden caracteres.
/// </summary>
internal sealed partial class LatexToOmml
{
    private static readonly XNamespace M = OmmlToLatex.MathNamespace;

    private static readonly HashSet<string> Relations = new(StringComparer.Ordinal)
    {
        "=", "<", ">", "+", "-", "±", "∓", ",", ";", "≤", "≥", "≠", "≈", "≡", "∼", "≃", "≅", "∝", "→", "←", "⇒", "⇐", "⇔", "↔", "∈", "∉", "⊂", "⊃", "⊆", "⊇",
    };

    private static readonly Dictionary<string, string> AccentCharacters = new(StringComparer.Ordinal)
    {
        ["hat"] = "̂", ["widehat"] = "̂", ["tilde"] = "̃", ["widetilde"] = "̃", ["bar"] = "̅",
        ["dot"] = "̇", ["ddot"] = "̈", ["dddot"] = "⃛", ["acute"] = "́", ["grave"] = "̀",
        ["breve"] = "̆", ["check"] = "̌", ["vec"] = "⃗", ["overrightarrow"] = "⃗",
        ["overleftarrow"] = "⃖", ["overleftrightarrow"] = "⃡", ["mathring"] = "̊",
    };

    private static readonly Dictionary<string, XElement> Styles = new(StringComparer.Ordinal)
    {
        ["mathrm"] = Style("sty", "p"), ["operatorname"] = Style("sty", "p"), ["mathbf"] = Style("sty", "b"),
        ["boldsymbol"] = Style("sty", "bi"), ["bm"] = Style("sty", "bi"), ["mathit"] = Style("sty", "i"),
        ["mathbb"] = Style("scr", "double-struck"), ["mathcal"] = Style("scr", "script"), ["mathscr"] = Style("scr", "script"),
        ["mathfrak"] = Style("scr", "fraktur"), ["mathsf"] = Style("scr", "sans-serif"), ["mathtt"] = Style("scr", "monospace"),
    };

    /// <summary>Declaraciones de letra de TeX, que valen hasta el final del grupo, y la orden con argumento que hace lo mismo.</summary>
    private static readonly Dictionary<string, string> Declarations = new(StringComparer.Ordinal)
    {
        ["rm"] = "mathrm", ["bf"] = "mathbf", ["it"] = "mathit", ["cal"] = "mathcal", ["sf"] = "mathsf", ["tt"] = "mathtt", ["frak"] = "mathfrak", ["mit"] = "mathit", ["sl"] = "mathit",
        ["rmfamily"] = "mathrm", ["bfseries"] = "mathbf", ["itshape"] = "mathit", ["sffamily"] = "mathsf", ["ttfamily"] = "mathtt",
    };

    /// <summary>Órdenes sin equivalente en una ecuación de Word y cuántos argumentos se llevan.</summary>
    private static readonly Dictionary<string, int> Ignored = new(StringComparer.Ordinal)
    {
        ["displaystyle"] = 0, ["textstyle"] = 0, ["scriptstyle"] = 0, ["scriptscriptstyle"] = 0, ["limits"] = 0, ["nolimits"] = 0, ["displaylimits"] = 0, ["nonumber"] = 0, ["notag"] = 0,
        ["big"] = 0, ["Big"] = 0, ["bigg"] = 0, ["Bigg"] = 0, ["bigl"] = 0, ["bigr"] = 0, ["Bigl"] = 0, ["Bigr"] = 0, ["biggl"] = 0, ["biggr"] = 0, ["Biggl"] = 0, ["Biggr"] = 0,
        ["bigm"] = 0, ["Bigm"] = 0, ["biggm"] = 0, ["Biggm"] = 0, ["mathstrut"] = 0, ["strut"] = 0, ["hline"] = 0, ["protect"] = 0, ["relax"] = 0, ["allowbreak"] = 0, ["nobreak"] = 0,
        ["break"] = 0, ["linebreak"] = 0, ["nolinebreak"] = 0, ["newline"] = 0, ["boldmath"] = 0, ["unboldmath"] = 0, ["normalfont"] = 0, ["hfill"] = 0, ["noindent"] = 0,
        ["tiny"] = 0, ["scriptsize"] = 0, ["footnotesize"] = 0, ["small"] = 0, ["normalsize"] = 0, ["large"] = 0, ["Large"] = 0, ["LARGE"] = 0, ["huge"] = 0, ["Huge"] = 0,
        ["color"] = 1, ["label"] = 1, ["vspace"] = 1, ["cline"] = 1, ["vphantom"] = 1,
    };

    private static readonly Dictionary<string, (string Open, string Close)> Matrices = new(StringComparer.Ordinal)
    {
        ["matrix"] = ("", ""), ["array"] = ("", ""), ["smallmatrix"] = ("", ""), ["pmatrix"] = ("(", ")"),
        ["bmatrix"] = ("[", "]"), ["Bmatrix"] = ("{", "}"), ["vmatrix"] = ("|", "|"), ["Vmatrix"] = ("‖", "‖"),
    };

    private static readonly HashSet<string> RowEnvironments = new(StringComparer.Ordinal)
    {
        "aligned", "align", "align*", "alignat", "alignat*", "gathered", "gather", "gather*", "split", "eqnarray", "eqnarray*", "multline", "multline*",
    };

    private readonly string _text;

    /// <summary>Paradas del entorno que contiene la secuencia actual (celda, \right): un operando no las cruza.</summary>
    private Stop _context;
    private int _position;

    private LatexToOmml(string text) => _text = text;

    /// <summary>Elemento <c>m:oMath</c> (o <c>m:oMathPara</c> si es de bloque) con la declaración de su espacio de nombres.</summary>
    public static string Convert(string latex, bool display, ParagraphAlignment? side = null)
    {
        latex = LatexPackages.Expand(latex);
        XElement root;
        if (display)
        {
            root = new XElement(M + "oMathPara", side is null ? null : new XElement(M + "oMathParaPr", Val("jc", side == ParagraphAlignment.Left ? "left" : "right")));
            foreach (var line in DisplayLines(latex))
            {
                root.Add(new XElement(M + "oMath", new LatexToOmml(line).Parse()));
            }
        }
        else
        {
            root = new XElement(M + "oMath", new LatexToOmml(latex).Parse());
        }

        root.Add(new XAttribute(XNamespace.Xmlns + "m", OmmlToLatex.MathNamespace));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// Ecuación de bloque con un número por renglón (XML de lo que va entre los paréntesis, o <c>null</c>): la matriz de
    /// ecuación de ancho completo que crea Word al escribir <c>E=mc^2#(1)</c>.
    /// </summary>
    public static string Convert(string latex, IReadOnlyList<string?> numbers)
    {
        var content = new LatexToOmml(LatexPackages.Expand(latex)).Parse();
        var array = content is [var only] && only.Name == M + "eqArr" && only.Elements(M + "e").Count() == numbers.Count && numbers.Count > 1
            ? only
            : new XElement(M + "eqArr", new XElement(M + "e", content));
        array.AddFirst(new XElement(M + "eqArrPr", Val("maxDist", "1")));
        foreach (var (row, number) in array.Elements(M + "e").Zip(numbers).ToList())
        {
            if (number is not null)
            {
                row.Add(Run("#"), XElement.Parse($"<m:d xmlns:m=\"{OmmlToLatex.MathNamespace}\"><m:e>{number}</m:e></m:d>", LoadOptions.PreserveWhitespace));
            }
        }

        var root = new XElement(M + "oMathPara", new XAttribute(XNamespace.Xmlns + "m", OmmlToLatex.MathNamespace), new XElement(M + "oMath", array));
        return root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Un <c>gathered</c> de primer nivel son varias líneas: una <c>m:oMath</c> por línea, como en Word.</summary>
    private static List<string> DisplayLines(string latex)
    {
        const string begin = "\\begin{gathered}";
        const string end = "\\end{gathered}";
        var trimmed = latex.Trim();
        if (!trimmed.StartsWith(begin, StringComparison.Ordinal) || !trimmed.EndsWith(end, StringComparison.Ordinal))
        {
            return [latex];
        }

        var body = trimmed[begin.Length..^end.Length];
        var rows = SplitTopLevelRows(body);
        return rows.Count > 1 && !body.Contains("\\begin", StringComparison.Ordinal) ? rows : [latex];
    }

    private static List<string> SplitTopLevelRows(string body)
    {
        var rows = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] == '\\' && i + 1 < body.Length && body[i + 1] == '\\' && depth == 0)
            {
                rows.Add(body[start..i]);
                start = i + 2;
                i++;
            }
            else if (body[i] == '\\')
            {
                i++;
            }
            else
            {
                depth += body[i] == '{' ? 1 : body[i] == '}' ? -1 : 0;
            }
        }

        rows.Add(body[start..]);
        return rows;
    }

    private List<XElement> Parse()
    {
        var result = Sequence(Stop.None);
        while (_position < _text.Length)
        {
            // Un } sin pareja se escribe como texto.
            result.Add(Run(_text[_position].ToString()));
            _position++;
            result.AddRange(Sequence(Stop.None));
        }

        return Merge(result);
    }

    [Flags]
    private enum Stop
    {
        None = 0,
        Cell = 1,
        Right = 2,
        Operand = 4,
        Bracket = 8,
    }

    /// <summary>Lee elementos hasta el final, un <c>}</c> o lo que indique <paramref name="stop"/>.</summary>
    private List<XElement> Sequence(Stop stop)
    {
        var outer = _context;
        _context = stop & ~Stop.Operand;
        var items = new List<XElement>();
        var styled = 0;
        XElement? style = null;
        void Close()
        {
            if (style is not null)
            {
                foreach (var run in items.Skip(styled).SelectMany(i => i.DescendantsAndSelf(M + "r")).Where(r => r.Element(M + "rPr") is null))
                {
                    run.AddFirst(new XElement(M + "rPr", new XElement(style)));
                }
            }
        }

        while (true)
        {
            SkipSpaces();
            if (_position >= _text.Length || Peek() == '}')
            {
                break;
            }

            if (Peek() == '\\')
            {
                var start = _position;
                var name = CommandName();
                if (Declarations.TryGetValue(name, out var declared))
                {
                    Close();
                    (styled, style) = (items.Count, Styles[declared]);
                    continue;
                }

                if (name is "over" or "atop" or "choose" && !stop.HasFlag(Stop.Operand))
                {
                    // a \over b: todo lo anterior del grupo sobre todo lo que sigue.
                    Close();
                    style = null;
                    var fraction = new XElement(M + "f", name == "over" ? null : new XElement(M + "fPr", Val("type", "noBar")), new XElement(M + "num", Merge(items)), new XElement(M + "den", Merge(Sequence(stop))));
                    items = [name == "choose" ? Delimited("(", ")", new XElement(M + "e", fraction)) : fraction];
                    break;
                }

                _position = start;
                if (name is "over" or "atop" or "choose")
                {
                    break;
                }
            }

            if (stop.HasFlag(Stop.Bracket) && Peek() == ']')
            {
                break;
            }

            if (stop.HasFlag(Stop.Cell) && (Peek() == '&' || LooksAt("\\\\") || LooksAtCommand("end")))
            {
                break;
            }

            if (stop.HasFlag(Stop.Right) && (LooksAtCommand("right") || LooksAtCommand("middle")))
            {
                break;
            }

            if (stop.HasFlag(Stop.Operand) && items.Count > 0 && AtRelation())
            {
                break;
            }

            var atom = Atom(stop);
            if (atom is null)
            {
                continue;
            }

            items.AddRange(Scripts(atom));
        }

        Close();
        _context = outer;
        return items;
    }

    /// <summary>Añade a un átomo los índices que le siguen (<c>^</c> y <c>_</c>, en cualquier orden).</summary>
    private List<XElement> Scripts(List<XElement> atom)
    {
        XElement? sub = null, sup = null;
        var primes = 0;
        while (true)
        {
            SkipSpaces();
            if (Peek() == '_' && sub is null)
            {
                _position++;
                sub = Argument("sub");
            }
            else if (Peek() == '^' && sup is null)
            {
                _position++;
                sup = Argument("sup");
            }
            else if (Peek() == '\'' && sup is null)
            {
                primes++;
                _position++;
            }
            else
            {
                break;
            }
        }

        if (primes > 0)
        {
            // f'^2 es un solo índice: la prima y el 2.
            sup = new XElement(M + "sup", Merge([Run(new string('′', primes)), .. sup?.Elements() ?? []]));
        }

        if (sub is null && sup is null)
        {
            return atom;
        }

        // Un n-ario o una función con límites recibe los índices dentro.
        if (atom is [{ Name.LocalName: "nary" } nary])
        {
            Replace(nary, "sub", sub);
            Replace(nary, "sup", sup);
            if (sub is not null)
            {
                nary.Element(M + "naryPr")!.Element(M + "subHide")?.Remove();
            }

            if (sup is not null)
            {
                nary.Element(M + "naryPr")!.Element(M + "supHide")?.Remove();
            }

            return atom;
        }

        // En un texto de varios caracteres, el índice es solo del último (como al escribir en Word).
        if (atom is [{ Name.LocalName: "r" } run] && run.Element(M + "t")!.Value is { Length: > 1 } text && !run.Elements(M + "rPr").Any())
        {
            var last = text.EnumerateRunes().Last().ToString();
            return [Run(text[..^last.Length]), .. Scripts([Run(last)], sub, sup)];
        }

        return Scripts(atom, sub, sup);
    }

    private static List<XElement> Scripts(List<XElement> atom, XElement? sub, XElement? sup)
    {
        var e = new XElement(M + "e", atom);
        return [(sub, sup) switch
        {
            (null, { } p) => new XElement(M + "sSup", e, p),
            ({ } b, null) => new XElement(M + "sSub", e, b),
            _ => new XElement(M + "sSubSup", e, sub, sup),
        }];
    }

    private static void Replace(XElement parent, string name, XElement? value)
    {
        if (value is not null)
        {
            parent.Element(M + name)!.ReplaceWith(value);
        }
    }

    /// <summary>Un átomo: un grupo, un comando o un carácter. Devuelve <c>null</c> si no produce nada.</summary>
    private List<XElement>? Atom(Stop stop)
    {
        var c = Peek();
        switch (c)
        {
            case '{':
                _position++;
                var group = Sequence(Stop.None);
                Expect('}');
                return group.Count == 0 ? null : group;
            case '\\':
                return Command(stop);
            case '_' or '^':
                // Índice sin base: base vacía.
                return [];
            case '&':
                _position++;
                return [Run("&")];
            case '~':
                _position++;
                return [Run(" ")];
            case '-':
                _position++;
                return [Run("−")];
            default:
                var rune = System.Text.Rune.GetRuneAt(_text, _position);
                _position += rune.Utf16SequenceLength;
                return [Run(rune.ToString())];
        }
    }

    private List<XElement>? Command(Stop stop)
    {
        var name = CommandName();
        if (name is "\\")
        {
            // Salto de línea fuera de un entorno: no existe en una ecuación de línea.
            return null;
        }

        if (name.Length == 1 && !char.IsLetter(name[0]))
        {
            return name == "|" ? [Run("‖")] : MathSymbols.ToChar.TryGetValue(name, out var space) ? [Run(space)] : [Run(name)];
        }

        switch (name)
        {
            case "frac" or "dfrac" or "tfrac" or "cfrac":
                return [Fraction(null)];
            case "genfrac":
                Argument("e");
                Argument("e");
                var thickness = RawArgument();
                Argument("e");
                return [Fraction(thickness.Trim() is "0pt" or "0" ? "noBar" : null)];
            case "binom" or "dbinom" or "tbinom":
                return [Delimited("(", ")", new XElement(M + "e", Fraction("noBar")))];
            case "sqrt":
                return [Radical()];
            case "left":
                return [LeftRight()];
            case "begin":
                return Environment();
            case "text" or "textrm" or "mbox" or "hbox" or "textnormal" or "textit" or "textbf" or "textsf" or "texttt" or "textsc" or "textsl" or "textup" or "textmd" or "emph":
                return TextArgument();
            case "ensuremath" or "mathrel" or "mathbin" or "mathord" or "mathopen" or "mathclose" or "mathpunct" or "mathinner" or "smash" or "textcolor" or "multicolumn" or "cancel":
                for (var skip = name == "textcolor" ? 1 : name == "multicolumn" ? 2 : 0; skip > 0; skip--)
                {
                    RawArgument();
                }

                return [.. Argument("e").Elements()];
            case "mathop":
                var operation = Argument("e");
                return operation.Elements().All(r => r.Name == M + "r") ? [FunctionFrom(operation.Value)] : [.. operation.Elements()];
            case "hspace" or "hskip" or "kern" or "mkern" or "mskip" or "mspace":
                return Gap();
            case "substack":
                return [new XElement(M + "eqArr", SplitTopLevelRows(Slice()).Select(r => new XElement(M + "e", new LatexToOmml(r).Parse())))];
            case "xrightarrow" or "xleftarrow":
                SkipSpaces();
                if (Peek() == '[')
                {
                    _position++;
                    Sequence(Stop.Bracket);
                    Expect(']');
                }

                var above = Argument("lim");
                return [new XElement(M + "limUpp", new XElement(M + "e", Run(name == "xrightarrow" ? "→" : "←")), above)];
            case "bmod":
                return [TextRun(" mod ")];
            case "pmod":
                var modulus = Argument("e");
                modulus.AddFirst(TextRun("mod "));
                return [Run("\u2003"), Delimited("(", ")", modulus)];
            case "overline":
                return [new XElement(M + "bar", new XElement(M + "barPr", Val("pos", "top")), Argument("e"))];
            case "underline":
                return [new XElement(M + "bar", Argument("e"))];
            case "overbrace":
                return GroupCharacter("⏞", top: true);
            case "underbrace":
                return GroupCharacter("⏟", top: false);
            case "overset" or "stackrel":
                {
                    var over = Argument("lim");
                    return [new XElement(M + "limUpp", Argument("e"), over)];
                }

            case "underset":
                {
                    var under = Argument("lim");
                    return [new XElement(M + "limLow", Argument("e"), under)];
                }

            case "boxed":
                return [new XElement(M + "borderBox", Argument("e"))];
            case "phantom":
                return [new XElement(M + "phant", Argument("e"))];
            case "not":
                var negated = Atom(Stop.None) ?? [];
                return [.. negated, Run("̸")];
            case "backslash":
                return [Run("\\")];
            case "operatorname":
                if (Peek() == '*')
                {
                    _position++; // Con límites debajo: aquí siempre van debajo.
                }

                return [FunctionFrom(RawArgument())];
        }

        if (Ignored.TryGetValue(name, out var ignored))
        {
            if (name is "linebreak" or "nolinebreak" && Peek() == '[')
            {
                _position = _text.IndexOf(']', _position) is > 0 and var close ? close + 1 : _position;
            }

            for (; ignored > 0; ignored--)
            {
                RawArgument();
            }

            return null;
        }

        if (Styles.TryGetValue(name, out var style))
        {
            var content = Argument("e");
            foreach (var run in content.DescendantsAndSelf(M + "r"))
            {
                run.Element(M + "rPr")?.Remove();
                run.AddFirst(new XElement(M + "rPr", new XElement(style)));
            }

            return [.. content.Elements()];
        }

        if (AccentCharacters.TryGetValue(name, out var accent))
        {
            return [new XElement(M + "acc", new XElement(M + "accPr", Val("chr", accent)), Argument("e"))];
        }

        if (MathSymbols.Nary.FirstOrDefault(n => n.Value == name).Key is { } symbol)
        {
            return [Nary(symbol, name.Contains("int", StringComparison.Ordinal))];
        }

        if (MathSymbols.Functions.Contains(name))
        {
            return [FunctionFrom(name)];
        }

        if (MathSymbols.DelimiterNames.TryGetValue(name, out var delimiter))
        {
            return [Run(delimiter)];
        }

        if (MathSymbols.ToChar.TryGetValue(name, out var character))
        {
            return [Run(character)];
        }

        // Comando desconocido: su texto, para no perderlo.
        return [Run("\\" + name)];
    }

    private XElement Fraction(string? type)
    {
        var numerator = Argument("num");
        var denominator = Argument("den");
        return new XElement(M + "f", type is null ? null : new XElement(M + "fPr", Val("type", type)), numerator, denominator);
    }

    private XElement Radical()
    {
        SkipSpaces();
        if (Peek() == '[')
        {
            _position++;
            var degree = new XElement(M + "deg", Merge(Sequence(Stop.Bracket)));
            Expect(']');
            return new XElement(M + "rad", degree, Argument("e"));
        }

        return new XElement(M + "rad", new XElement(M + "radPr", Val("degHide", "1")), new XElement(M + "deg"), Argument("e"));
    }

    private XElement Nary(string symbol, bool integral)
    {
        SkipSpaces();
        var limits = integral ? "subSup" : "undOvr";
        while (LooksAtCommand("limits") || LooksAtCommand("nolimits"))
        {
            limits = CommandName() == "limits" ? "undOvr" : "subSup";
            SkipSpaces();
        }

        // Los índices los pone Scripts; aquí se dejan vacíos y ocultos.
        var properties = new XElement(M + "naryPr", Val("chr", symbol), Val("limLoc", limits), Val("subHide", "1"), Val("supHide", "1"));
        var nary = new XElement(M + "nary", properties, new XElement(M + "sub"), new XElement(M + "sup"), new XElement(M + "e"));
        var withScripts = Scripts([nary]);
        var body = Merge(Sequence(Stop.Operand | _context));
        nary.Element(M + "e")!.Add(body);
        return withScripts[0];
    }

    /// <summary>Función con nombre (<c>\sin</c>, <c>\lim_{x\to 0}</c>, <c>\operatorname{sgn}</c>) y su argumento.</summary>
    private XElement FunctionFrom(string name)
    {
        XElement nameElement = new XElement(M + "r", new XElement(M + "rPr", Style("sty", "p")), new XElement(M + "t", name));
        SkipSpaces();
        if (Peek() == '_')
        {
            _position++;
            nameElement = new XElement(M + "limLow", new XElement(M + "e", nameElement), Argument("lim"));
        }
        else if (Peek() == '^')
        {
            _position++;
            nameElement = new XElement(M + "sSup", new XElement(M + "e", nameElement), Argument("sup"));
        }

        SkipSpaces();
        List<XElement> argument;
        if (Peek() == '(')
        {
            // sin(x): hasta el paréntesis que cierra, como lo haría Word.
            argument = Parenthesized();
        }
        else if (Peek() == '{' || LooksAtCommand("left"))
        {
            argument = Atom(Stop.None) ?? [];
        }
        else
        {
            argument = Merge(Sequence(Stop.Operand | _context));
        }

        return new XElement(M + "func", new XElement(M + "fName", nameElement), new XElement(M + "e", Merge(argument)));
    }

    private List<XElement> Parenthesized()
    {
        var start = _position;
        var depth = 0;
        for (var i = _position; i < _text.Length; i++)
        {
            depth += _text[i] == '(' ? 1 : _text[i] == ')' ? -1 : 0;
            if (depth == 0)
            {
                var inner = new LatexToOmml(_text[(start + 1)..i]).Parse();
                _position = i + 1;
                return [Delimited("(", ")", new XElement(M + "e", inner))];
            }
        }

        _position++;
        return [Run("(")];
    }

    private XElement LeftRight()
    {
        var open = Delimiter();
        var items = new List<XElement>();
        var separator = "|";
        while (true)
        {
            items.Add(new XElement(M + "e", Merge(Sequence(Stop.Right))));
            if (LooksAtCommand("middle"))
            {
                CommandName();
                separator = Delimiter();
                continue;
            }

            break;
        }

        var close = string.Empty;
        if (LooksAtCommand("right"))
        {
            CommandName();
            close = Delimiter();
        }

        return Delimited(open, close, [.. items], separator);
    }

    private static XElement Delimited(string open, string close, XElement e) => Delimited(open, close, [e], "|");

    private static XElement Delimited(string open, string close, XElement[] items, string separator)
    {
        var properties = new XElement(M + "dPr");
        if (open != "(")
        {
            properties.Add(Val("begChr", open));
        }

        if (separator != "|")
        {
            properties.Add(Val("sepChr", separator));
        }

        if (close != ")")
        {
            properties.Add(Val("endChr", close));
        }

        return new XElement(M + "d", properties.HasElements ? properties : null, items);
    }

    /// <summary>Delimitador tras <c>\left</c>, <c>\middle</c> o <c>\right</c>, como carácter de Word.</summary>
    private string Delimiter()
    {
        SkipSpaces();
        if (Peek() == '\\')
        {
            var name = CommandName();
            var latex = "\\" + name;
            return MathSymbols.Delimiters.FirstOrDefault(d => d.Value == latex).Key
                ?? MathSymbols.DelimiterNames.GetValueOrDefault(name) ?? MathSymbols.ToChar.GetValueOrDefault(name, string.Empty);
        }

        if (_position >= _text.Length)
        {
            return string.Empty;
        }

        var character = _text[_position++];
        return character == '.' ? string.Empty : character.ToString();
    }

    private List<XElement> GroupCharacter(string symbol, bool top)
    {
        var body = Argument("e");
        var properties = new XElement(M + "groupChrPr", Val("chr", symbol));
        if (top)
        {
            properties.Add(Val("pos", "top"), Val("vertJc", "bot"));
        }

        var group = new XElement(M + "groupChr", properties, body);
        SkipSpaces();
        if (Peek() == (top ? '^' : '_'))
        {
            _position++;
            var label = Argument("lim");
            return [new XElement(M + (top ? "limUpp" : "limLow"), new XElement(M + "e", group), label)];
        }

        return [group];
    }

    private List<XElement>? Environment()
    {
        var name = RawArgument().Trim();
        if (name == "array")
        {
            RawArgument();
        }

        var rows = new List<List<List<XElement>>>();
        while (true)
        {
            var cells = new List<List<XElement>>();
            while (true)
            {
                cells.Add(Merge(Sequence(Stop.Cell)));
                if (Peek() == '&')
                {
                    _position++;
                    continue;
                }

                break;
            }

            rows.Add(cells);
            if (LooksAt("\\\\"))
            {
                _position += 2;
                SkipSpaces();
                if (LooksAtCommand("end"))
                {
                    break;
                }

                continue;
            }

            break;
        }

        if (LooksAtCommand("end"))
        {
            CommandName();
            RawArgument();
        }

        if (Matrices.TryGetValue(name, out var fence))
        {
            var columns = rows.Max(r => r.Count);
            var matrix = new XElement(M + "m",
                new XElement(M + "mPr", new XElement(M + "mcs", new XElement(M + "mc", new XElement(M + "mcPr", Val("count", columns.ToString(System.Globalization.CultureInfo.InvariantCulture)), Val("mcJc", "center"))))),
                rows.Select(r => new XElement(M + "mr", Enumerable.Range(0, columns).Select(i => new XElement(M + "e", i < r.Count ? r[i] : null)))));
            return fence.Open.Length == 0 && fence.Close.Length == 0 ? [matrix] : [Delimited(fence.Open, fence.Close, new XElement(M + "e", matrix))];
        }

        // Filas alineadas: los & son puntos de alineación dentro del texto de cada fila, como en Word.
        var array = new XElement(M + "eqArr", rows.Select(r => new XElement(M + "e", Merge([.. Interleave(r)]))));
        if (name == "cases")
        {
            return [Delimited("{", string.Empty, new XElement(M + "e", array))];
        }

        return RowEnvironments.Contains(name) || rows.Count > 1 ? [array] : rows[0].SelectMany(c => c).ToList();
    }

    private static IEnumerable<XElement> Interleave(List<List<XElement>> cells)
    {
        for (var i = 0; i < cells.Count; i++)
        {
            if (i > 0)
            {
                yield return Run("&");
            }

            foreach (var item in cells[i])
            {
                yield return item;
            }
        }
    }

    /// <summary>Argumento de un comando como elemento <c>m:{name}</c>: un grupo, un comando o un carácter.</summary>
    private XElement Argument(string name)
    {
        SkipSpaces();
        var content = _position >= _text.Length || Peek() == '}' ? [] : Atom(Stop.None) ?? [];
        return new XElement(M + name, Merge(content));
    }

    /// <summary>El interior de un argumento entre llaves, tal como está escrito.</summary>
    private string Slice()
    {
        SkipSpaces();
        if (Peek() != '{')
        {
            return RawArgument();
        }

        var start = ++_position;
        for (var depth = 1; _position < _text.Length; _position++)
        {
            switch (_text[_position])
            {
                case '\\':
                    _position++;
                    break;
                case '{':
                    depth++;
                    break;
                case '}' when --depth == 0:
                    return _text[start.._position++];
            }
        }

        _position = _text.Length;
        return _text[start..];
    }

    /// <summary>El argumento de <c>\text</c>: texto, y entre <c>$</c> otra vez fórmula.</summary>
    private List<XElement> TextArgument() => new LatexToOmml(Slice()).ReadText();

    /// <summary>
    /// Lee todo como texto normal, con las reglas de LaTeX fuera de las fórmulas: <c>~</c> es un espacio duro, <c>--</c> una raya
    /// corta, los acentos y las comillas se escriben con sus órdenes y varios espacios son uno. Las órdenes que cambian la letra
    /// dejan su contenido.
    /// </summary>
    private List<XElement> ReadText()
    {
        var items = new List<XElement>();
        var text = new StringBuilder();
        while (_position < _text.Length)
        {
            var c = _text[_position];
            var ligature = Ligatures.FirstOrDefault(l => LooksAt(l.Written));
            if (ligature.Written is { } written)
            {
                _position += written.Length;
                text.Append(ligature.Seen);
            }
            else if (char.IsWhiteSpace(c) && c is not ('\u00A0' or '\u202F') && c < '\u2000')
            {
                _position++;
                Space();
            }
            else if (c == '%')
            {
                // Un comentario llega hasta la línea siguiente, sin su sangría.
                _position = _text.IndexOf('\n', _position) is >= 0 and var line ? line + 1 : _text.Length;
                SkipSpaces();
            }
            else if (c == '$')
            {
                var close = _position;
                do
                {
                    close++;
                }
                while (close < _text.Length && (_text[close] != '$' || _text[close - 1] == '\\'));

                Formula(_text[(_position + 1)..Math.Min(close, _text.Length)]);
                _position = close + 1;
            }
            else if (c == '\\')
            {
                TextCommand();
            }
            else
            {
                _position++;
                text.Append(c is '{' or '}' ? string.Empty : c.ToString());
            }
        }

        Flush();
        return items;

        void Space()
        {
            if (text.Length == 0 || text[^1] != ' ')
            {
                text.Append(' ');
            }
        }

        void Flush()
        {
            if (text.Length > 0)
            {
                items.Add(TextRun(text.ToString()));
                text.Clear();
            }
        }

        void Formula(string latex)
        {
            Flush();
            items.AddRange(new LatexToOmml(latex).Parse());
        }

        void TextCommand()
        {
            var name = CommandName();
            if (name == "(")
            {
                var close = _text.IndexOf("\\)", _position, StringComparison.Ordinal);
                Formula(close < 0 ? _text[_position..] : _text[_position..close]);
                _position = close < 0 ? _text.Length : close + 2;
                return;
            }

            if (name == "\\")
            {
                Space(); // Dentro de «\text» un cambio de línea no parte la línea.
                return;
            }

            if (LatexText.Accents.TryGetValue(name, out var mark))
            {
                SkipSpaces();
                var letter = new LatexToOmml(Peek() == '\\' ? "\\" + CommandName() : Slice()).ReadText() is [{ } run] ? run.Value : string.Empty;
                letter = letter switch { "ı" => "i", "ȷ" => "j", _ => letter }; // La marca ocupa el sitio del punto.
                text.Append(letter.Length == 0 ? string.Empty : string.Concat(letter[..1], mark.ToString()).Normalize(NormalizationForm.FormC) + letter[1..]);
                return;
            }

            if (char.IsAsciiLetter(name[0]))
            {
                // Los espacios que siguen a una orden solo la cierran; «{}» también, y deja el espacio de detrás.
                SkipSpaces();
                _position += LooksAt("{}") ? 2 : 0;
            }

            switch (name)
            {
                case "," or "thinspace":
                    text.Append('\u2009'); // El de las fórmulas, que Word pone con su letra de fórmulas.
                    break;
                case "ensuremath":
                    Formula(Slice());
                    break;
                case "textsuperscript" or "textsubscript":
                    // El índice va con la palabra de delante: Word lo pide todo junto.
                    var start = text.Length;
                    while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
                    {
                        start--;
                    }

                    var word = text.ToString(start, text.Length - start);
                    text.Length = start;
                    Flush();
                    var (outer, inner) = name == "textsuperscript" ? ("sSup", "sup") : ("sSub", "sub");
                    items.Add(new XElement(M + outer, new XElement(M + "e", word.Length > 0 ? TextRun(word) : null), new XElement(M + inner, new LatexToOmml(Slice()).ReadText())));
                    break;
                case "hspace" or "hskip" or "kern":
                    text.Append(Gap() is [{ } gap] ? gap.Value : string.Empty);
                    break;
                case "textcolor" or "color":
                    if (Peek() == '[')
                    {
                        _position = _text.IndexOf(']', _position) is > 0 and var end ? end + 1 : _position;
                    }

                    Slice();
                    break;
                case "newline" or "linebreak" or "columnbreak":
                    Space();
                    break;
                case "-":
                    break; // Un guion opcional: una fórmula de Word no parte palabras y lo enseñaría.
                default:
                    text.Append(LatexText.Symbols.GetValueOrDefault(name));
                    break;
            }
        }
    }

    /// <summary>Lo que LaTeX junta al componer texto, lo más largo primero. El apóstrofo suelto es una comilla de cierre.</summary>
    private static readonly (string Written, string Seen)[] Ligatures =
        [("---", "—"), ("--", "–"), ("``", "“"), ("''", "”"), ("?`", "¿"), ("!`", "¡"), ("`", "‘"), ("'", "’"), ("~", "\u00A0")];

    /// <summary>Un espacio medido (<c>\hspace{1em}</c>, <c>\kern-2pt</c>): en Word, el de ancho fijo más parecido.</summary>
    private List<XElement>? Gap()
    {
        if (Peek() == '*')
        {
            _position++;
        }

        SkipSpaces();
        var braced = Peek() == '{';
        var measure = Measured().Match(braced ? Slice() : _text[_position..]);
        if (!measure.Success || !double.TryParse(measure.Groups[1].Value.Replace(" ", string.Empty, StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var size))
        {
            return null;
        }

        _position += braced ? 0 : measure.Length;
        var em = size * measure.Groups[2].Value switch { "em" => 1, "mu" => 1 / 18d, "ex" => 0.43, "cm" => 2.85, "mm" => 0.285, "in" => 7.2, _ => 0.1 };
        return em < 0.1 ? null : [Run(em switch { < 0.25 => "\u2009", < 0.35 => "\u2004", < 0.75 => "\u2002", < 1.5 => "\u2003", _ => "\u2003\u2003" })];
    }

    [GeneratedRegex(@"^\s*=?\s*([+-]?\s*[0-9.]+)\s*(em|ex|mu|pt|cm|mm|in|pc|bp|sp)\s?(?:\s*(?:plus|minus)\s*[0-9.]+\s*(?:em|ex|mu|pt|cm|mm|in|fil+))*")]
    private static partial Regex Measured();

    /// <summary>Texto literal de un argumento entre llaves (nombres de entorno, <c>\text{…}</c>).</summary>
    private string RawArgument()
    {
        SkipSpaces();
        if (Peek() != '{')
        {
            return _position < _text.Length ? _text[_position++].ToString() : string.Empty;
        }

        var depth = 0;
        var builder = new StringBuilder();
        for (_position++; _position < _text.Length; _position++)
        {
            var c = _text[_position];
            if (c == '\\' && _position + 1 < _text.Length && !char.IsLetter(_text[_position + 1]))
            {
                // Los espacios finos (\, \: \;) son espacio; \! no ocupa; lo demás es el carácter escapado.
                builder.Append(_text[++_position] switch { ',' => "\u2009", ':' or ';' => " ", '!' => string.Empty, var escaped => escaped.ToString() });
                continue;
            }

            if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && depth-- == 0)
            {
                _position++;
                break;
            }

            builder.Append(c);
        }

        return builder.ToString()
            .Replace("\\textbackslash{}", "\\", StringComparison.Ordinal)
            .Replace("\\textasciitilde{}", "~", StringComparison.Ordinal)
            .Replace("\\textasciicircum{}", "^", StringComparison.Ordinal);
    }

    private string CommandName()
    {
        _position++; // la barra
        if (_position >= _text.Length)
        {
            return "\\";
        }

        var start = _position;
        if (!char.IsAsciiLetter(_text[_position]))
        {
            _position++;
            return _text[start].ToString();
        }

        while (_position < _text.Length && char.IsAsciiLetter(_text[_position]))
        {
            _position++;
        }

        return _text[start.._position];
    }

    private bool AtRelation()
    {
        var c = Peek();
        if (c == '\\')
        {
            var save = _position;
            var name = CommandName();
            _position = save;
            return MathSymbols.ToChar.TryGetValue(name, out var symbol) && Relations.Contains(symbol);
        }

        return Relations.Contains(c.ToString());
    }

    private bool LooksAt(string text) => string.CompareOrdinal(_text, _position, text, 0, text.Length) == 0;

    private bool LooksAtCommand(string name) =>
        LooksAt("\\" + name) && (_position + name.Length + 1 >= _text.Length || !char.IsAsciiLetter(_text[_position + name.Length + 1]));

    private char Peek() => _position < _text.Length ? _text[_position] : '\0';

    private void Expect(char c)
    {
        SkipSpaces();
        if (Peek() == c)
        {
            _position++;
        }
    }

    private void SkipSpaces()
    {
        while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
        {
            _position++;
        }
    }

    private static XElement Run(string text) => new(M + "r", new XElement(M + "t", text));

    private static XElement TextRun(string text) =>
        new(M + "r", new XElement(M + "rPr", new XElement(M + "nor")), new XElement(M + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), text));

    private static XElement Style(string name, string value) => new(M + name, new XAttribute(M + "val", value));

    private static XElement Val(string name, string value) => new(M + name, new XAttribute(M + "val", value));

    /// <summary>Une los <c>m:r</c> consecutivos con el mismo estilo en uno solo, como los guarda Word.</summary>
    private static List<XElement> Merge(List<XElement> items)
    {
        var merged = new List<XElement>();
        foreach (var item in items)
        {
            if (item.Name == M + "r" && merged.Count > 0 && merged[^1] is { } previous && previous.Name == M + "r"
                && XNode.DeepEquals(previous.Element(M + "rPr"), item.Element(M + "rPr")))
            {
                var t = previous.Element(M + "t")!;
                t.Value += item.Element(M + "t")!.Value;
                if (t.Value.Length != t.Value.Trim().Length)
                {
                    t.SetAttributeValue(XNamespace.Xml + "space", "preserve");
                }

                continue;
            }

            merged.Add(item);
        }

        return merged;
    }
}
