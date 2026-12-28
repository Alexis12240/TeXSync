using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Traduce un <c>.tex</c> al modelo en una pasada. No ejecuta TeX: reconoce las construcciones de LaTeX, da a cada nodo
/// el rango de texto de donde sale y conserva lo que no entiende como <see cref="PreservedBlock"/> o
/// <see cref="PreservedInline"/>. Las macros del usuario se expanden solo para mostrar su resultado.
/// </summary>
internal sealed partial class LatexReader
{
    /// <summary>Tablas dentro de tablas que se leen como tales; las demás se conservan sin interpretar.</summary>
    private const int MaxDepth = 6;

    /// <summary>Lista con la numeración de los títulos (<c>1</c>, <c>1.1</c>, <c>1.1.1</c>).</summary>
    private const int HeadingList = 1;

    /// <summary>La de los títulos tras <c>\appendix</c> (<c>A</c>, <c>A.1</c>).</summary>
    private const int AppendixList = 2;

    /// <summary>La de las partes (<c>I</c>, <c>II</c>).</summary>
    private const int PartList = 3;

    private readonly string _s;
    private readonly LatexSource _source;
    private readonly Dictionary<int, ListDefinition> _lists = [];
    private ResourceSet _resources = ResourceSet.Empty;
    private int _depth;
    private int _headingList = HeadingList;

    /// <summary>Lo que está abierto al leer bloques: un entorno o un grupo, con el formato y la alineación que hay dentro.</summary>
    /// <summary>Lo que separa una figura del texto de encima (<c>\intextsep</c>), en puntos.</summary>
    private const double FloatGap = 12;

    private sealed class Frame
    {
        public required string Name { get; init; }

        public required Scope? Scope { get; init; }

        public RunFormat Format { get; set; }

        public ParagraphAlignment? Alignment { get; set; }

        /// <summary>Interlineado, en veces el sencillo.</summary>
        public required double Stretch { get; set; }

        /// <summary>El <c>\parskip</c> que vale dentro; <c>null</c> es el del texto.</summary>
        public double? ParSkip { get; set; }

        /// <summary>El espacio que deja al cerrarse, como mínimo.</summary>
        public double SkipAfter { get; set; }

        /// <summary>Las medidas de la lista, si es una, y si ya empezó algún elemento.</summary>
        public ListSkips? Skips { get; set; }

        public bool HasItems { get; set; }

        /// <summary>Las medidas de las tablas al abrirlo, que vuelven al cerrarlo.</summary>
        public TableLook? Tables { get; set; }

        public ParagraphFormat Indent { get; set; } = ParagraphFormat.None;

        /// <summary>Ancho de la caja en la que está (<c>minipage</c>, <c>subfigure</c>, <c>column</c>), en puntos; <c>null</c> = el del texto.</summary>
        public double? Box { get; set; }

        /// <summary>Las columnas de un <c>columns</c> de Beamer y la que se está leyendo.</summary>
        public ImmutableArray<SlideColumn> Columns { get; init; } = [];

        public SlideColumn? Column { get; set; }

        /// <summary>Lo último numerado al abrirlo, que vuelve a serlo al cerrarlo.</summary>
        public SourceBlock? Numbered { get; init; }

        /// <summary>Ya se leyó algún párrafo en él.</summary>
        public bool HasContent { get; set; }

        /// <summary>Etiquetas de las subfiguras de un flotante, que esperan su leyenda.</summary>
        public List<string> Parts { get; } = [];
    }

    private LatexReader(string text, Encoding encoding, string? directory, Dictionary<string, ReadOnlyMemory<byte>>? loose = null)
    {
        var newLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var includes = new List<LatexInclude>();
        text = directory is null ? text : LatexIncludes.Expand(text, directory, newLine, Decode, includes);
        _s = text;
        _source = new LatexSource
        {
            Text = text,
            Encoding = encoding,
            Directory = directory,
            NewLine = newLine,
            Includes = includes,
            Loose = loose ?? [],
        };
    }

    /// <param name="name">Nombre del archivo sin extensión, para encontrar su <c>.bbl</c>.</param>
    public static Document Import(byte[] bytes, string? directory, string? name = null)
    {
        var (text, encoding) = Decode(bytes);
        return new LatexReader(text, encoding, directory).Read(name);
    }

    /// <summary>Interpreta un texto escrito en la app. <paramref name="loose"/> son sus imágenes y fuentes que aún no están en el disco.</summary>
    public static Document Import(string text, Encoding encoding, string? directory, string? name, Dictionary<string, ReadOnlyMemory<byte>> loose) =>
        new LatexReader(text, encoding, directory, loose).Read(name);

    /// <summary>UTF-8 (con o sin marca) o, si no es válido, Latin-1, que usan muchos <c>.tex</c> antiguos.</summary>
    internal static (string Text, Encoding Encoding) Decode(byte[] bytes)
    {
        var bom = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]);
        try
        {
            return (new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), new UTF8Encoding(bom));
        }
        catch (DecoderFallbackException)
        {
            return (Encoding.Latin1.GetString(bytes), Encoding.Latin1);
        }
    }

    private Document Read(string? name)
    {
        if (SlideObjectsReader.Read(_source, tex => new LatexReader(tex, _source.Encoding, _source.Directory, _source.Loose).Read(null)) is { } placed)
        {
            return placed;
        }

        var (start, end) = Body();
        _source.IsFragment = start == 0;
        ReadLocalPackages(); // Primero: lo que define el documento manda.
        ReadDefinitions();
        ReadPreamble(start);
        ChooseFonts(start);
        ReadPageStyles(start);
        FindBibliography(name);

        _source.Body = new Story { Start = start, End = end };
        ReadStory(_source.Body, new Frame { Name = string.Empty, Scope = null, Stretch = _normalStretch });
        PlaceNotes();
        var last = FinishSections();

        var document = new Document([.. _source.Body.Blocks.Select(b => (Block)b.Node)], _source)
        {
            Kind = _kind,
            Page = last.Page,
            Headers = last.Headers,
            LastSectionStart = last.Start,
            EvenAndOddHeaders = EvenAndOdd,
            Binding = new PageBinding(_twoSided && !_asymmetric, _gutterAtTop),
            Styles = Styles(),
            Resources = _resources,
            Works = _works,
            Hyphenation = _kind == DocumentKind.Presentation || KeepsWords().IsMatch(_s) ? Hyphenation.Off : Hyphenation.Off with { Automatic = true },
            CitationStyle = CitationStyleOf(),
            Info = Info(),
        };
        _source.FontCommands[_monoFont ?? LatexWriter.MonospaceFont] = "\\ttfamily";
        _source.FontCommands[_sansFont ?? LatexWriter.SansFont] = "\\sffamily";
        foreach (var (command, font) in _fontFamilies)
        {
            _source.FontCommands[font] = "\\" + command;
        }

        document = Resolve(document);
        (_source.TwoSided, _source.Landscape) = (_twoSided, _paper.Landscape);
        _source.Original = document;
        return document;
    }

    /// <summary>El cuerpo del documento; todo el texto si no hay <c>\begin{document}</c>.</summary>
    private (int Start, int End) Body()
    {
        const string begin = "\\begin{document}";
        for (var at = _s.IndexOf(begin, StringComparison.Ordinal); at >= 0; at = _s.IndexOf(begin, at + 1, StringComparison.Ordinal))
        {
            var line = at == 0 ? 0 : _s.LastIndexOf('\n', at - 1) + 1;
            if (!_s.AsSpan(line, at - line).Contains('%'))
            {
                var end = _s.LastIndexOf("\\end{document}", StringComparison.Ordinal);
                return (at + begin.Length, end > at ? end : _s.Length);
            }
        }

        return (0, _s.Length);
    }

    // ---------------------------------------------------------------- Bloques

    private void ReadStory(Story story, Frame root, ParagraphAlignment? alignment = null)
    {
        var frames = new Stack<Frame>();
        root.Alignment ??= alignment;
        Push(root);
        var extras = new List<Range>();
        var inBody = ReferenceEquals(story, _source.Body);
        var pageBreak = false;
        var noIndent = false;
        (double Indent, int After)? hanging = null; // \hangindent y \hangafter: solo para este párrafo.
        var pendingItem = false;
        var itemText = string.Empty;
        double? space = null; // El de las órdenes que preceden al siguiente párrafo.
        var stays = false;
        var skips = new Skips();
        var spaced = _kind != DocumentKind.Presentation;
        var at = story.Start;
        var end = story.End;

        void Push(Frame frame)
        {
            frame.Tables = _tables;
            frame.ParSkip ??= frames.Count > 0 ? frames.Peek().ParSkip : null;
            frames.Push(frame);
        }

        Frame Pop()
        {
            var closed = frames.Pop();
            _tables = closed.Tables ?? _tables;
            return closed;
        }

        // El primero ocupa el sitio de \maketitle; los demás van justo detrás, sin texto propio aquí.
        void AddTitle(int from, int to)
        {
            foreach (var (style, range) in TitleParts())
            {
                var read = ReadInlines(LatexLexer.Blank(_s, range.Start.Value, range.End.Value), range.End.Value, default, single: true);
                Add(new Paragraph(style, [.. read.Inlines.Select(i => (Inline)i.Node)]) { Alignment = ParagraphAlignment.Center }, from, to, frames.Peek().Scope, default, read.Inlines, remote: range);
                from = to;
            }

            if (spaced && HasPlainTitle)
            {
                var center = SkipsAt(1);
                skips.Reset(center.Top + center.Extra);
                skips.Around(1.5 * NormalSize);
            }
        }

        bool OnTop(Scope? scope)
        {
            while (scope is { IsFloat: false })
            {
                scope = scope.Outer;
            }

            return scope is not null && !scope.Contains(story.Blocks.LastOrDefault()?.Scope) && LatexWriter.IsLoaded(_s, "caption");
        }

        void Add(Block node, int from, int to, Scope? scope, RunFormat ambient = default, List<SourceInline>? inlines = null, SourceTable? table = null, Range? remote = null, bool generated = false, bool numbered = false)
        {
            if (_slide is { } untitled && ReferenceEquals(story, _source.Body))
            {
                // Una diapositiva sin título también empieza en su párrafo, que se puede rellenar.
                _slide = null;
                Add(new Paragraph(Slides.TitleStyle, []), untitled.Position, untitled.Position, untitled.Scope, generated: true);
            }

            var starts = inBody && (_break is not null || _open is null || pageBreak);
            if (spaced && !(generated && node is Paragraph { StyleId: null, Inlines.Length: 0 }))
            {
                node = Spaced(node, skips, frames.Peek().ParSkip ?? _parSkip, starts, story.Blocks.LastOrDefault(), OnTop(scope), gap =>
                {
                    var last = story.Blocks[^1].End;
                    Add(new Paragraph(null, []) { Format = new ParagraphFormat(SpaceBefore: 0, SpaceAfter: 0, ExactLineHeight: gap) }, last, last, scope: null, generated: true);
                });
            }

            if (inBody)
            {
                starts = _break is not null || _open is null;
                if (!spaced && space is { } given && !generated)
                {
                    node = !starts || stays ? WithSpace(node, given, starts, story.Blocks.LastOrDefault()) : node;
                    (space, stays) = (null, false);
                }

                if (BeginBlock(story, isTitle: remote is not null))
                {
                    (pageBreak, _break) = (false, null);
                    node = node is Paragraph { Format.PageBreakBefore: true } starting ? starting with { Format = starting.Format with { PageBreakBefore = null } } : node;
                }

                _break = generated ? _break : null;
                _pendingCommands.Clear();
            }

            node = frames.Peek().Column is { } column && !generated ? node with { Column = column } : node;
            var block = new SourceBlock
            {
                Story = story,
                Index = story.Blocks.Count,
                Node = node,
                Scope = scope,
                Start = from,
                End = to,
                ItemText = pendingItem ? itemText : null,
                Ambient = ambient,
                Inlines = inlines ?? [],
                Extras = extras.Count == 0 ? [] : [.. extras],
                Remote = remote,
                Table = table,
                IsGenerated = generated,
            };
            block.Node = _source.Register(node, block);
            story.Blocks.Add(block);
            if (generated)
            {
                return;
            }

            Complete(block, numbered || (pendingItem && node is Paragraph { List: { } item } && _listLevels.GetValueOrDefault((item.List, item.Level))?.Format is not (null or NumberFormat.Bullet)));
            extras.Clear();
            pageBreak = noIndent = pendingItem = false;
            hanging = null;
        }

        Paragraph Style(Paragraph paragraph, Frame frame, ParagraphAlignment? own)
        {
            var format = frame.Indent;
            var aligned = own ?? frame.Alignment;
            var item = pendingItem ? frame.Scope?.List : null;
            if (pageBreak)
            {
                format = format with { PageBreakBefore = true };
            }

            if (pendingItem && frame.Name == "description" && _kind != DocumentKind.Presentation)
            {
                format = format with { FirstLineIndent = Math.Round((frames.Skip(1).FirstOrDefault()?.Indent.LeftIndent ?? _leftSkip) - (format.LeftIndent ?? 0), 1) }; // La etiqueta sale al margen.
            }

            if (item is null && _parIndent != 0 && format.FirstLineIndent is null && (noIndent || aligned is not null || !KeepsIndent(frame.Scope) || _depth > 0))
            {
                format = format with { FirstLineIndent = 0 };
            }

            if (hanging is var (hang, after) && after > 0)
            {
                format = format with { LeftIndent = (format.LeftIndent ?? _leftSkip) + hang, FirstLineIndent = (format.FirstLineIndent ?? _parIndent) - hang };
            }

            if (Fills(paragraph) is { Length: > 0 } fills)
            {
                format = format with { Tabs = fills };
            }

            if (_lineRule is { } rule)
            {
                format = format with { Borders = new BorderSet { Bottom = rule } };
                _lineRule = null;
            }

            return paragraph with { Alignment = aligned, Format = Spread(format, frame), List = item };
        }

        // Lo que empuja \hfill llega al margen derecho; con dos, lo de en medio queda centrado.
        ImmutableArray<TabStop> Fills(Paragraph paragraph)
        {
            var leaders = paragraph.Inlines.OfType<PreservedInline>()
                .Where(i => i.Kind is "hfill" or "dotfill" or "hrulefill")
                .Select(i => i.Kind switch { "dotfill" => TabLeader.Dot, "hrulefill" => TabLeader.Underscore, _ => TabLeader.None })
                .ToList();
            return leaders switch
            {
                [var only] => [new TabStop(LineWidth, TabAlignment.Right, only)],
                [var first, var second] => [new TabStop(LineWidth / 2, TabAlignment.Center, first), new TabStop(LineWidth, TabAlignment.Right, second)],
                _ => [],
            };
        }

        static ParagraphFormat BreakBefore(bool breaks) => breaks ? new ParagraphFormat { PageBreakBefore = true } : ParagraphFormat.None;

        // Con otro tamaño de letra cambian también sus líneas, y no en la misma proporción.
        ParagraphFormat Spread(ParagraphFormat format, Frame frame) =>
            frame.Format.Size is { } size && Math.Abs(size - NormalSize) > 0.1 && _kind != DocumentKind.Presentation
                ? format with { LineSpacing = Multiple(frame.Stretch * PitchOf(size), size, frame.Format.Font ?? _mainFont) }
                : Stretched(format, frame.Stretch);

        ParagraphFormat Stretched(ParagraphFormat format, double stretch) =>
            Math.Abs(stretch - _normalStretch) > 0.001 ? format with { LineSpacing = LineSpacingOf(stretch) } : format;

        void Empty()
        {
            // Un \item sin texto también es un párrafo de la lista.
            var position = Math.Min(at, end);
            while (position > story.Start && LatexLexer.IsSpace(_s[position - 1]))
            {
                position--;
            }

            Add(Style(new Paragraph(null, []), frames.Peek(), null), position, position, frames.Peek().Scope, frames.Peek().Format);
        }

        // Lo que muestra un entorno sin que esté escrito: «Resumen», «Referencias».
        void Title(string text, string? style, int position, Scope? scope) =>
            Add(new Paragraph(style, [new PreservedInline("title", text) { Format = new RunFormat(Bold: style is null, Size: style is null ? frames.Peek().Format.Size : null) }])
            {
                Alignment = style is null ? ParagraphAlignment.Center : null,
                Format = style is null ? Spread(new ParagraphFormat(FirstLineIndent: 0) { KeepWithNext = true }, frames.Peek()) : ParagraphFormat.None,
                Unlisted = true,
            }, position, position, scope, generated: true);

        void Single(string style, int level, int from, int open, int close, Frame frame)
        {
            var name = LatexLexer.Command(_s, from, end, out _);
            var starred = _s[from..open].Contains('*');
            var look = new RunFormat(Italic: style == "Caption" && _captionItalic && _captionLabelUpright);
            var scope = new Scope(frame.Scope, name) { Open = _s[from..(open + 1)], Close = "}", IsSingle = true, Format = look };
            var inner = LatexLexer.Blank(_s, open + 1, close);
            var read = ReadInlines(inner, close, look, single: true);
            var paragraph = new Paragraph(style, [.. read.Inlines.Select(i => (Inline)i.Node)]);
            if (style == "Caption" && !_centeredCaptions && _captionLook is null && WidthOf(paragraph) * (_captionSize / NormalSize) > LineWidth * 0.86)
            {
                paragraph = paragraph with { Alignment = ParagraphAlignment.Justify }; // Con el nombre y el número pasa de un renglón: no va centrada.
            }

            if (level > 0)
            {
                paragraph = paragraph with
                {
                    List = starred ? null : name == "part" ? new ListItem(PartList, 0) : level <= _numberedLevels ? new ListItem(_headingList, level - 1) : null,
                    Unlisted = starred,
                    // Con titlesec, el título ya dice cuánto miden sus líneas.
                    Format = _headingLooks.GetValueOrDefault(name)?.Pitch is not null ? BreakBefore(pageBreak) : Stretched(BreakBefore(pageBreak), frame.Stretch),
                };
            }

            Add(paragraph, inner, Math.Max(inner, read.End), scope, look, read.Inlines, numbered: paragraph.List is not null);
            noIndent = level > 0 && !_indentsFirst;
        }

        // El texto entre llaves de un título de diapositiva o de recuadro; from es donde empieza su orden, si la tiene.
        void SlideText(string style, int from, int open, int close, Scope? outer)
        {
            _slide = style == Slides.TitleStyle ? null : _slide;
            var inner = LatexLexer.Blank(_s, open + 1, close);
            var read = ReadInlines(inner, close, default, single: true);
            Add(new Paragraph(style, [.. read.Inlines.Select(i => (Inline)i.Node)]), inner, Math.Max(inner, read.End),
                new Scope(outer, "frametitle") { Open = _s[from..(open + 1)], Close = "}", IsSingle = true }, default, read.Inlines);
        }

        // Un párrafo hasta la línea en blanco o la siguiente construcción de bloque.
        void Read(bool label)
        {
            var frame = frames.Peek();
            _stretch = null;
            _labelFormat = frame.Format with { Bold = frame.Format.Bold || frame.Name == "description" };
            var text = ReadInlines(at, end, frame.Format, single: false, label, inBody);
            frame.Stretch = _stretch ?? frame.Stretch;
            if (text.Inlines.Count > 0)
            {
                var paragraph = new Paragraph(null, [.. text.Inlines.Select(i => (Inline)i.Node)]);
                noIndent |= IsBlockDrawing(at);
                paragraph = Style(paragraph, frame, text.Alignment);
                if (!spaced && !frame.HasContent && LatexCommands.Floats.Contains(frame.Name) && text.Inlines.Exists(i => i.Node is Image))
                {
                    paragraph = paragraph with { Format = paragraph.Format with { SpaceBefore = FloatGap } };
                }

                frame.HasContent = true;
                Add(paragraph, at, text.End, frame.Scope, frame.Format, text.Inlines);
            }

            frame.Format = text.Trailing;
            at = Math.Max(text.Next, at + (text.Next > at ? 0 : 1));
        }

        while (at < end)
        {
            var c = _s[at];
            if (LatexLexer.IsSpace(c))
            {
                at = LatexLexer.Spaces(_s, at, end, out _);
                continue;
            }

            if (c == '%')
            {
                var line = _s.IndexOf('\n', at, end - at);
                extras.Add(at..(line < 0 ? end : line));
                at = LatexLexer.Comment(_s, at, end);
                continue;
            }

            var frame = frames.Peek();
            _box = frame.Box;
            if (c == '}')
            {
                if (frame.Name == "{")
                {
                    Pop();
                }

                at++;
                continue;
            }

            if (c == '{' && IsBlockGroup(at, end))
            {
                Push(new Frame
                {
                    Name = "{",
                    Scope = new Scope(frame.Scope, "{") { Open = "{", Close = "}", List = null, Alignment = frame.Alignment, Format = frame.Format },
                    Format = frame.Format,
                    Alignment = frame.Alignment,
                    Indent = frame.Indent,
                    Stretch = frame.Stretch,
                    Box = frame.Box,
                    Column = frame.Column,
                });
                at++;
                continue;
            }

            if (c == '\\')
            {
                var name = LatexLexer.Command(_s, at, end, out var next);
                if (Drawing(name, at, end) is not null)
                {
                    Read(label: false); // Un dibujo es parte de un párrafo, como una imagen.
                    continue;
                }

                if (inBody && PageOrder(name, ref next, end, frame))
                {
                    pageBreak |= _break is not null;
                    _pendingCommands.Add(at..next);
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                if (StretchOf(name, ref next, end) is { } stretch)
                {
                    frame.Stretch = stretch;
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                if (SpaceOf(name, ref next, end, out var kept) is { } added && (inBody || spaced))
                {
                    space = (space ?? 0) + added;
                    stays |= kept;
                    skips.Glue(added, kept);
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                if (TableOrder(name, ref next, end))
                {
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                if (spaced && ListOrder(name, ref next, end, frame))
                {
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                if (IndentOf(name, ref next, end, frame.Indent) is { } indent)
                {
                    frame.Indent = indent;
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                if (HangOf(name, ref next, end, hanging) is { } hung)
                {
                    hanging = hung;
                    noIndent |= name == "hangpara";
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                switch (name)
                {
                    case "begin":
                        var environment = Environment(ref next, end);
                        next = Overlay(next, end);
                        if (_kind == DocumentKind.Presentation && environment == "frame")
                        {
                            LatexLexer.Arguments(_s, ref next, end, "oo");
                            var titles = SlideTitles(ref next, end);
                            var opened = OpenEnvironment(environment, at, next, frame, null);
                            Push(opened);
                            _slide = (next, opened.Scope);
                            at = next;
                            foreach (var (style, open, stop) in titles)
                            {
                                SlideText(style, open, open, stop, opened.Scope);
                                at = stop + 1;
                            }

                            continue;
                        }

                        if (LatexCommands.Formulas.ContainsKey(environment))
                        {
                            break; // Una fórmula es parte de un párrafo.
                        }

                        if (environment == "wrapfigure" && Wrapped(next, end) is not null)
                        {
                            break; // Una imagen con el texto alrededor es del párrafo que la rodea.
                        }

                        if ((pendingItem || _prefix is not null) && (IsList(environment) || LatexCommands.Tables.ContainsKey(environment)))
                        {
                            Empty();
                        }

                        if (IsList(environment))
                        {
                            var begins = StartsParagraph(at, story, skips);
                            Push(OpenList(environment, at, ref next, end, frame));
                            at = next;
                            if (environment == "thebibliography")
                            {
                                BeginChapter(_source.HeadingCommands[0], inBody);
                                Title(BibliographyTitle, "Heading1", at, frame.Scope);
                            }

                            OpenSkips(frames.Peek(), frames.Peek().Skips!, begins, frame.ParSkip ?? _parSkip, skips);

                            continue;
                        }

                        if (LatexCommands.Tables.TryGetValue(environment, out var columns))
                        {
                            if (ReadTable(environment, columns, at, next, end, frame) is { } table)
                            {
                                Add(table.Node, at, table.End, frame.Scope, frame.Format, table: table.Source);
                                at = table.End;
                                continue;
                            }
                        }
                        else if (_theorems.GetValueOrDefault(environment) is var theorem && (IsTransparent(environment, out var arguments) || theorem is not null))
                        {
                            var given = LatexLexer.Arguments(_s, ref next, end, arguments ?? "o");
                            _wrapSide = environment == "wrapfigure" && given.Length > 1 && given[1] is { } side ? _s[side] : _wrapSide;
                            var boxed = BoxTitle(environment, ref next, end);
                            var begins = StartsParagraph(at, story, skips);
                            Push(OpenEnvironment(environment, at, next, frame, theorem));
                            if (spaced && LatexCommands.Floats.Contains(environment) && environment is not ("wrapfigure" or "wraptable" or "subfigure" or "subtable"))
                            {
                                skips.Around(FloatSkip);
                                (frames.Peek().ParSkip, frames.Peek().SkipAfter) = (0, FloatSkip);
                            }
                            else if (theorem is not null || environment is "center" or "flushleft" or "flushright" or "proof" or "quote" or "quotation" or "verse")
                            {
                                var around = SkipsAt(ListDepth(frame.Scope) + 1);
                                around = around with { Top = _topSep ?? around.Top, Extra = _parTopSep ?? around.Extra };
                                OpenSkips(frames.Peek(), environment switch { "quote" or "verse" => around, "quotation" => around with { Paragraph = 0 }, _ => around with { Paragraph = frame.ParSkip ?? _parSkip } }, begins, frame.ParSkip ?? _parSkip, skips);
                            }

                            at = next;
                            if (boxed is { } heading1)
                            {
                                SlideText(Slides.BlockTitleStyle, at, at, heading1, frames.Peek().Scope);
                                at = heading1 + 1;
                            }

                            var called = given.Length > 0 && given[0] is { } own ? LatexLexer.PlainText(_s, own.Start.Value, own.End.Value) : string.Empty;
                            if (theorem is not null)
                            {
                                _prefix = TheoremPrefix(theorem, called);
                            }
                            else if (environment == "proof")
                            {
                                _prefix = [new PreservedInline("proof", (called.Length > 0 ? called : Words.Proof) + ". ") { Format = new RunFormat(Italic: true) }];
                            }
                            else if (environment == "abstract")
                            {
                                var (top, extra) = (SkipsAt(1).Top - BySize(4, 3, 1), BySize(2, 3, 3)); // Las de \small.
                                skips.AtLeast(top + extra);
                                Title(Word("abstractname", Words.Abstract), null, at, frame.Scope);
                                if (frames.Peek().Format.Size is { } small)
                                {
                                    skips.Reset(top + extra);
                                    skips.Glue(-0.5 * small);
                                    (frames.Peek().ParSkip, frames.Peek().SkipAfter) = (0, top + extra);
                                }
                            }
                            else if (environment == "frontmatter")
                            {
                                AddTitle(at, at); // Elsevier no usa \maketitle: el título va donde empieza.
                            }
                            else if (environment == "subequations")
                            {
                                _subEquation = 1;
                            }

                            continue;
                        }

                        var close = EnvironmentEnd(environment, next, end);
                        if (close.Content < 0)
                        {
                            at = next; // Sin cierre: solo se conserva la orden.
                            continue;
                        }

                        var inside = _s[next..close.Content];
                        Add(new PreservedBlock(environment, LatexCommands.Verbatim.Contains(environment) ? inside.Trim('\r', '\n') : LatexLexer.PlainText(inside, 0, inside.Length)),
                            at, close.End, frame.Scope);
                        at = close.End;
                        continue;

                    case "end":
                        var closed = Environment(ref next, end);
                        if (pendingItem)
                        {
                            Empty();
                        }

                        if (closed == "bordes" && frame.Name == closed && !frame.Scope!.Contains(story.Blocks.LastOrDefault()?.Scope))
                        {
                            Empty(); // Sin texto es una línea de lado a lado.
                        }

                        if (closed == "frame" && _slide is { } empty)
                        {
                            _slide = null;
                            Add(new Paragraph(Slides.TitleStyle, []), empty.Position, empty.Position, empty.Scope, generated: true);
                        }

                        if (frames.SkipLast(1).Any(f => f.Name == closed)) // El marco raíz no lo cierra nadie.
                        {
                            var top = Pop();
                            for (; top.Name != closed; top = Pop())
                            {
                                top.Scope!.Close = string.Empty;
                            }

                            if (top.Scope is { IsFloat: true })
                            {
                                skips.Around(top.SkipAfter);
                                if (spaced)
                                {
                                    Together(story, top.Scope);
                                }
                            }
                            else
                            {
                                skips.AtLeast(top.SkipAfter);
                            }

                            _wrapSide = closed == "wrapfigure" ? null : _wrapSide;
                            _numbered = top.Numbered;
                            if (closed == "proof" && story.Blocks.LastOrDefault() is { Node: Paragraph, IsGenerated: false } proven && top.Scope!.Contains(proven.Scope))
                            {
                                Insert(proven, proven.Inlines.Count, proven.End, new PreservedInline("proof", "\u2003□"));
                            }
                        }

                        _prefix = null;
                        _subEquation = closed == "subequations" ? 0 : _subEquation;

                        at = next;
                        continue;

                    case "item" or "bibitem":
                        if (pendingItem)
                        {
                            Empty();
                        }

                        pendingItem = true;
                        if (frame is { Skips: { } list, HasItems: true })
                        {
                            skips.AtLeast(list.Item);
                        }

                        frame.HasItems = true;
                        next = Overlay(next, end);
                        var opening = at;
                        if (name == "bibitem")
                        {
                            if (LatexLexer.Arguments(_s, ref next, end, "om")[1] is { } entry)
                            {
                                _labels.Add(new PendingLabel(_s[entry].Trim(), Here: true));
                            }
                        }
                        else if (LatexLexer.Spaces(_s, next, end, out _) is var label && label < end && _s[label] == '[')
                        {
                            itemText = _s[opening..next];
                            at = label; // La etiqueta propia es el principio del párrafo; \item queda en la separación.
                            break;
                        }

                        itemText = _s[opening..next] + " ";
                        at = next;
                        continue;

                    case "titlepage" when _kind == DocumentKind.Presentation:
                    case "maketitle":
                        if (_kind == DocumentKind.Presentation && !frames.Any(f => f.Scope?.Name == "frame"))
                        {
                            _slide = (at, frame.Scope); // Fuera de una diapositiva, \maketitle hace la suya.
                        }

                        _firstStyle ??= _titlePages ? NoStyle : _class == "article" && _pageStyle.Name != "plain" ? StyleNamed("plain") : null;
                        AddTitle(at, next);
                        if (_titlePages && inBody)
                        {
                            // La portada va sola y, a una cara, el texto vuelve a empezar en la página 1.
                            (pageBreak, _break) = (true, SectionStart.NextPage);
                            _numbering = _twoSided ? _numbering : _numbering with { Start = 1 };
                        }

                        at = next;
                        noIndent = true;
                        continue;

                    case "caption" or "captionof":
                        var options = LatexLexer.Arguments(_s, ref next, end, name == "caption" ? "*o" : "*mo");
                        next = LatexLexer.Blank(_s, next, end);
                        if (next < end && _s[next] == '{' && LatexLexer.CloseBrace(_s, next, end) is > 0 and var caption)
                        {
                            var floating = frames.FirstOrDefault(f => f.Scope is { IsFloat: true });
                            var letter = floating is not null && frames.TakeWhile(f => f != floating).Any(f => f.Name is "subfigure" or "subtable") ? ((char)('a' + (floating.Parts.Count % 26))).ToString() : null;
                            _prefix = options[0] is not null ? null : CaptionPrefix(name == "captionof" && options[1] is { } type ? _s[type] : floating?.Name ?? "figure", letter);
                            Single("Caption", 0, at, next, caption, frame);
                            if (letter is not null)
                            {
                                // Su etiqueta se cita «1a», con el número que aún no tiene la figura.
                                var after = LatexLexer.Blank(_s, caption + 1, end);
                                var part = LatexLexer.Command(_s, after, end, out after) == "label" && LatexLexer.Arguments(_s, ref after, end, "m")[0] is { } written ? _s[written].Trim() : string.Empty;
                                floating!.Parts.Add(part);
                                _subLabels[part] = (letter, null);
                            }
                            else if (floating is not null)
                            {
                                foreach (var part in floating.Parts)
                                {
                                    _subLabels[part] = (_subLabels[part].Letter, story.Blocks[^1]);
                                }
                            }

                            at = caption + 1;
                            continue;
                        }

                        at = next;
                        continue;

                    case "frametitle" or "framesubtitle" when _kind == DocumentKind.Presentation:
                        LatexLexer.Arguments(_s, ref next, end, "ao");
                        next = LatexLexer.Blank(_s, next, end);
                        if (next < end && _s[next] == '{' && LatexLexer.CloseBrace(_s, next, end) is > 0 and var titleEnd)
                        {
                            SlideText(name == "frametitle" && _slide is not null ? Slides.TitleStyle : Slides.SubtitleStyle, at, next, titleEnd, frame.Scope);
                            next = titleEnd + 1;
                        }

                        at = next;
                        continue;

                    case "frame" when _kind == DocumentKind.Presentation:
                        LatexLexer.Arguments(_s, ref next, end, "aoo");
                        next = LatexLexer.Blank(_s, next, end);
                        if (next < end && _s[next] == '{')
                        {
                            var braces = new Scope(frame.Scope, "frame") { Open = _s[at..(next + 1)], Close = "}", Format = frame.Format };
                            Push(new Frame { Name = "{", Scope = braces, Format = frame.Format, Stretch = frame.Stretch });
                            next++;
                            _slide = (next, braces);
                        }

                        at = next;
                        continue;

                    case "part" or "section" or "subsection" or "subsubsection" when _kind == DocumentKind.Presentation:
                        // En beamer una sección no se ve en la diapositiva: solo cuenta para el índice.
                        if (LatexLexer.Arguments(_s, ref next, end, "a*om")[^1] is { } slideTitle && !HasFrames && name is "section" or "subsection")
                        {
                            SlideText(Slides.TitleStyle, at, slideTitle.Start.Value - 1, slideTitle.End.Value, frame.Scope);
                            at = next;
                            continue;
                        }

                        extras.Add(at..next);
                        at = next;
                        continue;

                    case "\\" when spaced:
                        // \\[1cm]: ReadInlines acaba ahí el párrafo para que el hueco sea suyo.
                        var breaking = next;
                        if (LatexLexer.Arguments(_s, ref breaking, end, "*o")[1] is { } gap && Natural(_s[gap]) is { } height)
                        {
                            skips.Glue(height);
                            (skips.SameParagraph, noIndent) = (true, true);
                            next = breaking;
                        }

                        at = next;
                        continue;

                    case "par" or "endgraf" or "\\" or "newline":
                        at = next;
                        continue;

                    case "centering":
                        frame.Alignment = ParagraphAlignment.Center;
                        break;

                    case "raggedright":
                        frame.Alignment = ParagraphAlignment.Left;
                        break;

                    case "raggedleft":
                        frame.Alignment = ParagraphAlignment.Right;
                        break;

                    case "justifying":
                        frame.Alignment = ParagraphAlignment.Justify;
                        break;

                    case "nopagebreak" when story.Blocks.LastOrDefault() is { Node: Paragraph { StyleId: null } together, IsGenerated: false } above:
                        above.Node = together with { Format = together.Format with { KeepWithNext = true } };
                        break;

                    case "noindent":
                        noIndent = true;
                        break;

                    case "appendix":
                        _headingList = AppendixList;
                        break;

                    case "label":
                        var argument = next;
                        var key = LatexLexer.Arguments(_s, ref argument, end, "om")[1] is { } marked ? _s[marked].Trim() : string.Empty;
                        if (_subEquation == 1)
                        {
                            _subEquationLabel = key;
                        }
                        else if (pendingItem || _prefix is not null)
                        {
                            _labels.Add(new PendingLabel(key, Here: false));
                        }
                        else if ((_numbered ?? story.Blocks.LastOrDefault(b => !b.IsGenerated)) is { } target)
                        {
                            Attach(key, target);
                        }

                        break;

                    case "phantomsection" when string.CompareOrdinal(_s, LatexLexer.Blank(_s, next, end), "\\addcontentsline", 0, 16) == 0:
                        extras.Add(at..next);
                        at = next; // Lleva al título que se acaba de leer: no empieza un párrafo.
                        continue;

                    case "addcontentsline" when story.Blocks.LastOrDefault() is { Node: Paragraph { Unlisted: true } unlisted, IsGenerated: false } last:
                        last.Node = unlisted with { Unlisted = false };
                        break;
                }

                if (name == "item")
                {
                    Read(label: true);
                    continue;
                }

                if (HeadingLevel(name) is { } heading)
                {
                    LatexLexer.Arguments(_s, ref next, end, "*o");
                    next = LatexLexer.Blank(_s, next, end);
                    BeginChapter(name, inBody);
                    if (next < end && _s[next] == '{' && LatexLexer.CloseBrace(_s, next, end) is > 0 and var close)
                    {
                        Single("Heading" + heading.ToString(System.Globalization.CultureInfo.InvariantCulture), heading, at, next, close, frame);
                        at = close + 1;
                        continue;
                    }

                    at = next;
                    continue;
                }

                if (name == "index" && OpensText(next, end))
                {
                    Read(label: false);
                    continue;
                }

                if (LatexCommands.Generated.TryGetValue(name, out var signature))
                {
                    var file = LatexLexer.Arguments(_s, ref next, end, signature) is [{ } argument, ..] ? _s[argument] : string.Empty;
                    if (Contents(name, file) is var (title, field))
                    {
                        title = _kind == DocumentKind.Presentation ? string.Empty : title; // El título es el de la diapositiva.
                        BeginChapter(title.Length > 0 ? _source.HeadingCommands[0] : string.Empty, inBody);
                        Add(new Paragraph(Fields.ContentsHeading, title.Length > 0 ? [new PreservedInline("title", title)] : []) { Field = field, Format = BreakBefore(pageBreak) }, at, next, frame.Scope);
                    }
                    else if (name is "bibliography" or "printbibliography" && _bibliography.Count > 0)
                    {
                        // El título ocupa el sitio de la orden; las entradas vienen de otro archivo.
                        BeginChapter(_source.HeadingCommands[0], inBody);
                        for (var i = 0; i < _bibliography.Count; i++)
                        {
                            Add(_bibliography[i] with { Field = FieldCode.Bibliography }, i == 0 ? at : next, next, frame.Scope, generated: i > 0);
                        }
                    }
                    else
                    {
                        Add(new PreservedBlock(name, _s[at..next]), at, next, frame.Scope);
                    }

                    at = next;
                    continue;
                }

                if (IsDeclaration(name))
                {
                    frame.Format = Declare(name, frame.Format, ref next, end);
                    extras.Add(at..next);
                    at = next;
                    continue;
                }

                if (name == "column" && NextColumn(frame) is { } column)
                {
                    frame.Box = column.Width * _textWidth; // \column{0.5\textwidth}, sin entorno.
                }

                if (IsInvisible(name, out signature) || IsDefinition(name))
                {
                    if (signature is null)
                    {
                        next = SkipDefinition(next, end);
                    }
                    else
                    {
                        if (name == "note")
                        {
                            ReadNote(at, next, end);
                        }

                        LatexLexer.Arguments(_s, ref next, end, signature);
                    }

                    if (next <= at)
                    {
                        next = at + 1;
                    }

                    extras.Add(at..next);
                    at = next;
                    continue;
                }
            }

            Read(label: false);
        }

        if (pendingItem)
        {
            Empty();
        }
    }

    /// <summary>Tras una entrada de índice sigue el texto de su párrafo.</summary>
    private bool OpensText(int next, int end)
    {
        LatexLexer.Arguments(_s, ref next, end, "om");
        var text = next;
        while (text < end && LatexLexer.IsSpace(_s[text]))
        {
            text++;
        }

        return text < end && _s.AsSpan(next, text - next).Count('\n') < 2
            && (LatexLexer.Is(_s, text, end, "\\index{") ? OpensText(text + "\\index".Length, end) : _s[text] is not ('\\' or '%'));
    }

    private static bool IsList(string environment) =>
        environment is "itemize" or "enumerate" or "description" or "thebibliography" or "compactitem" or "compactenum" or "itemize*" or "enumerate*";

    private int? HeadingLevel(string name) => name == "part" ? 1 : Array.IndexOf(_source.HeadingCommands, name) is >= 0 and var i ? i + 1 : null;

    /// <summary>Nombre del entorno tras <c>\begin</c> o <c>\end</c>.</summary>
    private string Environment(ref int next, int end) =>
        LatexLexer.Arguments(_s, ref next, end, "m")[0] is { } name ? _s[name].Trim() : string.Empty;

    /// <summary>Un flotante no se parte entre dos páginas: la figura va con su leyenda.</summary>
    private static void Together(Story story, Scope scope)
    {
        for (var i = story.Blocks.Count - 2; i >= 0 && scope.Contains(story.Blocks[i].Scope); i--)
        {
            if (story.Blocks[i] is { Node: Paragraph { Format.KeepWithNext: null } paragraph, IsGenerated: false } block)
            {
                Rewrite(block, paragraph with { Format = paragraph.Format with { KeepWithNext = true } });
            }
        }
    }

    /// <summary>Un capítulo empieza página, y en la suya no va el encabezado de las demás.</summary>
    private void BeginChapter(string command, bool inBody)
    {
        if (command != "chapter" || !inBody || _class is "ctexart")
        {
            return;
        }

        if (_open is not null)
        {
            _break ??= _twoSided ? SectionStart.OddPage : SectionStart.NextPage;
        }

        _firstStyle ??= StyleNamed("plain"); // También si es el de las demás: con sección propia, Word no se come el espacio de encima.
    }

    /// <summary>Dónde acaba un entorno abierto, contando los del mismo nombre anidados; negativo si no se cierra.</summary>
    private (int Content, int End) EnvironmentEnd(string environment, int at, int end)
    {
        var begin = "\\begin{" + environment + "}";
        var close = "\\end{" + environment + "}";
        var verbatim = LatexCommands.Verbatim.Contains(environment);
        var depth = 1;
        while (at < end)
        {
            var next = _s.IndexOf('\\', at, end - at);
            if (next < 0)
            {
                break;
            }

            if (LatexLexer.Is(_s, next, end, close))
            {
                if (--depth == 0)
                {
                    return (next, next + close.Length);
                }

                at = next + close.Length;
            }
            else if (!verbatim && LatexLexer.Is(_s, next, end, begin))
            {
                depth++;
                at = next + begin.Length;
            }
            else
            {
                at = next + (verbatim ? 1 : 2);
            }
        }

        return (-1, -1);
    }

    /// <summary>¿El grupo contiene párrafos o construcciones de bloque? Si no, es parte de un párrafo.</summary>
    private bool IsBlockGroup(int at, int end)
    {
        var close = LatexLexer.CloseBrace(_s, at, end);
        for (var i = at + 1; i < close;)
        {
            if (LatexLexer.IsSpace(_s[i]))
            {
                i = LatexLexer.Spaces(_s, i, close, out var paragraph);
                if (paragraph && i < close)
                {
                    return true;
                }
            }
            else if (_s[i] == '\\')
            {
                var name = LatexLexer.Command(_s, i, close, out i);
                if (EndsParagraph(name) || (name == "begin" && !LatexCommands.Formulas.ContainsKey(Environment(ref i, close))))
                {
                    return true;
                }
            }
            else
            {
                i = _s[i] == '%' ? LatexLexer.Comment(_s, i, close) : i + 1;
            }
        }

        return false;
    }

    /// <summary>¿Lo que hay en <paramref name="at"/> empieza párrafo, tras una línea en blanco u otra cosa que no sea texto?</summary>
    private bool StartsParagraph(int at, Story story, Skips skips) =>
        skips.Any || story.Blocks.LastOrDefault()?.Node is not Paragraph { StyleId: null } || _s[..at].AsSpan().TrimEnd() is var before && (before.EndsWith("\\par", StringComparison.Ordinal) || _s.AsSpan(before.Length, at - before.Length).Count('\n') > 1);

    /// <summary>El espacio con el que empieza y acaba una lista o un entorno que LaTeX hace con una.</summary>
    private static void OpenSkips(Frame frame, ListSkips measures, bool startsParagraph, double outer, Skips skips)
    {
        var around = measures.Top + (startsParagraph ? measures.Extra : 0);
        if (skips.AfterHeading)
        {
            skips.Under(outer - measures.Paragraph);
        }

        skips.AtLeast(around + outer - measures.Paragraph);
        (frame.ParSkip, frame.SkipAfter) = (measures.Paragraph, around);
    }

    /// <summary>Cuántas listas hay alrededor.</summary>
    private static int ListDepth(Scope? scope)
    {
        var depth = 0;
        for (; scope is not null; scope = scope.Outer)
        {
            depth += scope.IsEnvironment && (IsList(scope.Name) || scope.Name is "quote" or "quotation" or "verse") ? 1 : 0;
        }

        return depth;
    }

    /// <summary>Título y campo del índice que pide una orden; <c>null</c> si no pide ninguno.</summary>
    /// <param name="file">Extensión del índice que pide <c>\starttoc</c>, que lo pone sin título.</param>
    private (string Title, string Field)? Contents(string name, string file) => name switch
    {
        "starttoc" when (file == "lof" ? "listoffigures" : file == "lot" ? "listoftables" : "tableofcontents") is var titled => (string.Empty, Contents(titled, string.Empty)!.Value.Field),
        "tableofcontents" => (Word("contentsname", _language?.StartsWith("es", StringComparison.Ordinal) == true && _source.HeadingCommands[0] == "chapter" ? "Índice general" : Words.Contents), $"TOC \\o \"1-{_contentsDepth.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" \\h \\z \\u"),
        "listoffigures" => (Word("listfigurename", Words.Figures), $"TOC \\h \\z \\c \"{Sequence(FigureName)}\""),
        "listoftables" => (Word("listtablename", TableName == "Tabla" ? "Índice de tablas" : Words.Tables), $"TOC \\h \\z \\c \"{Sequence(TableName)}\""),
        "printindex" => (Word("indexname", Words.Index), "INDEX \\c \"1\""),
        _ => null,
    };

    /// <summary>
    /// Entornos que solo agrupan o cambian los márgenes: sus párrafos conservan la sangría de primera línea; los demás
    /// (citas, teoremas, cajas) empiezan sin ella.
    /// </summary>
    private static bool KeepsIndent(Scope? scope)
    {
        while (scope is { Name: "{" or "adjustwidth" or "adjustwidth*" or "addmargin" or "addmargin*" or "spacing" or "singlespace" or "onehalfspace" or "doublespace" or "landscape" or "sloppypar" or "bordes", Alignment: null })
        {
            scope = scope.Outer;
        }

        return scope is null;
    }

    private Frame OpenEnvironment(string name, int at, int next, Frame outer, Theorem? theorem)
    {
        var argument = at + "\\begin{}".Length + name.Length;
        ParagraphAlignment? own = name switch
        {
            "center" => ParagraphAlignment.Center,
            "flushleft" => ParagraphAlignment.Left,
            "flushright" => ParagraphAlignment.Right,
            _ => null,
        };
        var format = theorem is { Italic: true } ? outer.Format with { Italic = true } : Declare(name, outer.Format, ref next, next);
        if (name == "abstract" && HasPlainTitle && !_twoColumn && LatexCommands.FontSize("small", _fontSize) is { } small)
        {
            format = format with { Size = small };
        }

        var indent = name switch
        {
            "quote" or "quotation" or "verse" or "abstract" => outer.Indent with { LeftIndent = (outer.Indent.LeftIndent ?? 0) + 25, RightIndent = (outer.Indent.RightIndent ?? 0) + 25 },
            _ => IndentOf(name, argument, next, outer.Indent),
        };
        return new Frame
        {
            Name = name,
            Scope = new Scope(outer.Scope, name)
            {
                Open = _s[at..next],
                Close = "\\end{" + name + "}",
                IsEnvironment = true,
                IsFloat = LatexCommands.Floats.Contains(name),
                Alignment = own,
                Format = format,
            },
            Format = format,
            Alignment = own ?? outer.Alignment,
            Indent = indent,
            Box = BoxWidth(name, at) ?? outer.Box,
            Columns = name == "columns" ? SlideColumns(next) : outer.Columns,
            Column = name == "column" ? NextColumn(outer) : outer.Column,
            Stretch = LatexCommands.Floats.Contains(name) && !_s.AsSpan(at, next - at).Contains("[H]", StringComparison.Ordinal) ? _lineSpread : StretchOf(name, ref argument, next) ?? outer.Stretch,
            Numbered = _numbered,
        };
    }

    // ---------------------------------------------------------------- Listas

    private Frame OpenList(string environment, int at, ref int next, int end, Frame outer)
    {
        // Con citas de autor y año la bibliografía no lleva números.
        var numbered = environment is "enumerate" or "compactenum" or "enumerate*" || (environment == "thebibliography" && !AuthorYear);
        var argument = LatexLexer.Arguments(_s, ref next, end, environment == "thebibliography" ? "m" : "o")[0];
        if (environment == "thebibliography" && BibItem().Match(_s, next) is { Success: true } first && first.Index < end)
        {
            next = first.Index; // Antes van definiciones de órdenes, no texto.
        }

        var options = environment != "thebibliography" && argument is { } range ? _s[range] : string.Empty;
        ListItem? item = null;
        ListLevel? definition = null;
        var look = ListLook(environment, ListDepth(outer.Scope) + 1, ListsOf(environment, outer.Scope) + 1, options, 0);
        if (environment != "description")
        {
            var parent = outer.Scope;
            while (parent is not null && parent.List is null)
            {
                parent = parent.Outer;
            }

            var level = Math.Min(8, (parent?.List?.Level + 1) ?? 0);
            definition = ListLevelOf(environment, numbered, options, ListsOf(environment, outer.Scope), level) with { LeftIndent = null };
            var outerLeft = IndentIn(outer);
            var shown = definition.Text.Replace("%" + (level + 1).ToString(CultureInfo.InvariantCulture), environment == "thebibliography" ? argument is { } widest ? _s[widest] : "9" : "9", StringComparison.Ordinal);
            look = ListLook(environment, ListDepth(outer.Scope) + 1, ListsOf(environment, outer.Scope) + 1, options, WidthOf(shown, NormalSize, false, null));
            definition = definition with { LeftIndent = Math.Round(outerLeft + look.Left, 1), FirstLineIndent = -look.Gap, Alignment = look.AtLeft ? ParagraphAlignment.Left : ParagraphAlignment.Right };
            if (environment == "thebibliography" && !numbered)
            {
                definition = definition with { LeftIndent = 12, FirstLineIndent = -12, Alignment = ParagraphAlignment.Left }; // Autor y año, con sangría francesa (\bibhang).
            }

            // Un nivel interior usa la lista del exterior salvo que esta ya tenga otra cosa en ese nivel.
            var id = parent?.List?.List is { } same && (!_listLevels.TryGetValue((same, level), out var used) || used == definition) ? same : 0;
            if (id == 0)
            {
                id = _lists.Count == 0 ? PartList + 1 : _lists.Keys.Max() + 1;
                var sequence = options.Contains("resume", StringComparison.Ordinal) && _lastNumbered > 0 ? _lists[_lastNumbered].Sequence : id;
                _lists[id] = ListDefinition.Default(numbered, sequence);
            }

            _lists[id] = _lists[id] with { Levels = _lists[id].Levels.SetItem(level, definition) };
            _listLevels[(id, level)] = definition;
            if (numbered)
            {
                _lastNumbered = id;
            }

            item = new ListItem(id, level);
        }

        var left = definition?.LeftIndent ?? Math.Round(IndentIn(outer) + look.Left, 1);
        return new Frame
        {
            Skips = look.Skips,
            Name = environment,
            Scope = new Scope(outer.Scope, environment)
            {
                Open = _s[at..next],
                Close = "\\end{" + environment + "}",
                IsEnvironment = true,
                List = item,
                ItemText = environment == "thebibliography" ? "\\bibitem{} " : "\\item ",
                Format = outer.Format,
            },
            Format = outer.Format,
            Alignment = outer.Alignment,
            Indent = ParagraphFormat.None with { LeftIndent = left },
            Box = (outer.Box ?? _box) - left + IndentIn(outer),
            Columns = outer.Columns,
            Column = outer.Column,
            Stretch = outer.Stretch,
            Numbered = _numbered,
        };
    }

    /// <summary>La sangría que ya hay donde empieza una lista.</summary>
    private double IndentIn(Frame outer) => outer.Indent.LeftIndent ?? _leftSkip;

    /// <summary>Cuántas listas de la misma clase hay alrededor: de ellas dependen la viñeta y la forma del número.</summary>
    private static int ListsOf(string environment, Scope? scope)
    {
        var count = 0;
        for (; scope is not null; scope = scope.Outer)
        {
            count += scope.IsEnvironment && IsList(scope.Name) && scope.Name.Contains("enum", StringComparison.Ordinal) == environment.Contains("enum", StringComparison.Ordinal) ? 1 : 0;
        }

        return count;
    }

    /// <summary>Babel en español cambia las viñetas y los números de las listas y pone un punto tras los de los títulos.</summary>
    private bool SpanishLayout => _language?.StartsWith("es", StringComparison.Ordinal) == true && LatexWriter.IsLoaded(_s, "babel") && !SpanishOptions().IsMatch(_s);

    /// <summary>El documento pide que no se dividan las palabras.</summary>
    [GeneratedRegex(@"^[^%\n]*(?:\\(?:hyphenpenalty|pretolerance)\s*=?\s*10000|\\usepackage\[[^]]*none[^]]*\]\{hyphenat\})", RegexOptions.Multiline)]
    private static partial Regex KeepsWords();

    [GeneratedRegex(@"es-(?:nolayout|minimal|noitemize|sloppy)")]
    private static partial Regex SpanishOptions();

    [GeneratedRegex(@"(?<![\\%])\\bibitem(?![a-zA-Z])")]
    private static partial Regex BibItem();

    private readonly Dictionary<(int List, int Level), ListLevel> _listLevels = [];
    private int _lastNumbered;

    /// <summary>Nivel de una lista con la numeración de LaTeX o la de las opciones (<c>label=(\alph*)</c>, <c>start=3</c>, <c>[a)]</c>).</summary>
    private ListLevel ListLevelOf(string environment, bool numbered, string options, int depth, int level)
    {
        var indent = 25d * (level + 1);
        if (!numbered)
        {
            if (environment == "thebibliography")
            {
                return new ListLevel(NumberFormat.Bullet, string.Empty) { LeftIndent = 12, FirstLineIndent = -12 }; // Autor y año: sin marca, con sangría francesa (\bibhang).
            }

            string[] bullets = SpanishLayout ? ["▪", "•", "◦", "⋄"] : ["•", "–", "∗", "·"];
            var bullet = bullets[Math.Min(depth, 3)];
            if (SplitOptions(options).FindLast(o => o.Key is "label" or "label*") is { Key: { }, Value: var given })
            {
                bullet = given.Trim('{', '}', ' ').Length == 0 ? string.Empty : Bullet(given) is { Length: > 0 } own ? own : bullet;
            }

            return new ListLevel(NumberFormat.Bullet, bullet) { LeftIndent = indent, FirstLineIndent = -15 };
        }

        (NumberFormat Format, string Before, string After)[] defaults =
            SpanishLayout ? [(NumberFormat.Arabic, "", "."), (NumberFormat.LowerLetter, "", ")"), (NumberFormat.Arabic, "", ")"), (NumberFormat.LowerLetter, "", "′)")]
            : [(NumberFormat.Arabic, "", "."), (NumberFormat.LowerLetter, "(", ")"), (NumberFormat.LowerRoman, "", "."), (NumberFormat.UpperLetter, "", ".")];
        var (format, before, after) = environment == "thebibliography" ? (NumberFormat.Arabic, "[", "]") : defaults[Math.Min(depth, 3)];
        var start = 1;
        var label = string.Empty;
        foreach (var option in SplitOptions(options))
        {
            if (option.Key == "start" && int.TryParse(option.Value, out var first))
            {
                start = first;
            }
            else if (option.Key is "label" or "label*")
            {
                label = option.Value;
            }
            else if (option.Value.Length == 0 && option.Key.IndexOfAny(['1', 'a', 'A', 'i', 'I']) is >= 0 and var at && option.Key.Length <= 4)
            {
                // Forma corta del paquete enumerate: [a)], [(i)].
                format = option.Key[at] switch { 'a' => NumberFormat.LowerLetter, 'A' => NumberFormat.UpperLetter, 'i' => NumberFormat.LowerRoman, 'I' => NumberFormat.UpperRoman, _ => NumberFormat.Arabic };
                (before, after) = (option.Key[..at], option.Key[(at + 1)..]);
            }
        }

        foreach (var (command, value) in (ReadOnlySpan<(string, NumberFormat)>)
            [("\\arabic*", NumberFormat.Arabic), ("\\alph*", NumberFormat.LowerLetter), ("\\Alph*", NumberFormat.UpperLetter), ("\\roman*", NumberFormat.LowerRoman), ("\\Roman*", NumberFormat.UpperRoman)])
        {
            if (label.IndexOf(command, StringComparison.Ordinal) is >= 0 and var at)
            {
                format = value;
                var (left, right) = (label[..at], label[(at + command.Length)..]);
                (before, after) = (LatexLexer.PlainText(left, 0, left.Length), LatexLexer.PlainText(right, 0, right.Length));
                break;
            }
        }

        return new ListLevel(format, $"{before}%{level + 1}{after}", start) { LeftIndent = indent, FirstLineIndent = -18 };
    }

    /// <summary>La viñeta de <c>label=…</c>: su texto o el símbolo de su fórmula.</summary>
    private static string Bullet(string label) => Regex.Match(label, @"\\(\w+)").Groups[1].Value switch
    {
        "bullet" or "textbullet" => "•",
        "circ" or "textopenbullet" => "◦",
        "cdot" or "textperiodcentered" => "·",
        "ast" or "textasteriskcentered" => "∗",
        "star" => "⋆",
        "diamond" or "Diamond" => "⋄",
        "square" or "Box" => "□",
        "blacksquare" or "rule" => "▪",
        "triangleright" => "▹",
        "blacktriangleright" => "▸",
        "rightarrow" or "to" => "→",
        "Rightarrow" => "⇒",
        "checkmark" => "✓",
        "textendash" => "–",
        "textemdash" => "—",
        _ => LatexLexer.PlainText(label, 0, label.Length).Trim(),
    };

    /// <summary>Opciones <c>clave=valor</c> separadas por comas; un valor puede ir entre llaves.</summary>
    internal static List<(string Key, string Value)> SplitOptions(string options)
    {
        var result = new List<(string, string)>();
        var start = 0;
        for (var i = 0; i <= options.Length; i++)
        {
            if (i < options.Length && options[i] == '{' && LatexLexer.CloseBrace(options, i, options.Length) is > 0 and var close)
            {
                i = close;
                continue;
            }

            if (i < options.Length && options[i] != ',')
            {
                continue;
            }

            var option = options[start..i].Trim();
            start = i + 1;
            if (option.Length == 0)
            {
                continue;
            }

            var equals = option.IndexOf('=', StringComparison.Ordinal);
            var value = equals < 0 ? string.Empty : option[(equals + 1)..].Trim();
            if (value is ['{', .., '}'])
            {
                value = value[1..^1];
            }

            result.Add((equals < 0 ? option : option[..equals].Trim(), value));
        }

        return result;
    }
}
