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
        ["⟹"] = "Longrightarrow", ["⟸"] = "Longleftarrow", ["⊙"] = "odot", ["⋮"] = "vdots", ["⋱"] = "ddots", ["∖"] = "setminus", ["∣"] = "mid", ["‖"] = "|", ["~"] = "sim", ["\uE020="] = "neq", ["\u0338="] = "neq", ["≜"] = "triangleq", ["≔"] = "coloneqq", ["≺"] = "prec", ["≻"] = "succ",
    }.ToFrozenDictionary();

    internal static readonly FrozenDictionary<string, string> Operators = new Dictionary<string, string>
    {
        ["∑"] = "sum", ["∏"] = "prod", ["∐"] = "coprod", ["∫"] = "int", ["∮"] = "oint", ["∬"] = "iint", ["∭"] = "iiint", ["⋃"] = "bigcup", ["⋂"] = "bigcap",
    }.ToFrozenDictionary();

    /// <summary>Las órdenes de todos los signos que se conocen.</summary>
    internal static IEnumerable<string> Names => Symbols.Values.Concat(Operators.Values);

    private static readonly FrozenDictionary<char, string> Accents = new Dictionary<char, string>
    {
        ['˙'] = "dot", ['\u0307'] = "dot", ['¨'] = "ddot", ['\u0308'] = "ddot", ['ˆ'] = "hat", ['\u0302'] = "hat", ['˜'] = "tilde", ['\u0303'] = "tilde", ['¯'] = "bar", ['ˉ'] = "bar", ['\u0304'] = "bar", ['⃗'] = "vec", ['^'] = "hat", ['~'] = "tilde", ['ˇ'] = "check", ['˘'] = "breve", ['˚'] = "mathring", ['ˊ'] = "acute", ['´'] = "acute", ['ˋ'] = "grave", ['`'] = "grave",
    }.ToFrozenDictionary();

    internal static readonly FrozenSet<string> Functions = FrozenSet.ToFrozenSet(["sin", "cos", "tan", "cot", "sec", "csc", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "log", "ln", "exp", "lim", "max", "min", "sup", "inf", "det", "arg", "dim", "ker", "gcd"]);

    [GeneratedRegex("CMEX|MathExtension|Size[1-4]", RegexOptions.IgnoreCase)]
    internal static partial Regex Extension { get; }

    [GeneratedRegex("^(CMMI|LMMathItalic|KaTeX_Math)", RegexOptions.IgnoreCase)]
    private static partial Regex Italic { get; }

    /// <summary>Las letras de matemáticas en las que una «a» corriente es recta: las de OpenType, como Cambria Math, tienen aparte las cursivas.</summary>
    [GeneratedRegex("^(KaTeX|MathJax)_Main|^(?!LMMath|KaTeX|MathJax).*Math", RegexOptions.IgnoreCase)]
    private static partial Regex Upright { get; }

    [GeneratedRegex(@"(?<=\\mathtt\{[A-Za-z0-9]*)\}\\mathtt\{")]
    private static partial Regex Typed { get; }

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

            left.RemoveAll(own.Contains);
            var boxed = reader.Line(inside, own);
            atoms = [.. atoms.Except(inside), new Atom($"\\boxed{{{boxed.Latex.Trim()}}}", frame.Left, frame.Right, boxed.Baseline, inside.Max(a => a.Size)) { Extent = (frame.Top, frame.Bottom) }];
        }

        var latex = Typed.Replace(reader.Line(atoms, left, Layout.Alone).Latex.Trim(), string.Empty);
        return reader._isSure && latex.Length > 0 ? latex : null;
    }

    /// <summary>Dónde está lo que se lee: de eso depende cómo se escribe si tiene varios renglones.</summary>
    private enum Layout
    {
        Alone,
        Inside,
        Script,
    }

    /// <summary>Un trozo de la fórmula: una letra o algo ya leído.</summary>
    private sealed record Atom(string Text, double Left, double Right, double Baseline, double Size)
    {
        /// <summary>La letra del PDF; <c>null</c> en lo ya leído, cuyo <see cref="Text"/> es LaTeX.</summary>
        public PdfGlyph? Glyph { get; init; }

        /// <summary>De dónde a dónde llega lo ya leído.</summary>
        public (double Top, double Bottom)? Extent { get; init; }

        /// <summary>La altura de la raya de una fracción o del medio de una matriz, que no tienen línea base.</summary>
        public double? Axis { get; init; }

        /// <summary>Un operador escrito con letras que lleva sus límites debajo, como el de un máximo.</summary>
        public bool IsWord { get; init; }

        public double Middle => (Left + Right) / 2;

        public bool IsOperator => IsWord || (Glyph is not null && Operators.ContainsKey(Text));

        public bool IsIntegral => Glyph is not null && Text is "∫" or "∮" or "∬" or "∭";

        public bool IsBig => Glyph is { } glyph && (Extension.IsMatch(glyph.Font.Name) || (glyph.Ink is not null && Text != "√"));

        // Los símbolos grandes de TeX cuelgan de su línea base, y su raíz también.
        private bool Hangs => Glyph is { } glyph && glyph.Font.Name.StartsWith("KaTeX", StringComparison.OrdinalIgnoreCase) is false && (IsBig || Text == "√");

        public double Top => Extent?.Top ?? Glyph?.Ink?.Top ?? (Hangs ? Baseline : Baseline - (Size * Rise));

        public double Bottom => Extent?.Bottom ?? Glyph?.Ink?.Bottom ?? (Hangs ? Baseline + (Size * (IsIntegral ? 2.2 : 1.4)) : Baseline + (Size * Drop));

        // Lo que asoma una letra por encima y por debajo de su línea base: entre dos renglones juntos hay muy poco.
        private double Rise => Glyph is null || Text.Length != 1 ? 0.72 : "acegmnopqrsuvwxyzαγεηικμνοπρστυχωϵ·⋅,.".Contains(Text[0], StringComparison.Ordinal) ? 0.47 : "=−+-<>→∼≈".Contains(Text[0], StringComparison.Ordinal) ? 0.58 : 0.72;

        private double Drop => Glyph is null || Text.Length != 1 ? 0.22 : char.IsAsciiDigit(Text[0]) || char.IsAsciiLetterUpper(Text[0]) || "abcdehiklmnorstuvwxzαδεικνοπστυωθλ=−+-<>→∼≈".Contains(Text[0], StringComparison.Ordinal) ? 0.08 : 0.22;

        public double Center => (Top + Bottom) / 2;

        public static Atom Of(PdfGlyph glyph)
        {
            // Un selector de variante (el del sumatorio grande) no cambia qué símbolo es.
            var text = string.Concat(glyph.Text.Where(c => c is not (>= '\uFE00' and <= '\uFE0F')));
            return new Atom(text is "∣" ? "|" : text is "∥" && glyph.Ink is not null ? "‖" : text, glyph.Left, glyph.Right, glyph.Baseline, glyph.Size) { Glyph = glyph };
        }
    }

    private string Fail()
    {
        _isSure = false;
        return string.Empty;
    }

    private (string Latex, double Baseline) Line(List<Atom> atoms, List<PdfBox> bars, Layout layout = Layout.Inside)
    {
        if (atoms.Count == 0 || !_isSure)
        {
            return (Fail(), 0);
        }

        if (Rows(atoms, bars) is { Count: > 1 } rows)
        {
            return (Stacked(rows, layout), (atoms.Min(a => a.Top) + atoms.Max(a => a.Bottom)) / 2 + (atoms.Max(a => a.Size) * 0.25));
        }

        // Lo más ancho es lo de fuera: una raya con lo que tiene encima y debajo, o dos paréntesis con lo que encierran.
        var ordered = bars.OrderByDescending(b => b.Width).ToList();
        while (_isSure)
        {
            var group = Groups(atoms).OrderByDescending(g => g.Right - g.Open.Left).FirstOrDefault();
            if (group.Open is not null && (ordered.Count == 0 || group.Right - group.Open.Left > ordered[0].Width))
            {
                atoms = Grouped(atoms, ordered, group.Open, group.Close);
            }
            else if (ordered.Count > 0)
            {
                atoms = Barred(atoms, ordered);
            }
            else
            {
                break;
            }
        }

        return _isSure ? Flat(Words(Accented(Arrows(atoms))), layout) : (string.Empty, 0);
    }

    // ---------------------------------------------------------------- Varios renglones

    /// <summary>Los renglones: los trozos entre los que pasa una franja en blanco de lado a lado, si cada uno tiene letras de las grandes.</summary>
    private static List<(List<Atom> Atoms, List<PdfBox> Bars)> Rows(List<Atom> atoms, List<PdfBox> bars)
    {
        var size = atoms.Where(a => !a.IsBig).Select(a => a.Size).DefaultIfEmpty(0).Max();
        var spans = atoms.ConvertAll(a => (a.Top, a.Bottom, Atoms: new List<Atom> { a }, Bars: new List<PdfBox>()));
        foreach (var bar in bars)
        {
            // Lo que una fracción tiene encima y debajo no son dos renglones; la raya de una media solo va con lo de abajo.
            var under = atoms.FindAll(a => a.Middle > bar.Left - 1 && a.Middle < bar.Right + 1 && a.Baseline > bar.Bottom && a.Baseline - bar.Bottom < a.Size * 0.8 && !a.IsBig);
            var covers = under.Count > 0 && Math.Abs(under.Min(a => a.Left) - bar.Left) < size * 0.35 && Math.Abs(under.Max(a => a.Right) - bar.Right) < size * 0.35;
            spans.Add((bar.Top - (covers ? 0 : size * 0.6), bar.Bottom + (size * 0.6), [], [bar]));
        }

        var rows = new List<(double Top, double Bottom, List<Atom> Atoms, List<PdfBox> Bars)>();
        foreach (var span in spans.OrderBy(s => s.Top))
        {
            if (rows.Count > 0 && span.Top < rows[^1].Bottom + (size * 0.02))
            {
                rows[^1].Atoms.AddRange(span.Atoms);
                rows[^1].Bars.AddRange(span.Bars);
                rows[^1] = rows[^1] with { Bottom = Math.Max(rows[^1].Bottom, span.Bottom) };
            }
            else
            {
                rows.Add(span);
            }
        }

        // Los límites de un sumatorio y lo que va sobre una flecha quedan sueltos, pero no son un renglón.
        while (rows.Count > 1 && rows.FindIndex(r => !r.Atoms.Exists(a => a.Size > size * 0.9 && !a.IsBig)) is >= 0 and var at)
        {
            var to = at == 0 || (at + 1 < rows.Count && rows[at + 1].Top - rows[at].Bottom < rows[at].Top - rows[at - 1].Bottom) ? at + 1 : at - 1;
            rows[to] = (Math.Min(rows[to].Top, rows[at].Top), Math.Max(rows[to].Bottom, rows[at].Bottom), [.. rows[to].Atoms, .. rows[at].Atoms], [.. rows[to].Bars, .. rows[at].Bars]);
            rows.RemoveAt(at);
        }

        return rows.ConvertAll(r => (r.Atoms, r.Bars));
    }

    /// <summary>Varios renglones sin paréntesis: alineados por su igual, si caen todos en el mismo sitio.</summary>
    private string Stacked(List<(List<Atom> Atoms, List<PdfBox> Bars)> rows, Layout layout)
    {
        if (layout == Layout.Script)
        {
            return $"\\substack{{{string.Join(@" \\ ", rows.Select(r => Line(r.Atoms, r.Bars).Latex.Trim()))}}}";
        }

        const double same = 0.12;
        var size = rows[0].Atoms.Max(a => a.Size);
        var relations = rows.ConvertAll(r => r.Atoms.FindAll(a => a.Glyph is not null && a.Size > size * 0.9 && a.Text is "=" or "≈" or "≤" or "≥" or "<" or ">" or "≡" or "≠" or "∼" or "→" or "⇒" or "⇔" or "∈"));
        double? at = relations.Find(r => r.Count > 0)?.Select(a => (double?)a.Left)
            .FirstOrDefault(x => rows.Zip(relations).All(p => p.Second.Exists(a => Math.Abs(a.Left - x!.Value) < size * same) || p.First.Atoms.Min(a => a.Left) > x));
        if (at is null && rows.TrueForAll(r => Math.Abs(r.Atoms.Min(a => a.Left) - rows[0].Atoms.Min(a => a.Left)) < size * same))
        {
            at = rows.Min(r => r.Atoms.Min(a => a.Left));
        }

        if (at is not { } edge)
        {
            return $"\\begin{{gathered}} {string.Join(@" \\ ", rows.Select(r => Line(r.Atoms, r.Bars).Latex.Trim()))} \\end{{gathered}}";
        }

        edge -= size * same;
        var lines = rows.Select(r =>
        {
            var (before, after) = (r.Atoms.FindAll(a => a.Middle < edge), r.Atoms.FindAll(a => a.Middle >= edge));
            var (first, second) = (before.Count == 0 ? (string.Empty, double.NaN) : Line(before, r.Bars.FindAll(b => (b.Left + b.Right) / 2 < edge)), Line(after, r.Bars.FindAll(b => (b.Left + b.Right) / 2 >= edge)));
            return Math.Abs(first.Item2 - second.Baseline) > size * 0.15 ? Fail() : $"{first.Item1.Trim()} & {second.Latex.Trim()}".Trim();
        });
        return $"\\begin{{aligned}} {string.Join(@" \\ ", lines)} \\end{{aligned}}";
    }

    // ---------------------------------------------------------------- Paréntesis que crecen

    private const string Opening = "([{⟨⌊⌈";
    private const string Closing = ")]}⟩⌋⌉";

    /// <summary>Los paréntesis grandes que casan: los de la misma altura. Una llave sin cerrar es de una función a trozos.</summary>
    private static List<(Atom Open, Atom? Close, double Right)> Groups(List<Atom> atoms)
    {
        var found = new List<(Atom, Atom?, double)>();
        var delimiters = atoms.Where(a => a.IsBig && a.Text.Length == 1 && (Opening + Closing + "|‖").Contains(a.Text[0], StringComparison.Ordinal)).OrderBy(a => a.Left).ToList();
        while (delimiters.Count > 0)
        {
            var open = delimiters[0];
            delimiters.RemoveAt(0);
            if (Closing.Contains(open.Text, StringComparison.Ordinal))
            {
                continue;
            }

            var depth = 0;
            Atom? close = null;
            foreach (var other in delimiters.Where(d => Math.Abs(d.Top - open.Top) < open.Size * 0.2 && Math.Abs(d.Bottom - open.Bottom) < open.Size * 0.2))
            {
                if (open.Text is "|" or "‖" ? other.Text == open.Text : Closing.Contains(other.Text, StringComparison.Ordinal) && depth-- == 0)
                {
                    close = other;
                    break;
                }

                depth += Opening.Contains(other.Text, StringComparison.Ordinal) ? 1 : 0;
            }

            if (close is not null)
            {
                delimiters.Remove(close);
                found.Add((open, close, close.Right));
            }
            else if (open.Text == "{")
            {
                found.Add((open, null, atoms.Max(a => a.Right)));
            }
        }

        return found;
    }

    /// <summary>Lee lo que hay entre dos paréntesis grandes: una matriz si son varios renglones.</summary>
    private List<Atom> Grouped(List<Atom> atoms, List<PdfBox> bars, Atom open, Atom? close)
    {
        bool IsIn(double x, double y) => x > open.Middle && (close is null || x < close.Middle) && y > open.Top - (open.Size * 0.3) && y < open.Bottom + (open.Size * 0.3);
        var inside = atoms.FindAll(a => a != open && a != close && IsIn(a.Middle, a.Center));
        var own = bars.FindAll(b => IsIn((b.Left + b.Right) / 2, b.Top));
        bars.RemoveAll(own.Contains);
        if (inside.Count == 0)
        {
            Fail();
            return atoms;
        }

        var size = inside.Max(a => a.Size);
        var rows = Rows(inside, own);
        string latex;
        if (rows.Count > 1 && (open.Text + close?.Text) is "[]" or "()" or "{}" or "||" or "‖‖" or "{")
        {
            var name = open.Text switch { "[" => "bmatrix", "(" => "pmatrix", "|" => "vmatrix", "‖" => "Vmatrix", _ => close is null ? "cases" : "Bmatrix" };
            latex = $"\\begin{{{name}}} {string.Join(@" \\ ", Cells(rows, size))} \\end{{{name}}}";
        }
        else if (rows.Count == 1 && close is not null)
        {
            latex = $"\\left{Delimiter(open.Text)}{Line(inside, own).Latex}\\right{Delimiter(close.Text)}";
        }
        else
        {
            Fail();
            return atoms;
        }

        return
        [
            .. atoms.Except(inside).Where(a => a != open && a != close),
            new Atom(latex, open.Left, close?.Right ?? inside.Max(a => a.Right), open.Center + (size * 0.25), Extension.IsMatch(open.Glyph!.Value.Font.Name) ? open.Size : size) { Axis = open.Center, Extent = (open.Top, open.Bottom) },
        ];
    }

    /// <summary>Las celdas de una matriz. Sus columnas son las que deja en blanco el hueco entre ellas en todos los renglones.</summary>
    private List<string> Cells(List<(List<Atom> Atoms, List<PdfBox> Bars)> rows, double size)
    {
        const double apart = 0.65;
        var columns = new List<(double Left, double Right)>();
        foreach (var (left, right) in rows.SelectMany(r => r.Atoms.Select(a => (a.Left, a.Right)).Concat(r.Bars.Select(b => (b.Left, b.Right)))).OrderBy(s => s.Left))
        {
            if (columns.Count > 0 && left - columns[^1].Right < size * apart)
            {
                columns[^1] = (columns[^1].Left, Math.Max(columns[^1].Right, right));
            }
            else
            {
                columns.Add((left, right));
            }
        }

        return rows.ConvertAll(row =>
        {
            var line = double.NaN;
            return string.Join(" & ", columns.Select(c =>
            {
                var cell = row.Atoms.FindAll(a => a.Left >= c.Left && a.Right <= c.Right);
                if (cell.Count == 0)
                {
                    return string.Empty;
                }

                var (latex, baseline) = cell is [{ Glyph: not null, Text: "⋮" or "⋱" or "⋯" or "…" } dots] ? (Symbol(dots), double.NaN) : Line(cell, row.Bars.FindAll(b => b.Left >= c.Left && b.Right <= c.Right));
                if (Math.Abs(baseline - line) > size * 0.2)
                {
                    return Fail();
                }

                line = double.IsNaN(baseline) ? line : baseline;
                return latex.Trim();
            }));
        });
    }

    // ---------------------------------------------------------------- Rayas

    /// <summary>
    /// Lee la raya más ancha: con algo encima y debajo es una fracción; con una raíz pegada, su radicando; pegada a lo que tiene debajo o
    /// encima, lo cubre o lo subraya.
    /// </summary>
    private List<Atom> Barred(List<Atom> atoms, List<PdfBox> bars)
    {
        var bar = bars[0];
        bars.RemoveAt(0);
        bool IsIn(double x) => x > bar.Left - 1 && x < bar.Right + 1;
        var root = atoms.Find(a => a.Text == "√" && Math.Abs(a.Right - bar.Left) < Math.Max(1.5, a.Size * 0.2) && bar.Top < a.Center && bar.Bottom > a.Top - (a.Size * 0.3));
        var inside = atoms.FindAll(a => IsIn(a.Middle) && a != root);
        var over = inside.FindAll(a => a.Center < bar.Top);
        var under = inside.Except(over).ToList();
        var (barsOver, barsUnder) = (bars.FindAll(b => IsIn((b.Left + b.Right) / 2) && b.Top < bar.Top), bars.FindAll(b => IsIn((b.Left + b.Right) / 2) && b.Top >= bar.Top));
        if (inside.Count == 0)
        {
            Fail();
            return atoms;
        }

        var size = inside.Max(a => a.Size);
        bool IsAsWide(List<Atom> part) => Math.Abs(part.Min(a => a.Left) - bar.Left) < size * 0.35 && Math.Abs(part.Max(a => a.Right) - bar.Right) < size * 0.35;
        if (root is not null)
        {
            // El índice de la raíz va sobre su pico.
            var index = atoms.FindAll(a => a != root && !inside.Contains(a) && a.Size < size * 0.8 && a.Middle > root.Left - (size * 0.3) && a.Middle < root.Right && a.Baseline < root.Bottom - (size * 0.25) && a.Baseline > root.Top - (size * 0.2));
            if (over.Count > 0 || barsOver.Count > 0 || under.Count == 0 || atoms.Exists(a => a != root && !index.Contains(a) && a.Middle > root.Left + (size * 0.1) && a.Middle < root.Right))
            {
                Fail();
                return atoms;
            }

            bars.RemoveAll(barsUnder.Contains);
            var (latex, baseline) = Line(under, barsUnder);
            return
            [
                .. atoms.Except(inside).Except(index).Where(a => a != root),
                new Atom($"\\sqrt{(index.Count > 0 ? $"[{Line(index, [], Layout.Script).Latex.Trim()}]" : string.Empty)}{{{latex}}}", Math.Min(root.Left, index.Select(a => a.Left).DefaultIfEmpty(root.Left).Min()), bar.Right, baseline, size) { Extent = (bar.Top, Math.Max(root.Bottom, under.Max(a => a.Bottom))) },
            ];
        }

        // Una raya pegada a lo que tiene debajo y sin nada encima lo cubre, como la de una media.
        var isOver = over.Count == 0 && barsOver.Count == 0;
        var isUnder = under.Count == 0 && barsUnder.Count == 0;
        if (isOver || isUnder)
        {
            var covered = isOver ? under : over;
            if (!IsAsWide(covered))
            {
                Fail();
                return atoms;
            }

            var own = isOver ? barsUnder : barsOver;
            bars.RemoveAll(own.Contains);
            var (latex, baseline) = Line(covered, own);
            if (isOver ? covered.Min(a => a.Top) - bar.Bottom > size * 0.5 : bar.Top - baseline > size * 0.6)
            {
                Fail();
            }

            return
            [
                .. atoms.Except(covered),
                new Atom($"\\{(isOver ? "overline" : "underline")}{{{latex}}}", covered.Min(a => a.Left), covered.Max(a => a.Right), baseline, size) { Extent = (Math.Min(bar.Top, covered.Min(a => a.Top)), Math.Max(bar.Bottom, covered.Max(a => a.Bottom))) },
            ];
        }

        if (over.Count == 0 || under.Count == 0)
        {
            Fail();
            return atoms;
        }

        bars.RemoveAll(b => barsOver.Contains(b) || barsUnder.Contains(b));
        var axis = (bar.Top + bar.Bottom) / 2;
        return
        [
            .. atoms.Except(inside),
            new Atom($"\\frac{{{Line(over, barsOver).Latex}}}{{{Line(under, barsUnder).Latex}}}", bar.Left, bar.Right, axis + (size * 0.25), size) { Axis = axis, Extent = (over.Min(a => a.Top), under.Max(a => a.Bottom)) },
        ];
    }

    // ---------------------------------------------------------------- Flechas, acentos y operadores

    /// <summary>Junta cada flecha larga con lo que lleve escrito encima.</summary>
    private List<Atom> Arrows(List<Atom> atoms)
    {
        foreach (var arrow in atoms.Where(a => a.Text is "→" or "⟶" or "←" or "⟵" && a.Right - a.Left > a.Size * 1.5).ToList())
        {
            var over = atoms.FindAll(a => a.Size < arrow.Size * 0.85 && a.Baseline < arrow.Baseline - (arrow.Size * 0.4) && a.Left > arrow.Left - 1 && a.Right < arrow.Right + 1);
            if (over.Count > 0)
            {
                atoms = [.. atoms.Except(over).Where(a => a != arrow), arrow with { Text = $"\\x{(arrow.Text is "→" or "⟶" ? "right" : "left")}arrow{{{Line(over, []).Latex}}}", Glyph = null }];
            }
        }

        return atoms;
    }

    /// <summary>Junta cada acento con la letra que tiene debajo.</summary>
    private List<Atom> Accented(List<Atom> atoms)
    {
        foreach (var accent in atoms.Where(a => a.Glyph is not null && a.Text.Length == 1 && Accents.ContainsKey(a.Text[0])).ToList())
        {
            var bases = atoms.Where(a => a != accent && a.Glyph is not null && Math.Abs(a.Size - accent.Size) < 0.5 && a.Text.Length is 1 or 2 && Rune.TryGetRuneAt(a.Text, 0, out var rune) && Rune.IsLetter(rune)
                && accent.Middle > a.Left && accent.Middle < a.Right + (a.Size * 0.15) && Math.Abs(a.Baseline - accent.Baseline) < a.Size * 0.6).ToList();
            if (bases.Count == 0 && accent.Text == "~")
            {
                continue; // El signo de semejanza.
            }

            // Entre dos letras pegadas, la que tiene el acento más en medio.
            if (bases.OrderBy(a => Math.Abs(a.Middle - accent.Middle)).FirstOrDefault() is not { } letter || (bases.Count > 1 && Math.Abs(letter.Middle - accent.Middle) > letter.Size * 0.25))
            {
                Fail();
                return atoms;
            }

            atoms = [.. atoms.Where(a => a != accent && a != letter), letter with { Text = $"\\{Accents[accent.Text[0]]}{{{Symbol(letter)}}}", Glyph = null, Extent = (Math.Min(accent.Top, letter.Top - (letter.Size * 0.2)), letter.Bottom) }];
        }

        return atoms;
    }

    private static readonly FrozenSet<string> Limited = FrozenSet.ToFrozenSet(["lim", "max", "min", "sup", "inf"]);

    /// <summary>Junta las letras de un límite o un máximo, que llevan debajo a qué tienden o en qué se busca.</summary>
    private static List<Atom> Words(List<Atom> atoms)
    {
        var size = atoms.Where(a => !a.IsBig).Select(a => a.Size).DefaultIfEmpty(0).Max();
        var letters = atoms.Where(a => a.Size > size * 0.9 && IsRoman(a) && !a.Glyph!.Value.Font.Bold).OrderBy(a => a.Left).ToList();
        for (var i = 0; i < letters.Count; i++)
        {
            var end = i;
            while (end + 1 < letters.Count && letters[end + 1].Left - letters[end].Right < size * 0.12 && letters[end + 1].Left > letters[end].Left && Math.Abs(letters[end + 1].Baseline - letters[i].Baseline) < size * 0.05)
            {
                end++;
            }

            var word = letters[i..(end + 1)];
            var name = string.Concat(word.Select(a => a.Text));
            if (Limited.Contains(name) && atoms.Exists(a => a.Size < size * 0.85 && a.Middle > word[0].Left && a.Middle < word[^1].Right && a.Baseline > word[0].Baseline + (size * 0.45)))
            {
                atoms = [.. atoms.Except(word), word[0] with { Text = $"\\{name}", Right = word[^1].Right, Glyph = null, IsWord = true }];
            }

            i = end;
        }

        return atoms;
    }

    // ---------------------------------------------------------------- Un renglón

    /// <summary>Un renglón sin fracciones: letras en su línea base, con sus índices, exponentes y límites.</summary>
    private (string Latex, double Baseline) Flat(List<Atom> atoms, Layout layout)
    {
        var size = atoms.Where(a => !a.IsBig).Select(a => a.Size).DefaultIfEmpty(atoms.Max(a => a.Size)).Max();
        var full = atoms.FindAll(a => !a.IsBig && a.Axis is null && a.Size > size * 0.9);
        var centered = atoms.FindAll(a => a.Axis is not null);
        double From(Atom atom) => atom.Axis!.Value + (size * 0.25);
        if (full.Count == 0 && centered.Count == 0)
        {
            return (Fail(), 0); // Un sumatorio solo: no hay con qué comparar sus límites.
        }

        var line = full.Count > 0
            ? full.GroupBy(a => Math.Round(a.Baseline * 2)).MaxBy(g => g.Count() + centered.Count(c => Math.Abs(From(c) - g.First().Baseline) < size * 0.12))!.First().Baseline
            : From(centered.MaxBy(a => a.Size)!);
        bool IsMain(Atom atom) => atom.IsBig || (atom.Axis is null ? atom.Size > size * 0.9 : Math.Abs(From(atom) - line) < size * 0.15);
        var main = atoms.Where(IsMain).OrderBy(a => a.Left).ToList();
        var small = atoms.Except(main).OrderBy(a => a.Left).ToList();
        if (full.Exists(a => Math.Abs(a.Baseline - line) > size * 0.06) || small.Exists(a => a.Size > size * 0.85 || a.Size < size * 0.3))
        {
            return (Fail(), line); // Varios renglones, o algo a una altura que no se explica.
        }

        // Los límites de un sumatorio van encima y debajo, más lejos que un índice.
        var limits = new Dictionary<Atom, (List<Atom> Under, List<Atom> Over)>();
        var operators = main.FindAll(a => a.IsOperator && !a.IsIntegral);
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

            var (under, over) = (Near(a => a.Baseline > line + (size * (op.IsWord ? 0.45 : 0.65))), Near(a => a.Baseline < line - (size * 0.85)));
            foreach (var part in new[] { under, over })
            {
                if (part.Count > 0 && Math.Abs(((part.Min(a => a.Left) + part.Max(a => a.Right)) / 2) - op.Middle) > size * 0.35)
                {
                    return (Fail(), line);
                }

                small.RemoveAll(part.Contains);
            }

            limits[op] = (under, over);
        }

        var latex = new StringBuilder();
        var end = double.NaN;
        var before = 0;
        for (var i = 0; i < main.Count && _isSure; i++)
        {
            var atom = main[i];
            var gap = double.IsNaN(end) ? 0 : (atom.Left - end) / size;
            if (gap < -0.5)
            {
                return (Fail(), line);
            }

            var start = latex.Length;
            latex.Append(gap > 1.8 ? "\\qquad " : gap > 0.85 ? "\\quad " : gap > 0.45 || (gap > 0.15 && char.IsAsciiDigit(atom.Text[0]) && char.IsAsciiDigit(main[i - 1].Text[^1])) ? "\\; " : string.Empty);
            end = atom.Right;
            if (atom.IsOperator)
            {
                latex.Append(atom.IsWord ? atom.Text : "\\" + Operators[atom.Text]);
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
            else if (atom.Glyph is null)
            {
                latex.Append(atom.Text);
            }
            else if (atom.Text is "⋅" or "·" or "." && i + 2 < main.Count && main[i + 1].Text == atom.Text && main[i + 2].Text == atom.Text)
            {
                latex.Append(atom.Text == "." ? "\\ldots " : "\\cdots ");
                end = main[i += 2].Right;
            }
            else if (atom.IsBig)
            {
                // Una raya de arriba abajo que no abre nada cierra lo que tiene delante: «evaluado en».
                if (atom.Text != "|" || i == 0 || main[i - 1].Axis is null)
                {
                    return (Fail(), line);
                }

                latex.Insert(before, "\\left.").Append("\\right|");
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
            else if (atom.Text == "|" && gap > 0.2 && i + 1 < main.Count && main[i + 1].Left - atom.Right > size * 0.2)
            {
                latex.Append("\\mid ");
            }
            else if (atom.Text == "∥" && !(gap > 0.2 && i + 1 < main.Count && main[i + 1].Left - atom.Right > size * 0.2))
            {
                latex.Append("\\| "); // Una norma, y no dos rectas paralelas.
            }
            else
            {
                latex.Append(atom.Text is "′" && layout != Layout.Script ? "'" : Symbol(atom)); // La prima que algunos programas dejan en la línea base.
            }

            before = start;

            // Lo pequeño hasta la letra siguiente son su índice y su exponente.
            var next = i + 1 < main.Count ? main[i + 1].Left : double.MaxValue;
            var scripts = small.Where(a => a.Middle > atom.Middle && a.Middle < next).ToList();
            if (scripts.Count == 0)
            {
                continue;
            }

            small.RemoveAll(scripts.Contains);

            // El tamaño mayor es el de los índices; el que tengan ellos a su vez va con el que lo lleva, que es el que acaba donde empieza.
            var script = scripts.Max(a => a.Size);
            var (lows, highs) = (new List<Atom>(), new List<Atom>());
            var first = scripts.FindAll(a => a.Size > script * 0.85);
            foreach (var part in scripts)
            {
                var owner = first.Contains(part) ? part : first.Where(a => a.Left <= part.Left && Math.Abs(a.Baseline - part.Baseline) < script).OrderBy(a => Math.Abs(part.Left - a.Right) + Math.Abs(part.Baseline - a.Baseline)).FirstOrDefault() ?? part;
                (owner.Baseline > line ? lows : highs).Add(part);
            }

            var isTall = atom.IsBig || atom.Extent is not null;
            var up = isTall ? Math.Max(size * 0.65, line - atom.Top + (size * 0.35)) : size * 0.65;
            var down = isTall ? Math.Max(size * 0.65, atom.Bottom - line + (size * 0.4)) : size * 0.65;
            if (script < size * 0.55 || Wrong(lows, down) || Wrong(highs, up))
            {
                return (Fail(), line);
            }

            Script('_', lows);
            Script('^', highs);
            end = scripts.Max(a => a.Right);

            bool Wrong(List<Atom> group, double reach) => group.Count > 0 && (Math.Abs(group.Max(a => a.Size) - script) > 0.3
                || group.Exists(a => first.Contains(a) && a.Axis is null && (Math.Abs(a.Baseline - line) > reach || Math.Abs(a.Baseline - line) < size * 0.08)));
        }

        return (_isSure && small.Count == 0 ? latex.ToString() : Fail(), line);

        void Script(char mark, List<Atom> group)
        {
            if (group.Count > 0)
            {
                latex.Append(mark).Append('{').Append(Line(group, [], Layout.Script).Latex.Trim()).Append('}');
            }
        }
    }

    private static string Delimiter(string text) => Symbols.TryGetValue(text, out var name) ? $"\\{name} " : text;

    private static bool IsRoman(Atom atom) => atom.Glyph is { } glyph && atom.Text.Length > 0 && atom.Text.All(char.IsLetter) && (atom.Text[0] < 0x250) && !glyph.Font.Italic
        && (Upright.IsMatch(glyph.Font.Name) || !ParagraphReader.MathFont.IsMatch(glyph.Font.Name));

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

        if (rune.Value >= 0x1D400 && rune.Utf16SequenceLength == text.Length)
        {
            return LatexOf(rune) ?? Fail();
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

        if (text == "°")
        {
            return "^{\\circ}";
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
            : font.StartsWith("CMSY", StringComparison.Ordinal) || font.StartsWith("KATEX_CALIGRAPHIC", StringComparison.Ordinal) || font.StartsWith("LMMATHSYMBOLS", StringComparison.Ordinal) ? $"\\mathcal{{{text}}}"
            : font.StartsWith("MSBM", StringComparison.Ordinal) || font.StartsWith("KATEX_AMS", StringComparison.Ordinal) ? $"\\mathbb{{{text}}}"
            : font.StartsWith("EUFM", StringComparison.Ordinal) || font.StartsWith("KATEX_FRAKTUR", StringComparison.Ordinal) ? $"\\mathfrak{{{text}}}"
            : ParagraphReader.MathFont.IsMatch(glyph.Font.Name) ? glyph.Font.Italic || atom.Text != text ? text : Fail()
            : glyph.Font.Italic ? text : $"\\mathrm{{{text}}}";
    }
}
