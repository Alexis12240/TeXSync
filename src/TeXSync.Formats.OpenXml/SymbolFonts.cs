using System.Globalization;

namespace TeXSync.Formats.OpenXml;

/// <summary>Los caracteres de las fuentes de símbolos de Office en Unicode, que tiene cualquier fuente.</summary>
internal static class SymbolFonts
{
    /// <summary>Lo que dibuja Symbol en 21-7E, A1-EF y F1-FE.</summary>
    private const string First = "!∀#∃%&∋()∗+,−./0123456789:;<=>?≅ΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ[∴]⊥_‾αβχδεφγηιϕκλμνοπθρστυϖωξψζ{|}∼";
    private const string Middle = "ϒ′≤⁄∞ƒ♣♦♥♠↔←↑→↓°±″≥×∝∂•÷≠≡≈…⏐⎯↵ℵℑℜ℘⊗⊕∅∩∪⊃⊇⊄⊂⊆∈∉∠∇®©™∏√⋅¬∧∨⇔⇐⇑⇒⇓◊〈®©™∑⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪";
    private const string Last = "〉∫⌠⎮⌡⎞⎟⎠⎤⎥⎦⎫⎬⎭";

    /// <summary>Un símbolo insertado (<c>w:sym</c>) en Unicode; el suyo privado si no tiene o no se conoce su fuente.</summary>
    /// <param name="code">Su código en hexadecimal, con o sin el F0 de los privados.</param>
    public static string? Symbol(string? code, string? font)
    {
        if (!int.TryParse(code, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value) || value is < 0x20 or > 0xFFFD or (>= 0xD800 and <= 0xDFFF))
        {
            return null;
        }

        var place = value & 0xFF;
        return value is > 0xFF and < 0xF000 or > 0xF0FF ? ((char)value).ToString()
            : Bullet(((char)value).ToString(), font) ?? (font != "Symbol" ? null : place switch
            {
                0x20 => " ",
                >= 0x21 and <= 0x7E => First[place - 0x21].ToString(),
                >= 0xA1 and <= 0xEF => Middle[place - 0xA1].ToString(),
                >= 0xF1 and <= 0xFE => Last[place - 0xF1].ToString(),
                _ => "□", // Lo que dibuja Word donde la fuente no tiene nada.
            }) ?? ((char)value).ToString();
    }

    /// <summary>
    /// Viñetas de las fuentes de símbolos (Symbol, Wingdings), que usan caracteres privados (U+F0xx), pasadas
    /// a su carácter Unicode para dibujarlas con cualquier letra; <c>null</c> si no hace falta.
    /// </summary>
    public static string? Bullet(string text, string? font)
    {
        if (text.Length != 1 || font is null)
        {
            return null;
        }

        var c = text[0];
        var code = c >= 0xF000 ? c - 0xF000 : c;
        return font switch
        {
            "Symbol" => code switch { 0xB7 => "•", 0xA7 => "♣", 0xA8 => "♦", 0xD8 => "¬", 0x2D => "−", _ => null },
            "Wingdings" => code switch
            {
                0xA7 => "▪", 0xA8 => "◻", 0x6C => "●", 0x6E => "■", 0x71 => "❑", 0x75 => "◆", 0x76 => "❖",
                0xD8 => "➢", 0xE0 => "➢", 0xFC => "✓", 0xFB => "✗", 0x9F => "•", 0x77 => "⬥",
                _ => null,
            },
            _ => null,
        };
    }
}
