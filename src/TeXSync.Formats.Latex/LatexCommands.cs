using System.Collections.Frozen;

namespace TeXSync.Formats.Latex;

/// <summary>Lo que el lector sabe de las órdenes de LaTeX, como datos: admitir una orden es añadir una entrada.</summary>
internal static class LatexCommands
{
    public static readonly string[] Headings = ["section", "subsection", "subsubsection", "paragraph", "subparagraph"];

    public static readonly string[] BookHeadings = ["chapter", "section", "subsection", "subsubsection", "paragraph"];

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

    /// <summary>
    /// Órdenes que no se ven en la página, con sus argumentos: <c>*</c> asterisco, <c>o</c> opcional entre corchetes,
    /// <c>p</c> entre paréntesis, <c>a</c> entre <c>&lt;</c> y <c>&gt;</c> (las capas de beamer), <c>m</c> obligatorio, <c>f</c> un nombre de archivo, <c>d</c> una medida de TeX (<c>\vskip 3pt plus 1pt</c>).
    /// </summary>
    public static readonly FrozenDictionary<string, string> Invisible = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["label"] = "om", ["index"] = "om", ["glossary"] = "m", ["nocite"] = "m", ["vspace"] = "*m", ["hspace"] = "*m", ["phantom"] = "m", ["hphantom"] = "m", ["vphantom"] = "m",
        ["vskip"] = "d", ["hskip"] = "d", ["kern"] = "d", ["hfill"] = "", ["hfil"] = "", ["vfill"] = "", ["vfil"] = "", ["dotfill"] = "", ["hrulefill"] = "",
        ["smallskip"] = "", ["medskip"] = "", ["bigskip"] = "", ["noindent"] = "", ["indent"] = "", ["centering"] = "", ["raggedright"] = "", ["raggedleft"] = "", ["justifying"] = "",
        ["setlength"] = "mm", ["addtolength"] = "mm", ["setcounter"] = "mm", ["addtocounter"] = "mm", ["stepcounter"] = "m", ["refstepcounter"] = "m",
        ["pagestyle"] = "m", ["thispagestyle"] = "m", ["pagenumbering"] = "m", ["bibliographystyle"] = "m", ["selectlanguage"] = "m",
        ["addcontentsline"] = "mmm", ["markboth"] = "mm", ["markright"] = "m", ["hypersetup"] = "m", ["captionsetup"] = "om", ["graphicspath"] = "m", ["pdfbookmark"] = "omm",
        ["appendix"] = "", ["frontmatter"] = "", ["mainmatter"] = "", ["backmatter"] = "", ["FloatBarrier"] = "", ["allowbreak"] = "", ["nopagebreak"] = "o", ["nolinebreak"] = "o",
        ["enlargethispage"] = "*m", ["linespread"] = "m", ["onehalfspacing"] = "", ["doublespacing"] = "", ["singlespacing"] = "", ["balance"] = "", ["onecolumn"] = "", ["twocolumn"] = "",
        ["title"] = "om", ["author"] = "om", ["affiliation"] = "om", ["affil"] = "om", ["address"] = "om", ["date"] = "m", ["usepackage"] = "om", ["makeatletter"] = "", ["makeatother"] = "",
        ["definecolor"] = "mmm", ["colorlet"] = "mm", ["geometry"] = "m", ["theoremstyle"] = "m", ["newtheorem"] = "*momo", ["DeclareMathOperator"] = "*mm", ["newlength"] = "m", ["newcounter"] = "mo",
        ["newcommand"] = "*moom", ["renewcommand"] = "*moom", ["providecommand"] = "*moom", ["DeclareRobustCommand"] = "*moom", ["newenvironment"] = "*moomm", ["renewenvironment"] = "*moomm",
        ["clearpage"] = "", ["cleardoublepage"] = "", ["newpage"] = "", ["pagebreak"] = "o", ["nobibliography"] = "m", ["boldmath"] = "", ["unboldmath"] = "",
        ["fancyhead"] = "om", ["fancyfoot"] = "om", ["fancyhf"] = "om", ["lhead"] = "om", ["chead"] = "om", ["rhead"] = "om", ["lfoot"] = "om", ["cfoot"] = "om", ["rfoot"] = "om",
        ["newgeometry"] = "m", ["restoregeometry"] = "", ["fancypagestyle"] = "mom", ["setstretch"] = "m", ["AddToHookNext"] = "mm", ["columnsep"] = "d", ["columnseprule"] = "d",
        ["newpapersize"] = "mm", ["nextpagestyle"] = "mm", ["cleartoevenpage"] = "", ["sectionpage"] = "m", ["pagealign"] = "m", // Las que define TeXSync al exportar.
        ["newblock"] = "", ["penalty"] = "d", ["BibitemOpen"] = "", ["BibitemShut"] = "m",
        ["looseness"] = "d", ["parskip"] = "d", ["parindent"] = "d", ["leftskip"] = "d", ["rightskip"] = "d", ["hangindent"] = "d", ["hangpara"] = "mm", ["baselineskip"] = "d", ["tabcolsep"] = "d", ["hbadness"] = "d", ["rowcolors"] = "*ommm", ["extrarowheight"] = "d", ["arrayrulecolor"] = "om", ["newcolumntype"] = "mom", ["setlist"] = "*om", ["titleformat"] = "*mommmo", ["titlespacing"] = "*mmmmo",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Órdenes que empiezan algo fuera del párrafo: si aparecen dentro de uno, lo terminan.</summary>
    public static readonly FrozenSet<string> EndParagraph = new[]
    {
        "par", "endgraf", "item", "bibitem", "end", "maketitle", "caption", "captionof", "newpage", "clearpage", "cleardoublepage", "tableofcontents", "listoffigures", "listoftables", "starttoc",
        "bibliography", "printbibliography", "input", "include", "appendix", "smallskip", "medskip", "bigskip", "vfill", "part", "chapter", "section", "subsection",
        "subsubsection", "paragraph", "subparagraph", "hrule", "newgeometry", "restoregeometry", "newpapersize", "nextpagestyle", "pagealign", "cleartoevenpage", "onecolumn", "twocolumn",
        "frontmatter", "mainmatter", "backmatter",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Bloques que LaTeX genera o trae de otro archivo: se conservan y se ve su orden.</summary>
    public static readonly FrozenDictionary<string, string> Generated = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["tableofcontents"] = "", ["listoffigures"] = "", ["listoftables"] = "", ["starttoc"] = "m", ["printindex"] = "o", ["bibliography"] = "m", ["printbibliography"] = "o", ["input"] = "f", ["include"] = "m",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Entornos con párrafos normales dentro: la firma de sus argumentos.</summary>
    public static readonly FrozenDictionary<string, string> Transparent = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["center"] = "", ["flushleft"] = "", ["flushright"] = "", ["quote"] = "", ["quotation"] = "", ["verse"] = "", ["abstract"] = "", ["figure"] = "o", ["figure*"] = "o", ["table"] = "o", ["table*"] = "o",
        ["sidewaysfigure"] = "o", ["sidewaystable"] = "o", ["wrapfigure"] = "omom", ["wraptable"] = "omom", ["subfigure"] = "om", ["subtable"] = "om", ["minipage"] = "ooom", ["multicols"] = "m", ["multicols*"] = "m",
        ["titlepage"] = "", ["frontmatter"] = "", ["sloppypar"] = "", ["samepage"] = "", ["adjustwidth"] = "mm", ["adjustwidth*"] = "mm", ["addmargin"] = "om", ["addmargin*"] = "om", ["hangparas"] = "mm", ["landscape"] = "", ["spacing"] = "m", ["proof"] = "o", ["acks"] = "", ["keywords"] = "", ["document"] = "",
        ["threeparttable"] = "o", ["subequations"] = "", ["singlespace"] = "", ["onehalfspace"] = "", ["doublespace"] = "", ["tablenotes"] = "o",
        ["tiny"] = "", ["scriptsize"] = "", ["footnotesize"] = "", ["small"] = "", ["large"] = "", ["Large"] = "", ["LARGE"] = "", ["huge"] = "", ["Huge"] = "", ["em"] = "", ["it"] = "", ["bf"] = "", ["bfseries"] = "", ["itshape"] = "",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static readonly FrozenSet<string> Floats =
        new[] { "figure", "figure*", "table", "table*", "sidewaysfigure", "sidewaystable", "wrapfigure", "wraptable" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Entornos de fórmulas de bloque y, si alinean, el que hace lo mismo dentro de una fórmula.</summary>
    public static readonly FrozenDictionary<string, string?> Formulas = new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["equation"] = null, ["equation*"] = null, ["displaymath"] = null, ["math"] = null, ["dmath"] = null, ["dmath*"] = null,
        ["align"] = "aligned", ["align*"] = "aligned", ["flalign"] = "aligned", ["flalign*"] = "aligned", ["alignat"] = "aligned", ["alignat*"] = "aligned",
        ["gather"] = "gathered", ["gather*"] = "gathered", ["multline"] = "gathered", ["multline*"] = "gathered", ["eqnarray"] = "array", ["eqnarray*"] = "array",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Entornos de tabla y la firma de sus argumentos antes de las columnas.</summary>
    public static readonly FrozenDictionary<string, string> Tables = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["tabular"] = "o", ["tabular*"] = "mo", ["tabularx"] = "mo", ["tabulary"] = "m", ["longtable"] = "o", ["supertabular"] = "o",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Entornos que son un dibujo: solo LaTeX sabe cómo queda (<see cref="LatexDrawings"/>).</summary>
    public static readonly FrozenSet<string> DrawingEnvironments = new[]
    {
        "tikzpicture", "pgfpicture", "circuitikz", "forest", "tikzcd", "quantikz", "ganttchart", "sankeydiagram", "tikztimingtable", "picture", "dependency", "neuralnetwork", "scheme",
        "venndiagram2sets", "venndiagram3sets", "bytefield", "chronology", "musicpicture", "timingdiagram", "sequencediagram", "overpic",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Órdenes que son un dibujo.</summary>
    public static readonly FrozenSet<string> DrawingCommands = new[]
    {
        "tikz", "chemfig", "smartdiagram", "qrcode", "wheelchart", "includestandalone", "schemestart", "pgfuseplot", "pgfplotstabletypeset", "begintikzpicture", "psvectorian", "ydiagram", "young", "Qcircuit",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Órdenes que cambian el tamaño o el sitio de lo que llevan dentro: si es un dibujo, son parte de él.</summary>
    public static readonly FrozenSet<string> DrawingBoxes =
        new[] { "resizebox", "scalebox", "rotatebox", "reflectbox", "adjustbox", "maxsizebox", "clipbox", "trimbox", "fbox", "frame", "makebox", "framebox", "raisebox", "centerline", "subcaptionbox" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Entornos de texto literal: dentro no hay órdenes.</summary>
    public static readonly FrozenSet<string> Verbatim =
        new[] { "verbatim", "verbatim*", "Verbatim", "lstlisting", "minted", "comment", "filecontents", "filecontents*", "alltt" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Órdenes con un argumento de texto que se edita y, si acaso, cambia su formato.</summary>
    public static readonly FrozenSet<string> TextArguments = new[]
    {
        "textbf", "textit", "textsl", "emph", "underline", "uline", "texttt", "textrm", "textsf", "textsc", "textnormal", "textup", "textmd", "text", "mbox", "textcolor", "href", "hyperref", "hyperlink", "hypertarget",
        "sout", "st", "xout", "uuline", "uwave", "dotuline", "dashuline", "MakeUppercase", "textsuperscript", "textsubscript", "colorbox", "hl",
        "raisebox", "makebox", "framebox", "fbox", "hbox", "parbox", "centerline", "rlap", "llap", "smash", "makecell", "shortstack", "thead", "resizebox", "scalebox", "rotatebox", "reflectbox", "adjustbox", "fcolorbox",
        "bibinfo", "bibfield", "bibnamefont", "bibfnamefont", "citenamefont", "natexlab", // Lo que ponen BibTeX y las revistas en una bibliografía.
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Argumentos que van delante del texto en las órdenes de <see cref="TextArguments"/>, como en <see cref="Invisible"/>.</summary>
    public static string BeforeText(string name) => name switch
    {
        "textcolor" or "colorbox" or "href" => "om",
        "hyperref" or "shortstack" => "o",
        "hyperlink" or "hypertarget" or "bibinfo" or "bibfield" or "adjustbox" => "m",
        "raisebox" => "moo",
        "makebox" or "framebox" => "oo",
        "parbox" => "ooom",
        "makecell" or "thead" => "*o",
        "resizebox" => "*mm",
        "scalebox" => "mo",
        "rotatebox" => "om",
        "fcolorbox" => "omm",
        _ => string.Empty,
    };

    /// <summary>Declaraciones de formato: valen hasta el final del grupo.</summary>
    public static readonly FrozenSet<string> Declarations = new[]
    {
        "bfseries", "bf", "itshape", "it", "em", "slshape", "sl", "ttfamily", "tt", "rmfamily", "rm", "sffamily", "sf", "scshape", "sc", "mdseries", "upshape", "normalfont",
        "tiny", "scriptsize", "footnotesize", "small", "normalsize", "large", "Large", "LARGE", "huge", "Huge", "color", "fontsize", "selectfont",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Distancia entre líneas de las clases de LaTeX a 10, 11 y 12 puntos.</summary>
    public static double BaseLine(int size) => size switch { <= 10 => 12, 11 => 13.6, _ => 14.5 };

    /// <summary>Distancia entre líneas que las clases dan a cada tamaño de letra, en puntos.</summary>
    public static double Pitch(double size) => size switch
    {
        <= 5 => 6, <= 6 => 7, <= 7 => 8, <= 8 => 9.5, <= 9 => 11, <= 10 => 12, <= 11 => 13.6, <= 12 => 14, <= 14.5 => 18, <= 17.5 => 22, <= 20.5 => 25, <= 25 => 30, _ => size * 1.2,
    };

    /// <summary>Tamaños de letra de las clases estándar a 10, 11 y 12 puntos, al medio punto que usa Word.</summary>
    public static double? FontSize(string name, int basis)
    {
        double[]? sizes = name switch
        {
            "tiny" => [5, 6, 6],
            "scriptsize" => [7, 8, 8],
            "footnotesize" => [8, 9, 10],
            "small" => [9, 10, 11],
            "large" => [12, 12, 14.5],
            "Large" => [14.5, 14.5, 17.5],
            "LARGE" => [17.5, 17.5, 20.5],
            "huge" => [20.5, 20.5, 25],
            "Huge" => [25, 25, 25],
            _ => null,
        };
        return sizes?[basis <= 10 ? 0 : basis == 11 ? 1 : 2];
    }

    public static readonly FrozenDictionary<string, string> Colors = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["black"] = "000000", ["white"] = "FFFFFF", ["red"] = "FF0000", ["green"] = "00FF00", ["blue"] = "0000FF", ["cyan"] = "00FFFF", ["magenta"] = "FF00FF", ["yellow"] = "FFFF00",
        ["gray"] = "808080", ["darkgray"] = "404040", ["lightgray"] = "BFBFBF", ["brown"] = "BF8040", ["lime"] = "BFFF00", ["olive"] = "808000", ["orange"] = "FF8000", ["pink"] = "FFBFBF",
        ["purple"] = "BF0040", ["teal"] = "008080", ["violet"] = "800080",

        // Los de dvipsnames, que se definen con tintas.
        ["GreenYellow"] = "D9FF4F", ["Yellow"] = "FFFF00", ["Goldenrod"] = "FFE629", ["Dandelion"] = "FFB529", ["Apricot"] = "FFAD7A", ["Peach"] = "FF804D", ["Melon"] = "FF8A80",
        ["YellowOrange"] = "FF9400", ["Orange"] = "FF6321", ["BurntOrange"] = "FF7D00", ["Bittersweet"] = "C20300", ["RedOrange"] = "FF3B21", ["Mahogany"] = "A60000", ["Maroon"] = "AD0000",
        ["BrickRed"] = "B80000", ["Red"] = "FF0000", ["OrangeRed"] = "FF0080", ["RubineRed"] = "FF00DE", ["WildStrawberry"] = "FF0A9C", ["Salmon"] = "FF789E", ["CarnationPink"] = "FF5EFF",
        ["Magenta"] = "FF00FF", ["VioletRed"] = "FF30FF", ["Rhodamine"] = "FF2EFF", ["Mulberry"] = "A314FA", ["RedViolet"] = "9600A8", ["Fuchsia"] = "7303EB", ["Lavender"] = "FF85FF",
        ["Thistle"] = "E069FF", ["Orchid"] = "AD5CFF", ["DarkOrchid"] = "9933CC", ["Purple"] = "8C24FF", ["Plum"] = "8000FF", ["Violet"] = "361FFF", ["RoyalPurple"] = "4019FF",
        ["BlueViolet"] = "1A0DF5", ["Periwinkle"] = "6E73FF", ["CadetBlue"] = "616EC4", ["CornflowerBlue"] = "59DEFF", ["MidnightBlue"] = "007091", ["NavyBlue"] = "0F75FF", ["RoyalBlue"] = "0080FF",
        ["Blue"] = "0000FF", ["Cerulean"] = "0FE3FF", ["Cyan"] = "00FFFF", ["ProcessBlue"] = "0AFFFF", ["SkyBlue"] = "61FFE0", ["Turquoise"] = "26FFCC", ["TealBlue"] = "1FFAA3",
        ["Aquamarine"] = "2EFFB2", ["BlueGreen"] = "26FFAB", ["Emerald"] = "00FF80", ["JungleGreen"] = "03FF7A", ["SeaGreen"] = "4FFF80", ["Green"] = "00FF00", ["ForestGreen"] = "00E000",
        ["PineGreen"] = "00BF29", ["LimeGreen"] = "80FF00", ["YellowGreen"] = "8FFF42", ["SpringGreen"] = "BDFF3D", ["OliveGreen"] = "009900", ["RawSienna"] = "8C0000", ["Sepia"] = "4D0000",
        ["Brown"] = "660000", ["Tan"] = "DB9470", ["Gray"] = "808080", ["Black"] = "000000", ["White"] = "FFFFFF",

    }.ToFrozenDictionary(StringComparer.Ordinal);
}
