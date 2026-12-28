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

        public double? Left { get; init; }

        public double? Before { get; init; }

        public double? After { get; init; }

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
                            Mark = label.IndexOf(own, StringComparison.Ordinal) is >= 0 and var number ? LatexLexer.PlainText(label, number + own.Length, label.Length).Trim() : null,
                            Gap = gap.EndsWith("em", StringComparison.Ordinal) && double.TryParse(gap[..^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var ems) ? (0, ems) : Measure(gap) is { } points ? (points, 0) : null,
                        };
                    }

                    _headingLooks[heading] = look;
                }

                return true;

            case "titlespacing":
                var spacing = LatexLexer.Arguments(_s, ref at, end, "*mmmmo");
                double? Points(Range? range) => Text(range) is { } value ? Measure(value.Split(" plus", 2)[0].Split(" minus", 2)[0]) : null;
                if (Text(spacing[1])?.Trim('\\', ' ') is { Length: > 0 } spaced)
                {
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
                var line = LatexLexer.Arguments(_s, ref given, end, "mm")[1] is { } range ? _s[range].Trim().Replace("pt", string.Empty, StringComparison.Ordinal) : string.Empty;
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
                FontFamily = format.Font ?? FontAt(format.Size ?? NormalSize, format.Bold),
            };
        }

        return style with
        {
            LineSpacing = look.Pitch is { } pitch ? Multiple(pitch, style.FontSize, style.FontFamily) : style.LineSpacing,
            Alignment = look.Alignment ?? style.Alignment,
            LeftIndent = look.Left ?? style.LeftIndent,
            SpaceBefore = look.Before is { } before ? Math.Max(0, before + _parSkip - (0.17 * LinePitchOf(style))) : style.SpaceBefore,
            SpaceAfter = look.After is { } after ? Math.Max(0, after + _parSkip + (0.1 * LinePitchOf(style))) : style.SpaceAfter,
        };

        // titlesec pone un puntal en el título: su renglón baja más de lo que baja el de Word.
        static double LinePitchOf(ParagraphStyle style) => style.LineSpacing * style.FontSize * Fonts.LineHeight(style.FontFamily);
    }

    [GeneratedRegex(@"\\@setfontsize\s*\\normalsize\s*\{?([\d.]+)(?:pt)?\}?\s*\{?([\d.]+)")]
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

            default:
                return outer;
        }
    }
}
