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
        ["{"] = "{", ["}"] = "}", ["#"] = "#", ["⌊"] = "lfloor", ["⌋"] = "rfloor", ["⌈"] = "lceil", ["⌉"] = "rceil", ["⟶"] = "longrightarrow", ["⟵"] = "longleftarrow", ["⟼"] = "longmapsto",
        ["⟹"] = "Longrightarrow", ["⟸"] = "Longleftarrow", ["⊙"] = "odot", ["⋮"] = "vdots", ["⋱"] = "ddots", ["∖"] = "setminus", ["≺"] = "prec", ["≻"] = "succ",
    }.ToFrozenDictionary();

    internal static readonly FrozenDictionary<string, string> Operators = new Dictionary<string, string>
    {
        ["∑"] = "sum", ["∏"] = "prod", ["∐"] = "coprod", ["∫"] = "int", ["∮"] = "oint", ["⋃"] = "bigcup", ["⋂"] = "bigcap",
    }.ToFrozenDictionary();

    /// <summary>Las órdenes de todos los signos que se conocen.</summary>
    internal static IEnumerable<string> Names => Symbols.Values.Concat(Operators.Values);

    private static readonly FrozenDictionary<char, string> Accents = new Dictionary<char, string>
    {
        ['˙'] = "dot", ['\u0307'] = "dot", ['¨'] = "ddot", ['\u0308'] = "ddot", ['ˆ'] = "hat", ['\u0302'] = "hat", ['˜'] = "tilde", ['\u0303'] = "tilde", ['¯'] = "bar", ['ˉ'] = "bar", ['\u0304'] = "bar", ['⃗'] = "vec",
    }.ToFrozenDictionary();

    internal static readonly FrozenSet<string> Functions = FrozenSet.ToFrozenSet(["sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "log", "ln", "exp", "lim", "max", "min", "sup", "inf", "det", "arg", "dim", "ker", "gcd"]);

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
    /// <param name="frames">Los recuadros que llevan un trozo dentro.</param>
    public static string? Read(IReadOnlyList<PdfGlyph> glyphs, IReadOnlyList<PdfBox> bars, IReadOnlyList<PdfBox>? frames = null)
    {
        var reader = new FormulaReader();
        var (atoms, left) = (glyphs.Select(Atom.Of).ToList(), bars.ToList());
        foreach (var frame in frames ?? [])
        {
            var inside = atoms.FindAll(a => frame.Contains(a.Middle, a.Baseline - (a.Size * 0.25)));
            var own = left.FindAll(b => frame.Touches(b));
            if (inside.Count == 0 || inside.Exists(a => a.Glyph is null))
            {
                return null;
            }

            var size = inside.Max(a => a.Size);
            var line = inside.Where(a => !a.IsBig && a.Size > size * 0.9).GroupBy(a => Math.Round(a.Baseline * 2)).MaxBy(g => g.Count())?.First().Baseline;
            if (line is not { } baseline)
            {
                return null;
            }

            left.RemoveAll(own.Contains);
            atoms = [.. atoms.Except(inside), new Atom($"\\boxed{{{reader.Line(inside, own)}}}", frame.Left, frame.Right, baseline, size)];
        }

        var latex = reader.Line(atoms, left).Trim();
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

        atoms = Matrices(atoms, bars);
        if (!_isSure)
        {
            return string.Empty;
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
            if (root is null && over.Count == 0 && under.FindAll(a => !double.IsNaN(a.Baseline) && !a.IsBig && a.Baseline - bar.Bottom < a.Size * 1.1) is { Count: > 0 } covered && covered.TrueForAll(a => Math.Abs(a.Baseline - covered[0].Baseline) < 0.5 || a.Size < covered[0].Size))
            {
                // Una raya pegada a lo que tiene debajo y sin nada encima lo cubre, como la de una media.
                var (left, right) = (covered.Min(a => a.Left), covered.Max(a => a.Right));
                if (Math.Abs(left - bar.Left) > covered[0].Size * 0.35 || Math.Abs(right - bar.Right) > covered[0].Size * 0.35)
                {
                    return Fail();
                }

                atoms = [.. atoms.Except(covered), new Atom($"\\overline{{{Line(covered, [])}}}", left, right, covered.MaxBy(a => a.Size)!.Baseline, covered.Max(a => a.Size))];
                continue;
            }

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

        atoms = Accented(Arrows(atoms));
        return _isSure ? Flat(atoms) : string.Empty;
    }

    private readonly Dictionary<double, double> _axes = [];

    /// <summary>
    /// Lee las matrices y las funciones a trozos: lo que hay tras un paréntesis grande, si va en varios renglones sin que lo una la raya
    /// de una fracción. Sus columnas son las que deja en blanco el hueco entre ellas en todos los renglones.
    /// </summary>
    private List<Atom> Matrices(List<Atom> atoms, List<PdfBox> bars)
    {
        const double apart = 0.65;
        foreach (var open in atoms.Where(a => a is { IsBig: true, Text: "[" or "(" or "{" or "|", Glyph.Ink: not null }).OrderBy(a => a.Left).ToList())
        {
            if (!atoms.Contains(open))
            {
                continue;
            }

            var ink = open.Glyph!.Value.Ink!.Value;
            var close = atoms.Where(a => a.IsBig && a.Left > open.Left && a.Text == open.Text switch { "[" => "]", "(" => ")", "{" => "}", _ => "|" } && a.Glyph!.Value.Ink is { } other
                && Math.Abs(other.Top - ink.Top) < 2 && Math.Abs(other.Bottom - ink.Bottom) < 2).MinBy(a => a.Left);
            var inside = atoms.Where(a => a != open && a != close && a.Middle > open.Middle && (close is null || a.Middle < close.Middle)).ToList();
            var size = inside.Select(a => a.Size).DefaultIfEmpty(0).Max();
            var levels = new List<double>();
            foreach (var level in inside.Where(a => a.Size > size * 0.9 && !a.IsBig).Select(a => a.Baseline).Order())
            {
                if (levels.Count == 0 || level - levels[^1] > size * 0.8)
                {
                    levels.Add(level);
                }
                else if (level - levels[^1] > size * 0.06)
                {
                    levels.Clear();
                    break; // Letras a alturas que no son renglones.
                }
            }

            if (levels.Count < 2 || (close is null && open.Text != "{"))
            {
                continue;
            }

            if (inside.Exists(a => a.IsBig) || bars.Exists(b => (b.Left + b.Right) / 2 is var x && x > open.Right && (close is null || x < close.Left) && b.Top > ink.Top && b.Bottom < ink.Bottom))
            {
                Fail(); // Con fracciones o sumatorios dentro no se sabe qué renglón es cada cosa.
                return atoms;
            }

            var gaps = new List<(double Left, double Right)>();
            foreach (var atom in inside.OrderBy(a => a.Left))
            {
                if (gaps.Count > 0 && atom.Left - gaps[^1].Right < size * apart)
                {
                    gaps[^1] = (gaps[^1].Left, Math.Max(gaps[^1].Right, atom.Right));
                }
                else
                {
                    gaps.Add((atom.Left, atom.Right));
                }
            }

            var rows = levels.Select(l => string.Join(" & ", gaps.Select(g => inside.Where(a => a.Left >= g.Left && a.Right <= g.Right && levels.MinBy(o => Math.Abs(o - a.Baseline)) == l).ToList() is { Count: > 0 } cell ? Line(cell, []).Trim() : string.Empty)));
            var name = open.Text switch { "[" => "bmatrix", "(" => "pmatrix", "|" => "vmatrix", _ => close is null ? "cases" : "Bmatrix" };
            atoms = [.. atoms.Except(inside).Where(a => a != open && a != close), new Atom($"\\begin{{{name}}} {string.Join(@" \\ ", rows)} \\end{{{name}}}", open.Left, close?.Right ?? inside.Max(a => a.Right), double.NaN, size)];
            _axes[open.Left] = (ink.Top + ink.Bottom) / 2;
        }

        return atoms;
    }

    /// <summary>Junta cada flecha larga con lo que lleve escrito encima.</summary>
    private List<Atom> Arrows(List<Atom> atoms)
    {
        foreach (var arrow in atoms.Where(a => a.Text is "→" or "⟶" or "←" or "⟵" && a.Right - a.Left > a.Size * 1.5).ToList())
        {
            var over = atoms.FindAll(a => a.Size < arrow.Size * 0.85 && a.Baseline < arrow.Baseline - (arrow.Size * 0.4) && a.Left > arrow.Left - 1 && a.Right < arrow.Right + 1);
            if (over.Count > 0)
            {
                atoms = [.. atoms.Except(over).Where(a => a != arrow), arrow with { Text = $"\\x{(arrow.Text is "→" or "⟶" ? "right" : "left")}arrow{{{Line(over, [])}}}", Glyph = null }];
            }
        }

        return atoms;
    }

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
        var operators = main.FindAll(a => a.IsOperator && a.Text is not ("∫" or "∮"));
        foreach (var op in operators)
        {
            List<Atom> Near(Func<Atom, bool> isFar)
            {
                var far = small.Where(a => isFar(a) && operators.MinBy(o => Math.Abs(o.Middle - a.Middle)) == op).ToList();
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

            latex.Append(gap > 1.8 ? "\\qquad " : gap > 0.85 ? "\\quad " : gap > 0.45 || (gap > 0.15 && char.IsAsciiDigit(atom.Text[0]) && char.IsAsciiDigit(main[i - 1].Text[^1])) ? "\\; " : string.Empty);
            end = atom.Right;
            var isIntegral = atom.Text is "∫" or "∮" && atom.Glyph is not null;
            var wasOpen = open;
            if (atom.Glyph is null)
            {
                latex.Append(atom.Text);
            }
            else if (atom.Text is "⋅" or "·" && i + 2 < main.Count && main[i + 1].Text == atom.Text && main[i + 2].Text == atom.Text)
            {
                latex.Append("\\cdots ");
                end = main[i += 2].Right;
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
                    case "(" or "[" or "{" or "⌊" or "⌈":
                        latex.Append("\\left").Append(Delimiter(atom.Text));
                        open++;
                        break;
                    case ")" or "]" or "}" or "⌋" or "⌉" when open > 0:
                        latex.Append("\\right").Append(Delimiter(atom.Text));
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
                var font = atom.Glyph!.Value.Font;
                latex.Append(!font.Bold && Functions.Contains(word) ? $"\\{word} " : $"\\{(!word.All(char.IsAsciiLetter) ? "text" : font.Monospaced ? "mathtt" : font.Bold ? "mathbf" : "mathrm")}{{{word}}}");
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

    private static string Delimiter(string text) => Symbols.TryGetValue(text, out var name) ? $"\\{name} " : text;

    private static bool IsRoman(Atom atom) => atom.Glyph is { } glyph && atom.Text.Length > 0 && atom.Text.All(char.IsLetter) && (atom.Text[0] < 0x250) && !glyph.Font.Italic
        && (glyph.Font.Name.StartsWith("KaTeX_Main", StringComparison.OrdinalIgnoreCase) || !ParagraphReader.MathFont.IsMatch(glyph.Font.Name));

    /// <summary>Un signo en LaTeX, también las letras que Unicode guarda ya cursivas, negritas o huecas; <c>null</c> si no se conoce.</summary>
    public static string? LatexOf(Rune rune)
    {
        var text = rune.ToString();
        if (rune.Value is >= 0x1D400 and <= 0x1D7FF || (rune.Value is >= 0x2102 and <= 0x2134 && text.Normalize(NormalizationForm.FormKC) != text))
        {
            var plain = text.Normalize(NormalizationForm.FormKC);
            var letter = plain is [>= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9'] ? plain : Symbols.GetValueOrDefault(plain) is { } greek ? $"\\{greek} " : null;
            return letter is null ? null : rune.Value switch
            {
                >= 0x1D400 and <= 0x1D433 or >= 0x1D6A8 and <= 0x1D6E1 or >= 0x1D7CE and <= 0x1D7D7 => $"\\mathbf{{{letter.Trim()}}}",
                >= 0x1D434 and <= 0x1D467 or >= 0x1D6E2 and <= 0x1D71B or 0x210E => letter,
                >= 0x1D468 and <= 0x1D49B or >= 0x1D71C and <= 0x1D755 => $"\\boldsymbol{{{letter.Trim()}}}",
                >= 0x1D49C and <= 0x1D503 or 0x210B or 0x2110 or 0x2112 or 0x211B or 0x212C or 0x2130 or 0x2131 or 0x2133 or 0x212F or 0x210A or 0x2134 => $"\\mathcal{{{letter}}}",
                >= 0x1D504 and <= 0x1D537 or >= 0x1D56C and <= 0x1D59F or 0x212D or 0x210C or 0x2111 or 0x211C or 0x2128 => $"\\mathfrak{{{letter}}}",
                >= 0x1D538 and <= 0x1D56B or >= 0x1D7D8 and <= 0x1D7E1 or 0x2102 or 0x210D or 0x2115 or 0x2119 or 0x211A or 0x211D or 0x2124 => $"\\mathbb{{{letter}}}",
                >= 0x1D5A0 and <= 0x1D66F => $"\\mathsf{{{letter}}}",
                >= 0x1D670 and <= 0x1D6A3 or >= 0x1D7F6 => $"\\mathtt{{{letter}}}",
                _ => letter,
            };
        }

        return text switch
        {
            "−" or "–" => "-",
            "∗" => "\\ast ",
            "′" => "'",
            "″" => "''",
            "µ" => "\\mu ",
            "~" => "\\sim ",
            "&" or "$" or "_" => "\\" + text,
            "\\" => "\\backslash ",
            "‖" => "\\| ",
            "°" => "^{\\circ}",
            "\u2009" or "\u202F" => "\\,",
            " " or "\u00A0" => "\\ ",
            "\u2061" or "\u2062" or "\u2063" or "\u2064" or "\u200B" or "\u200A" => string.Empty, // Se leen, pero no se ven.
            [>= '!' and <= '~'] when !Symbols.ContainsKey(text) => text,
            [>= 'À' and <= 'ɏ'] => $"\\text{{{text}}}",
            _ => (Symbols.GetValueOrDefault(text) ?? Operators.GetValueOrDefault(text)) is { } name ? char.IsLetter(name[0]) ? $"\\{name} " : $"\\{name}" : null,
        };
    }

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
