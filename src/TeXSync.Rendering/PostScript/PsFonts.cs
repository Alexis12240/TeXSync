using System.Collections.Frozen;
using System.Globalization;
using Avalonia.Media;

namespace TeXSync.Rendering.PostScript;

/// <summary>
/// Las fuentes estándar de PostScript y sus codificaciones. Sus 35 fuentes no se incluyen: se dibujan con las del sistema de
/// métrica parecida (Helvetica con Arial o Liberation Sans, Times con Times New Roman...).
/// </summary>
internal static class PsFonts
{
    private const string Sans = "Liberation Sans, Arial, Helvetica, Nimbus Sans, DejaVu Sans";
    private const string Serif = "Liberation Serif, Times New Roman, Times, Nimbus Roman, DejaVu Serif";
    private const string Mono = "Liberation Mono, Courier New, Courier, Nimbus Mono PS, DejaVu Sans Mono";
    private const string Math = "Cambria Math, Times New Roman, Liberation Serif, DejaVu Serif, Segoe UI Symbol";

    private static readonly string[] Ascii =
    [
        "space", "exclam", "quotedbl", "numbersign", "dollar", "percent", "ampersand", "quoteright", "parenleft", "parenright", "asterisk", "plus", "comma", "hyphen", "period", "slash",
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "colon", "semicolon", "less", "equal", "greater", "question",
        "at", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
        "bracketleft", "backslash", "bracketright", "asciicircum", "underscore", "quoteleft",
        "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o", "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z",
        "braceleft", "bar", "braceright", "asciitilde",
    ];

    private static readonly string[] Latin1 =
    [
        "exclamdown", "cent", "sterling", "currency", "yen", "brokenbar", "section", "dieresis", "copyright", "ordfeminine", "guillemotleft", "logicalnot", "hyphen", "registered", "macron",
        "degree", "plusminus", "twosuperior", "threesuperior", "acute", "mu", "paragraph", "periodcentered", "cedilla", "onesuperior", "ordmasculine", "guillemotright", "onequarter", "onehalf", "threequarters", "questiondown",
        "Agrave", "Aacute", "Acircumflex", "Atilde", "Adieresis", "Aring", "AE", "Ccedilla", "Egrave", "Eacute", "Ecircumflex", "Edieresis", "Igrave", "Iacute", "Icircumflex", "Idieresis",
        "Eth", "Ntilde", "Ograve", "Oacute", "Ocircumflex", "Otilde", "Odieresis", "multiply", "Oslash", "Ugrave", "Uacute", "Ucircumflex", "Udieresis", "Yacute", "Thorn", "germandbls",
        "agrave", "aacute", "acircumflex", "atilde", "adieresis", "aring", "ae", "ccedilla", "egrave", "eacute", "ecircumflex", "edieresis", "igrave", "iacute", "icircumflex", "idieresis",
        "eth", "ntilde", "ograve", "oacute", "ocircumflex", "otilde", "odieresis", "divide", "oslash", "ugrave", "uacute", "ucircumflex", "udieresis", "yacute", "thorn", "ydieresis",
    ];

    /// <summary>La mitad alta de <c>StandardEncoding</c>, en octal como la da el manual de PostScript.</summary>
    private static readonly (int Code, string Name)[] StandardHigh =
    [
        (0xA1, "exclamdown"), (0xA2, "cent"), (0xA3, "sterling"), (0xA4, "fraction"), (0xA5, "yen"), (0xA6, "florin"), (0xA7, "section"), (0xA8, "currency"),
        (0xA9, "quotesingle"), (0xAA, "quotedblleft"), (0xAB, "guillemotleft"), (0xAC, "guilsinglleft"), (0xAD, "guilsinglright"), (0xAE, "fi"), (0xAF, "fl"),
        (0xB1, "endash"), (0xB2, "dagger"), (0xB3, "daggerdbl"), (0xB4, "periodcentered"), (0xB6, "paragraph"), (0xB7, "bullet"), (0xB8, "quotesinglbase"),
        (0xB9, "quotedblbase"), (0xBA, "quotedblright"), (0xBB, "guillemotright"), (0xBC, "ellipsis"), (0xBD, "perthousand"), (0xBF, "questiondown"),
        (0xC1, "grave"), (0xC2, "acute"), (0xC3, "circumflex"), (0xC4, "tilde"), (0xC5, "macron"), (0xC6, "breve"), (0xC7, "dotaccent"), (0xC8, "dieresis"),
        (0xCA, "ring"), (0xCB, "cedilla"), (0xCD, "hungarumlaut"), (0xCE, "ogonek"), (0xCF, "caron"), (0xD0, "emdash"), (0xE1, "AE"), (0xE3, "ordfeminine"),
        (0xE8, "Lslash"), (0xE9, "Oslash"), (0xEA, "OE"), (0xEB, "ordmasculine"), (0xF1, "ae"), (0xF5, "dotlessi"), (0xF8, "lslash"), (0xF9, "oslash"), (0xFA, "oe"), (0xFB, "germandbls"),
    ];

    private static readonly string[] IsoAccents = ["dotlessi", "grave", "acute", "circumflex", "tilde", "macron", "breve", "dotaccent", "dieresis", ".notdef", "ring", "cedilla", ".notdef", "hungarumlaut", "ogonek", "caron"];

    /// <summary>La fuente Symbol, de 0x20 a 0xFE, en Unicode.</summary>
    private const string SymbolText =
        " !∀#∃%&∋()∗+,−./0123456789:;<=>?≅ΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ[∴]⊥_‾αβχδεφγηιϕκλμνοπθρστυϖωξψζ{|}∼" +
        "\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0\0" +
        "€ϒ′≤⁄∞ƒ♣♦♥♠↔←↑→↓°±″≥×∝∂•÷≠≡≈…⏐⎯↵ℵℑℜ℘⊗⊕∅∩∪⊃⊇⊄⊂⊆∈∉∠∇®©™∏√⋅¬∧∨⇔⇐⇑⇒⇓◊〈®©™∑⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪\0〉∫⌠⎮⌡⎞⎟⎠⎤⎥⎦⎫⎬⎭";

    private static readonly FrozenDictionary<string, char> Names = BuildNames();

    public static PsArray StandardEncoding() => Encoding(code => code is >= 0x20 and <= 0x7E ? Ascii[code - 0x20] : StandardHigh.FirstOrDefault(h => h.Code == code).Name);

    public static PsArray IsoLatin1Encoding() => Encoding(code => code switch
    {
        0x2D => "minus",
        >= 0x20 and <= 0x7E => Ascii[code - 0x20],
        >= 0x90 and <= 0x9F => IsoAccents[code - 0x90],
        0xA0 => "space",
        >= 0xA1 => Latin1[code - 0xA1],
        _ => null,
    });

    public static PsArray SymbolEncoding() => Encoding(code => code is >= 0x20 and <= 0xFE && SymbolText[code - 0x20] is var c && c != '\0'
        ? (c == ' ' ? "space" : "uni" + ((int)c).ToString("X4", CultureInfo.InvariantCulture))
        : null);

    private static PsArray Encoding(Func<int, string?> name)
    {
        var items = new object[256];
        for (var i = 0; i < 256; i++)
        {
            items[i] = new PsName(name(i) ?? ".notdef", false);
        }

        return new PsArray(items);
    }

    /// <summary>El carácter de un nombre de glifo (<c>Aacute</c>, <c>uni03B1</c>...), o <c>null</c> si no se conoce.</summary>
    public static char? Character(string name)
    {
        if (Names.TryGetValue(name, out var c))
        {
            return c;
        }

        if ((name.StartsWith("uni", StringComparison.Ordinal) && name.Length == 7 || name.StartsWith('u') && name.Length is 5 or 6)
            && int.TryParse(name.AsSpan(name[1] == 'n' ? 3 : 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) && code < 0x10000)
        {
            return (char)code;
        }

        return null;
    }

    private static FrozenDictionary<string, char> BuildNames()
    {
        var names = new Dictionary<string, char>(StringComparer.Ordinal);
        for (var i = 0; i < Ascii.Length; i++)
        {
            names[Ascii[i]] = (char)(0x20 + i);
        }

        for (var i = 0; i < Latin1.Length; i++)
        {
            names[Latin1[i]] = (char)(0xA1 + i);
        }

        foreach (var (name, c) in new (string, char)[]
        {
            ("quoteright", '’'), ("quoteleft", '‘'), ("hyphen", '-'), ("minus", '−'), ("fraction", '⁄'), ("florin", 'ƒ'), ("quotesingle", '\''),
            ("quotedblleft", '“'), ("quotedblright", '”'), ("guilsinglleft", '‹'), ("guilsinglright", '›'), ("fi", 'ﬁ'), ("fl", 'ﬂ'), ("endash", '–'),
            ("emdash", '—'), ("dagger", '†'), ("daggerdbl", '‡'), ("bullet", '•'), ("quotesinglbase", '‚'), ("quotedblbase", '„'), ("ellipsis", '…'),
            ("perthousand", '‰'), ("grave", '`'), ("circumflex", 'ˆ'), ("tilde", '˜'), ("breve", '˘'), ("dotaccent", '˙'), ("ring", '˚'),
            ("hungarumlaut", '˝'), ("ogonek", '˛'), ("caron", 'ˇ'), ("Lslash", 'Ł'), ("lslash", 'ł'), ("OE", 'Œ'), ("oe", 'œ'), ("dotlessi", 'ı'),
            ("Euro", '€'), ("trademark", '™'), ("Scaron", 'Š'), ("scaron", 'š'), ("Zcaron", 'Ž'), ("zcaron", 'ž'), ("Ydieresis", 'Ÿ'),
            ("alpha", 'α'), ("beta", 'β'), ("gamma", 'γ'), ("delta", 'δ'), ("epsilon", 'ε'), ("zeta", 'ζ'), ("eta", 'η'), ("theta", 'θ'),
            ("iota", 'ι'), ("kappa", 'κ'), ("lambda", 'λ'), ("mu", 'μ'), ("nu", 'ν'), ("xi", 'ξ'), ("omicron", 'ο'), ("pi", 'π'), ("rho", 'ρ'),
            ("sigma", 'σ'), ("tau", 'τ'), ("upsilon", 'υ'), ("phi", 'φ'), ("chi", 'χ'), ("psi", 'ψ'), ("omega", 'ω'), ("Gamma", 'Γ'), ("Delta", 'Δ'),
            ("Theta", 'Θ'), ("Lambda", 'Λ'), ("Xi", 'Ξ'), ("Pi", 'Π'), ("Sigma", 'Σ'), ("Upsilon", 'Υ'), ("Phi", 'Φ'), ("Psi", 'Ψ'), ("Omega", 'Ω'),
            ("infinity", '∞'), ("plusminus", '±'), ("lessequal", '≤'), ("greaterequal", '≥'), ("notequal", '≠'), ("approxequal", '≈'),
            ("arrowright", '→'), ("arrowleft", '←'), ("arrowup", '↑'), ("arrowdown", '↓'), ("partialdiff", '∂'), ("radical", '√'), ("summation", '∑'),
            ("product", '∏'), ("integral", '∫'), ("degree", '°'), ("multiply", '×'), ("divide", '÷'), ("periodcentered", '·'),
        })
        {
            names[name] = c;
        }

        return names.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>El tipo de letra del sistema que sustituye a una fuente de PostScript por su nombre.</summary>
    public static Typeface Typeface(string name)
    {
        var lower = name.ToLowerInvariant();
        var family = lower switch
        {
            _ when lower.Contains("symbol", StringComparison.Ordinal) || lower.StartsWith("cmsy", StringComparison.Ordinal) || lower.StartsWith("cmmi", StringComparison.Ordinal) => Math,
            _ when lower.Contains("courier", StringComparison.Ordinal) || lower.Contains("mono", StringComparison.Ordinal) || lower.StartsWith("cmtt", StringComparison.Ordinal) => Mono,
            _ when lower.Contains("times", StringComparison.Ordinal) || lower.Contains("roman", StringComparison.Ordinal) || lower.Contains("serif", StringComparison.Ordinal)
                || lower.Contains("palatino", StringComparison.Ordinal) || lower.Contains("bookman", StringComparison.Ordinal) || lower.Contains("century", StringComparison.Ordinal)
                || lower.Contains("garamond", StringComparison.Ordinal) || lower.StartsWith("cm", StringComparison.Ordinal) => Serif,
            _ => Sans,
        };
        var bold = lower.Contains("bold", StringComparison.Ordinal) || lower.Contains("black", StringComparison.Ordinal) || lower.Contains("heavy", StringComparison.Ordinal)
            || lower.StartsWith("cmb", StringComparison.Ordinal);
        var italic = lower.Contains("italic", StringComparison.Ordinal) || lower.Contains("oblique", StringComparison.Ordinal) || lower.StartsWith("cmti", StringComparison.Ordinal)
            || lower.StartsWith("cmmi", StringComparison.Ordinal);
        return new Typeface(OfficeFonts.Family(family), italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);
    }

    public static bool IsSymbol(string name) => name.Contains("Symbol", StringComparison.OrdinalIgnoreCase);
}
