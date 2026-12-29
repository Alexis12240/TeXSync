using System.Collections.Frozen;

namespace TeXSync.Model;

/// <summary>
/// Las órdenes de LaTeX que son un carácter, como datos. Están aquí porque valen lo mismo en el texto del documento y en el que
/// va dentro de una fórmula, y lo segundo también lo traducen los formatos de Office.
/// </summary>
public static class LatexText
{
    /// <summary>
    /// La fórmula sin los espacios de los extremos, que no se ven. El último de «\ » sí es suyo: sin él queda una barra suelta,
    /// que se come el <c>$</c> que cierra la fórmula.
    /// </summary>
    public static string TrimFormula(string latex)
    {
        ArgumentNullException.ThrowIfNull(latex);
        var text = latex.Trim();
        return (text.Length - text.TrimEnd('\\').Length) % 2 == 1 ? text + " " : text;
    }

    /// <summary>Órdenes que valen un texto fijo.</summary>
    public static readonly FrozenDictionary<string, string> Symbols = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["%"] = "%", ["&"] = "&", ["#"] = "#", ["$"] = "$", ["_"] = "_", ["{"] = "{", ["}"] = "}", [" "] = " ", ["\n"] = " ", ["\r"] = " ", ["\t"] = " ",
        [","] = "\u202F", ["-"] = "\u00AD", ["/"] = "", ["@"] = "", ["!"] = "", [";"] = "\u2005", [":"] = "\u2005",
        ["textbackslash"] = "\\", ["textasciicircum"] = "^", ["textasciitilde"] = "~", ["textless"] = "<", ["textgreater"] = ">",
        ["textbar"] = "|", ["textquotedbl"] = "\"", ["textquotesingle"] = "'", ["textunderscore"] = "_", ["textdollar"] = "$",
        ["textbraceleft"] = "{", ["textbraceright"] = "}", ["lbrack"] = "[", ["rbrack"] = "]", ["slash"] = "/",
        ["textendash"] = "–", ["textemdash"] = "—", ["textquoteleft"] = "‘", ["textquoteright"] = "’",
        ["textquotedblleft"] = "“", ["textquotedblright"] = "”", ["guillemotleft"] = "«", ["guillemotright"] = "»",
        ["guillemetleft"] = "«", ["guillemetright"] = "»", ["lq"] = "‘", ["rq"] = "’",
        ["ldots"] = "…", ["dots"] = "…", ["textellipsis"] = "…", ["quad"] = "\u2003", ["qquad"] = "\u2003\u2003", ["enspace"] = "\u2002",
        ["thinspace"] = "\u202F", ["nobreakspace"] = "\u00A0", ["space"] = " ", ["textvisiblespace"] = "␣",
        ["ss"] = "ß", ["SS"] = "ẞ", ["ae"] = "æ", ["AE"] = "Æ", ["oe"] = "œ", ["OE"] = "Œ", ["aa"] = "å", ["AA"] = "Å", ["o"] = "ø", ["O"] = "Ø",
        ["l"] = "ł", ["L"] = "Ł", ["i"] = "ı", ["j"] = "ȷ", ["dh"] = "ð", ["DH"] = "Ð", ["th"] = "þ", ["TH"] = "Þ", ["dj"] = "đ", ["DJ"] = "Đ",
        ["ng"] = "ŋ", ["NG"] = "Ŋ", ["S"] = "§", ["P"] = "¶", ["textsection"] = "§", ["textparagraph"] = "¶", ["dag"] = "†", ["ddag"] = "‡",
        ["textdagger"] = "†", ["textdaggerdbl"] = "‡", ["copyright"] = "©", ["textcopyright"] = "©", ["textregistered"] = "®",
        ["texttrademark"] = "™", ["pounds"] = "£", ["textsterling"] = "£", ["euro"] = "€", ["texteuro"] = "€", ["textcent"] = "¢", ["textyen"] = "¥",
        ["textdegree"] = "°", ["textbullet"] = "•", ["textperiodcentered"] = "·", ["textexclamdown"] = "¡", ["textquestiondown"] = "¿",
        ["textordfeminine"] = "ª", ["textordmasculine"] = "º", ["textpm"] = "±", ["texttimes"] = "×", ["textdiv"] = "÷", ["textmu"] = "µ",
        ["textonehalf"] = "½", ["textonequarter"] = "¼", ["textthreequarters"] = "¾", ["textperthousand"] = "‰", ["textasteriskcentered"] = "*",
        ["textrightarrow"] = "→", ["textleftarrow"] = "←", ["textuparrow"] = "↑", ["textdownarrow"] = "↓",
        ["TeX"] = "TeX", ["LaTeX"] = "LaTeX", ["LaTeXe"] = "LaTeX2ε", ["LuaLaTeX"] = "LuaLaTeX", ["XeLaTeX"] = "XeLaTeX", ["BibTeX"] = "BibTeX", ["pdfLaTeX"] = "pdfLaTeX",
        ["newline"] = "\n", ["linebreak"] = "\n", ["columnbreak"] = "\v",
        ["leavevmode"] = "", ["relax"] = "", ["unskip"] = "", ["ignorespaces"] = "", ["protect"] = "", ["xspace"] = "", ["sloppy"] = "", ["strut"] = "",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Acentos: la marca Unicode que se combina con la letra del argumento.</summary>
    public static readonly FrozenDictionary<string, char> Accents = new Dictionary<string, char>(StringComparer.Ordinal)
    {
        ["'"] = '\u0301', ["`"] = '\u0300', ["^"] = '\u0302', ["~"] = '\u0303', ["\""] = '\u0308', ["="] = '\u0304', ["."] = '\u0307',
        ["u"] = '\u0306', ["v"] = '\u030C', ["H"] = '\u030B', ["c"] = '\u0327', ["k"] = '\u0328', ["r"] = '\u030A', ["d"] = '\u0323', ["b"] = '\u0331',
    }.ToFrozenDictionary(StringComparer.Ordinal);
}
