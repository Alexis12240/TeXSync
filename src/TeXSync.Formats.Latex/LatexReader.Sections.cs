using System.Globalization;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Secciones de un <c>.tex</c>: las órdenes que cambian la página, los encabezados, la numeración o las columnas se van
/// anotando y, cuando llega el siguiente bloque, si lo anotado difiere de la sección abierta empieza otra.
/// </summary>
internal sealed partial class LatexReader
{
    /// <summary>Un estilo de página de <c>fancyhdr</c>: lo que va en cada sitio. Un trozo <c>null</c> es el número de página.</summary>
    private sealed class PageStyle(string name, IReadOnlyDictionary<(bool Footer, char Side, bool Even), Range?> slots)
    {
        public string Name { get; } = name;

        public IReadOnlyDictionary<(bool Footer, char Side, bool Even), Range?> Slots { get; } = slots;

        public string Key { get; } = string.Join(';', slots.OrderBy(s => s.Key).Select(s => s.Key + "=" + s.Value));

        public bool DiffersOnEvenPages => Slots.Any(s => !Slots.TryGetValue((s.Key.Footer, s.Key.Side, !s.Key.Even), out var other) || !Equals(other, s.Value));
    }

    private sealed record SectionState(PageSetup Page, PageStyle Style, PageStyle? First, SectionStart Start);

    private static readonly PageStyle NoStyle = new("empty", new Dictionary<(bool, char, bool), Range?>());

    private readonly Dictionary<string, (string? Base, Range Body)> _namedStyles = new(StringComparer.Ordinal);
    private readonly Dictionary<(bool Footer, char Side, bool Even), Range?> _fancy = new() { [(true, 'C', false)] = null, [(true, 'C', true)] = null };

    // Lo anotado hasta ahora: vale para lo que venga después.
    private PageStyle _pageStyle = NoStyle;
    private PageStyle? _firstStyle;
    private PageNumbering _numbering = PageNumbering.Default;

    /// <summary>
    /// Números de las notas como los dan las órdenes: <see cref="NoteRestart.EachSection"/> es que se puso el contador y
    /// <see cref="NoteRestart.Continuous"/>, que sigue por donde iba. <see cref="NotesOf"/> lo pasa a la cuenta de Word.
    /// </summary>
    private NoteNumbering _footnotes = NoteNumbering.Footnotes;
    private TextColumns? _columns;
    private double _columnSep = 10;
    private double _columnRule;
    private SectionStart? _break;

    /// <summary>La alineación vertical que pide <c>\pagealign</c>.</summary>
    private PageAlignment _pageAlignment;

    /// <summary>
    /// Páginas alineadas a mano con espacio elástico: si lo hay al principio de la que viene, si lo hay en la abierta y si
    /// lo último leído es uno, que la centra si ahí acaba la página.
    /// </summary>
    private bool _fillsNext, _fillsOpen, _fillsEnd;

    /// <summary>Órdenes de página leídas desde el último bloque.</summary>
    private readonly List<Range> _pendingCommands = [];

    private SectionState? _open;

    /// <summary>La sección abierta ya tiene un salto de página dentro, o texto además del título.</summary>
    private bool _openHasBreak, _openHasText;

    private readonly List<(SourceBlock Last, SectionState State)> _closed = [];

    /// <summary>Entornos abiertos que cambian la página, con lo que vuelve al cerrarlos.</summary>
    private readonly Stack<(string Name, PageSetup Page, TextColumns? Columns, PageStyle Style, ParagraphAlignment? Alignment, RunFormat Format, double Stretch)> _pageGroups = [];

    /// <summary>Página del preámbulo, a la que vuelve <c>\restoregeometry</c>.</summary>
    private PageSetup _preamblePage = PageSetup.Default;

    /// <summary>El documento cambia <c>\cleardoublepage</c> para que siempre siga en una página impar.</summary>
    private bool _oddPages;

    /// <summary>Interlineado de <c>\linespread</c>, que vale en todo, y el del texto, que además cambia setspace.</summary>
    private double _lineSpread = 1, _normalStretch = 1;

    /// <summary>Interlineado que se pidió en medio de un párrafo: vale para él y los siguientes.</summary>
    private double? _stretch;

    /// <summary>Ancho de una línea: el de la columna, si las hay.</summary>
    private double LineWidth => _box ?? (_columns is { } columns ? Math.Max(36, (_textWidth - (columns.Spacing.Points * (columns.Count - 1))) / columns.Count) : _textWidth);

    /// <summary>Ancho de la caja que se está leyendo.</summary>
    private double? _box;

    private TextColumns TwoColumns => new(2, Length.FromPoints(_columnSep), _columnRule > 0);

    // ---------------------------------------------------------------- Estilos de página

    private PageStyle StyleNamed(string name)
    {
        if (_namedStyles.TryGetValue(name, out var defined))
        {
            var slots = new Dictionary<(bool Footer, char Side, bool Even), Range?>(defined.Base is { Length: > 0 } parent && parent != name ? StyleNamed(parent).Slots : _fancy);
            for (var at = defined.Body.Start.Value; at < defined.Body.End.Value;)
            {
                at = NextCommand(at, defined.Body.End.Value, out var command);
                if (command is not null)
                {
                    SetSlots(slots, command, ref at, defined.Body.End.Value);
                }
            }

            return new PageStyle(name, slots);
        }

        return name switch
        {
            "fancy" or "fancyplain" => new PageStyle(name, new Dictionary<(bool, char, bool), Range?>(_fancy)),
            "plain" => new PageStyle(name, new Dictionary<(bool, char, bool), Range?> { [(true, 'C', false)] = null, [(true, 'C', true)] = null }),
            _ => NoStyle,
        };
    }

    /// <summary>La orden que hay en <paramref name="at"/>, si la hay; devuelve dónde seguir.</summary>
    private int NextCommand(int at, int end, out string? name)
    {
        name = null;
        if (_s[at] == '%')
        {
            return Math.Max(LatexLexer.Comment(_s, at, end), at + 1);
        }

        if (_s[at] != '\\')
        {
            return at + 1;
        }

        name = LatexLexer.Command(_s, at, end, out var next);
        return Math.Max(next, at + 1);
    }

    /// <summary>Aplica <c>\fancyhead[LE,RO]{…}</c> y sus parientes; <c>false</c> si es otra orden.</summary>
    private bool SetSlots(Dictionary<(bool Footer, char Side, bool Even), Range?> slots, string name, ref int next, int end)
    {
        if (name is "lhead" or "chead" or "rhead" or "lfoot" or "cfoot" or "rfoot")
        {
            // \lhead[pares]{impares}
            var given = LatexLexer.Arguments(_s, ref next, end, "om");
            if (given[1] is { } odd)
            {
                var (footer, side) = (name.EndsWith("foot", StringComparison.Ordinal), char.ToUpperInvariant(name[0]));
                slots[(footer, side, false)] = odd;
                slots[(footer, side, true)] = given[0] ?? odd;
            }

            return true;
        }

        if (name is not ("fancyhead" or "fancyfoot" or "fancyhf"))
        {
            return false;
        }

        var arguments = LatexLexer.Arguments(_s, ref next, end, "om");
        if (arguments[1] is not { } content)
        {
            return true;
        }

        var blank = LatexLexer.Blank(_s, content.Start.Value, content.End.Value) >= content.End.Value;
        foreach (var place in (arguments[0] is { } where ? _s[where] : string.Empty).ToUpperInvariant().Split(','))
        {
            bool[] stories = name == "fancyhead" || (name == "fancyhf" && place.Contains('H')) ? [false] : name == "fancyfoot" || place.Contains('F') ? [true] : [false, true];
            bool[] pages = place.Contains('E') == place.Contains('O') ? [false, true] : [place.Contains('E')];
            var sides = string.Concat(place.Where(c => c is 'L' or 'C' or 'R'));
            foreach (var key in stories.SelectMany(footer => (sides.Length == 0 ? "LCR" : sides).SelectMany(side => pages.Select(even => (footer, side, even)))))
            {
                if (blank)
                {
                    slots.Remove(key);
                }
                else
                {
                    slots[key] = content;
                }
            }
        }

        return true;
    }

    // ---------------------------------------------------------------- Órdenes

    /// <summary>Lo que dice el preámbulo de los encabezados, la numeración y las columnas.</summary>
    private void ReadPageStyles(int end)
    {
        _pageStyle = StyleNamed("plain");
        for (var at = 0; at < end;)
        {
            var from = at;
            at = NextCommand(at, end, out var name);
            if (name is null)
            {
                continue;
            }

            if (PageCommand(name, ref at, end))
            {
                if (name is "pagestyle" or "pagenumbering" or "setcounter" or "renewcommand" or "def" or "gdef")
                {
                    _source.SectionCommands.Add(from..at);
                }
            }
            else if (IsDefinition(name))
            {
                at = SkipDefinition(at, end);
            }
            else if (name is "newcommand" or "renewcommand" or "providecommand" or "DeclareRobustCommand" or "newenvironment" or "renewenvironment")
            {
                var defined = LatexLexer.Arguments(_s, ref at, end, LatexCommands.Invisible[name]);
                _oddPages |= name == "renewcommand" && defined[1] is { } target && _s[target].Trim() == "\\cleardoublepage";
            }
        }

        _break = null;
        _firstStyle = null;
        _columns = _twoColumn ? TwoColumns : null;
        if (_source.IsFragment || _kind == DocumentKind.Presentation)
        {
            _pageStyle = NoStyle; // El encabezado es el del archivo que lo incluye; en beamer, el del tema.
        }
        else if (_pageStyle.Name == "fancy")
        {
            _pageStyle = StyleNamed("fancy"); // Lo que se define después de \pagestyle{fancy} también vale.
        }
    }

    /// <summary>
    /// Anota una orden que cambia la página, los encabezados, la numeración o las columnas. <c>false</c>, sin avanzar, si
    /// <paramref name="name"/> no es una de ellas.
    /// </summary>
    private bool PageCommand(string name, ref int next, int end)
    {
        var from = next;
        string Text(Range? range) => range is { } r ? _s[r].Trim() : string.Empty;
        Range?[] Read(string signature, ref int at) => LatexLexer.Arguments(_s, ref at, end, signature);

        switch (name)
        {
            case "fancyhead" or "fancyfoot" or "fancyhf" or "lhead" or "chead" or "rhead" or "lfoot" or "cfoot" or "rfoot":
                SetSlots(_fancy, name, ref next, end);
                _pageStyle = _pageStyle.Name == "fancy" ? StyleNamed("fancy") : _pageStyle;
                return true;

            case "fancypagestyle":
                var style = Read("mom", ref next);
                if (style[2] is { } body)
                {
                    _namedStyles[Text(style[0])] = (style[1] is { } parent ? Text(parent) : null, body);
                }

                return true;

            case "pagestyle":
                _pageStyle = StyleNamed(Text(Read("m", ref next)[0]));
                return true;

            case "nextpagestyle": // De TeXSync: esta página conserva el primero.
                _pageStyle = StyleNamed(Text(Read("mm", ref next)[1]));
                return true;

            case "thispagestyle":
                _firstStyle = StyleNamed(Text(Read("m", ref next)[0]));
                return true;

            case "pagenumbering":
                _numbering = new PageNumbering(CounterFormat(Text(Read("m", ref next)[0])) ?? NumberFormat.None, 1);
                return true;

            case "setcounter":
                var counter = Read("mm", ref next);
                if (Text(counter[0]) == "page" && int.TryParse(Text(counter[1]), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                {
                    _numbering = _numbering with { Start = number };
                    return true;
                }

                if (Text(counter[0]) == "footnote" && int.TryParse(Text(counter[1]), NumberStyles.None, CultureInfo.InvariantCulture, out var notes))
                {
                    _footnotes = _footnotes.Restart == NoteRestart.EachPage ? _footnotes : _footnotes with { Start = notes + 1, Restart = NoteRestart.EachSection };
                    return true;
                }

                break;

            case "renewcommand" or "def" or "gdef":
                var redefined = Read(name == "renewcommand" ? "*moom" : "mm", ref next);
                if (Text(redefined[name == "renewcommand" ? 1 : 0]) == "\\thepage" && redefined[^1] is { } shown)
                {
                    _numbering = NumberingOf(_s[shown]) with { Start = _numbering.Start };
                    return true;
                }

                if (Text(redefined[name == "renewcommand" ? 1 : 0]) == "\\thefootnote" && redefined[^1] is { } mark && NoteCounterText().Match(_s[mark]) is { Success: true } counted)
                {
                    _footnotes = _footnotes with { Format = CounterFormat(counted.Groups["format"].Value) ?? NumberFormat.Symbols };
                    _noteMark = null;
                    return true;
                }

                break;

            case "AddToHookNext":
                var hook = Read("mm", ref next);
                if (Text(hook[0]) == "shipout/after" && hook[1] is { } later)
                {
                    for (var at = later.Start.Value; at < later.End.Value;)
                    {
                        at = NextCommand(at, later.End.Value, out var inner);
                        if (inner is not null)
                        {
                            PageCommand(inner, ref at, later.End.Value);
                        }
                    }

                    return true;
                }

                break;

            case "notesperpage": // De TeXSync: las notas empiezan otra vez en cada página.
                _footnotes = int.TryParse(Text(Read("m", ref next)[0]), NumberStyles.None, CultureInfo.InvariantCulture, out var opening) && opening > 0
                    ? _footnotes with { Start = 1, Restart = NoteRestart.EachPage }
                    : _footnotes with { Start = 1, Restart = NoteRestart.Continuous };
                return true;

            case "pagealign": // De TeXSync.
                _pageAlignment = Text(Read("m", ref next)[0]) switch { "c" => PageAlignment.Center, "b" => PageAlignment.Bottom, "s" => PageAlignment.Justify, _ => PageAlignment.Top };
                return true;

            case "sectionpage":
                Read("m", ref next);
                return true;

            case "newgeometry":
                Turn(PageOf(new PageMeasures { Paper = (_page.Width.Points, _page.Height.Points) }.With(Read("m", ref next)[0] is { } given ? _s[given] : string.Empty, this)));
                _break ??= SectionStart.NextPage;
                return true;

            case "restoregeometry":
                Turn(_preamblePage);
                _break ??= SectionStart.NextPage;
                return true;

            case "newpapersize":
                var size = Read("mm", ref next);
                if (Measure(Text(size[0])) is { } width && Measure(Text(size[1])) is { } height)
                {
                    Turn(_page with { Width = Length.FromPoints(width), Height = Length.FromPoints(height), Orientation = width > height ? PageOrientation.Landscape : PageOrientation.Portrait });
                }

                _break ??= SectionStart.NextPage;
                return true;

            case "setlength":
                var length = Read("mm", ref next);
                if (Text(length[0]).Trim('\\') is "columnsep" or "columnseprule" && Measure(Text(length[1]).Split(" plus", 2)[0]) is { } points)
                {
                    SetColumnLength(Text(length[0]), points);
                    return true;
                }

                break;

            case "columnsep" or "columnseprule":
                if (Read("d", ref next)[0] is { } dimension && Measure(_s[dimension].TrimStart('=', ' ')) is { } value)
                {
                    SetColumnLength(name, value);
                }

                return true;

            case "twocolumn" or "onecolumn":
                _columns = name == "twocolumn" ? TwoColumns : null;
                _break ??= SectionStart.NextPage;
                return true;

            case "newpage" or "clearpage" or "pagebreak":
                if (name == "pagebreak")
                {
                    Read("o", ref next);
                }

                _break ??= SectionStart.NextPage;
                return true;

            case "cleardoublepage" or "cleartoevenpage":
                _break = name == "cleartoevenpage" ? SectionStart.EvenPage : _twoSided || _oddPages ? SectionStart.OddPage : SectionStart.NextPage;
                return true;

            case "frontmatter" or "mainmatter" or "backmatter" when ReferenceEquals(_source.HeadingCommands, LatexCommands.BookHeadings):
                _break = name != "backmatter" && _twoSided ? SectionStart.OddPage : SectionStart.NextPage;
                _numbering = name switch { "frontmatter" => new PageNumbering(NumberFormat.LowerRoman, 1), "mainmatter" => new PageNumbering(NumberFormat.Arabic, 1), _ => _numbering };
                return true;
        }

        next = from;
        return false;
    }

    private void SetColumnLength(string name, double points)
    {
        (_columnSep, _columnRule) = name.EndsWith("rule", StringComparison.Ordinal) ? (_columnSep, points) : (points, _columnRule);
    }

    /// <summary>Una orden o un entorno de página en el cuerpo.</summary>
    private bool PageOrder(string name, ref int next, int end, Frame frame)
    {
        if (name is not ("begin" or "end"))
        {
            return PageCommand(name, ref next, end) || PageFill(name, ref next, end);
        }

        var after = next;
        var environment = Environment(ref after, end);
        // Son órdenes, no ámbitos: abarcan secciones enteras, y al escribir otras se quitan como las demás.
        if (environment is not ("landscape" or "titlepage" or "multicols" or "multicols*") || (name == "end" && !_pageGroups.Any(g => g.Name == environment)))
        {
            return false;
        }

        next = after;
        if (name == "begin")
        {
            OpenPageGroup(environment, ref next, end, frame);
        }
        else
        {
            ClosePageGroup(environment, frame);
        }

        return true;
    }

    [GeneratedRegex(@"\G\s*(?:\\vfill(?![A-Za-z])|\\vspace\s*\*?\s*\{\s*(?:\\fill|\\stretch\s*\{[^{}]*\})\s*\})")]
    private static partial Regex Fill();

    [GeneratedRegex(@"\G\s*\\(?:null(?![A-Za-z])|[mh]box\s*\{\s*\})(?=\s*\\(?:end|newpage|clearpage|cleardoublepage)(?![A-Za-z]))")]
    private static partial Regex EmptyEnd();

    [GeneratedRegex(@"\G\s*(?:\\(?:null(?![A-Za-z])|[mh]box\s*\{\s*\})\s*)?(?:\n[ \t]*\n|\\(?:end|par|newpage|clearpage|cleardoublepage)(?![A-Za-z]))")]
    private static partial Regex AfterLastFill();

    /// <summary>
    /// Espacio elástico que alinea la página, como el de una portada: <c>\vspace*{\fill}</c> o <c>\null\vfill</c> al principio,
    /// que LaTeX no quita, y cualquiera al final. <c>false</c>, sin avanzar, si es otra cosa.
    /// </summary>
    private bool PageFill(string name, ref int next, int end)
    {
        if (_kind == DocumentKind.Presentation || name is not ("vfill" or "vspace" or "null" or "mbox" or "hbox"))
        {
            return false;
        }

        var starts = _open is null || _break is not null;
        var from = name is "vfill" or "vspace" ? _s.LastIndexOf('\\', next - 1) : name == "null" ? next : _s.IndexOf('}', next, end - next) + 1;
        if ((name is "mbox" or "hbox" && (from == 0 || _s[next..from].Trim() is not ("{}" or "{ }"))) || Fill().Match(_s, from) is not { Success: true } fill || fill.Index + fill.Length > end)
        {
            return false;
        }

        // Al principio de una página LaTeX quita el espacio que no va tras algo ni lleva asterisco.
        _fillsNext |= starts && (name is not ("vfill" or "vspace") || fill.Value.Contains('*'));
        _fillsEnd = !starts;
        next = fill.Index + fill.Length;
        next = !starts && EmptyEnd().Match(_s, next) is { Success: true } empty && empty.Index + empty.Length <= end ? empty.Index + empty.Length : next;
        return true;
    }

    /// <summary>El espacio elástico que hay en <paramref name="at"/> es lo último de la página o del párrafo.</summary>
    private bool EndsWithFill(string name, int at) => name == "vspace" && _kind != DocumentKind.Presentation && Fill().Match(_s, at) is { Success: true } fill && AfterLastFill().IsMatch(_s, fill.Index + fill.Length);

    /// <summary>La página abierta acaba: con espacio elástico también al final, su texto queda centrado.</summary>
    private void EndFilledPage()
    {
        _open = _fillsOpen && _fillsEnd ? _open! with { Page = _open.Page with { VerticalAlignment = PageAlignment.Center } } : _open;
        _fillsEnd = false;
    }

    private void OpenPageGroup(string environment, ref int next, int end, Frame frame)
    {
        _pageGroups.Push((environment, _page, _columns, _pageStyle, frame.Alignment, frame.Format, frame.Stretch));
        switch (environment)
        {
            case "landscape":
                Turn(Rotated(_page));
                _break ??= SectionStart.NextPage;
                break;

            case "titlepage":
                LatexLexer.Arguments(_s, ref next, end, "o");
                _firstStyle = NoStyle;
                _break ??= SectionStart.NextPage;
                break;

            default:
                var count = LatexLexer.Arguments(_s, ref next, end, "m")[0] is { } given && int.TryParse(_s[given].Trim(), out var n) ? Math.Clamp(n, 1, 10) : 2;
                _columns = count > 1 ? TwoColumns with { Count = count } : null;
                break;
        }
    }

    private void ClosePageGroup(string environment, Frame frame)
    {
        while (_pageGroups.TryPop(out var group))
        {
            (_columns, _pageStyle, frame.Alignment, frame.Format, frame.Stretch) = (group.Columns, group.Style, group.Alignment, group.Format, group.Stretch);
            Turn(group.Page);
            if (group.Name == environment)
            {
                break;
            }
        }

        if (environment is "landscape" or "titlepage")
        {
            _break ??= SectionStart.NextPage;
            _numbering = environment == "titlepage" && !_twoSided ? _numbering with { Start = 1 } : _numbering;
        }
    }

    // ---------------------------------------------------------------- Numeración

    private static NumberFormat? CounterFormat(string name) => name switch
    {
        "arabic" => NumberFormat.Arabic,
        "roman" => NumberFormat.LowerRoman,
        "Roman" => NumberFormat.UpperRoman,
        "alph" => NumberFormat.LowerLetter,
        "Alph" => NumberFormat.UpperLetter,
        _ => null,
    };

    [GeneratedRegex(@"^\s*(?:\\the(?<level>part|chapter|(?:sub)*section|(?:sub)?paragraph)\s*(?:\{\})?\s*(?<separator>-{1,3}|[.:]))?\s*(?<dash>-\s*)?(?<zero>\\ifnum\\value\{page\}<10 0\\fi)?\\(?<format>arabic|roman|Roman|alph|Alph)\s*\{page\}")]
    private static partial Regex PageCounterText();

    /// <summary>El número de las notas; <c>\fnsymbol</c> no, porque suele ser para unas pocas llamadas con su marca.</summary>
    [GeneratedRegex(@"^\s*\\(?<format>arabic|roman|Roman|alph|Alph|notesymbol)\s*\{footnote\}\s*$")]
    private static partial Regex NoteCounterText();

    /// <summary>La numeración que escribe <c>\renewcommand{\thepage}{…}</c>.</summary>
    private PageNumbering NumberingOf(string text)
    {
        if (PageCounterText().Match(text) is not { Success: true } match)
        {
            return text.Trim().Length == 0 ? new PageNumbering(NumberFormat.None) : PageNumbering.Default;
        }

        var format = match.Groups["dash"].Success ? NumberFormat.Dashed : match.Groups["zero"].Success ? NumberFormat.DecimalZero : CounterFormat(match.Groups["format"].Value)!.Value;
        if (!match.Groups["level"].Success || Array.IndexOf(_source.HeadingCommands, match.Groups["level"].Value) is not (>= 0 and var level))
        {
            return new PageNumbering(format);
        }

        return new PageNumbering(format, null, level + 1, match.Groups["separator"].Value switch
        {
            "." => ChapterSeparator.Period,
            ":" => ChapterSeparator.Colon,
            "--" => ChapterSeparator.EnDash,
            "---" => ChapterSeparator.EmDash,
            _ => ChapterSeparator.Hyphen,
        });
    }

    // ---------------------------------------------------------------- Interlineado

    /// <summary>El interlineado que pone una orden de setspace o <c>\linespread</c>; <c>null</c>, sin avanzar, si es otra orden.</summary>
    private double? StretchOf(string name, ref int next, int end)
    {
        double? Given(Range? range) => range is { } r && double.TryParse(_s[r].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is > 0.1 and < 10 ? value : null;
        var at = next;
        double? stretch = null;
        switch (name)
        {
            case "singlespacing" or "singlespace" or "onehalfspacing" or "onehalfspace" or "doublespacing" or "doublespace":
                return Spacing(name);

            case "setstretch" or "spacing":
                stretch = Given(LatexLexer.Arguments(_s, ref at, end, "m")[0]);
                break;

            case "linespread":
                stretch = Given(LatexLexer.Arguments(_s, ref at, end, "m")[0]);
                _lineSpread = stretch ?? _lineSpread;
                break;

            case "renewcommand" when LatexLexer.Arguments(_s, ref at, end, "*moom") is var arguments && arguments[1] is { } target && _s[target].Trim() == "\\baselinestretch":
                stretch = Given(arguments[4]);
                _lineSpread = stretch ?? _lineSpread;
                break;
        }

        next = stretch is null ? next : at;
        return stretch;
    }

    /// <summary>Los valores de setspace, que dependen del tamaño de la letra.</summary>
    private double Spacing(string name) => (name[0], _fontSize) switch
    {
        ('o', <= 10) => 1.25,
        ('o', 11) => 1.213,
        ('o', _) => 1.241,
        ('d', <= 10) => 1.667,
        ('d', 11) => 1.618,
        ('d', _) => 1.655,
        _ => 1,
    };

    // ---------------------------------------------------------------- Secciones

    private SectionState Noted(SectionStart start) => new(_page with { Columns = _columns, Numbering = _numbering, Footnotes = _footnotes, VerticalAlignment = _fillsOpen ? PageAlignment.Bottom : _pageAlignment }, _pageStyle, _firstStyle, start);

    /// <summary>
    /// Antes de añadir un bloque del cuerpo: abre una sección si lo anotado cambia algo. Devuelve si la abrió, y entonces
    /// el salto de página ya lo da ella.
    /// </summary>
    private bool BeginBlock(Story story, bool isTitle)
    {
        if (_kind == DocumentKind.Presentation)
        {
            _open ??= new SectionState(_page, NoStyle, null, SectionStart.NextPage); // Las diapositivas no van en secciones.
            return false;
        }

        if (_open is null || _break is not null)
        {
            EndFilledPage();
            (_fillsOpen, _fillsNext) = (_fillsNext, false);
        }

        _fillsEnd = false;
        var opened = false;
        var used = true;
        var now = Noted(_break ?? SectionStart.Continuous);
        var same = _open is not null && Same(now, _open) && now.Page.Numbering.Start is null && _footnotes.Restart != NoteRestart.EachSection;
        if (_open is null)
        {
            _open = now with { Start = SectionStart.NextPage };
        }
        else if (same && (now.First is null || (_break is null && _openHasBreak)))
        {
            _openHasBreak |= _break is not null;
            used = false;
        }
        else if (_break is null && same)
        {
            _open = _open with { First = now.First }; // \thispagestyle con la primera página ya empezada.
        }
        else if (_break is null && !_openHasText && now.Page with { Numbering = _open.Page.Numbering, Footnotes = _open.Page.Footnotes } == _open.Page)
        {
            // Aún en la primera página, tras el título como mucho: LaTeX compone la página entera con lo último que se pidió.
            var numbering = now.Page.Numbering with { Start = now.Page.Numbering.Start ?? _open.Page.Numbering.Start };
            var notes = _footnotes.Restart == NoteRestart.Continuous ? _open.Page.Footnotes with { Format = _footnotes.Format } : _footnotes;
            _open = _open with { Page = _open.Page with { Numbering = numbering, Footnotes = notes }, Style = now.Style, First = now.First ?? _open.First };
        }
        else
        {
            CloseSection(story);
            _open = now;
            (_openHasBreak, _openHasText, opened) = (false, false, true);
        }

        if (used)
        {
            _source.SectionCommands.AddRange(_pendingCommands);
            _numbering = _numbering with { Start = null };
            _footnotes = _footnotes.Restart == NoteRestart.EachSection ? _footnotes with { Start = 1, Restart = NoteRestart.Continuous } : _footnotes;
        }

        _firstStyle = null;
        _openHasText |= !isTitle;
        return opened;
    }

    /// <summary>
    /// La numeración de Word con los mismos números: LaTeX sigue siempre la cuenta anterior y Word parte del orden de la nota
    /// en todo el documento.
    /// </summary>
    /// <param name="counter">Por dónde va el contador de LaTeX.</param>
    /// <param name="earlier">Las notas de las secciones anteriores.</param>
    private static NoteNumbering NotesOf(NoteNumbering notes, int counter, int earlier, bool isFirst) =>
        notes.Restart == NoteRestart.EachPage ? notes
        : counter < earlier || (counter == 0 && !isFirst && notes.Restart == NoteRestart.EachSection) ? notes with { Start = counter + 1, Restart = NoteRestart.EachSection }
        : notes with { Start = counter - earlier + 1, Restart = NoteRestart.Continuous };

    private static int CountNotes(Node node) => node switch
    {
        Paragraph paragraph => paragraph.Inlines.Count(i => i is Note { AtEnd: false, Mark: null }),
        Table table => table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks).Sum(CountNotes),
        _ => 0,
    };

    private static bool Same(SectionState a, SectionState b) =>
        a.Style.Key == b.Style.Key && a.Page with { Numbering = a.Page.Numbering with { Start = b.Page.Numbering.Start }, Footnotes = b.Page.Footnotes } == b.Page
        && a.Page.Footnotes.Format == b.Page.Footnotes.Format && (a.Page.Footnotes.Restart == NoteRestart.EachPage) == (b.Page.Footnotes.Restart == NoteRestart.EachPage);

    /// <summary>La sección acaba en el último párrafo; tras una tabla o un índice, en uno vacío que no está en el archivo.</summary>
    private void CloseSection(Story story)
    {
        if (story.Blocks[^1] is not { Node: Paragraph { Field: null } } last)
        {
            var end = story.Blocks[^1].End;
            last = new SourceBlock
            {
                Story = story,
                Index = story.Blocks.Count,
                Node = new Paragraph(null, []) { Format = new ParagraphFormat(SpaceBefore: 0, SpaceAfter: 0, ExactLineHeight: 1) },
                Scope = null,
                Start = end,
                End = end,
                IsGenerated = true,
            };
            last.Node = _source.Register(last.Node, last);
            story.Blocks.Add(last);
        }

        _closed.Add((last, _open!));
    }

    /// <summary>Pone en cada párrafo la sección que cierra y devuelve la última, que es la del documento.</summary>
    private (PageSetup Page, HeaderSet Headers, SectionStart Start) FinishSections()
    {
        _open ??= Noted(SectionStart.NextPage);
        EndFilledPage();
        _source.SectionCommands.AddRange(_pendingCommands); // Las que van tras el último bloque, como \end{multicols}.
        var shown = HeaderSet.Empty;
        var keys = new Dictionary<HeaderSlot, string>();
        var sections = new List<(PageSetup Page, HeaderSet Headers, SectionStart Start)>();
        var (counter, earlier, from) = (0, 0, 0);
        foreach (var (closing, state) in _closed.Select(c => ((SourceBlock?)c.Last, c.State)).Append((null, _open)))
        {
            Turn(state.Page);
            counter = state.Page.Footnotes.Restart switch { NoteRestart.EachSection => state.Page.Footnotes.Start - 1, NoteRestart.EachPage => 0, _ => counter };
            var notes = NotesOf(state.Page.Footnotes, counter, earlier, isFirst: from == 0);
            var to = closing?.Index + 1 ?? _source.Body.Blocks.Count;
            var count = _source.Body.Blocks.Skip(from).Take(to - from).Sum(b => CountNotes(b.Node));
            (counter, earlier, from) = (counter + count, earlier + count, to);
            var headers = new HeaderSet(TitlePage: state.First is not null);
            void Put(HeaderSlot slot, PageStyle style, bool footer, bool even)
            {
                // Lo mismo que la sección anterior queda vinculado; lo que deja de haber, vacío.
                var key = string.Join(';', style.Slots.Where(s => s.Key.Footer == footer && s.Key.Even == even).OrderBy(s => s.Key.Side).Select(s => s.Key.Side + "=" + s.Value));
                key += key.Length == 0 ? string.Empty : "@" + _textWidth.ToString(CultureInfo.InvariantCulture);
                if (keys.GetValueOrDefault(slot, string.Empty) != key)
                {
                    keys[slot] = key;
                    headers = headers.With(slot, HeaderOf(style, footer, even) ?? new HeaderFooter([new Paragraph(null, [])]) { Source = _source });
                }
            }

            Put(HeaderSlot.Header, state.Style, footer: false, even: false);
            Put(HeaderSlot.Footer, state.Style, footer: true, even: false);
            if (EvenAndOdd)
            {
                Put(HeaderSlot.EvenHeader, state.Style, footer: false, even: true);
                Put(HeaderSlot.EvenFooter, state.Style, footer: true, even: true);
            }

            if (state.First is { } first)
            {
                Put(HeaderSlot.FirstHeader, first, footer: false, even: false);
                Put(HeaderSlot.FirstFooter, first, footer: true, even: false);
            }

            shown = headers.Inherit(shown);
            _source.PageStyles.TryAdd((shown.Header, shown.Footer, shown.EvenHeader, shown.EvenFooter), state.Style.Name);
            if (state.First is not null)
            {
                _source.PageStyles.TryAdd((shown.FirstHeader, shown.FirstFooter, null, null), state.First.Name);
            }

            sections.Add((state.Page with { Footnotes = notes }, headers, state.Start));
        }

        for (var i = 0; i < _closed.Count; i++)
        {
            var last = _closed[i].Last;
            var paragraph = (Paragraph)last.Node with { Section = new Section(sections[i].Page, sections[i].Headers, sections[i].Start) };
            last.Node = paragraph with { Origin = new Origin(paragraph.Origin!.Key, paragraph.Fingerprint) };
        }

        Turn(_preamblePage);
        return sections[^1];
    }

    /// <summary>Alguna sección muestra otra cosa en las páginas pares, y la clase las distingue.</summary>
    private bool EvenAndOdd => _twoSided && _closed.Select(c => c.State).Append(_open!).Any(s => s.Style.DiffersOnEvenPages);

    /// <summary>El contenido de <c>\parbox{\textwidth}{…}</c> si es lo único que hay: un encabezado a todo el ancho, con tablas.</summary>
    private Range? WholeWidth(Range range)
    {
        var (at, end) = (LatexLexer.Blank(_s, range.Start.Value, range.End.Value), range.End.Value);
        if (at >= end || LatexLexer.Command(_s, at, end, out var next) != "parbox")
        {
            return null;
        }

        var arguments = LatexLexer.Arguments(_s, ref next, end, "ooomm");
        return arguments[3] is { } width && _s[width].Trim() is "\\textwidth" or "\\linewidth" or "\\headwidth" && LatexLexer.Blank(_s, next, end) >= end ? arguments[4] : null;
    }

    private HeaderFooter? HeaderOf(PageStyle style, bool footer, bool even)
    {
        if (style.Slots.Where(s => s.Key.Footer == footer && s.Key.Even == even).ToList() is [{ Value: { } only }] && WholeWidth(only) is { } box)
        {
            var story = new Story { Start = box.Start.Value, End = box.End.Value };
            _depth++;
            ReadStory(story, new Frame { Name = string.Empty, Scope = null, Stretch = _lineSpread }, ParagraphAlignment.Left);
            _depth--;
            return new HeaderFooter([.. story.Blocks.Select(b => (Block)b.Node)]) { Source = _source };
        }

        var sides = "LCR".Select(side => !style.Slots.TryGetValue((footer, side, even), out var slot) ? []
            : slot is { } range ? ReadInlines(LatexLexer.Blank(_s, range.Start.Value, range.End.Value), range.End.Value, default, single: true).Inlines.ConvertAll(i => (Inline)i.Node with { Origin = null })
            : new List<Inline> { new TextRun("1") { Field = "PAGE" } }).ToList();
        if (sides.TrueForAll(s => s.Count == 0))
        {
            return null;
        }

        if (sides[0].Count + sides[2].Count == 0)
        {
            return new HeaderFooter([new Paragraph(null, [.. sides[1]]) { Alignment = ParagraphAlignment.Center, Format = new ParagraphFormat(FirstLineIndent: 0) }]) { Source = _source };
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
