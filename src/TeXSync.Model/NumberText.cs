using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>Números escritos con letras, con palabras o con cifras de otras escrituras, como los de las listas de Word.</summary>
internal static class NumberText
{
    /// <summary>Alfabetos con los que se cuenta: al acabarse, la letra se repite (яя, ㅎㅎ).</summary>
    private static readonly ImmutableDictionary<NumberFormat, string> Alphabets = new Dictionary<NumberFormat, string>
    {
        [NumberFormat.LowerGreek] = "αβγδεζηθικλμνξοπρστυφχψω",
        [NumberFormat.LowerCyrillic] = "абвгдежзиклмнопрстуфхцчшщыэюя",
        [NumberFormat.UpperCyrillic] = "АБВГДЕЖЗИКЛМНОПРСТУФХЦЧШЩЫЭЮЯ",
        [NumberFormat.ArabicLetters] = "أبتثجحخدذرزسشصضطظعغفقكلمنهوي",
        [NumberFormat.Aiueo] = "ｱｲｳｴｵｶｷｸｹｺｻｼｽｾｿﾀﾁﾂﾃﾄﾅﾆﾇﾈﾉﾊﾋﾌﾍﾎﾏﾐﾑﾒﾓﾔﾕﾖﾗﾘﾙﾚﾛﾜｦﾝ",
        [NumberFormat.Iroha] = "ｲﾛﾊﾆﾎﾍﾄﾁﾘﾇﾙｦﾜｶﾖﾀﾚｿﾂﾈﾅﾗﾑｳヰﾉｵｸﾔﾏｹﾌｺｴﾃｱｻｷﾕﾒﾐｼヱﾋﾓｾｽﾝ",
        [NumberFormat.Ganada] = "가나다라마바사아자차카타파하",
        [NumberFormat.HeavenlyStems] = "甲乙丙丁戊己庚辛壬癸",
        [NumberFormat.EarthlyBranches] = "子丑寅卯辰巳午未申酉戌亥",
    }.ToImmutableDictionary();

    /// <summary>Cifras del 0 al 9 de otras escrituras.</summary>
    private static readonly ImmutableDictionary<NumberFormat, string> Digits = new Dictionary<NumberFormat, string>
    {
        [NumberFormat.FullWidth] = "０１２３４５６７８９",
        [NumberFormat.Hindi] = "०१२३४५६७८९",
        [NumberFormat.Thai] = "๐๑๒๓๔๕๖๗๘๙",
        [NumberFormat.CjkDigits] = "〇一二三四五六七八九",
        [NumberFormat.KoreanDigits] = "영일이삼사오육칠팔구",
    }.ToImmutableDictionary();

    /// <summary>El número en el formato dado, o <c>null</c> si no es de los de aquí o no llega a tanto.</summary>
    /// <param name="format">Formato del número.</param>
    /// <param name="value">El número.</param>
    /// <param name="language">Idioma de las palabras (<c>es-ES</c>); el español y, si no, el inglés.</param>
    public static string? Write(NumberFormat format, int value, string? language)
    {
        if (value <= 0)
        {
            return null;
        }

        if (Alphabets.TryGetValue(format, out var letters))
        {
            return new string(letters[(value - 1) % letters.Length], ((value - 1) / letters.Length) + 1);
        }

        if (Digits.TryGetValue(format, out var digits))
        {
            return string.Concat(value.ToString(CultureInfo.InvariantCulture).Select(c => digits[c - '0']));
        }

        var spanish = language?.StartsWith("es", StringComparison.OrdinalIgnoreCase) ?? false;
        return format switch
        {
            NumberFormat.Hexadecimal => value.ToString("X", CultureInfo.InvariantCulture),
            NumberFormat.Circled when value <= 20 => ((char)('①' + value - 1)).ToString(),
            NumberFormat.Parenthesized when value <= 20 => ((char)('⑴' + value - 1)).ToString(),
            NumberFormat.FullStop when value <= 20 => ((char)('⒈' + value - 1)).ToString(),
            NumberFormat.CjkCounting when value < 10000 => Counting(value),
            NumberFormat.Hebrew when value < 1000 => Hebrew(value),
            NumberFormat.Ordinal => value.ToString(CultureInfo.InvariantCulture) + (spanish ? "º" : EnglishSuffix(value)),
            NumberFormat.CardinalText when value < 1000 => Capital(spanish ? Spanish(value) : English(value)),
            NumberFormat.OrdinalText when value < 1000 => Capital(spanish ? SpanishOrdinal(value) : EnglishOrdinal(value)),
            _ => null,
        };
    }

    private static string Capital(string text) => char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>二十三: cada cifra con su decena, su centena o su millar; el diez no dice «uno».</summary>
    private static string Counting(int value)
    {
        var text = new StringBuilder();
        var (rest, zero) = (value, false);
        foreach (var (unit, name) in ((int, string)[])[(1000, "千"), (100, "百"), (10, "十"), (1, string.Empty)])
        {
            var digit = rest / unit;
            rest %= unit;
            if (digit == 0)
            {
                zero = text.Length > 0;
                continue;
            }

            text.Append(zero ? "〇" : string.Empty).Append(unit == 10 && digit == 1 && text.Length == 0 ? string.Empty : "〇一二三四五六七八九"[digit].ToString()).Append(name);
            zero = false;
        }

        return text.ToString();
    }

    /// <summary>Letras hebreas que suman el número; 15 y 16 son 9 + 6 y 9 + 7.</summary>
    private static string Hebrew(int value)
    {
        var text = new StringBuilder();
        for (; value >= 400; value -= 400)
        {
            text.Append('ת');
        }

        if (value >= 100)
        {
            text.Append("קרש"[(value / 100) - 1]);
            value %= 100;
        }

        if (value is 15 or 16)
        {
            return text.Append('ט').Append(value == 15 ? 'ו' : 'ז').ToString();
        }

        if (value >= 10)
        {
            text.Append("יכלמנסעפצ"[(value / 10) - 1]);
        }

        return value % 10 == 0 ? text.ToString() : text.Append("אבגדהוזחט"[(value % 10) - 1]).ToString();
    }

    private static string EnglishSuffix(int value) => (value % 100 is >= 11 and <= 13 ? 0 : value % 10) switch
    {
        1 => "st",
        2 => "nd",
        3 => "rd",
        _ => "th",
    };

    private static readonly string[] EnglishUnits =
    [
        string.Empty, "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen",
        "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    ];

    private static readonly string[] EnglishTens = [string.Empty, "ten", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    private static string English(int value) => value switch
    {
        >= 100 => $"{EnglishUnits[value / 100]} hundred{(value % 100 == 0 ? string.Empty : " " + English(value % 100))}",
        >= 20 => EnglishTens[value / 10] + (value % 10 == 0 ? string.Empty : "-" + EnglishUnits[value % 10]),
        _ => EnglishUnits[value],
    };

    private static string EnglishOrdinal(int value)
    {
        var cardinal = English(value);
        var at = cardinal.LastIndexOfAny([' ', '-']) + 1;
        var last = cardinal[at..];
        return cardinal[..at] + last switch
        {
            "one" => "first",
            "two" => "second",
            "three" => "third",
            "five" => "fifth",
            "eight" => "eighth",
            "nine" => "ninth",
            "twelve" => "twelfth",
            _ when last.EndsWith('y') => last[..^1] + "ieth",
            _ => last + "th",
        };
    }

    private static readonly string[] SpanishUnits =
    [
        string.Empty, "uno", "dos", "tres", "cuatro", "cinco", "seis", "siete", "ocho", "nueve", "diez", "once", "doce", "trece", "catorce", "quince",
        "dieciséis", "diecisiete", "dieciocho", "diecinueve", "veinte", "veintiuno", "veintidós", "veintitrés", "veinticuatro", "veinticinco",
        "veintiséis", "veintisiete", "veintiocho", "veintinueve",
    ];

    private static readonly string[] SpanishTens = [string.Empty, "diez", "veinte", "treinta", "cuarenta", "cincuenta", "sesenta", "setenta", "ochenta", "noventa"];

    private static readonly string[] SpanishHundreds =
        [string.Empty, "ciento", "doscientos", "trescientos", "cuatrocientos", "quinientos", "seiscientos", "setecientos", "ochocientos", "novecientos"];

    private static string Spanish(int value) => value switch
    {
        100 => "cien",
        > 100 => SpanishHundreds[value / 100] + (value % 100 == 0 ? string.Empty : " " + Spanish(value % 100)),
        >= 30 => SpanishTens[value / 10] + (value % 10 == 0 ? string.Empty : " y " + SpanishUnits[value % 10]),
        _ => SpanishUnits[value],
    };

    private static readonly string[] SpanishFirst =
        [string.Empty, "primero", "segundo", "tercero", "cuarto", "quinto", "sexto", "séptimo", "octavo", "noveno"];

    private static readonly string[] SpanishTenth =
        [string.Empty, "décimo", "vigésimo", "trigésimo", "cuadragésimo", "quincuagésimo", "sexagésimo", "septuagésimo", "octogésimo", "nonagésimo"];

    private static readonly string[] SpanishHundredth =
    [
        string.Empty, "centésimo", "ducentésimo", "tricentésimo", "cuadringentésimo", "quingentésimo", "sexcentésimo", "septingentésimo",
        "octingentésimo", "noningentésimo",
    ];

    /// <summary>Decimonoveno en una palabra y vigésimo primero en dos, como Word.</summary>
    private static string SpanishOrdinal(int value) => value switch
    {
        >= 100 => (SpanishHundredth[value / 100] + " " + (value % 100 == 0 ? string.Empty : SpanishOrdinal(value % 100))).TrimEnd(),
        11 => "undécimo",
        12 => "duodécimo",
        > 12 and < 20 => "decimo" + SpanishFirst[value - 10],
        >= 10 => (SpanishTenth[value / 10] + " " + SpanishFirst[value % 10]).TrimEnd(),
        _ => SpanishFirst[value],
    };
}
