using System.Collections.Immutable;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Secciones de Word: cada una con su tamaño de página y márgenes (<c>\newgeometry</c>), encabezados y pies
/// (<c>\fancypagestyle</c>), numeración (<c>\pagenumbering</c>) y columnas (<c>multicols</c>). Entre una y otra se
/// escribe solo lo que cambia.
/// </summary>
internal sealed partial class LatexWriter
{
    /// <summary>Una sección con lo que muestra: los encabezados que no define son los de la anterior.</summary>
    /// <param name="Style">Estilo de página de fancyhdr, y el de su primera página si es diferente.</param>
    private sealed record SectionPlan(PageSetup Page, HeaderSet Headers, SectionStart Start)
    {
        public string Style { get; init; } = "empty";

        public string? FirstStyle { get; init; }
    }

    private const string EmptyStyle = "empty";

    // Estas órdenes hacen lo que Word y no tienen las clases estándar. Se definen solo si se usan.
    private const string PaperSizeCommand = """
        % Cambia el tamaño o la orientación del papel desde la página siguiente.
        \makeatletter
        \newcommand{\newpapersize}[2]{\clearpage\setlength{\paperwidth}{#1}\setlength{\paperheight}{#2}%
          \g@addto@macro\Gm@restore@org{\setlength{\paperwidth}{#1}\setlength{\paperheight}{#2}}%
          \ifdefined\pagewidth\pagewidth=\paperwidth\pageheight=\paperheight\else\pdfpagewidth=\paperwidth\pdfpageheight=\paperheight\fi}
        \makeatother
        """;

    private const string NextStyleCommand = """
        % La página en curso conserva su estilo (el primero) y las siguientes toman el segundo.
        \makeatletter
        \newcommand{\nextpagestyle}[2]{\if@specialpage\else\thispagestyle{#1}\fi\pagestyle{#2}}
        \makeatother
        """;

    private const string PageAlignCommand = """
        % Dónde queda el texto de cada página: t arriba, c centrado, b abajo, s repartido entre los párrafos.
        \makeatletter
        \newcommand{\pagealign}[1]{\parskip=1\parskip\relax\let\@texttop\relax\def\@textbottom{\vskip\z@\@plus.0001fil}%
          \if#1c\def\@texttop{\vskip\z@\@plus1fill}\let\@textbottom\@texttop\fi
          \if#1b\def\@texttop{\vskip\z@\@plus1fill}\let\@textbottom\relax\fi
          \if#1s\let\@textbottom\relax\advance\parskip\z@\@plus1pt\relax\fi}
        \makeatother
        """;

    private const string SectionPagesCommand = """
        % Páginas que tiene cada sección.
        \makeatletter
        \newcommand{\sectionpage}[1]{\write\@auxout{\string\expandafter\gdef\string\csname\space page@#1\string\endcsname{\the\ReadonlyShipoutCounter}}}
        \newcommand{\sectionpages}[1]{\ifcsname page@#1@end\endcsname\the\numexpr\csname page@#1@end\endcsname-\csname page@#1@start\endcsname+1\relax\else?\fi}
        \makeatother
        """;

    private const string OddPageCommand = @"\renewcommand{\cleardoublepage}{\clearpage\ifodd\value{page}\else\thispagestyle{empty}\null\clearpage\fi}";
    private const string EvenPageCommand = @"\newcommand{\cleartoevenpage}{\clearpage\ifodd\value{page}\thispagestyle{empty}\null\clearpage\fi}";

    private readonly List<string> _pageStyles = [];
    private ImmutableArray<SectionPlan> _sections;
    private Dictionary<Block, int>? _sectionEnds;

    /// <summary>Sección que se está escribiendo.</summary>
    private int _section;

    private double _columnSep;
    private bool _columnRule;
    private bool? _usesSectionPages;

    /// <summary>La alineación vertical que está puesta en el texto escrito.</summary>
    private PageAlignment _pageAlignment;

    /// <summary>Los márgenes o algún encabezado o pie dependen de si la página es par.</summary>
    private bool TwoSided => _document.EvenAndOddHeaders || _document.Binding.Mirrored;

    private bool InColumns => _page.Columns is not null;

    /// <summary>Se escriben todas las secciones: siempre, salvo en un <c>.tex</c> abierto que conserva las suyas.</summary>
    public bool WritesSections { get; init; } = true;

    /// <summary>Un solo estilo para todo el documento va sin nombre, como se escribe a mano.</summary>
    private bool HasSingleStyle => !(Source is not null && WritesSections) && Sections[0].Style != EmptyStyle && Sections.All(s => s.Style == Sections[0].Style);

    private ImmutableArray<SectionPlan> Sections => _sections.IsDefault ? _sections = PlanSections() : _sections;

    private double TextWidthOf(PageSetup page)
    {
        var width = page.TextWidth(_document.Binding).Points;
        return Math.Max(72, page.Columns is { } columns ? (width - (columns.Spacing.Points * (columns.Count - 1))) / columns.Count : width);
    }

    /// <summary>Distancia del borde de la hoja al texto, en puntos.</summary>
    private double LeftEdge => (_page.Width - _page.Margins.Right - _page.TextWidth(_document.Binding)).Points;

    /// <summary>El párrafo que cierra cada sección, con su número.</summary>
    public int? SectionEndingAt(Block block)
    {
        _sectionEnds ??= _document.Blocks.OfType<Paragraph>().Where(p => p.Section is not null).Select((p, i) => ((Block)p, i))
            .ToDictionary(p => p.Item1, p => p.i, (IEqualityComparer<Block>)ReferenceEqualityComparer.Instance);
        return _sectionEnds.TryGetValue(block, out var index) ? index : null;
    }

    private ImmutableArray<SectionPlan> PlanSections()
    {
        var plans = new List<SectionPlan>();
        var shown = HeaderSet.Empty;
        foreach (var (page, headers, start) in _document.Blocks.OfType<Paragraph>().Select(p => p.Section).OfType<Section>().Select(s => (s.Page, s.Headers, s.Start))
            .Append((_document.Page, _document.Headers, _document.LastSectionStart)))
        {
            shown = headers.Inherit(shown);
            plans.Add(new SectionPlan(page ?? PageSetup.Default, shown, start));
        }

        // Lo que no cambió de un .tex sigue con el estilo que ya tenía.
        string? Known(HeaderFooter? header, HeaderFooter? footer, HeaderFooter? evenHeader = null, HeaderFooter? evenFooter = null) =>
            WritesSections && Source?.PageStyles.GetValueOrDefault((header, footer, evenHeader, evenFooter)) is { } name && name != "fancy" ? name : null;

        // Cada estilo se escribe una vez aunque lo usen varias secciones.
        var names = new Dictionary<string, string>(StringComparer.Ordinal) { [string.Empty] = EmptyStyle };
        var current = _section;
        for (var i = 0; i < plans.Count; i++)
        {
            Enter(i, plans[i].Page);
            string Name(string content, string name)
            {
                if (!names.TryGetValue(content, out var known))
                {
                    names[content] = known = name;
                    _pageStyles.Add("\\fancypagestyle{" + name + "}{%\n  \\setlength{\\headwidth}{\\textwidth}%\n  \\fancyhf{}%\n" + string.Concat(content.Split('\n').Select(l => "  " + l + "%\n")) + "}");
                }

                return known;
            }

            var headers = plans[i].Headers;
            var number = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var usual = _document.EvenAndOddHeaders
                ? StyleOf((headers.Header, "fancyhead", "O"), (headers.EvenHeader, "fancyhead", "E"), (headers.Footer, "fancyfoot", "O"), (headers.EvenFooter, "fancyfoot", "E"))
                : StyleOf((headers.Header, "fancyhead", string.Empty), (headers.Footer, "fancyfoot", string.Empty));
            plans[i] = plans[i] with
            {
                Style = Known(headers.Header, headers.Footer, headers.EvenHeader, headers.EvenFooter) ?? Name(usual, "seccion" + number),
                FirstStyle = headers.TitlePage ? Known(headers.FirstHeader, headers.FirstFooter) ?? Name(StyleOf((headers.FirstHeader, "fancyhead", string.Empty), (headers.FirstFooter, "fancyfoot", string.Empty)), "primera" + number) : null,
            };
        }

        Enter(current, plans[Math.Min(current, plans.Count - 1)].Page);
        return [.. plans];
    }

    /// <summary>Empieza una sección que ya está escrita en el <c>.tex</c>.</summary>
    public void EnterSection(int section) => Enter(section, Sections[section].Page);

    private void Enter(int section, PageSetup page)
    {
        _section = section;
        _page = page;
        _textWidth = TextWidthOf(page);
    }

    // ---------------------------------------------------------------- Encabezados y pies

    /// <summary>
    /// Encabezados y pies con <c>fancyhdr</c>. Sin ninguno, la página va vacía como en Word (LaTeX numeraría las
    /// páginas por defecto).
    /// </summary>
    public string PageStyle()
    {
        var sections = Sections;
        if (_pageStyles.Count == 0)
        {
            return "\\pagestyle{" + sections[0].Style + "}\n";
        }

        // Se carga después del cuerpo: el preámbulo ya está escrito, así que se añade el paquete aquí.
        var tex = new StringBuilder("\\usepackage{fancyhdr}\n");
        if (TwoSided && Source is { TwoSided: false })
        {
            tex.Append("\\makeatletter\\@twosidetrue\\makeatother\n"); // Lo que en un documento nuevo es la opción twoside.
        }

        var single = HasSingleStyle;
        if (single)
        {
            // Uno para todo el documento: sin nombre, como se escribe a mano.
            var lines = _pageStyles[0].Split('\n').Skip(3).SkipLast(1).Select(l => l.Trim().TrimEnd('%'));
            tex.Append("\\pagestyle{fancy}\n\\fancyhf{}\n\\renewcommand{\\headrulewidth}{0pt}\n").AppendJoin('\n', lines).Append('\n');
        }
        else
        {
            tex.Append("\\renewcommand{\\headrulewidth}{0pt}\n");
        }

        foreach (var style in _pageStyles.Where(s => !single || !s.StartsWith("\\fancypagestyle{" + sections[0].Style + "}", StringComparison.Ordinal)))
        {
            tex.Append(style).Append('\n');
        }

        if (!single)
        {
            tex.Append("\\pagestyle{").Append(sections[0].Style).Append("}\n");
        }

        return tex.ToString();
    }

    private string StyleOf(params ReadOnlySpan<(HeaderFooter? Story, string Command, string Pages)> slots)
    {
        var parts = new List<string>();
        foreach (var (story, command, pages) in slots)
        {
            if (story is null)
            {
                continue;
            }

            foreach (var (at, content) in Positions(story, footer: command == "fancyfoot"))
            {
                parts.Add($"\\{command}[{at}{pages}]{{{content}}}");
            }

            // La línea que lo separa del texto: el borde de abajo del encabezado o el de arriba del pie.
            var head = command == "fancyhead";
            var paragraphs = story.Blocks.OfType<Paragraph>().Select(_styles.Resolve).ToList();
            if ((head ? paragraphs.LastOrDefault()?.Borders.Bottom : paragraphs.FirstOrDefault()?.Borders.Top) is { IsVisible: true } line)
            {
                var name = head ? "head" : "foot";
                parts.Add(Invariant($"\\renewcommand{{\\{name}rulewidth}}{{{Number(line.Thickness)}bp}}"));
                if (line.Color is { } color && IsColor(color) && color != "000000")
                {
                    Use("xcolor");
                    parts.Add($"\\renewcommand{{\\{name}rule}}{{{{\\color[HTML]{{{color.ToUpperInvariant()}}}\\hrule width\\headwidth height\\{name}rulewidth\\vskip-\\{name}rulewidth" + (head ? string.Empty : "\\vskip\\footruleskip") + "}}");
                }
            }
        }

        return string.Join('\n', parts);
    }

    /// <summary>Lo que un encabezado o pie pone a la izquierda, en el centro y a la derecha.</summary>
    private List<(char At, string Content)> Positions(HeaderFooter story, bool footer)
    {
        (_inStory, _inFooter) = (true, footer);
        var positions = StoryPositions(story, footer);
        _inStory = false;
        return positions;
    }

    private List<(char At, string Content)> StoryPositions(HeaderFooter story, bool footer)
    {
        if (story.Blocks.Any(b => b is not Paragraph))
        {
            // Con tablas ocupa todo el ancho, como en Word.
            var width = _page.TextWidth(_document.Binding).Points;
            var inner = new StringBuilder();
            WriteBlocks(inner, story.Blocks, inTable: true, width);
            var content = string.Join("\\par ", inner.ToString().Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Replace("\n", " ", StringComparison.Ordinal);
            return content.Length == 0 ? [] : [('L', $"\\parbox[{(footer ? 't' : 'b')}]{{\\textwidth}}{{{content}}}")];
        }

        var positions = new Dictionary<char, List<string>> { ['L'] = [], ['C'] = [], ['R'] = [] };
        foreach (var paragraph in story.Blocks.OfType<Paragraph>())
        {
            var style = _styles.Resolve(paragraph);
            var pieces = SplitAtTabs(paragraph.Inlines).ConvertAll(p => Inlines(p, style, heading: false, _textWidth, tab: TabMark).Trim().Replace("\n", " ", StringComparison.Ordinal));
            if (pieces.TrueForAll(p => p.Length == 0))
            {
                continue;
            }

            // Los estilos Encabezado y Pie de Word tienen una tabulación centrada y otra a la derecha.
            if (pieces.Count is 2 or 3)
            {
                positions['L'].Add(pieces[0]);
                var middle = pieces.Count == 3 || style.Tabs is [{ Alignment: TabAlignment.Center }] ? 'C' : 'R';
                positions[middle].Add(pieces[1]);
                if (pieces.Count == 3)
                {
                    positions['R'].Add(pieces[2]);
                }

                continue;
            }

            var text = string.Join(TabMark, pieces);
            var at = (paragraph.Alignment ?? style.Alignment) switch
            {
                ParagraphAlignment.Center => 'C',
                ParagraphAlignment.Right => 'R',
                _ => 'L',
            };
            positions[at].Add(text.Replace(TabMark, "\\quad{}", StringComparison.Ordinal));
        }

        return [.. positions.Select(p => (p.Key, string.Join("\\\\ ", p.Value.Where(t => t.Trim().Length > 0)))).Where(p => p.Item2.Length > 0)];
    }

    /// <summary>Lo que hay entre cada dos tabulaciones.</summary>
    private static List<ImmutableArray<Inline>> SplitAtTabs(ImmutableArray<Inline> inlines)
    {
        var pieces = new List<ImmutableArray<Inline>>();
        var piece = ImmutableArray.CreateBuilder<Inline>();
        foreach (var inline in inlines)
        {
            var parts = inline is TextRun { Field: null } run ? run.Text.Split('\t') : [];
            if (parts.Length < 2)
            {
                piece.Add(inline);
                continue;
            }

            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                {
                    pieces.Add(piece.ToImmutable());
                    piece.Clear();
                }

                if (parts[i].Length > 0)
                {
                    piece.Add(new TextRun(parts[i], ((TextRun)inline).Format) { Wrapper = inline.Wrapper });
                }
            }
        }

        pieces.Add(piece.ToImmutable());
        return pieces;
    }

    /// <summary>Alto aproximado en puntos de un encabezado o pie: el de sus líneas, imágenes y filas.</summary>
    private double HeightOf(IEnumerable<Block> blocks) => blocks.Sum(block => block switch
    {
        Paragraph paragraph when _styles.Resolve(paragraph) is var style =>
            style.SpaceBefore + style.SpaceAfter + Math.Max(LinePitch(style), paragraph.Inlines.OfType<Image>().Where(i => i.Floating is null).Select(i => i.Height.Points).DefaultIfEmpty(0).Max()),
        Table table => table.Rows.Sum(r => r.Cells.Select(c => HeightOf(c.Blocks)).DefaultIfEmpty(0).Max()),
        _ => 12,
    });

    // ---------------------------------------------------------------- Página

    public string Geometry() => Geometry(Sections[0], paper: true);

    private string Geometry(SectionPlan section, bool paper)
    {
        var page = section.Page;
        var margins = page.Margins;
        double Tallest(params ReadOnlySpan<HeaderFooter?> stories)
        {
            var tallest = 12.0;
            foreach (var story in stories)
            {
                tallest = story is null ? tallest : Math.Max(tallest, HeightOf(story.Blocks));
            }

            return tallest;
        }

        var options = new List<string>();
        if (paper)
        {
            if (Source is { Landscape: true })
            {
                options.Add("landscape=false"); // El tamaño ya va girado: geometry lo giraría otra vez.
            }

            options.Add("paperwidth=" + Millimeters(page.Width));
            options.Add("paperheight=" + Millimeters(page.Height));
        }

        // En Word la distancia del encabezado y del pie se mide desde el borde de la hoja, y uno alto empuja el texto.
        var headers = section.Headers;
        var head = Tallest(headers.Header, headers.EvenHeader, headers.TitlePage ? headers.FirstHeader : null);
        var pushed = margins.Top.Emu >= 0 && margins.Header.Emu > 0 && head > 14 ? Math.Max(margins.Top.Points, margins.Header.Points + head) : Math.Abs(margins.Top.Points);
        options.Add("top=" + Millimeters(Length.FromPoints(pushed)));
        options.Add("bottom=" + Millimeters(Length.FromPoints(Math.Abs(margins.Bottom.Points))));
        options.Add("left=" + Millimeters(margins.Left));
        options.Add("right=" + Millimeters(margins.Right));
        var headHeight = head > 12 ? head + 3 : 12; // fancyhdr añade un renglón mínimo.
        var headSep = pushed - margins.Header.Points - headHeight;
        if (margins.Header.Emu > 0 && headSep > -4)
        {
            options.Add("headheight=" + Number(headHeight) + "bp");
            options.Add("headsep=" + Number(headSep) + "bp");
        }

        var foot = Tallest(headers.Footer, headers.EvenFooter, headers.TitlePage ? headers.FirstFooter : null);
        // La línea base del primer renglón del pie, que en Word se apoya abajo.
        var last = (headers.Footer ?? headers.FirstFooter)?.Blocks.OfType<Paragraph>().FirstOrDefault();
        var rise = last is null ? foot : HeightOf((headers.Footer ?? headers.FirstFooter)!.Blocks) - _styles.Resolve(last).SpaceBefore - AscentOf(Uniform(last));
        var footSkip = Math.Abs(margins.Bottom.Points) - margins.Footer.Points - rise;
        if (margins.Footer.Emu > 0 && footSkip > 0)
        {
            options.Add("footskip=" + Number(footSkip) + "bp");
        }

        if (margins.Gutter > Length.Zero && _document.Binding.GutterAtTop)
        {
            // geometry no tiene encuadernación por arriba: la hoja útil empieza más abajo.
            options.Add("layoutwidth=" + Millimeters(page.Width));
            options.Add("layoutheight=" + Millimeters(page.Height - margins.Gutter));
            options.Add("layoutvoffset=" + Millimeters(margins.Gutter));
        }
        else if (margins.Gutter > Length.Zero && !_document.Binding.Mirrored && (TwoSided || Source is { TwoSided: true }))
        {
            // Con asymmetric, bindingoffset solo cuenta en las páginas impares; así, en todas.
            options.Add("layoutwidth=" + Millimeters(page.Width - margins.Gutter));
            options.Add("layoutheight=" + Millimeters(page.Height));
            options.Add("layouthoffset=" + Millimeters(margins.Gutter));
        }
        else if (margins.Gutter > Length.Zero)
        {
            options.Add("bindingoffset=" + Millimeters(margins.Gutter));
        }

        if (_document.Binding.Mirrored)
        {
            options.Add("twoside");
        }
        else if (TwoSided || Source is { TwoSided: true })
        {
            options.Add("asymmetric"); // Los márgenes no se intercambian en las páginas pares.
        }

        return string.Join(',', options);
    }

    // ---------------------------------------------------------------- Numeración

    /// <summary>Total de páginas del documento o de la sección en curso, con el formato que pida el campo.</summary>
    private string PageTotal(bool section, NumberFormat? format)
    {
        string total;
        if (section)
        {
            Define(SectionPagesCommand);
            total = Invariant($"\\sectionpages{{{_section + 1}}}");
        }
        else if (_document.SectionHeaders().Any(s => _document.PageOf(s.Section).Numbering != PageNumbering.Default))
        {
            total = "\\PreviousTotalPages"; // La última página no lleva el número de páginas que hay.
        }
        else
        {
            Use("lastpage");
            total = "\\pageref{LastPage}";
        }

        return format switch
        {
            NumberFormat.LowerRoman when !total.EndsWith('}') || section => "\\romannumeral" + total + " ",
            NumberFormat.UpperRoman when !total.EndsWith('}') || section => "\\uppercase\\expandafter{\\romannumeral" + total + "}",
            NumberFormat.Dashed => "- " + total + " -",
            _ => total + (total.EndsWith('}') ? string.Empty : "{}"),
        };
    }

    private static string PageCounter(NumberFormat format) => format switch
    {
        NumberFormat.None or NumberFormat.Bullet => string.Empty,
        NumberFormat.DecimalZero => "\\ifnum\\value{page}<10 0\\fi\\arabic{page}",
        NumberFormat.Dashed => "- \\arabic{page} -",
        _ => Counter(format, "page"),
    };

    private string PageNumber(PageNumbering numbering)
    {
        var page = PageCounter(numbering.Format);
        if (numbering.ChapterLevel is not (>= 1 and <= 5 and var level) || !_numbersHeadings)
        {
            return page;
        }

        var separator = numbering.Separator switch
        {
            ChapterSeparator.Period => ".",
            ChapterSeparator.Colon => ":",
            ChapterSeparator.EmDash => "---",
            ChapterSeparator.EnDash => "--",
            _ => "-",
        };
        return "\\the" + HeadingCommand(level) + separator + page;
    }

    /// <summary>Órdenes que cambian el formato y el número de página al empezar una sección.</summary>
    private string NumberingChange(PageNumbering before, PageNumbering now, int? start, bool continuous)
    {
        var number = PageNumber(now);
        var set = start is { } first ? Invariant($"\\setcounter{{page}}{{{first}}}") : string.Empty;
        var changes = number != PageNumber(before);
        if (!changes && start is null)
        {
            return string.Empty;
        }

        if (continuous)
        {
            // La página en curso conserva su número: el cambio espera a que salga.
            return "\\AddToHookNext{shipout/after}{" + (changes ? "\\gdef\\thepage{" + number + "}" : string.Empty) + set + "}\n";
        }

        if (start is not null && number == Counter(now.Format, "page") && now.Format is not (NumberFormat.Dashed or NumberFormat.DecimalZero or NumberFormat.None or NumberFormat.Bullet))
        {
            return "\\pagenumbering{" + number[1..^"{page}".Length] + "}" + (start == 1 ? string.Empty : set) + "\n";
        }

        return (changes ? "\\renewcommand{\\thepage}{" + number + "}" : string.Empty) + set + "\n";
    }

    // ---------------------------------------------------------------- Notas

    /// <summary>El signo de cada nota como en Word, que los repite: *, †, ‡, §, **... <c>\fnsymbol</c> usa otros y acaba en el noveno.</summary>
    private const string NoteSymbolCommand = """
        \ExplSyntaxOn
        \cs_new:Npn \notesymbol #1 { \prg_replicate:nn { \int_div_truncate:nn { \value{#1} - 1 } { 4 } + 1 } { \int_case:nn { \int_mod:nn { \value{#1} - 1 } { 4 } } { {0}{*} {1}{\textdagger} {2}{\textdaggerdbl} {3}{\textsection} } } }
        \ExplSyntaxOff
        """;

    /// <summary>
    /// <c>\notesperpage{n}</c>: desde ahí, las notas de cada página empiezan en n (0 lo quita). La página de cada una se
    /// anota en el <c>.aux</c>, así que hay que compilar dos veces.
    /// </summary>
    private const string NotesPerPageCommand = """
        \makeatletter
        \newcount\notes@seen
        \newcount\notes@from
        \newcommand{\notesperpage}[1]{\global\notes@from=#1\relax}
        \newcommand{\notes@page}[2]{\expandafter\gdef\csname notes@p@#1\endcsname{#2}}
        \newcommand{\notes@step}{\ifnum\notes@from>0
          \global\advance\notes@seen by 1
          \edef\notes@now{\write\@auxout{\string\notes@page{\the\notes@seen}{\noexpand\the\noexpand\ReadonlyShipoutCounter}}}\notes@now
          \expandafter\ifx\csname notes@p@\the\notes@seen\expandafter\endcsname\csname notes@p@\number\numexpr\notes@seen-1\relax\endcsname\else
            \setcounter{footnote}{\numexpr\notes@from-1\relax}\fi\fi}
        \AddToHook{cmd/footnote/before}{\notes@step}
        \makeatother
        """;

    /// <summary>Las notas al pie con número de cada sección.</summary>
    private int[]? _noteCounts;

    private int[] CountNotes()
    {
        var counts = new List<int>();
        var ends = _document.SectionHeaders().Select(s => s.Section ?? int.MaxValue).ToList();
        counts.AddRange(ends.Select(_ => 0));
        foreach (var (note, at) in _document.Notes().Where(n => !n.Note.AtEnd && n.Note.Mark is null))
        {
            counts[ends.FindIndex(end => at.Paragraph.Steps[0] <= end)]++;
        }

        return [.. counts];
    }

    /// <summary>Órdenes que cambian el número de las notas al pie al empezar una sección.</summary>
    private string NotesChange(int index, NoteNumbering? before, NoteNumbering now)
    {
        _noteCounts ??= CountNotes();
        var earlier = _noteCounts.Take(index).Sum();
        var last = index == 0 ? 0 : _noteCounts[index - 1];
        int? running = before is null ? 0 : before.Restart == NoteRestart.EachPage ? null : before.CountBefore(earlier - last) + last;
        var tex = new StringBuilder();
        var format = NoteFormat(now.Format);
        if (format != NoteFormat(before?.Format ?? NumberFormat.Arabic))
        {
            tex.Append("\\renewcommand{\\thefootnote}{").Append(format).Append("}\n");
        }

        var paged = now.Restart == NoteRestart.EachPage;
        if (paged != (before?.Restart == NoteRestart.EachPage))
        {
            Define(NotesPerPageCommand);
            tex.Append(paged ? "\\notesperpage{1}\n" : "\\notesperpage{0}\n");
        }

        // LaTeX sigue la cuenta de la sección anterior; Word, la de todo el documento.
        if (!paged && (now.CountBefore(earlier) != running || (before is not null && now.Restart == NoteRestart.EachSection)))
        {
            tex.Append(Invariant($"\\setcounter{{footnote}}{{{now.CountBefore(earlier)}}}\n"));
        }

        return tex.ToString();
    }

    private string NoteFormat(NumberFormat format)
    {
        if (format is NumberFormat.LowerLetter or NumberFormat.UpperLetter && _document.Notes().Count(n => !n.Note.AtEnd && n.Note.Mark is null) > 26)
        {
            Warn("más de 26 notas numeradas con letras: en LaTeX van con cifras");
            return "\\arabic{footnote}";
        }

        if (format != NumberFormat.Symbols)
        {
            return Counter(format, "footnote");
        }

        Define(NoteSymbolCommand);
        return "\\notesymbol{footnote}";
    }

    // ---------------------------------------------------------------- Paso de una sección a otra

    /// <summary>Cómo empieza el cuerpo: la numeración, la primera página y las columnas de la primera sección.</summary>
    public string OpenDocument()
    {
        var first = Sections[0];
        Enter(0, first.Page);
        if (TwoSided)
        {
            Define("\\raggedbottom"); // twoside estira las páginas; Word no.
        }

        return AlignPage(0) + SectionMark("start") + NumberingChange(PageNumbering.Default, first.Page.Numbering, first.Page.Numbering.Start, continuous: false) + NotesChange(0, null, first.Page.Footnotes)
            + (first.FirstStyle is { } style ? "\\thispagestyle{" + style + "}\n" : string.Empty) + OpenColumns(0);
    }

    /// <summary>La alineación vertical de las páginas de una sección, si no es la que ya estaba.</summary>
    private string AlignPage(int section)
    {
        var alignment = Sections[section].Page.VerticalAlignment;
        if (alignment == _pageAlignment)
        {
            return string.Empty;
        }

        _pageAlignment = alignment;
        Define(PageAlignCommand);
        if (alignment is PageAlignment.Center or PageAlignment.Bottom && (_noteCounts ??= CountNotes())[section] > 0)
        {
            Warn("notas al pie en una página centrada o alineada abajo: en LaTeX van junto al texto");
        }

        return "\\pagealign{" + alignment switch { PageAlignment.Center => "c", PageAlignment.Bottom => "b", PageAlignment.Justify => "s", _ => "t" } + "}\n";
    }

    public string CloseDocument() => SectionMark("end") + CloseColumns(Sections.Length - 1);

    /// <summary>Lo que va entre la sección <paramref name="index"/> y la siguiente.</summary>
    public string NextSection(int index)
    {
        var (before, next) = (Sections[index], Sections[index + 1]);
        var continuous = next.Start == SectionStart.Continuous;
        var tex = new StringBuilder(SectionMark("end")).Append(CloseColumns(index));
        var start = next.Page.Numbering.Start;
        if (continuous)
        {
            Enter(index + 1, next.Page);
            tex.Append(SectionMark("start"));
            if (Geometry(before, paper: true) != Geometry(next, paper: true))
            {
                Warn("sección continua con otros márgenes: en LaTeX siguen los de la página en que empieza");
            }

            if (before.Page.VerticalAlignment != next.Page.VerticalAlignment)
            {
                Warn("sección continua con otra alineación vertical: en LaTeX sigue la de la página en que empieza");
            }

            tex.Append(NumberingChange(before.Page.Numbering, next.Page.Numbering, start, continuous: true)).Append(NotesChange(index + 1, before.Page.Footnotes, next.Page.Footnotes));
            if (next.Style != before.Style)
            {
                Define(NextStyleCommand);
                tex.Append("\\nextpagestyle{").Append(before.Style).Append("}{").Append(next.Style).Append("}\n");
            }

            return tex.Append(OpenColumns(index + 1)).Append('\n').ToString();
        }

        if (start is { } number && ((next.Start == SectionStart.EvenPage && number % 2 != 0) || (next.Start == SectionStart.OddPage && number % 2 == 0)))
        {
            start = number + 1;
        }

        // Con una paridad pedida, o encabezados pares e impares, puede quedar una página en blanco, como en Word.
        bool? odd = start is { } fixedStart ? _document.EvenAndOddHeaders ? fixedStart % 2 != 0 : null
            : next.Start switch { SectionStart.OddPage => true, SectionStart.EvenPage => false, _ => null };
        if (odd is { } parity)
        {
            Define(parity ? OddPageCommand : EvenPageCommand);
        }

        tex.Append(odd switch { true => "\\cleardoublepage\n", false => "\\cleartoevenpage\n", null => "\\clearpage\n" });
        if (before.Page.Width != next.Page.Width || before.Page.Height != next.Page.Height)
        {
            Define(PaperSizeCommand);
            tex.Append("\\newpapersize{").Append(Millimeters(next.Page.Width)).Append("}{").Append(Millimeters(next.Page.Height)).Append("}\n");
        }

        var geometry = Geometry(next, paper: false);
        var moved = before.Page.Width != next.Page.Width || before.Page.Height != next.Page.Height || geometry != Geometry(before, paper: false);
        if (moved)
        {
            tex.Append("\\newgeometry{").Append(geometry).Append("}\n");
        }

        Enter(index + 1, next.Page);
        tex.Append(AlignPage(index + 1)).Append(SectionMark("start")).Append(NumberingChange(before.Page.Numbering, next.Page.Numbering, start, continuous: false)).Append(NotesChange(index + 1, before.Page.Footnotes, next.Page.Footnotes));
        if (next.Style != before.Style || (moved && next.Style != EmptyStyle))
        {
            // Tras cambiar los márgenes se repite: así toma el ancho nuevo. Con un solo estilo, es «fancy».
            tex.Append("\\pagestyle{").Append(HasSingleStyle ? "fancy" : next.Style).Append("}\n");
        }

        if (next.FirstStyle is { } first)
        {
            tex.Append("\\thispagestyle{").Append(first).Append("}\n");
        }

        return tex.Append(OpenColumns(index + 1)).Append('\n').ToString();
    }

    /// <summary>Algún campo pide las páginas de su sección: hay que anotar dónde empieza y acaba cada una.</summary>
    private bool UsesSectionPages
    {
        get
        {
            static bool In(IEnumerable<Block> blocks) => blocks.Any(b => b switch
            {
                Paragraph paragraph => paragraph.Inlines.Any(i => FieldCode.Parse(i.Field)?.Name == "SECTIONPAGES"),
                Table table => table.Rows.Any(r => r.Cells.Any(c => In(c.Blocks))),
                _ => false,
            });
            return _usesSectionPages ??= In(_document.Blocks) || Sections.Any(s => Enum.GetValues<HeaderSlot>().Any(slot => s.Headers[slot] is { } story && In(story.Blocks)));
        }
    }

    private string SectionMark(string place) => UsesSectionPages ? Invariant($"\\sectionpage{{{_section + 1}@{place}}}\n") : string.Empty;

    private string OpenColumns(int section)
    {
        if (Sections[section].Page.Columns is not { } columns)
        {
            return string.Empty;
        }

        Use("multicol");
        Define("\\setlength{\\multicolsep}{0pt}\n\\raggedcolumns");
        if (!columns.Widths.IsEmpty && columns.Widths.Any(w => w.Width != columns.Widths[0].Width))
        {
            Warn("columnas de anchos distintos: en LaTeX van iguales");
        }

        var tex = new StringBuilder();
        if (Math.Abs(columns.Spacing.Points - _columnSep) > 0.01)
        {
            _columnSep = columns.Spacing.Points;
            tex.Append("\\setlength{\\columnsep}{").Append(Number(_columnSep)).Append("pt}\n");
        }

        if (columns.Separator != _columnRule)
        {
            _columnRule = columns.Separator;
            tex.Append(_columnRule ? "\\setlength{\\columnseprule}{0.5pt}\n" : "\\setlength{\\columnseprule}{0pt}\n");
        }

        return tex.Append("\\begin{").Append(ColumnsEnvironment(section)).Append(Invariant($"}}{{{columns.Count}}}\n")).ToString();
    }

    private string CloseColumns(int section) => Sections[section].Page.Columns is null ? string.Empty : "\\end{" + ColumnsEnvironment(section) + "}\n";

    /// <summary>Las columnas acaban a la misma altura solo antes de una sección continua, como en Word.</summary>
    private string ColumnsEnvironment(int section) =>
        section + 1 < Sections.Length && Sections[section + 1].Start == SectionStart.Continuous ? "multicols" : "multicols*";
}
