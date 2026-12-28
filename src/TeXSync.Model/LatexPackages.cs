using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Model;

/// <summary>
/// Las órdenes de fórmula de los paquetes más corrientes (<c>siunitx</c>, <c>physics</c>, <c>unicode-math</c>, <c>glossaries</c>...),
/// escritas con las de siempre. Ni quien dibuja las fórmulas ni las ecuaciones de Word las conocen, y el documento conserva las suyas:
/// esto solo sirve para verlas y para traducirlas (ADR-0024).
/// </summary>
public static partial class LatexPackages
{
    private static readonly string[] Greek = [.. "alpha beta gamma delta epsilon varepsilon zeta eta theta vartheta iota kappa lambda mu nu xi pi varpi rho varrho sigma varsigma tau upsilon phi varphi chi psi omega Gamma Delta Theta Lambda Xi Pi Sigma Upsilon Phi Psi Omega".Split(' ')];

    /// <summary>Cuántos argumentos lleva cada orden y lo que se ve: <c>#1</c> es el primero.</summary>
    private static readonly FrozenDictionary<string, (int Count, string Body)> Commands = new Dictionary<string, (int, string)>(StringComparer.Ordinal)
    {
        // unicode-math y otras letras.
        ["symbf"] = (1, "\\mathbf{#1}"), ["symup"] = (1, "\\mathrm{#1}"), ["symrm"] = (1, "\\mathrm{#1}"), ["symit"] = (1, "\\mathit{#1}"), ["symbb"] = (1, "\\mathbb{#1}"), ["symcal"] = (1, "\\mathcal{#1}"),
        ["symscr"] = (1, "\\mathscr{#1}"), ["symfrak"] = (1, "\\mathfrak{#1}"), ["symsf"] = (1, "\\mathsf{#1}"), ["symsfup"] = (1, "\\mathsf{#1}"), ["symtt"] = (1, "\\mathtt{#1}"), ["symnormal"] = (1, "{#1}"),
        ["symbfit"] = (1, "\\boldsymbol{#1}"), ["symbfup"] = (1, "\\mathbf{#1}"), ["symbfcal"] = (1, "\\boldsymbol{\\mathcal{#1}}"), ["mathbfit"] = (1, "\\boldsymbol{#1}"), ["mathbfcal"] = (1, "\\boldsymbol{\\mathcal{#1}}"),
        ["mathup"] = (1, "\\mathrm{#1}"), ["upright"] = (1, "\\mathrm{#1}"), ["mathbbm"] = (1, "\\mathbb{#1}"), ["mathds"] = (1, "\\mathbb{#1}"), ["mathrsfs"] = (1, "\\mathscr{#1}"),

        // Diferenciales y derivadas: \dv y \pdv van aparte, que cambian con lo que lleven.
        ["dif"] = (0, "\\mathop{}\\!\\mathrm{d}"), ["diff"] = (0, "\\mathop{}\\!\\mathrm{d}"), ["Dif"] = (0, "\\mathop{}\\!\\mathrm{D}"),

        // physics.
        ["norm"] = (1, "\\left\\|#1\\right\\|"), ["abs"] = (1, "\\left|#1\\right|"), ["absolutevalue"] = (1, "\\left|#1\\right|"), ["ceil"] = (1, "\\left\\lceil #1\\right\\rceil "), ["floor"] = (1, "\\left\\lfloor #1\\right\\rfloor "),
        ["order"] = (1, "\\mathcal{O}\\left(#1\\right)"), ["comm"] = (2, "\\left[#1,#2\\right]"), ["acomm"] = (2, "\\left\\{#1,#2\\right\\}"), ["vb"] = (1, "\\mathbf{#1}"), ["vectorbold"] = (1, "\\mathbf{#1}"),
        ["va"] = (1, "\\vec{\\mathbf{#1}}"), ["vu"] = (1, "\\hat{\\mathbf{#1}}"), ["grad"] = (0, "\\nabla "), ["gradient"] = (0, "\\nabla "), ["divergence"] = (0, "\\nabla\\cdot "), ["curl"] = (0, "\\nabla\\times "),
        ["laplacian"] = (0, "\\nabla^{2}"), ["cross"] = (0, "\\times "), ["cp"] = (0, "\\times "), ["vdot"] = (0, "\\cdot "), ["dotproduct"] = (0, "\\cdot "), ["bra"] = (1, "\\left\\langle #1\\right|"), ["ket"] = (1, "\\left|#1\\right\\rangle "),
        ["ev"] = (1, "\\left\\langle #1\\right\\rangle "), ["expval"] = (1, "\\left\\langle #1\\right\\rangle "), ["dyad"] = (2, "\\left|#1\\right\\rangle\\!\\left\\langle #2\\right|"), ["mel"] = (3, "\\left\\langle #1\\middle|#2\\middle|#3\\right\\rangle "),

        // Referencias y siglas, que en una fórmula no se pueden resolver: se ve su nombre.
        ["gls"] = (1, "\\text{#1}"), ["Gls"] = (1, "\\text{#1}"), ["glspl"] = (1, "\\text{#1}"), ["Glspl"] = (1, "\\text{#1}"), ["glssymbol"] = (1, "\\text{#1}"), ["glsxtrshort"] = (1, "\\text{#1}"),
        ["ac"] = (1, "\\text{#1}"), ["acs"] = (1, "\\text{#1}"), ["acf"] = (1, "\\text{#1}"), ["acl"] = (1, "\\text{#1}"), ["acp"] = (1, "\\text{#1}"), ["acrshort"] = (1, "\\text{#1}"), ["acrlong"] = (1, "\\text{#1}"), ["acrfull"] = (1, "\\text{#1}"),
        ["ref"] = (1, "\\text{#1}"), ["cref"] = (1, "\\text{#1}"), ["Cref"] = (1, "\\text{#1}"), ["autoref"] = (1, "\\text{#1}"), ["eqref"] = (1, "(\\text{#1})"), ["cite"] = (1, "[\\text{#1}]"), ["label"] = (1, ""),

        // amsmath, mathtools y otras de disposición.
        ["cancelto"] = (2, "\\overset{#1}{\\cancel{#2}}"), ["prescript"] = (3, "{}^{#1}_{#2}#3"), ["Aboxed"] = (1, "\\boxed{#1}"), ["intertext"] = (1, "\\text{#1}\\\\"), ["shortintertext"] = (1, "\\text{#1}\\\\"),
        ["sfrac"] = (2, "{}^{#1}\\!/_{#2}"), ["nicefrac"] = (2, "{}^{#1}\\!/_{#2}"), ["flatfrac"] = (2, "#1/#2"), ["undertilde"] = (1, "\\utilde{#1}"), ["bigcupdot"] = (0, "\\dot{\\bigcup}"), ["idotsint"] = (0, "\\int\\cdots\\int "),
        ["mbox"] = (1, "\\text{#1}"), ["ensuremath"] = (1, "{#1}"), ["textsuperscript"] = (1, "^{\\text{#1}}"), ["textsubscript"] = (1, "_{\\text{#1}}"), ["resizebox"] = (3, "{#3}"), ["scalebox"] = (2, "{#2}"),
        ["iddots"] = (0, "\\cdot^{\\cdot^{\\cdot}}"), ["adots"] = (0, "\\cdot^{\\cdot^{\\cdot}}"), ["qed"] = (0, "\\square "), ["vspace"] = (1, ""), ["protect"] = (0, ""), ["xspace"] = (0, ""), ["noindent"] = (0, ""),
        ["textellipsis"] = (0, "\\ldots "), ["textquoteright"] = (0, "'"),

        // Unidades sueltas.
        ["celsius"] = (0, "{}^{\\circ}\\mathrm{C}"), ["degreeCelsius"] = (0, "{}^{\\circ}\\mathrm{C}"), ["textcelsius"] = (0, "{}^{\\circ}\\mathrm{C}"), ["textdegree"] = (0, "^{\\circ}"), ["ohm"] = (0, "\\Omega "), ["textohm"] = (0, "\\Omega "),
        ["micro"] = (0, "\\mu "), ["textmu"] = (0, "\\mu "), ["angstrom"] = (0, "\\mathring{\\mathrm{A}}"), ["euro"] = (0, "\\text{€}"),

        // Conjuntos y otras que casi todos definen igual; si el documento las define, ya no llegan aquí.
        ["C"] = (0, "\\mathbb{C}"), ["Q"] = (0, "\\mathbb{Q}"), ["E"] = (0, "\\mathbb{E}"), ["bigO"] = (0, "\\mathcal{O}"),
    }.Concat(Greek.Select(name => KeyValuePair.Create("up" + name, (0, $"\\mathrm{{\\{name}}}"))))
        .Concat("sen senh arcsen arcsenh arcosh arsinh artanh arccot cotg cosec sech csch mcd mcm lcm sgn sign diag rank rango rg tr Tr traza Var Cov Res Re Im grado adj proj span Hom Aut Ker erf sinc argsinh argcosh argtanh"
            .Split(' ').Where(n => n is not ("Re" or "Im")).Select(name => KeyValuePair.Create(name, (0, $"\\operatorname{{{name}}}")))).ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Entornos con otro que se ve igual.</summary>
    private static readonly FrozenDictionary<string, (string Name, string Columns)> Environments = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["multline"] = ("gathered", ""), ["multlined"] = ("gathered", ""), ["eqnarray"] = ("array", "{rcl}"), ["IEEEeqnarray"] = ("array", ""), ["tabular"] = ("array", ""), ["flalign"] = ("aligned", ""),
        ["subequations"] = ("", ""), ["dmath"] = ("", ""), ["math"] = ("", ""), ["displaymath"] = ("", ""),
    }.ToFrozenDictionary(StringComparer.Ordinal);

    [GeneratedRegex(@"\\([a-zA-Z]+)")]
    private static partial Regex Name { get; }

    /// <summary>¿Lleva alguna orden de estos paquetes?</summary>
    public static bool IsIn(string latex) => Name.Matches(latex).Any(m => m.Groups[1].Value is "begin" || Commands.ContainsKey(m.Groups[1].Value) || IsSpecial(m.Groups[1].Value));

    /// <summary>La misma fórmula con las órdenes de siempre; lo que no se conoce queda como está.</summary>
    public static string Expand(string latex)
    {
        ArgumentNullException.ThrowIfNull(latex);
        return IsIn(latex) ? new Reader(latex).Rewrite(0) : latex;
    }

    private static bool IsSpecial(string name) => name is "SI" or "si" or "qty" or "unit" or "num" or "ang" or "SIrange" or "qtyrange" or "numrange" or "numlist" or "SIlist" or "qtylist"
        or "dv" or "pdv" or "fdv" or "odv" or "od" or "pd" or "derivative" or "partialderivative" or "dd" or "hdotsfor" or "braket";

    /// <summary>Recorre una fórmula orden a orden.</summary>
    private sealed class Reader(string text)
    {
        private int _at;

        public string Rewrite(int depth)
        {
            const int deepest = 32;
            var result = new StringBuilder(text.Length);
            while (_at < text.Length)
            {
                if (text[_at] != '\\' || _at + 1 >= text.Length)
                {
                    result.Append(text[_at++]);
                    continue;
                }

                var from = _at++;
                if (!char.IsAsciiLetter(text[_at]))
                {
                    _at++;
                    result.Append(text, from, 2);
                    continue;
                }

                while (_at < text.Length && char.IsAsciiLetter(text[_at]))
                {
                    _at++;
                }

                var name = text[(from + 1).._at];
                if (depth > deepest || Replace(name) is not { } shown)
                {
                    // Lo escrito en palabras se queda igual: ahí esas órdenes no son de una fórmula.
                    _at = name.StartsWith("text", StringComparison.Ordinal) && Next() == '{' ? Skip(_at) : _at;
                    result.Append(text, from, _at - from);
                    continue;
                }

                shown = new Reader(shown).Rewrite(depth + 1);

                // Una orden que acaba en letras no se pega a la que sigue.
                result.Append(shown).Append(shown.Length > 0 && char.IsAsciiLetter(shown[^1]) && shown.LastIndexOf('\\') is >= 0 and var last && shown.AsSpan(last + 1).IndexOfAnyExcept(Letters) < 0 && Next() is { } next && char.IsAsciiLetter(next) ? " " : string.Empty);
            }

            return result.ToString();
        }

        private static readonly System.Buffers.SearchValues<char> Letters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ");

        private char? Next()
        {
            var at = _at;
            while (at < text.Length && char.IsWhiteSpace(text[at]))
            {
                at++;
            }

            return at < text.Length ? text[at] : null;
        }

        private string? Replace(string name)
        {
            var start = _at;
            if (name is "begin" or "end")
            {
                return Environment(name == "begin");
            }

            if (Special(name) is { } special)
            {
                return special;
            }

            _at = start;
            if (!Commands.TryGetValue(name, out var command))
            {
                return null;
            }

            if (command.Count > 0)
            {
                Star();
                while (Optional() is not null)
                {
                    // Las opciones no se ven.
                }
            }

            var arguments = new string[command.Count];
            for (var i = 0; i < command.Count; i++)
            {
                if (Argument() is not { } argument)
                {
                    _at = start;
                    return null;
                }

                arguments[i] = name == "Aboxed" ? argument.Replace("&", string.Empty, StringComparison.Ordinal) : argument;
            }

            return Fill(command.Body, arguments);
        }

        private static string Fill(string body, string[] arguments)
        {
            for (var i = arguments.Length; i > 0; i--)
            {
                body = body.Replace($"#{i}", arguments[i - 1], StringComparison.Ordinal);
            }

            return body;
        }

        private string? Environment(bool isOpen)
        {
            var start = _at;
            if (Next() != '{' || Argument() is not { } name || !Environments.TryGetValue(name.TrimEnd('*'), out var other))
            {
                _at = start;
                return null;
            }

            if (isOpen && name.TrimEnd('*') is "IEEEeqnarray" or "tabular" or "multlined")
            {
                Optional();
                var columns = name.StartsWith("multlined", StringComparison.Ordinal) ? string.Empty : Argument() ?? "c";
                other.Columns = columns.Length == 0 ? string.Empty : "{" + string.Concat(columns.Where(c => char.ToLowerInvariant(c) is 'l' or 'c' or 'r' or '|')).ToLowerInvariant() + "}";
            }

            return other.Name.Length == 0 ? string.Empty : isOpen ? $"\\begin{{{other.Name}}}{other.Columns}" : $"\\end{{{other.Name}}}";
        }

        private string? Special(string name)
        {
            switch (name)
            {
                case "hdotsfor":
                    Optional();
                    return int.TryParse(Argument(), out var columns) ? string.Join(" & ", Enumerable.Repeat("\\dots ", Math.Clamp(columns, 1, 50))) : null;
                case "braket":
                    return Argument() is not { } left ? null : Next() == '{' && Argument() is { } right ? $"\\left\\langle {left}\\middle|{right}\\right\\rangle " : $"\\left\\langle {left}\\right\\rangle ";
                case "dd":
                    var power = Optional();
                    return $"\\mathrm{{d}}{(power is null ? string.Empty : $"^{{{power}}}")}{(Next() == '{' ? Argument() : string.Empty)}";
                case "dv" or "derivative" or "odv" or "od":
                    return Derivative("\\mathrm{d}");
                case "pdv" or "partialderivative" or "pd":
                    return Derivative("\\partial ");
                case "fdv":
                    return Derivative("\\delta ");
                case "qty" when Next() is '(' or '[' or '|':
                    return Delimited();
                case "qty" or "SI":
                    Optional();
                    if (Argument() is not { } value)
                    {
                        return null;
                    }

                    if (name == "qty" && Next() != '{')
                    {
                        return $"\\left\\{{{value}\\right\\}}"; // La de physics.
                    }

                    var before = Optional();
                    return Argument() is { } unit ? Join($"{before}{Number(value)}", Unit(unit)) : null;
                case "si" or "unit":
                    Optional();
                    return Argument() is { } alone ? Unit(alone) : null;
                case "num":
                    Optional();
                    return Argument() is { } number ? Number(number) : null;
                case "ang":
                    Optional();
                    return Argument()?.Split(';') is { } parts ? string.Concat(parts.Zip(["^{\\circ}", "'", "''"], (p, mark) => p.Trim().Length == 0 ? string.Empty : Number(p) + mark)) : null;
                case "numrange":
                    Optional();
                    return Argument() is { } first && Argument() is { } last ? $"{Number(first)}\\text{{--}}{Number(last)}" : null;
                case "SIrange" or "qtyrange":
                    Optional();
                    return Argument() is { } from && Argument() is { } to && Argument() is { } both ? Join($"{Number(from)}\\text{{--}}{Number(to)}", Unit(both)) : null;
                case "numlist":
                    Optional();
                    return Argument() is { } list ? List(list) : null;
                case "SIlist" or "qtylist":
                    Optional();
                    return Argument() is { } many && Argument() is { } each ? Join(List(many), Unit(each)) : null;
                default:
                    return null;
            }

            static string List(string values) => string.Join(",\\ ", values.Split(';').Select(Number));
            static string Join(string number, string unit) => unit.Length == 0 ? number : unit.StartsWith('^') ? number + unit : $"{number}\\,{unit}";
        }

        /// <summary>Una derivada: con orden, con una función o solo con su operador, y las parciales de varias variables.</summary>
        private string? Derivative(string sign)
        {
            Star();
            var order = Optional();
            if (Argument() is not { } first)
            {
                return null;
            }

            var variables = new List<string>();
            while (variables.Count < 4 && _at < text.Length && text[_at] == '{')
            {
                variables.Add(Argument()!);
            }

            var function = variables.Count == 0 ? string.Empty : first;
            variables = variables.Count == 0 ? [first] : variables;
            if (variables is [var own] && own.Contains(',', StringComparison.Ordinal))
            {
                variables = [.. own.Split(',', StringSplitOptions.TrimEntries)];
            }

            order ??= variables.Count > 1 ? variables.Count.ToString(CultureInfo.InvariantCulture) : null;
            var power = order is null ? string.Empty : $"^{{{order}}}";
            var below = string.Join("\\,", variables.Select(v => $"{sign}{v}{(variables.Count == 1 ? power : string.Empty)}"));
            return $"\\frac{{{sign.TrimEnd()}{power}{(power.Length == 0 && sign[^1] == ' ' ? " " : string.Empty)}{function}}}{{{below}}}";
        }

        /// <summary>Lo que hay entre unos delimitadores, con los que crecen.</summary>
        private string? Delimited()
        {
            while (char.IsWhiteSpace(text[_at]))
            {
                _at++;
            }

            var (open, close) = text[_at] switch { '(' => ('(', ')'), '[' => ('[', ']'), _ => ('|', '|') };
            var from = ++_at;
            for (var depth = 0; _at < text.Length; _at++)
            {
                switch (text[_at])
                {
                    case '\\':
                        _at++;
                        break;
                    case '{':
                        _at = Skip(_at) - 1;
                        break;
                    case var c when c == close && depth == 0:
                        return $"\\left{open}{text[from.._at++]}\\right{close}";
                    case var c when c == close:
                        depth--;
                        break;
                    case var c when c == open:
                        depth++;
                        break;
                }
            }

            return null;
        }

        // ---------------------------------------------------------------- Argumentos

        private void Star() => _at += _at < text.Length && text[_at] == '*' ? 1 : 0;

        private string? Optional()
        {
            if (Next() != '[')
            {
                return null;
            }

            var from = text.IndexOf('[', _at) + 1;
            for (var at = from; at < text.Length; at++)
            {
                switch (text[at])
                {
                    case '\\':
                        at++;
                        break;
                    case '{':
                        at = Skip(at) - 1;
                        break;
                    case ']':
                        _at = at + 1;
                        return text[from..at];
                }
            }

            return null;
        }

        /// <summary>Lo que hay entre llaves o, sin ellas, el signo o la orden que sigue.</summary>
        private string? Argument()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at]))
            {
                _at++;
            }

            if (_at >= text.Length || text[_at] is '}' or '&')
            {
                return null;
            }

            var from = _at;
            if (text[_at] == '{')
            {
                _at = Skip(_at);
                return text[_at - 1] == '}' ? text[(from + 1)..(_at - 1)] : null;
            }

            if (text[_at++] == '\\' && _at < text.Length)
            {
                var letters = text.AsSpan(_at).IndexOfAnyExcept(Letters);
                _at = letters < 0 ? text.Length : _at + Math.Max(1, letters);
            }

            return text[from.._at];
        }

        /// <summary>Dónde acaba el grupo que empieza en esa llave.</summary>
        private int Skip(int at)
        {
            at = text.IndexOf('{', at);
            for (var depth = 0; at < text.Length; at++)
            {
                switch (text[at])
                {
                    case '\\':
                        at++;
                        break;
                    case '{':
                        depth++;
                        break;
                    case '}' when --depth == 0:
                        return at + 1;
                }
            }

            return text.Length;
        }
    }

    // ---------------------------------------------------------------- siunitx

    [GeneratedRegex(@"^\s*(?<number>[+\-]?[\d\s]*[.,]?\d*)\s*(?:\((?<doubt>\d+)\))?\s*(?:(?:\+-|\\pm|±)\s*(?<error>[\d.,]+))?\s*(?:[eEdD]\s*(?<power>[+\-]?\d+))?\s*$")]
    private static partial Regex Figure { get; }

    /// <summary>Un número: con sus miles separados, su duda y su potencia de diez.</summary>
    private static string Number(string text)
    {
        if (text.Contains('x', StringComparison.Ordinal))
        {
            return string.Join("\\times ", text.Split('x').Select(Number));
        }

        if (Figure.Match(text) is not { Success: true } match)
        {
            return text;
        }

        var number = Grouped(string.Concat(match.Groups["number"].Value.Where(c => !char.IsWhiteSpace(c))));
        number += match.Groups["doubt"] is { Success: true, Value: var doubt } ? $"({doubt})" : string.Empty;
        number += match.Groups["error"] is { Success: true, Value: var error } ? $"\\pm {Grouped(error)}" : string.Empty;
        return match.Groups["power"] is not { Success: true, Value: var power } ? number
            : number.Length == 0 ? $"10^{{{power.TrimStart('+')}}}" : match.Groups["error"].Success ? $"({number})\\times 10^{{{power.TrimStart('+')}}}" : $"{number}\\times 10^{{{power.TrimStart('+')}}}";
    }

    /// <summary>De tres en tres si hay cinco cifras o más, a los dos lados de la coma, que en una fórmula no lleva espacio detrás.</summary>
    private static string Grouped(string number)
    {
        var at = number.IndexOfAny(['.', ',']);
        var (whole, rest) = at < 0 ? (number, string.Empty) : (number[..at], number[(at + 1)..]);
        var digits = whole.TrimStart('+', '-');
        var sign = whole[..^digits.Length];
        digits = digits.Length < 5 ? digits : string.Concat(digits.Select((c, i) => i > 0 && (digits.Length - i) % 3 == 0 ? "\\," + c : c.ToString()));
        rest = rest.Length < 5 ? rest : string.Concat(rest.Select((c, i) => i > 0 && i % 3 == 0 ? "\\," + c : c.ToString()));
        return sign + digits + (at < 0 ? string.Empty : (number[at] == ',' ? "{,}" : ".") + rest);
    }

    private static readonly FrozenDictionary<string, string> Prefixes = Pairs(
        "yocto y zepto z atto a femto f pico p nano n micro \\mu milli m centi c deci d deca da deka da hecto h kilo k mega M giga G tera T peta P exa E zetta Z yotta Y kibi Ki mebi Mi gibi Gi tebi Ti");

    private static readonly FrozenDictionary<string, string> Units = Pairs(
        "metre m meter m second s gram g kilogram kg ampere A kelvin K mole mol candela cd becquerel Bq coulomb C farad F gray Gy hertz Hz henry H joule J katal kat lumen lm lux lx newton N ohm \\Omega pascal Pa radian rad siemens S sievert Sv "
        + "steradian sr tesla T volt V watt W weber Wb celsius ^{\\circ}C degreeCelsius ^{\\circ}C day d hour h minute min litre L liter L hectare ha tonne t bel B decibel dB neper Np electronvolt eV dalton Da astronomicalunit au bar bar mmHg mmHg "
        + "percent \\% bit bit byte B knot kn degree ^{\\circ} arcminute ' arcsecond '' angstrom \\mathring{A} atomicmassunit u barn b "
        + "fg fg pg pg ng ng ug \\mu{}g mg mg g g kg kg pm pm nm nm um \\mu{}m mm mm cm cm dm dm m m km km as as fs fs ps ps ns ns us \\mu{}s ms ms s s pA pA nA nA uA \\mu{}A mA mA A A kA kA ul \\mu{}L uL \\mu{}L ml mL mL mL l L L L hl hL hL hL "
        + "mHz mHz Hz Hz kHz kHz MHz MHz GHz GHz THz THz mN mN N N kN kN MN MN Pa Pa kPa kPa MPa MPa GPa GPa mohm m\\Omega kohm k\\Omega Mohm M\\Omega pV pV nV nV uV \\mu{}V mV mV V V kV kV uW \\mu{}W mW mW W W kW kW MW MW GW GW J J uJ \\mu{}J mJ mJ kJ kJ "
        + "eV eV meV meV keV keV MeV MeV GeV GeV TeV TeV kWh kW\\,h F F fF fF pF pF nF nF uF \\mu{}F mF mF H H mH mH uH \\mu{}H K K mK mK dB dB");

    private static FrozenDictionary<string, string> Pairs(string text) => text.Split(' ').Chunk(2).ToFrozenDictionary(p => p[0], p => p[1], StringComparer.Ordinal);

    /// <summary>Una unidad, escrita con sus órdenes (<c>\meter\per\second</c>) o tal cual (<c>m/s</c>).</summary>
    private static string Unit(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
        {
            var plain = string.Join("\\,", text.Split(['.', '~', ' '], StringSplitOptions.RemoveEmptyEntries));
            return plain.Length == 0 ? string.Empty : $"\\mathrm{{{plain}}}";
        }

        var (units, prefix, isPer, next, last) = (new List<(string Name, int Sign, string Power)>(), string.Empty, false, string.Empty, true);
        for (var at = 0; at < text.Length;)
        {
            if (text[at] != '\\')
            {
                // Letras sueltas entre órdenes, como en «\kilo m».
                var from = at;
                while (at < text.Length && text[at] != '\\')
                {
                    at++;
                }

                if (text[from..at].Trim('.', '~', ' ', '{', '}') is { Length: > 0 } loose)
                {
                    Add(loose);
                }

                continue;
            }

            var start = ++at;
            while (at < text.Length && char.IsAsciiLetter(text[at]))
            {
                at++;
            }

            var name = text[start..at];
            string Group()
            {
                var open = text.IndexOf('{', at);
                var close = open < 0 ? -1 : text.IndexOf('}', open);
                if (close < 0)
                {
                    return string.Empty;
                }

                at = close + 1;
                return text[(open + 1)..close];
            }

            switch (name)
            {
                case "per":
                    isPer = true;
                    break;
                case "square":
                    next = "2";
                    break;
                case "cubic":
                    next = "3";
                    break;
                case "raiseto":
                    next = Group();
                    break;
                case "squared" or "cubed" or "tothe" when units.Count > 0:
                    units[^1] = units[^1] with { Power = name switch { "squared" => "2", "cubed" => "3", _ => Group() } };
                    break;
                case "of" when units.Count > 0:
                    units[^1] = units[^1] with { Name = $"{units[^1].Name}_{{{Group()}}}" };
                    break;
                case "" when at < text.Length:
                    at++; // Un espacio (\,), que ya va entre todas.
                    break;
                default:
                    if (Prefixes.TryGetValue(name, out var sign) && !(name == "deci" && prefix.Length > 0))
                    {
                        prefix = sign.StartsWith('\\') ? sign + "{}" : sign;
                        last = false;
                        break;
                    }

                    Add(Units.GetValueOrDefault(name) ?? name);
                    break;
            }
        }

        if (!last && prefix.Length > 0)
        {
            Add(string.Empty); // Un prefijo solo.
        }

        var shown = string.Join("\\,", units.Select(u => u.Name + ((u.Sign < 0 ? "-" : string.Empty) + (u.Power.Length > 0 ? u.Power : u.Sign < 0 ? "1" : string.Empty) is { Length: > 0 } power ? $"^{{{power}}}" : string.Empty)));
        return units is [{ Sign: > 0, Power: "", Name: "\\%" or "^{\\circ}" or "'" or "''" }] ? units[0].Name : units.Count == 0 ? string.Empty : $"{(shown[0] == '^' ? "{}" : string.Empty)}\\mathrm{{{shown}}}";

        void Add(string unit)
        {
            units.Add((prefix + unit, isPer ? -1 : 1, next));
            (prefix, isPer, next, last) = (string.Empty, false, string.Empty, true);
        }
    }
}
