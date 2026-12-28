using System.Collections.Immutable;
using System.Globalization;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

// Lo que el documento define: macros, página, idioma, estilos, encabezados y título.
internal sealed partial class LatexReader
{
    /// <summary>Macro del usuario: la firma de sus argumentos, el valor del opcional y su cuerpo.</summary>
    private sealed record Macro(string Signature, string Default, string Body)
    {
        /// <summary>Dónde está su cuerpo, si es de este archivo.</summary>
        public Range? Source { get; init; }
    }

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

    /// <summary>Sangrías de todo el texto (<c>\leftskip</c> y <c>\rightskip</c> en el preámbulo).</summary>
    private double _leftSkip, _rightSkip;
    private double _parSkip;
    private string? _language;

    /// <summary>La clase, y si <c>\maketitle</c> hace una portada aparte.</summary>
    private string _class = string.Empty;
    private bool _titlePages;

    private (string ContentType, ReadOnlyMemory<byte> Bytes)? FindFigure(string path) =>
        LatexFigures.FindLoose(_source.Loose, path) ?? LatexFigures.Find(_source.Directory, _figureFolders, path);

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
                        Define(Text(command[1]), new Macro((optional ? "o" : string.Empty) + new string('m', count - (optional ? 1 : 0)), Text(command[3]), Text(command[4])) { Source = command[4] });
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
                                Define("\\" + defined, new Macro(new string('m', digits.Length), string.Empty, _s[(brace + 1)..close].Trim()) { Source = (brace + 1)..close });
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

                case "newcolumntype":
                    var column = LatexLexer.Arguments(_s, ref at, _s.Length, "mom");
                    if (column[0] is { } letter && column[2] is { } type)
                    {
                        _columnTypes[Text(letter)] = (int.TryParse(Text(column[1]), out var taken) ? Math.Clamp(taken, 0, 9) : 0, _s[type]);
                    }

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
        ReadNormalSize(end);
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
            if (LookCommand(name, ref at, end) || TableOrder(name, ref at, end) || ListOrder(name, ref at, end, null))
            {
                continue;
            }

            switch (name)
            {
                case "documentclass" or "documentstyle":
                    var declared = LatexLexer.Arguments(_s, ref at, end, "om");
                    var documentClass = _class = declared[1] is { } c ? _s[c].Trim() : string.Empty;
                    _twoSided = documentClass is "book" or "memoir" or "scrbook" or "extbook";
                    _titlePages = documentClass is "book" or "report";
                    if (documentClass == "beamer")
                    {
                        ReadBeamerClass(SplitOptions(declared[0] is { } beamer ? _s[beamer] : string.Empty), _paper.Sides);
                        break;
                    }

                    foreach (var (option, value) in SplitOptions(declared[0] is { } o ? _s[o] : string.Empty))
                    {
                        _twoColumn |= option == "twocolumn";
                        _twoSided = option == "twoside" || (_twoSided && option != "oneside");
                        _titlePages = option == "titlepage" || (_titlePages && option != "notitlepage");
                        _fontSize = option switch { "10pt" => 10, "11pt" => 11, "12pt" => 12, _ => _fontSize };
                        _paper.ApplyPaper(option == "paper" ? value : option);
                        if (option == "BCOR" && Measure(value) is { } binding)
                        {
                            _paper.Sides["bindingoffset"] = binding; // KOMA-Script.
                        }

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

                    Turn(PageOf(_paper)); // Lo que mida en \textwidth antes de geometry.
                    break;

                case "usepackage" or "RequirePackage":
                    var package = LatexLexer.Arguments(_s, ref at, end, "om");
                    var names = package[1] is { } p ? _s[p].Split(',', StringSplitOptions.TrimEntries) : [];
                    var packageOptions = package[0] is { } given ? _s[given] : string.Empty;
                    foreach (var (roman, sans, mono) in names.Select(FontsOf))
                    {
                        (_mainFont, _sansFont, _monoFont) = (_mainFont ?? roman, _sansFont ?? sans, _monoFont ?? mono);
                    }

                    if (names.Contains("geometry"))
                    {
                        _paper.With(packageOptions, this);
                    }

                    if (names.Contains("fullpage"))
                    {
                        _paper.With("margin=1in", this);
                    }

                    if (names.Contains("footmisc") && SplitOptions(packageOptions).Exists(o => o.Key == "perpage"))
                    {
                        _footnotes = _footnotes with { Restart = NoteRestart.EachPage };
                    }

                    _indentsFirst |= names.Contains("indentfirst");
                    if (names.Contains("caption"))
                    {
                        ReadCaptionOptions(packageOptions);
                    }

                    if (names.Contains("enumitem") && SplitOptions(packageOptions).Find(o => o.Key is "nosep" or "noitemsep") is { Key: { } tight })
                    {
                        _listOptions.Add((string.Empty, tight));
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

                    if (names.Contains("setspace"))
                    {
                        foreach (var (key, _) in SplitOptions(packageOptions).Where(o => o.Key.EndsWith("spacing", StringComparison.Ordinal)))
                        {
                            _normalStretch = Spacing(key);
                        }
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

                case "captionsetup":
                    var setup = LatexLexer.Arguments(_s, ref at, end, "*om");
                    if (setup[1] is null && setup[2] is { } captions)
                    {
                        ReadCaptionOptions(_s[captions]);
                    }

                    break;

                case "setbeamersize":
                    ReadBeamerSize(LatexLexer.Arguments(_s, ref at, end, "m")[0] is { } sizes ? _s[sizes] : string.Empty, _paper.Sides);
                    break;

                case "geometry":
                    _paper.With(LatexLexer.Arguments(_s, ref at, end, "m")[0] is { } options ? _s[options] : string.Empty, this);
                    break;

                case "setmainlanguage" or "setdefaultlanguage":
                    _language = Language(LatexLexer.Arguments(_s, ref at, end, "om")[1] is { } main ? _s[main].Trim() : string.Empty) ?? _language;
                    break;

                case "setlength":
                    var length = LatexLexer.Arguments(_s, ref at, end, "mm");
                    if (length[0] is { } target && length[1] is { } amount)
                    {
                        SetLength(_s[target].Trim('\\', ' '), _s[amount], _paper.Sides);
                    }

                    break;

                case "onehalfspacing" or "doublespacing" or "singlespacing" or "setstretch" or "linespread" or "renewcommand":
                    _normalStretch = StretchOf(name, ref at, end) ?? _normalStretch;
                    break;

                case "parindent" or "parskip" or "leftskip" or "rightskip" or "textwidth" or "textheight" or "oddsidemargin" or "evensidemargin" or "topmargin" or "headheight" or "headsep" or "footskip":
                    if (LatexLexer.Arguments(_s, ref at, end, "d")[0] is { } dimension)
                    {
                        SetLength(name, _s[dimension].TrimStart('=', ' '), _paper.Sides);
                    }

                    break;
            }
        }

        Turn(PageOf(_paper));
        _preamblePage = _page;
        _isOurs = _s.Contains(LatexWriter.BreaksLikeWord, StringComparison.Ordinal);
        _indentsFirst |= SpanishLayout || _language == "fr-FR";
    }

    /// <summary>El espacio de los entornos y el de las ecuaciones, si el documento lo cambia.</summary>
    private double? _topSep, _parTopSep, _displaySkip;

    private void SetLength(string name, string value, Dictionary<string, double> margins)
    {
        // «6pt plus 2pt» es elástica: cuenta su medida natural.
        if (Natural(value) is not { } points)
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
            case "topskip":
                _topSkip = points;
                break;
            case "topsep":
                _topSep = points;
                break;
            case "partopsep":
                _parTopSep = points;
                break;
            case "abovedisplayskip":
                _displaySkip = points;
                break;
            case "leftskip":
                _leftSkip = points;
                break;
            case "rightskip":
                _rightSkip = points;
                break;
            case "oddsidemargin" or "evensidemargin" or "topmargin" or "headheight" or "headsep" or "footskip" or "paperwidth" or "paperheight":
                margins[name] = points;
                break;
            case "textwidth":
                margins["width"] = points;
                break;
            case "textheight":
                margins["height"] = points;
                break;
        }
    }

    /// <summary>Leyendas: tamaño, cursiva, negrita de «Figura 1:», distancia a la figura y si van siempre centradas.</summary>
    private double _captionSize { get => field > 0 ? field : NormalSize; set; }

    private bool _captionItalic, _captionLabelBold, _captionLabelItalic, _captionLabelUpright, _centeredCaptions, _indentsFirst;

    private double _captionSkip = 10;

    /// <summary>Las letras de <c>\DeclareCaptionFont</c> y la que usan las leyendas, si es una de esas.</summary>
    private readonly Dictionary<string, HeadingLook> _captionFonts = new(StringComparer.Ordinal);

    private HeadingLook? _captionLook;

    /// <summary>Alineación de las leyendas, si el documento la dice.</summary>
    private ParagraphAlignment? _captionAlignment;

    /// <summary>Las opciones de <c>\captionsetup</c> o del paquete caption.</summary>
    private void ReadCaptionOptions(string options)
    {
        foreach (var (key, value) in SplitOptions(options))
        {
            var looks = value.Split([',', '+'], StringSplitOptions.TrimEntries);
            switch (key)
            {
                case "font" or "font+" or "textfont" or "size":
                    foreach (var look in looks)
                    {
                        if (_captionFonts.TryGetValue(look, out var own))
                        {
                            (_captionSize, _captionItalic, _captionLook) = (own.Format?.Size ?? NormalSize, own.Format?.Italic ?? false, own);
                            continue;
                        }

                        _captionSize = look == "normalsize" ? NormalSize : LatexCommands.FontSize(look, _fontSize) ?? _captionSize;
                        _captionItalic |= look is "it" or "sl";
                        _captionLabelBold |= look == "bf" && key != "textfont";
                    }

                    break;
                case "labelfont" or "labelfont+":
                    var reset = Array.LastIndexOf(looks, "normalfont"); // Anula lo de antes.
                    (_captionLabelBold, _captionLabelItalic) = (Array.LastIndexOf(looks, "bf") > reset, Math.Max(Array.LastIndexOf(looks, "it"), Array.LastIndexOf(looks, "sl")) > reset);
                    _captionLabelUpright = !_captionLabelItalic && (reset >= 0 || looks.Contains("up"));
                    break;
                case "justification":
                    _centeredCaptions = value is "centering" or "Centering";
                    _captionAlignment = value switch { "raggedright" or "RaggedRight" => ParagraphAlignment.Left, "raggedleft" => ParagraphAlignment.Right, "justified" => ParagraphAlignment.Justify, _ => null };
                    break;
                case "skip" or "aboveskip":
                    _captionSkip = Natural(value) ?? _captionSkip;
                    break;
            }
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

    private string Appendix => Word("appendixname", Words.Appendix);

    private StyleSheet Styles()
    {
        var normal = ParagraphStyle.Default with
        {
            Id = "Normal",
            Name = "Normal",
            FontFamily = _mainFont,
            FontSize = NormalSize,
            Alignment = _alignment,
            LeftIndent = _leftSkip,
            RightIndent = _rightSkip,
            FirstLineIndent = _parIndent,
            SpaceAfter = _parSkip,
            LineSpacing = LineSpacingOf(_normalStretch),
            Language = _language ?? "en-US",
            Quick = true,
            Priority = 1,
        };
        var styles = ImmutableDictionary.CreateBuilder<string, ParagraphStyle>();
        normal = _kind == DocumentKind.Presentation ? normal with { Alignment = ParagraphAlignment.Left, FontFamily = LatexWriter.SansFont } : normal;
        styles["Normal"] = normal;
        // Medidas de las clases, en veces el alto de la x.
        var ex = 0.43 * NormalSize;
        List<(string Size, double Before, double After)> headings = [("Large", 3.5 * ex, 2.3 * ex), ("large", 3.25 * ex, 1.5 * ex), ("", 3.25 * ex, 1.5 * ex), ("", 3.25 * ex, 3), ("", 3.25 * ex, 3)];
        if (_source.HeadingCommands[0] == "chapter")
        {
            headings.Insert(0, ("Huge", 50, 40));
            headings.RemoveAt(headings.Count - 1);
        }

        var isKoma = _class.StartsWith("scr", StringComparison.Ordinal);
        for (var level = 1; level <= headings.Count; level++)
        {
            var (size, before, after) = headings[level - 1];
            styles[$"Heading{level}"] = Look(normal with
            {
                Id = $"Heading{level}",
                Name = $"heading {level}",
                FontSize = LatexCommands.FontSize(size, _fontSize) ?? _fontSize,
                FontFamily = isKoma ? _sansFont ?? normal.FontFamily : FontAt(LatexCommands.FontSize(size, _fontSize) ?? _fontSize, bold: true) ?? normal.FontFamily,
                LineSpacing = _kind == DocumentKind.Presentation ? normal.LineSpacing : Multiple(LatexCommands.Pitch(LatexCommands.FontSize(size, _fontSize) ?? _fontSize) * _normalStretch, LatexCommands.FontSize(size, _fontSize) ?? _fontSize, _mainFont),
                Bold = true,
                HeadingLevel = level,
                Alignment = ParagraphAlignment.Left,
                FirstLineIndent = 0,
                SpaceBefore = Math.Round(before + _parSkip, 1),
                SpaceAfter = Math.Round(after + _parSkip, 1),
                KeepWithNext = true,
                Priority = 8 + level,
            }, level);
        }

        var centered = normal with { Alignment = ParagraphAlignment.Center, FirstLineIndent = 0 };
        double PitchedAt(double size) => _kind == DocumentKind.Presentation ? normal.LineSpacing : Multiple(LatexCommands.Pitch(size) * _normalStretch, size, _mainFont);
        styles["Title"] = centered with { Id = "Title", Name = "Title", FontSize = LatexCommands.FontSize("LARGE", _fontSize)!.Value, LineSpacing = PitchedAt(LatexCommands.FontSize("LARGE", _fontSize)!.Value), FontFamily = FontAt(LatexCommands.FontSize("LARGE", _fontSize)!.Value, bold: false) ?? normal.FontFamily, SpaceBefore = 24, SpaceAfter = Math.Round(1.9 * _fontSize, 1), Priority = 20 };
        styles["Subtitle"] = centered with { Id = "Subtitle", Name = "Subtitle", FontSize = LatexCommands.FontSize("large", _fontSize)!.Value, LineSpacing = PitchedAt(LatexCommands.FontSize("large", _fontSize)!.Value), FontFamily = FontAt(LatexCommands.FontSize("large", _fontSize)!.Value, bold: false) ?? normal.FontFamily, SpaceAfter = 10, Priority = 21 };
        if (_kind == DocumentKind.Presentation)
        {
            foreach (var (id, style) in Slides.FlowStyles(normal))
            {
                styles[id] = style;
            }
        }

        styles["Caption"] = centered with
        {
            Id = "Caption",
            Name = "caption",
            FontSize = _captionSize,
            FontFamily = FontAt(_captionSize, bold: false) ?? normal.FontFamily,
            Italic = _captionItalic && !_captionLabelUpright,
            Bold = _captionLook?.Format?.Bold ?? false,
            Color = _captionLook?.Format?.Color ?? normal.Color,
            Alignment = _captionAlignment is { } side && _captionLook is not null ? side : ParagraphAlignment.Center,
            LineSpacing = _captionLook?.Pitch is { } pitch ? Multiple(pitch * _normalStretch, _captionSize, _mainFont) : Multiple(LatexCommands.Pitch(_captionSize) * _lineSpread, _captionSize, _mainFont),
            SpaceBefore = _captionSkip,
            SpaceAfter = 0,
            Priority = 35,
        };

        // El índice: cada nivel más adentro, la página a la derecha y puntos hasta ella salvo en el primero.
        double[] numberWidths = [18, 26, 34, 42, 50];
        for (var level = 1; level <= numberWidths.Length; level++)
        {
            var indent = numberWidths.Take(level - 1).Sum();
            styles[$"TOC{level}"] = ContentsStyle(normal with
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
            }, level <= _source.HeadingCommands.Length ? _source.HeadingCommands[level - 1] : string.Empty);
        }

        styles["TableofFigures"] = ContentsStyle(normal with
        {
            Id = "TableofFigures",
            Name = "table of figures",
            Alignment = ParagraphAlignment.Left,
            LeftIndent = 15,
            FirstLineIndent = 0,
            SpaceAfter = 0,
            Tabs = [new TabStop(38, TabAlignment.Left), new TabStop(_textWidth, TabAlignment.Right, TabLeader.Dot)],
            Priority = 99,
        }, _contentsLooks.ContainsKey("figure") ? "figure" : "table");
        foreach (var (level, first) in new[] { (1, -40), (2, -20), (3, -10) })
        {
            var id = "Index" + level.ToString(CultureInfo.InvariantCulture);
            styles[id] = normal with { Id = id, Name = "index " + level.ToString(CultureInfo.InvariantCulture), Alignment = ParagraphAlignment.Left, LeftIndent = 40, FirstLineIndent = first, SpaceAfter = 0, Priority = 99 };
        }

        styles[Fields.ContentsHeading] = styles["Heading1"] with { Id = Fields.ContentsHeading, Name = "TOC Heading", HeadingLevel = null, Priority = 39 };
        styles["FootnoteText"] = normal with { Id = "FootnoteText", Name = "footnote text", LineSpacing = LineSpacingOf(_lineSpread), FontSize = LatexCommands.FontSize("footnotesize", _fontSize)!.Value, FontFamily = FontAt(LatexCommands.FontSize("footnotesize", _fontSize)!.Value, bold: false) ?? normal.FontFamily, FirstLineIndent = 0, SpaceAfter = 0, Priority = 99 };

        // LaTeX deja un cuadratín entre el número y el título, que sigue debajo de sí mismo si pasa de un renglón.
        var dot = SpanishLayout && !LatexWriter.IsLoaded(_s, "titlesec") ? "." : string.Empty;
        var numbers = Enumerable.Range(0, 9).Select(level =>
        {
            var text = string.Join('.', Enumerable.Range(1, level + 1).Select(i => "%" + i.ToString(CultureInfo.InvariantCulture)));
            var style = styles.GetValueOrDefault($"Heading{level + 1}", normal);
            if (_kind == DocumentKind.Presentation)
            {
                return new ListLevel(NumberFormat.Arabic, text) { LeftIndent = 0, FirstLineIndent = 0, Suffix = ListSuffix.Space, Legal = true };
            }

            if (level == 0 && _source.HeadingCommands[0] == "chapter")
            {
                // «Capítulo 1» va en su renglón: la tabulación llega al margen y el título no cabe detrás.
                var word = Word("chaptername", Words.Chapter);
                return new ListLevel(NumberFormat.Arabic, word + " %1") { Word = word, LeftIndent = 0, FirstLineIndent = 0, Size = LatexCommands.FontSize("huge", _fontSize), Legal = true };
            }

            var indent = style.LeftIndent - normal.LeftIndent;
            var look = level < _source.HeadingCommands.Length ? _headingLooks.GetValueOrDefault(_source.HeadingCommands[level]) : null;
            if (look is { Unnumbered: true })
            {
                return new ListLevel(NumberFormat.None, string.Empty) { LeftIndent = indent, FirstLineIndent = 0, Suffix = ListSuffix.Nothing };
            }

            var mark = look?.Mark ?? dot;
            var gap = look?.Gap is var (points, ems) ? points + (ems * style.FontSize) : style.FontSize;
            var own = HeadingNumberOf(level);
            var (format, shown) = own ?? (NumberFormat.Arabic, text);
            if (look?.Gap is (0, <= 0.75 and > 0 and var spaces) && spaces % 0.25 == 0)
            {
                // Uno, dos o tres espacios, como los de Word.
                return new ListLevel(format, shown + mark + new string(' ', (int)(spaces / 0.25) - 1)) { LeftIndent = indent, FirstLineIndent = 0, Suffix = ListSuffix.Space, Legal = own is null };
            }

            var width = Math.Round(WidthOf(string.Join('.', Enumerable.Repeat("8", level + 1)) + mark, style.FontSize, style.Bold, style.FontFamily) + gap, 1);
            return new ListLevel(format, shown + mark) { LeftIndent = indent + width, FirstLineIndent = -width, Legal = own is null };
        }).ToList();
        if (_source.HeadingCommands[0] == "chapter" && _kind != DocumentKind.Presentation)
        {
            styles["Heading1"] = styles["Heading1"] with { Tabs = [new TabStop(_textWidth, TabAlignment.Left)] };
        }

        _lists[HeadingList] = new ListDefinition(HeadingList, [.. numbers]);
        _lists[AppendixList] = new ListDefinition(AppendixList, [.. numbers.Select((n, level) => n with { Format = level == 0 ? NumberFormat.UpperLetter : n.Format, Legal = false, Word = n.Word is null ? null : Appendix, Text = n.Word is null ? n.Text : Appendix + " %1" })]);
        _lists[PartList] = new ListDefinition(PartList, [new ListLevel(NumberFormat.UpperRoman, "%1") { LeftIndent = 0, FirstLineIndent = 0, Suffix = ListSuffix.Space }]);
        return new StyleSheet(styles.ToImmutable(), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = _lists.ToImmutableDictionary(), AddsParagraphSpacing = _kind == DocumentKind.Presentation };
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

    /// <summary>Las propiedades del PDF que declara <c>\hypersetup</c>; las que falten, el título y el primer autor de la portada.</summary>
    private DocumentInfo Info()
    {
        var declared = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var end = _s.Length; end > 0 && LastArgument("\\hypersetup", end) is { } range; end = _s.LastIndexOf("\\hypersetup", range.Start.Value, StringComparison.Ordinal))
        {
            foreach (var (key, value) in SplitOptions(_s[range]))
            {
                var text = value.Trim();
                text = text is ['{', .., '}'] ? text[1..^1] : text;
                declared.TryAdd(key, LatexLexer.PlainText(text, 0, text.Length).Trim());
            }
        }

        string Shown(string command)
        {
            var text = LastArgument(command, _s.Length) is { } range ? _s[range] : string.Empty;
            text = text.Split(["\\\\", "\\and", "\\thanks"], StringSplitOptions.None)[0];
            return LatexLexer.PlainText(text, 0, text.Length).Trim();
        }

        string Declared(string key) => declared.GetValueOrDefault(key, string.Empty);
        return new DocumentInfo(
            Declared("pdftitle") is { Length: > 0 } title ? title : Shown("\\title"),
            Declared("pdfauthor") is { Length: > 0 } author ? author : Shown("\\author"),
            Declared("pdfsubject"),
            Declared("pdfkeywords"));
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
}
