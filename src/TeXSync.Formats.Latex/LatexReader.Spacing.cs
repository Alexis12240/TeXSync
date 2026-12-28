using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Fuentes, aspecto de los títulos y medidas de línea y de párrafo.
internal sealed partial class LatexReader
{
    /// <summary>El aspecto de un título que define <c>titlesec</c>; lo que no dice es lo de la clase.</summary>
    private sealed record HeadingLook
    {
        public RunFormat? Format { get; init; }

        /// <summary>Distancia entre sus líneas, en puntos.</summary>
        public double? Pitch { get; init; }

        public ParagraphAlignment? Alignment { get; init; }

        /// <summary>El título no lleva número: la etiqueta de <c>\titleformat</c> no lo pone.</summary>
        public bool Unnumbered { get; init; }

        public double? Left { get; init; }

        public double? Before { get; init; }

        public double? After { get; init; }

        /// <summary>La línea que lleva debajo.</summary>
        public Border? Rule { get; init; }

        /// <summary>Lo que va detrás del número, como un punto; <c>null</c> si no se dice.</summary>
        public string? Mark { get; init; }

        /// <summary>Del número al título: puntos más cuadratines de la letra del título.</summary>
        public (double Points, double Ems)? Gap { get; init; }
    }

    private readonly Dictionary<string, HeadingLook> _headingLooks = new(StringComparer.Ordinal);

    /// <summary>Órdenes que cambian a una fuente (<c>\newfontfamily\titulos{Arial}</c>), con su fuente.</summary>
    private readonly Dictionary<string, string> _fontFamilies = new(StringComparer.Ordinal);

    /// <summary>Altura de la primera línea de una página (<c>\topskip</c>).</summary>
    private double? _topSkip;

    private string? _mainFont, _sansFont, _monoFont;

    /// <summary>Tamaño y distancia entre líneas de <c>\normalsize</c>, si el documento los cambia.</summary>
    private (double Size, double Line)? _normalSize;

    private ParagraphAlignment _alignment = ParagraphAlignment.Justify;

    private double NormalSize => _normalSize?.Size ?? _fontSize;

    private double NormalLine => _normalSize?.Line ?? LatexCommands.BaseLine(_fontSize);

    /// <summary>La distancia entre líneas de cada tamaño dado con <c>\fontsize</c>.</summary>
    private readonly Dictionary<double, double> _pitches = [];

    private double PitchOf(double size) => _pitches.TryGetValue(size, out var pitch) ? pitch : LatexCommands.Pitch(size);

    private bool IsDeclaration(string name) => LatexCommands.Declarations.Contains(name) || _fontFamilies.ContainsKey(name);

    /// <summary>
    /// Interlineado de Word, en veces la línea sencilla de la fuente, que da las mismas líneas que LaTeX con este
    /// <c>\baselinestretch</c>.
    /// </summary>
    private double LineSpacingOf(double stretch) => Multiple(stretch * NormalLine, NormalSize, _mainFont);

    private static double Multiple(double pitch, double size, string? font)
    {
        var multiple = pitch / (size * Fonts.LineHeight(font));
        var plain = Math.Round(multiple * 20) / 20; // 1, 1.15 o 1.5, y no 1.4998.
        return Math.Abs(multiple - plain) < 0.004 ? plain : Math.Round(multiple * 240) / 240; // Word guarda 240 avos de línea.
    }

    /// <summary>Lo que dicen del aspecto las órdenes del preámbulo; <c>false</c>, sin avanzar, si es otra orden.</summary>
    private bool LookCommand(string name, ref int at, int end)
    {
        string? Text(Range? range) => range is { } r ? _s[r].Trim() : null;
        switch (name)
        {
            // La primera es la preferida: las demás, por si falta.
            case "setmainfont" or "setromanfont":
                _mainFont ??= Text(LatexLexer.Arguments(_s, ref at, end, "om")[1]);
                return true;

            case "setsansfont":
                _sansFont ??= Text(LatexLexer.Arguments(_s, ref at, end, "om")[1]);
                return true;

            case "setmonofont":
                _monoFont ??= Text(LatexLexer.Arguments(_s, ref at, end, "om")[1]);
                return true;

            case "newfontfamily" or "renewfontfamily" or "providefontfamily":
                var family = LatexLexer.Arguments(_s, ref at, end, "mom");
                if (Text(family[0])?.Trim('\\', ' ') is { Length: > 0 } command && Text(family[2]) is { Length: > 0 } font)
                {
                    _fontFamilies.TryAdd(command, font);
                    _macros.Remove(command);
                }

                return true;

            case "raggedright" or "justifying":
                _alignment = name == "raggedright" ? ParagraphAlignment.Left : ParagraphAlignment.Justify;
                return true;

            case "titleformat":
                var format = LatexLexer.Arguments(_s, ref at, end, "*mom");
                if (Text(format[1])?.Trim('\\', ' ') is { Length: > 0 } heading && format[3] is { } declared)
                {
                    var look = LookOf(declared, format[0] is not null, _headingLooks.GetValueOrDefault(heading) ?? new HeadingLook());
                    if (format[0] is null)
                    {
                        // El número, con lo que lleve detrás, y su separación del título, que se mide con la letra del título.
                        var rest = LatexLexer.Arguments(_s, ref at, end, "mmmo");
                        var (label, own) = (Text(rest[0]) ?? string.Empty, "\\the" + heading);
                        var gap = Text(rest[1])?.Trim() ?? string.Empty;
                        look = look with
                        {
                            Rule = RuleUnder(rest[3]) is { } under ? under with { Color = under.Color ?? look.Format?.Color } : null,
                            Unnumbered = label.Trim().Length == 0,
                            Mark = label.IndexOf(own, StringComparison.Ordinal) is >= 0 and var number ? LatexLexer.PlainText(label, number + own.Length, label.Length).Trim() : null,
                            Gap = gap.EndsWith("em", StringComparison.Ordinal) && double.TryParse(gap[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ems) ? (0, ems) : Measure(gap) is { } points ? (points, 0) : null,
                        };
                    }

                    _headingLooks[heading] = look;
                }

                return true;

            case "titlecontents":
                ReadContentsLook(ref at, end);
                return true;

            case "DeclareCaptionFont" when LatexLexer.Arguments(_s, ref at, end, "mm") is [{ } named, { } letters]:
                _captionFonts[_s[named].Trim()] = LookOf(letters, keepsBold: false, new HeadingLook());
                return true;

            case "titlespacing":
                var spacing = LatexLexer.Arguments(_s, ref at, end, "*mmmmo");
                double? Points(Range? range) => Text(range) is { } value ? Measure(value.Split(" plus", 2)[0].Split(" minus", 2)[0]) : null;
                if (Text(spacing[1])?.Trim('\\', ' ') is { Length: > 0 } spaced)
                {
                    _indentsFirst |= spacing[0] is null; // Con asterisco, el párrafo que sigue al título no lleva sangría.
                    _headingLooks[spaced] = (_headingLooks.GetValueOrDefault(spaced) ?? new HeadingLook()) with { Left = Points(spacing[2]), Before = Points(spacing[3]), After = Points(spacing[4]) };
                }

                return true;

            default:
                return false;
        }
    }

    private HeadingLook LookOf(Range declarations, bool keepsBold, HeadingLook look)
    {
        var (at, end) = (declarations.Start.Value, declarations.End.Value);
        var format = new RunFormat(Bold: keepsBold);
        while ((at = _s.IndexOf('\\', at, end - at)) >= 0)
        {
            var name = LatexLexer.Command(_s, at, end, out at);
            if (name == "fontsize")
            {
                var given = at;
                var line = LatexLexer.Arguments(_s, ref given, end, "mm")[1] is { } range ? _s[range].Trim().Replace("pt", string.Empty, StringComparison.Ordinal).Replace("bp", string.Empty, StringComparison.Ordinal) : string.Empty;
                look = look with { Pitch = double.TryParse(line, NumberStyles.Float, CultureInfo.InvariantCulture, out var pitch) ? pitch : null };
            }

            look = name switch
            {
                "centering" or "filcenter" => look with { Alignment = ParagraphAlignment.Center },
                "raggedleft" or "filleft" => look with { Alignment = ParagraphAlignment.Right },
                "raggedright" or "filright" => look with { Alignment = ParagraphAlignment.Left },
                _ => look,
            };
            format = IsDeclaration(name) ? Declare(name, format, ref at, end) : format;
        }

        return look with { Format = format };
    }

    /// <summary>
    /// La forma del número de un título, si el documento la cambia (<c>\renewcommand{\thesection}{Capítulo \arabic{section}}</c>), como
    /// el texto de un nivel de lista de Word: <c>Capítulo %1</c>.
    /// </summary>
    private (NumberFormat Format, string Text)? HeadingNumberOf(int level, int depth = 0)
    {
        if (level >= _source.HeadingCommands.Length || depth > 5)
        {
            return null;
        }

        var name = _source.HeadingCommands[level];
        var match = Regex.Match(_s, @"\\renewcommand\*?\s*\{?\\the" + name + @"\}?\s*\{", RegexOptions.None, TimeSpan.FromSeconds(2));
        if (!match.Success || LatexLexer.CloseBrace(_s, match.Index + match.Length - 1, _s.Length) is not (> 0 and var close))
        {
            return null;
        }

        var (format, text) = (NumberFormat.Arabic, _s[(match.Index + match.Length)..close]);
        for (var at = 0; at <= level; at++)
        {
            var (own, mark) = (_source.HeadingCommands[at], "%" + (at + 1).ToString(CultureInfo.InvariantCulture));
            foreach (var (command, value) in (ReadOnlySpan<(string, NumberFormat)>)
                [("arabic", NumberFormat.Arabic), ("alph", NumberFormat.LowerLetter), ("Alph", NumberFormat.UpperLetter), ("roman", NumberFormat.LowerRoman), ("Roman", NumberFormat.UpperRoman)])
            {
                var counter = "\\" + command + "{" + own + "}";
                format = at == level && text.Contains(counter, StringComparison.Ordinal) ? value : format;
                text = text.Replace(counter, mark, StringComparison.Ordinal);
            }

            if (at < level && text.Contains("\\the" + own, StringComparison.Ordinal))
            {
                var outer = HeadingNumberOf(at, depth + 1)?.Text ?? string.Join('.', Enumerable.Range(1, at + 1).Select(i => "%" + i.ToString(CultureInfo.InvariantCulture)));
                text = text.Replace("\\the" + own + "{}", outer, StringComparison.Ordinal).Replace("\\the" + own, outer, StringComparison.Ordinal);
            }
        }

        return text.Contains('\\', StringComparison.Ordinal) ? null : (format, text);
    }

    /// <summary>El estilo de un título con lo que define el documento.</summary>
    private ParagraphStyle Look(ParagraphStyle style, int level)
    {
        if (level > _source.HeadingCommands.Length || !_headingLooks.TryGetValue(_source.HeadingCommands[level - 1], out var look))
        {
            return style;
        }

        if (look.Format is { } format)
        {
            style = style with
            {
                FontSize = format.Size ?? NormalSize,
                Bold = format.Bold,
                Italic = format.Italic,
                Color = format.Color,
                Text = format.SmallCaps ? (style.Text ?? new CharacterLook()) with { SmallCaps = true } : style.Text,
                FontFamily = format.Font ?? FontAt(format.Size ?? NormalSize, format.Bold),
            };
        }

        style = style with
        {
            LineSpacing = look.Pitch is { } pitch ? Multiple(pitch, style.FontSize, style.FontFamily) : style.LineSpacing,
            Alignment = look.Alignment ?? style.Alignment,
            LeftIndent = look.Left ?? style.LeftIndent,
            Borders = look.Rule is { } line ? new BorderSet(Bottom: line) : style.Borders,
        };

        // LaTeX mide de línea base a línea base; Word, de lo que baja un renglón a lo que sube el otro.
        var shift = Drop(style) - Drop(style with { FontSize = NormalSize, LineSpacing = LineSpacingOf(_normalStretch), FontFamily = _mainFont });
        return style with
        {
            SpaceBefore = look.Before is { } before ? Math.Max(0, Math.Round(before + _parSkip + shift, 1)) : style.SpaceBefore,
            SpaceAfter = look.After is { } after ? Math.Max(0, Math.Round(after + _parSkip - (look.Rule is null ? shift : shift - Drop(style)), 1)) : style.SpaceAfter,
        };
    }

    [GeneratedRegex(@"\\@setfontsize\s*\\normalsize\s*\{?([\d.]+)(?:pt|bp)?\}?\s*\{?([\d.]+)")]
    private static partial Regex NormalSizeCommand();

    private void ReadNormalSize(int end)
    {
        if (NormalSizeCommand().Match(_s, 0, end) is { Success: true } match
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size is > 1 and < 200
            && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var line) && line > 1)
        {
            _normalSize = (size, line);
        }
    }

    // ---------------------------------------------------------------- En el cuerpo

    /// <summary>El espacio que pone una orden entre dos párrafos, en puntos; <c>null</c>, sin avanzar, si es otra orden.</summary>
    /// <param name="stays">Se conserva al principio de una página (<c>\vspace*</c>).</param>
    private double? SpaceOf(string name, ref int next, int end, out bool stays)
    {
        stays = false;
        var at = next;
        double? space = null;
        switch (name)
        {
            case "smallskip" or "medskip" or "bigskip":
                return name[0] switch { 's' => 3, 'm' => 6, _ => 12 };

            case "vspace":
                var arguments = LatexLexer.Arguments(_s, ref at, end, "*m");
                stays = arguments[0] is not null;
                space = arguments[1] is { } length ? Measure(_s[length].Split(" plus", 2)[0]) : null;
                break;
        }

        next = space is null ? next : at;
        return space;
    }

    /// <summary>
    /// Suma el espacio de las órdenes que preceden a un párrafo: al suyo, o si acerca los dos párrafos, lo quita del
    /// espacio posterior del anterior.
    /// </summary>
    private Block WithSpace(Block node, double space, bool startsPage, SourceBlock? previous)
    {
        if (node is not Paragraph paragraph)
        {
            return node;
        }

        var after = previous?.Node is Paragraph before ? before.Format.SpaceAfter ?? HeadingStyle(before)?.SpaceAfter ?? _parSkip : _parSkip;
        var own = HeadingStyle(paragraph)?.SpaceBefore;
        var gap = Math.Max(after, own ?? 0) + space + (startsPage ? _topSkip ?? NormalSize : 0);
        if (startsPage || space > 0)
        {
            return paragraph with { Format = paragraph.Format with { SpaceBefore = Math.Round(Math.Max(0, gap), 1) } };
        }

        if (previous?.Node is Paragraph { StyleId: null } closer)
        {
            previous.Node = closer with { Format = closer.Format with { SpaceAfter = Math.Round(Math.Max(0, gap), 1) } };
        }

        return node;
    }

    private ParagraphStyle? HeadingStyle(Paragraph paragraph) =>
        paragraph.StyleId is { } id && id.StartsWith("Heading", StringComparison.Ordinal) ? (_headingStyles ??= Styles().Paragraphs).GetValueOrDefault(id) : null;

    private System.Collections.Immutable.ImmutableDictionary<string, ParagraphStyle>? _headingStyles;

    /// <summary>Sangrías que cambian en el cuerpo (<c>\setlength{\leftskip}{36pt}</c> o <c>\leftskip=36pt</c>); <c>null</c>, sin avanzar, si es otra cosa.</summary>
    private ParagraphFormat? IndentOf(string name, ref int next, int end, ParagraphFormat format)
    {
        var at = next;
        string length, value;
        if (name == "setlength" && LatexLexer.Arguments(_s, ref at, end, "mm") is [{ } target, { } amount])
        {
            (length, value) = (_s[target].Trim('\\', ' '), _s[amount]);
        }
        else if (name is "leftskip" or "rightskip" or "parindent" && LatexLexer.Arguments(_s, ref at, end, "d")[0] is { } dimension)
        {
            (length, value) = (name, _s[dimension].TrimStart('=', ' '));
        }
        else
        {
            return null;
        }

        if (Natural(value) is not { } points)
        {
            return null;
        }

        ParagraphFormat? changed = length switch
        {
            "leftskip" => format with { LeftIndent = points },
            "rightskip" => format with { RightIndent = points },
            "parindent" => format with { FirstLineIndent = points },
            _ => null,
        };
        next = changed is null ? next : at;
        return changed;
    }

    /// <summary>La medida natural de una longitud elástica: «6pt plus 2pt» son 6 pt.</summary>
    private double? Natural(string value) => Measure(value.Split(" plus", 2)[0].Split(" minus", 2)[0]);

    /// <summary>
    /// Sangría francesa de un párrafo: <c>\hangindent=1cm</c>, <c>\hangafter=1</c> o <c>\hangpara{1cm}{1}</c>; <c>null</c>, sin avanzar, si es
    /// otra orden.
    /// </summary>
    private (double Indent, int After)? HangOf(string name, ref int next, int end, (double Indent, int After)? hanging)
    {
        var (indent, after) = hanging ?? (0, 1);
        var at = next;
        switch (name)
        {
            case "hangindent" when LatexLexer.Arguments(_s, ref at, end, "d")[0] is { } dimension && Natural(_s[dimension].TrimStart('=', ' ')) is { } points:
                next = at;
                return (points, after);

            case "hangafter" when HangAfter().Match(_s, at, end - at) is { Success: true } lines:
                next = at + lines.Length;
                return (indent, int.Parse(lines.Groups[1].Value, CultureInfo.InvariantCulture));

            case "hangpara" when LatexLexer.Arguments(_s, ref at, end, "mm") is [{ } given, { } count] && Natural(_s[given]) is { } width
                && int.TryParse(_s[count], NumberStyles.Integer, CultureInfo.InvariantCulture, out var from):
                next = at;
                return (width, from);

            default:
                return null;
        }
    }

    [GeneratedRegex(@"\G\s*=?\s*(-?\d{1,3})\s?")]
    private static partial Regex HangAfter();

    /// <summary>Las sangrías que pone un entorno: <c>adjustwidth</c> de changepage, <c>addmargin</c> de KOMA-Script y <c>hangparas</c> de hanging.</summary>
    private ParagraphFormat IndentOf(string environment, int argument, int end, ParagraphFormat outer)
    {
        double Of(Range? range) => range is { } r && Natural(_s[r]) is { } points ? points : 0;
        var (left, right) = (outer.LeftIndent ?? _leftSkip, outer.RightIndent ?? _rightSkip);
        switch (environment.TrimEnd('*'))
        {
            case "adjustwidth":
                var sides = LatexLexer.Arguments(_s, ref argument, end, "mm");
                return outer with { LeftIndent = left + Of(sides[0]), RightIndent = right + Of(sides[1]) };

            case "addmargin":
                var margins = LatexLexer.Arguments(_s, ref argument, end, "om");
                return outer with { LeftIndent = left + Of(margins[0] ?? margins[1]), RightIndent = right + Of(margins[1]) };

            case "hangparas":
                var hang = Of(LatexLexer.Arguments(_s, ref argument, end, "mm")[0]);
                return outer with { LeftIndent = left + hang, FirstLineIndent = -hang };

            case "bordes" when LatexLexer.Arguments(_s, ref argument, end, "m")[0] is { } drawn:
                return Framed(outer, _s[drawn]);

            default:
                return outer;
        }
    }

    /// <summary>El fondo y los bordes que dice el entorno <c>bordes</c>, el que escribe <see cref="LatexWriter"/> para los de Word.</summary>
    private ParagraphFormat Framed(ParagraphFormat outer, string sides)
    {
        var (borders, fill) = (default(BorderSet), (string?)null);
        foreach (var (key, value) in SplitOptions(sides))
        {
            var parts = value.Split(',', StringSplitOptions.TrimEntries);
            var border = parts is [var thick, var room, var color] && Measure(thick) is { } points ? new Border(BorderStyle.Solid, points, color) { Space = Measure(room) } : (Border?)null;
            (borders, fill) = key switch
            {
                "arriba" => (borders with { Top = border }, fill),
                "derecha" => (borders with { Right = border }, fill),
                "abajo" => (borders with { Bottom = border }, fill),
                "izquierda" => (borders with { Left = border }, fill),
                "fondo" => (borders, value),
                _ => (borders, fill),
            };
        }

        return outer with { Borders = borders.IsEmpty ? null : borders, Shading = fill };
    }

    /// <summary>La línea bajo los títulos: <c>\titlerule[1pt]</c>, con su color, en lo último de <c>\titleformat</c>.</summary>
    private Border? RuleUnder(Range? after)
    {
        if (after is not { } range || TitleRule().Match(_s[range]) is not { Success: true } rule)
        {
            return null;
        }

        var space = _s[range].IndexOf("\\vspace{", StringComparison.Ordinal) is >= 0 and var at && _s[range][(at + 8)..] is var rest ? Measure(rest[..Math.Max(0, rest.IndexOf('}', StringComparison.Ordinal))]) : null;
        return new Border(BorderStyle.Solid, rule.Groups[2].Success ? Measure(rule.Groups[2].Value) ?? 0.4 : 0.4, rule.Groups[1].Success ? rule.Groups[1].Value : null) { Space = Math.Max(1, Math.Round(space ?? 1)) };
    }

    [GeneratedRegex(@"(?:\\color\[HTML\]\{([0-9A-Fa-f]{6})\})?\s*\\titlerule(?:\[([^\]]+)\])?")]
    private static partial Regex TitleRule();

    /// <summary>El aspecto de las entradas de un índice que da <c>\titlecontents</c> de titletoc.</summary>
    /// <param name="Number">Ancho del hueco del número; <c>null</c> si el título va detrás de él.</param>
    /// <param name="Dots">Lleva puntos hasta la página.</param>
    private sealed record ContentsLook(HeadingLook Look, double Left, double Before, double After, double? Number, bool Dots);

    private readonly Dictionary<string, ContentsLook> _contentsLooks = new(StringComparer.Ordinal);

    private void ReadContentsLook(ref int at, int end)
    {
        var given = LatexLexer.Arguments(_s, ref at, end, "*mommmmo");
        if (given[1] is not { } name || given[3] is not { } above || given[4] is not { } label || given[6] is not { } filler)
        {
            return;
        }

        double Amount(string text, string command) =>
            text.IndexOf(command + "{", StringComparison.Ordinal) is >= 0 and var from && text.IndexOf('}', from) is > 0 and var close ? Natural(text[(from + command.Length + 1)..close]) ?? 0 : 0;
        double? number = _s[label].IndexOf("\\makebox[", StringComparison.Ordinal) is >= 0 and var box && _s[label].IndexOf(']', box) is > 0 and var stop ? Measure(_s[label][(box + 9)..stop]) : null;
        _contentsLooks[_s[name].Trim()] = new ContentsLook(LookOf(above, keepsBold: false, new HeadingLook()), given[2] is { } left ? Natural(_s[left]) ?? 0 : 0,
            Amount(_s[above], "\\addvspace"), given[7] is { } below ? Amount(_s[below], "\\addvspace") : 0, number, _s[filler].Contains("{.}", StringComparison.Ordinal));
    }

    /// <summary>El estilo de las entradas de un índice con lo que define el documento.</summary>
    private ParagraphStyle ContentsStyle(ParagraphStyle style, string name)
    {
        if (!_contentsLooks.TryGetValue(name, out var look))
        {
            return style;
        }

        var size = look.Look.Format?.Size ?? NormalSize;
        var right = new TabStop(_textWidth, TabAlignment.Right, look.Dots ? TabLeader.Dot : TabLeader.None);
        return style with
        {
            FontSize = size,
            Bold = look.Look.Format?.Bold ?? false,
            Italic = look.Look.Format?.Italic ?? false,
            Color = look.Look.Format?.Color,
            FontFamily = look.Look.Format?.Font ?? FontAt(size, look.Look.Format?.Bold ?? false) ?? style.FontFamily,
            LineSpacing = look.Look.Pitch is { } pitch ? Multiple(pitch * _normalStretch, size, look.Look.Format?.Font ?? _mainFont) : style.LineSpacing,
            LeftIndent = look.Left,
            SpaceBefore = look.Before,
            SpaceAfter = look.After,
            Tabs = look.Number is { } gap ? [new TabStop(look.Left + gap), right] : [right],
        };
    }
}
