using System.Globalization;
using TeXSync.Spelling;

namespace TeXSync.App;

/// <summary>
/// La revisión ortográfica de la app: los diccionarios incluidos, más el diccionario personal (las palabras de
/// Agregar al diccionario, una por línea en un archivo de texto de la carpeta de datos del usuario).
/// </summary>
internal static class Spelling
{
    private static readonly string PersonalFile = Path.Combine(UserFolder.Settings, "diccionario.txt");

    private static readonly Lazy<HashSet<string>> Personal = new(() =>
    {
        try
        {
            return File.Exists(PersonalFile) ? new HashSet<string>(File.ReadAllLines(PersonalFile).Where(l => l.Length > 0), StringComparer.Ordinal) : new(StringComparer.Ordinal);
        }
        catch (IOException)
        {
            return new(StringComparer.Ordinal);
        }
    });

    /// <summary>Idioma de un párrafo sin idioma propio: el de la interfaz.</summary>
    private static string Language(string? language) => language ?? CultureInfo.CurrentUICulture.Name;

    /// <summary>El idioma en que está escrito un texto, diga lo que diga su estilo; <c>null</c> si no tiene palabras para saberlo.</summary>
    public static string? LanguageOf(string text, string? language) => SpellChecker.LanguageOf(text, Language(language));

    /// <summary>Palabras mal escritas de un texto: las que ni el diccionario del idioma ni el personal conocen.</summary>
    public static IEnumerable<(int Start, int Length)> Find(string text, string? language)
    {
        if (SpellChecker.For(Language(language)) is not { } checker)
        {
            yield break;
        }

        foreach (var (start, length) in checker.Words(text))
        {
            var word = text.Substring(start, length);
            if (!checker.Check(word) && !Personal.Value.Contains(word))
            {
                yield return (start, length);
            }
        }
    }

    /// <summary>Si es una palabra en alguno de los idiomas incluidos.</summary>
    public static bool Knows(string word) => SpellChecker.For("es")?.Check(word) == true || SpellChecker.For("en")?.Check(word) == true || Personal.Value.Contains(word);

    public static IReadOnlyList<string> Suggest(string word, string? language) =>
        SpellChecker.For(Language(language))?.Suggest(word) ?? [];

    /// <summary>Agregar al diccionario: la palabra queda bien escrita en todos los documentos.</summary>
    public static void Add(string word)
    {
        if (!Personal.Value.Add(word))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PersonalFile)!);
            File.AppendAllLines(PersonalFile, [word]);
        }
        catch (IOException)
        {
            // Sin poder guardarla, vale al menos mientras dure la sesión.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
