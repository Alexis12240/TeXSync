using System.Collections.Frozen;
using System.Text.RegularExpressions;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Las fórmulas que el archivo dice que lo son. Unos programas guardan con ellas su código, y las de los demás se leen de sus
/// letras, sabiendo ya cuáles son y dónde acaban. En su sitio queda una sola letra, que las lleva dentro.
/// </summary>
internal static partial class DeclaredFormulas
{
    /// <summary>La letra que hace de fórmula.</summary>
    public const string Mark = "\uFFFC";

    /// <summary>Cambia las letras de cada fórmula por una sola y quita sus rayas.</summary>
    /// <returns>El LaTeX de cada una, por su etiqueta.</returns>
    public static Dictionary<PdfTag, string> Collapse(List<PdfGlyph> glyphs, List<Rule> rules)
    {
        var read = new Dictionary<PdfTag, string>();
        foreach (var group in glyphs.Where(g => g.Tag is not null).GroupBy(g => Declared.FormulaOf(g.Tag)).Where(g => g.Key is not null).ToList())
        {
            // El número de una ecuación va dentro de ella, con su propia etiqueta.
            var (tag, own) = (group.Key!, group.Where(g => !g.Tag!.Up.TakeWhile(t => t != group.Key).Any(t => t.Type == "Lbl")).ToList());
            if (own.Count == 0)
            {
                continue;
            }

            // Word mete el número dentro, al otro lado del renglón y sin etiqueta.
            var last = own.FindLastIndex(g => g.Text == "(");
            if (last > 0 && own[last].Left - own[last - 1].Right > own[last].Size * 2 && PageReader.EquationNumber.IsMatch(string.Concat(own.Skip(last).Select(g => g.Text))))
            {
                // Sus paréntesis son de los que crecen, algo más altos que sus cifras, y su punto deja un hueco: aquí es una palabra.
                for (var i = last; i < own.Count; i++)
                {
                    glyphs[glyphs.IndexOf(own[i])] = own[i] with { Baseline = own[last + 1].Baseline, Left = i > last ? own[i - 1].Right : own[i].Left, Tag = null, AfterSpace = i == last };
                }

                own.RemoveRange(last, own.Count - last);
            }

            // La que sigue en otro renglón tiene texto en medio: ahí no cabe entera.
            var box = BoxOf(own);
            if (glyphs.Exists(g => g.Tag != tag && !own.Contains(g) && box.Contains((g.Left + g.Right) / 2, g.Baseline - (g.Size * 0.3))))
            {
                continue;
            }

            var bars = rules.FindAll(r => r.IsAcross && r.Box.Left > box.Left - 2 && r.Box.Right < box.Right + 2 && r.Box.Top > box.Top - 3 && r.Box.Bottom < box.Bottom + 3);
            if (((tag.MathMl is { } math ? MathMl.ToLatex(math) : null) ?? (tag.Text is { } text ? Source(text) : null) ?? FormulaReader.Read(own, bars.ConvertAll(b => b.Box))) is not { } latex)
            {
                continue;
            }

            var size = own.Max(g => g.Size);
            var baseline = own.Where(g => g.Size > size * 0.9 && !g.Font.IsExtension).GroupBy(g => Math.Round(g.Baseline * 2)).OrderByDescending(g => g.Count()).Select(g => g.First().Baseline).DefaultIfEmpty(own[0].Baseline).First();
            var at = glyphs.IndexOf(own[0]);
            glyphs[at] = own[0] with { Text = Mark, Left = box.Left, Right = box.Right, Baseline = baseline, Size = size, Ink = (box.Top, box.Bottom), Tag = tag };
            var rest = own.Skip(1).ToHashSet();
            glyphs.RemoveAll(g => g.Text != Mark && rest.Contains(g));
            rules.RemoveAll(bars.Contains);
            read[tag] = latex;
        }

        return read;
    }

    /// <summary>De dónde a dónde llegan unas letras; los símbolos grandes cuelgan de su línea base.</summary>
    private static PdfBox BoxOf(List<PdfGlyph> glyphs) => new(glyphs.Min(g => g.Left), glyphs.Min(g => g.Ink?.Top ?? g.Baseline - (g.Size * 0.7)), glyphs.Max(g => g.Right), glyphs.Max(g => g.Ink?.Bottom ?? g.Baseline + (g.Size * 0.22)));

    // ---------------------------------------------------------------- El código de LaTeX

    [GeneratedRegex(@"^\s*(?:LaTeX formula starts\s*)?(.*?)(?:\s*LaTeX formula ends)?\s*$", RegexOptions.Singleline)]
    private static partial Regex Wrapped { get; }

    [GeneratedRegex(@"^(?:\\\((?<own>.*)\\\)|\\\[(?<own>.*)\\\]|\$\$(?<own>.*)\$\$|\$(?<own>[^$]*)\$|\\begin\s*\{(?<name>[a-z]+)\*?\}(?<own>.*)\\end\s*\{\k<name>\*?\})$", RegexOptions.Singleline)]
    private static partial Regex Delimited { get; }

    [GeneratedRegex(@"\\(?:label|tag\*?)\s*\{[^{}]*\}|\\(?:nonumber|notag)(?![a-zA-Z])")]
    private static partial Regex Numbers { get; }

    [GeneratedRegex(@"\\([a-zA-Z]+)")]
    private static partial Regex Command { get; }

    /// <summary>La fórmula que hay en el texto de una etiqueta, si es código de LaTeX que se entiende fuera de su documento.</summary>
    internal static string? Source(string text)
    {
        if (Delimited.Match(Wrapped.Match(text).Groups[1].Value.Trim()) is not { Success: true } match)
        {
            return null; // Una descripción en palabras.
        }

        var latex = Numbers.Replace(match.Groups["own"].Value, string.Empty).Trim();
        var name = match.Groups["name"].Value;
        latex = name switch
        {
            "" or "math" or "displaymath" or "equation" => latex,
            "align" or "flalign" or "alignat" => $"\\begin{{aligned}}{latex}\\end{{aligned}}",
            "gather" or "multline" => $"\\begin{{gathered}}{latex}\\end{{gathered}}",
            "eqnarray" => $"\\begin{{array}}{{rcl}}{latex}\\end{{array}}",
            _ => string.Empty,
        };

        // Con una orden propia del documento, sin su definición no se vería.
        return latex.Length > 0 && Command.Matches(latex).All(m => Known.Contains(m.Groups[1].Value)) && latex.Count(c => c == '{') == latex.Count(c => c == '}') ? latex : null;
    }

    private static readonly FrozenSet<string> Known = FrozenSet.Create(StringComparer.Ordinal, [
        .. FormulaReader.Names, .. FormulaReader.Functions,
        .. ("begin end left right middle big Big bigg Bigg bigl Bigl biggl Biggl bigr Bigr biggr Biggr bigm Bigm frac dfrac tfrac cfrac binom dbinom tbinom sqrt text textrm textbf textit textsf texttt mbox "
            + "mathrm mathbf mathit mathsf mathtt mathbb mathcal mathfrak mathscr mathnormal boldsymbol bm operatorname limits nolimits displaystyle textstyle scriptstyle scriptscriptstyle quad qquad hspace "
            + "overline underline overbrace underbrace overset underset stackrel widehat widetilde overrightarrow overleftarrow hat tilde bar vec dot ddot acute grave breve check mathring boxed phantom hphantom vphantom "
            + "xrightarrow xleftarrow substack color textcolor hline mathop mathbin mathrel mathord mathopen mathclose mathpunct pmod bmod mod not cancel bcancel xcancel smash mathstrut strut "
            + "lbrace rbrace lbrack rbrack lvert rvert lVert rVert vert Vert langle rangle lfloor rfloor lceil rceil uparrow downarrow updownarrow Uparrow Downarrow nearrow searrow swarrow nwarrow "
            + "rightarrow hookrightarrow hookleftarrow rightharpoonup rightharpoondown leftharpoonup leftharpoondown rightleftharpoons iff implies impliedby gets longleftrightarrow Longleftrightarrow "
            + "le ge ne land lor lnot owns ni dots dotsc dotsb dotsm dotsi dotso star bullet cap sqcup sqcap uplus amalg ominus oslash bigcirc diamond triangle triangleleft triangleright wr dagger ddagger "
            + "iint iiint idotsint oiint bigvee bigwedge bigoplus bigotimes bigodot biguplus bigsqcup subsetneq supsetneq sqsubseteq sqsupseteq vdash dashv models mid nmid preceq succeq asymp doteq bowtie "
            + "Re Im wp imath jmath aleph beth gimel hbar hslash angle measuredangle sphericalangle surd top bot flat natural sharp clubsuit diamondsuit heartsuit spadesuit backslash square blacksquare Box Diamond "
            + "leqslant geqslant lesssim gtrsim approxeq thicksim thickapprox triangleq coloneqq nleq ngeq nsubseteq nexists varnothing complement therefore because lim limsup liminf injlim projlim varlimsup varliminf "
            + "hom deg Pr coth csch sech arcsinh arccosh arctanh tag ensuremath mspace mkern thinspace enspace space rm bf it sf tt cal colon ldotp cdotp degree eth digamma varkappa ell partial nabla infty prime").Split(' '),
    ]);
}
