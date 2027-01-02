using TeXSync.Model;

namespace TeXSync.App;

/// <summary>La autocorrección según los ajustes: qué reglas sigue y las palabras de cada uno.</summary>
internal static class Corrections
{
    /// <summary>Los ajustes de los que depende.</summary>
    public static readonly string[] Keys =
    [
        nameof(Settings.AutoCorrect), nameof(Settings.CorrectCapitals), nameof(Settings.CorrectQuotes), nameof(Settings.CorrectDashes),
        nameof(Settings.CorrectSymbols), nameof(Settings.CorrectLists), nameof(Settings.CorrectWords),
    ];

    /// <summary>Apagada del todo, ninguna regla y ninguna palabra.</summary>
    public static AutoCorrectRules Rules => Settings.AutoCorrect
        ? new(Settings.CorrectCapitals, Settings.CorrectQuotes, Settings.CorrectDashes, Settings.CorrectSymbols, Settings.CorrectLists) { Own = [.. Words] }
        : new(false, false, false, false, false);

    /// <summary>Las palabras propias, por orden alfabético.</summary>
    public static IReadOnlyList<(string From, string To)> Words => [.. Settings.CorrectWords.Split('\t').Chunk(2).Where(p => p.Length == 2 && p[0].Length > 0).Select(p => (p[0], p[1]))];

    /// <summary>¿Vale como palabra que se cambia? Se busca al terminarla, así que no puede llevar espacios.</summary>
    public static bool IsWord(string? text) => Clean(text) is { Length: > 0 } word && !word.Any(char.IsWhiteSpace);

    /// <summary>Añade una palabra o cambia por qué se sustituye.</summary>
    public static void Add(string from, string to) => Save(Words.Where(w => w.From != Clean(from)).Append((Clean(from), Clean(to))));

    public static void Remove(string from) => Save(Words.Where(w => w.From != from));

    private static void Save(IEnumerable<(string From, string To)> words) =>
        Settings.CorrectWords = string.Join('\t', words.OrderBy(w => w.From, StringComparer.CurrentCultureIgnoreCase).Select(w => w.From + "\t" + w.To));

    private static string Clean(string? text) => (text ?? string.Empty).Replace('\t', ' ').ReplaceLineEndings(" ").Trim();
}
