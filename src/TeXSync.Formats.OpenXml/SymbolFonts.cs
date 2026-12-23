namespace TeXSync.Formats.OpenXml;

/// <summary>Las viñetas de las fuentes de símbolos de Office como caracteres de Unicode, que tiene cualquier fuente.</summary>
internal static class SymbolFonts
{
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
