using System.Collections.Concurrent;
using System.Globalization;

namespace TeXSync.Spelling;

/// <summary>
/// Corrector ortográfico de un idioma, con los diccionarios Hunspell de LibreOffice incluidos en el programa
/// (español e inglés). Se cargan la primera vez que se piden y se comparten.
/// </summary>
public sealed class SpellChecker
{
    private static readonly ConcurrentDictionary<string, Lazy<SpellChecker?>> Loaded = new(StringComparer.Ordinal);

    private readonly Hunspell _hunspell;

    private readonly ConcurrentDictionary<string, bool> _checked = new(StringComparer.Ordinal);

    /// <summary>Confusiones de sonido que los diccionarios no traen: en español, s/z/c, b/v, ll/y, g/j y la h muda.</summary>
    private readonly IReadOnlyList<(string From, string To)> _sounds;

    private SpellChecker(Hunspell hunspell, IReadOnlyList<(string From, string To)> sounds) => (_hunspell, _sounds) = (hunspell, sounds);

    private static readonly (string From, string To)[] SpanishSounds =
    [
        ("s", "z"), ("z", "s"), ("s", "c"), ("c", "s"), ("z", "c"), ("c", "z"), ("b", "v"), ("v", "b"), ("ll", "y"), ("y", "ll"),
        ("g", "j"), ("j", "g"), ("h", ""), ("^", "h"), ("x", "s"), ("k", "c"), ("k", "qu"),
    ];

    private static readonly string[] Languages = ["es", "en"];

    /// <summary>Diccionario incluido para cada idioma.</summary>
    private static string? Dictionary(string language) => language.Split('-', '_')[0].ToLowerInvariant() switch
    {
        "es" => "es_MX",
        "en" => "en_US",
        _ => null,
    };

    /// <summary>Corrector para un idioma (<c>es-MX</c>, <c>en</c>...); <c>null</c> si no hay diccionario.</summary>
    public static SpellChecker? For(string? language) =>
        language is not null && Dictionary(language) is { } name
            ? Loaded.GetOrAdd(name, n => new Lazy<SpellChecker?>(() => Load(n))).Value
            : null;

    /// <summary>
    /// El idioma en que está escrito un texto: el que se dice, si su diccionario conoce casi todas las palabras, u otro que conozca claramente
    /// más. Así un texto en español con un estilo en inglés no se subraya entero. <c>null</c> si las palabras no bastan para saberlo.
    /// </summary>
    public static string? LanguageOf(string text, string? declared)
    {
        var own = For(declared);
        var words = (own ?? For("es")!).Words(text).Take(200).Select(w => text.Substring(w.Start, w.Length)).Where(w => !w.Any(char.IsDigit)).ToList();
        var known = own is null ? 0 : words.Count(own.Check);
        if (words.Count >= 4 && known >= words.Count * 0.8)
        {
            return declared;
        }

        // Los nombres propios no los conoce ninguno: basta con más de la mitad. Pero si el idioma que se dice no tiene diccionario puede ser
        // verdad y parecerse, como el portugués al español: entonces tienen que ser casi todas.
        var enough = words.Count * (own is null ? 0.85 : 0.6);
        foreach (var other in Languages)
        {
            if (For(other) is { } checker && checker != own && words.Count(checker.Check) is var hits && hits - known >= 3 && hits > enough)
            {
                return other;
            }
        }

        return null;
    }

    private static SpellChecker? Load(string name)
    {
        var assembly = typeof(SpellChecker).Assembly;
        using var aff = assembly.GetManifestResourceStream(name + ".aff");
        using var dic = assembly.GetManifestResourceStream(name + ".dic");
        if (aff is null || dic is null)
        {
            return null;
        }

        using var affReader = new StreamReader(aff, System.Text.Encoding.UTF8);
        using var dicReader = new StreamReader(dic, System.Text.Encoding.UTF8);
        if (!name.StartsWith("es", StringComparison.Ordinal))
        {
            return new SpellChecker(Hunspell.Load(affReader, dicReader), []);
        }

        // Al español de LibreOffice le faltan palabras corrientes en un trabajo académico, como «paginación».
        using var own = new StreamReader(assembly.GetManifestResourceStream("es_propias.dic")!, System.Text.Encoding.UTF8);
        return new SpellChecker(Hunspell.Load(affReader, dicReader, own), SpanishSounds);
    }

    /// <summary>¿Está bien escrita la palabra? Las que llevan cifras se dan por buenas.</summary>
    public bool Check(string word) =>
        word.Length == 0 || word.Any(char.IsDigit) || _checked.GetOrAdd(word, w => _hunspell.Check(w) || _hunspell.Check(w.Trim('\'', '’')));

    /// <summary>Hasta <paramref name="max"/> palabras correctas parecidas, la más probable primero.</summary>
    public IReadOnlyList<string> Suggest(string word, int max = 6)
    {
        var suggestions = _hunspell.Suggest(word, max, _sounds);

        // Con la mayúscula de la palabra escrita: «Cassa» sugiere «Casa».
        return char.IsUpper(word[0])
            ? [.. suggestions.Select(s => char.ToUpper(s[0], CultureInfo.CurrentCulture) + s[1..]).Distinct()]
            : suggestions;
    }

    /// <summary>
    /// Palabras de un texto, como rangos: rachas de letras con los apóstrofos y guiones de dentro. Se dejan fuera
    /// las direcciones, los correos y las rutas.
    /// </summary>
    public IEnumerable<(int Start, int Length)> Words(string text)
    {
        var extra = _hunspell.WordCharacters;
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsLetter(text[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < text.Length && (char.IsLetterOrDigit(text[i]) || char.GetUnicodeCategory(text[i]) is UnicodeCategory.NonSpacingMark
                || ((text[i] is '\'' or '’' || extra.Contains(text[i], StringComparison.Ordinal)) && i + 1 < text.Length && char.IsLetter(text[i + 1]))))
            {
                i++;
            }

            // Una dirección, un correo o una ruta no se comprueban.
            var touching = (start > 0 && text[start - 1] is '@' or '/' or '\\' or '.' or '_') || (i < text.Length && text[i] is '@' or '/' or '\\' or '_')
                || (i + 1 < text.Length && text[i] == '.' && char.IsLetter(text[i + 1])) || (i + 1 < text.Length && text[i] == ':' && text[i + 1] is '\\' or '/');
            if (!touching)
            {
                yield return (start, i - start);
            }
        }
    }
}
