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
    private const double UnnoticedByHeading = 2.5;

    /// <summary>
    /// Se escribe un artículo entero que debe ocupar lo mismo que en Word; en un <c>.tex</c> abierto o en beamer mandan su
    /// clase y su tema.
    /// </summary>
    private bool ImitatesWord => Source is null && !_isBeamer;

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

    private ParagraphAlignment AlignmentOf(Paragraph paragraph) => paragraph.Alignment ?? _styles.Resolve(paragraph).Alignment;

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

    /// <summary>El estilo del párrafo con el tamaño y la fuente que lleva todo su texto.</summary>
    private ParagraphStyle Uniform(Paragraph paragraph)
    {
        var style = _styles.Resolve(paragraph);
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
    /// Lo que va delante de un párrafo: el espacio que lo separa del anterior, si no es el de todos, y su interlineado,
    /// que sigue así hasta que otro lo cambia.
    /// </summary>
    /// <param name="follows">Es un elemento de lista que va detrás de otro de la misma.</param>
    private void Approach(StringBuilder tex, IReadOnlyList<Block> blocks, int at, bool follows = false)
    {
        var paragraph = (Paragraph)blocks[at];
        var heading = HeadingOf(paragraph) is not null;
        var opens = at == 0 || (blocks[at - 1] is Paragraph && SectionEndingAt(blocks[at - 1]) is { } ended && Sections[ended + 1].Start != SectionStart.Continuous);
        var gap = SpaceBetween(blocks, at) + _emptyLines;
        _emptyLines = 0;
        if (opens)
        {
            // LaTeX quita el espacio al empezar una página, salvo el de \vspace*, tras el que añade el de los párrafos.
            var space = heading ? 0 : gap - ParagraphSkip - TopSkip;
            tex.Append(space > Unnoticed ? Invariant($"\\vspace*{{{Number(space)}pt}}\n") : string.Empty);
        }
        else
        {
            // Los títulos ya llevan el suyo, encima y debajo.
            var given = heading ? SpaceOverHeading(_styles.Resolve(paragraph)) : ParagraphSkip;
            given += blocks[at - 1] is Paragraph before && HeadingOf(before) is not null ? SpaceUnderHeading(_styles.Resolve(before)) - ParagraphSkip : 0;
            given += follows ? ItemSkip : 0;
            var near = heading || (blocks[at - 1] is Paragraph above && HeadingOf(above) is not null);
            tex.Append(Math.Abs(gap - given) > (near ? UnnoticedByHeading : Unnoticed) ? Invariant($"\\vspace{{{Number(gap - given)}pt}}\n") : string.Empty);
        }

        var style = Uniform(paragraph);
        if (!heading && Math.Abs(style.FontSize - BaseSize) < 0.25)
        {
            Stretch(tex, LinePitch(style) / BaseLine);
        }
    }

    /// <summary>Lo mismo antes de una tabla, con el interlineado de su primer párrafo.</summary>
    private void ApproachTable(StringBuilder tex, Table table)
    {
        tex.Append(_emptyLines > Unnoticed ? Invariant($"\\vspace{{{Number(_emptyLines)}pt}}\n") : string.Empty);
        _emptyLines = 0;
        if (table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks).OfType<Paragraph>().FirstOrDefault(p => p.PlainText.Trim().Length > 0) is { } first && Uniform(first) is var style)
        {
            Stretch(tex, LinePitch(style) / (Math.Abs(style.FontSize - BaseSize) < 0.25 ? BaseLine : style.FontSize * BaseLine / BaseSize));
        }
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
            .OrderBy(g => g.Key).Select(g => (Level: g.Key, Left: _styles.Resolve(g.First()).LeftIndent)).ToList();
        if (margins.Count == 0)
        {
            return;
        }

        tex.Append(Invariant($"\\setlist{{topsep=0pt,partopsep=0pt,itemsep={Number(ItemSkip)}pt,parsep={Number(ParagraphSkip)}pt}}\n"));
        var outer = 0d;
        foreach (var (level, left) in margins)
        {
            if (left - outer > 6)
            {
                tex.Append(Invariant($"\\setlist[{level + 1}]{{leftmargin={Number(left - outer)}pt}}\n"));
            }

            outer = left;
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

    private double SpaceBetween(IReadOnlyList<Block> blocks, int at)
    {
        var paragraph = (Paragraph)blocks[at];
        var previous = at > 0 ? blocks[at - 1] as Paragraph : null;
        return _styles.SpaceAbove(previous, paragraph) + (previous is null ? 0 : _styles.SpaceBelow(previous, paragraph));
    }

    private double SpaceOverHeading(ParagraphStyle style) => Math.Max(style.SpaceBefore, Normal.SpaceAfter);

    private static double SpaceUnderHeading(ParagraphStyle style) => style.SpaceAfter;

    /// <summary>Altura de la primera línea de una página: con ella y sin contar lo que baja la última caben las mismas líneas que en Word.</summary>
    private double TopSkip => _topSkip ??= Prevailing(p => Math.Round(LinePitch(_styles.Resolve(p)), 1)) is > 0 and var pitch
        ? Math.Round(pitch - (0.22 * Normal.FontSize), 1) : ClassSize;

    private double? _topSkip;

    /// <summary>
    /// Un párrafo vacío es una línea en blanco: se suma al espacio del siguiente. <c>false</c> si el párrafo tiene algo
    /// o cierra una sección.
    /// </summary>
    private bool SkipEmpty(IReadOnlyList<Block> blocks, int at)
    {
        if (blocks[at] is not Paragraph { Section: null } paragraph || HeadingOf(paragraph) is not null || _styles.ListOf(paragraph) is not null
            || (paragraph.Format.PageBreakBefore ?? _styles.Resolve(paragraph).PageBreakBefore) || !paragraph.Inlines.All(i => i is TextRun { Field: null } run && string.IsNullOrWhiteSpace(run.Text) && run.Text.AsSpan().IndexOfAny('\f', '\v') < 0))
        {
            return false;
        }

        _emptyLines += SpaceBetween(blocks, at) + LinePitch(Uniform(paragraph));
        return true;
    }

    /// <summary>Las declaraciones que dan a un párrafo lo que tiene distinto del texto corriente; vacío si nada.</summary>
    private string Declarations(Paragraph paragraph, ParagraphStyle style, bool inTable)
    {
        var tex = new StringBuilder();
        tex.Append((AlignmentOf(paragraph), IsRagged && !inTable) switch
        {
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
            tex.Append(Invariant($"\\fontsize{{{Number(style.FontSize)}}}{{{Number(LinePitch(style) / _stretch)}}}\\selectfont"));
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

        if (_isBeamer)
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
        if (!HasClassSize)
        {
            tex.Append(Invariant($"\\makeatletter\\renewcommand{{\\normalsize}}{{\\@setfontsize\\normalsize{{{Number(BaseSize)}}}{{{Number(BaseLine)}}}}}\\makeatother\\normalsize\n"));
        }

        if (stretch != 1)
        {
            tex.Append(Invariant($"\\setstretch{{{Number3(stretch)}}}\n"));
        }

        tex.Append(IsRagged ? "\\raggedright\n" : string.Empty);
        tex.Append(Invariant($"\\setlength{{\\parindent}}{{{Number(Normal.FirstLineIndent)}bp}}\n\\setlength{{\\parskip}}{{{Number(ParagraphSkip)}pt}}\n"));
        tex.Append("% Los saltos de página caen como en Word: las mismas líneas por página y ninguna viuda ni huérfana.\n");
        tex.Append(Invariant($"\\setlength{{\\topskip}}{{{Number(TopSkip)}pt}}\n\\makeatletter\\setlength{{\\maxdepth}}{{0pt}}\\setlength{{\\@maxdepth}}{{0pt}}\\makeatother\n"));
        tex.Append("\\raggedbottom\\widowpenalty=10000\\clubpenalty=10000\n");
        if (!_document.Hyphenation.Automatic)
        {
            tex.Append("\\hyphenpenalty=10000\\exhyphenpenalty=10000\\tolerance=9000\\emergencystretch=3em % Word no divide palabras.\n");
        }

        if (_packages.Exists(p => p.Name == "longtable"))
        {
            tex.Append(Invariant($"\\setlength{{\\LTpre}}{{{Number(ParagraphSkip)}pt}}\\setlength{{\\LTpost}}{{0pt}}\n"));
        }
    }

    /// <summary>El aspecto de los títulos que usa el documento, con <c>titlesec</c>.</summary>
    private void WriteHeadingStyles(StringBuilder tex)
    {
        foreach (var level in _document.Blocks.OfType<Paragraph>().Where(p => p.PlainText.Trim().Length > 0).Select(HeadingOf).OfType<int>().Select(l => Math.Min(l, SectionCommands.Length)).Distinct().Order())
        {
            if (!_styles.Paragraphs.TryGetValue("Heading" + level.ToString(System.Globalization.CultureInfo.InvariantCulture), out var style)
                && _document.Blocks.OfType<Paragraph>().FirstOrDefault(p => HeadingOf(p) == level) is { } first)
            {
                style = _styles.Resolve(first.StyleId);
            }

            if (style is null)
            {
                continue;
            }

            Use("setspace");
            var format = new StringBuilder("\\normalfont\\setstretch{1}");
            format.Append(FontCommand(style.FontFamily)).Append(Invariant($"\\fontsize{{{Number(style.FontSize)}}}{{{Number(LinePitch(style))}}}\\selectfont"));
            format.Append(style.Bold ? "\\bfseries" : string.Empty).Append(style.Italic ? "\\itshape" : string.Empty);
            if (style.Color is { } color && IsColor(color) && color != "000000")
            {
                Use("xcolor");
                format.Append("\\color[HTML]{").Append(color.ToUpperInvariant()).Append('}');
            }

            format.Append(style.Alignment switch { ParagraphAlignment.Center => "\\filcenter", ParagraphAlignment.Right => "\\filleft", _ => "\\filright" });
            var command = "\\" + SectionCommands[level - 1];
            tex.Append("\\titleformat{").Append(command).Append("}{").Append(format).Append("}{\\the").Append(command.AsSpan(1)).Append("}{0.6em}{}\n");
            tex.Append(Invariant($"\\titlespacing{{{command}}}{{{Number(Math.Max(0, style.LeftIndent))}pt}}{{{Number(SpaceOverHeading(style) - ParagraphSkip)}pt}}{{{Number(SpaceUnderHeading(style) - ParagraphSkip)}pt}}\n"));
        }
    }
}
