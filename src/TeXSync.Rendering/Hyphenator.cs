namespace TeXSync.Rendering;

/// <summary>
/// Dónde se puede dividir una palabra con guion al final de línea. En español se sigue la división en sílabas
/// de la ortografía académica, que es regular. En inglés, francés, alemán, portugués e italiano se usan los
/// patrones de TeX (algoritmo de Liang) de hyph-utf8, con sus excepciones. Otros idiomas no se dividen.
/// </summary>
internal static class Hyphenator
{
    /// <summary>Patrones de cada idioma, cargados la primera vez que se usan.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Patterns> Loaded = new(StringComparer.Ordinal);

    /// <summary>
    /// Posiciones de <paramref name="word"/> (solo letras) donde puede ir el guion, de menor a mayor: el guion va
    /// tras la letra anterior a cada una. Vacío si el idioma no se sabe dividir o la palabra es corta.
    /// </summary>
    public static IReadOnlyList<int> Points(string word, string? language)
    {
        if (language is null)
        {
            return [];
        }

        var code = language.ToLowerInvariant();
        var prefix = code.Split('-')[0];
        if (prefix == "es")
        {
            return word.Length < 4 ? [] : [.. Syllables(word.ToLowerInvariant()).Where(p => p >= 2 && word.Length - p >= 2)];
        }

        // Inglés de EE. UU. y Canadá con los patrones americanos; el resto, con los británicos.
        var file = prefix switch
        {
            "en" => code is "en-us" or "en-ca" or "en" ? "en-us" : "en-gb",
            "fr" => "fr",
            "de" => "de-1996",
            "pt" => "pt",
            "it" => "it",
            _ => null,
        };
        return file is null ? [] : Loaded.GetOrAdd(file, Patterns.Load).Points(word);
    }

    /// <summary>
    /// Patrones de Liang de un idioma: cada uno da, entre sus letras, un número; en cada hueco de la palabra manda
    /// el mayor de los patrones que la contienen, y un número impar permite el guion.
    /// </summary>
    private sealed class Patterns(Dictionary<string, byte[]> table, Dictionary<string, int[]> exceptions, int longest, int left, int right)
    {
        private readonly Dictionary<string, byte[]>.AlternateLookup<ReadOnlySpan<char>> _lookup = table.GetAlternateLookup<ReadOnlySpan<char>>();

        /// <summary>Letras mínimas a cada lado del guion de cada idioma (las de TeX: <c>\lefthyphenmin</c>, <c>\righthyphenmin</c>).</summary>
        private static readonly Dictionary<string, (int Left, int Right)> Minimums = new(StringComparer.Ordinal)
        {
            ["en-us"] = (2, 3),
            ["en-gb"] = (2, 3),
            ["fr"] = (2, 2),
            ["de-1996"] = (2, 2),
            ["pt"] = (2, 3),
            ["it"] = (2, 2),
        };

        public static Patterns Load(string language)
        {
            var table = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var longest = 0;
            foreach (var pattern in Words($"Hyphenation.hyph-{language}.pat.txt"))
            {
                var letters = new System.Text.StringBuilder(pattern.Length);
                var values = new List<byte> { 0 };
                foreach (var c in pattern)
                {
                    if (c is >= '0' and <= '9')
                    {
                        values[^1] = (byte)(c - '0');
                    }
                    else
                    {
                        letters.Append(c);
                        values.Add(0);
                    }
                }

                table[letters.ToString()] = [.. values];
                longest = Math.Max(longest, letters.Length);
            }

            var exceptions = new Dictionary<string, int[]>(StringComparer.Ordinal);
            foreach (var exception in Words($"Hyphenation.hyph-{language}.hyp.txt"))
            {
                var points = new List<int>();
                var length = 0;
                foreach (var c in exception)
                {
                    if (c == '-')
                    {
                        points.Add(length);
                    }
                    else
                    {
                        length++;
                    }
                }

                exceptions[exception.Replace("-", string.Empty, StringComparison.Ordinal)] = [.. points];
            }

            var (left, right) = Minimums[language];
            return new Patterns(table, exceptions, longest, left, right);
        }

        /// <summary>Palabras separadas por espacios de un recurso incrustado (ninguna si no existe).</summary>
        private static IEnumerable<string> Words(string resource)
        {
            using var stream = typeof(Hyphenator).Assembly.GetManifestResourceStream(resource);
            if (stream is null)
            {
                yield break;
            }

            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                foreach (var word in line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    yield return word;
                }
            }
        }

        public IReadOnlyList<int> Points(string word)
        {
            if (word.Length < left + right)
            {
                return [];
            }

            var lower = word.ToLowerInvariant();
            if (exceptions.TryGetValue(lower, out var fixedPoints))
            {
                return fixedPoints;
            }

            // La palabra entre puntos (inicio y fin); values[k] es el número del hueco antes de dotted[k].
            var dotted = "." + lower + ".";
            var values = new byte[dotted.Length + 1];
            for (var start = 0; start < dotted.Length; start++)
            {
                for (var length = 1; length <= longest && start + length <= dotted.Length; length++)
                {
                    if (_lookup.TryGetValue(dotted.AsSpan(start, length), out var pattern))
                    {
                        for (var k = 0; k < pattern.Length; k++)
                        {
                            values[start + k] = Math.Max(values[start + k], pattern[k]);
                        }
                    }
                }
            }

            // El hueco antes de word[p] es values[p + 1] (por el punto inicial).
            var points = new List<int>();
            for (var p = left; p <= word.Length - right; p++)
            {
                if (values[p + 1] % 2 == 1)
                {
                    points.Add(p);
                }
            }

            return points;
        }
    }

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
