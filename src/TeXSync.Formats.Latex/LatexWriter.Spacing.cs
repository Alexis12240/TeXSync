using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Fuentes, tamaños, interlineado y espacio entre párrafos, para que el PDF de LaTeX ocupe las mismas páginas que Word.
/// Lo que usa casi todo el documento va en el preámbulo; en el cuerpo, solo lo que cambia. No se usa en un <c>.tex</c>
/// abierto, que ya dice cómo se ve.
/// </summary>
internal sealed partial class LatexWriter
{
    /// <summary>Diferencia de espacio que no merece una orden, en puntos.</summary>
    private const double Unnoticed = 0.5;

    /// <summary>La misma diferencia junto a un título, que LaTeX separa de otra manera.</summary>
    private const double UnnoticedByHeading = 1;

    /// <summary>
    /// Se escribe un artículo entero que debe ocupar lo mismo que en Word; en un <c>.tex</c> abierto o en beamer mandan su
    /// clase y su tema.
    /// </summary>
    private bool ImitatesWord => Source is null && (!_isBeamer || _inSlideTable);

    /// <summary>Se escribe una tabla de una diapositiva con diseño, que mide lo que en PowerPoint.</summary>
    private bool _inSlideTable;

    private readonly Dictionary<string, string> _fontCommands = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Interlineado (<c>\setstretch</c>) que hay donde se escribe.</summary>
    private double _stretch = 1;

    /// <summary>Alto de los párrafos vacíos que quedan por escribir: en LaTeX son espacio.</summary>
    private double _emptyLines;

    /// <summary>Tamaño de la letra que ya pone lo que rodea al párrafo, si no es la del documento.</summary>
    private double? _surrounding;

    /// <summary>
    /// El texto corriente: el estilo Normal con la fuente y el tamaño que lleva la mayor parte del documento, que muchas
    /// veces se cambian a mano sin tocar el estilo.
    /// </summary>
    private ParagraphStyle Normal => field ??= FindNormal();

    private ParagraphStyle FindNormal()
    {
        var normal = _styles.Resolve("Normal");
        static IEnumerable<Paragraph> Of(IEnumerable<Block> blocks) => blocks.SelectMany(b => b switch
        {
            Paragraph paragraph => [paragraph],
            Table table => Of(table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks)),
            _ => Enumerable.Empty<Paragraph>(),
        });
        if (!ImitatesWord)
        {
            return normal;
        }

        var shares = Of(_document.Blocks).Where(p => HeadingOf(p) is null).Select(p => (Length: p.PlainText.Trim().Length, Style: Uniform(p))).Where(p => p.Length > 0)
            .GroupBy(p => (Font: p.Style.FontFamily ?? Fonts.Default, Size: p.Style.FontSize)).Select(g => (g.Key, Length: g.Sum(p => p.Length))).OrderByDescending(g => g.Length).ToList();
        var own = shares.Find(s => s.Key == (normal.FontFamily ?? Fonts.Default, normal.FontSize)).Length;
        return shares.Count == 0 || own * 4 > shares.Sum(s => s.Length) ? normal : normal with { FontFamily = shares[0].Key.Font, FontSize = shares[0].Key.Size };
    }

    private string MainFont => Normal.FontFamily ?? Fonts.Default;

    /// <summary>Tamaño de la clase de LaTeX más cercano al del documento, y su distancia entre líneas.</summary>
    private int ClassSize => Normal.FontSize switch { <= 10.5 => 10, <= 11.5 => 11, _ => 12 };

    private double BaseSize => HasClassSize ? ClassSize : Normal.FontSize;

    private double BaseLine => HasClassSize ? LatexCommands.BaseLine(ClassSize) : Normal.FontSize * 1.2;

    private bool HasClassSize => Math.Abs(Normal.FontSize - ClassSize) < 0.25;

    /// <summary>El texto corriente va alineado a la izquierda, que es lo normal en Word; en LaTeX, justificado.</summary>
    private bool IsRagged => _isRagged ??= Prevailing(p => AlignmentOf(p) is ParagraphAlignment.Justify) == false;

    private bool? _isRagged;

    /// <summary>Espacio entre párrafos corrientes (<c>\parskip</c>).</summary>
    private double ParagraphSkip => Normal.ContextualSpacing ? 0 : Math.Max(0, Normal.SpaceAfter);

    private ParagraphAlignment AlignmentOf(Paragraph paragraph) => paragraph.Alignment ?? _styles.Resolve(paragraph, _part).Alignment;

    /// <summary>El valor que tiene la mayor parte del texto corriente del documento.</summary>
    private T? Prevailing<T>(Func<Paragraph, T> value) =>
        _document.Blocks.OfType<Paragraph>().Where(p => HeadingOf(p) is null && AlignmentOf(p) is ParagraphAlignment.Left or ParagraphAlignment.Justify)
            .GroupBy(value).OrderByDescending(g => g.Sum(p => p.PlainText.Length)).Select(g => g.Key).FirstOrDefault();

    /// <summary>Distancia entre las líneas de un párrafo, como la calcula Word.</summary>
    private static double LinePitch(ParagraphStyle style)
    {
        var single = style.FontSize * Fonts.LineHeight(style.FontFamily);
        return style.ExactLineHeight ?? Math.Max(style.MinimumLineHeight ?? 0, single * style.LineSpacing);
    }

    /// <summary>Lo que la primera línea de un párrafo sube de su base; lo que el interlineado añade va debajo del texto.</summary>
    private static double AscentOf(ParagraphStyle style)
    {
        var single = style.FontSize * Fonts.LineHeight(style.FontFamily);
        var ascent = single - (DescentShare * style.FontSize);
        return style.ExactLineHeight is { } exact ? exact - (DescentShare * style.FontSize) : style.MinimumLineHeight is { } least && least > single ? least - single + ascent : ascent;
    }

    /// <summary>Lo que las letras bajan de la línea base, respecto a su tamaño.</summary>
    private const double DescentShare = 0.22;

    /// <summary>El estilo del párrafo con el tamaño y la fuente que lleva todo su texto.</summary>
    private ParagraphStyle Uniform(Paragraph paragraph)
    {
        var style = _styles.Resolve(paragraph, _part);
        var runs = paragraph.Inlines.OfType<TextRun>().Where(r => r.Text.Trim().Length > 0).Select(r => r.Format).ToList();
        if (runs.Count == 0)
        {
            return style;
        }

        var (size, font) = (runs[0].Size, runs[0].Font);
        return style with
        {
            FontSize = size is { } s && runs.TrueForAll(r => r.Size == s) ? s : style.FontSize,
            FontFamily = font is { } f && runs.TrueForAll(r => r.Font == f) ? f : style.FontFamily,
        };
    }

    /// <summary>
    /// Lo que cambia la distancia entre dos párrafos de renglón distinto: LaTeX cuenta el del segundo; Word, lo que baja el del primero
    /// y lo que sube el del segundo.
    /// </summary>
    /// <param name="above">Sin él, hay una tabla.</param>
    private static double Shift(ParagraphStyle? above, ParagraphStyle style) =>
        (above is null ? 0 : LinePitch(above) - AscentOf(above)) + AscentOf(style) - LinePitch(style);

    /// <summary>Lo que se escribe ahora es lo primero de una página.</summary>
    private bool _startsPage = true;

    private bool _hasDisplays;

    /// <summary>Lo que dice el preámbulo de un documento con las medidas de Word: el lector lo reconoce por ello.</summary>
    internal const string BreaksLikeWord = "% Los saltos de página caen como en Word";

    /// <summary>
    /// Lo que va delante de un párrafo: el espacio que lo separa del anterior, si no es el de todos, y su interlineado,
    /// que sigue así hasta que otro lo cambia.
    /// </summary>
    /// <param name="follows">Es un elemento de lista que va detrás de otro de la misma.</param>
    /// <param name="display">Es una ecuación en su propio párrafo, que LaTeX empieza con un renglón vacío.</param>
    /// <param name="heading">Se escribe como título aunque su estilo no lo diga, como el de un índice.</param>
    private void Approach(StringBuilder tex, IReadOnlyList<Block> blocks, int at, bool follows = false, bool display = false, bool heading = false)
    {
        _hasDisplays |= display;
        var paragraph = (Paragraph)blocks[at];
        heading |= HeadingOf(paragraph) is not null;
        var opens = _startsPage || EndsWithBreak(tex);
        var style = Uniform(paragraph);
        var gap = SpaceBetween(blocks, at, opens) + _emptyLines - (display ? _stretch * BaseLine : 0);
        (_emptyLines, _startsPage) = (0, false);
        if (_opensColumns)
        {
            _opensColumns = false;
        }
        else if (opens)
        {
            // LaTeX pone la primera línea a \topskip del borde y quita el espacio de encima, salvo el de \vspace*, que pasa a contar.
            var given = LinePitch(style) + (heading ? SpaceOverHeading(Given(paragraph)) : ParagraphSkip);
            var space = gap + AscentOf(style) - TopSkip;
            tex.Append(Math.Abs(space) > Unnoticed ? Invariant($"\\vspace*{{{Number(space - given)}bp}}\n") : string.Empty);
        }
        else
        {
            // Los títulos ya llevan el suyo, encima y debajo.
            var above = blocks[at - 1] as Paragraph;
            var titled = above is not null && HeadingOf(above) is not null; // Entre dos títulos queda solo el espacio del primero.
            var given = titled ? SpaceUnderHeading(Given((Paragraph)above!)) : heading ? SpaceOverHeading(Given(paragraph)) : ParagraphSkip;
            given += follows ? ItemSkip : 0;
            gap += Shift(above is null ? null : Uniform(above), style);
            var near = heading || titled;
            tex.Append(Math.Abs(gap - given) > (near ? UnnoticedByHeading : Unnoticed) ? Invariant($"\\vspace{{{Number(gap - given)}bp}}\n") : string.Empty);
        }

        if (!heading && Math.Abs(style.FontSize - BaseSize) < 0.25)
        {
            Stretch(tex, LinePitch(style) / BaseLine);
        }
    }

    /// <summary>Lo primero de unas columnas ya tiene encima su espacio.</summary>
    private bool _opensColumns;

    /// <summary>
    /// El espacio antes de unas columnas que siguen al texto de la misma página: dentro, LaTeX lo quitaría. Su primera línea va a
    /// <c>\topskip</c> del borde.
    /// </summary>
    private string ApproachColumns(IReadOnlyList<Block> blocks, int at)
    {
        _opensColumns = true;
        Define("% Las columnas empiezan en la línea base de lo anterior.\n\\AddToHook{env/multicols/before}{\\par\\ifdim\\prevdepth>0pt\\vskip-\\prevdepth\\fi}\\AddToHook{env/multicols*/before}{\\par\\ifdim\\prevdepth>0pt\\vskip-\\prevdepth\\fi}");
        var above = blocks[at - 1] is Paragraph before ? Uniform(before) : null;
        var gap = above is null ? 0 : LinePitch(above) - AscentOf(above) + _styles.SpaceBelow((Paragraph)blocks[at - 1], null);
        gap += blocks[at] is Paragraph first ? SpaceBetween(blocks, at) - (above is null ? 0 : _styles.SpaceBelow((Paragraph)blocks[at - 1], first)) + AscentOf(Uniform(first)) - TopSkip : 0;
        return Math.Abs(gap) > Unnoticed ? Invariant($"\\vspace{{{Number(gap)}bp}}\n") : string.Empty;
    }

    /// <summary>El espacio antes de una tabla, que LaTeX pone justo debajo de las letras del párrafo anterior.</summary>
    private void ApproachTable(StringBuilder tex, IReadOnlyList<Block> blocks, int at)
    {
        var gap = _emptyLines;
        if (_opensColumns)
        {
            _opensColumns = false;
        }
        else if (!_startsPage && at > 0 && blocks[at - 1] is Paragraph above)
        {
            var style = Uniform(above);
            gap += _styles.SpaceBelow(above, null) + LinePitch(style) - AscentOf(style) - (HeadingOf(above) is null ? 0 : SpaceUnderHeading(Given(above)));
            gap -= HeadingOf(above) is null ? ParagraphSkip : 0;
        }

        tex.Append(Math.Abs(gap) > Unnoticed ? Invariant($"\\vspace{(_startsPage ? "*" : string.Empty)}{{{Number(gap)}bp}}\n") : string.Empty);
        (_emptyLines, _startsPage) = (0, false);
    }

    /// <summary>Lo que se añade a <c>\parskip</c> entre dos elementos de una lista: suele ser negativo, porque van juntos.</summary>
    private double ItemSkip => _itemSkip ??= Enumerable.Range(1, Math.Max(0, _document.Blocks.Length - 1))
        .Where(i => _document.Blocks[i] is Paragraph p && _document.Blocks[i - 1] is Paragraph q && ItemOf(p) is { } item && ItemOf(q) == item)
        .Select(i => (double?)(SpaceBetween(_document.Blocks, i) - ParagraphSkip)).FirstOrDefault() ?? 0;

    private double? _itemSkip;

    /// <summary>Las listas con las sangrías de Word y sin más espacio que el de sus párrafos.</summary>
    private void WriteListStyles(StringBuilder tex)
    {
        var margins = _document.Blocks.OfType<Paragraph>().Where(p => ItemOf(p) is not null).GroupBy(p => ItemOf(p)!.Value.Level)
            .OrderBy(g => g.Key).Select(g => (Level: g.Key, Style: _styles.Resolve(g.First()), Aligned: _styles.Lists.GetValueOrDefault(ItemOf(g.First())!.Value.List)?.Level(g.Key)?.Alignment ?? ParagraphAlignment.Left)).ToList();
        if (margins.Count == 0)
        {
            return;
        }

        tex.Append(Invariant($"\\setlist{{topsep=0pt,partopsep=0pt,itemsep={Number(ItemSkip)}bp,parsep={Number(ParagraphSkip)}bp}}\n"));
        var outer = 0d;
        foreach (var (level, style, aligned) in margins)
        {
            if (style.LeftIndent - outer > 6)
            {
                // En Word el número empieza donde la primera línea; en LaTeX acaba junto al texto.
                var label = style.FirstLineIndent < 0 && aligned == ParagraphAlignment.Left ? Invariant($",labelwidth={Number(-style.FirstLineIndent)}bp,labelsep=0pt,align=left") : string.Empty;
                tex.Append(Invariant($"\\setlist[{level + 1}]{{leftmargin={Number(style.LeftIndent - outer)}bp{label}}}\n"));
            }

            outer = style.LeftIndent;
        }
    }

    private void Stretch(StringBuilder tex, double stretch)
    {
        if (Math.Abs(stretch - _stretch) > 0.004)
        {
            Use("setspace");
            _stretch = Math.Round(stretch, 3);
            tex.Append(Invariant($"\\setstretch{{{Number3(_stretch)}}}\n"));
        }
    }

    private static string Number3(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    /// <param name="opens">Empieza página: el anterior no cuenta, salvo que sea un párrafo vacío de la misma.</param>
    private double SpaceBetween(IReadOnlyList<Block> blocks, int at, bool opens = false)
    {
        var paragraph = (Paragraph)blocks[at];
        var previous = at > 0 && !(opens && _emptyLines == 0) ? blocks[at - 1] as Paragraph : null;
        return _styles.SpaceAbove(previous, paragraph) + (previous is null ? 0 : _styles.SpaceBelow(previous, paragraph));
    }

    /// <summary>Lo que LaTeX pone encima de un título tras texto corriente para que quede donde en Word.</summary>
    private double SpaceOverHeading(ParagraphStyle style) => Math.Max(style.SpaceBefore, Normal.SpaceAfter) + Shift(Normal, style);

    private double SpaceUnderHeading(ParagraphStyle style) => style.SpaceAfter + Shift(style, Normal);

    /// <summary>Altura de la primera línea de una página: con ella y sin contar lo que baja la última caben las mismas líneas que en Word.</summary>
    private double TopSkip => _topSkip ??= Prevailing(p => Math.Round(AscentOf(Uniform(p)), 1)) is > 0 and var ascent ? ascent : ClassSize;

    private double? _topSkip;

    /// <summary>
    /// Un párrafo vacío es una línea en blanco: se suma al espacio del siguiente. <c>false</c> si el párrafo tiene algo
    /// o cierra una sección.
    /// </summary>
    private bool SkipEmpty(IReadOnlyList<Block> blocks, int at)
    {
        if (blocks[at] is not Paragraph { Section: null } paragraph || HeadingOf(paragraph) is not null || _styles.ListOf(paragraph) is not null || IsFramed(_styles.Resolve(paragraph))
            || (paragraph.Format.PageBreakBefore ?? _styles.Resolve(paragraph).PageBreakBefore) || !paragraph.Inlines.All(i => i is TextRun { Field: null } run && string.IsNullOrWhiteSpace(run.Text) && run.Text.AsSpan().IndexOfAny('\f', '\v') < 0))
        {
            return false;
        }

        _emptyLines += SpaceBetween(blocks, at, _startsPage) + LinePitch(Uniform(paragraph));
        return true;
    }

    /// <summary>Las declaraciones que dan a un párrafo lo que tiene distinto del texto corriente; vacío si nada.</summary>
    private string Declarations(Paragraph paragraph, ParagraphStyle style, bool inTable)
    {
        var tex = new StringBuilder();
        tex.Append((AlignmentOf(paragraph), IsRagged && !inTable) switch
        {
            var (own, _) when inTable && _columnAlignment == own => string.Empty,
            (ParagraphAlignment.Left, _) when inTable && _columnAlignment is not null => "\\raggedright",
            (ParagraphAlignment.Justify, _) when inTable && _columnAlignment is not null => Justifying(),
            (ParagraphAlignment.Center, _) => "\\centering",
            (ParagraphAlignment.Right, _) => "\\raggedleft",
            (ParagraphAlignment.Left, false) when !inTable => "\\raggedright",
            (ParagraphAlignment.Justify, true) => Justifying(),
            _ => string.Empty,
        });

        if (_styles.ListOf(paragraph) is null && !inTable)
        {
            var alignment = AlignmentOf(paragraph);
            tex.Append(Skip("leftskip", style.LeftIndent, 0, alignment)).Append(Skip("rightskip", style.RightIndent, 0, alignment));
            tex.Append(Skip("parindent", style.FirstLineIndent, alignment is ParagraphAlignment.Center or ParagraphAlignment.Right or ParagraphAlignment.Left && !IsRagged ? 0 : Normal.FirstLineIndent, alignment));
        }

        if (Math.Abs(style.FontSize - (_surrounding ?? BaseSize)) >= 0.25)
        {
            tex.Append(Invariant($"\\fontsize{{{Number(style.FontSize)}bp}}{{{Number(LinePitch(style) / _stretch)}bp}}\\selectfont"));
        }

        tex.Append(FontCommand(style.FontFamily));
        return tex.ToString();
    }

    /// <summary>
    /// La orden que pone una sangría, o vacía si es la que ya hay. <c>\centering</c>, <c>\raggedleft</c> y <c>\raggedright</c> alinean con
    /// espacio elástico en los lados sueltos: la sangría lo conserva.
    /// </summary>
    private static string Skip(string name, double value, double usual, ParagraphAlignment alignment)
    {
        if (Math.Abs(value - usual) < 0.01)
        {
            return string.Empty;
        }

        var loose = (name, alignment) is ("leftskip", ParagraphAlignment.Center or ParagraphAlignment.Right) or ("rightskip", ParagraphAlignment.Center or ParagraphAlignment.Left);
        return Invariant($"\\setlength{{\\{name}}}{{{Number(value)}bp{(loose ? " plus 1fil" : string.Empty)}}}");
    }

    private string Justifying()
    {
        Define("\\providecommand{\\justifying}{\\rightskip=0pt\\relax}");
        return "\\justifying";
    }

    /// <summary>La orden que cambia a una fuente: la familia de LaTeX que le toca o una con su nombre; vacía si es la del documento.</summary>
    private string FontCommand(string? font)
    {
        if (font is null || SameFont(font, MainFont))
        {
            return string.Empty;
        }

        if (Source is not null)
        {
            return Source.FontCommands.GetValueOrDefault(font, string.Empty);
        }

        if (_isBeamer && _placed is null)
        {
            return SameFont(font, MonospaceFont) ? "\\ttfamily" : "\\sffamily"; // La del tema.
        }

        if (!_fontCommands.TryGetValue(font, out var command))
        {
            var letters = string.Concat(font.Where(char.IsAsciiLetter));
            command = SameFont(font, MonospaceFont) ? "\\ttfamily" : SameFont(font, SansFont) ? "\\sffamily" : "\\fuente" + (letters.Length > 0 ? letters : "Propia");
            _fontCommands[font] = command;
        }

        return command;
    }

    private static bool SameFont(string font, string other) =>
        Fonts.WithSubstitutes(font).Contains(other, StringComparer.OrdinalIgnoreCase) || (font.StartsWith("LM ", StringComparison.Ordinal) && Design(font) == Design(other));

    /// <summary>Una letra de LaTeX sin su tamaño óptico: <c>LM Roman 8</c> y <c>LM Roman 12</c> son la misma, y LaTeX elige.</summary>
    private static string Design(string font) => font.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9', ' ');

    /// <summary>El espacio y las medidas propias de un párrafo que se escribe en un <c>.tex</c> abierto.</summary>
    private (string Space, string Declarations) OwnSpacing(ParagraphFormat format, ParagraphAlignment alignment)
    {
        var declarations = new StringBuilder();
        if (format.LineSpacing is { } lines)
        {
            Use("setspace");
            var single = Normal.FontSize * Fonts.LineHeight(Normal.FontFamily);
            declarations.Append(Invariant($"\\setstretch{{{Number3(lines * single / BaseLine)}}}"));
        }

        foreach (var (name, value) in ((string, double?)[])[("leftskip", format.LeftIndent), ("rightskip", format.RightIndent), ("parindent", format.FirstLineIndent)])
        {
            declarations.Append(value is { } points ? Skip(name, points, double.NaN, alignment) : string.Empty);
        }

        return (format.SpaceBefore is { } before && before > ParagraphSkip ? Invariant($"\\vspace{{{Number(before - ParagraphSkip)}pt}}\n") : string.Empty, declarations.ToString());
    }

    // ---------------------------------------------------------------- Preámbulo

    /// <summary>
    /// Las fuentes del documento. Si el equipo no tiene una, otra con el mismo ancho en cada letra; con pdfLaTeX, el
    /// paquete que la trae.
    /// </summary>
    private void WriteFonts(StringBuilder tex)
    {
        static string First(string font, Func<string, string> set)
        {
            var names = Fonts.WithSubstitutes(font).ToList();
            return string.Concat(names.Select(n => "\\IfFontExistsTF{" + n + "}{" + set(n) + "}{")) + new string('}', names.Count);
        }

        var package = PdfPackage(MainFont);
        tex.Append("\\usepackage{iftex}\n\\ifPDFTeX\n  \\usepackage[T1]{fontenc}\n  \\usepackage[utf8]{inputenc}\n  ");
        tex.Append(package is null ? "\\usepackage{lmodern}" : "\\IfFileExists{" + package + ".sty}{\\usepackage{" + package + "}}{\\usepackage{lmodern}}");
        tex.Append(package is not null && PdfFamily(MainFont) is { } family ? "\\renewcommand{\\familydefault}{" + family + "}" : string.Empty).Append('\n');
        foreach (var command in _fontCommands.Values.Where(c => c.StartsWith("\\fuente", StringComparison.Ordinal)).Distinct())
        {
            tex.Append("  \\newcommand{").Append(command).Append("}{}\n");
        }

        tex.Append(PdfSymbols());

        // Sin ligaduras, como Word: así cada palabra mide lo mismo.
        tex.Append("\\else\n  \\usepackage{fontspec}\n  \\defaultfontfeatures[\\rmfamily,\\sffamily]{Ligatures={TeX,NoCommon}}\n");
        if (_document.PlainText.Any(NeedsOtherFont))
        {
            // Como Word, toma de otra fuente las letras que la del documento no tiene.
            tex.Append("  \\ifLuaTeX\n    \\directlua{respaldo = {}}\n");
            foreach (var name in FallbackFonts)
            {
                tex.Append("    \\IfFontExistsTF{").Append(name).Append("}{\\directlua{table.insert(respaldo, '").Append(name).Append(":mode=node;')}}{}\n");
            }

            tex.Append("    \\directlua{luaotfload.add_fallback('respaldo', respaldo)}\n    \\defaultfontfeatures+{RawFeature={fallback=respaldo}}\n    \\defaultfontfeatures+[\\rmfamily,\\sffamily]{RawFeature={fallback=respaldo}}\n  \\fi\n");
        }

        tex.Append("  ").Append(First(MainFont, n => "\\setmainfont{" + n + "}")).Append('\n');
        foreach (var (font, command) in _fontCommands.DistinctBy(p => p.Value))
        {
            tex.Append("  ").Append(command switch
            {
                "\\ttfamily" => First(font, n => "\\setmonofont{" + n + "}"),
                "\\sffamily" => First(font, n => "\\setsansfont{" + n + "}"),
                _ => "\\newcommand{" + command + "}{}" + First(font, n => "\\renewfontfamily{" + command + "}{" + n + "}"),
            }).Append('\n');
        }

        tex.Append("\\fi\n");
    }

    /// <summary>El cuerpo ya escrito, para saber qué signos lleva.</summary>
    private string _hasText = string.Empty;

    /// <summary>Los signos del texto que pdfLaTeX no conoce si no se le dice cómo se hacen, como el menos.</summary>
    private string PdfSymbols() => string.Concat(new[]
    {
        ('−', "-"), ('≤', "\\leq"), ('≥', "\\geq"), ('≠', "\\neq"), ('≈', "\\approx"), ('∞', "\\infty"), ('→', "\\rightarrow"), ('←', "\\leftarrow"), ('↔', "\\leftrightarrow"),
        ('↑', "\\uparrow"), ('↓', "\\downarrow"), ('⇒', "\\Rightarrow"), ('∙', "\\bullet"), ('√', "\\surd"), ('∑', "\\sum"), ('∆', "\\Delta"), ('∈', "\\in"),
    }.Where(s => _hasText.Contains(s.Item1, StringComparison.Ordinal)).Select(s => $"  \\DeclareUnicodeCharacter{{{(int)s.Item1:X4}}}{{\\ensuremath{{{s.Item2}}}}}\n"));

    /// <summary>Fuentes con escrituras que no tienen las de texto latino: las de Windows, las libres y las de macOS.</summary>
    private static readonly string[] FallbackFonts =
    [
        "Yu Mincho", "SimSun", "Malgun Gothic", "Segoe UI", "Leelawadee UI", "Nirmala UI", "Arial Unicode MS", "Noto Serif CJK JP", "Noto Sans CJK JP", "Noto Sans Arabic", "Noto Sans Hebrew", "Noto Sans Devanagari",
        "Noto Sans Thai", "Hiragino Mincho ProN", "Segoe UI Symbol",
    ];

    /// <summary>Letra de una escritura que no es la latina, la griega ni la cirílica.</summary>
    private static bool NeedsOtherFont(char c) => c is >= '\u0530' and < '\u1E00' or >= '\u2E80' and < '\uE000' or >= '\uF900' and < '\uFB00' or >= '\uFB1D' and < '\uFFF0';

    private static string? PdfPackage(string font) => Fonts.WithSubstitutes(font).Select(n => n switch
    {
        "TeX Gyre Termes" => "tgtermes",
        "TeX Gyre Heros" => "tgheros",
        "TeX Gyre Cursor" => "tgcursor",
        "TeX Gyre Pagella" => "tgpagella",
        "TeX Gyre Bonum" => "tgbonum",
        "TeX Gyre Schola" => "tgschola",
        "TeX Gyre Adventor" => "tgadventor",
        "Carlito" => "carlito",
        "Caladea" => "caladea",
        "Gelasio" => "gelasio",
        _ => null,
    }).FirstOrDefault(p => p is not null);

    private static string? PdfFamily(string font) => PdfPackage(font) switch { "tgheros" or "tgadventor" or "carlito" => "\\sfdefault", "tgcursor" => "\\ttdefault", _ => null };

    /// <summary>Cómo se separan las líneas, los párrafos y las páginas en Word.</summary>
    private void WriteSpacing(StringBuilder tex, double stretch)
    {
        // Un punto de Word (bp) es algo mayor que uno de LaTeX (pt): sin esto, los renglones se irían cortando en otra palabra.
        tex.Append(Invariant($"\\makeatletter\\renewcommand{{\\normalsize}}{{\\@setfontsize\\normalsize{{{Number(BaseSize)}bp}}{{{Number(BaseLine)}bp}}}}\\makeatother\\normalsize\n"));

        if (stretch != 1)
        {
            tex.Append(Invariant($"\\setstretch{{{Number3(stretch)}}}\n"));
        }

        tex.Append(IsRagged ? "\\raggedright\n" : string.Empty);
        tex.Append(Invariant($"\\setlength{{\\parindent}}{{{Number(Normal.FirstLineIndent)}bp}}\n\\setlength{{\\parskip}}{{{Number(ParagraphSkip)}bp}}\n"));
        tex.Append(BreaksLikeWord).Append(": las mismas líneas por página y ninguna viuda ni huérfana.\n");
        tex.Append(Invariant($"\\setlength{{\\topskip}}{{{Number(TopSkip)}bp}}\n\\makeatletter\\setlength{{\\maxdepth}}{{0pt}}\\setlength{{\\@maxdepth}}{{0pt}}\\makeatother\n"));
        tex.Append("\\raggedbottom\\widowpenalty=10000\\clubpenalty=10000\n");
        if (!_document.Hyphenation.Automatic)
        {
            tex.Append("\\hyphenpenalty=10000\\exhyphenpenalty=10000\\tolerance=9000\\emergencystretch=3em % Word no divide palabras.\n");
        }

        if (_hasDisplays)
        {
            tex.Append("\\setlength{\\abovedisplayskip}{0pt}\\setlength{\\belowdisplayskip}{0pt}\\setlength{\\abovedisplayshortskip}{0pt}\\setlength{\\belowdisplayshortskip}{0pt}\n");
        }

        if (_centersTables)
        {
            tex.Append("\\setlength{\\topsep}{0pt}\\setlength{\\partopsep}{0pt}\\AddToHook{env/center/before}{\\par\\ifdim\\prevdepth>0pt\\vskip-\\prevdepth\\fi}\\AddToHook{env/center/after}{\\prevdepth=0pt}\n");
        }

        if (_packages.Exists(p => p.Name == "longtable"))
        {
            tex.Append(Invariant($"\\setlength{{\\LTpre}}{{{Number(ParagraphSkip)}bp}}\\setlength{{\\LTpost}}{{0pt}}\n"));
            tex.Append("% Una tabla empieza en la línea base de lo anterior y lo siguiente se mide desde su borde.\n");
            tex.Append("\\AddToHook{env/longtable/before}{\\par\\ifdim\\prevdepth>0pt\\vskip-\\prevdepth\\fi}\\AddToHook{env/longtable/after}{\\prevdepth=0pt}\n");
        }
    }

    /// <summary>El estilo que da su aspecto a los títulos de un nivel.</summary>
    private ParagraphStyle? BuiltInHeading(int level) =>
        _styles.Paragraphs.GetValueOrDefault("Heading" + level.ToString(System.Globalization.CultureInfo.InvariantCulture))
        ?? (_document.Blocks.OfType<Paragraph>().FirstOrDefault(p => HeadingOf(p) == level) is { } first ? _styles.Resolve(first.StyleId) : null);

    /// <summary>El de un título en concreto, que puede cambiar a mano lo que la orden de LaTeX no sabe.</summary>
    private ParagraphStyle Given(Paragraph heading) => BuiltInHeading(HeadingOf(heading) ?? 1) ?? _styles.Resolve(heading);

    /// <summary>El aspecto de los títulos que usa el documento, con <c>titlesec</c>.</summary>
    private void WriteHeadingStyles(StringBuilder tex)
    {
        foreach (var level in _document.Blocks.OfType<Paragraph>().Where(p => p.PlainText.Trim().Length > 0).Select(HeadingOf).OfType<int>().Select(l => Math.Min(l, SectionCommands.Length)).Distinct().Order())
        {
            if (BuiltInHeading(level) is not { } style)
            {
                continue;
            }

            Use("setspace");
            var format = new StringBuilder("\\normalfont\\setstretch{1}\\lineskiplimit=-1em");
            format.Append(style.Text?.SmallCaps == true ? "\\scshape" : string.Empty);
            format.Append(FontCommand(style.FontFamily)).Append(Invariant($"\\fontsize{{{Number(style.FontSize)}bp}}{{{Number(LinePitch(style))}bp}}\\selectfont"));
            format.Append(style.Bold ? "\\bfseries" : string.Empty).Append(style.Italic ? "\\itshape" : string.Empty);
            if (style.Color is { } color && IsColor(color) && color != "000000")
            {
                Use("xcolor");
                format.Append("\\color[HTML]{").Append(color.ToUpperInvariant()).Append('}');
            }

            Warn(style with { Borders = style.Borders with { Bottom = null } });
            format.Append(style.Alignment switch { ParagraphAlignment.Center => "\\filcenter", ParagraphAlignment.Right => "\\filleft", _ => "\\filright" });
            var command = "\\" + SectionCommands[level - 1];
            var (line, room) = HeadingRule(style);
            tex.Append("\\titleformat{").Append(command).Append("}{").Append(format).Append("}{\\the").Append(command.AsSpan(1)).Append(HeadingMark(level - 1)).Append(line).Append('\n');
            tex.Append(Invariant($"\\titlespacing{{{command}}}{{{Number(Math.Max(0, style.LeftIndent))}bp}}{{{Number(SpaceOverHeading(style) - ParagraphSkip)}bp}}{{{Number(SpaceUnderHeading(style) - ParagraphSkip - room)}bp}}\n"));
        }
    }
}
