using System.Text;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Léxico de LaTeX sobre el texto original: cada función mira una posición y dice dónde acaba lo que hay en ella.
/// Nunca falla: un archivo a medio escribir se lee igual, y lo que no cuadra se queda como texto.
/// </summary>
internal static class LatexLexer
{
    public static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n' or '\f';

    /// <summary>¿Está <paramref name="word"/> en la posición <paramref name="at"/>?</summary>
    public static bool Is(string s, int at, int end, string word) => at + word.Length <= end && string.CompareOrdinal(s, at, word, 0, word.Length) == 0;

    /// <summary>Nombre de la orden que empieza en <paramref name="at"/> (una barra) y dónde acaba.</summary>
    public static string Command(string s, int at, int end, out int next)
    {
        var i = at + 1;
        while (i < end && char.IsAsciiLetter(s[i]))
        {
            i++;
        }

        next = i == at + 1 ? Math.Min(end, at + 2) : i;
        return s[(at + 1)..next];
    }

    /// <summary>Comentario desde <c>%</c> hasta el fin de línea incluido y la sangría de la línea siguiente.</summary>
    public static int Comment(string s, int at, int end)
    {
        var i = s.IndexOf('\n', at, end - at);
        if (i < 0)
        {
            return end;
        }

        i++;
        while (i < end && s[i] is ' ' or '\t')
        {
            i++;
        }

        return i;
    }

    /// <summary>Espacios desde <paramref name="at"/>; con una línea en blanco es un cambio de párrafo.</summary>
    public static int Spaces(string s, int at, int end, out bool paragraph)
    {
        // Al principio de una línea (tras un comentario), el primer fin de línea ya es una línea en blanco.
        var before = at - 1;
        while (before >= 0 && s[before] is ' ' or '\t')
        {
            before--;
        }

        var lines = before >= 0 && s[before] == '\n' ? 1 : 0;
        var i = at;
        for (; i < end && IsSpace(s[i]); i++)
        {
            lines += s[i] == '\n' ? 1 : 0;
        }

        paragraph = lines > 1;
        return i;
    }

    /// <summary>Salta espacios y comentarios, sin pasar de un cambio de párrafo.</summary>
    public static int Blank(string s, int at, int end)
    {
        while (at < end)
        {
            var next = s[at] == '%' ? Comment(s, at, end) : Spaces(s, at, end, out var paragraph) is var spaces && paragraph ? at : spaces;
            if (next == at)
            {
                break;
            }

            at = next;
        }

        return at;
    }

    /// <summary>Posición de la llave que cierra la de <paramref name="at"/>, o −1.</summary>
    public static int CloseBrace(string s, int at, int end)
    {
        var depth = 0;
        for (var i = at; i < end; i++)
        {
            switch (s[i])
            {
                case '\\':
                    i++;
                    break;
                case '%':
                    i = Comment(s, i, end) - 1;
                    break;
                case '{':
                    depth++;
                    break;
                case '}' when --depth == 0:
                    return i;
            }
        }

        return -1;
    }

    /// <summary>Posición del corchete o paréntesis que cierra el de <paramref name="at"/>, sin contar los que van entre llaves; −1 si no está.</summary>
    public static int CloseBracket(string s, int at, int end)
    {
        var open = s[at];
        var close = open == '(' ? ')' : ']';
        var depth = 0;
        for (var i = at; i < end; i++)
        {
            var c = s[i];
            if (c == '\\')
            {
                i++;
            }
            else if (c == '{')
            {
                i = CloseBrace(s, i, end);
                if (i < 0)
                {
                    return -1;
                }
            }
            else if (c == open)
            {
                depth++;
            }
            else if (c == close && --depth == 0)
            {
                return i;
            }
            else if (c == '}')
            {
                return -1;
            }
            else if (c == '\n')
            {
                Spaces(s, i, end, out var paragraph);
                if (paragraph)
                {
                    return -1;
                }
            }
        }

        return -1;
    }

    /// <summary>
    /// Lee los argumentos de una firma (véase <see cref="LatexCommands.Invisible"/>) y devuelve el rango de cada uno sin
    /// sus delimitadores; uno que falta queda <c>null</c>.
    /// </summary>
    public static Range?[] Arguments(string s, ref int at, int end, string signature)
    {
        var found = new Range?[signature.Length];
        for (var i = 0; i < signature.Length; i++)
        {
            var start = Blank(s, at, end);
            if (start >= end)
            {
                break;
            }

            switch (signature[i])
            {
                case '*':
                    if (s[start] == '*')
                    {
                        found[i] = start..(start + 1);
                        at = start + 1;
                    }

                    break;
                case 'o' or 'p':
                    if (s[start] == (signature[i] == 'o' ? '[' : '(') && CloseBracket(s, start, end) is > 0 and var bracket)
                    {
                        found[i] = (start + 1)..bracket;
                        at = bracket + 1;
                    }

                    break;
                case 'a':
                    if (s[start] == '<' && s.IndexOf('>', start, end - start) is > 0 and var angle)
                    {
                        found[i] = (start + 1)..angle;
                        at = angle + 1;
                    }

                    break;
                case 'f' when s[start] != '{': // \input archivo, hasta el primer espacio.
                    at = start;
                    while (at < end && !IsSpace(s[at]) && s[at] is not ('\\' or '}' or '%'))
                    {
                        at++;
                    }

                    found[i] = start..at;
                    break;
                case 'd':
                    at = Dimension(s, start, end);
                    found[i] = start..at;
                    break;
                default:
                    if (s[start] == '{')
                    {
                        var brace = CloseBrace(s, start, end);
                        if (brace < 0)
                        {
                            return found;
                        }

                        found[i] = (start + 1)..brace;
                        at = brace + 1;
                    }
                    else if (s[start] == '\\')
                    {
                        Command(s, start, end, out at);
                        found[i] = start..at;
                    }
                    else if (s[start] != '}')
                    {
                        found[i] = start..(start + 1);
                        at = start + 1;
                    }

                    break;
            }
        }

        return found;
    }

    /// <summary>Medida de TeX: <c>=3pt plus 1pt minus 1pt</c>, <c>-\parskip</c>.</summary>
    private static int Dimension(string s, int at, int end)
    {
        var i = at;
        while (i < end && (s[i] is '=' or '-' or '+' or '.' or ',' or ' ' || char.IsAsciiDigit(s[i])))
        {
            i++;
        }

        if (i < end && s[i] == '\\')
        {
            Command(s, i, end, out i);
            return i;
        }

        foreach (var unit in (ReadOnlySpan<string>)["pt", "cm", "mm", "in", "em", "ex", "pc", "bp", "sp", "dd", "filll", "fill", "fil"])
        {
            if (Is(s, i, end, unit))
            {
                i += unit.Length;
                i += i < end && s[i] == ' ' ? 1 : 0; // El espacio que cierra la medida no se ve.
                break;
            }
        }

        var next = Spaces(s, i, end, out _);
        return Is(s, next, end, "plus ") ? Dimension(s, next + 5, end) : Is(s, next, end, "minus ") ? Dimension(s, next + 6, end) : i;
    }

    /// <summary>
    /// Trozo mínimo de texto normal en <paramref name="at"/>: un carácter, una ligadura (<c>--</c>), un escape, un acento o
    /// un símbolo. Devuelve <c>false</c> si ahí empieza otra cosa (una orden con contenido, un grupo, una fórmula).
    /// Lo usan el lector, para formar el texto, y el escritor, para saber de dónde salió cada carácter.
    /// </summary>
    public static bool TextAtom(string s, int at, int end, out int next, out string text)
    {
        next = at + 1;
        var c = s[at];
        switch (c)
        {
            case ' ' or '\t' or '\r' or '\n' or '\f':
                next = Spaces(s, at, end, out var paragraph);
                text = " ";
                return !paragraph;
            case '~':
                text = "\u00A0";
                return true;
            case '-' or '`' or '\'' or '"' or '?' or '!':
                (var length, text) = c switch
                {
                    '-' when Is(s, at, end, "---") => (3, "—"),
                    '-' when Is(s, at, end, "--") => (2, "–"),
                    '`' when Is(s, at, end, "``") => (2, "“"),
                    '\'' when Is(s, at, end, "''") => (2, "”"),
                    '?' when Is(s, at, end, "?`") => (2, "¿"),
                    '!' when Is(s, at, end, "!`") => (2, "¡"),
                    '`' => (1, "‘"),
                    '\'' => (1, "’"),
                    '"' => (1, "”"),
                    _ => (1, c.ToString()),
                };
                next = at + length;
                return true;
            case '{':
                // «{}» no es nada, y «{[}» o «{B}» es solo ese carácter.
                var empty = at + 1 < end && s[at + 1] == '}';
                var single = !empty && at + 2 < end && s[at + 2] == '}' && s[at + 1] is not ('\\' or '{' or '$' or '%' or '&' or '#' or '~' or '`' or '\'' or '"') && !IsSpace(s[at + 1]);
                next = empty ? at + 2 : at + 3;
                text = single ? s[at + 1].ToString() : string.Empty;
                return empty || single;
            case '}' or '$' or '%':
                text = string.Empty;
                return false;
            case '\\':
                return Symbol(s, at, end, out next, out text);
            default:
                if (char.IsHighSurrogate(c) && at + 1 < end)
                {
                    next = at + 2;
                }

                text = s[at..next];
                return true;
        }
    }

    private static bool Symbol(string s, int at, int end, out int next, out string text)
    {
        text = string.Empty;
        var name = Command(s, at, end, out next);
        if (name == "\\")
        {
            // El opcional de «\\[2pt]» va pegado; si no, es texto que empieza por corchete.
            if (next < end && s[next] is '*' or '[')
            {
                Arguments(s, ref next, end, "*o");
            }

            var after = Spaces(s, next, end, out var paragraph);
            next = paragraph ? next : after;
            text = "\n";
            return true;
        }

        if (LatexCommands.Symbols.TryGetValue(name, out var symbol))
        {
            text = symbol;
            next = AfterName(s, name, next, end);
            return true;
        }

        if (!LatexCommands.Accents.TryGetValue(name, out var mark))
        {
            return false;
        }

        var start = Spaces(s, next, end, out _);
        if (start >= end)
        {
            return true;
        }

        var close = s[start] == '{' ? CloseBrace(s, start, end) : -1;
        if (s[start] == '{' && close < 0)
        {
            return false;
        }

        var inner = close < 0 ? start : start + 1;
        string letter;
        if (inner < end && s[inner] == '\\')
        {
            letter = Command(s, inner, end, out var after); // «\'\i»: la i sin punto, con su acento.
            if (letter is not ("i" or "j"))
            {
                return false;
            }

            next = close < 0 ? AfterName(s, letter, after, end) : close + 1;
        }
        else if (close >= 0)
        {
            if (close - inner > 2)
            {
                return false;
            }

            letter = s[inner..close];
            next = close + 1;
        }
        else
        {
            letter = char.IsLetter(s[inner]) ? s[inner].ToString() : string.Empty;
            next = letter.Length > 0 ? inner + 1 : next;
        }

        text = letter.Length == 0 ? string.Empty : string.Concat(letter[..1], mark.ToString()).Normalize(NormalizationForm.FormC) + letter[1..];
        return true;
    }

    /// <summary>Tras una orden con nombre, LaTeX se come los espacios; <c>{}</c> solo la separa del texto.</summary>
    private static int AfterName(string s, string name, int next, int end)
    {
        if (!char.IsAsciiLetter(name[0]))
        {
            return next;
        }

        if (Is(s, next, end, "{}"))
        {
            return next + 2;
        }

        var after = Spaces(s, next, end, out var paragraph);
        return paragraph ? next : after;
    }

    /// <summary>Texto que se ve de un trozo de LaTeX, sin órdenes: para mostrar lo que se conserva sin editar.</summary>
    public static string PlainText(string s, int at, int end)
    {
        var text = new StringBuilder();
        while (at < end)
        {
            if (TextAtom(s, at, end, out var next, out var atom))
            {
                if (atom != " " || (text.Length > 0 && !char.IsWhiteSpace(text[^1])))
                {
                    text.Append(atom);
                }

                at = next;
            }
            else if (s[at] == '%')
            {
                at = Comment(s, at, end);
            }
            else if (s[at] == '\\')
            {
                var name = Command(s, at, end, out at);
                if (LatexCommands.Invisible.TryGetValue(name, out var signature) || name is "begin" or "end" or "textcolor" or "color" or "href")
                {
                    Arguments(s, ref at, end, signature ?? (name is "textcolor" or "color" ? "om" : "m"));
                }
                else if (char.IsAsciiLetter(name[0]))
                {
                    at = Spaces(s, at, end, out _);
                }
            }
            else if (IsSpace(s[at]))
            {
                text.Append('\n');
                at = Spaces(s, at, end, out _);
            }
            else
            {
                at++;
            }
        }

        return text.ToString().Trim();
    }
}
