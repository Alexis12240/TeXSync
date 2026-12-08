namespace TeXSync.Rendering;

/// <summary>
/// Dónde se puede dividir una palabra con guion al final de línea. En español se sigue la división en sílabas
/// de la ortografía académica, que es regular: no hace falta diccionario. Para otros idiomas aún no se divide.
/// </summary>
internal static class Hyphenator
{
    /// <summary>Letras mínimas que quedan a cada lado del guion.</summary>
    private const int Minimum = 2;

    /// <summary>
    /// Posiciones de <paramref name="word"/> (solo letras) donde puede ir el guion, de menor a mayor: el guion va
    /// tras la letra anterior a cada una. Vacío si el idioma no se sabe dividir o la palabra es corta.
    /// </summary>
    public static IReadOnlyList<int> Points(string word, string? language)
    {
        if (word.Length < 2 * Minimum || !IsSpanish(language))
        {
            return [];
        }

        return [.. Syllables(word.ToLowerInvariant()).Where(p => p >= Minimum && word.Length - p >= Minimum)];
    }

    private static bool IsSpanish(string? language) =>
        language is not null && (language.Equals("es", StringComparison.OrdinalIgnoreCase) || language.StartsWith("es-", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Inicios de sílaba de una palabra española en minúsculas. Entre dos núcleos vocálicos, una consonante va
    /// con la vocal siguiente; de dos o más, la última va con la siguiente, o las dos últimas si forman grupo
    /// inseparable (pl, br, tr...). <c>ch</c>, <c>ll</c> y <c>rr</c> no se separan, y la <c>u</c> muda de
    /// <c>que</c>, <c>qui</c>, <c>gue</c> y <c>gui</c> cuenta como consonante. Las vocales seguidas no se
    /// separan, ni siquiera en hiato, como pide la ortografía para dividir a final de línea.
    /// </summary>
    private static IEnumerable<int> Syllables(string word)
    {
        // Unidades: (inicio, longitud, es vocal).
        var units = new List<(int Start, int Length, bool Vowel)>();
        for (var i = 0; i < word.Length;)
        {
            var c = word[i];
            var next = i + 1 < word.Length ? word[i + 1] : '\0';
            var after = i + 2 < word.Length ? word[i + 2] : '\0';
            if (!char.IsLetter(c))
            {
                yield break; // Solo se dividen palabras hechas de letras.
            }

            if ((c == 'c' && next == 'h') || (c == 'l' && next == 'l') || (c == 'r' && next == 'r')
                || (c is 'q' or 'g' && next == 'u' && after is 'e' or 'i' or 'é' or 'í'))
            {
                units.Add((i, 2, false));
                i += 2;
                continue;
            }

            // La «y» final o ante consonante suena a vocal (rey, hoy), pero no forma sílaba propia al dividir.
            units.Add((i, 1, IsVowel(c) || (c == 'y' && (next == '\0' || !IsVowel(next)) && i > 0)));
            i++;
        }

        // Núcleos: tramos de vocales seguidas.
        var nuclei = new List<(int First, int Last)>();
        for (var u = 0; u < units.Count; u++)
        {
            if (!units[u].Vowel)
            {
                continue;
            }

            if (nuclei.Count > 0 && nuclei[^1].Last == u - 1)
            {
                nuclei[^1] = (nuclei[^1].First, u);
            }
            else
            {
                nuclei.Add((u, u));
            }
        }

        for (var n = 1; n < nuclei.Count; n++)
        {
            var from = nuclei[n - 1].Last + 1;
            var to = nuclei[n].First; // Consonantes entre ambos: [from, to).
            var start = to - from == 1 || !Inseparable(word, units[to - 2], units[to - 1]) ? to - 1 : to - 2;
            yield return units[start].Start;
        }
    }

    private static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u' or 'á' or 'é' or 'í' or 'ó' or 'ú' or 'ü';

    /// <summary>Grupo de consonantes que empieza sílaba junto: oclusiva o f seguida de l o r (salvo dl).</summary>
    private static bool Inseparable(string word, (int Start, int Length, bool Vowel) first, (int Start, int Length, bool Vowel) second)
    {
        if (first.Length != 1 || second.Length != 1)
        {
            return false;
        }

        var (a, b) = (word[first.Start], word[second.Start]);
        return (b == 'l' && a is 'p' or 'b' or 'f' or 'c' or 'g' or 'k')
            || (b == 'r' && a is 'p' or 'b' or 'f' or 'c' or 'g' or 'k' or 'd' or 't');
    }
}
