using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>De qué clase es lo que se ofrece al escribir.</summary>
public enum LatexSuggestionKind
{
    Command,
    Environment,
    Label,
    Citation,
    File,
    Package,
}

/// <summary>Algo que se puede escribir en el sitio del cursor.</summary>
/// <param name="Name">Lo que se busca y se ve.</param>
/// <param name="Code">Lo que se escribe; el cursor queda en <c>|</c>, o al final si no lo lleva.</param>
/// <param name="Detail">Para qué sirve, o a qué se refiere.</param>
/// <param name="Package">El paquete que hace falta y el documento no carga.</param>
public sealed record LatexSuggestion(LatexSuggestionKind Kind, string Name, string Code, string? Detail = null, string? Package = null);

/// <summary>Lo que se puede escribir donde está el cursor.</summary>
/// <param name="Start">Dónde empieza lo que ya se lleva escrito, que se reemplaza.</param>
/// <param name="Typed">Lo que ya se lleva escrito.</param>
/// <param name="All">Todo lo que cabe ahí, lo más probable primero.</param>
public sealed record LatexCompletions(int Start, string Typed, ImmutableArray<LatexSuggestion> All)
{
    /// <summary>
    /// Lo que encaja con <paramref name="typed"/>: primero lo que empieza así, luego lo que lo lleva dentro (en etiquetas, citas y
    /// archivos, también en su descripción).
    /// </summary>
    public ImmutableArray<LatexSuggestion> Matching(string typed, int most = 60)
    {
        ArgumentNullException.ThrowIfNull(typed);
        return [.. All.Select(s => (Suggestion: s, Rank: Rank(s, typed))).Where(s => s.Rank < int.MaxValue).OrderBy(s => s.Rank).Take(most).Select(s => s.Suggestion)];
    }

    private static int Rank(LatexSuggestion suggestion, string typed)
    {
        var name = suggestion.Name;
        if (typed.Length == 0 || name.StartsWith(typed, StringComparison.Ordinal))
        {
            return name.Length == typed.Length ? 0 : 1;
        }

        if (name.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return suggestion.Kind is LatexSuggestionKind.Command or LatexSuggestionKind.Environment ? int.MaxValue
            : name.Contains(typed, StringComparison.OrdinalIgnoreCase) ? 3
            : suggestion.Detail is { } detail && typed.Length > 1 && LatexCompletion.Holds(detail, typed) ? 4 : int.MaxValue;
    }
}

/// <summary>
/// Qué se puede escribir en un sitio de un código LaTeX: órdenes y entornos, también los que define el documento; etiquetas,
/// fuentes, archivos de su carpeta, paquetes y clases. Donde no se sabe qué va, calla.
/// </summary>
public static partial class LatexCompletion
{
    private const int MaxFiles = 400;

    /// <summary>Lo que va en <paramref name="caret"/>; <c>null</c> si ahí no se ofrece nada.</summary>
    /// <param name="document">El documento que se leyó de ese código, por sus fuentes y su carpeta; <c>null</c> si no se sabe.</param>
    public static LatexCompletions? At(string code, int caret, Document? document = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(caret, code.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(caret);
        var line = code.LastIndexOf('\n', Math.Max(caret - 1, 0), Math.Max(caret, 0)) + 1;
        if (InComment(code, line, caret) || InVerbatim(code, caret))
        {
            return null;
        }

        var start = caret;
        while (start > line && char.IsAsciiLetter(code[start - 1]))
        {
            start--;
        }

        if (start > line && code[start - 1] == '\\' && !IsEscaped(code, start - 1))
        {
            return new(start, code[start..caret], CommandsFor(code, document));
        }

        var open = OpenBrace(code, caret);
        if (open < 0 || CommandBefore(code, open) is not { } command)
        {
            return null;
        }

        var source = document?.Source as LatexSource;
        var (all, several) = command switch
        {
            "begin" => (EnvironmentsFor(code, open, caret), false),
            "end" => (OpenEnvironments(code, open), false),
            "ref" or "eqref" or "pageref" or "autoref" or "nameref" or "vref" or "subref" => (LabelsFor(code, source), false),
            "cref" or "Cref" or "cpageref" or "labelcref" => (LabelsFor(code, source), true),
            "includegraphics" => (FilesFor(source, code, ".png", ".jpg", ".jpeg", ".pdf", ".eps", ".svg", ".tif", ".tiff", ".bmp", ".gif"), false),
            "includepdf" => (FilesFor(source, code, ".pdf"), false),
            "input" or "include" or "subfile" => (FilesFor(source, code, ".tex"), false),
            "bibliography" or "addbibresource" => (FilesFor(source, code, ".bib"), command == "bibliography"),
            "usepackage" or "RequirePackage" => (PackagesFor(code), true),
            "documentclass" => ([.. ClassUses.OrderBy(c => c.Key is "article" or "report" or "book" or "beamer" ? 0 : 1).ThenBy(c => c.Key, StringComparer.Ordinal).Select(c => new LatexSuggestion(LatexSuggestionKind.Package, c.Key, c.Key, c.Value))], false),
            _ when CiteCommand().IsMatch(command) => (WorksFor(code, document, source), true),
            _ => (default, false),
        };
        if (all.IsDefault)
        {
            return null;
        }

        start = several ? code.LastIndexOf(',', caret - 1, caret - open - 1) + 1 : 0;
        start = start == 0 ? open + 1 : start;
        while (start < caret && code[start] == ' ')
        {
            start++;
        }

        return new(start, code[start..caret], all);
    }

    /// <summary>
    /// Lo que hay que añadir tras <c>\begin{…}</c> para cerrarlo, si el cursor está al final de esa línea y no está cerrado ya;
    /// <c>null</c> si no toca.
    /// </summary>
    public static string? EndFor(string code, int caret)
    {
        ArgumentNullException.ThrowIfNull(code);
        var line = code.LastIndexOf('\n', Math.Max(caret - 1, 0), Math.Max(caret, 0)) + 1;
        if (caret < code.Length && code[caret] is not ('\r' or '\n') || InComment(code, line, caret) || InVerbatim(code, line))
        {
            return null;
        }

        return BeginLine().Match(code[line..caret]) is { Success: true } begin && !IsClosed(code, line + begin.Groups["begin"].Index, caret) ? $"\\end{{{begin.Groups["name"].Value}}}" : null;
    }

    /// <summary>¿Lleva el texto esas letras, sin mirar mayúsculas ni acentos?</summary>
    internal static bool Holds(string text, string letters) =>
        System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, letters, System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0;

    // ---- Dónde está el cursor ----

    private static bool IsEscaped(string code, int at)
    {
        var slashes = 0;
        while (at - slashes > 0 && code[at - slashes - 1] == '\\')
        {
            slashes++;
        }

        return slashes % 2 == 1;
    }

    private static bool InComment(string code, int line, int caret)
    {
        for (var i = line; i < caret; i++)
        {
            if (code[i] == '%' && !IsEscaped(code, i))
            {
                return true;
            }
        }

        return false;
    }

    private static bool InVerbatim(string code, int caret)
    {
        foreach (Match match in Verbatims().Matches(code))
        {
            if (match.Index >= caret)
            {
                return false;
            }

            if (match.Groups["body"] is var body && caret >= body.Index && caret <= body.Index + body.Length)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>La llave que se abrió antes del cursor y sigue abierta, en el mismo párrafo; -1 si no hay.</summary>
    private static int OpenBrace(string code, int caret)
    {
        const int farthest = 2000;
        var depth = 0;
        for (var i = caret - 1; i >= Math.Max(0, caret - farthest); i--)
        {
            switch (code[i])
            {
                case '}' when !IsEscaped(code, i):
                    depth++;
                    break;
                case '{' when !IsEscaped(code, i) && depth-- == 0:
                    return i;
                case '\n' when i > 0 && code[i - 1] == '\n' || i > 1 && code[i - 1] == '\r' && code[i - 2] == '\n':
                    return -1;
            }
        }

        return -1;
    }

    /// <summary>La orden cuyo primer argumento abre en <paramref name="brace"/>, con sus opciones entre medias.</summary>
    private static string? CommandBefore(string code, int brace)
    {
        var from = Math.Max(0, brace - 400);
        return CommandAtEnd().Match(code[from..brace]) is { Success: true } match && !IsEscaped(code, from + match.Index) ? match.Groups["name"].Value : null;
    }

    // ---- Órdenes y entornos ----

    private static ImmutableArray<LatexSuggestion> CommandsFor(string code, Document? document)
    {
        var text = WholeText(code, document?.Source as LatexSource);
        var loaded = LatexCheck.Loaded(text);
        var used = UsedCommands().Matches(text).CountBy(m => m.Groups[1].Value).ToDictionary(c => c.Key, c => c.Value, StringComparer.Ordinal);
        var all = new Dictionary<string, LatexSuggestion>(StringComparer.Ordinal);
        foreach (Match match in OwnCommands().Matches(text))
        {
            var name = match.Groups["name"].Value;
            var count = match.Groups["count"].Success && int.TryParse(match.Groups["count"].Value, out var number) ? number - (match.Groups["first"].Success ? 1 : 0) : 0;
            all.TryAdd(name, new(LatexSuggestionKind.Command, name, name + (count < 1 ? string.Empty : "{|}" + string.Concat(Enumerable.Repeat("{}", count - 1))), "De este documento"));
        }

        var own = all.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var (name, written, use) in CommonCommands)
        {
            all.TryAdd(name, new(LatexSuggestionKind.Command, name, written, use, Missing(LatexCheck.PackageFor(name))));
        }

        foreach (var name in LatexCheck.KnownCommands)
        {
            var symbol = LatexCommands.Symbols.GetValueOrDefault(name);
            all.TryAdd(name, new(LatexSuggestionKind.Command, name, name + Arguments(name), symbol, Missing(LatexCheck.PackageFor(name))));
        }

        // Primero lo que este documento ya usa: quien escribió \citet no quiere \cite.
        var common = CommonCommands.Select((c, i) => (c.Name, i)).ToDictionary(c => c.Name, c => c.i, StringComparer.Ordinal);
        return
        [
            .. all.Values.OrderByDescending(s => own.Contains(s.Name) || used.GetValueOrDefault(s.Name) > 1)
                .ThenBy(s => common.GetValueOrDefault(s.Name, int.MaxValue)).ThenBy(s => s.Name.Length).ThenBy(s => s.Name, StringComparer.Ordinal),
        ];

        string? Missing(string? package) => package is null || loaded is null || loaded.Contains(package) ? null : package;
    }

    /// <summary>Las llaves de una orden poco corriente, si se sabe cuántas lleva.</summary>
    private static string Arguments(string name)
    {
        var signature = LatexCommands.Invisible.GetValueOrDefault(name) ?? LatexCommands.Generated.GetValueOrDefault(name)
            ?? (LatexCommands.TextArguments.Contains(name) ? LatexCommands.BeforeText(name) + "m" : string.Empty);
        var count = signature.Count(c => c is 'm' or 'f');
        return count == 0 ? string.Empty : "{|}" + string.Concat(Enumerable.Repeat("{}", count - 1));
    }

    private static ImmutableArray<LatexSuggestion> EnvironmentsFor(string code, int brace, int caret)
    {
        var begin = code.LastIndexOf('\\', brace);
        var loaded = LatexCheck.Loaded(code);

        // Si ya tiene su final solo se cambia el nombre.
        var closed = IsClosed(code, begin, caret);
        var all = new Dictionary<string, LatexSuggestion>(StringComparer.Ordinal);
        foreach (Match match in OwnEnvironments().Matches(code))
        {
            Add(match.Groups["name"].Value, string.Empty, "|", "De este documento");
        }

        foreach (var (name, arguments, body, use) in CommonEnvironments)
        {
            Add(name, arguments, body, use);
        }

        foreach (var name in LatexCheck.KnownEnvironments.Order(StringComparer.Ordinal))
        {
            Add(name, string.Empty, "|", null);
        }

        return [.. all.Values];

        void Add(string name, string arguments, string body, string? use)
        {
            var package = LatexCheck.PackageForEnvironment(name);
            var indented = "  " + body.Replace("\n", "\n  ", StringComparison.Ordinal);
            all.TryAdd(name, new(LatexSuggestionKind.Environment, name, closed ? name : $"{name}}}{arguments}\n{indented}\n\\end{{{name}}}", use, package is null || loaded is null || loaded.Contains(package) ? null : package));
        }
    }

    /// <summary>Los entornos abiertos antes de un sitio, el de más adentro primero.</summary>
    private static ImmutableArray<LatexSuggestion> OpenEnvironments(string code, int at)
    {
        var open = OpenAt(code, at);
        open.Reverse();
        return [.. open.Distinct(StringComparer.Ordinal).Select(name => new LatexSuggestion(LatexSuggestionKind.Environment, name, name, "Está abierto"))];
    }

    private static List<string> OpenAt(string code, int at)
    {
        var open = new List<string>();
        foreach (var (begins, name, place) in Marks(code))
        {
            if (place >= at)
            {
                break;
            }

            if (begins)
            {
                open.Add(name);
            }
            else if (open.LastIndexOf(name) is >= 0 and var last)
            {
                open.RemoveRange(last, open.Count - last);
            }
        }

        return open;
    }

    /// <summary>¿Hay más adelante un final de sobra para el <c>\begin</c> de <paramref name="begin"/>?</summary>
    private static bool IsClosed(string code, int begin, int caret)
    {
        var (depth, ends) = (0, 0);
        foreach (var (begins, _, place) in Marks(code))
        {
            if (place < caret)
            {
                continue;
            }

            if (begins)
            {
                depth++;
            }
            else if (depth > 0)
            {
                depth--;
            }
            else
            {
                ends++;
            }
        }

        return ends > OpenAt(code, begin).Count;
    }

    private static IEnumerable<(bool Begins, string Name, int At)> Marks(string code) =>
        Ends().Matches(code).Where(m => m.Groups["what"].Success).Select(m => (m.Groups["what"].Value == "begin", m.Groups["name"].Value, m.Index));

    // ---- Etiquetas y fuentes ----

    private static ImmutableArray<LatexSuggestion> LabelsFor(string code, LatexSource? source)
    {
        var all = new Dictionary<string, LatexSuggestion>(StringComparer.Ordinal);
        foreach (var text in Texts(code, source))
        {
            foreach (Match match in Labels().Matches(text))
            {
                if (match.Groups["key"] is { Success: true, Value: { Length: > 0 } key })
                {
                    all.TryAdd(key, new(LatexSuggestionKind.Label, key, key, Labelled(text, match.Index)));
                }
            }
        }

        return [.. all.Values];
    }

    /// <summary>De qué es una etiqueta: el pie de su figura o su tabla, su fórmula o el título que la precede.</summary>
    private static string? Labelled(string text, int at)
    {
        const int near = 1500;
        var from = Math.Max(0, at - near);
        var before = text[from..at];
        var open = OpenHere().Matches(before).LastOrDefault();
        if (open is { Groups: var groups } && groups["what"].Value == "begin" && groups["name"].Value is { } environment and not "document")
        {
            if (LatexCommands.Formulas.ContainsKey(environment))
            {
                return Short(before[(open.Index + open.Length)..]);
            }

            var end = text.IndexOf($"\\end{{{environment}}}", at, StringComparison.Ordinal);
            var inside = text[(from + open.Index)..(end < 0 ? Math.Min(text.Length, at + near) : end)];
            if (Argument(inside, Caption().Match(inside)) is { } caption)
            {
                return caption;
            }
        }
        else if (Caption().Matches(before).LastOrDefault() is { } last && before.LastIndexOf("\\end{", StringComparison.Ordinal) is var closed && last.Index > before.LastIndexOf("\\begin{", StringComparison.Ordinal) && closed < last.Index + near)
        {
            // Un pie tras la tabla, aún dentro de la figura.
            if (Heading().Matches(before).LastOrDefault() is not { } title || title.Index < last.Index)
            {
                return Argument(before, last);
            }
        }

        return Heading().Matches(before).LastOrDefault() is { } heading ? Argument(before, heading) : null;
    }

    private static string? Argument(string text, Match match)
    {
        if (!match.Success)
        {
            return null;
        }

        var brace = match.Index + match.Length - 1;
        var end = LatexLexer.CloseBrace(text, brace, text.Length);
        return end > brace ? Short(text[(brace + 1)..end]) : null;
    }

    private static string? Short(string latex)
    {
        const int longest = 70;
        var text = Regex.Replace(Labels().Replace(latex, " "), @"\s+", " ").Trim();
        text = text.Contains('\\', StringComparison.Ordinal) && !text.Contains('$', StringComparison.Ordinal) ? text.Replace("\\\\", " ", StringComparison.Ordinal) : text;
        return text.Length == 0 ? null : text.Length > longest ? string.Concat(text.AsSpan(0, longest).TrimEnd(), "…") : text;
    }

    private static ImmutableArray<LatexSuggestion> WorksFor(string code, Document? document, LatexSource? source)
    {
        var all = new Dictionary<string, LatexSuggestion>(StringComparer.Ordinal);
        foreach (var work in document?.Works ?? [])
        {
            Add(work);
        }

        // Un trozo suelto de un documento no trae la bibliografía: se busca en los .bib de su carpeta.
        if (all.Count == 0 && source?.Directory is { } directory)
        {
            foreach (var file in Files(directory, ".bib").Take(10))
            {
                foreach (var work in ReadText(Path.Combine(directory, file)) is { } bib ? BibFile.Read(bib) : [])
                {
                    Add(work);
                }
            }
        }

        foreach (Match match in Items().Matches(WholeText(code, source)))
        {
            all.TryAdd(match.Groups["key"].Value, new(LatexSuggestionKind.Citation, match.Groups["key"].Value, match.Groups["key"].Value, Short(match.Groups["text"].Value)));
        }

        return [.. all.Values.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)];

        void Add(Work work) => all.TryAdd(work.Key, new(LatexSuggestionKind.Citation, work.Key, work.Key, Told(work)));
    }

    /// <summary>«García y Ruiz (2021). Título».</summary>
    private static string? Told(Work work)
    {
        var people = work.Authors.IsDefaultOrEmpty ? work.Editors.IsDefault ? [] : work.Editors : work.Authors;
        var names = people.Select(p => p.Family).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var who = names.Count switch { 0 => null, 1 => names[0], 2 => $"{names[0]} y {names[1]}", _ => $"{names[0]} y otros" };
        var head = (who, work.Year) switch { (null, null) => null, ({ } name, null) => name, (null, { } year) => $"({year})", var (name, year) => $"{name} ({year})" };
        return (head, work.Title) switch { (null, { Length: > 0 } title) => title, ({ } start, { Length: > 0 } title) => $"{start}. {title}", _ => head };
    }

    // ---- Archivos y paquetes ----

    private static ImmutableArray<LatexSuggestion> FilesFor(LatexSource? source, string code, params string[] extensions)
    {
        if (source is null)
        {
            return [];
        }

        var loose = source.Loose.Keys.Where(k => extensions.Contains(Path.GetExtension(k), StringComparer.OrdinalIgnoreCase));
        var found = source.Directory is { } directory ? Files(directory, extensions) : [];
        var own = source.Path is { } path ? Path.GetFileName(path) : null;
        var folders = GraphicsPath().Match(code) is { Success: true } given ? Regex.Matches(given.Groups["folders"].Value, @"\{([^}]*)\}").Select(m => m.Groups[1].Value.Replace("./", string.Empty, StringComparison.Ordinal)).ToList() : [];
        var bare = extensions is [".tex"];
        return
        [
            .. loose.Concat(found).Distinct(StringComparer.OrdinalIgnoreCase).Where(f => f != own && !f.Contains(' ', StringComparison.Ordinal)).Select(f =>
            {
                // Lo que está en la carpeta de \graphicspath se escribe sin ella.
                var written = extensions.Length > 1 && folders.Find(d => d.Length > 0 && f.StartsWith(d, StringComparison.OrdinalIgnoreCase)) is { } folder ? f[folder.Length..] : f;
                written = bare ? written[..^4] : written;
                return new LatexSuggestion(LatexSuggestionKind.File, written, written, written != f ? f : null);
            }),
        ];
    }

    /// <summary>Los archivos de una carpeta y de las de dentro, con su ruta relativa y «/».</summary>
    private static IReadOnlyList<string> Files(string directory, params string[] extensions)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
            return [.. Directory.EnumerateFiles(directory, "*", options).Take(20_000).Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)).Take(MaxFiles)
                .Select(f => Path.GetRelativePath(directory, f).Replace('\\', '/')).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    private static ImmutableArray<LatexSuggestion> PackagesFor(string code)
    {
        var loaded = Loads().Matches(code).SelectMany(m => m.Groups["names"].Value.Split(',', StringSplitOptions.TrimEntries)).ToHashSet(StringComparer.Ordinal);
        return
        [
            .. LatexCheck.KnownPackages.Where(p => !loaded.Contains(p)).OrderBy(p => PackageUses.ContainsKey(p) ? 0 : 1).ThenBy(p => p, StringComparer.Ordinal)
                .Select(p => new LatexSuggestion(LatexSuggestionKind.Package, p, p, PackageUses.GetValueOrDefault(p))),
        ];
    }

    // ---- El texto del documento entero ----

    /// <summary>El código con el de los archivos que trae.</summary>
    private static string WholeText(string code, LatexSource? source) =>
        source is { Includes.Count: > 0 } ? string.Join('\n', source.Includes.Select(i => i.Text).Prepend(code)) : code;

    /// <summary>El código y lo que lo acompaña: los archivos que trae o, si es un trozo de otro documento, los demás de su carpeta.</summary>
    private static IEnumerable<string> Texts(string code, LatexSource? source)
    {
        yield return code;
        foreach (var include in source?.Includes ?? [])
        {
            yield return include.Text;
        }

        if (source is { Directory: { } directory } && !code.Contains("\\begin{document}", StringComparison.Ordinal))
        {
            foreach (var file in Files(directory, ".tex").Take(40))
            {
                var path = Path.Combine(directory, file);
                if (!path.Equals(source.Path, StringComparison.OrdinalIgnoreCase) && ReadText(path) is { } text)
                {
                    yield return text;
                }
            }
        }
    }

    private static string? ReadText(string path)
    {
        const int largest = 2_000_000;
        try
        {
            return new FileInfo(path).Length <= largest ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\\(?<name>[a-zA-Z]+)\*?\s*(?:\[[^\]]*\]\s*){0,2}$")]
    private static partial Regex CommandAtEnd();

    [GeneratedRegex("^(?:[a-zA-Z]*cite[a-zA-Z]*)$", RegexOptions.IgnoreCase)]
    private static partial Regex CiteCommand();

    [GeneratedRegex(@"^\s*(?<begin>\\begin)\{(?<name>[^{}\\]+)\}(?:\[[^\]]*\]|\{[^{}]*\})*[ \t]*$")]
    private static partial Regex BeginLine();

    [GeneratedRegex(@"\\begin\{(?<env>[vV]erbatim\*?|lstlisting|minted|comment|alltt|filecontents\*?)\}(?<body>[\s\S]*?)(?:\\end\{\k<env>\}|\z)")]
    private static partial Regex Verbatims();

    // Lo que va tras un % o dentro de un texto tal cual no abre ni cierra nada: se consume sin grupo.
    [GeneratedRegex(@"\\[\\%]|%[^\n]*|\\begin\{(?<env>[vV]erbatim\*?|lstlisting|minted|comment|alltt|filecontents\*?)\}[\s\S]*?\\end\{\k<env>\}|\\(?<what>begin|end)\{(?<name>[^{}]*)\}")]
    private static partial Regex Ends();

    [GeneratedRegex(@"\\(?<what>begin|end)\{(?<name>[^{}]*)\}")]
    private static partial Regex OpenHere();

    [GeneratedRegex(@"\\([a-zA-Z]{2,})")]
    private static partial Regex UsedCommands();

    [GeneratedRegex(@"\\(?:(?:re)?newcommand|providecommand|DeclareRobustCommand|DeclareMathOperator)\*?\s*\{?\s*\\(?<name>[a-zA-Z]+)\s*\}?(?:\s*\[(?<count>\d)\](?<first>\s*\[[^\]]*\])?)?|\\def\s*\\(?<name>[a-zA-Z]+)(?!#)")]
    private static partial Regex OwnCommands();

    [GeneratedRegex(@"\\(?:(?:re)?newenvironment|newtheorem|newtcolorbox)\*?\s*(?:\[[^\]]*\]\s*)?\{(?<name>[^{}]+)\}")]
    private static partial Regex OwnEnvironments();

    [GeneratedRegex(@"(?<!\\)%[^\n]*|\\label\s*(?:\[[^\]]*\])?\{(?<key>[^{}]*)\}")]
    private static partial Regex Labels();

    [GeneratedRegex(@"\\caption(?:of\s*\{[^}]*\})?\*?\s*(?:\[[^\]]*\]\s*)?\{")]
    private static partial Regex Caption();

    [GeneratedRegex(@"\\(?:part|chapter|section|subsection|subsubsection|paragraph|subparagraph)\*?\s*(?:\[[^\]]*\]\s*)?\{")]
    private static partial Regex Heading();

    [GeneratedRegex(@"\\bibitem\s*(?:\[[^\]]*\])?\s*\{(?<key>[^{}]+)\}\s*(?<text>[^\n]*)")]
    private static partial Regex Items();

    [GeneratedRegex(@"\\graphicspath\s*\{(?<folders>(?:\s*\{[^}]*\})+)\s*\}")]
    private static partial Regex GraphicsPath();

    [GeneratedRegex(@"\\(?:usepackage|RequirePackage)\s*(?:\[[^\]]*\])?\s*\{(?<names>[^}]*)\}")]
    private static partial Regex Loads();
}
