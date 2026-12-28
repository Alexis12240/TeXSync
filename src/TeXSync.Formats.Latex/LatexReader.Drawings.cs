using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Dibujos: lo que solo LaTeX sabe cómo queda. Se ve su PDF, si ya está hecho, y al guardar sigue siendo su código.
internal sealed partial class LatexReader
{
    /// <summary>Los ya buscados, por su sitio: se pregunta por ellos al leer los bloques y otra vez al leer el párrafo.</summary>
    private readonly Dictionary<int, (Image Image, int End, bool IsBlock)?> _drawings = [];

    /// <summary>Macros del documento, y si lo que ponen es un dibujo.</summary>
    private readonly Dictionary<string, bool> _drawingMacros = new(StringComparer.Ordinal);

    private List<(int Start, int End)>? _bodyDefinitions;

    /// <summary>El dibujo que empieza en <paramref name="at"/> con la orden <paramref name="name"/>; <c>null</c> si no lo es o hay que verlo como hasta ahora.</summary>
    private (Image Image, int End, bool IsBlock)? Drawing(string name, int at, int end)
    {
        if (!_drawings.TryGetValue(at, out var known))
        {
            known = FindDrawing(name, at, end) is var (stop, isBlock, isCertain) ? DrawingImage(at, stop, isBlock, isCertain) : null;
            _drawings[at] = known;
        }

        return known;
    }

    private bool IsBlockDrawing(int at) => _drawings.GetValueOrDefault(at) is { IsBlock: true };

    /// <summary>Dónde acaba, si ocupa el ancho del texto y si es seguro que es un dibujo: de lo que no se conoce solo se enseña el resultado.</summary>
    private (int End, bool IsBlock, bool IsCertain)? FindDrawing(string name, int at, int end)
    {
        LatexLexer.Command(_s, at, end, out var next);
        switch (name)
        {
            case "begin":
                var environment = Environment(ref next, end);
                if (environment.Length == 0 || LatexCommands.Verbatim.Contains(environment) || LatexCommands.Tables.ContainsKey(environment) || IsTransparent(environment, out _) || IsList(environment)
                    || _theorems.ContainsKey(environment) || environment is "frame" or "document")
                {
                    return null;
                }

                var isPicture = LatexCommands.DrawingEnvironments.Contains(environment);
                var isFormula = LatexCommands.Formulas.ContainsKey(environment);
                if (EnvironmentEnd(environment, next, end) is not { Content: >= 0 } close)
                {
                    return null;
                }

                if (isPicture)
                {
                    // Los que TeXSync pone en su sitio de la página ya se leen aparte.
                    var options = _s.AsSpan(next, Math.Min(200, close.Content - next));
                    return options.Contains("remember picture", StringComparison.Ordinal) && options.Contains("overlay", StringComparison.Ordinal) ? null : (close.End, false, true);
                }

                var holds = LatexDrawings.IsIn(_s[next..close.Content]);
                if (environment == "adjustbox")
                {
                    return holds ? (close.End, false, true) : null;
                }

                return isFormula ? holds ? (close.End, true, true) : null
                    : holds || !IsOwnEnvironment(environment) ? (close.End, true, false) : null;

            case "[":
                return FormulaEnd(next, end, "\\]") is > 0 and var formula && LatexDrawings.IsIn(_s[next..formula]) ? (formula + 2, true, true) : null;

            case "input":
                var file = LatexLexer.Arguments(_s, ref next, end, "m")[0] is { } path ? _s[path].Trim() : string.Empty;
                return file.EndsWith(".pgf", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".pdf_tex", StringComparison.OrdinalIgnoreCase) ? (next, false, true) : null;

            case "tikz":
                if (LatexLexer.Is(_s, next, end, "["))
                {
                    next = LatexLexer.CloseBracket(_s, next, end) + 1;
                }

                next = next > 0 ? LatexLexer.Blank(_s, next, end) : end;
                if (next < end && _s[next] == '{')
                {
                    return LatexLexer.CloseBrace(_s, next, end) is > 0 and var group ? (group + 1, false, true) : null;
                }

                for (var depth = 0; next < end; next++)
                {
                    depth += _s[next] == '{' ? 1 : _s[next] == '}' ? -1 : 0;
                    if (depth < 0)
                    {
                        break;
                    }

                    if (depth == 0 && _s[next] == ';')
                    {
                        return (next + 1, false, true);
                    }
                }

                return null;

            case "schemestart":
                return _s.IndexOf("\\schemestop", next, end - next, StringComparison.Ordinal) is > 0 and var stop ? (stop + "\\schemestop".Length, false, true) : null;
        }

        if (LatexCommands.DrawingCommands.Contains(name))
        {
            return (AfterArguments(next, end), false, true);
        }

        if (LatexCommands.DrawingBoxes.Contains(name))
        {
            var after = AfterArguments(next, end);
            return HoldsDrawing(_s[next..after]) ? (after, false, true) : null;
        }

        if (!_macros.TryGetValue(name, out var macro))
        {
            return null;
        }

        if (!_drawingMacros.TryGetValue(name, out var draws))
        {
            _drawingMacros[name] = draws = LatexDrawings.IsIn(Expand(macro.Body, 0));
        }

        if (!draws)
        {
            return null;
        }

        LatexLexer.Arguments(_s, ref next, end, macro.Signature);
        return (next, false, true);
    }

    /// <summary>Tras los argumentos de una orden, estén pegados o en la línea siguiente.</summary>
    private int AfterArguments(int next, int end)
    {
        next = next < end && _s[next] == '*' ? next + 1 : next;
        while (LatexLexer.Blank(_s, next, end) is var open && open < end && _s[open] is '{' or '[' or '(')
        {
            var close = _s[open] switch { '{' => LatexLexer.CloseBrace(_s, open, end), '[' => LatexLexer.CloseBracket(_s, open, end), _ => _s.IndexOf(')', open, end - open) };
            if (close < 0)
            {
                break;
            }

            next = close + 1;
        }

        return next;
    }

    /// <summary>Un dibujo escrito aquí, en una macro del documento o en el archivo que trae.</summary>
    private bool HoldsDrawing(string latex) => LatexDrawings.IsIn(latex) || LatexDrawings.IsIn(Expand(latex, 0))
        || Input().Matches(latex).Any(m => m.Groups["file"].Value is var file && (file.EndsWith(".pgf", StringComparison.OrdinalIgnoreCase) || (ReadBeside(file) ?? ReadBeside(file + ".tex")) is { } bytes && LatexDrawings.IsIn(Encoding.UTF8.GetString(bytes))));

    [GeneratedRegex(@"\\(?:input|include|includestandalone(?:\[[^\]]*\])?)\s*\{(?<file>[^{}]+)\}")]
    private static partial Regex Input();

    /// <summary>¿Define el documento este entorno? Entonces es texto suyo con otro aspecto, y se conserva como texto.</summary>
    private bool IsOwnEnvironment(string environment) => Regex.IsMatch(_s, @"\\(?:re)?new(?:environment|theorem|tcolorbox|tcbtheorem|mdenv|mdtheoremenv|floatingenvironment)\*?\s*(?:\[[^\]]*\]\s*)?\{" + Regex.Escape(environment) + @"\}", RegexOptions.None, TimeSpan.FromSeconds(5));

    private Regex? _bodyDefinition;

    /// <summary>Las definiciones del cuerpo anteriores a un dibujo: estilos, colores, macros y tablas de datos.</summary>
    private IEnumerable<string> DefinitionsBefore(int at)
    {
        if (_bodyDefinitions is null)
        {
            _bodyDefinitions = [];
            _bodyDefinition ??= BodyDefinition();
            foreach (Match match in _bodyDefinition.Matches(_s, _source.Body.Start))
            {
                var next = match.Index + match.Length;
                var stop = IsDefinition(match.Groups[1].Value) ? SkipDefinition(next, _source.Body.End)
                    : match.Groups[1].Value == "pgfplotstableread" ? AfterMacro(AfterArguments(next, _source.Body.End)) : AfterArguments(AfterMacro(next), _source.Body.End);
                _bodyDefinitions.Add((match.Index, stop));
            }
        }

        return _bodyDefinitions.Where(d => d.End <= at).Select(d => _s[d.Start..d.End]);

        int AfterMacro(int next)
        {
            var blank = LatexLexer.Blank(_s, next, _s.Length);
            if (blank < _s.Length && _s[blank] == '\\')
            {
                LatexLexer.Command(_s, blank, _s.Length, out next);
            }

            return next;
        }
    }

    [GeneratedRegex(@"\\(tikzset|pgfplotsset|definecolor|colorlet|newcommand|renewcommand|providecommand|def|pgfplotstableread|usetikzlibrary|usepgfplotslibrary|pgfmathsetmacro|pgfmathsetseed|ctikzset|setchemfig|forestset|tikzstyle)(?![a-zA-Z])\*?")]
    private static partial Regex BodyDefinition();

    private string? _preamble;

    /// <param name="code">Lo que se dibuja, si no es tal cual lo escrito.</param>
    private (Image Image, int End, bool IsBlock)? DrawingImage(int at, int end, bool isBlock, bool isCertain, string? code = null)
    {
        code ??= _s[at..end];
        _preamble ??= _source.IsFragment ? DefaultPreamble : _s[..(_source.Body.Start - "\\begin{document}".Length)];
        var preamble = _preamble;
        if (DefinitionsBefore(at).ToList() is { Count: > 0 } definitions)
        {
            preamble += "\n" + string.Join('\n', definitions);
        }

        var width = Math.Round(LineWidth, 2);
        var files = DataFile().Matches(code).Select(m => m.Groups[1].Value).Concat(Input().Matches(code).Select(m => m.Groups["file"].Value)).Distinct(StringComparer.Ordinal)
            .Select(file => (ReadBeside(file) ?? ReadBeside(file + ".tex")) is { } bytes ? file + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) : file);
        var key = LatexDrawings.KeyOf([preamble, code, width.ToString(CultureInfo.InvariantCulture), isBlock ? "b" : "c", .. files]);
        var pdf = LatexDrawings.Find(key);
        if (pdf is null)
        {
            if (!LatexDrawings.HasFailed(key))
            {
                _source.PendingDrawings.Add(new PendingDrawing(key, preamble, code, width, isBlock));
            }

            if (!isCertain)
            {
                return null; // Hasta que LaTeX lo haga, o si no puede, se ve su texto.
            }
        }

        var size = pdf is not null && PdfPageSize.Read(pdf) is var (w, h) ? (Width: w, Height: h) : (Width: Math.Min(width, 240), Height: 90d);
        var fit = Math.Min(1, Math.Min(_textWidth / size.Width, _textHeight * 0.95 / size.Height));
        size = (Math.Max(1, size.Width * fit), Math.Max(1, size.Height * fit));
        var drawing = new LatexDrawing(code.ReplaceLineEndings("\n"), [.. DataOf(code), .. Needs(preamble, code)], size.Width, size.Height);
        var id = "latex/" + key;
        if (_resources.Find(id) is null)
        {
            var resource = pdf is null ? new Resource("image/svg+xml", Encoding.UTF8.GetBytes(Placeholder(size.Width, size.Height, LatexDrawings.HasFailed(key)))) { Drawing = drawing } : new Resource("application/pdf", pdf) { Drawing = drawing };
            _resources = new ResourceSet(_resources.Ids.Select(i => KeyValuePair.Create(i, _resources.Find(i)!)).Append(KeyValuePair.Create(id, resource)).ToImmutableDictionary());
        }

        var image = new Image(id, Length.FromPoints(size.Width), Length.FromPoints(size.Height));
        return (_wrapSide is { } side ? image with { Floating = Beside(side) } : image, end, isBlock);
    }

    /// <summary>Un archivo de la carpeta del documento; <c>null</c> si no está o su ruta sale de ella.</summary>
    /// <summary>Las tablas de datos de un dibujo, para que viajen con él: <c>filecontents</c> las vuelve a crear al compilar.</summary>
    private IEnumerable<string> DataOf(string code)
    {
        foreach (var file in DataFile().Matches(code).Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal))
        {
            if (ReadBeside(file) is { Length: > 0 and < 200_000 } bytes && !bytes.Contains((byte)0) && file.IndexOfAny(['/', '\\', '{', '}']) < 0)
            {
                yield return "\\begin{filecontents*}{" + file + "}\n" + Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').ReplaceLineEndings("\n").TrimEnd('\n') + "\n\\end{filecontents*}";
            }
        }
    }

    private byte[]? ReadBeside(string file)
    {
        file = file.Trim();
        var inside = "{filecontents*}{" + file + "}\n";
        if (file.Length > 0 && _s.ReplaceLineEndings("\n") is var all && all.IndexOf(inside, StringComparison.Ordinal) is >= 0 and var start
            && all.IndexOf("\n\\end{filecontents*}", start, StringComparison.Ordinal) is > 0 and var stop && stop >= start + inside.Length)
        {
            return Encoding.UTF8.GetBytes(all[(start + inside.Length)..stop] + "\n"); // Lo trae el propio documento.
        }

        if (_source.Directory is not { } home || file.Length == 0 || Path.IsPathRooted(file) || file.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || file.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var path = Path.Combine(home, file);
            return File.Exists(path) && new FileInfo(path).Length < 20_000_000 ? File.ReadAllBytes(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\{([^{}\\]+\.(?:csv|dat|txt|tsv|tex|pgf|tikz|png|jpe?g|pdf|table))\}", RegexOptions.IgnoreCase)]
    private static partial Regex DataFile();

    /// <summary>Lo que se ve mientras LaTeX no hace el dibujo.</summary>
    private static string Placeholder(double width, double height, bool failed) => string.Create(CultureInfo.InvariantCulture,
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}pt\" height=\"{height}pt\" viewBox=\"0 0 {width} {height}\"><rect x=\"0.5\" y=\"0.5\" width=\"{width - 1}\" height=\"{height - 1}\" rx=\"4\" fill=\"#F6F6F7\" stroke=\"#C9C9CE\"/><text x=\"{width / 2}\" y=\"{(height / 2) + 4}\" font-family=\"sans-serif\" font-size=\"11\" fill=\"#6B6B73\" text-anchor=\"middle\">{(failed ? "LaTeX no pudo hacer este dibujo" : "Dibujo de LaTeX")}</text></svg>");

    private const string DefaultPreamble = "\\documentclass{article}\n\\usepackage{amsmath,amssymb,xcolor,tikz,pgfplots}\n\\pgfplotsset{compat=newest}\n";

    /// <summary>Paquetes que solo cargan un dibujo si lo usa: lo que aparece en su código.</summary>
    private static readonly (string Package, string Use)[] Needed =
    [
        ("pgfplots", "axis}|pgfplot|addplot"), ("pgfplotstable", "pgfplotstable"), ("circuitikz", "circuitikz|to["), ("forest", "forest"), ("tikz-cd", "tikzcd"), ("chemfig", "chemfig|schemestart"),
        ("smartdiagram", "smartdiagram"), ("algorithm2e", "algorithm"), ("algorithm", "algorithm"), ("algpseudocode", "algorithmic"), ("algorithmic", "algorithmic"), ("algorithmicx", "algorithmic"), ("tcolorbox", "tcolorbox"),
        ("mdframed", "mdframed"), ("tabularray", "tblr"), ("nicematrix", "Nice"), ("pgfgantt", "ganttchart"), ("bytefield", "bytefield"), ("quantikz", "quantikz"), ("qrcode", "qrcode"), ("wheelchart", "wheelchart"),
        ("adjustbox", "adjustbox"), ("graphicx", "box"), ("siunitx", "SI|\\si|\\num|\\qty|\\unit"), ("standalone", "standalone"), ("tikz-3dplot", "tdplot"), ("listings", "lst"), ("pgf-pie", "\\pie"), ("tkz-euclide", "tkz"), ("tikz-timing", "timing"),
    ];

    /// <summary>
    /// Lo que un dibujo necesita del preámbulo para llevárselo a otro documento: los paquetes que dibujan, sus ajustes, y los
    /// colores, estilos y macros que nombra él u otro de los que se lleva.
    /// </summary>
    private static string[] Needs(string preamble, string code)
    {
        var orders = new List<(string Name, string Subject, string Text)>();
        for (var at = 0; at < preamble.Length;)
        {
            if (preamble[at] == '%')
            {
                at = LatexLexer.Comment(preamble, at, preamble.Length);
                continue;
            }

            if (preamble[at] != '\\')
            {
                at++;
                continue;
            }

            var start = at;
            var name = LatexLexer.Command(preamble, at, preamble.Length, out at);
            var signature = name switch
            {
                "usepackage" => "om", "usetikzlibrary" or "usepgfplotslibrary" or "tikzset" or "pgfplotsset" or "ctikzset" or "forestset" or "smartdiagramset" or "tcbuselibrary" or "tcbset" => "m", "setchemfig" => "m",
                "definecolor" => "mmm", "colorlet" => "mm", "newcommand" or "renewcommand" or "providecommand" => "*moom", "DeclareMathOperator" => "*mm", "pgfmathsetmacro" => "mm", _ => null,
            };
            if (name is "def" or "pgfplotstableread" or "tikzstyle")
            {
                var line = preamble.IndexOf('\n', at) is > 0 and var stop ? stop : preamble.Length;
                var brace = preamble.IndexOf('{', at);
                var close = brace >= 0 && brace < line ? LatexLexer.CloseBrace(preamble, brace, preamble.Length) : -1;
                var bracket = name == "tikzstyle" && close > 0 ? preamble.IndexOf('[', close) : -1;
                close = bracket > 0 ? LatexLexer.CloseBracket(preamble, bracket, preamble.Length) : close;
                close = Math.Max(close + 1, name == "pgfplotstableread" ? line : 0);
                if (close > at)
                {
                    var text = preamble[start..close].Trim();
                    orders.Add((name, name == "def" ? LatexLexer.Command(preamble, LatexLexer.Blank(preamble, at, close), close, out _) : text, text));
                    at = close;
                }

                continue;
            }

            if (signature is null)
            {
                continue;
            }

            var arguments = LatexLexer.Arguments(preamble, ref at, preamble.Length, signature);
            var subject = name is "usepackage" ? arguments[1] : name.EndsWith("command", StringComparison.Ordinal) || name == "DeclareMathOperator" ? arguments[1] : arguments[0];
            if (subject is { } found && at > start)
            {
                orders.Add((name, preamble[found].Trim().TrimStart('\\'), preamble[start..at]));
                if (name == "usepackage" && arguments[0] is { } options)
                {
                    orders[^1] = (name, orders[^1].Subject, preamble[options]);
                }
                else if (name == "usepackage")
                {
                    orders[^1] = (name, orders[^1].Subject, string.Empty);
                }
            }
        }

        var needed = new StringBuilder(code);
        var kept = new List<string>();
        var isTikz = LatexDrawings.IsIn(code) || code.Contains("tikz", StringComparison.Ordinal);
        foreach (var (name, subject, text) in Enumerable.Reverse(orders))
        {
            var used = needed.ToString();
            switch (name)
            {
                case "usepackage":
                    foreach (var package in subject.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Reverse())
                    {
                        var use = Needed.FirstOrDefault(n => n.Package == package).Use;
                        if (use is null ? package is "tikz" or "xcolor" or "amsmath" or "amssymb" or "bm" : use.Split('|').Any(u => used.Contains(u, StringComparison.Ordinal)))
                        {
                            kept.Add("\\usepackage" + (text.Length > 0 ? "[" + text + "]" : string.Empty) + "{" + package + "}");
                        }
                    }

                    continue;
                case "tcbuselibrary" or "tcbset" when !used.Contains("tcolorbox", StringComparison.Ordinal):
                case "ctikzset" when !used.Contains("circuitikz", StringComparison.Ordinal):
                case "forestset" when !used.Contains("forest", StringComparison.Ordinal):
                case "setchemfig" when !used.Contains("chemfig", StringComparison.Ordinal):
                case "smartdiagramset" when !used.Contains("smartdiagram", StringComparison.Ordinal):
                case "pgfplotsset" or "usepgfplotslibrary" when !used.Contains("axis}", StringComparison.Ordinal) && !used.Contains("addplot", StringComparison.Ordinal):
                case "tikzset" or "usetikzlibrary" or "tikzstyle" when !isTikz:
                    continue;
                case "newcommand" or "renewcommand" or "providecommand" or "def" or "DeclareMathOperator" or "pgfmathsetmacro" when !Regex.IsMatch(used, @"\\" + Regex.Escape(subject.Trim('{', '}', ' ')) + "(?![a-zA-Z])"):
                case "definecolor" or "colorlet" when !Regex.IsMatch(used, @"\b" + Regex.Escape(subject) + @"\b"):
                case "pgfplotstableread" when !Regex.Matches(subject, @"\\[a-zA-Z]+").Any(m => used.Contains(m.Value, StringComparison.Ordinal)):
                    continue;
            }

            kept.Add(text.ReplaceLineEndings("\n"));
            needed.Append('\n').Append(text);
        }

        kept.Reverse();
        return [.. kept];
    }
}
