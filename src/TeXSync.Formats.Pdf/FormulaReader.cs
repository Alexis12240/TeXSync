using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Una fórmula, reconstruida en LaTeX por el sitio y el tamaño de sus letras y rayas. Una fórmula mal leída es peor que su
/// imagen: con una sola letra o raya que no se sepa qué hace ahí, no hay fórmula.
/// </summary>
internal sealed partial class FormulaReader
{
    private static readonly FrozenDictionary<string, string> Symbols = new Dictionary<string, string>
    {
        ["α"] = "alpha", ["β"] = "beta", ["γ"] = "gamma", ["δ"] = "delta", ["ϵ"] = "epsilon", ["ε"] = "varepsilon", ["ζ"] = "zeta", ["η"] = "eta", ["θ"] = "theta", ["ϑ"] = "vartheta",
        ["ι"] = "iota", ["κ"] = "kappa", ["λ"] = "lambda", ["μ"] = "mu", ["ν"] = "nu", ["ξ"] = "xi", ["π"] = "pi", ["ϖ"] = "varpi", ["ρ"] = "rho", ["ϱ"] = "varrho", ["σ"] = "sigma", ["ς"] = "varsigma",
        ["τ"] = "tau", ["υ"] = "upsilon", ["ϕ"] = "phi", ["φ"] = "varphi", ["χ"] = "chi", ["ψ"] = "psi", ["ω"] = "omega", ["Γ"] = "Gamma", ["Δ"] = "Delta", ["Θ"] = "Theta", ["Λ"] = "Lambda",
        ["Ξ"] = "Xi", ["Π"] = "Pi", ["Σ"] = "Sigma", ["Υ"] = "Upsilon", ["Φ"] = "Phi", ["Ψ"] = "Psi", ["Ω"] = "Omega",
        ["·"] = "cdot", ["⋅"] = "cdot", ["×"] = "times", ["÷"] = "div", ["±"] = "pm", ["∓"] = "mp", ["≤"] = "leq", ["≥"] = "geq", ["≪"] = "ll", ["≫"] = "gg", ["≠"] = "neq", ["≈"] = "approx",
        ["≡"] = "equiv", ["∼"] = "sim", ["≃"] = "simeq", ["≅"] = "cong", ["∝"] = "propto", ["∞"] = "infty", ["∂"] = "partial", ["∇"] = "nabla", ["→"] = "to", ["←"] = "leftarrow", ["↔"] = "leftrightarrow",
        ["⇒"] = "Rightarrow", ["⇐"] = "Leftarrow", ["⇔"] = "Leftrightarrow", ["↦"] = "mapsto", ["∈"] = "in", ["∉"] = "notin", ["⊂"] = "subset", ["⊆"] = "subseteq", ["⊃"] = "supset", ["⊇"] = "supseteq",
        ["∪"] = "cup", ["∩"] = "cap", ["∧"] = "wedge", ["∨"] = "vee", ["¬"] = "neg", ["∀"] = "forall", ["∃"] = "exists", ["∅"] = "emptyset", ["…"] = "ldots", ["⋯"] = "cdots", ["∘"] = "circ", ["◦"] = "circ",
        ["′"] = "prime", ["∥"] = "parallel", ["⊥"] = "perp", ["⟨"] = "langle", ["⟩"] = "rangle", ["⊗"] = "otimes", ["⊕"] = "oplus", ["ℓ"] = "ell", ["ℏ"] = "hbar", ["†"] = "dagger", ["∗"] = "ast", ["%"] = "%",
        ["{"] = "{", ["}"] = "}",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, string> Operators = new Dictionary<string, string>
    {
        ["∑"] = "sum", ["∏"] = "prod", ["∐"] = "coprod", ["∫"] = "int", ["∮"] = "oint", ["⋃"] = "bigcup", ["⋂"] = "bigcap",
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<char, string> Accents = new Dictionary<char, string>
    {
        ['˙'] = "dot", ['\u0307'] = "dot", ['¨'] = "ddot", ['\u0308'] = "ddot", ['ˆ'] = "hat", ['\u0302'] = "hat", ['˜'] = "tilde", ['\u0303'] = "tilde", ['¯'] = "bar", ['ˉ'] = "bar", ['\u0304'] = "bar", ['⃗'] = "vec",
    }.ToFrozenDictionary();

    private static readonly FrozenSet<string> Functions = FrozenSet.ToFrozenSet(["sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "log", "ln", "exp", "lim", "max", "min", "sup", "inf", "det", "arg", "dim", "ker", "gcd"]);

    [GeneratedRegex("CMEX|MathExtension|Size[1-4]", RegexOptions.IgnoreCase)]
    internal static partial Regex Extension { get; }

    [GeneratedRegex("^(CMMI|LMMathItalic|KaTeX_Math)", RegexOptions.IgnoreCase)]
    private static partial Regex Italic { get; }

    private bool _isSure = true;

    private FormulaReader()
    {
    }

    /// <summary>La fórmula en LaTeX; <c>null</c> si no se lee con seguridad.</summary>
    /// <param name="bars">Las rayas horizontales que hay en su sitio: de fracciones y raíces.</param>
    public static string? Read(IReadOnlyList<PdfGlyph> glyphs, IReadOnlyList<PdfBox> bars)
    {
        var reader = new FormulaReader();
        var latex = reader.Line([.. glyphs.Select(Atom.Of)], [.. bars]).Trim();
        return reader._isSure && latex.Length > 0 ? latex : null;
    }

    /// <summary>Un trozo de la fórmula: una letra o algo ya leído.</summary>
    private sealed record Atom(string Text, double Left, double Right, double Baseline, double Size)
    {
        /// <summary>La letra del PDF; <c>null</c> en lo ya leído, cuyo <see cref="Text"/> es LaTeX.</summary>
        public PdfGlyph? Glyph { get; init; }

        public double Middle => (Left + Right) / 2;

        public bool IsOperator => Glyph is not null && Operators.ContainsKey(Text);

        public bool IsBig => Glyph is { } glyph && Extension.IsMatch(glyph.Font.Name);

        public static Atom Of(PdfGlyph glyph)
        {
            // Un selector de variante (el del sumatorio grande) no cambia qué símbolo es.
            var text = string.Concat(glyph.Text.Where(c => c is not (>= '\uFE00' and <= '\uFE0F')));
            return new Atom(text, glyph.Left, glyph.Right, glyph.Baseline, glyph.Size) { Glyph = glyph };
        }
    }

    private string Fail()
    {
        _isSure = false;
        return string.Empty;
    }

    private string Line(List<Atom> atoms, List<PdfBox> bars)
    {
        if (atoms.Count == 0 || !_isSure)
        {
            return Fail();
        }

        // La raya más ancha es la de fuera: lo de encima y lo de debajo son una fracción; con una raíz pegada, su radicando.
        var ordered = bars.OrderByDescending(b => b.Width).ToList();
        while (ordered.Count > 0)
        {
            var bar = ordered[0];
            ordered.RemoveAt(0);
            bool IsIn(double x) => x > bar.Left - 1 && x < bar.Right + 1;
            var root = atoms.Find(a => a.Text == "√" && Math.Abs(a.Right - bar.Left) < 1.5);
            var inside = atoms.Where(a => IsIn(a.Middle) && a != root).ToList();
            var over = inside.Where(a => a.Baseline < bar.Top + 0.5 && !(a.IsBig && a.Baseline > bar.Top - 1)).ToList();
            var under = inside.Except(over).ToList();
            var (barsOver, barsUnder) = (ordered.Where(b => IsIn((b.Left + b.Right) / 2) && b.Top < bar.Top).ToList(), ordered.Where(b => IsIn((b.Left + b.Right) / 2) && b.Top >= bar.Top).ToList());
            if (root is not null ? over.Count > 0 || barsOver.Count > 0 || atoms.Exists(a => a != root && a.Middle > root.Left && a.Middle < root.Right) : over.Count == 0)
            {
                return Fail();
            }

            if (under.Count == 0)
            {
                return Fail();
            }

            ordered.RemoveAll(b => barsOver.Contains(b) || barsUnder.Contains(b));
            var below = Line(under, barsUnder);
            atoms = [.. atoms.Except(inside).Where(a => a != root)];
            var size = inside.Max(a => a.Size);
            if (root is not null)
            {
                var main = under.Where(a => a.Size > size * 0.95 && !a.IsBig).Select(a => a.Baseline).DefaultIfEmpty(double.NaN).First();
                if (double.IsNaN(main))
                {
                    return Fail();
                }

                atoms.Add(new Atom($"\\sqrt{{{below}}}", root.Left, bar.Right, main, size));
            }
            else
            {
                // La raya va en el eje, a un cuarto de letra sobre la línea base.
                atoms.Add(new Atom($"\\frac{{{Line(over, barsOver)}}}{{{below}}}", bar.Left, bar.Right, double.NaN, size) { Glyph = null });
                _axes[bar.Left] = (bar.Top + bar.Bottom) / 2;
            }
        }

        atoms = Accented(atoms);
        return _isSure ? Flat(atoms) : string.Empty;
    }

    private readonly Dictionary<double, double> _axes = [];

    /// <summary>Junta cada acento con la letra que tiene debajo.</summary>
    private List<Atom> Accented(List<Atom> atoms)
    {
        foreach (var accent in atoms.Where(a => a.Glyph is not null && a.Text.Length == 1 && Accents.ContainsKey(a.Text[0])).ToList())
        {
            var bases = atoms.Where(a => a != accent && a.Glyph is not null && Math.Abs(a.Size - accent.Size) < 0.5 && a.Text.Length == 1 && char.IsLetter(a.Text[0])
                && accent.Middle > a.Left && accent.Middle < a.Right + (a.Size * 0.15) && Math.Abs(a.Baseline - accent.Baseline) < a.Size * 0.6).ToList();
            if (bases is not [var letter])
            {
                Fail();
                return atoms;
            }

            atoms = [.. atoms.Where(a => a != accent && a != letter), letter with { Text = $"\\{Accents[accent.Text[0]]}{{{Symbol(letter)}}}", Glyph = null }];
        }

        return atoms;
    }

    /// <summary>Un renglón sin fracciones: letras en su línea base, con sus índices, exponentes y límites.</summary>
    private string Flat(List<Atom> atoms)
    {
        var plain = atoms.Where(a => !a.IsBig && !double.IsNaN(a.Baseline)).ToList();
        var size = atoms.Where(a => !a.IsBig).Select(a => a.Size).DefaultIfEmpty(atoms.Max(a => a.Size)).Max();
        var axis = atoms.Where(a => double.IsNaN(a.Baseline)).Select(a => _axes[a.Left] + (a.Size * 0.25)).ToList();
        var full = plain.Where(a => a.Size > size * 0.9).ToList();
        if (full.Count == 0 && axis.Count == 0)
        {
            return Fail(); // Un sumatorio solo: no hay con qué comparar sus límites.
        }

        var line = full.Count > 0 ? full.GroupBy(a => Math.Round(a.Baseline * 2)).MaxBy(g => g.Count())!.First().Baseline : axis[0];
        if (full.Exists(a => Math.Abs(a.Baseline - line) > size * 0.06) || axis.Exists(a => Math.Abs(a - line) > size * 0.12))
        {
            return Fail(); // Varios renglones, o algo a una altura que no se explica.
        }

        var main = atoms.Where(a => a.IsBig || double.IsNaN(a.Baseline) || a.Size > size * 0.9).OrderBy(a => a.Left).ToList();
        var small = atoms.Except(main).OrderBy(a => a.Left).ToList();
        if (small.Exists(a => a.Size > size * 0.85 || a.Size < size * 0.45))
        {
            return Fail();
        }

        // Los límites de un sumatorio van encima y debajo, más lejos que un índice.
        var limits = new Dictionary<Atom, (List<Atom> Under, List<Atom> Over)>();
        foreach (var op in main.Where(a => a.IsOperator && a.Text is not ("∫" or "∮")))
        {
            List<Atom> Near(Func<Atom, bool> isFar)
            {
                var far = small.Where(isFar).ToList();
                var found = far.Where(a => a.Right > op.Left && a.Left < op.Right).ToList();
                for (var before = -1; found.Count > 0 && before != found.Count;)
                {
                    before = found.Count;
                    found = far.Where(a => a.Right > found.Min(f => f.Left) - (a.Size * 0.4) && a.Left < found.Max(f => f.Right) + (a.Size * 0.4)).ToList();
                }

                return found;
            }

            var (under, over) = (Near(a => a.Baseline > line + (size * 0.65)), Near(a => a.Baseline < line - (size * 0.85)));
            foreach (var part in new[] { under, over })
            {
                if (part.Count > 0 && Math.Abs(((part.Min(a => a.Left) + part.Max(a => a.Right)) / 2) - op.Middle) > size * 0.35)
                {
                    return Fail();
                }

                small.RemoveAll(part.Contains);
            }

            limits[op] = (under, over);
        }

        var latex = new StringBuilder();
        var open = 0;
        var end = double.NaN;
        for (var i = 0; i < main.Count && _isSure; i++)
        {
            var atom = main[i];
            var gap = double.IsNaN(end) ? 0 : (atom.Left - end) / size;
            if (gap < -0.5)
            {
                return Fail();
            }

            latex.Append(gap > 1.8 ? "\\qquad " : gap > 0.85 ? "\\quad " : gap > 0.45 ? "\\; " : string.Empty);
            end = atom.Right;
            var isIntegral = atom.Text is "∫" or "∮" && atom.Glyph is not null;
            var wasOpen = open;
            if (atom.Glyph is null)
            {
                latex.Append(atom.Text);
            }
            else if (atom.IsOperator)
            {
                latex.Append('\\').Append(Operators[atom.Text]);
                if (limits.TryGetValue(atom, out var own))
                {
                    Script('_', own.Under);
                    Script('^', own.Over);
                    foreach (var part in own.Under.Concat(own.Over))
                    {
                        end = Math.Max(end, part.Right);
                    }
                }

                latex.Append(' ');
            }
            else if (atom.IsBig)
            {
                // Los paréntesis grandes crecen con lo que encierran; los hechos de trozos son de una matriz.
                switch (atom.Text)
                {
                    case "(" or "[":
                        latex.Append("\\left").Append(atom.Text);
                        open++;
                        break;
                    case ")" or "]" when open > 0:
                        latex.Append("\\right").Append(atom.Text);
                        open--;
                        break;
                    default:
                        return Fail();
                }
            }
            else if (IsRoman(atom))
            {
                // Una palabra: una función, una unidad o texto.
                var from = i;
                while (i + 1 < main.Count && IsRoman(main[i + 1]) && main[i + 1].Left - main[i].Right < size * 0.12 && !small.Exists(s => s.Left > main[i].Left && s.Right < main[i + 1].Right + 0.1))
                {
                    i++;
                }

                var word = string.Concat(main[from..(i + 1)].Select(a => a.Text));
                var isBold = atom.Glyph!.Value.Font.Bold;
                latex.Append(!isBold && Functions.Contains(word) ? $"\\{word} " : $"\\{(isBold ? "mathbf" : "mathrm")}{{{word}}}");
                atom = main[i];
                end = atom.Right;
            }
            else
            {
                latex.Append(Symbol(atom));
            }

            // Lo pequeño hasta la letra siguiente son su índice y su exponente.
            var next = i + 1 < main.Count ? main[i + 1].Left : double.MaxValue;
            var scripts = small.Where(a => a.Middle > atom.Middle && a.Middle < next).ToList();
            if (scripts.Count == 0)
            {
                continue;
            }

            small.RemoveAll(scripts.Contains);
            if (open > wasOpen)
            {
                return Fail(); // Nada lleva índice al abrir un paréntesis.
            }

            // El tamaño mayor es el de los índices; el que tengan ellos a su vez va con el más cercano.
            var script = scripts.Max(a => a.Size);
            if (script < size * 0.6)
            {
                return Fail();
            }

            var lows = scripts.Where(a => a.Baseline > line).ToList();
            var highs = scripts.Except(lows).ToList();
            var reach = isIntegral || atom.IsBig || atom.Glyph is null ? 1.6 : 0.6;
            foreach (var group in new[] { lows, highs })
            {
                if (group.Count > 0 && (Math.Abs(group.Max(a => a.Size) - script) > 0.3 || group.Exists(a => Math.Abs(a.Baseline - line) > size * reach || Math.Abs(a.Baseline - line) < size * 0.08)))
                {
                    return Fail();
                }
            }

            Script('_', lows);
            Script('^', highs);
            end = scripts.Max(a => a.Right);
        }

        return _isSure && small.Count == 0 && open == 0 ? latex.ToString() : Fail();

        void Script(char mark, List<Atom> group)
        {
            if (group.Count > 0)
            {
                latex.Append(mark).Append('{').Append(Line(group, []).Trim()).Append('}');
            }
        }
    }

    private static bool IsRoman(Atom atom) => atom.Glyph is { } glyph && atom.Text.Length > 0 && atom.Text.All(char.IsAsciiLetter) && !glyph.Font.Italic
        && (glyph.Font.Name.StartsWith("KaTeX_Main", StringComparison.OrdinalIgnoreCase) || !ParagraphReader.MathFont.IsMatch(glyph.Font.Name));

    /// <summary>Un símbolo en LaTeX.</summary>
    private string Symbol(Atom atom)
    {
        if (atom.Glyph is not { } glyph || atom.Text.Length == 0)
        {
            return Fail();
        }

        // 𝐸 es una E cursiva; las de otras clases (𝐄, 𝔼) sí dicen algo más.
        var text = atom.Text;
        if (Rune.TryGetRuneAt(text, 0, out var rune) && rune.Utf16SequenceLength == text.Length && rune.Value is (>= 0x1D434 and <= 0x1D467) or (>= 0x1D6E2 and <= 0x1D71B) or 0x210E)
        {
            text = text.Normalize(NormalizationForm.FormKC);
        }

        // Un acento que la lectura de la página ya juntó con su letra.
        if (text.Normalize(NormalizationForm.FormD) is [var letter and (>= 'A' and <= 'Z' or >= 'a' and <= 'z'), var mark] && Accents.TryGetValue(mark, out var accent))
        {
            return Italic.IsMatch(glyph.Font.Name) ? $"\\{accent}{{{letter}}}" : Fail();
        }

        if (text is [>= '0' and <= '9' or '+' or '=' or '(' or ')' or '[' or ']' or '/' or '!' or ':' or ';' or '<' or '>' or '|' or ',' or '.'])
        {
            return text;
        }

        if (text is "−" or "-")
        {
            return "-";
        }

        if (text is "*")
        {
            return "\\ast ";
        }

        if (text == "µ")
        {
            text = "μ";
        }

        if (Symbols.TryGetValue(text, out var name))
        {
            return char.IsLetter(name[0]) ? $"\\{name} " : $"\\{name}";
        }

        if (text is not [>= 'A' and <= 'Z' or >= 'a' and <= 'z'])
        {
            return Fail();
        }

        var font = glyph.Font.Name.ToUpperInvariant();
        return Italic.IsMatch(glyph.Font.Name) ? glyph.Font.Bold || font.StartsWith("CMMIB", StringComparison.Ordinal) ? $"\\boldsymbol{{{text}}}" : text
            : font.StartsWith("CMSY", StringComparison.Ordinal) || font.StartsWith("LMMATHSYMBOLS", StringComparison.Ordinal) ? $"\\mathcal{{{text}}}"
            : font.StartsWith("MSBM", StringComparison.Ordinal) ? $"\\mathbb{{{text}}}"
            : font.StartsWith("EUFM", StringComparison.Ordinal) ? $"\\mathfrak{{{text}}}"
            : ParagraphReader.MathFont.IsMatch(glyph.Font.Name) ? glyph.Font.Italic || atom.Text != text ? text : Fail()
            : glyph.Font.Italic ? text : $"\\mathrm{{{text}}}";
    }
}
