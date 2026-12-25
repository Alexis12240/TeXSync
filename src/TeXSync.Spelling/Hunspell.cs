using System.Globalization;

namespace TeXSync.Spelling;

/// <summary>
/// Lector propio de diccionarios Hunspell (<c>.aff</c> y <c>.dic</c>), los de LibreOffice y Firefox. Comprueba una
/// palabra quitándole prefijos y sufijos hasta dar con una raíz del diccionario que los admita, con un segundo
/// sufijo encadenado (plurales y femeninos de los derivados en español). No genera todas las formas: el
/// diccionario ocupa en memoria poco más que el archivo.
/// </summary>
internal sealed class Hunspell
{
    /// <summary>Un prefijo o sufijo: quita <see cref="Strip"/> de la raíz y añade <see cref="Append"/>.</summary>
    private sealed record Affix(char Flag, bool Cross, string Strip, string Append, string Continuation, Condition Condition);

    /// <summary>Raíces con sus banderas (homónimos unidos).</summary>
    private readonly Dictionary<string, string> _words = new(StringComparer.Ordinal);

    /// <summary>Sufijos por la terminación que añaden, y prefijos por el comienzo.</summary>
    private readonly Dictionary<string, List<Affix>> _suffixes = new(StringComparer.Ordinal);

    private readonly Dictionary<string, List<Affix>> _prefixes = new(StringComparer.Ordinal);

    private readonly Dictionary<string, char> _longFlags = new(StringComparer.Ordinal);

    private readonly List<(string From, string To)> _replacements = [];

    private readonly List<(string From, string To)> _inputConversions = [];

    private readonly List<string> _related = [];

    private string _flagMode = "char";

    private int _longestSuffix;

    private int _longestPrefix;

    private char? _needAffix;

    private char? _onlyInCompound;

    private char? _forbidden;

    private char? _noSuggest;

    private char? _keepCase;

    /// <summary>Letras que probar al sugerir, de la más a la menos frecuente.</summary>
    public string Try { get; private set; } = string.Empty;

    /// <summary>Caracteres, además de las letras, que forman parte de una palabra (el apóstrofo en inglés).</summary>
    public string WordCharacters { get; private set; } = string.Empty;

    public static Hunspell Load(TextReader aff, params ReadOnlySpan<TextReader> dics)
    {
        var hunspell = new Hunspell();
        hunspell.ReadAffixes(aff);
        foreach (var dic in dics)
        {
            hunspell.ReadWords(dic);
        }

        return hunspell;
    }

    // ---------------------------------------------------------------- Lectura

    private void ReadAffixes(TextReader aff)
    {
        while (aff.ReadLine() is { } line)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0].StartsWith('#'))
            {
                continue;
            }

            switch (parts[0])
            {
                case "FLAG":
                    _flagMode = parts[1];
                    break;
                case "TRY":
                    Try = parts[1];
                    break;
                case "WORDCHARS":
                    WordCharacters = parts[1];
                    break;
                case "NEEDAFFIX":
                    _needAffix = Flags(parts[1]).FirstOrDefault();
                    break;
                case "ONLYINCOMPOUND":
                    _onlyInCompound = Flags(parts[1]).FirstOrDefault();
                    break;
                case "FORBIDDENWORD":
                    _forbidden = Flags(parts[1]).FirstOrDefault();
                    break;
                case "NOSUGGEST":
                    _noSuggest = Flags(parts[1]).FirstOrDefault();
                    break;
                case "KEEPCASE":
                    _keepCase = Flags(parts[1]).FirstOrDefault();
                    break;
                case "REP" when parts.Length >= 3:
                    _replacements.Add((parts[1].Replace('_', ' '), parts[2].Replace('_', ' ')));
                    break;
                case "ICONV" when parts.Length >= 3:
                    _inputConversions.Add((parts[1], parts[2]));
                    break;
                case "MAP" when !int.TryParse(parts[1], out _):
                    _related.Add(parts[1]);
                    break;
                case "PFX" or "SFX" when parts.Length >= 4:
                    AddAffix(parts, parts[0] == "PFX");
                    break;
            }
        }
    }

    private void AddAffix(string[] parts, bool prefix)
    {
        // La cabecera de cada grupo es «SFX bandera Y|N cuenta»; sus líneas, «SFX bandera quita añade condición».
        var flag = Flags(parts[1]).FirstOrDefault();
        var table = prefix ? _prefixes : _suffixes;
        if (parts[2] is "Y" or "N" && int.TryParse(parts[3], out _))
        {
            // Cabecera: guarda si el grupo se combina con el otro lado.
            _crossGroups[(prefix, flag)] = parts[2] == "Y";
            return;
        }

        var strip = parts[2] == "0" ? string.Empty : parts[2];
        var (append, continuation) = parts[3].IndexOf('/', StringComparison.Ordinal) is var slash and >= 0
            ? (parts[3][..slash], new string([.. Flags(parts[3][(slash + 1)..])]))
            : (parts[3], string.Empty);
        append = append == "0" ? string.Empty : append;
        var cross = _crossGroups.GetValueOrDefault((prefix, flag), true);
        var affix = new Affix(flag, cross, strip, append, continuation, Condition.Parse(parts.Length > 4 ? parts[4] : ".", prefix));
        if (!table.TryGetValue(append, out var list))
        {
            table[append] = list = [];
        }

        list.Add(affix);
        if (prefix)
        {
            _longestPrefix = Math.Max(_longestPrefix, append.Length);
        }
        else
        {
            _longestSuffix = Math.Max(_longestSuffix, append.Length);
        }
    }

    private readonly Dictionary<(bool Prefix, char Flag), bool> _crossGroups = [];

    private void ReadWords(TextReader dic)
    {
        dic.ReadLine();
        while (dic.ReadLine() is { } line)
        {
            // «palabra/banderas» seguido, a veces, de datos morfológicos tras un tabulador o espacio.
            var end = line.IndexOfAny(['\t', ' ']);
            var entry = end < 0 ? line : line[..end];
            if (entry.Length == 0)
            {
                continue;
            }

            var slash = entry.IndexOf('/', StringComparison.Ordinal);
            while (slash > 0 && entry[slash - 1] == '\\')
            {
                slash = entry.IndexOf('/', slash + 1);
            }

            var word = (slash < 0 ? entry : entry[..slash]).Replace("\\/", "/", StringComparison.Ordinal);
            var flags = slash < 0 ? string.Empty : new string([.. Flags(entry[(slash + 1)..])]);
            _words[word] = _words.TryGetValue(word, out var existing) ? existing + flags : flags;
        }
    }

    /// <summary>Banderas de una cadena, según el modo FLAG: un carácter, dos, o números separados por comas.</summary>
    private IEnumerable<char> Flags(string text)
    {
        switch (_flagMode)
        {
            case "long":
                for (var i = 0; i + 1 < text.Length; i += 2)
                {
                    var pair = text.Substring(i, 2);
                    if (!_longFlags.TryGetValue(pair, out var flag))
                    {
                        _longFlags[pair] = flag = (char)(0xE000 + _longFlags.Count);
                    }

                    yield return flag;
                }

                break;
            case "num":
                foreach (var number in text.Split(','))
                {
                    if (int.TryParse(number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    {
                        yield return (char)n;
                    }
                }

                break;
            default:
                foreach (var c in text)
                {
                    yield return c;
                }

                break;
        }
    }

    // ---------------------------------------------------------------- Comprobación

    /// <summary>¿Es correcta la palabra, tal cual o con la mayúscula de comienzo de frase o en mayúsculas?</summary>
    public bool Check(string word)
    {
        foreach (var (from, to) in _inputConversions)
        {
            word = word.Replace(from, to, StringComparison.Ordinal);
        }

        if (Lookup(word, out var exact))
        {
            return !Has(exact, _forbidden);
        }

        var lower = word.ToLower(CultureInfo.InvariantCulture);
        if (lower == word)
        {
            return false;
        }

        // «Casa» al empezar una frase, o «CASA» en mayúsculas, son correctas si «casa» lo es; no al revés.
        var capitalized = char.ToUpper(lower[0], CultureInfo.InvariantCulture) + lower[1..];
        var allCaps = !word.Any(char.IsLower);
        if (word == capitalized || allCaps)
        {
            if (Lookup(lower, out var flags) && !Has(flags, _keepCase) && !Has(flags, _forbidden))
            {
                return true;
            }

            if (allCaps && word != capitalized && Lookup(capitalized, out var proper) && !Has(proper, _forbidden))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Has(string flags, char? flag) => flag is { } f && flags.Contains(f, StringComparison.Ordinal);

    /// <summary>Busca la palabra como raíz o derivada; devuelve las banderas de la raíz que la admite.</summary>
    private bool Lookup(string word, out string flags)
    {
        if (_words.TryGetValue(word, out var root) && !Has(root, _needAffix) && !Has(root, _onlyInCompound))
        {
            flags = root;
            return true;
        }

        flags = string.Empty;
        return Suffixed(word, null, ref flags) || Prefixed(word, ref flags);
    }

    /// <summary>
    /// ¿Es <paramref name="word"/> una raíz más un sufijo (o dos encadenados)? Con <paramref name="prefix"/>, el
    /// sufijo debe combinarse con prefijos y la raíz admitir también ese prefijo.
    /// </summary>
    private bool Suffixed(string word, Affix? prefix, ref string flags)
    {
        for (var length = Math.Min(_longestSuffix, word.Length); length >= 0; length--)
        {
            if (!_suffixes.TryGetValue(word[(word.Length - length)..], out var candidates))
            {
                continue;
            }

            foreach (var suffix in candidates)
            {
                if (prefix is not null && !(suffix.Cross && prefix.Cross))
                {
                    continue;
                }

                var stem = word[..(word.Length - length)] + suffix.Strip;
                if (stem.Length == 0 || !suffix.Condition.Matches(stem))
                {
                    continue;
                }

                if (_words.TryGetValue(stem, out var root) && root.Contains(suffix.Flag, StringComparison.Ordinal)
                    && (prefix is null || root.Contains(prefix.Flag, StringComparison.Ordinal)) && !Has(root, _onlyInCompound))
                {
                    flags = root;
                    return true;
                }

                // Segundo sufijo: «adecuaciones» = «adecuar» + «ción» (que admite S) + «es».
                if (prefix is null && Twofold(stem, suffix.Flag, ref flags))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>¿Es <paramref name="word"/> una raíz más un sufijo que admite después el sufijo <paramref name="next"/>?</summary>
    private bool Twofold(string word, char next, ref string flags)
    {
        for (var length = Math.Min(_longestSuffix, word.Length); length >= 1; length--)
        {
            if (!_suffixes.TryGetValue(word[(word.Length - length)..], out var candidates))
            {
                continue;
            }

            foreach (var suffix in candidates)
            {
                if (!suffix.Continuation.Contains(next, StringComparison.Ordinal))
                {
                    continue;
                }

                var stem = word[..(word.Length - length)] + suffix.Strip;
                if (stem.Length > 0 && suffix.Condition.Matches(stem) && _words.TryGetValue(stem, out var root) && root.Contains(suffix.Flag, StringComparison.Ordinal))
                {
                    flags = root;
                    return true;
                }
            }
        }

        return false;
    }

    private bool Prefixed(string word, ref string flags)
    {
        for (var length = Math.Min(_longestPrefix, word.Length); length >= 1; length--)
        {
            if (!_prefixes.TryGetValue(word[..length], out var candidates))
            {
                continue;
            }

            foreach (var prefix in candidates)
            {
                var stem = prefix.Strip + word[length..];
                if (stem.Length == 0 || !prefix.Condition.Matches(stem))
                {
                    continue;
                }

                if (_words.TryGetValue(stem, out var root) && root.Contains(prefix.Flag, StringComparison.Ordinal) && !Has(root, _onlyInCompound))
                {
                    flags = root;
                    return true;
                }

                if (prefix.Cross && Suffixed(stem, prefix, ref flags))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- Sugerencias

    /// <summary>
    /// Palabras correctas parecidas, de la más a la menos probable. Cada cambio tiene un coste: un acento olvidado
    /// (MAP) cuesta poco; una confusión típica del idioma (REP y las de <paramref name="sounds"/>, como s/z o b/v), algo
    /// más; una letra de más, de menos, cambiada o fuera de orden, una unidad. Se prueban hasta dos cambios, sin
    /// combinar dos de letra sueltos, que darían demasiadas palabras.
    /// </summary>
    public IReadOnlyList<string> Suggest(string word, int max, IReadOnlyList<(string From, string To)> sounds)
    {
        var found = new Dictionary<string, double>(StringComparer.Ordinal);
        var tried = new HashSet<string>(StringComparer.Ordinal) { word };
        void Consider(string candidate, double cost)
        {
            if (candidate.Length > 0 && candidate != word && (!found.TryGetValue(candidate, out var known) || cost < known) && Check(candidate) && Suggestible(candidate))
            {
                found[candidate] = cost;
            }
        }

        // Primer cambio: se guarda cada variante, correcta o no, para el segundo.
        var first = new Dictionary<string, (double Cost, bool Letter)>(StringComparer.Ordinal);
        void Step(string candidate, double cost, bool letter)
        {
            if (tried.Add(candidate) || (first.TryGetValue(candidate, out var known) && cost < known.Cost))
            {
                first[candidate] = (cost, letter);
                Consider(candidate, cost);
            }
        }

        foreach (var (candidate, cost) in Confusions(word, sounds))
        {
            Step(candidate, cost, letter: false);
        }

        foreach (var (candidate, cost) in Edits(word))
        {
            Step(candidate, cost, letter: true);
        }

        foreach (var (variant, (cost, letter)) in first.ToList())
        {
            foreach (var (candidate, more) in Confusions(variant, sounds))
            {
                Consider(candidate, cost + more);
            }

            if (!letter)
            {
                foreach (var (candidate, more) in Edits(variant))
                {
                    Consider(candidate, cost + more);
                }
            }
        }

        // Dos palabras pegadas.
        for (var i = 2; i < word.Length - 1; i++)
        {
            if (Check(word[..i]) && Check(word[i..]))
            {
                found.TryAdd(word[..i] + " " + word[i..], 1.5);
            }
        }

        return [.. found.OrderBy(pair => pair.Value).ThenBy(pair => Math.Abs(pair.Key.Length - word.Length))
            .ThenBy(pair => pair.Key[0] == word[0] ? 0 : 1).ThenBy(pair => pair.Key, StringComparer.Ordinal).Take(max).Select(pair => pair.Key)];
    }

    /// <summary>Variantes por confusiones del idioma (REP y sonidos) y por letras emparentadas (MAP), con su coste.</summary>
    private IEnumerable<(string Word, double Cost)> Confusions(string word, IReadOnlyList<(string From, string To)> sounds)
    {
        foreach (var (table, cost) in new[] { (_replacements, 0.7), ((IReadOnlyList<(string, string)>)sounds, 0.4) })
        {
            foreach (var (from, to) in table)
            {
                // «^» es el comienzo de la palabra: la h muda que falta.
                if (from == "^")
                {
                    yield return (to + word, cost);
                    continue;
                }

                for (var at = word.IndexOf(from, StringComparison.Ordinal); at >= 0; at = word.IndexOf(from, at + 1, StringComparison.Ordinal))
                {
                    yield return (word[..at] + to + word[(at + from.Length)..], cost);
                }
            }
        }

        for (var i = 0; i < word.Length; i++)
        {
            foreach (var group in _related)
            {
                if (group.Contains(word[i], StringComparison.Ordinal))
                {
                    // Solo con la misma caja: «a» por «á», no por «A».
                    foreach (var other in group.Where(c => c != word[i] && char.IsUpper(c) == char.IsUpper(word[i])))
                    {
                        yield return (word[..i] + other + word[(i + 1)..], 0.4);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Variantes a una letra, con su coste: dos cambiadas de orden o una repetida de más cuestan menos que una de
    /// menos, de más o cambiada por otra.
    /// </summary>
    private IEnumerable<(string Word, double Cost)> Edits(string word)
    {
        var letters = Try.Length > 0 ? Try : "abcdefghijklmnopqrstuvwxyz";
        for (var i = 0; i < word.Length; i++)
        {
            if (i + 1 < word.Length)
            {
                yield return (word[..i] + word[i + 1] + word[i] + word[(i + 2)..], 0.8);
            }

            yield return (word[..i] + word[(i + 1)..], i > 0 && word[i - 1] == word[i] ? 0.6 : 1);
            foreach (var c in letters.Where(char.IsLower))
            {
                yield return (word[..i] + c + word[(i + 1)..], 1);
            }
        }

        for (var i = 0; i <= word.Length; i++)
        {
            foreach (var c in letters.Where(char.IsLower))
            {
                yield return (word[..i] + c + word[i..], 1);
            }
        }
    }

    private bool Suggestible(string word) =>
        _noSuggest is not { } flag || !_words.TryGetValue(word, out var flags) || !flags.Contains(flag, StringComparison.Ordinal);

    /// <summary>Condición de un afijo: una secuencia de letras o de conjuntos <c>[abc]</c> y <c>[^abc]</c>, o <c>.</c>.</summary>
    private sealed class Condition
    {
        private readonly (string Set, bool Negated)[] _parts;

        private readonly bool _prefix;

        private Condition((string, bool)[] parts, bool prefix) => (_parts, _prefix) = (parts, prefix);

        public static Condition Parse(string text, bool prefix)
        {
            var parts = new List<(string, bool)>();
            if (text != ".")
            {
                for (var i = 0; i < text.Length; i++)
                {
                    if (text[i] == '[' && text.IndexOf(']', i) is var close and > 0)
                    {
                        var negated = i + 1 < close && text[i + 1] == '^';
                        parts.Add((text[(i + (negated ? 2 : 1))..close], negated));
                        i = close;
                    }
                    else
                    {
                        parts.Add((text[i] == '.' ? string.Empty : text[i].ToString(), text[i] == '.'));
                    }
                }
            }

            return new Condition([.. parts], prefix);
        }

        /// <summary>¿Cumple la raíz la condición, en su final (sufijos) o en su comienzo (prefijos)?</summary>
        public bool Matches(string stem)
        {
            if (_parts.Length > stem.Length)
            {
                return false;
            }

            var offset = _prefix ? 0 : stem.Length - _parts.Length;
            for (var i = 0; i < _parts.Length; i++)
            {
                var (set, negated) = _parts[i];
                if (set.Contains(stem[offset + i], StringComparison.Ordinal) == negated)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public override string ToString() => _words.Count + " raíces";
}
