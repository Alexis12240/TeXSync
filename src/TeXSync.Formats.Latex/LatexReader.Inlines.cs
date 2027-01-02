using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Contenido de un párrafo: texto con formato, fórmulas, imágenes, vínculos y lo que se conserva.
internal sealed partial class LatexReader
{
    /// <param name="Inlines">Elementos en orden.</param>
    /// <param name="End">Fin del contenido, sin los espacios ni comentarios finales.</param>
    /// <param name="Next">Dónde sigue la lectura.</param>
    /// <param name="Trailing">Formato que dejan las declaraciones sin grupo, que sigue en el párrafo siguiente.</param>
    /// <param name="Alignment">Alineación pedida dentro del párrafo (<c>\centering</c>).</param>
    private readonly record struct InlineContent(List<SourceInline> Inlines, int End, int Next, RunFormat Trailing, ParagraphAlignment? Alignment);

    /// <summary>
    /// Lee un párrafo desde <paramref name="at"/>. Con <paramref name="single"/> todo hasta <paramref name="end"/> es un solo
    /// párrafo (el argumento de un título); si no, acaba en la línea en blanco o en la siguiente construcción de bloque.
    /// Con <paramref name="label"/> empieza por la etiqueta de un <c>\item[…]</c>, y con <paramref name="page"/>
    /// atiende a las órdenes de página que lleve dentro.
    /// </summary>
    private InlineContent ReadInlines(int at, int end, RunFormat ambient, bool single, bool label = false, bool page = false)
    {
        var items = new List<SourceInline>();
        var open = new Stack<(Scope Scope, bool Braces)>();
        var run = new StringBuilder();
        var runStart = at;
        var runEnd = at;
        var blankFrom = -1; // Donde empieza el espacio con el que acaba el texto, por si el párrafo termina ahí.
        var contentEnd = at;
        ParagraphAlignment? alignment = null;
        var trailing = ambient;

        RunFormat Format() => open.Count > 0 ? open.Peek().Scope.Format : ambient;
        Scope? Inner() => open.Count > 0 ? open.Peek().Scope : null;

        void Keep(Inline node, int from, int to, Range? formula = null, string? wrapper = null)
        {
            var scope = Inner();
            var link = scope;
            while (link is not null && link.Wrapper is null)
            {
                link = link.Outer;
            }

            if (link is not null)
            {
                node = node with { Wrapper = link.Wrapper };
            }

            var item = new SourceInline { Node = node, Scope = scope, Start = from, End = to, Ambient = ambient, Formula = formula, FormulaWrapper = wrapper, Index = items.Count, Siblings = items };
            item.Node = _source.Register(node, item);
            items.Add(item);
            contentEnd = to;
        }

        void Flush()
        {
            if (run.Length > 0)
            {
                Keep(new TextRun(run.ToString(), Format()), runStart, runEnd);
                run.Clear();
            }

            blankFrom = -1;
        }

        void Push(Scope scope, bool braces)
        {
            Flush();
            open.Push((scope, braces));
        }

        if (label && LatexLexer.CloseBracket(_s, at, end) is > 0 and var bracket)
        {
            Keep(new PreservedInline("item", LatexLexer.PlainText(_s, at + 1, bracket) + " ") { Format = _labelFormat }, at, bracket + 1);
            at = LatexLexer.Blank(_s, bracket + 1, end);
        }

        while (at < end)
        {
            var c = _s[at];
            if (!single && c == '\\' && _kind != DocumentKind.Presentation && open.Count == 0 && BreaksWithGap(at, end))
            {
                break;
            }

            if (LatexLexer.TextAtom(_s, at, end, out var next, out var atom) || (single && LatexLexer.IsSpace(c)))
            {
                var blank = LatexLexer.IsSpace(c);
                var skip = blank && run.Length == 0 && (items.Count == 0 || items[^1].Node is Equation { Display: true });
                if (!skip && (atom.Length > 0 || run.Length > 0))
                {
                    if (run.Length == 0)
                    {
                        runStart = at;
                    }

                    blankFrom = blank ? at : -1;
                    run.Append(atom);
                    runEnd = next;
                }

                at = next;
                continue;
            }

            if (LatexLexer.IsSpace(c))
            {
                break; // Línea en blanco.
            }

            switch (c)
            {
                case '%':
                    if (blankFrom >= 0 && !single && OnlyComments(at, end))
                    {
                        goto done; // El párrafo acaba antes del comentario: ese espacio no es suyo.
                    }

                    Flush();
                    at = LatexLexer.Comment(_s, at, end);
                    continue;

                case '{':
                    Push(new Scope(Inner(), "{") { Open = "{", Close = "}", Format = Format() }, braces: true);
                    at++;
                    continue;

                case '}':
                    if (!open.Any(o => o.Braces))
                    {
                        if (single)
                        {
                            at++;
                            continue;
                        }

                        goto done; // Cierra un grupo de fuera del párrafo.
                    }

                    Flush();
                    while (!open.Pop().Braces)
                    {
                    }

                    at++;
                    contentEnd = at;
                    continue;

                case '$':
                    var display = LatexLexer.Is(_s, at, end, "$$");
                    var closing = FormulaEnd(at + (display ? 2 : 1), end, display ? "$$" : "$");
                    Flush();
                    if (closing < 0)
                    {
                        Keep(new PreservedInline("$", "$"), at, at + 1);
                        at++;
                        continue;
                    }

                    AddFormula(at, at + (display ? 2 : 1), closing, closing + (display ? 2 : 1), display, null, null);
                    at = closing + (display ? 2 : 1);
                    continue;
            }

            // Una orden.
            var name = LatexLexer.Command(_s, at, end, out next);
            next = Overlay(next, end);
            if (Drawing(name, at, end) is { } drawing)
            {
                if (drawing.IsBlock && !single)
                {
                    if (items.Count > 0 || run.Length > 0)
                    {
                        break; // Va en su propio renglón, a todo lo ancho.
                    }

                    Keep(drawing.Image, at, drawing.End);
                    at = drawing.End;
                    break;
                }

                Flush();
                Keep(drawing.Image, at, drawing.End);
                at = drawing.End;
                continue;
            }

            if (!single && (EndsParagraph(name) || (page && EndsWithFill(name, at))))
            {
                break;
            }

            if (name is "(" or "[")
            {
                var stop = FormulaEnd(next, end, name == "(" ? "\\)" : "\\]");
                Flush();
                if (stop < 0)
                {
                    Keep(new PreservedInline("\\" + name, string.Empty), at, next);
                    at = next;
                    continue;
                }

                AddFormula(at, next, stop, stop + 2, name == "[", null, null);
                at = stop + 2;
                continue;
            }

            if (name is "begin" or "DetrasDelTexto" or "DelanteDelTexto" && Layer(at, end) is { } layer)
            {
                Flush();
                Keep(layer.Node, at, layer.End);
                at = layer.End;
                continue;
            }

            var environment = name == "begin" ? Environment(ref next, end) : _formulaMacros.GetValueOrDefault(name);
            if (environment is not null)
            {
                if (LatexCommands.Formulas.TryGetValue(environment, out var wrapper))
                {
                    if (environment.StartsWith("alignat", StringComparison.Ordinal))
                    {
                        LatexLexer.Arguments(_s, ref next, end, "m");
                    }

                    var range = name == "begin" ? EnvironmentEnd(environment, next, end) : MacroEnvironmentEnd(environment, next, end);
                    Flush();
                    if (range.Content < 0)
                    {
                        Keep(new PreservedInline(environment, string.Empty), at, next);
                        at = next;
                        continue;
                    }

                    AddFormula(at, next, range.Content, range.End, environment != "math", wrapper, environment);
                    at = range.End;
                    continue;
                }

                if (environment == "wrapfigure" && Wrapped(next, end) is { } wrapped)
                {
                    Flush();
                    var rest = LatexLexer.Spaces(_s, wrapped.End, end, out var blank); // El fin de línea tras el entorno no es un espacio.
                    rest = blank ? wrapped.End : rest;
                    Keep(wrapped.Image, at, rest);
                    at = rest;
                    continue;
                }

                if (!single)
                {
                    break;
                }

                var whole = EnvironmentEnd(environment, next, end);
                Flush();
                next = whole.Content < 0 ? next : whole.End;
                Keep(new PreservedInline(environment, LatexLexer.PlainText(_s, at, next)), at, next);
                at = next;
                continue;
            }

            var framed = next;
            if (Framed(name, ref framed, end) is { } bordered)
            {
                Flush();
                Keep(Raised(bordered, Inner()), at, framed);
                at = framed;
                continue;
            }

            if (HasText(name))
            {
                var arguments = LatexLexer.Arguments(_s, ref next, end, LatexCommands.BeforeText(name));
                var brace = LatexLexer.Blank(_s, next, end);
                if (brace < end && _s[brace] == '{' && LatexLexer.CloseBrace(_s, brace, end) > 0)
                {
                    var format = name switch
                    {
                        "textcolor" => Format() with { Color = Color(arguments[0], arguments[1]) ?? Format().Color },
                        "colorbox" => Format() with { Highlight = Color(arguments[0], arguments[1]) ?? Format().Highlight },
                        "fcolorbox" => Format() with { Highlight = Color(arguments[0], arguments[2]) is { } fill && fill != "FFFFFF" ? fill : Format().Highlight },
                        "raisebox" => Format() with { Raise = arguments[0] is { } lift && Measure(_s[lift]) is { } points && Math.Abs(points) >= 0.25 ? Math.Round(points * 2) / 2 : Format().Raise },
                        _ => Style(name, Format()),
                    };
                    Wrapper? link = null;
                    if (name is "href" or "hyperref" or "hyperlink")
                    {
                        var address = arguments[^1] is { } to ? LatexLexer.PlainText(_s, to.Start.Value, to.End.Value) : string.Empty;
                        link = _source.Register(new Wrapper(Wrapper.Link) { Target = (name == "href" ? string.Empty : "#") + address }, name);
                    }
                    else if (name == "hypertarget")
                    {
                        _labels.Add(new PendingLabel(arguments[0] is { } place ? _s[place].Trim() : string.Empty, Here: true));
                    }

                    var scope = new Scope(Inner(), name) { Open = _s[at..(brace + 1)], Close = "}", Format = format, Wrapper = link, Raise = name == "raisebox" && arguments[0] is { } raised ? _s[raised].Trim() : null };
                    if (link is not null)
                    {
                        _source.Fragments[link.Origin!.Key] = scope;
                    }

                    Push(scope, braces: true);
                    at = brace + 1;
                    continue;
                }
            }

            if (IsDeclaration(name))
            {
                var format = Declare(name, Format(), ref next, end);
                next = LatexLexer.Spaces(_s, next, end, out var blankLine) is var after && blankLine ? next : after;
                Push(new Scope(Inner(), name) { Open = _s[at..next], Format = format }, braces: false);
                at = next;
                continue;
            }

            Flush();
            if (name is "centering" or "raggedright" or "raggedleft" or "justifying")
            {
                alignment = name == "centering" ? ParagraphAlignment.Center : name == "raggedleft" ? ParagraphAlignment.Right : name == "justifying" ? ParagraphAlignment.Justify : ParagraphAlignment.Left;
            }

            next = Math.Max(next, at + 1);
            if (Fielded(name, ref next, end, Format(), out var owner) is { Count: > 0 } fielded)
            {
                for (var i = 0; i < fielded.Count; i++)
                {
                    Keep(fielded[i], i <= owner ? at : next, i < owner ? at : next);
                }

                at = next;
                continue;
            }

            if (name == "label")
            {
                var argument = next;
                _labels.Add(new PendingLabel(LatexLexer.Arguments(_s, ref argument, end, "om")[1] is { } key ? _s[key].Trim() : string.Empty, Here: false));
            }

            if (page)
            {
                var isPage = PageCommand(name, ref next, end);
                var stretch = isPage ? null : StretchOf(name, ref next, end);
                if (isPage || stretch is not null)
                {
                    _stretch = stretch ?? _stretch;
                    if (isPage)
                    {
                        _pendingCommands.Add(at..next);
                    }

                    next = Math.Max(next, AfterCommand(next, end));
                    Keep(new PreservedInline(name, string.Empty), at, next);
                    at = next;
                    continue;
                }
            }

            if (_expandsMacros && _macros.TryGetValue(name, out var shown) && shown is { Signature.Length: 0, Source: { } source } && _depth < 20)
            {
                _depth++;
                items.AddRange(ReadInlines(LatexLexer.Blank(_s, source.Start.Value, source.End.Value), source.End.Value, Format(), single: true).Inlines);
                _depth--;
                at = AfterCommand(next, end);
                continue;
            }

            var node = Command(name, at, ref next, end, Format());
            if (node is Image picture)
            {
                node = Raised(picture, Inner());
            }

            Keep(node, at, next);
            at = next;
        }

    done:
        // El espacio final no se ve y no forma parte del párrafo.
        if (run.Length > 0 && blankFrom >= 0)
        {
            run.Length--;
            runEnd = blankFrom;
        }

        Flush();
        foreach (var (scope, braces) in open.Reverse())
        {
            if (braces)
            {
                scope.Close = string.Empty; // Un grupo que cruza párrafos: su llave está más adelante.
                break;
            }

            trailing = scope.Format;
        }

        return new InlineContent(items, contentEnd, at, trailing, alignment);

        void AddFormula(int from, int content, int contentStop, int to, bool display, string? wrapper, string? environment)
        {
            var latex = Formula(content, contentStop);
            if (wrapper is not null)
            {
                latex = wrapper == "array" ? "\\begin{array}{rcl}" + latex + "\\end{array}" : "\\begin{" + wrapper + "}" + latex + "\\end{" + wrapper + "}";
            }

            Keep(new Equation(latex, display) { Color = Format().Color, Space = display && _kind != DocumentKind.Presentation ? _displaySkip switch { null => BySize(10, 11, 12), 0 => null, var given => given } : null, Numbers = display ? EquationNumbers(environment, content, contentStop) : [] }, from, to, content..contentStop, wrapper);
        }
    }

    /// <summary>Lo que muestra una orden que no contiene texto editable; <paramref name="next"/> pasa al final de sus argumentos.</summary>
    private Inline Command(string name, int at, ref int next, int end, RunFormat format = default)
    {
        string Plain(Range? range) => range is { } r ? LatexLexer.PlainText(_s, r.Start.Value, r.End.Value) : string.Empty;

        switch (name)
        {
            case "thepage":
                next = AfterCommand(next, end);
                return new TextRun("1", format) { Field = "PAGE" };

            case "includegraphics":
                var graphics = LatexLexer.Arguments(_s, ref next, end, "*om");
                var picture = Picture(graphics[1] is { } options ? _s[options] : string.Empty, graphics[2] is { } file ? _s[file].Trim() : string.Empty);
                return picture is Image image && _wrapSide is { } wrap ? image with { Floating = Beside(wrap) } : picture;

            case "url" or "path" or "nolinkurl":
                var url = LatexLexer.Arguments(_s, ref next, end, "m")[0] is { } written ? _s[written].Trim() : string.Empty;
                return new PreservedInline("url", url.Replace("\\#", "#", StringComparison.Ordinal).Replace("\\%", "%", StringComparison.Ordinal))
                {
                    Format = new RunFormat(Font: (_monoFont ?? LatexWriter.MonospaceFont)),
                    Wrapper = name == "url" ? new Wrapper(Wrapper.Link) { Target = url.Replace("\\", string.Empty, StringComparison.Ordinal) } : null,
                };

            case "verb" or "lstinline":
                if (next < end && _s[next] == '*')
                {
                    next++;
                }

                if (name == "lstinline")
                {
                    LatexLexer.Arguments(_s, ref next, end, "o");
                }

                if (next >= end)
                {
                    return new PreservedInline(name, string.Empty);
                }

                var close = _s.IndexOf(_s[next] == '{' ? '}' : _s[next], next + 1, end - next - 1);
                var literal = close < 0 ? string.Empty : _s[(next + 1)..close];
                next = close < 0 ? next : close + 1;
                return new PreservedInline("verb", literal);

            case "marginpar" or "todo":
                return new PreservedInline(name, " [" + Plain(LatexLexer.Arguments(_s, ref next, end, "om")[1]) + "]");

            case "and" or "And" or "AND":
                next = AfterCommand(next, end);
                return new PreservedInline(name, "\u2003");
        }

        if (name == "index")
        {
            var entry = LatexLexer.Arguments(_s, ref next, end, "om");
            return entry[0] is null && entry[1] is { } given && IndexTerm(_s[given]) is { } term ? term : new PreservedInline(name, string.Empty);
        }

        if (name is "hspace" or "hskip" or "rule")
        {
            var given = LatexLexer.Arguments(_s, ref next, end, name switch { "hspace" => "*m", "rule" => "omm", _ => "d" });
            var width = given[name == "hskip" ? 0 : 1] is { } asked ? Natural(_s[asked]) : null;
            var isGap = name != "rule" || (given[2] is { } thick && Measure(_s[thick]) is >= 0 and <= 3);
            next = name == "hskip" ? AfterCommand(next, end) : next;
            if (name == "rule" && isGap && _kind != DocumentKind.Presentation && width >= 0.95 * LineWidth && Measure(_s[given[2]!.Value]) is > 0 and var weight && RuleBefore().IsMatch(_s[.._s.LastIndexOf("\\rule", next, StringComparison.Ordinal)]) && RuleAfter().IsMatch(_s, next))
            {
                _lineRule = new Border(BorderStyle.Solid, Math.Round(weight, 1), format.Color); // Sola en su renglón y de lado a lado: es el borde del párrafo.
                return new PreservedInline(name, string.Empty);
            }

            return width is > 0.5 and < 2000 && isGap && _kind != DocumentKind.Presentation ? Gap(name, width.Value, format, ruled: name == "rule" && Measure(_s[given[2]!.Value]) > 0) : new PreservedInline(name, string.Empty);
        }

        if (name is "hfill" or "hfil" or "dotfill" or "hrulefill")
        {
            next = AfterCommand(next, end);
            return new PreservedInline(name == "hfil" ? "hfill" : name, "\t") { Format = format };
        }

        if (IsInvisible(name, out var signature))
        {
            if (name == "note")
            {
                ReadNote(at, next, end);
            }

            LatexLexer.Arguments(_s, ref next, end, signature);
            next = signature.Length == 0 ? AfterCommand(next, end) : next;
            return new PreservedInline(name, string.Empty);
        }

        if (IsDefinition(name))
        {
            next = SkipDefinition(next, end);
            return new PreservedInline(name, string.Empty);
        }

        if (_macros.TryGetValue(name, out var macro))
        {
            var values = LatexLexer.Arguments(_s, ref next, end, macro.Signature);
            var spaced = macro.Body.EndsWith("\\xspace", StringComparison.Ordinal) && !LatexLexer.Is(_s, next, end, "{}"); // \xspace devuelve el espacio que TeX se come.
            next = values.Length == 0 && !spaced ? AfterCommand(next, end) : next;
            var expanded = Expand(_s[at..next], 0);
            if (WholeFormula(expanded) is { } formula)
            {
                return new Equation(formula, false);
            }

            expanded = Neutral(expanded, math: false);
            if (MixedFormula(expanded) is { } mixed)
            {
                return new Equation(mixed, false);
            }

            return new PreservedInline(name, LatexLexer.PlainText(expanded, 0, expanded.Length));
        }

        // Orden desconocida: se toman los argumentos pegados a ella y se ve el texto de los obligatorios.
        var text = new StringBuilder();
        var first = next;
        while (next < end && (_s[next] is '[' or '{' || (_s[next] == '*' && next == first)))
        {
            var stop = _s[next] == '*' ? next : _s[next] == '{' ? LatexLexer.CloseBrace(_s, next, end) : LatexLexer.CloseBracket(_s, next, end);
            if (stop < 0)
            {
                break;
            }

            if (_s[next] == '{')
            {
                text.Append(LatexLexer.PlainText(_s, next + 1, stop));
            }

            next = stop + 1;
        }

        next = next == first ? AfterCommand(next, end) : next;
        return new PreservedInline(name, text.ToString());
    }

    /// <summary>
    /// Se leen por dentro las macros sin argumentos, como la que guarda los logotipos de un encabezado. Solo donde lo leído no
    /// vuelve a su sitio del archivo.
    /// </summary>
    private bool _expandsMacros;

    /// <summary>La imagen dentro de un <c>\raisebox</c>, que suele subirla o bajarla una parte de su propia altura.</summary>
    private Image Raised(Image image, Scope? scope)
    {
        while (scope is not null && scope.Raise is null)
        {
            scope = scope.Outer;
        }

        if (scope?.Raise is not { } given)
        {
            return image;
        }

        var unit = given.IndexOf('\\', StringComparison.Ordinal);
        var points = unit < 0 || given[unit..] is not ("\\height" or "\\totalheight" or "\\depth") ? Measure(given)
            : given[unit..] == "\\depth" ? 0
            : (given[..unit].Trim() switch { "" => 1, "-" => -1, var factor => double.TryParse(factor, NumberStyles.Float, CultureInfo.InvariantCulture, out var part) ? part : 0 }) * image.Height.Points;
        return points is { } raise && Math.Abs(raise) >= 0.25 ? image with { Format = image.Format with { Raise = Math.Round(raise * 2) / 2 } } : image;
    }

    /// <summary>
    /// Un hueco de un ancho dado: un espacio duro al que se añade lo que falta. Con <paramref name="ruled"/>, la línea que se
    /// deja para firmar o rellenar.
    /// </summary>
    private PreservedInline Gap(string name, double points, RunFormat format, bool ruled = false) =>
        new(name, "\u00A0") { Format = format with { LetterSpacing = Math.Round((points - WidthOf("\u00A0", format.Size ?? NormalSize, false, format.Font)) * 20) / 20, Underline = ruled || format.Underline } };

    private Border? _lineRule;

    [GeneratedRegex(@"(?:^|\n)[ \t]*(?:\{|\\noindent|\\centering|\\color(?:\[\w+\])?\{[^{}]*\}|[ \t])*\z")]
    private static partial Regex RuleBefore();

    [GeneratedRegex(@"\G\s*(?:\\par(?![A-Za-z])|\}?[ \t]*(?:\\par(?![A-Za-z])|\r?\n[ \t]*\r?\n))")]
    private static partial Regex RuleAfter();

    /// <summary>Formato de la etiqueta propia de un elemento (<c>\item[…]</c>): en <c>description</c>, negrita.</summary>
    private RunFormat _labelFormat;

    /// <summary>¿Es un salto de línea con su espacio (<c>\\[1cm]</c>)?</summary>
    private bool BreaksWithGap(int at, int end) =>
        LatexLexer.Is(_s, at, end, "\\\\") && at + 2 < end && _s[at + 2] is '[' or '*' && at + 2 is var next && LatexLexer.Arguments(_s, ref next, end, "*o")[1] is { } gap && Natural(_s[gap]) is > 2;

    /// <summary>LaTeX se come los espacios que siguen a una orden sin argumentos.</summary>
    private int AfterCommand(int next, int end)
    {
        if (LatexLexer.Is(_s, next, end, "{}"))
        {
            return next + 2;
        }

        var after = LatexLexer.Spaces(_s, next, end, out var paragraph);
        return paragraph || !char.IsAsciiLetter(_s[next - 1]) ? next : after;
    }

    private static string Superscript(string text)
    {
        const string plain = "0123456789+-=()n";
        const string raised = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾ⁿ";
        return text.All(c => plain.Contains(c, StringComparison.Ordinal)) ? string.Concat(text.Select(c => raised[plain.IndexOf(c, StringComparison.Ordinal)])) : text;
    }

    // ---------------------------------------------------------------- Formato

    /// <summary>Formato de una orden con argumento (<c>\textbf</c>) sobre el que ya había.</summary>
    private RunFormat Style(string name, RunFormat format) => name switch
    {
        "textbf" => format with { Bold = true },
        "textmd" => format with { Bold = false },
        "textit" or "textsl" => format with { Italic = true },
        "emph" => format with { Italic = !format.Italic },
        "textup" => format with { Italic = false, SmallCaps = false },
        "textsc" => format with { SmallCaps = true },
        "underline" or "uline" => format with { Underline = true },
        "uuline" => format with { Underline = true, UnderlineKind = UnderlineKind.DoubleLine },
        "uwave" => format with { Underline = true, UnderlineKind = UnderlineKind.Wave },
        "dotuline" => format with { Underline = true, UnderlineKind = UnderlineKind.Dotted },
        "dashuline" => format with { Underline = true, UnderlineKind = UnderlineKind.Dashed },
        "sout" or "st" => format with { Strike = true },
        "xout" => format with { DoubleStrike = true },
        "MakeUppercase" => format with { AllCaps = true },
        "textsuperscript" => format with { Script = ScriptPosition.Superscript },
        "textsubscript" => format with { Script = ScriptPosition.Subscript },
        "hl" => format with { Highlight = "FFFF00" },
        "texttt" => format with { Font = (_monoFont ?? LatexWriter.MonospaceFont) },
        "textsf" => format with { Font = (_sansFont ?? LatexWriter.SansFont) },
        "textrm" => format with { Font = null },
        "textnormal" => format with { Bold = false, Italic = false, Font = null, SmallCaps = false },
        "alert" => format with { Color = "FF0000" },
        "structure" => format with { Color = "3333B2" },
        _ => format,
    };

    /// <summary>Formato tras una declaración (<c>\bfseries</c>, <c>\small</c>, <c>\color{red}</c>).</summary>
    private RunFormat Declare(string name, RunFormat format, ref int next, int end) => Declare(_s, name, format, ref next, end);

    private RunFormat Declare(string s, string name, RunFormat format, ref int next, int end)
    {
        if (name == "color")
        {
            var arguments = LatexLexer.Arguments(s, ref next, end, "om");
            return format with { Color = Color(s, arguments[0], arguments[1]) ?? format.Color };
        }

        if (name == "fontsize")
        {
            var arguments = LatexLexer.Arguments(s, ref next, end, "mm");
            var points = arguments[0] is { } range ? s[range].Trim() : string.Empty;
            points = points.EndsWith("pt", StringComparison.Ordinal) || points.EndsWith("bp", StringComparison.Ordinal) ? points[..^2] : points;
            return double.TryParse(points, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size is > 0 and < 2000 && Pitched(arguments[1]) ? format with { Size = size } : format;

            // La distancia entre líneas que da la orden vale para los párrafos de ese tamaño.
            bool Pitched(Range? given)
            {
                if (given is { } line && (Natural(s[line]) ?? Natural(s[line].Trim() + "pt")) is > 0 and < 4000 and var pitch)
                {
                    _pitches[size] = pitch;
                }

                return true;
            }
        }

        if (_fontFamilies.TryGetValue(name, out var font))
        {
            return format with { Font = font };
        }

        return name switch
        {
            "bfseries" => format with { Bold = true },
            "bf" => new RunFormat(Bold: true, Size: format.Size, Color: format.Color),
            "mdseries" => format with { Bold = false },
            "itshape" or "slshape" => format with { Italic = true },
            "it" or "sl" => new RunFormat(Italic: true, Size: format.Size, Color: format.Color),
            "em" => format with { Italic = !format.Italic },
            "upshape" => format with { Italic = false, SmallCaps = false },
            "scshape" or "sc" => format with { SmallCaps = true },
            "ttfamily" or "tt" => format with { Font = (_monoFont ?? LatexWriter.MonospaceFont) },
            "sffamily" or "sf" => format with { Font = (_sansFont ?? LatexWriter.SansFont) },
            "rmfamily" or "rm" => format with { Font = null },
            "normalfont" => format with { Bold = false, Italic = false, Font = null, SmallCaps = false },
            "normalsize" => format with { Size = null },
            _ => LatexCommands.FontSize(name, _fontSize) is { } size ? format with { Size = size } : format,
        };
    }

    private string? Color(Range? model, Range? value) => Color(_s, model, value);

    private string? Color(string s, Range? model, Range? value) =>
        value is { } v ? ParseColor(model is { } m ? s[m].Trim() : null, s[v].Trim()) : null;

    /// <summary>Color de xcolor en RGB hexadecimal; <c>null</c> si es una mezcla u otro modelo.</summary>
    private string? ParseColor(string? model, string value)
    {
        static string Hex(double[] parts) => string.Concat(parts.Select(p => ((int)Math.Round(Math.Clamp(p, 0, 1) * 255)).ToString("X2", CultureInfo.InvariantCulture)));

        if (model is null)
        {
            return _colors.GetValueOrDefault(value) ?? LatexCommands.Colors.GetValueOrDefault(value) ?? Mixed(value);
        }

        if (model == "HTML")
        {
            return value.Length == 6 && value.All(char.IsAsciiHexDigit) ? value.ToUpperInvariant() : null;
        }

        var numbers = value.Split(',').Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : double.NaN).ToArray();
        return numbers.Any(double.IsNaN) ? null : (model, numbers.Length) switch
        {
            ("rgb", 3) => Hex(numbers),
            ("RGB", 3) => Hex([.. numbers.Select(n => n / 255)]),
            ("gray", 1) => Hex([numbers[0], numbers[0], numbers[0]]),
            ("cmyk", 4) => Hex([.. numbers[..3].Select(n => (1 - n) * (1 - numbers[3]))]),
            _ => null,
        };
    }

    /// <summary>Una mezcla de xcolor: <c>blue!60</c> con blanco, <c>blue!60!black</c> y así seguido.</summary>
    private string? Mixed(string value)
    {
        var parts = value.Split('!', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || Named(parts[0]) is not { } mixed)
        {
            return null;
        }

        for (var i = 1; i < parts.Length; i += 2)
        {
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) || (i + 1 < parts.Length ? Named(parts[i + 1]) : [255, 255, 255]) is not { } other)
            {
                return null;
            }

            var share = Math.Clamp(percent, 0, 100) / 100;
            mixed = [.. mixed.Zip(other, (a, b) => (a * share) + (b * (1 - share)))];
        }

        return string.Concat(mixed.Select(c => ((int)Math.Round(c, MidpointRounding.AwayFromZero)).ToString("X2", CultureInfo.InvariantCulture)));

        double[]? Named(string name) => (_colors.GetValueOrDefault(name) ?? LatexCommands.Colors.GetValueOrDefault(name)) is { Length: 6 } hex ? [.. Convert.FromHexString(hex).Select(c => (double)c)] : null;
    }

    // ---------------------------------------------------------------- Fórmulas

    /// <summary>Dónde empieza el delimitador que cierra una fórmula, o −1 si no está antes de la línea en blanco.</summary>
    private int FormulaEnd(int at, int end, string close)
    {
        while (at < end)
        {
            if (LatexLexer.Is(_s, at, end, close))
            {
                return at;
            }

            if (_s[at] == '\\')
            {
                // «\text{…$x$…}»: el dólar de dentro no cierra la fórmula.
                var name = LatexLexer.Command(_s, at, end, out at);
                if (name is "text" or "mbox" or "hbox" or "textrm" or "textnormal" or "textit" or "textbf" or "textsf" or "texttt" or "textsc" or "textsl" or "textup" or "textmd" or "emph" && at < end && _s[at] == '{' && LatexLexer.CloseBrace(_s, at, end) is > 0 and var brace)
                {
                    at = brace + 1;
                }
            }
            else if (_s[at] == '%')
            {
                at = LatexLexer.Comment(_s, at, end);
            }
            else if (_s[at] == '\n')
            {
                at = LatexLexer.Spaces(_s, at, end, out var paragraph);
                if (paragraph && close[0] == '$')
                {
                    return -1;
                }
            }
            else
            {
                at++;
            }
        }

        return -1;
    }

    /// <summary>
    /// Caracteres que aún se pueden recorrer expandiendo macros en todo el documento. Las que se llaman a sí mismas crecen
    /// sin fin; al agotarlo, las siguientes se quedan sin expandir.
    /// </summary>
    private int _expansionBudget = 5_000_000;

    /// <summary>Expande las macros del usuario en un trozo de LaTeX.</summary>
    private string Expand(string latex, int depth)
    {
        const int limit = 100_000;
        if (_macros.Count == 0 || depth > 20 || latex.Length > Math.Min(limit, _expansionBudget) || !latex.Contains('\\', StringComparison.Ordinal))
        {
            return latex;
        }

        _expansionBudget -= latex.Length;

        var result = new StringBuilder(latex.Length);
        var changed = false;
        for (var at = 0; at < latex.Length;)
        {
            if (latex[at] != '\\')
            {
                result.Append(latex[at++]);
                continue;
            }

            var from = at;
            var name = LatexLexer.Command(latex, at, latex.Length, out at);
            if (!_macros.TryGetValue(name, out var macro))
            {
                result.Append(latex, from, at - from);
                continue;
            }

            var values = LatexLexer.Arguments(latex, ref at, latex.Length, macro.Signature);
            var body = macro.Body;
            for (var i = 0; i < body.Length; i++)
            {
                if (body[i] == '#' && i + 1 < body.Length && char.IsAsciiDigit(body[i + 1]))
                {
                    var n = body[++i] - '1';
                    result.Append(n >= 0 && n < values.Length ? values[n] is { } value ? latex[value] : n == 0 ? macro.Default : string.Empty : string.Empty);
                }
                else
                {
                    result.Append(body[i]);
                }
            }

            // «\R x» no debe quedar como «\mathbbx».
            if (at < latex.Length && char.IsAsciiLetter(latex[at]) && body.Length > 0 && char.IsAsciiLetter(body[^1]) && body.LastIndexOf('\\') is >= 0 and var slash && body.AsSpan(slash + 1).IndexOfAnyExceptInRange('A', 'z') < 0)
            {
                result.Append(' ');
            }

            changed = true;
            if (result.Length > limit)
            {
                return latex;
            }
        }

        return changed ? Expand(result.ToString(), depth + 1) : latex;
    }

    /// <summary>Cierre de una fórmula abierta con una macro (<c>\be … \ee</c>).</summary>
    private (int Content, int End) MacroEnvironmentEnd(string environment, int at, int end)
    {
        while ((at = _s.IndexOf('\\', at, end - at)) >= 0)
        {
            var from = at;
            var name = LatexLexer.Command(_s, at, end, out at);
            if (_formulaMacroEnds.GetValueOrDefault(name) == environment || (name == "end" && Environment(ref at, end) == environment))
            {
                return (from, at);
            }
        }

        return (-1, -1);
    }

    // ---------------------------------------------------------------- Imágenes

    /// <summary>La imagen de un <c>wrapfigure</c> que no tiene nada más; <c>null</c> si lleva leyenda o texto.</summary>
    /// <param name="at">Tras <c>\begin{wrapfigure}</c>.</param>
    private (Image Image, int End)? Wrapped(int at, int end)
    {
        var arguments = LatexLexer.Arguments(_s, ref at, end, "omom");
        var (content, close) = EnvironmentEnd("wrapfigure", at, end);
        if (content < 0 || arguments[1] is not { } side)
        {
            return null;
        }

        Image? image = null;
        while ((at = LatexLexer.Blank(_s, at, content)) < content)
        {
            if (_s[at] != '\\')
            {
                return null;
            }

            var name = LatexLexer.Command(_s, at, content, out at);
            if (image is null && Framed(name, ref at, content) is { } bordered)
            {
                image = bordered;
            }
            else if (name == "includegraphics" && image is null && Command(name, at, ref at, content) is Image found)
            {
                image = found;
            }
            else if (name is "centering" or "vspace")
            {
                LatexLexer.Arguments(_s, ref at, content, name == "vspace" ? "*m" : string.Empty);
            }
            else
            {
                return null;
            }
        }

        return image is null ? null : (image with { Floating = Beside(_s[side]) }, close);
    }

    /// <summary>Un objeto delante o detrás del texto, como lo escribe TeXSync: una imagen en su sitio de la página, o un dibujo que se conserva.</summary>
    private (Inline Node, int End)? Layer(int at, int end)
    {
        if (LayerDrawing().Match(_s, at, end - at) is not { Success: true } match || match.Index != at)
        {
            return null;
        }

        double Value(string group) => double.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
        var anchored = match.Groups["anchor"].Success;
        Image Place(Image image) => image with
        {
            Floating = new FloatingPlacement(AnchorFrame.Page, Length.FromPoints(Value("x")), PositionAlignment.None,
                anchored ? AnchorFrame.Paragraph : AnchorFrame.Page, Length.FromPoints((anchored ? LatexWriter.AnchorAscent : 0) - Value("y")), PositionAlignment.None,
                match.Groups["kind"].Value == "DelanteDelTexto" ? TextWrap.InFrontOfText : TextWrap.BehindText),
        };

        var (picture, close) = (match.Groups["picture"], match.Index + match.Length);
        if (!picture.Success)
        {
            var (_, shut) = EnvironmentEnd("tikzpicture", close, end);
            var stop = match.Groups["kind"].Success ? LatexLexer.CloseBrace(_s, _s.IndexOf('{', at), end) + 1 : shut;
            if (stop <= at || shut <= close)
            {
                return stop > at ? (new PreservedInline("tikzpicture", string.Empty), stop) : null;
            }

            // Una forma o un cuadro de texto: lo dibuja LaTeX suelto, con la misma escala, y se pone en su sitio de la página.
            var drawn = DrawingImage(at, stop, isBlock: false, isCertain: true, "\\begin{tikzpicture}[x=1bp,y=-1bp]\n" + _s[close..shut]);
            return drawn is { } shape ? (Place(shape.Image), stop) : null;
        }

        if (match.Groups["kind"].Success != match.Groups["close"].Success)
        {
            return null;
        }

        var next = picture.Index;
        var name = LatexLexer.Command(_s, next, close, out next);
        return (Framed(name, ref next, close) ?? Command(name, picture.Index, ref next, close)) switch
        {
            Image image => (Place(image), close),
            var other => (other, close),
        };
    }

    [GeneratedRegex(@"\G(?:\\(?<kind>DetrasDelTexto|DelanteDelTexto)\s*\{%?\s*)?\\begin\{tikzpicture\}\[remember picture,overlay,shift=\{\(\[xshift=(?<x>-?[\d.]+)bp,yshift=(?<y>-?[\d.]+)bp\]current page\.north west(?<anchor> \|- \\Ancla)?\)\},x=1bp,y=-1bp\]\s*(?:\\node\[anchor=north west,inner sep=0pt\] at \(0,0\) \{(?<picture>(?:\\ConMarco\{\w+\}\{[^{}]*\}\{)?\\includegraphics\[[^\]]*\]\{[^{}]*\}(?:(?<=\\ConMarco[^;]*)\})?)\};\s*\\end\{tikzpicture\}(?<close>\})?)?")]
    private static partial Regex LayerDrawing();

    /// <summary>
    /// Una imagen con una línea alrededor: <c>\fbox{\includegraphics…}</c> y sus variantes, o como la escribe TeXSync. <c>null</c>, sin
    /// mover <paramref name="next"/>, si la caja lleva otra cosa.
    /// </summary>
    /// <param name="next">Tras el nombre de la orden; pasa al final de la caja.</param>
    private Image? Framed(string name, ref int next, int end)
    {
        var before = name switch { "fbox" => string.Empty, "frame" when _kind != DocumentKind.Presentation => string.Empty, "framebox" => "oo", "fcolorbox" => "omm", LatexWriter.FrameCommand => "mm", _ => null };
        if (before is null)
        {
            return null;
        }

        var at = next;
        var arguments = LatexLexer.Arguments(_s, ref at, end, before);
        var brace = LatexLexer.Blank(_s, at, end);
        if (brace >= end || _s[brace] != '{' || LatexLexer.CloseBrace(_s, brace, end) is not (> 0 and var close))
        {
            return null;
        }

        at = LatexLexer.Blank(_s, brace + 1, close);
        if (at >= close || _s[at] != '\\' || LatexLexer.Command(_s, at, close, out var inside) != "includegraphics"
            || Command("includegraphics", at, ref inside, close) is not Image image || LatexLexer.Blank(_s, inside, close) != close)
        {
            return null;
        }

        next = close + 1;
        var (color, width) = name switch
        {
            "fcolorbox" => (Color(arguments[0], arguments[1]), 0.4),
            LatexWriter.FrameCommand => (arguments[0] is { } hex ? ParseColor("HTML", _s[hex].Trim()) : null, arguments[1] is { } thick ? Measure(_s[thick]) ?? 0.4 : 0.4),
            _ => (null, 0.4),
        };
        return (Image)image.WithFrame(new PictureFrame(name, color ?? "000000", width));
    }

    /// <summary>Lado del <c>wrapfigure</c> que se está leyendo, si lleva leyenda.</summary>
    private string? _wrapSide;

    private static FloatingPlacement Beside(string side) =>
        new(AnchorFrame.Column, null, side.Trim().ToLowerInvariant() is "l" or "i" ? PositionAlignment.Start : PositionAlignment.End,
            AnchorFrame.Paragraph, Length.Zero, PositionAlignment.None, TextWrap.Square);

    /// <summary>¿No queda más que comentarios hasta el final o hasta la línea en blanco?</summary>
    private bool OnlyComments(int at, int end)
    {
        while (at < end)
        {
            if (_s[at] == '%')
            {
                at = LatexLexer.Comment(_s, at, end);
                continue;
            }

            if (!LatexLexer.IsSpace(_s[at]))
            {
                return false;
            }

            at = LatexLexer.Spaces(_s, at, end, out var paragraph);
            if (paragraph)
            {
                return true;
            }
        }

        return true;
    }

    private Inline Picture(string options, string path)
    {
        // De un PDF de varias páginas se muestra la de page=, como LaTeX: es otra imagen, con su propio recurso.
        var page = SplitOptions(options).Where(o => o.Key == "page").Select(o => int.TryParse(o.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 1).LastOrDefault(1);
        if (FindFigure(path) is not { } figure || LatexFigures.PixelSize(figure.Bytes.Span, figure.ContentType == "application/pdf" ? Math.Max(page, 1) : 1) is not { } pixels)
        {
            return new PreservedInline("includegraphics", "[" + path + "]");
        }

        var natural = (Width: pixels.Width * 72 / pixels.Dpi, Height: pixels.Height * 72 / pixels.Dpi);
        double? width = null;
        double? height = null;
        var scale = 1d;
        double[]? trim = null;
        var clip = false;
        foreach (var (key, value) in SplitOptions(options))
        {
            switch (key)
            {
                case "width":
                    width = Measure(value);
                    break;
                case "height" or "totalheight":
                    height = Measure(value);
                    break;
                case "scale" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) && factor > 0:
                    scale = factor;
                    break;
                case "trim" when value.Trim('{', '}', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is { Length: 4 } sides:
                    trim = [.. sides.Select(side => Measure(char.IsAsciiLetter(side[^1]) ? side : side + "bp") ?? 0)]; // Izquierda, abajo, derecha y arriba.
                    break;
                case "clip":
                    clip = value.Trim() is not "false";
                    break;
            }
        }

        ImageCrop? crop = null;
        if (clip && trim is [var left, var bottom, var right, var top] && left + right < natural.Width && bottom + top < natural.Height && trim.Any(side => side != 0))
        {
            crop = new ImageCrop(left / natural.Width, top / natural.Height, right / natural.Width, bottom / natural.Height);
            natural = (natural.Width - left - right, natural.Height - bottom - top);
        }

        var ratio = natural.Height / natural.Width;
        var shown = (width, height) switch
        {
            ({ } w, { } h) => (w, h),
            ({ } w, null) => (w, w * ratio),
            (null, { } h) => (h / ratio, h),
            _ => (natural.Width * scale, natural.Height * scale),
        };
        if (shown.Item2 > _textHeight * 0.9)
        {
            // Más alta que la página: pasa con las de una columna estrecha, que aquí es la página entera. Se cortaría.
            var fit = _textHeight * 0.9 / shown.Item2;
            shown = (shown.Item1 * fit, shown.Item2 * fit);
        }

        page = figure.ContentType == "application/pdf" ? Math.Max(page, 1) : 1;
        var id = page == 1 ? path : path + "#page=" + page.ToString(CultureInfo.InvariantCulture);
        if (!_source.Images.ContainsKey(id))
        {
            _resources = new ResourceSet(_resources.Ids.Select(i => (i, _resources.Find(i)!)).Append((id, new Resource(figure.ContentType, figure.Bytes.ToArray()) { Page = page }))
                .DistinctBy(r => r.Item1).ToDictionary(r => r.Item1, r => r.Item2).ToImmutableDictionary());
            _source.Images[id] = path;
        }

        return new Image(id, Length.FromPoints(Math.Max(1, shown.Item1)), Length.FromPoints(Math.Max(1, shown.Item2)), Crop: crop);
    }

    /// <summary>Medida de LaTeX en puntos: <c>5cm</c>, <c>0.8\textwidth</c>; <c>null</c> si no se entiende.</summary>
    private double? Measure(string value)
    {
        value = value.Trim();
        var i = 0;
        while (i < value.Length && (char.IsAsciiDigit(value[i]) || value[i] is '.' or '-' or '+'))
        {
            i++;
        }

        var number = 1d;
        if (i > 0 && !double.TryParse(value[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out number))
        {
            return null;
        }

        var unit = value[i..].Trim();
        double? factor = unit switch
        {
            "pt" => 72 / 72.27,
            "bp" => 1,
            "cm" => 72 / 2.54,
            "mm" => 72 / 25.4,
            "in" => 72,
            "pc" => 12,
            "em" => _fontSize,
            "ex" => _fontSize * 0.43,
            "\\textwidth" => _box ?? _textWidth,
            "\\linewidth" or "\\columnwidth" or "\\hsize" => LineWidth,
            "\\textheight" => _textHeight,
            "\\paperwidth" => _page.Width.Points,
            "\\paperheight" => _page.Height.Points,
            _ => null,
        };
        return i == 0 && unit.Length > 0 && unit[0] != '\\' ? null : number * factor;
    }
}
