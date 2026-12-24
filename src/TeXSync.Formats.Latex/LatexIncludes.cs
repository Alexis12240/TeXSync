using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Formats.Latex;

/// <summary>Archivo que otro trae con <c>\input</c> o <c>\include</c>.</summary>
/// <param name="Path">Ruta en el disco.</param>
/// <param name="Command">La orden que lo trae, con lo que le sigue en su línea.</param>
/// <param name="Original">Su texto tal cual.</param>
/// <param name="Text">Su texto como va dentro del documento: con los archivos que trae a su vez y el fin de línea del principal.</param>
internal sealed record LatexInclude(string Path, string Command, string Original, string Text, Encoding Encoding)
{
    /// <summary>Lo último que se guardó en el disco.</summary>
    public string Saved { get; set; } = Original;
}

/// <summary>
/// Los archivos de un documento repartido en varios se leen como un solo texto: cada <c>\input</c> se sustituye por el
/// contenido de su archivo entre dos comentarios con una marca. Al guardar, lo que queda entre las marcas vuelve a su
/// archivo. Si una edición se llevó alguna de las dos, el contenido se queda donde está, que para LaTeX es lo mismo.
/// </summary>
internal static partial class LatexIncludes
{
    private const char Begin = '\uE000';
    private const char End = '\uE001';
    private static readonly SearchValues<char> NotInPaths = SearchValues.Create([.. "*?|<>\"\\#{}~", .. Path.GetInvalidPathChars()]);
    private const int MaxDepth = 8;
    private const int MaxLength = 8_000_000;

    /// <summary>Entornos cuyo contenido no es texto corriente: un comentario dentro podría verse o estropearlo.</summary>
    private static bool IsOpaque(string environment) =>
        environment.TrimEnd('*') is "verbatim" or "Verbatim" or "lstlisting" or "minted" or "comment" or "filecontents" or "tabular" or "tabularx" or "tabulary" or "longtable" or "array"
            or "tikzpicture" or "picture" or "alltt" or "tabbing"
        || LatexCommands.Formulas.ContainsKey(environment);

    /// <summary>El texto con el contenido de los archivos que trae; los que no se pueden insertar sin riesgo quedan como están.</summary>
    /// <param name="decode">Texto y codificación de unos bytes.</param>
    public static string Expand(string text, string directory, string newLine, Func<byte[], (string Text, Encoding Encoding)> decode, List<LatexInclude> includes) =>
        InputCommand().IsMatch(text) && !text.Contains(Begin, StringComparison.Ordinal) && !text.Contains(End, StringComparison.Ordinal)
            ? Expand(text, new Context(directory, newLine, decode, includes, new HashSet<string>(StringComparer.OrdinalIgnoreCase)), 0) : text;

    private sealed record Context(
        string Directory, string NewLine, Func<byte[], (string Text, Encoding Encoding)> Decode, List<LatexInclude> Includes, HashSet<string> Seen)
    {
        public int Length { get; set; }
    }

    private static string Expand(string s, Context context, int depth)
    {
        var result = new StringBuilder(s.Length);
        var copied = 0;
        var opaque = 0;
        for (var i = 0; i < s.Length;)
        {
            if (s[i] == '%')
            {
                i = LatexLexer.Comment(s, i, s.Length);
                continue;
            }

            if (s[i] != '\\')
            {
                i++;
                continue;
            }

            var at = i;
            var name = LatexLexer.Command(s, at, s.Length, out i);
            if (name is "begin" or "end")
            {
                var next = i;
                opaque += LatexLexer.Arguments(s, ref next, s.Length, "m")[0] is { } environment && IsOpaque(s[environment].Trim()) ? (name == "begin" ? 1 : -1) : 0;
                continue;
            }

            if (name is not ("input" or "include") || opaque > 0 || depth >= MaxDepth || InputCommand().Match(s, at) is not { Success: true } command || command.Index != at
                || !s.AsSpan(s.LastIndexOf('\n', at) + 1, at - s.LastIndexOf('\n', at) - 1).IsWhiteSpace())
            {
                continue;
            }

            i = at + command.Length;
            if (command.Groups["name"].Value.Trim().EndsWith(".pgf", StringComparison.OrdinalIgnoreCase))
            {
                continue; // Un dibujo de matplotlib: miles de trazos que nadie edita a mano.
            }

            if (Read(command.Groups["name"].Value.Trim(), context) is not var (path, original, encoding))
            {
                continue;
            }

            var index = context.Includes.Count;
            context.Includes.Add(null!); // Su sitio, antes que los que trae él.
            var content = Expand(Regex.Replace(original, "\r\n?|\n", context.NewLine), context, depth + 1);
            context.Includes[index] = new LatexInclude(path, command.Value, original, content, encoding);
            var number = index.ToString(CultureInfo.InvariantCulture);
            result.Append(s, copied, at - copied).Append('%').Append(Begin).Append(number).Append(context.NewLine).Append(content);
            if (content.Length > 0 && content[^1] != '\n')
            {
                result.Append(context.NewLine);
            }

            result.Append('%').Append(End).Append(number).Append(context.NewLine);
            copied = i;
        }

        return result.Append(s, copied, s.Length - copied).ToString();
    }

    private static (string Path, string Text, Encoding Encoding)? Read(string name, Context context)
    {
        if (name.Length == 0 || Path.IsPathRooted(name) || name.AsSpan().ContainsAny(NotInPaths))
        {
            return null;
        }

        // Como TeX: primero con .tex y siempre desde la carpeta del archivo principal.
        var path = Path.GetFullPath(Path.Combine(context.Directory, name));
        path = File.Exists(path + ".tex") ? path + ".tex" : path;
        if (!File.Exists(path) || context.Seen.Contains(path) || new FileInfo(path).Length + context.Length > MaxLength)
        {
            return null; // Uno que se trae dos veces no puede tener dos contenidos: solo se abre el primero.
        }

        var (text, encoding) = context.Decode(File.ReadAllBytes(path));
        if (!IsWhole(text))
        {
            return null;
        }

        context.Seen.Add(path);
        context.Length += text.Length;
        return (path, text, encoding);
    }

    /// <summary>¿Cierra todo lo que abre y no cambia cómo se lee lo que le sigue?</summary>
    private static bool IsWhole(string s)
    {
        if (s.Contains("\\documentclass", StringComparison.Ordinal) || s.Contains("\\begin{document}", StringComparison.Ordinal) || s.Contains("\\endinput", StringComparison.Ordinal)
            || s.Contains("\\catcode", StringComparison.Ordinal) || s.Contains(Begin, StringComparison.Ordinal) || s.Contains(End, StringComparison.Ordinal))
        {
            return false;
        }

        var braces = 0;
        var environments = new Stack<string>();
        for (var i = 0; i < s.Length;)
        {
            switch (s[i])
            {
                case '%':
                    i = LatexLexer.Comment(s, i, s.Length);
                    continue;
                case '{':
                    braces++;
                    break;
                case '}' when --braces < 0:
                    return false;
                case '\\':
                    var name = LatexLexer.Command(s, i, s.Length, out i);
                    if (braces == 0 && name is "begin" or "end") // Dentro de llaves puede ser la definición de una orden.
                    {
                        var next = i;
                        var environment = LatexLexer.Arguments(s, ref next, s.Length, "m")[0] is { } range ? s[range].Trim() : string.Empty;
                        if (name == "begin")
                        {
                            environments.Push(environment);
                            if (environment.StartsWith("verbatim", StringComparison.Ordinal) || environment is "lstlisting" or "minted" or "comment")
                            {
                                i = Math.Max(i, s.IndexOf("\\end{" + environment + "}", i, StringComparison.Ordinal));
                            }
                        }
                        else if (environments.Count == 0 || environments.Pop() != environment)
                        {
                            return false;
                        }
                    }

                    continue;
            }

            i++;
        }

        return braces == 0 && environments.Count == 0;
    }

    /// <summary>Todo en un solo texto, sin marcas.</summary>
    public static string Join(string marked) => MarkLine().Replace(marked, string.Empty);

    /// <summary>Reparte el texto: el del archivo principal, con sus órdenes otra vez, y el de cada archivo que sigue aparte.</summary>
    public static (string Main, List<(LatexInclude Include, string Text)> Parts) Split(string marked, List<LatexInclude> includes)
    {
        var parts = new List<(LatexInclude, string)>();
        var main = Split(marked, includes, parts);
        return (main, parts);
    }

    private static string Split(string text, List<LatexInclude> includes, List<(LatexInclude Include, string Text)> parts)
    {
        var result = new StringBuilder(text.Length);
        var at = 0;
        while (MarkLine().Match(text, at) is { Success: true } mark)
        {
            result.Append(text, at, mark.Index - at);
            at = mark.Index + mark.Length;
            if (mark.Groups[1].Value[0] != Begin || !int.TryParse(mark.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= includes.Count
                || parts.Exists(p => ReferenceEquals(p.Include, includes[index])) || Closing(text, at, index) is not { } close)
            {
                continue;
            }

            var include = includes[index];
            var content = text[at..close.Index];
            var place = parts.Count;
            parts.Add((include, string.Empty));
            var inner = Split(content, includes, parts);
            var expected = include.Text.Length > 0 && include.Text[^1] != '\n';
            if (content == include.Text || (expected && content.TrimEnd('\r', '\n') == include.Text))
            {
                inner = include.Original; // Con sus propios fines de línea.
            }
            else if (include.Original.Contains("\r\n", StringComparison.Ordinal) != text.Contains("\r\n", StringComparison.Ordinal))
            {
                inner = include.Original.Contains('\n', StringComparison.Ordinal) ? Regex.Replace(inner, "\r\n|\n", include.Original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n") : inner;
            }

            parts[place] = (include, inner);
            result.Append(include.Command);
            at = close.Index + close.Length;
        }

        return result.Append(text, at, text.Length - at).ToString();
    }

    private static Match? Closing(string text, int at, int index)
    {
        for (var mark = MarkLine().Match(text, at); mark.Success; mark = mark.NextMatch())
        {
            if (mark.Groups[1].Value[0] == End && mark.Groups[2].Value == index.ToString(CultureInfo.InvariantCulture))
            {
                return mark;
            }
        }

        return null;
    }

    [GeneratedRegex(@"\\(?:input|include)(?![a-zA-Z])(?:\s*\{(?<name>[^{}%]*)\}|[ \t]+(?<name>[^\s{}\\%]+))[ \t]*(?:%[^\n]*)?(?:\r?\n|\z)")]
    private static partial Regex InputCommand();

    [GeneratedRegex("%([\uE000\uE001])([0-9]+)[^\n]*(?:\n|\\z)")]
    private static partial Regex MarkLine();
}
