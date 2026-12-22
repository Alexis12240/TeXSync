using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Lo que el documento define: macros, página, idioma, estilos, encabezados y título.
internal sealed partial class LatexReader
{
    /// <summary>Macro del usuario: la firma de sus argumentos, el valor del opcional y su cuerpo.</summary>
    private sealed record Macro(string Signature, string Default, string Body);

    private readonly Dictionary<string, Macro> _macros = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _formulaMacros = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _formulaMacroEnds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _colors = new(StringComparer.Ordinal);
    private readonly HashSet<string> _references = new(StringComparer.Ordinal);

    /// <summary>Etiqueta de cada <c>\bibitem[Etiqueta]{clave}</c>: con natbib, <c>Autor et al.(2010)Autor, Otro y Otro</c>.</summary>
    private readonly Dictionary<string, string> _bibLabels = new(StringComparer.Ordinal);

    /// <summary>Se carga natbib, y si es con números (<c>numbers</c>, <c>super</c> o <c>\setcitestyle{numbers}</c>).</summary>
    private bool _natbib, _natbibNumbers;

    /// <summary>Citas de autor y año, como las pone natbib por defecto: la bibliografía no va numerada.</summary>
    private bool AuthorYear => _natbib && !_natbibNumbers && _bibLabels.Count > 0;
    private readonly Dictionary<string, Theorem> _theorems = new(StringComparer.Ordinal);
    private readonly List<string> _figureFolders = [];
    private int _fontSize = 10;
    private int _numberedLevels = 3;
    private double _parIndent = 15;
    private double _parSkip;
    private double _textWidth = 345;
    private double _textHeight = 550;
    private string? _language;
    private PageSetup _page = PageSetup.Default;

    private (string ContentType, ReadOnlyMemory<byte> Bytes)? FindFigure(string path) => LatexFigures.Find(_source.Directory, _figureFolders, path);

    private static bool IsDefinition(string name) => name is "def" or "gdef" or "edef" or "xdef" or "let";

    /// <summary>Pasa por encima de <c>\def\nombre#1{…}</c> o <c>\let\a=\b</c>.</summary>
    private int SkipDefinition(int at, int end)
    {
        at = LatexLexer.Blank(_s, at, end);
        if (at < end && _s[at] == '\\')
        {
            LatexLexer.Command(_s, at, end, out at);
        }

        var line = at;
        while (line < end && _s[line] is not ('{' or '\n'))
        {
            line++;
        }

        return line < end && _s[line] == '{' && LatexLexer.CloseBrace(_s, line, end) is > 0 and var close ? close + 1 : line;
    }

    /// <summary>Recorre el archivo en busca de lo que se define en él, en el preámbulo o en el cuerpo.</summary>
    private void ReadDefinitions()
    {
        var theoremStyle = "plain";
        for (var at = 0; at < _s.Length;)
        {
            if (_s[at] == '%')
            {
                at = LatexLexer.Comment(_s, at, _s.Length);
                continue;
            }

            if (_s[at] != '\\')
            {
                var next = _s.AsSpan(at).IndexOfAny('\\', '%');
                at = next < 0 ? _s.Length : at + Math.Max(1, next);
                continue;
            }

            var name = LatexLexer.Command(_s, at, _s.Length, out at);
            string Text(Range? range) => range is { } r ? _s[r].Trim() : string.Empty;
            switch (name)
            {
                case "newcommand" or "renewcommand" or "providecommand" or "DeclareRobustCommand":
                    var command = LatexLexer.Arguments(_s, ref at, _s.Length, "*moom");
                    if (command[4] is not null)
                    {
                        var count = int.TryParse(Text(command[2]), out var n) ? Math.Clamp(n, 0, 9) : 0;
                        var optional = command[3] is not null && count > 0;
                        Define(Text(command[1]), new Macro((optional ? "o" : string.Empty) + new string('m', count - (optional ? 1 : 0)), Text(command[3]), Text(command[4])));
                    }

                    break;

                case "DeclareMathOperator":
                    var math = LatexLexer.Arguments(_s, ref at, _s.Length, "*mm");
                    Define(Text(math[1]), new Macro(string.Empty, string.Empty, "\\operatorname" + (math[0] is null ? string.Empty : "*") + "{" + Text(math[2]) + "}"));
                    break;

                case "def" or "gdef" or "edef" or "xdef":
                    var start = LatexLexer.Spaces(_s, at, _s.Length, out _);
                    if (start < _s.Length && _s[start] == '\\')
                    {
                        var defined = LatexLexer.Command(_s, start, _s.Length, out var next);
                        var brace = _s.IndexOf('{', next);
                        if (brace >= 0 && LatexLexer.CloseBrace(_s, brace, _s.Length) is > 0 and var close)
                        {
                            var parameters = _s[next..brace].Trim();
                            // Solo parámetros seguidos: los delimitados (\def\a#1.{…}) son programación de TeX.
                            if (parameters.Replace("#", string.Empty, StringComparison.Ordinal) is var digits && digits.All(char.IsAsciiDigit) && parameters.Length == digits.Length * 2)
                            {
                                Define("\\" + defined, new Macro(new string('m', digits.Length), string.Empty, _s[(brace + 1)..close].Trim()));
                            }

                            at = close + 1;
                        }
                    }

                    break;

                case "let":
                    var alias = LatexLexer.Spaces(_s, at, _s.Length, out _);
                    if (alias < _s.Length && _s[alias] == '\\')
                    {
                        var copy = LatexLexer.Command(_s, alias, _s.Length, out at);
                        alias = LatexLexer.Spaces(_s, at, _s.Length, out _);
                        alias = alias < _s.Length && _s[alias] == '=' ? LatexLexer.Spaces(_s, alias + 1, _s.Length, out _) : alias;
                        if (alias < _s.Length && _s[alias] == '\\' && LatexLexer.Command(_s, alias, _s.Length, out at) is var same && char.IsAsciiLetter(copy[0]) && char.IsAsciiLetter(same[0]) && copy != same)
                        {
                            Define(copy, _macros.GetValueOrDefault(same) ?? new Macro(string.Empty, string.Empty, "\\" + same));
                        }
                    }

                    break;

                case "newtheorem":
                    var theorem = LatexLexer.Arguments(_s, ref at, _s.Length, "*momo");
                    var environment = Text(theorem[1]);
                    var shared = _theorems.GetValueOrDefault(Text(theorem[2])); // Numerado con otro: \newtheorem{lema}[teorema]{Lema}.
                    var title = theorem[3] is { } called ? LatexLexer.PlainText(_s, called.Start.Value, called.End.Value) : environment;
                    _theorems[environment] = new Theorem(title, theorem[0] is not null ? null : shared?.Counter ?? environment, shared?.Within ?? Text(theorem[4]), theoremStyle == "plain");
                    break;

                case "theoremstyle":
                    theoremStyle = Text(LatexLexer.Arguments(_s, ref at, _s.Length, "m")[0]);
                    break;

                case "numberwithin" or "counterwithin":
                    var within = LatexLexer.Arguments(_s, ref at, _s.Length, "*mm");
                    _equationWithin = Text(within[1]) == "equation" ? Text(within[2]) : _equationWithin;
                    break;

                case "setcounter":
                    var counter = LatexLexer.Arguments(_s, ref at, _s.Length, "mm");
                    if (int.TryParse(Text(counter[1]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var level))
                    {
                        (_numberedLevels, _contentsDepth) = Text(counter[0]) switch
                        {
                            "secnumdepth" => (level, _contentsDepth),
                            "tocdepth" => (_numberedLevels, level),
                            _ => (_numberedLevels, _contentsDepth),
                        };
                    }

                    break;

                case "definecolor":
                    var color = LatexLexer.Arguments(_s, ref at, _s.Length, "mmm");
                    if (ParseColor(Text(color[1]), Text(color[2])) is { } rgb)
                    {
                        _colors[Text(color[0])] = rgb;
                    }

                    break;

                case "graphicspath":
                    if (LatexLexer.Arguments(_s, ref at, _s.Length, "m")[0] is { } folders)
                    {
                        _figureFolders.AddRange(_s[folders].Split('{', '}').Select(f => f.Trim()).Where(f => f.Length > 0));
                    }

                    break;

                case "bibitem":
                    var bibitem = LatexLexer.Arguments(_s, ref at, _s.Length, "om");
                    _references.Add(Text(bibitem[1]));
                    if (bibitem[0] is { } shown)
                    {
                        _bibLabels[Text(bibitem[1])] = LatexLexer.PlainText(_s, shown.Start.Value, shown.End.Value);
                    }

                    break;

                case "setcitestyle" or "citestyle":
                    if (LatexLexer.Arguments(_s, ref at, _s.Length, "m")[0] is { } style)
                    {
                        _natbibNumbers = _s[style].Contains("numbers", StringComparison.Ordinal) || _s[style].Contains("super", StringComparison.Ordinal)
                            || (_natbibNumbers && !_s[style].Contains("authoryear", StringComparison.Ordinal));
                    }

                    break;
            }
        }
    }

    private void Define(string name, Macro macro)
    {
        name = name.Trim('\\', ' ', '{', '}');
        // Las órdenes que el lector ya entiende siguen significando lo mismo aunque el documento las retoque.
        if (name.Length == 0 || LatexCommands.Symbols.ContainsKey(name) || LatexCommands.Accents.ContainsKey(name) || LatexCommands.EndParagraph.Contains(name)
            || LatexCommands.TextArguments.Contains(name) || LatexCommands.Declarations.Contains(name) || LatexCommands.Invisible.ContainsKey(name) || name is "begin" or "thepage")
        {
            return;
        }

        // \let\viejo=\eta \def\eta{\ensuremath{\viejo}}: la orden sigue siendo la de siempre.
        if (_macros.Any(m => m.Value.Body == "\\" + name && macro.Body.Contains("\\" + m.Key, StringComparison.Ordinal)))
        {
            return;
        }

        _macros[name] = macro;
        foreach (var (prefix, map) in (ReadOnlySpan<(string, Dictionary<string, string>)>)[("\\begin{", _formulaMacros), ("\\end{", _formulaMacroEnds)])
        {
            if (macro.Body.StartsWith(prefix, StringComparison.Ordinal) && macro.Body.IndexOf('}') is > 0 and var close && LatexCommands.Formulas.ContainsKey(macro.Body[prefix.Length..close]))
            {
                map[name] = macro.Body[prefix.Length..close];
            }
        }
    }

    // ---------------------------------------------------------------- Página y estilos

    private void ReadPreamble(int end)
    {
        var paper = (Width: 612d, Height: 792d);
        var margins = new Dictionary<string, double>(StringComparer.Ordinal);
        var landscape = false;

        void Paper(string option)
        {
            paper = option switch
            {
                "a4paper" or "a4" => (595.3, 841.9),
                "letterpaper" or "letter" => (612, 792),
                "legalpaper" => (612, 1008),
                "a5paper" => (419.5, 595.3),
                "b5paper" => (498.9, 708.7),
                "executivepaper" => (522, 756),
                _ => paper,
            };
            landscape |= option == "landscape";
        }

        void Geometry(string options)
        {
            foreach (var (key, value) in SplitOptions(options))
            {
                Paper(key == "paper" ? value : key);
                if (Measure(value) is { } points && value.Length > 0)
                {
                    foreach (var side in key switch
                    {
                        "margin" => ["left", "right", "top", "bottom"],
                        "hmargin" => ["left", "right"],
                        "vmargin" => ["top", "bottom"],
                        "lmargin" or "inner" => ["left"],
                        "rmargin" or "outer" => ["right"],
                        "tmargin" => ["top"],
                        "bmargin" => ["bottom"],
                        "textwidth" => ["width"],
                        "textheight" => ["height"],
                        _ => (string[])[key],
                    })
                    {
                        margins[side] = points;
                    }
                }
            }
        }

        for (var at = 0; at < end;)
        {
            if (_s[at] == '%')
            {
                at = LatexLexer.Comment(_s, at, end);
                continue;
            }

            if (_s[at] != '\\')
            {
                at++;
                continue;
            }

            var name = LatexLexer.Command(_s, at, end, out at);
            switch (name)
            {
                case "documentclass" or "documentstyle":
                    var declared = LatexLexer.Arguments(_s, ref at, end, "om");
                    var documentClass = declared[1] is { } c ? _s[c].Trim() : string.Empty;
                    if (documentClass == "beamer")
                    {
                        ReadBeamerClass(SplitOptions(declared[0] is { } beamer ? _s[beamer] : string.Empty), margins);
                        break;
                    }

                    foreach (var (option, _) in SplitOptions(declared[0] is { } o ? _s[o] : string.Empty))
                    {
                        _fontSize = option switch { "10pt" => 10, "11pt" => 11, "12pt" => 12, _ => _fontSize };
                        Paper(option);
                        _language ??= Language(option);
                    }

                    if (documentClass is "book" or "report" or "memoir" or "scrbook" or "scrreprt" or "extbook" or "extreport")
                    {
                        _source.HeadingCommands = LatexCommands.BookHeadings;
                        _equationWithin = _equationWithin.Length == 0 ? "chapter" : _equationWithin;
                        // secnumdepth y tocdepth cuentan el capítulo como 0, que aquí es el nivel 1.
                        _numberedLevels += _s.Contains("{secnumdepth}", StringComparison.Ordinal) ? 1 : 0;
                        _contentsDepth += _s.Contains("{tocdepth}", StringComparison.Ordinal) ? 1 : 0;
                    }

                    (_textWidth, _textHeight) = _fontSize switch { 10 => (345, 550), 11 => (360, 541), _ => (390, 548) };
                    break;

                case "usepackage" or "RequirePackage":
                    var package = LatexLexer.Arguments(_s, ref at, end, "om");
                    var names = package[1] is { } p ? _s[p].Split(',', StringSplitOptions.TrimEntries) : [];
                    var packageOptions = package[0] is { } given ? _s[given] : string.Empty;
                    if (names.Contains("geometry"))
                    {
                        Geometry(packageOptions);
                    }

                    if (names.Contains("fullpage"))
                    {
                        Geometry("margin=1in");
                    }

                    if (names.Contains("natbib"))
                    {
                        _natbib = true;
                        _natbibNumbers = SplitOptions(packageOptions).Exists(o => o.Key is "numbers" or "super");
                    }

                    if (names.Contains("parskip"))
                    {
                        (_parIndent, _parSkip) = (0, 6);
                    }

                    if (names.Contains("babel"))
                    {
                        // El idioma principal es el último, salvo que haya main=.
                        foreach (var (key, value) in SplitOptions(packageOptions))
                        {
                            _language = Language(key == "main" ? value : key) ?? _language;
                        }
                    }

                    break;

                case "setbeamersize":
                    ReadBeamerSize(LatexLexer.Arguments(_s, ref at, end, "m")[0] is { } sizes ? _s[sizes] : string.Empty, margins);
                    break;

                case "geometry":
                    Geometry(LatexLexer.Arguments(_s, ref at, end, "m")[0] is { } options ? _s[options] : string.Empty);
                    break;

                case "setmainlanguage" or "setdefaultlanguage":
                    _language = Language(LatexLexer.Arguments(_s, ref at, end, "om")[1] is { } main ? _s[main].Trim() : string.Empty) ?? _language;
                    break;

                case "setlength":
                    var length = LatexLexer.Arguments(_s, ref at, end, "mm");
                    if (length[0] is { } target && length[1] is { } amount)
                    {
                        SetLength(_s[target].Trim('\\', ' '), _s[amount], margins);
                    }

                    break;

                case "parindent" or "parskip" or "textwidth" or "textheight":
                    if (LatexLexer.Arguments(_s, ref at, end, "d")[0] is { } dimension)
                    {
                        SetLength(name, _s[dimension].TrimStart('=', ' '), margins);
                    }

                    break;
            }
        }

        if (landscape)
        {
            paper = (Math.Max(paper.Width, paper.Height), Math.Min(paper.Width, paper.Height));
        }

        (paper.Width, paper.Height) = (margins.GetValueOrDefault("paperwidth", paper.Width), margins.GetValueOrDefault("paperheight", paper.Height));
        var width = margins.GetValueOrDefault("width", _textWidth);
        var height = margins.GetValueOrDefault("height", _textHeight);
        double? Side(string side) => margins.TryGetValue(side, out var value) ? value : null;
        // LaTeX centra la caja de texto de las clases estándar; geometry manda si da los márgenes.
        var left = Side("left") ?? (Side("right") is { } r ? paper.Width - width - r : (paper.Width - width) / 2);
        var right = Side("right") ?? paper.Width - width - left;
        var top = Side("top") ?? (Side("bottom") is { } b ? paper.Height - height - b : (paper.Height - height) / 2);
        var bottom = Side("bottom") ?? paper.Height - height - top;
        (left, right, top, bottom) = (Math.Max(0, left), Math.Max(0, right), Math.Max(0, top), Math.Max(0, bottom));
        var header = Side("headsep") is { } headSep ? top - headSep - margins.GetValueOrDefault("headheight", 12) : Math.Min(36, top / 2);
        var footer = Side("footskip") is { } footSkip ? bottom - footSkip : Math.Max(Math.Min(36, bottom / 2), bottom - 30);
        _textWidth = Math.Max(72, paper.Width - left - right);
        _textHeight = Math.Max(72, paper.Height - top - bottom);
        _page = new PageSetup(
            Length.FromPoints(paper.Width), Length.FromPoints(paper.Height), paper.Width > paper.Height ? PageOrientation.Landscape : PageOrientation.Portrait,
            new PageMargins(Length.FromPoints(top), Length.FromPoints(right), Length.FromPoints(bottom), Length.FromPoints(left), Length.FromPoints(Math.Max(0, header)), Length.FromPoints(Math.Max(0, footer)), Length.Zero));
    }

    private void SetLength(string name, string value, Dictionary<string, double> margins)
    {
        // «6pt plus 2pt» es elástica: cuenta su medida natural.
        if (Measure(value.Split(" plus", 2)[0]) is not { } points)
        {
            return;
        }

        switch (name)
        {
            case "parindent":
                _parIndent = points;
                break;
            case "parskip":
                _parSkip = points;
                break;
            case "textwidth":
                margins["width"] = points;
                break;
            case "textheight":
                margins["height"] = points;
                break;
        }
    }

    private static string? Language(string option) => option switch
    {
        "spanish" or "es" => "es-ES",
        "mexican" or "spanishmx" => "es-MX",
        "english" or "USenglish" or "american" or "usenglish" => "en-US",
        "british" or "UKenglish" or "ukenglish" => "en-GB",
        "french" or "francais" => "fr-FR",
        "german" or "ngerman" => "de-DE",
        "italian" => "it-IT",
        "portuguese" or "portuges" => "pt-PT",
        "brazilian" or "brazil" => "pt-BR",
        "catalan" => "ca-ES",
        "galician" => "gl-ES",
        _ => null,
    };

    private StyleSheet Styles()
    {
        var normal = ParagraphStyle.Default with
        {
            Id = "Normal",
            Name = "Normal",
            FontSize = _fontSize,
            Alignment = ParagraphAlignment.Justify,
            FirstLineIndent = _parIndent,
            SpaceAfter = _parSkip,
            LineSpacing = 1.05,
            Language = _language ?? "en-US",
            Quick = true,
            Priority = 1,
        };
        var styles = ImmutableDictionary.CreateBuilder<string, ParagraphStyle>();
        normal = _kind == DocumentKind.Presentation ? normal with { Alignment = ParagraphAlignment.Left, FontFamily = LatexWriter.SansFont } : normal;
        styles["Normal"] = normal;
        (string Size, double Before, double After)[] headings = [("Large", 15, 10), ("large", 14, 6), ("", 14, 6), ("", 12, 3), ("", 12, 3)];
        for (var level = 1; level <= headings.Length; level++)
        {
            var (size, before, after) = headings[level - 1];
            styles[$"Heading{level}"] = normal with
            {
                Id = $"Heading{level}",
                Name = $"heading {level}",
                FontSize = LatexCommands.FontSize(size, _fontSize) ?? _fontSize,
                Bold = true,
                HeadingLevel = level,
                Alignment = ParagraphAlignment.Left,
                FirstLineIndent = 0,
                SpaceBefore = before,
                SpaceAfter = after,
                KeepWithNext = true,
                Priority = 8 + level,
            };
        }

        var centered = normal with { Alignment = ParagraphAlignment.Center, FirstLineIndent = 0 };
        styles["Title"] = centered with { Id = "Title", Name = "Title", FontSize = LatexCommands.FontSize("LARGE", _fontSize)!.Value, SpaceBefore = 24, SpaceAfter = 14, Priority = 20 };
        styles["Subtitle"] = centered with { Id = "Subtitle", Name = "Subtitle", FontSize = LatexCommands.FontSize("large", _fontSize)!.Value, SpaceAfter = 10, Priority = 21 };
        if (_kind == DocumentKind.Presentation)
        {
            foreach (var (id, style) in Slides.FlowStyles(normal))
            {
                styles[id] = style;
            }
        }

        styles["Caption"] = centered with { Id = "Caption", Name = "caption", SpaceBefore = 8, SpaceAfter = 8, Priority = 35 };

        // El índice: cada nivel más adentro, la página a la derecha y puntos hasta ella salvo en el primero.
        double[] numberWidths = [18, 26, 34, 42, 50];
        for (var level = 1; level <= numberWidths.Length; level++)
        {
            var indent = numberWidths.Take(level - 1).Sum();
            styles[$"TOC{level}"] = normal with
            {
                Id = $"TOC{level}",
                Name = $"toc {level}",
                Bold = level == 1,
                Alignment = ParagraphAlignment.Left,
                LeftIndent = indent,
                FirstLineIndent = 0,
                SpaceBefore = level == 1 ? 10 : 0,
                SpaceAfter = 0,
                Tabs = [new TabStop(indent + numberWidths[level - 1], TabAlignment.Left), new TabStop(_textWidth, TabAlignment.Right, level == 1 ? TabLeader.None : TabLeader.Dot)],
                Priority = 39,
            };
        }

        styles["TableofFigures"] = normal with
        {
            Id = "TableofFigures",
            Name = "table of figures",
            Alignment = ParagraphAlignment.Left,
            LeftIndent = 15,
            FirstLineIndent = 0,
            SpaceAfter = 0,
            Tabs = [new TabStop(38, TabAlignment.Left), new TabStop(_textWidth, TabAlignment.Right, TabLeader.Dot)],
            Priority = 99,
        };
        styles[Fields.ContentsHeading] = styles["Heading1"] with { Id = Fields.ContentsHeading, Name = "TOC Heading", HeadingLevel = null, Priority = 39 };
        styles["FootnoteText"] = normal with { Id = "FootnoteText", Name = "footnote text", FontSize = LatexCommands.FontSize("footnotesize", _fontSize)!.Value, FirstLineIndent = 0, SpaceAfter = 0, Priority = 99 };

        var numbers = Enumerable.Range(0, 9).Select(level => new ListLevel(NumberFormat.Arabic, string.Join('.', Enumerable.Range(1, level + 1).Select(i => "%" + i.ToString(CultureInfo.InvariantCulture))))
        {
            LeftIndent = 0,
            FirstLineIndent = 0,
            Suffix = ListSuffix.Space,
            Legal = true,
        });
        _lists[HeadingList] = new ListDefinition(HeadingList, [.. numbers]);
        _lists[AppendixList] = new ListDefinition(AppendixList, [.. numbers.Select((n, level) => n with { Format = level == 0 ? NumberFormat.UpperLetter : n.Format, Legal = false })]);
        _lists[PartList] = new ListDefinition(PartList, [new ListLevel(NumberFormat.UpperRoman, "%1") { LeftIndent = 0, FirstLineIndent = 0, Suffix = ListSuffix.Space }]);
        return new StyleSheet(styles.ToImmutable(), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = _lists.ToImmutableDictionary() };
    }

    // ---------------------------------------------------------------- Título y encabezados

    /// <summary>Los textos que compone <c>\maketitle</c>, con el estilo de cada uno y su sitio en el archivo.</summary>
    private List<(string Style, Range Range)> TitleParts()
    {
        var parts = new List<(string, Range)>();
        void Include(string style, Range? part)
        {
            if (part is { } range && LatexLexer.Blank(_s, range.Start.Value, range.End.Value) < range.End.Value)
            {
                parts.Add((style, range));
            }
        }

        Include("Title", LastArgument("\\title", _s.Length));
        if (_kind == DocumentKind.Presentation)
        {
            Include("Subtitle", LastArgument("\\subtitle", _s.Length));
        }

        // Las clases de revista dan cada autor y su centro en una orden aparte.
        var people = new List<Range>();
        foreach (var command in (ReadOnlySpan<string>)["\\author", "\\affiliation", "\\affil", "\\address", "\\institute"])
        {
            for (var end = _s.Length; end > 0 && LastArgument(command, end) is { } range; end = _s.LastIndexOf(command, range.Start.Value, StringComparison.Ordinal))
            {
                people.Add(range);
            }
        }

        foreach (var range in people.OrderBy(r => r.Start.Value))
        {
            Include("Subtitle", range);
        }

        Include("Subtitle", LastArgument("\\date", _s.Length));
        return parts;
    }

    /// <summary>El último argumento dado a una orden antes de <paramref name="end"/>, fuera de comentarios.</summary>
    private Range? LastArgument(string command, int end)
    {
        for (var at = _s.LastIndexOf(command, end - 1, StringComparison.Ordinal); at >= 0; at = at == 0 ? -1 : _s.LastIndexOf(command, at - 1, StringComparison.Ordinal))
        {
            var next = at + command.Length;
            var line = at == 0 ? 0 : _s.LastIndexOf('\n', at - 1) + 1;
            if (next < end && !char.IsAsciiLetter(_s[next]) && !_s.AsSpan(line, at - line).Contains('%') && LatexLexer.Arguments(_s, ref next, end, "om")[1] is { } range)
            {
                return range;
            }
        }

        return null;
    }

    /// <summary>Encabezado y pie: los de <c>fancyhdr</c>, o el número de página al pie de las clases estándar.</summary>
    private HeaderSet ReadHeaders(int end)
    {
        var style = LastArgument("\\pagestyle", end) is { } range ? _s[range].Trim() : "plain";
        if (style == "fancy")
        {
            var slots = new Dictionary<(bool Footer, char Side), Range>();
            for (var at = 0; at < end;)
            {
                if (_s[at] != '\\')
                {
                    at = _s[at] == '%' ? LatexLexer.Comment(_s, at, end) : at + 1;
                    continue;
                }

                var name = LatexLexer.Command(_s, at, end, out at);
                if (name is "fancyhead" or "fancyfoot")
                {
                    var arguments = LatexLexer.Arguments(_s, ref at, end, "om");
                    var where = arguments[0] is { } w ? _s[w] : "LCR";
                    foreach (var side in "LCR".Where(s => where.Contains(s, StringComparison.Ordinal)))
                    {
                        if (arguments[1] is { } content)
                        {
                            slots[(name == "fancyfoot", side)] = content;
                        }
                    }
                }
                else if (name is "lhead" or "chead" or "rhead" or "lfoot" or "cfoot" or "rfoot" && LatexLexer.Arguments(_s, ref at, end, "om")[1] is { } content)
                {
                    slots[(name.EndsWith("foot", StringComparison.Ordinal), char.ToUpperInvariant(name[0]))] = content;
                }
            }

            return new HeaderSet(Header: Slot(slots, footer: false), Footer: Slot(slots, footer: true));
        }

        if (style is "empty" or "headings" or "myheadings")
        {
            return HeaderSet.Empty;
        }

        var number = new Paragraph(null, [new TextRun("1") { Field = "PAGE" }]) { Alignment = ParagraphAlignment.Center, Format = new ParagraphFormat(FirstLineIndent: 0) };
        return new HeaderSet(Footer: new HeaderFooter([number]) { Source = _source });
    }

    private HeaderFooter? Slot(Dictionary<(bool Footer, char Side), Range> slots, bool footer)
    {
        var sides = "LCR".Select(side => slots.TryGetValue((footer, side), out var range)
            ? ReadInlines(LatexLexer.Blank(_s, range.Start.Value, range.End.Value), range.End.Value, default, single: true).Inlines.ConvertAll(i => (Inline)i.Node with { Origin = null })
            : []).ToList();
        if (sides.TrueForAll(s => s.Count == 0))
        {
            return null;
        }

        var tabs = new ParagraphFormat(FirstLineIndent: 0) { Tabs = [new TabStop(_textWidth / 2, TabAlignment.Center), new TabStop(_textWidth, TabAlignment.Right)] };
        var inlines = new List<Inline>(sides[0]);
        if (sides[1].Count + sides[2].Count > 0)
        {
            inlines.Add(new TextRun("\t"));
            inlines.AddRange(sides[1]);
        }

        if (sides[2].Count > 0)
        {
            inlines.Add(new TextRun("\t"));
            inlines.AddRange(sides[2]);
        }

        return new HeaderFooter([new Paragraph(null, [.. inlines]) { Alignment = ParagraphAlignment.Left, Format = tabs }]) { Source = _source };
    }
}
