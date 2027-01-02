using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Revisa un código LaTeX sin compilarlo: lo que se abre y no se cierra, órdenes mal escritas, paquetes, etiquetas, citas e
/// imágenes que faltan, y texto que se pierde. Cada problema dice dónde está y, si solo hay una forma razonable de
/// arreglarlo, la trae. Ante la duda calla: un aviso falso quita la confianza en los demás.
/// </summary>
public static partial class LatexCheck
{
    /// <summary>Los problemas de <paramref name="code"/>, los graves primero y en el orden del código.</summary>
    /// <param name="document">El documento que se leyó de ese código, por sus archivos; <c>null</c> si no se sabe.</param>
    /// <param name="suggestions">Con los detalles de estilo.</param>
    /// <param name="unsaved">Rutas de las imágenes que aún no están en su carpeta porque se escriben al guardar.</param>
    public static ImmutableArray<LatexProblem> Of(string code, Document? document = null, bool suggestions = true, ImmutableArray<string> unsaved = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        return new Scan(code, document?.Source as LatexSource, suggestions, unsaved.IsDefault ? [] : unsaved).Run();
    }

    /// <summary>El código con todo lo que se puede arreglar solo, menos las sugerencias, y cuántos arreglos son.</summary>
    public static (string Code, int Count) FixAll(string code, Document? document = null)
    {
        var count = 0;
        for (; count < 60 && Of(code, document, suggestions: false).FirstOrDefault(p => p.Fix is not null) is { } problem; count++)
        {
            code = Apply(code, problem.Fix!);
        }

        return (code, count);
    }

    public static string Apply(string code, LatexFix fix)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(fix);
        return code.Remove(fix.Start, fix.Length).Insert(fix.Start, fix.Text);
    }

    private enum FrameKind
    {
        Brace,

        /// <summary>Un argumento de texto dentro de una fórmula (<c>\text{…}</c>).</summary>
        Text,
        Environment,

        /// <summary>Entre signos de dólar.</summary>
        Dollar,

        /// <summary>Entre <c>\(</c> y <c>\)</c> o <c>\[</c> y <c>\]</c>.</summary>
        Bracket,
    }

    /// <summary>Algo abierto. <paramref name="Name"/> es el entorno o cómo se abrió.</summary>
    /// <param name="IsFree">Dentro no se mira el texto: una tabla con columnas de fórmulas, por ejemplo.</param>
    private readonly record struct Frame(FrameKind Kind, string Name, int Start, int Length, bool IsFree = false);

    private sealed partial class Scan(string code, LatexSource? source, bool suggestions, ImmutableArray<string> unsaved)
    {
        private readonly List<LatexProblem> _problems = [];
        private readonly List<Frame> _open = [];

        /// <summary>Lo que definen el documento, sus archivos y los estilos de su carpeta.</summary>
        private readonly HashSet<string> _own = new(StringComparer.Ordinal);

        /// <summary>Órdenes propias que abren o cierran un entorno: <c>\newcommand{\be}{\begin{equation}}</c>.</summary>
        private readonly Dictionary<string, (string? Opens, string? Closes)> _shortcuts = new(StringComparer.Ordinal);

        private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
        private readonly HashSet<string> _otherLabels = new(StringComparer.Ordinal);
        private readonly HashSet<string> _citable = new(StringComparer.Ordinal);
        private readonly List<(int Start, int Length, string Command, string Key)> _references = [];
        private readonly List<(int Start, int Length, string Key)> _citations = [];
        private readonly Dictionary<string, (int Start, int Length, string By)> _needs = new(StringComparer.Ordinal);
        private readonly HashSet<string> _packages = new(StringComparer.Ordinal);
        private readonly List<string> _bibliographies = [];
        private readonly List<string> _folders = [];

        /// <summary>Se conocen todos los paquetes y la clase, así que se puede decir que falta uno.</summary>
        private bool _allKnown = true;

        /// <summary>Algún archivo que trae no se pudo leer: lo que falte puede estar en él.</summary>
        private bool _missingFile;

        /// <summary>Hay columnas definidas aparte, y pueden ser de fórmulas.</summary>
        private bool _ownColumns;

        private int _documentStart = -1;
        private int[] _lines = [];

        private string? Directory => source?.Directory;

        /// <summary>Es un documento entero, y no un trozo que otro trae.</summary>
        private bool IsWhole => _documentStart >= 0;

        public ImmutableArray<LatexProblem> Run()
        {
            _lines = [0, .. Enumerable.Range(0, code.Length).Where(i => code[i] == '\n').Select(i => i + 1)];
            ReadPreamble(code, nested: 0);
            Walk();
            while (_open.Count > 0)
            {
                Unclosed(_open[^1], code.Length);
                _open.RemoveAt(_open.Count - 1);
            }

            if (IsWhole)
            {
                CheckReferences();
                CheckPackages();
            }

            return [.. _problems.OrderBy(p => p.Severity).ThenBy(p => p.Start)];
        }

        // ---- Antes de empezar: qué hay definido ----

        /// <summary>Lo que un texto define o carga; sigue con los estilos y archivos de la carpeta que trae.</summary>
        private void ReadPreamble(string text, int nested)
        {
            var plain = Comments().Replace(text, string.Empty);
            foreach (Match match in Definitions().Matches(plain))
            {
                _own.Add(match.Groups["name"].Value);
            }

            _ownColumns = _ownColumns || plain.Contains("\\newcolumntype", StringComparison.Ordinal);
            foreach (Match match in OwnEnvironments().Matches(plain))
            {
                _own.Add(match.Groups["name"].Value);
            }

            foreach (Match match in Shortcuts().Matches(plain))
            {
                var at = match.Index + match.Length - 1;
                if (LatexLexer.CloseBrace(plain, at, plain.Length) is > 0 and var end)
                {
                    var body = plain[at..end];
                    var opens = Regex.Match(body, @"\\begin\s*\{([^}]*)\}");
                    var closes = Regex.Match(body, @"\\end\s*\{([^}]*)\}");
                    if (opens.Success != closes.Success)
                    {
                        _shortcuts[match.Groups["name"].Value] = (opens.Success ? opens.Groups[1].Value : null, closes.Success ? closes.Groups[1].Value : null);
                    }
                }
            }

            foreach (Match match in Loads().Matches(plain))
            {
                var isClass = match.Groups["what"].Value is "documentclass" or "LoadClass";
                foreach (var name in match.Groups["name"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    Load(name, isClass, nested);
                }

                if (match.Groups["options"].Value.Contains("table", StringComparison.Ordinal) || match.Groups["options"].Value.Contains("xcolor", StringComparison.Ordinal))
                {
                    _packages.Add("colortbl");
                }
            }

            foreach (Match match in GraphicsPath().Matches(plain))
            {
                _folders.AddRange(Regex.Matches(match.Groups["folders"].Value, @"\{([^}]*)\}").Select(m => m.Groups[1].Value));
            }

            if (nested > 0)
            {
                _otherLabels.UnionWith(Labels().Matches(plain).Select(m => m.Groups["key"].Value));
                _citable.UnionWith(Items().Matches(plain).Select(m => m.Groups["key"].Value));
                _bibliographies.AddRange(Bibliographies().Matches(plain).SelectMany(m => m.Groups["key"].Value.Split(',', StringSplitOptions.TrimEntries)));
            }

            if (nested < 6)
            {
                foreach (Match match in Inputs().Matches(plain))
                {
                    if (Read(match.Groups["name"].Value.Trim(), ".tex") is { } other)
                    {
                        ReadPreamble(other, nested + 1);
                    }
                    else
                    {
                        _missingFile = _missingFile || match.Groups["name"].Value.Trim() is not "glyphtounicode";
                    }
                }
            }
        }

        private void Load(string name, bool isClass, int nested)
        {
            var known = isClass ? ClassBrings : Brings;
            if (!_packages.Add(name) && !isClass)
            {
                return;
            }

            if (known.TryGetValue(name, out var others))
            {
                foreach (var other in others)
                {
                    Load(other, isClass: false, nested);
                }
            }
            else if (nested < 6 && Read(name, isClass ? ".cls" : ".sty") is { } text)
            {
                ReadPreamble(text, nested + 1);
            }
            else if (!Brings.Values.Any(b => b.Contains(name)))
            {
                _allKnown = false;
            }
        }

        /// <summary>Un archivo de texto de la carpeta del documento; <c>null</c> si no está o no se puede leer.</summary>
        private string? Read(string name, string extension)
        {
            if (Directory is null || name.Length == 0 || Path.IsPathRooted(name) || name.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || name.StartsWith('\\'))
            {
                return null;
            }

            try
            {
                var path = Path.Combine(Directory, name);
                path = File.Exists(path + extension) ? path + extension : path;
                return File.Exists(path) && new FileInfo(path).Length < 4_000_000 ? File.ReadAllText(path, Encoding.UTF8) : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        // ---- El recorrido ----

        private bool InMath
        {
            get
            {
                for (var i = _open.Count - 1; i >= 0; i--)
                {
                    switch (_open[i].Kind)
                    {
                        case FrameKind.Text:
                            return false;
                        case FrameKind.Dollar or FrameKind.Bracket:
                        case FrameKind.Environment when Mathematical.Contains(_open[i].Name):
                            return true;
                    }
                }

                return false;
            }
        }

        /// <summary>Dentro de algo que no se conoce, o que tiene su propia forma de escribir.</summary>
        private bool InForeign => _open.Exists(f => f.Kind == FrameKind.Environment && (f.IsFree || Foreign.Contains(f.Name) || !Environments.Contains(f.Name)));

        private bool InTable => _open.Exists(f => f.Kind == FrameKind.Environment && Tabular.Contains(f.Name));

        private void Walk()
        {
            var i = 0;
            while (i < code.Length)
            {
                switch (code[i])
                {
                    case '%':
                        LostText(i);
                        i = LatexLexer.Comment(code, i, code.Length);
                        break;
                    case '\\':
                        i = Command(i);
                        break;
                    case '{':
                        _open.Add(new Frame(FrameKind.Brace, "{", i++, 1));
                        break;
                    case '}':
                        CloseBrace(i++);
                        break;
                    case '$':
                        i = Dollar(i);
                        break;
                    case '\n' when LatexLexer.Spaces(code, i, code.Length, out var paragraph) is var next:
                        if (paragraph)
                        {
                            EndParagraph(i);
                        }

                        i = next;
                        break;
                    default:
                        Character(i);
                        i++;
                        break;
                }
            }
        }

        /// <summary>«Llegó al 9 % de su valor»: lo que sigue al signo no sale.</summary>
        private void LostText(int at)
        {
            var end = LineEnd(at);
            var before = at - 1;
            while (before >= 0 && code[before] == ' ')
            {
                before--;
            }

            if (IsWhole && at > _documentStart && before >= 0 && char.IsAsciiDigit(code[before]) && !code.AsSpan(at + 1, end - at - 1).IsWhiteSpace())
            {
                Add(LatexSeverity.Warning, at, end - at, "Este texto no va a salir en la página", "LaTeX toma como nota todo lo que sigue de «%». El signo se escribe con diagonal.", new LatexFix("Escribir \\%", at, 1, "\\%"));
            }
        }

        private void Character(int at)
        {
            var c = code[at];
            if (c is not ('_' or '^' or '&' or '"' or '.') || !IsWhole || at < _documentStart || InMath || InForeign)
            {
                return;
            }

            switch (c)
            {
                case '_' when !_packages.Contains("underscore"):
                    Add(LatexSeverity.Error, at, 1, "«_» solo funciona dentro de una fórmula", "Ponlo entre $ o escríbelo con diagonal.", new LatexFix("Escribir \\_", at, 1, "\\_"));
                    break;
                case '^' when at + 1 < code.Length && code[at + 1] != '^' && code[at - 1] != '^':
                    Add(LatexSeverity.Error, at, 1, "«^» solo funciona dentro de una fórmula", "Pon la expresión entre $, o usa \\textsuperscript.", null);
                    break;
                case '&' when !InTable:
                    Add(LatexSeverity.Error, at, 1, "«&» solo funciona dentro de una tabla", "Fuera de una tabla va con diagonal.", new LatexFix("Escribir \\&", at, 1, "\\&"));
                    break;
                case '"' when suggestions && Quoted().Match(code, at) is { Success: true } quoted && quoted.Index == at && !_open.Exists(f => f.Kind == FrameKind.Brace):
                    Add(LatexSeverity.Suggestion, at, quoted.Length, "Comillas rectas", "En LaTeX las comillas abren y cierran distinto.", new LatexFix("Usar ``…''", at, quoted.Length, $"``{quoted.Groups["text"].Value}''"));
                    break;
                case '.' when suggestions && LatexLexer.Is(code, at, code.Length, "...") && code[at - 1] != '.' && (at + 3 == code.Length || code[at + 3] != '.'):
                    Add(LatexSeverity.Suggestion, at, 3, "Puntos suspensivos", "\\dots deja mejor el espacio.", new LatexFix("Usar \\dots", at, 3, "\\dots{}"));
                    break;
            }
        }

        private int Command(int at)
        {
            var name = LatexLexer.Command(code, at, code.Length, out var next);
            var length = next - at;
            switch (name)
            {
                case "begin" or "end" when Argument(next, out var after) is { } environment:
                    return name == "begin" ? Begin(environment, at, after) : End(environment, at, after);
                case "(" or "[":
                    _open.Add(new Frame(FrameKind.Bracket, "\\" + name, at, 2));
                    return next;
                case ")" or "]":
                    CloseMath("\\" + (name == ")" ? "(" : "["), at);
                    return next;
                case "verb" or "lstinline" or "mintinline" or "path":
                    return Literal(name, next);
                case "url" or "nolinkurl" or "href":
                    Need(name, at, length);
                    SkipOptional(ref next);
                    return next < code.Length && code[next] == '{' ? AsWritten(next) : next;
                case "ExplSyntaxOn" or "iffalse":
                    var close = code.IndexOf(name == "iffalse" ? "\\fi" : "\\ExplSyntaxOff", next, StringComparison.Ordinal);
                    return close < 0 ? code.Length : close;
                case "def" or "gdef" or "edef" or "xdef":
                    return Definition(next);
                case "let":
                    return Meaning(next, 1);
                case "futurelet":
                    return Meaning(next, 2);
                case "label" when Argument(next, out var end) is { } key:
                    Label(key, at, end - at);
                    return end;
                case "bibitem":
                    SkipOptional(ref next);
                    if (Argument(next, out var item) is { } work)
                    {
                        _citable.Add(work);
                        return item;
                    }

                    return next;
                case "ref" or "eqref" or "pageref" or "autoref" or "cref" or "Cref" or "vref" or "nameref" when Argument(next, out var end) is { } keys:
                    foreach (var key in keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                    {
                        _references.Add((at, end - at, name, key));
                    }

                    Need(name, at, length);
                    return end;
                case "bibliography" or "addbibresource":
                    SkipOptional(ref next);
                    if (Argument(next, out var end2) is { } files)
                    {
                        _bibliographies.AddRange(files.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                        Need(name, at, length);
                        return end2;
                    }

                    return next;
                case "includegraphics":
                    Need(name, at, length);
                    next += next < code.Length && code[next] == '*' ? 1 : 0;
                    SkipOptional(ref next);
                    if (Argument(next, out var end3) is { } picture)
                    {
                        Picture(picture, at, end3 - at);
                        return end3;
                    }

                    return next;
                case "input" or "include" when Argument(next, out var end) is { } file:
                    if (Directory is not null && !file.Contains('\\', StringComparison.Ordinal) && file.Trim() != "glyphtounicode" && Read(file.Trim(), ".tex") is null)
                    {
                        Add(LatexSeverity.Error, at, end - at, $"No se encuentra el archivo «{file}»", "Se busca en la carpeta del documento.", null);
                    }

                    return end;
                case "nocite":
                    return SkipArguments(next, "m");
            }

            if (Cites().IsMatch(name))
            {
                SkipOptional(ref next);
                SkipOptional(ref next);
                if (Argument(next, out var end) is { } keys)
                {
                    _citations.AddRange(keys.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(k => (at, end - at, k)));
                    return end;
                }

                return next;
            }

            if (!char.IsAsciiLetter(name.Length > 0 ? name[0] : ' '))
            {
                return next;
            }

            if (_shortcuts.TryGetValue(name, out var shortcut))
            {
                if (shortcut.Opens is { } opens)
                {
                    _open.Add(new Frame(FrameKind.Environment, opens, at, length));
                }
                else if (_open.FindLastIndex(f => f.Kind == FrameKind.Environment && f.Name == shortcut.Closes) is >= 0 and var from)
                {
                    _open.RemoveRange(from, _open.Count - from);
                }

                return next;
            }

            // Un título dentro de una fórmula o de una llave sin cerrar: hasta aquí llegó lo anterior.
            if (LatexCommands.BookHeadings.Contains(name) || name == "part")
            {
                EndParagraph(at);
            }

            Need(name, at, length);
            Misspelt(name, at, length);
            if (Skipped.TryGetValue(name, out var signature))
            {
                return SkipArguments(next, signature);
            }

            // Un argumento de texto: dentro de una fórmula se sale de ella.
            if (next < code.Length && code[next] == '{' && (Prose.Contains(name) || LatexCommands.TextArguments.Contains(name)))
            {
                _open.Add(new Frame(name == "textcolor" ? FrameKind.Brace : FrameKind.Text, "\\" + name, next, 1));
                return next + 1;
            }

            return next;
        }

        /// <summary>El primer argumento entre llaves desde ahí, y dónde acaba; <c>null</c> si no está o no se cierra en su párrafo.</summary>
        private string? Argument(int at, out int end)
        {
            var start = LatexLexer.Blank(code, at, code.Length);
            var close = start < code.Length && code[start] == '{' ? LatexLexer.CloseBrace(code, start, Math.Min(code.Length, start + 2000)) : -1;
            end = close + 1;
            return close < 0 || code.AsSpan(start, close - start).IndexOf("\n\n") >= 0 ? null : code[(start + 1)..close];
        }

        private void SkipOptional(ref int at)
        {
            var start = LatexLexer.Blank(code, at, code.Length);
            if (start < code.Length && code[start] == '[' && LatexLexer.CloseBracket(code, start, code.Length) is > 0 and var close)
            {
                at = close + 1;
            }
        }

        /// <summary>Salta argumentos que no son texto; si alguno no se cierra, se queda donde empieza y ya se dirá.</summary>
        private int SkipArguments(int at, string signature)
        {
            var next = at;
            var found = LatexLexer.Arguments(code, ref next, code.Length, signature);
            return signature.Where((s, i) => s == 'm' && found[i] is null).Any() ? at : next;
        }

        private int Literal(string name, int at)
        {
            at += at < code.Length && code[at] == '*' ? 1 : 0;
            SkipOptional(ref at);
            if (name == "mintinline")
            {
                at = SkipArguments(at, "m");
            }

            if (at >= code.Length)
            {
                return at;
            }

            var end = code[at] == '{' ? AsWritten(at) : code.IndexOf(code[at], at + 1) + 1;
            return end <= 0 || end > LineEnd(at) ? at : end;
        }

        /// <summary>Salta un argumento donde <c>%</c> y la diagonal son letras, como una dirección; si no se cierra en su línea, se queda.</summary>
        private int AsWritten(int at)
        {
            var depth = 0;
            for (var i = at; i < LineEnd(at); i++)
            {
                depth += code[i] switch { '{' => 1, '}' => -1, _ => 0 };
                if (depth == 0)
                {
                    return i + 1;
                }
            }

            return at;
        }

        /// <summary>Lo que define <c>\def</c> no es texto.</summary>
        private int Definition(int at)
        {
            var brace = code.IndexOf('{', at);
            return brace < 0 || brace > LineEnd(at) ? LineEnd(at) : LatexLexer.CloseBrace(code, brace, code.Length) is > 0 and var close ? close + 1 : brace;
        }

        /// <summary>
        /// Lo que sigue a <c>\let</c>: la orden y, con un <c>=</c> o sin él, los signos que toma. No lleva llaves: la que
        /// venga detrás cierra lo que hubiera abierto antes.
        /// </summary>
        private int Meaning(int at, int taken)
        {
            at = Token(at);
            var equals = LatexLexer.Blank(code, at, code.Length);
            if (taken == 1 && equals < code.Length && code[equals] == '=')
            {
                at = equals + 1;
            }

            for (; taken > 0; taken--)
            {
                at = Token(at);
            }

            return at;
        }

        /// <summary>Salta un signo o una orden, también una interna como <c>\@empty</c>; una llave se queda, que se cuenta aparte.</summary>
        private int Token(int at)
        {
            at = LatexLexer.Blank(code, at, code.Length);
            if (at >= code.Length || code[at] is '{' or '}')
            {
                return at;
            }

            if (code[at] != '\\')
            {
                return at + 1;
            }

            var end = at + 1;
            while (end < code.Length && (char.IsAsciiLetter(code[end]) || code[end] == '@'))
            {
                end++;
            }

            return end == at + 1 ? Math.Min(code.Length, at + 2) : end;
        }

        private int Begin(string name, int at, int after)
        {
            if (name == "document")
            {
                // Lo que quedara abierto en el preámbulo se queda en él.
                while (_open.Count > 0)
                {
                    Unclosed(_open[^1], at);
                    _open.RemoveAt(_open.Count - 1);
                }

                _documentStart = after;
            }

            if (!Environments.Contains(name) && !_own.Contains(name) && Near(name, Environments) is { } right)
            {
                Add(LatexSeverity.Error, at, after - at, $"El entorno «{name}» no existe", $"Se parece a «{right}».", new LatexFix($"Cambiar a «{right}»", at, after - at, $"\\begin{{{right}}}"));
            }

            if (PackageOfEnvironment.TryGetValue(name, out var package))
            {
                _needs.TryAdd(package, (at, after - at, name));
            }

            _open.Add(new Frame(FrameKind.Environment, name, at, after - at));
            if (LatexCommands.Verbatim.Contains(name))
            {
                // Se queda al principio de su \end; si no lo tiene, todo lo que sigue es texto literal.
                var end = code.IndexOf($"\\end{{{name}}}", after, StringComparison.Ordinal);
                return end < 0 ? code.Length : end;
            }

            if (name != "array" && !LatexCommands.Tables.ContainsKey(name))
            {
                return after;
            }

            var next = SkipArguments(after, LatexCommands.Tables.GetValueOrDefault(name, "o") + "m");
            _open[^1] = _open[^1] with { IsFree = _ownColumns || code.AsSpan(after, next - after).Contains('$') };
            return next;
        }

        private int End(string name, int at, int after)
        {
            var from = _open.FindLastIndex(f => f.Kind == FrameKind.Environment && f.Name == name);
            if (from >= 0)
            {
                for (var i = _open.Count - 1; i > from; i--)
                {
                    Unclosed(_open[i], at);
                }

                _open.RemoveRange(from, _open.Count - from);
                return after;
            }

            var top = _open.FindLastIndex(f => f.Kind == FrameKind.Environment);
            if (top >= 0 && _open[top].Name != "document" && Distance(_open[top].Name, name) <= 3)
            {
                var open = _open[top].Name;
                Add(LatexSeverity.Error, at, after - at, $"Se abrió «{open}» y se cierra «{name}»", "El inicio y el final deben llamarse igual.", new LatexFix($"Cambiar a «{open}»", at, after - at, $"\\end{{{open}}}"));
                _open.RemoveRange(top, _open.Count - top);
            }
            else if (!_shortcuts.Values.Any(s => s.Opens == name))
            {
                Add(LatexSeverity.Error, at, after - at, $"Sobra \\end{{{name}}}", "No hay ningún inicio para este final.", new LatexFix("Quitarlo", at, after - at, string.Empty));
            }

            return after;
        }

        private void CloseBrace(int at)
        {
            var from = _open.FindLastIndex(f => f.Kind is FrameKind.Brace or FrameKind.Text);
            var environment = _open.FindLastIndex(f => f.Kind == FrameKind.Environment);
            if (from > environment)
            {
                // Una fórmula que se quedó abierta dentro de las llaves.
                for (var i = _open.Count - 1; i > from; i--)
                {
                    Unclosed(_open[i], at);
                }

                _open.RemoveRange(from, _open.Count - from);
            }
            else
            {
                Add(LatexSeverity.Error, at, 1, "Sobra una llave", "No hay ninguna { abierta antes.", new LatexFix("Quitarla", at, 1, string.Empty));
            }
        }

        private int Dollar(int at)
        {
            var display = at + 1 < code.Length && code[at + 1] == '$';
            var from = _open.FindLastIndex(f => f.Kind is FrameKind.Dollar or FrameKind.Text or FrameKind.Environment);
            if (from >= 0 && _open[from].Kind == FrameKind.Dollar)
            {
                for (var i = _open.Count - 1; i > from; i--)
                {
                    Unclosed(_open[i], at);
                }

                var length = _open[from].Length;
                _open.RemoveRange(from, _open.Count - from);
                return at + (display ? length : 1);
            }

            if (InMath && !InForeign)
            {
                Add(LatexSeverity.Error, at, display ? 2 : 1, "Sobra «$»", "Aquí ya se está dentro de una fórmula.", new LatexFix("Quitarlo", at, display ? 2 : 1, string.Empty));
                return at + (display ? 2 : 1);
            }

            _open.Add(new Frame(FrameKind.Dollar, display ? "$$" : "$", at, display ? 2 : 1));
            return at + (display ? 2 : 1);
        }

        private void CloseMath(string opened, int at)
        {
            var from = _open.FindLastIndex(f => f.Kind == FrameKind.Bracket && f.Name == opened);
            if (from < 0)
            {
                if (!InForeign)
                {
                    Add(LatexSeverity.Error, at, 2, $"Sobra «{code.AsSpan(at, 2)}»", "No hay ninguna fórmula abierta antes.", new LatexFix("Quitarlo", at, 2, string.Empty));
                }

                return;
            }

            for (var i = _open.Count - 1; i > from; i--)
            {
                Unclosed(_open[i], at);
            }

            _open.RemoveRange(from, _open.Count - from);
        }

        /// <summary>Una fórmula no puede pasar de un párrafo a otro, ni la llave de una orden de texto corto.</summary>
        private void EndParagraph(int at)
        {
            while (_open.FindLastIndex(f => f.Kind is FrameKind.Dollar or FrameKind.Bracket || (f.Kind == FrameKind.Text && Short.Contains(f.Name))) is >= 0 and var from
                && !_open.Skip(from).Any(f => f.Kind == FrameKind.Environment))
            {
                for (var i = _open.Count - 1; i >= from; i--)
                {
                    Unclosed(_open[i], at);
                }

                _open.RemoveRange(from, _open.Count - from);
            }
        }

        /// <param name="limit">Hasta dónde podía llegar: ahí se notó que falta.</param>
        private void Unclosed(Frame frame, int limit)
        {
            var end = Math.Min(LineEnd(frame.Start), limit);
            switch (frame.Kind)
            {
                case FrameKind.Environment:
                    var name = frame.Name;
                    var at = Heading().Match(code, frame.Start + frame.Length) is { Success: true } heading && heading.Index < limit ? heading.Index : LineStart(limit);
                    at = Math.Max(at, Math.Min(limit, frame.Start + frame.Length));
                    var before = at > 0 && code[at - 1] != '\n' ? NewLine : string.Empty;
                    Add(LatexSeverity.Error, frame.Start, frame.Length, $"Falta cerrar «{name}»", $"Se abre aquí y nunca llega su \\end{{{name}}}.", new LatexFix($"Agregar \\end{{{name}}}", at, 0, $"{before}\\end{{{name}}}{NewLine}"));
                    break;
                case FrameKind.Brace or FrameKind.Text:
                    var brace = Trimmed(end, " \t\r.,;:");
                    Add(LatexSeverity.Error, frame.Start, Math.Max(1, end - frame.Start), "Falta cerrar una llave", "Lo que abre con { tiene que terminar con }.", new LatexFix("Agregar }", Math.Max(brace, frame.Start + 1), 0, "}"));
                    break;
                default:
                    var close = frame.Name switch { "\\(" => "\\)", "\\[" => "\\]", _ => frame.Name };
                    var place = frame.Name == "$" ? WordEnd(frame.Start + 1, end) : Trimmed(end, " \t\r");
                    Add(LatexSeverity.Error, frame.Start, Math.Max(1, end - frame.Start), "Falta cerrar una fórmula", $"Cada {frame.Name} que abre necesita su {close}.", new LatexFix($"Agregar {close}", place, 0, close));
                    break;
            }
        }

        /// <summary>Dónde acaba lo que parece una fórmula sin cerrar: en el primer espacio, sin su puntuación.</summary>
        private int WordEnd(int at, int limit)
        {
            var end = at;
            while (end < limit && !LatexLexer.IsSpace(code[end]))
            {
                end++;
            }

            return Math.Max(at, Trimmed(end, ".,;:)"));
        }

        private int Trimmed(int end, string characters)
        {
            while (end > 0 && characters.Contains(code[end - 1], StringComparison.Ordinal))
            {
                end--;
            }

            return end;
        }

        // ---- Nombres, etiquetas y archivos ----

        private void Need(string command, int at, int length)
        {
            if (PackageOf.TryGetValue(command, out var package) && !_own.Contains(command))
            {
                _needs.TryAdd(package, (at, length, "\\" + command));
            }
        }

        /// <summary>«renew…», «provide…» o «Declare…» de una orden conocida: existe, aunque no esté en la lista.</summary>
        private static bool IsVariant(string name) => name.StartsWith("re", StringComparison.Ordinal) && Commands.Contains(name[2..])
            || name.StartsWith("provide", StringComparison.Ordinal) && Commands.Contains("new" + name["provide".Length..]);

        private void Misspelt(string name, int at, int length)
        {
            if (name.Length < 4 || Commands.Contains(name) || _own.Contains(name) || IsVariant(name) || Near(name, Commands) is not { } right)
            {
                return;
            }

            Add(LatexSeverity.Error, at, length, $"«\\{name}» no existe", $"Se parece a \\{right}.", new LatexFix($"Cambiar a \\{right}", at, length, "\\" + right));
        }

        private void Label(string key, int at, int length)
        {
            if (key.Contains('#', StringComparison.Ordinal))
            {
                return;
            }

            if (_labels.TryGetValue(key, out var first))
            {
                Add(LatexSeverity.Warning, at, length, $"La etiqueta «{key}» está repetida", $"Ya se usa en la línea {LineOf(first)}.", null);
            }

            _labels.TryAdd(key, at);
        }

        private void Picture(string name, int at, int length)
        {
            if (Directory is null || name.AsSpan().ContainsAny('\\', '#', '{') || source!.Loose.Keys.Concat(unsaved).Any(k => k.StartsWith(name.Trim(), StringComparison.OrdinalIgnoreCase)) || LatexFigures.Exists(Directory, _folders, name.Trim()))
            {
                return;
            }

            Add(LatexSeverity.Error, at, length, $"No se encuentra la imagen «{name}»", "Se busca en la carpeta del documento. Puedes añadirla en Archivos.", null);
        }

        private void CheckReferences()
        {
            foreach (var (start, length, command, key) in _references)
            {
                if (_missingFile || _labels.ContainsKey(key) || _otherLabels.Contains(key) || (key is "LastPage" or "VeryLastPage" && (_packages.Contains("lastpage") || _packages.Contains("pageslts"))) || key.AsSpan().ContainsAny('\\', '#') || _packages.Contains("xr") || _packages.Contains("xr-hyper"))
                {
                    continue;
                }

                var near = Near(key, _labels.Keys.Concat(_otherLabels), loose: true);
                var at = code.IndexOf(key, start, StringComparison.Ordinal);
                Add(LatexSeverity.Warning, start, length, $"No existe la etiqueta «{key}»", "En la página saldría «??» en lugar del número.", near is null ? null : new LatexFix($"Cambiar a «{near}»", at, key.Length, near));
            }

            if (_citations.Count == 0 || _missingFile)
            {
                return;
            }

            foreach (var file in _bibliographies.Distinct(StringComparer.Ordinal))
            {
                if ((source?.Loose.TryGetValue(file, out var bytes) == true ? Encoding.UTF8.GetString(bytes.Span) : Read(file, ".bib")) is not { } bib)
                {
                    return;
                }

                _citable.UnionWith(BibEntries().Matches(bib).Select(m => m.Groups["key"].Value));
            }

            foreach (var (start, length, key) in _citations.Where(c => !_citable.Contains(c.Key) && c.Key != "*" && !c.Key.AsSpan().ContainsAny('\\', '#')))
            {
                var near = Near(key, _citable, loose: true);
                Add(LatexSeverity.Warning, start, length, $"No existe la cita «{key}»", "En la página saldría «?» en lugar de la referencia.", near is null ? null : new LatexFix($"Cambiar a «{near}»", code.IndexOf(key, start, StringComparison.Ordinal), key.Length, near));
            }
        }

        private void CheckPackages()
        {
            if (!_allKnown || _missingFile)
            {
                return;
            }

            foreach (var (package, (start, length, by)) in _needs)
            {
                var has = _packages.Contains(package) || package switch
                {
                    "xcolor" => _packages.Contains("color"),
                    "amssymb" => _packages.Contains("amsfonts") && by is "\\mathbb" or "\\mathfrak",
                    "amsmath" => by == "\\text" && _packages.Contains("amstext"),
                    "amsthm" => _packages.Contains("ntheorem"),
                    "comment" => _packages.Contains("verbatim"),
                    "siunitx" => by == "\\qty" && _packages.Contains("physics"),
                    "colortbl" => _packages.Contains("nicematrix") || _packages.Contains("tabularray"),
                    _ => false,
                };
                if (has || PackagePlace().Matches(code).LastOrDefault() is not { } last)
                {
                    continue;
                }

                Add(LatexSeverity.Error, start, length, $"«{by}» necesita el paquete {package}", "Sin él, el documento no compila.", new LatexFix($"Agregar {package}", last.Index + last.Length, 0, $"{NewLine}\\usepackage{{{package}}}"));
            }
        }

        // ---- Piezas ----

        private string NewLine => code.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        private int LineOf(int at)
        {
            var found = Array.BinarySearch(_lines, at);
            return found < 0 ? ~found : found + 1;
        }

        private int LineStart(int at) => at <= 0 ? 0 : code.LastIndexOf('\n', at - 1) + 1;

        private int LineEnd(int at) => code.IndexOf('\n', at) is >= 0 and var end ? end : code.Length;

        private void Add(LatexSeverity severity, int start, int length, string title, string reason, LatexFix? fix) =>
            _problems.Add(new LatexProblem(severity, start, length, LineOf(start), title, reason, fix));
    }

    /// <summary>El nombre conocido al que más se parece uno que no lo es; <c>null</c> si ninguno está cerca o hay dudas.</summary>
    /// <param name="loose">Con nombres propios, como las etiquetas, se admite más diferencia.</param>
    private static string? Near(string name, IEnumerable<string> known, bool loose = false)
    {
        var limit = loose ? Math.Max(1, name.Length / 4) : name.Length >= 9 ? 2 : 1;
        string? best = null;
        foreach (var candidate in known)
        {
            if (Math.Abs(candidate.Length - name.Length) <= limit && candidate.Length > 2 && Distance(name, candidate) is var distance && distance <= limit)
            {
                (best, limit) = distance < limit || best is null || string.CompareOrdinal(candidate, best) < 0 ? (candidate, distance) : (best, limit);
            }
        }

        return best;
    }

    /// <summary>Cuántas letras hay que poner, quitar, cambiar o intercambiar con la de al lado.</summary>
    private static int Distance(string a, string b)
    {
        var before = new int[b.Length + 1];
        var last = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var row = new int[b.Length + 1];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                row[j] = Math.Min(Math.Min(last[j] + 1, row[j - 1] + 1), last[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    row[j] = Math.Min(row[j], before[j - 2] + 1);
                }
            }

            (before, last) = (last, row);
        }

        return last[b.Length];
    }

    /// <summary>Órdenes con argumentos que no son texto, con su firma (<see cref="LatexCommands.Invisible"/>).</summary>
    internal static readonly FrozenDictionary<string, string> Skipped = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["newcommand"] = "*moom", ["renewcommand"] = "*moom", ["providecommand"] = "*moom", ["DeclareRobustCommand"] = "*moom", ["newenvironment"] = "*moomm", ["renewenvironment"] = "*moomm",
        ["NewDocumentCommand"] = "mmm", ["RenewDocumentCommand"] = "mmm", ["DeclareDocumentCommand"] = "mmm", ["NewDocumentEnvironment"] = "mmmm", ["DeclareMathOperator"] = "*mm", ["newcolumntype"] = "mom",
        ["DeclarePairedDelimiter"] = "mmm", ["usepackage"] = "om", ["documentclass"] = "om", ["RequirePackage"] = "om", ["hypersetup"] = "m", ["graphicspath"] = "m", ["lstset"] = "m", ["tikzset"] = "m", ["pgfplotsset"] = "m", ["sisetup"] = "m",
        ["tcbset"] = "m", ["lstdefinestyle"] = "mm", ["lstdefinelanguage"] = "omom", ["captionsetup"] = "om", ["geometry"] = "m", ["setlist"] = "om", ["titleformat"] = "*momm", ["definecolor"] = "mmm", ["colorlet"] = "mm",
        ["includepdf"] = "om", ["lstinputlisting"] = "om", ["inputminted"] = "omm", ["includestandalone"] = "om", ["includesvg"] = "om", ["bibliographystyle"] = "m", ["pagestyle"] = "m", ["thispagestyle"] = "m",
        ["hyperref"] = "o", ["phantomsection"] = "", ["hypertarget"] = "m", ["hyperlink"] = "m", ["tag"] = "*m", ["index"] = "om", ["glossary"] = "m", ["gls"] = "om", ["glspl"] = "om", ["Gls"] = "om", ["acrshort"] = "om", ["acrlong"] = "om", ["acrfull"] = "om",
        ["newacronym"] = "ommm", ["newglossaryentry"] = "mm", ["ce"] = "m", ["cee"] = "m", ["chemfig"] = "om", ["num"] = "om", ["unit"] = "om", ["si"] = "om", ["SI"] = "omom", ["qty"] = "omm", ["ang"] = "om", ["SIrange"] = "ommm", ["numrange"] = "omm",
        ["externaldocument"] = "om", ["import"] = "mm", ["subimport"] = "mm", ["directlua"] = "m", ["pdfinfo"] = "m", ["special"] = "m", ["tikz"] = "om", ["usetikzlibrary"] = "m", ["DeclareUnicodeCharacter"] = "mm", ["newtcolorbox"] = "omoom",
        ["ifthenelse"] = "m", ["setlength"] = "mm", ["addtolength"] = "mm", ["setcounter"] = "mm", ["selectlanguage"] = "m", ["qrcode"] = "om", ["multicolumn"] = "mm", ["cmidrule"] = "pm", ["pgfmathsetmacro"] = "mm", ["ensuremath"] = "m", ["substack"] = "m",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Órdenes con texto corriente, además de las del lector.</summary>
    internal static readonly FrozenSet<string> Prose = new[]
    {
        "title", "caption", "footnote", "part", "chapter", "section", "subsection", "subsubsection", "paragraph", "subparagraph", "fbox", "hbox", "intertext", "shortintertext", "frametitle", "framesubtitle", "enquote", "textquote",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Las que nadie usa para más de un párrafo: una línea en blanco es que falta su llave.</summary>
    private static readonly FrozenSet<string> Short = new[]
    {
        "\\textbf", "\\textit", "\\emph", "\\underline", "\\texttt", "\\textsc", "\\textsf", "\\textrm", "\\textsl", "\\title", "\\caption", "\\part", "\\chapter", "\\section", "\\subsection", "\\subsubsection", "\\paragraph", "\\subparagraph",
        "\\frametitle", "\\text", "\\mbox", "\\enquote",
    }.ToFrozenSet(StringComparer.Ordinal);

    [GeneratedRegex(@"(?<!\\)(?:\\\\)*%.*")]
    private static partial Regex Comments();

    [GeneratedRegex(@"\\(?:(?:re)?newcommand|providecommand|DeclareRobustCommand|DeclareMathOperator|(?:New|Renew|Declare|Provide)DocumentCommand|DeclarePairedDelimiter\w*|DeclareMathSymbol|DeclareMathAlphabet|DeclareTextFontCommand|DeclareSIUnit|DeclareNewTColorBox|newif|newlength|newsavebox|newcount|newdimen|newtoks|newbox|newfontfamily|newfontface|[egx]?def|let|global\\let|newrobustcmd|newcommandx)\*?(?:\[[^\]]*\])?\s*\{?\s*\\(?:if(?=[A-Z]))?(?<name>[A-Za-z@]+)")]
    private static partial Regex Definitions();

    [GeneratedRegex(@"\\(?:(?:re)?newenvironment|newtheorem|declaretheorem|(?:New|Renew|Declare)DocumentEnvironment|newtcolorbox|newtcbtheorem|newtcbox|newmdenv|newmdtheoremenv|lstnewenvironment|newminted|newlist|newfloat|DeclareFloatingEnvironment|NewEnviron|newenvironmentx)\*?\s*(?:\[[^\]]*\])*\s*\{(?<name>[^}\\]+)\}")]
    private static partial Regex OwnEnvironments();

    [GeneratedRegex(@"\\(?:(?:re)?newcommand\*?\s*\{?\s*\\(?<name>[A-Za-z]+)\s*\}?|def\s*\\(?<name>[A-Za-z]+))\s*(?:\[[^\]]*\])*\s*(?:#\d)*\{")]
    private static partial Regex Shortcuts();

    [GeneratedRegex(@"\\(?<what>usepackage|RequirePackage|documentclass|LoadClass)\s*(?:\[(?<options>[^\]]*)\])?\s*\{(?<name>[^}]*)\}")]
    private static partial Regex Loads();

    [GeneratedRegex(@"\\graphicspath\s*\{(?<folders>(?:\s*\{[^}]*\}\s*)+)\}")]
    private static partial Regex GraphicsPath();

    [GeneratedRegex(@"\\(?:input|include|subfile)\s*\{(?<name>[^}\\#]*)\}")]
    private static partial Regex Inputs();

    [GeneratedRegex(@"\\label\s*\{(?<key>[^}]*)\}")]
    private static partial Regex Labels();

    [GeneratedRegex(@"\\bibitem\s*(?:\[[^\]]*\])?\s*\{(?<key>[^}]*)\}")]
    private static partial Regex Items();

    [GeneratedRegex(@"\\(?:bibliography|addbibresource)\s*(?:\[[^\]]*\])?\s*\{(?<key>[^}]*)\}")]
    private static partial Regex Bibliographies();

    [GeneratedRegex(@"@\w+\s*[{(]\s*(?<key>[^,\s}]+)\s*,")]
    private static partial Regex BibEntries();

    [GeneratedRegex(@"^(?:cite(?:[pt]|alt|alp|author|year|yearpar|num)?|parencite|textcite|footcite|autocite|supercite|fullcite|smartcite|onlinecite)s?$")]
    private static partial Regex Cites();

    [GeneratedRegex("\"(?<text>[^\"\\n\\\\{}$]+)\"")]
    private static partial Regex Quoted();

    /// <summary>Donde se nota que lo de antes debió cerrarse.</summary>
    [GeneratedRegex(@"^[ \t]*\\(?:(?:part|chapter|section|subsection|subsubsection)\b|end\s*\{document\})", RegexOptions.Multiline)]
    private static partial Regex Heading();

    /// <summary>Tras el último paquete o, si no hay ninguno, tras la clase.</summary>
    [GeneratedRegex(@"^[ \t]*\\usepackage\s*(?:\[[^\]]*\])?\s*\{[^}]*\}|^[ \t]*\\documentclass\s*(?:\[[^\]]*\])?\s*\{[^}]*\}", RegexOptions.Multiline)]
    private static partial Regex PackagePlace();
}
