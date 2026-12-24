using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>Los formatos de número de las hojas de cálculo (<c>#,##0.0</c>, <c>0%</c>, <c>d-mmm-yy</c>...), con los que se escriben los ejes y las etiquetas de un gráfico.</summary>
public static class CellFormat
{
    /// <summary>Un número escrito con su formato.</summary>
    /// <param name="culture">La que da los separadores y los nombres de los meses.</param>
    public static string Format(double value, string? code, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (string.IsNullOrEmpty(code) || code.Equals("General", StringComparison.OrdinalIgnoreCase))
        {
            return General(value, culture);
        }

        var sections = Sections(code);
        var section = value > 0 || sections.Count == 1 ? 0 : value < 0 ? 1 : sections.Count > 2 ? 2 : 0;
        var text = sections[section];
        if (text.Equals("General", StringComparison.OrdinalIgnoreCase))
        {
            return General(value, culture);
        }

        // La sección de los negativos escribe ella misma el signo.
        var number = sections.Count > 1 && section == 1 ? Math.Abs(value) : value;
        return IsDate(text) ? Date(number, text, culture) : Number(number, text, culture);
    }

    private static string General(double value, CultureInfo culture)
    {
        var size = Math.Abs(value);
        return size is >= 1e11 or (> 0 and < 1e-9) ? value.ToString("0.#####E+00", culture) : Math.Round(value, 9).ToString("0.#########", culture);
    }

    private static List<string> Sections(string code)
    {
        var sections = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (c == '"')
            {
                quoted = !quoted;
            }

            if (c == '\\' && i + 1 < code.Length)
            {
                current.Append(c).Append(code[++i]);
            }
            else if (c == ';' && !quoted)
            {
                sections.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        sections.Add(current.ToString());
        return sections;
    }

    /// <summary>Los trozos de un formato: textos fijos y letras con significado.</summary>
    private static IEnumerable<(string Text, bool Literal)> Pieces(string code)
    {
        for (var i = 0; i < code.Length; i++)
        {
            switch (code[i])
            {
                case '"':
                    var end = code.IndexOf('"', i + 1);
                    end = end < 0 ? code.Length : end;
                    yield return (code[(i + 1)..end], true);
                    i = end;
                    break;
                case '\\' when i + 1 < code.Length:
                    yield return (code[++i].ToString(), true);
                    break;
                case '_' when i + 1 < code.Length:
                    // El hueco de un carácter, para alinear columnas.
                    i++;
                    yield return (" ", true);
                    break;
                case '*' when i + 1 < code.Length:
                    i++;
                    break;
                case '[':
                    var close = code.IndexOf(']', i);
                    close = close < 0 ? code.Length - 1 : close;
                    if (code[i..close] is ['[', '$', .. var symbol])
                    {
                        yield return (symbol.Split('-')[0], true);
                    }

                    i = close;
                    break;
                default:
                    var start = i;
                    while (i + 1 < code.Length && code[i + 1] == code[start] && char.IsLetter(code[start]))
                    {
                        i++;
                    }

                    yield return (code[start..(i + 1)], false);
                    break;
            }
        }
    }

    private static bool IsDate(string code) => Pieces(code).Any(p => !p.Literal && char.ToLowerInvariant(p.Text[0]) is 'y' or 'm' or 'd' or 'h' or 's')
        && !Pieces(code).Any(p => !p.Literal && p.Text[0] is '0' or '#');

    private static string Date(double value, string code, CultureInfo culture)
    {
        if (value is < 0 or > 2_958_465)
        {
            return General(value, culture);
        }

        var date = DateTime.FromOADate(value);
        var pieces = Pieces(code).ToList();
        var half = pieces.Exists(p => !p.Literal && p.Text is "A" or "a");
        var result = new StringBuilder();
        var hours = false;
        for (var i = 0; i < pieces.Count; i++)
        {
            var (text, literal) = pieces[i];
            var letter = char.ToLowerInvariant(text.Length == 0 ? ' ' : text[0]);
            if (literal || letter is not ('y' or 'm' or 'd' or 'h' or 's' or 'a'))
            {
                result.Append(text);
                continue;
            }

            switch (letter)
            {
                case 'y':
                    result.Append(date.ToString(text.Length > 2 ? "yyyy" : "yy", culture));
                    break;
                case 'm' when hours || pieces.Skip(i + 1).FirstOrDefault(p => !p.Literal && char.IsLetter(p.Text[0])).Text is ['s' or 'S', ..]:
                    result.Append(date.Minute.ToString(text.Length > 1 ? "00" : "0", culture));
                    break;
                case 'm':
                    result.Append(text.Length switch
                    {
                        1 => date.Month.ToString(culture),
                        5 => culture.DateTimeFormat.GetMonthName(date.Month)[..1],
                        var n => date.ToString(new string('M', Math.Min(n, 4)), culture),
                    });
                    break;
                case 'd':
                    result.Append(text.Length == 1 ? date.Day.ToString(culture) : date.ToString(new string('d', Math.Min(text.Length, 4)), culture));
                    break;
                case 'h':
                    result.Append((half ? ((date.Hour + 11) % 12) + 1 : date.Hour).ToString(text.Length > 1 ? "00" : "0", culture));
                    break;
                case 's':
                    result.Append(date.Second.ToString(text.Length > 1 ? "00" : "0", culture));
                    break;
                default:
                    // AM/PM o A/P: la barra y lo que la sigue son del mismo signo.
                    var rest = string.Concat(pieces.Skip(i).TakeWhile(p => !p.Literal && p.Text[0] is 'A' or 'a' or 'M' or 'm' or 'P' or 'p' or '/').Select(p => p.Text));
                    result.Append(rest.Length > 3 ? (date.Hour < 12 ? "AM" : "PM") : date.Hour < 12 ? "A" : "P");
                    i += pieces.Skip(i).TakeWhile(p => !p.Literal && p.Text[0] is 'A' or 'a' or 'M' or 'm' or 'P' or 'p' or '/').Count() - 1;
                    break;
            }

            hours = letter == 'h' || (hours && letter != 'm');
        }

        return result.ToString();
    }

    private static string Number(double value, string code, CultureInfo culture)
    {
        var pieces = Pieces(code).ToList();
        bool Digit((string Text, bool Literal) piece) => !piece.Literal && piece.Text[0] is '0' or '#' or '?';
        var first = pieces.FindIndex(p => Digit(p));
        if (first < 0)
        {
            return string.Concat(pieces.Select(p => !p.Literal && p.Text == "@" ? General(value, culture) : p.Text)).Trim();
        }

        var last = pieces.FindLastIndex(p => Digit(p));

        // Las comas del final dividen por mil; las de en medio separan los miles.
        var scale = 0;
        while (last + 1 + scale < pieces.Count && pieces[last + 1 + scale] is { Literal: false, Text: "," })
        {
            scale++;
        }

        var body = pieces.GetRange(first, last - first + 1);
        value /= Math.Pow(1000, scale);
        value *= Math.Pow(100, pieces.Count(p => p is { Literal: false, Text: "%" }));
        var point = body.FindIndex(p => p is { Literal: false, Text: "." });
        var whole = point < 0 ? body : body.GetRange(0, point);
        var decimals = point < 0 ? [] : body.GetRange(point + 1, body.Count - point - 1).Where(p => Digit(p)).ToList();
        var pattern = new StringBuilder(whole.Exists(p => p is { Literal: false, Text: "," }) ? "#,##" : string.Empty)
            .Append(whole.Exists(p => p is { Literal: false, Text: "0" }) ? new string('0', whole.Count(p => p is { Literal: false, Text: "0" })) : "#");
        if (decimals.Count > 0)
        {
            pattern.Append('.').Append(string.Concat(decimals.Select(p => p.Text[0] == '0' ? '0' : '#')));
        }

        if (body.Exists(p => p is { Literal: false, Text: "E" or "e" }))
        {
            pattern.Clear().Append("0.00E+00");
        }

        var before = string.Concat(pieces.Take(first).Select(p => p.Text));
        var after = string.Concat(pieces.Skip(last + 1 + scale).Select(p => p.Text));
        var digits = value.ToString(pattern.ToString(), culture);
        var sign = digits.StartsWith('-') ? "-" : string.Empty;
        return (sign + before + digits[sign.Length..] + after).Trim();
    }
}
