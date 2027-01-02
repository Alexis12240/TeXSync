using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Model;

/// <summary>
/// Lo que se busca, ya preparado: un texto tal cual o una expresión regular. Lo usan por igual las páginas, el código de
/// LaTeX y los PDF, para que una misma búsqueda encuentre lo mismo en los tres.
/// </summary>
public sealed partial class TextSearch
{
    /// <summary>Lo que se espera a una expresión que se enreda sobre un texto; después se deja de buscar.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1);

    private readonly string _literal;
    private readonly SearchOptions _options;
    private readonly Regex? _pattern;

    private TextSearch(string literal, SearchOptions options, Regex? pattern) => (_literal, _options, _pattern) = (literal, options, pattern);

    /// <summary>
    /// Prepara una búsqueda. Devuelve <c>null</c> si no hay nada que buscar o si la expresión regular no está bien escrita.
    /// </summary>
    /// <param name="loose">Cualquier espacio o salto de línea vale por otro, como piden los renglones sueltos de un PDF.</param>
    public static TextSearch? Create(string? query, SearchOptions options = default, bool loose = false)
    {
        if (string.IsNullOrEmpty(query))
        {
            return null;
        }

        var wanted = options.IgnoreAccents ? Plain(query) : query;
        if (!options.Regex && !loose)
        {
            return new TextSearch(wanted, options, null);
        }

        var pattern = options.Regex ? wanted : string.Join(@"\s+", wanted.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
        if (pattern.Length == 0)
        {
            return null;
        }

        try
        {
            return new TextSearch(wanted, options, new Regex(
                options.WholeWord ? $@"(?<!\w)(?:{pattern})(?!\w)" : pattern,
                RegexOptions.Multiline | (options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                Patience));
        }
        catch (ArgumentException)
        {
            return null; // A medio escribir, casi todas pasan por aquí.
        }
    }

    /// <summary>Dónde está en <paramref name="text"/>, en orden y sin solaparse.</summary>
    public IEnumerable<(int Start, int Length)> In(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var searched = _options.IgnoreAccents ? Plain(text) : text;
        return _pattern is null ? Literal(searched) : Matches(searched);
    }

    /// <summary>
    /// El texto que sustituye a lo encontrado en (<paramref name="start"/>, <paramref name="length"/>). Con una expresión
    /// regular, <c>$1</c> o <c>${nombre}</c> son sus grupos, <c>$&amp;</c> todo lo encontrado y <c>$$</c> un signo de dólar.
    /// </summary>
    public string Expand(string text, int start, int length, string replacement)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(replacement);
        if (!_options.Regex || _pattern is null || !replacement.Contains('$', StringComparison.Ordinal))
        {
            return replacement;
        }

        Match match;
        try
        {
            match = _pattern.Match(_options.IgnoreAccents ? Plain(text) : text, start);
        }
        catch (RegexMatchTimeoutException)
        {
            return replacement;
        }

        return match.Success && match.Index == start && match.Length == length
            ? Reference().Replace(replacement, r => r.Value switch
            {
                "$$" => "$",
                "$&" => text.Substring(start, length),
                // El grupo se toma del texto de verdad, con sus acentos. Uno que no existe se deja escrito como está.
                _ => match.Groups.TryGetValue(r.Groups["name"].Value, out var group) ? group.Success ? text.Substring(group.Index, group.Length) : string.Empty : r.Value,
            })
            : replacement;
    }

    private IEnumerable<(int Start, int Length)> Literal(string text)
    {
        var comparison = _options.MatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        // Sin solaparse: "aa" en "aaaa" son dos, como en Word.
        for (var at = text.IndexOf(_literal, comparison); at >= 0;)
        {
            if (!_options.WholeWord || (!IsWordChar(text, at - 1) && !IsWordChar(text, at + _literal.Length)))
            {
                yield return (at, _literal.Length);
                at += _literal.Length - 1;
            }

            at = at + 1 < text.Length ? text.IndexOf(_literal, at + 1, comparison) : -1;
        }
    }

    private IEnumerable<(int Start, int Length)> Matches(string text)
    {
        for (var match = Next(null); match is { Success: true }; match = Next(match))
        {
            // «x*» también acierta donde no hay nada: eso no se puede enseñar ni sustituir.
            if (match.Length > 0)
            {
                yield return (match.Index, match.Length);
            }
        }

        Match? Next(Match? previous)
        {
            try
            {
                return previous is null ? _pattern!.Match(text) : previous.NextMatch();
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }
    }

    private static bool IsWordChar(string text, int index) =>
        index >= 0 && index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_');

    /// <summary>
    /// El texto sin acentos ni diéresis, letra a letra: mide lo mismo, así que las posiciones valen en los dos. La ñ se queda:
    /// es otra letra, y «ano» no es «año».
    /// </summary>
    private static string Plain(string text) => Ascii.IsValid(text) ? text : string.Create(text.Length, text, static (plain, original) =>
    {
        for (var i = 0; i < original.Length; i++)
        {
            plain[i] = original[i] is > '\u007F' and not ('ñ' or 'Ñ') and var c && char.IsLetter(c) ? Base(c) : original[i];
        }
    });

    private static char Base(char letter)
    {
        var parts = letter.ToString().Normalize(NormalizationForm.FormD);
        return parts.Length > 1 && parts.Skip(1).All(p => CharUnicodeInfo.GetUnicodeCategory(p) == UnicodeCategory.NonSpacingMark) ? parts[0] : letter;
    }

    [GeneratedRegex(@"\$(?:[$&]|(?<name>[0-9]+)|\{(?<name>\w+)\})")]
    private static partial Regex Reference();
}
