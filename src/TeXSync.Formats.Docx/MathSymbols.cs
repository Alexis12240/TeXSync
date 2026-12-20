using System.Collections.Frozen;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Correspondencia entre los comandos de símbolos de LaTeX y los caracteres Unicode que Word guarda en OMML.
/// La usan el lector (carácter → comando) y el escritor (comando → carácter) de ecuaciones.
/// </summary>
internal static class MathSymbols
{
    /// <summary>Comando sin barra → carácter. Los sinónimos (<c>le</c>/<c>leq</c>) apuntan al mismo carácter.</summary>
    public static readonly FrozenDictionary<string, string> ToChar = new Dictionary<string, string>
    {
        // Griego.
        ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["epsilon"] = "ϵ", ["varepsilon"] = "ε",
        ["zeta"] = "ζ", ["eta"] = "η", ["theta"] = "θ", ["vartheta"] = "ϑ", ["iota"] = "ι", ["kappa"] = "κ",
        ["lambda"] = "λ", ["mu"] = "μ", ["nu"] = "ν", ["xi"] = "ξ", ["pi"] = "π", ["varpi"] = "ϖ", ["rho"] = "ρ",
        ["varrho"] = "ϱ", ["sigma"] = "σ", ["varsigma"] = "ς", ["tau"] = "τ", ["upsilon"] = "υ", ["phi"] = "ϕ",
        ["varphi"] = "φ", ["chi"] = "χ", ["psi"] = "ψ", ["omega"] = "ω",
        ["Gamma"] = "Γ", ["Delta"] = "Δ", ["Theta"] = "Θ", ["Lambda"] = "Λ", ["Xi"] = "Ξ", ["Pi"] = "Π",
        ["Sigma"] = "Σ", ["Upsilon"] = "Υ", ["Phi"] = "Φ", ["Psi"] = "Ψ", ["Omega"] = "Ω",

        // Operadores binarios.
        ["pm"] = "±", ["mp"] = "∓", ["times"] = "×", ["div"] = "÷", ["cdot"] = "⋅", ["ast"] = "∗", ["star"] = "⋆",
        ["circ"] = "∘", ["bullet"] = "∙", ["oplus"] = "⊕", ["ominus"] = "⊖", ["otimes"] = "⊗", ["oslash"] = "⊘",
        ["odot"] = "⊙", ["cap"] = "∩", ["cup"] = "∪", ["wedge"] = "∧", ["land"] = "∧", ["vee"] = "∨", ["lor"] = "∨",
        ["setminus"] = "∖", ["dagger"] = "†", ["ddagger"] = "‡", ["sqcup"] = "⊔", ["sqcap"] = "⊓", ["uplus"] = "⊎",

        // Relaciones.
        ["le"] = "≤", ["leq"] = "≤", ["ge"] = "≥", ["geq"] = "≥", ["ne"] = "≠", ["neq"] = "≠", ["approx"] = "≈",
        ["equiv"] = "≡", ["sim"] = "∼", ["simeq"] = "≃", ["cong"] = "≅", ["propto"] = "∝", ["ll"] = "≪", ["gg"] = "≫",
        ["prec"] = "≺", ["succ"] = "≻", ["preceq"] = "⪯", ["succeq"] = "⪰", ["asymp"] = "≍", ["doteq"] = "≐",
        ["subset"] = "⊂", ["supset"] = "⊃", ["subseteq"] = "⊆", ["supseteq"] = "⊇", ["in"] = "∈", ["notin"] = "∉",
        ["ni"] = "∋", ["perp"] = "⊥", ["parallel"] = "∥", ["mid"] = "∣", ["vdash"] = "⊢", ["dashv"] = "⊣",
        ["models"] = "⊨",

        // Flechas.
        ["to"] = "→", ["rightarrow"] = "→", ["leftarrow"] = "←", ["gets"] = "←", ["leftrightarrow"] = "↔",
        ["Rightarrow"] = "⇒", ["Leftarrow"] = "⇐", ["Leftrightarrow"] = "⇔", ["mapsto"] = "↦",
        ["longrightarrow"] = "⟶", ["longleftarrow"] = "⟵", ["longleftrightarrow"] = "⟷", ["implies"] = "⟹",
        ["impliedby"] = "⟸", ["iff"] = "⟺", ["Longrightarrow"] = "⟹", ["Longleftarrow"] = "⟸", ["Longleftrightarrow"] = "⟺",
        ["uparrow"] = "↑", ["downarrow"] = "↓", ["updownarrow"] = "↕", ["Uparrow"] = "⇑", ["Downarrow"] = "⇓",
        ["nearrow"] = "↗", ["searrow"] = "↘", ["nwarrow"] = "↖", ["swarrow"] = "↙", ["hookrightarrow"] = "↪",
        ["hookleftarrow"] = "↩", ["rightleftharpoons"] = "⇌", ["leftharpoonup"] = "↼", ["rightharpoonup"] = "⇀",

        // Varios.
        ["infty"] = "∞", ["partial"] = "∂", ["nabla"] = "∇", ["forall"] = "∀", ["exists"] = "∃", ["nexists"] = "∄",
        ["emptyset"] = "∅", ["varnothing"] = "∅", ["hbar"] = "ℏ", ["ell"] = "ℓ", ["Re"] = "ℜ", ["Im"] = "ℑ",
        ["aleph"] = "ℵ", ["wp"] = "℘", ["angle"] = "∠", ["triangle"] = "△", ["square"] = "□", ["neg"] = "¬",
        ["lnot"] = "¬", ["therefore"] = "∴", ["because"] = "∵", ["top"] = "⊤", ["ldots"] = "…", ["dots"] = "…",
        ["cdots"] = "⋯", ["vdots"] = "⋮", ["ddots"] = "⋱", ["prime"] = "′", ["degree"] = "°", ["checkmark"] = "✓",
        ["langle"] = "⟨", ["rangle"] = "⟩", ["lfloor"] = "⌊", ["rfloor"] = "⌋", ["lceil"] = "⌈", ["rceil"] = "⌉",
        ["Vert"] = "‖", ["vert"] = "|", ["clubsuit"] = "♣", ["diamondsuit"] = "♢", ["heartsuit"] = "♡",
        ["spadesuit"] = "♠", ["flat"] = "♭", ["natural"] = "♮", ["sharp"] = "♯", ["S"] = "§", ["P"] = "¶",

        // Espacios.
        ["quad"] = " ", ["qquad"] = "  ", [","] = " ", [":"] = " ", [";"] = " ",
        ["!"] = "​", [" "] = " ",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Carácter → comando preferido (el primero de cada sinónimo y los caracteres que Word usa de más).</summary>
    public static readonly FrozenDictionary<string, string> ToCommand = BuildReverse();

    /// <summary>Operadores n-arios: carácter de Word → comando, en ambos sentidos.</summary>
    public static readonly FrozenDictionary<string, string> Nary = new Dictionary<string, string>
    {
        ["∑"] = "sum", ["∏"] = "prod", ["∐"] = "coprod", ["∫"] = "int", ["∬"] = "iint", ["∭"] = "iiint",
        ["∮"] = "oint", ["∯"] = "oiint", ["∰"] = "oiiint", ["⋃"] = "bigcup", ["⋂"] = "bigcap", ["⋁"] = "bigvee",
        ["⋀"] = "bigwedge", ["⨁"] = "bigoplus", ["⨂"] = "bigotimes", ["⨀"] = "bigodot", ["⨄"] = "biguplus",
        ["⨆"] = "bigsqcup",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Acentos: carácter combinante de Word → comando.</summary>
    public static readonly FrozenDictionary<string, string> Accents = new Dictionary<string, string>
    {
        ["̂"] = "hat", ["̃"] = "tilde", ["̄"] = "bar", ["̅"] = "bar", ["̇"] = "dot",
        ["̈"] = "ddot", ["⃛"] = "dddot", ["́"] = "acute", ["̀"] = "grave", ["̆"] = "breve",
        ["̌"] = "check", ["⃗"] = "vec", ["⃖"] = "overleftarrow", ["⃡"] = "overleftrightarrow",
        ["̊"] = "mathring",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Nombres de función que LaTeX tiene como comando (<c>\sin</c>, <c>\lim</c>...).</summary>
    public static readonly FrozenSet<string> Functions = new[]
    {
        "sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "coth",
        "log", "ln", "lg", "exp", "lim", "liminf", "limsup", "max", "min", "sup", "inf", "det", "gcd", "deg",
        "dim", "arg", "ker", "hom", "Pr",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Delimitadores: carácter de Word → forma en LaTeX tras <c>\left</c> o <c>\right</c>.</summary>
    public static readonly FrozenDictionary<string, string> Delimiters = new Dictionary<string, string>
    {
        ["("] = "(", [")"] = ")", ["["] = "[", ["]"] = "]", ["{"] = "\\{", ["}"] = "\\}", ["|"] = "|", ["‖"] = "\\|",
        ["⟨"] = "\\langle", ["⟩"] = "\\rangle", ["〈"] = "\\langle", ["〉"] = "\\rangle", ["⌊"] = "\\lfloor",
        ["⌋"] = "\\rfloor", ["⌈"] = "\\lceil", ["⌉"] = "\\rceil", ["/"] = "/", ["\\"] = "\\backslash",
        ["⟦"] = "\\llbracket", ["⟧"] = "\\rrbracket", [""] = ".",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Otros nombres de los delimitadores (los de amsmath y los de las llaves), que solo se leen.</summary>
    public static readonly FrozenDictionary<string, string> DelimiterNames = new Dictionary<string, string>
    {
        ["lVert"] = "‖", ["rVert"] = "‖", ["lvert"] = "|", ["rvert"] = "|", ["vert"] = "|", ["Vert"] = "‖", ["lbrace"] = "{", ["rbrace"] = "}",
        ["lbrack"] = "[", ["rbrack"] = "]", ["lgroup"] = "(", ["rgroup"] = ")", ["ulcorner"] = "⌜", ["urcorner"] = "⌝", ["llcorner"] = "⌞", ["lrcorner"] = "⌟",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static FrozenDictionary<string, string> BuildReverse()
    {
        var reverse = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (command, character) in ToChar)
        {
            reverse.TryAdd(character, command);
        }

        // Preferencias y caracteres alternativos que también aparecen en documentos de Word.
        reverse["≤"] = "le";
        reverse["≥"] = "ge";
        reverse["≠"] = "neq";
        reverse["→"] = "rightarrow";
        reverse["←"] = "leftarrow";
        reverse["∧"] = "wedge";
        reverse["∨"] = "vee";
        reverse["∅"] = "emptyset";
        reverse["¬"] = "neg";
        reverse["…"] = "ldots";
        reverse["|"] = "vert";
        reverse["·"] = "cdot";
        reverse["•"] = "bullet";
        reverse["∣"] = "mid";
        reverse["⊥"] = "perp";
        reverse["〈"] = "langle";
        reverse["〉"] = "rangle";
        reverse["  "] = "qquad";
        reverse.Remove("|");
        return reverse.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
