namespace TeXSync.Model;

/// <summary>Cambio que propone la autocorrección: sustituir <see cref="Length"/> caracteres desde <see cref="Start"/>.</summary>
public readonly record struct Correction(int Start, int Length, string Text);

/// <summary>
/// Autocorrección mientras se escribe, como la de Word: comillas tipográficas, símbolos como © o →, rayas, puntos
/// suspensivos y mayúscula al empezar una frase. Es pura: mira el texto del párrafo justo después de escribir un
/// carácter y dice qué cambiar, si algo.
/// </summary>
public static class AutoCorrect
{
    /// <summary>Lo que se sustituye al terminar la palabra, como la lista de Autocorrección de Word.</summary>
    private static readonly (string From, string To)[] Replacements =
    [
        ("(c)", "©"), ("(C)", "©"), ("(r)", "®"), ("(R)", "®"), ("(tm)", "™"), ("(TM)", "™"),
        ("->", "→"), ("<-", "←"), ("=>", "⇒"), ("<=>", "⇔"), ("...", "…"),
    ];

    /// <summary>Abreviaturas tras las que un punto no termina la frase.</summary>
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "ej", "etc", "pág", "págs", "sr", "sra", "srta", "dr", "dra", "ud", "uds", "vd", "vs", "fig", "figs", "núm",
        "art", "cap", "vol", "aprox", "tel", "av", "e.g", "i.e", "cf", "approx", "no", "mr", "mrs", "ms", "st", "inc",
    };

    /// <summary>
    /// Corrección tras escribir el carácter que acaba en <paramref name="caret"/> del texto de un párrafo, o
    /// <c>null</c> si no hay nada que corregir.
    /// </summary>
    public static Correction? After(string text, int caret)
    {
        if (caret <= 0 || caret > text.Length)
        {
            return null;
        }

        var typed = text[caret - 1];
        if (typed is '"' or '\'')
        {
            return Quote(text, caret - 1, typed);
        }

        // Un paréntesis de cierre no termina la frase: «a)» o «(c)» no llevan mayúscula.
        return IsTrigger(typed) ? Replacement(text, caret - 1) ?? Dash(text, caret - 1) ?? (typed == ')' ? null : Capital(text, caret - 1)) : null;
    }

    /// <summary>Comilla recta: de apertura al empezar una palabra y de cierre (o apóstrofo) tras ella.</summary>
    private static Correction Quote(string text, int at, char typed)
    {
        var opening = at == 0 || char.IsWhiteSpace(text[at - 1]) || text[at - 1] is '(' or '[' or '{' or '«' or '“' or '‘' or '—' or '–' or '¿' or '¡';
        var curly = typed == '"' ? (opening ? "“" : "”") : (opening ? "‘" : "’");
        return new Correction(at, 1, curly);
    }

    /// <summary>Espacio o signo que termina una palabra.</summary>
    private static bool IsTrigger(char c) => c is ' ' or '\t' or ',' or ';' or ':' or '.' or '!' or '?' or ')';

    /// <summary>Palabra que acaba justo antes de <paramref name="end"/>: desde el último espacio.</summary>
    private static int WordStart(string text, int end)
    {
        var start = end;
        while (start > 0 && !char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        return start;
    }

    private static Correction? Replacement(string text, int trigger)
    {
        var start = WordStart(text, trigger);
        var word = text[start..trigger];

        // Los puntos suspensivos se escriben con el tercer punto, que es a la vez el disparador.
        if (text[trigger] == '.' && trigger >= 2 && text[(trigger - 2)..(trigger + 1)] == "..." && (trigger < 3 || text[trigger - 3] != '.'))
        {
            return new Correction(trigger - 2, 3, "…");
        }

        foreach (var (from, to) in Replacements)
        {
            if (word == from)
            {
                return new Correction(start, from.Length, to);
            }
        }

        return null;
    }

    /// <summary>
    /// Rayas, como Word: «palabra--palabra» da raya (—) y « - » entre palabras da guion largo (–).
    /// </summary>
    private static Correction? Dash(string text, int trigger)
    {
        var start = WordStart(text, trigger);
        var dashes = text.IndexOf("--", start, trigger - start, StringComparison.Ordinal);
        if (dashes > start && dashes + 2 < trigger && char.IsLetterOrDigit(text[dashes - 1]) && char.IsLetterOrDigit(text[dashes + 2]) && text[(dashes + 2)..trigger].All(c => c != '-'))
        {
            return new Correction(dashes, 2, "—");
        }

        if (text[trigger] == ' ' && trigger >= 3 && text[trigger - 1] == '-' && text[trigger - 2] == ' ' && char.IsLetterOrDigit(text[trigger - 3]))
        {
            return new Correction(trigger - 1, 1, "–");
        }

        return null;
    }

    /// <summary>Mayúscula en la primera letra de la primera palabra de una frase.</summary>
    private static Correction? Capital(string text, int trigger)
    {
        var start = WordStart(text, trigger);

        // ¿ y ¡ abren la frase en español: la mayúscula va en la letra que los sigue.
        var first = start;
        while (first < trigger && text[first] is '¿' or '¡' or '"' or '“' or '«' or '(')
        {
            first++;
        }

        if (first >= trigger || !char.IsLower(text[first]))
        {
            return null;
        }

        // Ni direcciones ni correos ni palabras con cifras o con mayúsculas dentro (iPhone).
        var word = text[first..trigger];
        if (word.Any(c => char.IsDigit(c) || char.IsUpper(c) || c is '@' or '/' or '\\' or '_') || (word.Contains('.', StringComparison.Ordinal) && text[trigger] != '.'))
        {
            return null;
        }

        return StartsSentence(text, start) ? new Correction(first, 1, char.ToUpper(text[first], System.Globalization.CultureInfo.CurrentCulture).ToString()) : null;
    }

    /// <summary>¿Empieza una frase en <paramref name="start"/>? Al principio del párrafo o tras . ! ? (salvo abreviaturas).</summary>
    private static bool StartsSentence(string text, int start)
    {
        var i = start;
        while (i > 0 && char.IsWhiteSpace(text[i - 1]))
        {
            i--;
        }

        if (i == 0)
        {
            return true;
        }

        if (i == start || text[i - 1] is not ('.' or '!' or '?' or '…'))
        {
            return false;
        }

        if (text[i - 1] != '.')
        {
            return true;
        }

        var previous = text[WordStart(text, i - 1)..(i - 1)].TrimStart('(', '"', '“', '«');
        return previous.Length > 0 && !Abbreviations.Contains(previous) && !(previous.Length == 1 && char.IsLetter(previous[0]));
    }
}
