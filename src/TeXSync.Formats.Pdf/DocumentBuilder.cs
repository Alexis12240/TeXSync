using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>Convierte las piezas de las páginas en un documento con estilos, listas y tablas.</summary>
internal sealed partial class DocumentBuilder
{
    private const double Tolerance = 0.08; // Dos tamaños de letra que se diferencian en menos son el mismo.

    private readonly PdfFile _file;
    private readonly IReadOnlyList<PageContent> _pages;
    private readonly DocumentKind _kind;

    /// <summary>La página de la parte que se está leyendo: las verticales y las apaisadas de un PDF tienen cada una la suya.</summary>
    private PageSetup _page;
    private readonly double _scale;
    private double _textWidth;

    /// <summary>Dónde acaba cada sección, menos la última: su último bloque y su página.</summary>
    private readonly List<(int End, PageSetup Page)> _sections = [];
    private readonly double _size;
    private readonly double _pitch;
    private readonly PdfFont _font;
    private readonly string _color;
    private readonly string _monospaced;
    private readonly ImmutableArray<Block>.Builder _blocks = ImmutableArray.CreateBuilder<Block>();
    private readonly ImmutableDictionary<int, ListDefinition>.Builder _lists = ImmutableDictionary.CreateBuilder<int, ListDefinition>();
    private readonly Dictionary<string, ParagraphStyle> _headings = new(StringComparer.Ordinal);

    /// <summary>El estilo de cada texto que es un título.</summary>
    private readonly Dictionary<TextPiece, string> _titles = new(ReferenceEqualityComparer.Instance);
    private ResourceSet _resources = ResourceSet.Empty;

    // La lista abierta: su número, las sangrías de sus niveles y el último número de cada uno.
    private int _list;
    private readonly List<(double Left, int Last)> _levels = [];

    /// <summary>El último párrafo de texto normal, por si sigue en la columna o la página siguiente.</summary>
    private TextPiece? _open;
    private int _openAt;

    public DocumentBuilder(PdfFile file, IReadOnlyList<PageContent> pages, DocumentKind kind)
    {
        (_file, _pages, _kind) = (file, pages, kind);
        var letters = pages.SelectMany(p => p.Rows).SelectMany(r => r.Block is TablePiece table ? table.Rows.SelectMany(c => c).SelectMany(c => c) : [r]).SelectMany(r => r.Words).SelectMany(w => w.Letters).Select(l => l.Glyph).ToList();
        _size = Most(letters.Select(g => Math.Round(g.Size * 2) / 2), 11);
        var body = letters.Where(g => Math.Abs(g.Size - _size) < 0.5).ToList();
        _font = Most(body.Select(g => g.Font), new PdfFont(string.Empty, false, false, false, true));
        _color = Most(body.Select(g => g.Color), "000000");

        // Las letras de máquina de TeX son más estrechas que Courier, que no cabría en su sitio.
        var advances = letters.Where(g => g.Font.Monospaced).Select(g => (g.Right - g.Left) / g.Size).Order().ToList();
        _monospaced = advances.Count > 0 && advances[advances.Count / 2] < 0.575 ? "Consolas" : "Courier New";
        _pitch = Math.Clamp(Most(pages.SelectMany(p => p.Rows.Zip(p.Rows.Skip(1))).Where(r => r.First.Block is null && r.Second.Block is null && r.Second.Size > _size * 0.9)
            .Select(r => Math.Round((r.Second.Baseline - r.First.Baseline) / r.Second.Size * 50) / 50).Where(p => p is > 0.9 and < 2.6), 1.2), 1, 2.5);

        var shape = pages.GroupBy(p => (Math.Round(p.Width), Math.Round(p.Height))).MaxBy(g => g.Count())!.First();

        // Una presentación se lleva al tamaño de las de Beamer, con el que trabaja el texto seguido.
        _scale = kind == DocumentKind.Presentation ? Length.FromMillimeters(shape.Width >= shape.Height * 1.5 ? 90 : 96).Points / shape.Height : 1;
        _page = SetupOf(shape);
        _textWidth = (_page.Width - _page.Margins.Left - _page.Margins.Right).Points;
    }

    private static bool IsWide(PageContent page) => page.Width > page.Height;

    /// <summary>La página de las que son como esta, con los márgenes que deja su texto.</summary>
    private PageSetup SetupOf(PageContent shape)
    {
        var text = _pages.Where(p => p.Rows.Count > 0 && IsWide(p) == IsWide(shape)).Select(p => (Left: p.Rows.Min(r => r.Left), Right: p.Width - p.Rows.Max(r => r.Right), Top: p.Rows.Min(r => r.Top), Bottom: p.Height - p.Rows.Max(r => r.Baseline))).ToList();
        Length Margin(Func<(double Left, double Right, double Top, double Bottom), double> side, double least, double most, int part = 4) =>
            Length.FromPoints(Math.Clamp(text.Count == 0 ? most : text.Select(side).Order().ElementAt(text.Count / part), least, most) * _scale);
        var margins = _kind == DocumentKind.Presentation
            ? new PageMargins(Length.FromMillimeters(4), Length.FromMillimeters(10), Length.FromMillimeters(5), Length.FromMillimeters(10), default, default, default)

            // Muchas páginas acaban antes de llenarse: el margen de abajo lo dicen las más llenas.
            : PageSetup.Default.Margins with { Left = Margin(t => t.Left, 28, 130), Right = Margin(t => t.Right, 28, 130), Top = Margin(t => t.Top, 28, 110), Bottom = Margin(t => t.Bottom, 28, 110, part: 12) };
        return new PageSetup(Length.FromPoints(shape.Width * _scale), Length.FromPoints(shape.Height * _scale), shape.Width > shape.Height ? PageOrientation.Landscape : PageOrientation.Portrait, margins);
    }

    private static T Most<T>(IEnumerable<T> values, T none)
        where T : notnull => values.GroupBy(v => v).MaxBy(g => g.Count()) is { } most ? most.Key : none;

    public Document Build()
    {
        // Los bordes del texto en casi todas las páginas: en una portada, ningún renglón llega a ellos.
        var edges = _pages.Where(p => p.Rows.Count > 0).GroupBy(IsWide).ToDictionary(g => g.Key, g => (
            Left: g.Select(p => p.Rows.Min(r => r.Left)).Order().ElementAt(g.Count() / 5), Right: g.Select(p => p.Rows.Max(r => r.Right)).Order().ElementAt(g.Count() * 4 / 5)));
        var pages = _pages.Select((page, i) => (Number: i + 1, page.IsPicture, Page: page, Pieces: PageReader.Columns(page.Rows,
                page.Rows.Select(r => r.Left).Append(edges.GetValueOrDefault(IsWide(page)).Left).Min(), page.Rows.Select(r => r.Right).Append(edges.GetValueOrDefault(IsWide(page)).Right).Max())
            .SelectMany((column, at) => new ParagraphReader(_pitch, box => _file.Extract(i + 1, box)).Read(column).Select(p => p with { Column = at })).ToList())).ToList();
        FindHeadings([.. pages.SelectMany(p => p.Pieces.OfType<TextPiece>().Select(t => (t, p.Number)))]);
        var room = 0d; // Lo que quedó en blanco al final de la página anterior.
        for (var i = 0; i < pages.Count; i++)
        {
            var (number, isPicture, page, pieces) = pages[i];
            var turns = _kind == DocumentKind.Article && (i == 0 || IsWide(page) != IsWide(_pages[i - 1]));
            if (turns)
            {
                Turn(page);
            }

            if (_kind == DocumentKind.Presentation)
            {
                // Cada paso de una diapositiva por capas es una página: basta con la última, que lo tiene todo.
                if (i + 1 < pages.Count && !isPicture && IsStepOf(page, pages[i + 1].Page))
                {
                    continue;
                }

                pieces = OpenSlide(pieces);
            }

            if (isPicture)
            {
                AddPicture(number, page);
                continue;
            }

            // Una página que empieza habiendo sitio en la anterior es un salto que alguien pidió, como el de un capítulo.
            if (_kind == DocumentKind.Article && pieces.Count > 0)
            {
                var (top, bottom) = Extent(pieces[0]);
                _breaks = !turns && (room > Math.Max(_size * _pitch * 6, bottom - top + (_size * 2)) || (pieces[0] is TextPiece first && (_titles.ContainsKey(first) || ChapterLabel.IsMatch(first.Text)) && top - _page.Margins.Top.Points > _size * 3));
                _gap = _breaks || turns ? Math.Max(0, top - _page.Margins.Top.Points) : null;
                room = page.Height - _page.Margins.Bottom.Points - pieces.Max(p => Extent(p).Bottom);
            }

            var starts = turns || _breaks;
            var from = _blocks.Count;
            _fills = page.Fills;
            _isTop = true;
            Piece? previous = null;
            foreach (var piece in pieces)
            {
                if (previous is not null)
                {
                    _gap = piece.Column == previous.Column ? Extent(piece).Top - Extent(previous).Bottom : null;
                }

                Add(piece);
                _isCaption = piece is TextPiece { IsCaption: true };
                _isTop &= piece is FigurePiece { IsFormula: false } or TablePiece or TextPiece { IsCaption: true };
                previous = piece;
            }

            if (starts && room < _size)
            {
                Tighten(from, _size - room);
            }
        }

        Close();
        var normal = Normal();
        if (_kind == DocumentKind.Article)
        {
            normal = Space(normal);
            LowerPageStarts();
        }

        var styles = _kind == DocumentKind.Presentation ? Slides.FlowStyles(normal) : StyleSheet.Headings.SetItems(_headings).SetItem("Normal", normal);
        var (setup, headers) = _kind == DocumentKind.Article ? WithRunningText(_page, isFirst: _sections.Count == 0) : (_page, HeaderSet.Empty);
        foreach (var (end, own) in _sections)
        {
            var (page, story) = WithRunningText(own, isFirst: end == _sections[0].End);
            _blocks[end] = (Paragraph)_blocks[end] with { Section = new Section(page, story) };
        }

        // Una portada sin contar, o un capítulo suelto: la numeración empieza donde en el PDF.
        if (_firstNumber is { } start and not 1)
        {
            if (_sections.Count == 0)
            {
                setup = setup with { Numbering = setup.Numbering with { Start = start } };
            }
            else if (_blocks[_sections[0].End] is Paragraph { Section: { Page: { } own } part } end)
            {
                _blocks[_sections[0].End] = end with { Section = part with { Page = own with { Numbering = own.Numbering with { Start = start } } } };
            }
        }

        return new Document(_blocks.Count > 0 ? _blocks.ToImmutable() : [new Paragraph(null, [])])
        {
            Kind = _kind,
            Page = setup,
            Headers = headers,
            Resources = _resources,
            Styles = new StyleSheet(styles.ToImmutableDictionary(s => s.Key, s => s.Value with { Language = normal.Language }, StringComparer.Ordinal), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = _lists.ToImmutable(), AddsParagraphSpacing = _kind == DocumentKind.Presentation, KernsOnRequest = _kind != DocumentKind.Presentation },
        };
    }

    /// <summary>Empieza una parte con otra página: lo anterior queda como una sección, que acaba en un párrafo.</summary>
    private void Turn(PageContent page)
    {
        Close();
        if (_blocks.Count > 0)
        {
            if (_blocks[^1] is not Paragraph)
            {
                Put(new Paragraph(null, []) { Format = ParagraphFormat.None with { ExactLineHeight = 1, SpaceAfter = 0 } });
            }

            _sections.Add((_blocks.Count - 1, _page));
        }

        _page = SetupOf(page);
        _textWidth = (_page.Width - _page.Margins.Left - _page.Margins.Right).Points;
    }

    private ParagraphStyle Normal() => ParagraphStyle.Default with
    {
        FontFamily = Family(_font),
        FontSize = Points(_size),
        Color = _color == "000000" ? null : _color,
        SpaceAfter = _kind == DocumentKind.Presentation ? 4 : 6,
        LineSpacing = _kind == DocumentKind.Presentation ? 1 : Math.Round(Math.Clamp(_pitch / LineHeight(Family(_font)), 0.9, 2) * 100) / 100,
        Language = Language(),
        Quick = true,
        Priority = 1,
    };

    private static readonly string[] Spanish = ["de", "la", "el", "que", "y", "en", "los", "las", "un", "una", "del", "por", "con", "es"];
    private static readonly string[] English = ["the", "of", "and", "to", "in", "is", "that", "for", "with", "are", "on", "by", "this", "was"];

    /// <summary>El idioma, por sus palabras más corrientes: el PDF casi nunca lo dice. <c>null</c> si no es español ni inglés, los que se revisan.</summary>
    private string? Language()
    {
        var words = _pages.SelectMany(p => p.Rows).SelectMany(r => r.Block is TablePiece table ? table.Rows.SelectMany(c => c).SelectMany(c => c) : [r]).SelectMany(r => r.Words).Select(w => w.Text.ToLowerInvariant()).ToList();
        var (spanish, english) = (words.Count(Spanish.Contains), words.Count(English.Contains));
        return spanish > english * 1.5 && spanish > 1 ? "es-ES" : english > spanish * 1.5 && english > 1 ? "en-US" : null;
    }

    private double Points(double size) => Math.Round(size * _scale * 2) / 2;

    // ---------------------------------------------------------------- Presentaciones

    private static bool IsStepOf(PageContent page, PageContent next)
    {
        var lines = page.Rows.Where(r => r.Block is null).Select(r => r.Text).ToList();
        var after = next.Rows.Where(r => r.Block is null).Select(r => r.Text).ToHashSet();
        return lines.Count > 1 && after.Count > lines.Count && lines.TrueForAll(after.Contains);
    }

    /// <summary>Empieza una diapositiva con su título: el texto más grande de la parte de arriba. Devuelve lo demás.</summary>
    private List<Piece> OpenSlide(List<Piece> pieces)
    {
        Close();
        var height = _page.Height.Points / _scale;
        var title = pieces.OfType<TextPiece>().Where(p => p.Marker is null && p.Rows[^1].Baseline < height * 0.5).MaxBy(p => p.Size);
        if (title is not null && title.Size < _size * 1.1 && !title.IsBold)
        {
            title = null;
        }

        Put(new Paragraph(Slides.TitleStyle, title is null ? [] : Inlines(title.Rows, plain: true)));
        return [.. pieces.Where(p => !ReferenceEquals(p, title))];
    }

    // ---------------------------------------------------------------- Títulos

    [GeneratedRegex(@"^((\d{1,2}|[IVXLC]+|[A-Z])(\.\d{1,2})+|\d{1,2}|[IVXLC]+(?=\.))\.?$")]
    private static partial Regex SectionNumber { get; }

    [GeneratedRegex(@"^(Cap[ií]tulo|Chapter|Parte|Part|Ap[eé]ndice|Appendix|Anexo)\s+([IVXLC]+|\d{1,2}|[A-Z])$", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterLabel { get; }

    /// <summary>
    /// Da su estilo a cada título. El nivel sale del tamaño de letra y, entre los del mismo tamaño, de su número (2.1): un
    /// «1» en letra pequeña dentro de un capítulo no es un capítulo.
    /// </summary>
    private void FindHeadings(List<(TextPiece Piece, int Page)> pieces)
    {
        // El título del documento es lo más grande de la primera página: va centrado o es el único de su tamaño.
        var headings = pieces.Where(p => IsHeading(p.Piece)).ToList();
        if (_kind == DocumentKind.Article && headings.Where(p => p.Page == 1).Select(p => p.Piece).MaxBy(p => p.Size) is { } title && DepthOf(title) == 0
            && (title.IsCentered || (headings.Count(p => p.Piece.Size > title.Size * (1 - Tolerance)) == 1 && headings.Count > 1)))
        {
            _titles[title] = "Title";

            // Lo de encima, y los autores, el centro y la fecha, que van centrados debajo, no son títulos.
            var at = pieces.FindIndex(p => ReferenceEquals(p.Piece, title));
            var front = pieces.Where((p, i) => i <= at || pieces.Skip(at).Take(i - at + 1).All(q => q.Page == 1 && q.Piece.IsCentered)).Select(p => p.Piece).ToHashSet<TextPiece>(ReferenceEqualityComparer.Instance);
            headings.RemoveAll(p => front.Contains(p.Piece));
        }

        var sizes = new List<List<TextPiece>>();
        foreach (var piece in headings.Select(h => h.Piece).OrderByDescending(p => p.Size))
        {
            if (sizes.Count == 0 || piece.Size < sizes[^1][0].Size * (1 - Tolerance))
            {
                sizes.Add([]);
            }

            sizes[^1].Add(piece);
        }

        var level = 0;
        foreach (var same in sizes)
        {
            var depths = same.Select(DepthOf).Where(d => d > 0).Distinct().Order().DefaultIfEmpty(0).ToList();
            foreach (var piece in same)
            {
                _titles[piece] = $"Heading{Math.Min(level + 1 + Math.Max(0, depths.IndexOf(DepthOf(piece))), 6)}";
            }

            level += depths.Count;
        }

        // El aspecto de un estilo es el de la mayoría de sus títulos.
        foreach (var style in _titles.GroupBy(t => t.Value, t => t.Key))
        {
            var (font, size, color, isBold, isCentered) = Most(style.Select(t => (Family(LookOf(t).Font), Points(t.Size), LookOf(t).Color, t.IsBold, t.IsCentered)), default);
            _headings[style.Key] = StyleSheet.Headings[style.Key] with
            {
                FontFamily = font,
                FontSize = size,
                Bold = isBold,
                Italic = LookOf(style.First()).Font.Italic,
                Color = color == "000000" ? null : color,
                Alignment = isCentered ? ParagraphAlignment.Center : ParagraphAlignment.Left,
                SpaceBefore = 0,
                KeepWithNext = style.Key != "Title",
            };
        }

        static PdfGlyph LookOf(TextPiece piece) => piece.Rows[0].Words[^1].Main;
        static int DepthOf(TextPiece piece) => SectionNumber.Match(piece.Rows[0].Words[0].Text) is { Success: true, Value: var number } ? number.TrimEnd('.').Count(c => c == '.') + 1 : 0;
    }

    /// <summary>Un texto corto con letra mayor que la normal, o en negrita y sin punto final.</summary>
    private bool IsHeading(TextPiece piece)
    {
        if (piece.Rows.Count > 3 || piece.IsCaption || ChapterLabel.IsMatch(piece.Text) || piece.Text is not { Length: < 200 } text || !text.Any(char.IsLetter) || (piece.Marker is not null && !piece.IsBold))
        {
            return false;
        }

        return piece.Size > _size * 1.12 || (piece.IsBold && !_font.Bold && piece.Size > _size * 0.95 && text[^1] is not ('.' or ',' or ';' or ':') && !piece.IsCentered);
    }

    // ---------------------------------------------------------------- Bloques

    [GeneratedRegex(@"^([IÍ]ndice( general| de .{3,20})?|Contenidos?|Tabla de contenidos?|(Table of )?Contents)$", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsTitle { get; }

    /// <summary>Lo que separa cada bloque del anterior, en puntos; <c>null</c> si no se sabe (empieza columna o página).</summary>
    private readonly List<double?> _gaps = [];
    private double? _gap;
    private bool _breaks;
    private bool _isTop;
    private bool _isCaption;
    private IReadOnlyList<(PdfBox Box, string Color)> _fills = [];

    /// <summary>De dónde a dónde llega una pieza, contando el alto de sus renglones.</summary>
    private (double Top, double Bottom) Extent(Piece piece) => piece switch
    {
        TextPiece text => (Above(text.Rows[0], _titles.ContainsKey(text)), Below(text.Rows[^1])),
        ContentsPiece entry => (Above(entry.Row, isTitle: false), Below(entry.Row)),
        TablePiece table => (table.Box.Top, table.Box.Bottom),
        RulePiece rule => (rule.Rule.Box.Top - 1, rule.Rule.Box.Bottom),
        FigurePiece figure => (figure.Figure.Box.Top, figure.Figure.Box.Bottom + (_size * 0.22)), // La imagen se apoya en la línea base.
        _ => default,
    };

    private double Above(Row row, bool isTitle) => row.Baseline - (((isTitle ? 1.15 : _pitch) - 0.22) * row.Size);

    private static double Below(Row row) => row.Baseline + (row.Size * 0.22);

    /// <summary>
    /// Acorta el mayor espacio de una página que en el PDF llega más abajo que las demás, como muchas portadas: con otra
    /// letra, sus últimos renglones pasarían solos a la siguiente.
    /// </summary>
    private void Tighten(int from, double excess)
    {
        var at = Enumerable.Range(from, _blocks.Count - from).Where(i => _gaps[i] is not null).DefaultIfEmpty(-1).MaxBy(i => i < 0 ? 0 : _gaps[i]!.Value);
        if (at >= 0 && _gaps[at] > excess * 2)
        {
            _gaps[at] -= excess;
        }
    }

    /// <summary>
    /// Lleva a los estilos el espacio más corriente entre párrafos y alrededor de cada clase de título, y deja como
    /// formato propio solo lo que se aparta de él. Devuelve el estilo normal con el suyo.
    /// </summary>
    private ParagraphStyle Space(ParagraphStyle normal)
    {
        static bool IsText(Block block) => block is Paragraph { StyleId: null, List: null, Field: null, Inlines: [TextRun, ..] };
        static double Middle(IEnumerable<double> values, double none) => values.Order().ToList() is { Count: > 0 } sorted ? sorted[sorted.Count / 2] : none;
        static double Round(double points) => Math.Round(Math.Clamp(points, 0, 500) * 2) / 2;
        var adds = _kind == DocumentKind.Presentation; // Entre dos párrafos, Word deja el mayor de sus dos espacios; una diapositiva los suma.
        double After(int i) => _blocks[i] is Paragraph p ? p.Format.SpaceAfter ?? (p.StyleId is { } id ? _headings[id].SpaceAfter : normal.SpaceAfter) : 0;

        var pairs = Enumerable.Range(1, Math.Max(0, _blocks.Count - 1)).Where(i => _gaps[i] is not null).ToList();
        normal = normal with { SpaceAfter = Math.Min(18, Round(Middle(pairs.Where(i => IsText(_blocks[i - 1]) && IsText(_blocks[i])).Select(i => _gaps[i]!.Value), 6))) };
        foreach (var (id, style) in _headings.ToList())
        {
            double Gap(IEnumerable<int> at, double none) => Math.Clamp(Math.Round(Middle(at.Select(i => _gaps[i]!.Value), none)), 0, 60);
            _headings[id] = style with
            {
                SpaceAfter = Gap(pairs.Where(i => _blocks[i - 1] is Paragraph { StyleId: { } own } && own == id), 6),
                SpaceBefore = Math.Max(0, Gap(pairs.Where(i => _blocks[i] is Paragraph { StyleId: { } own } && own == id && IsText(_blocks[i - 1])), 12 + normal.SpaceAfter) - (adds ? normal.SpaceAfter : 0)),
            };
        }

        for (var i = 0; i < _blocks.Count; i++)
        {
            if ((_gaps[i] ?? (i > 0 && _blocks[i - 1] is Table ? _size : null)) is not { } gap)
            {
                continue;
            }

            var before = i > 0 && _blocks[i] is not Paragraph { Format.PageBreakBefore: true } ? After(i - 1) : 0;
            if (_blocks[i] is Paragraph paragraph)
            {
                var own = paragraph.StyleId is { } id ? _headings[id].SpaceBefore : 0;
                if (Math.Abs(gap - (adds ? before + own : Math.Max(before, own))) <= 1.5)
                {
                    continue;
                }

                _blocks[i] = gap >= before || own > 0 ? paragraph with { Format = paragraph.Format with { SpaceBefore = Round(adds ? gap - before : gap) } } : paragraph;
                if (gap >= before)
                {
                    continue;
                }
            }

            if (Math.Abs(gap - before) > 1.5 && i > 0 && _blocks[i - 1] is Paragraph previous)
            {
                _blocks[i - 1] = previous with { Format = previous.Format with { SpaceAfter = Round(gap) } };
            }
        }

        return normal;
    }

    /// <summary>
    /// Baja lo que empieza página por debajo del margen, como el título de un capítulo. Word no respeta el espacio anterior de un
    /// párrafo con salto de página: ese sitio lo ocupa un párrafo vacío de la misma altura, que es el que lleva el salto.
    /// </summary>
    private void LowerPageStarts()
    {
        for (var i = _blocks.Count - 1; i > 0; i--)
        {
            if (_blocks[i] is not Paragraph { Format: { PageBreakBefore: true } format } paragraph
                || (format.SpaceBefore ?? (paragraph.StyleId is { } id ? _headings[id].SpaceBefore : 0)) is not (> 3 and var space))
            {
                continue;
            }

            _blocks[i] = paragraph with { Format = format with { PageBreakBefore = null, SpaceBefore = 0 } };
            _blocks.Insert(i, new Paragraph(null, []) { Format = ParagraphFormat.None with { PageBreakBefore = true, ExactLineHeight = space, SpaceBefore = 0, SpaceAfter = 0 } });
            for (var s = 0; s < _sections.Count; s++)
            {
                _sections[s] = _sections[s].End >= i ? _sections[s] with { End = _sections[s].End + 1 } : _sections[s];
            }
        }
    }

    private void Close()
    {
        _open = null;
        _list = 0;
        _levels.Clear();
    }

    /// <summary>Pone un bloque y anota cuánto lo separa del anterior; si toca, empieza página.</summary>
    private void Put(Block block)
    {
        if (_breaks && block is Paragraph paragraph)
        {
            block = paragraph with { Format = paragraph.Format with { PageBreakBefore = true } };
            _breaks = false;
        }

        _blocks.Add(block);
        _gaps.Add(_gap);
        _gap = null;
    }

    private void Add(Piece piece)
    {
        switch (piece)
        {
            case FigurePiece { Figure: var figure, IsFormula: var isFormula }:
                if (isFormula)
                {
                    Close();
                }

                (_resources, var id) = _resources.Add(new Resource(figure.ContentType, figure.Bytes), figure.ContentType == "image/jpeg" ? "jpg" : "pdf");
                var fit = Math.Min(1, _textWidth / (figure.Box.Width * _scale)) * _scale;

                // Una fórmula con su número al margen no está centrada: el recorte llega hasta el borde del texto.
                var (start, end) = ((figure.Box.Left * _scale) - _page.Margins.Left.Points, _page.Margins.Left.Points + _textWidth - (figure.Box.Right * _scale));
                var isNumbered = isFormula && Math.Abs(end) < 5 && start > 10;
                Put(new Paragraph(null, [new Image(id, Length.FromPoints(figure.Box.Width * fit), Length.FromPoints(figure.Box.Height * fit))])
                {
                    Alignment = isNumbered ? ParagraphAlignment.Right : ParagraphAlignment.Center,
                    Format = ParagraphFormat.None with { LineSpacing = 1, RightIndent = isNumbered ? Indent(end) : null }, // El interlineado también estira el renglón de una imagen.
                });
                break;
            case RulePiece { Rule: var rule }:
                // Una raya entre párrafos: el borde de uno vacío, con las sangrías que la dejan en su sitio.
                Close();
                var left = _page.Margins.Left.Points;
                Put(new Paragraph(null, [])
                {
                    Format = ParagraphFormat.None with
                    {
                        ExactLineHeight = 1,
                        LeftIndent = Indent(rule.Box.Left - left),
                        RightIndent = Indent(left + _textWidth - rule.Box.Right),
                        Borders = new BorderSet(Bottom: new Border(BorderStyle.Solid, rule.Width, rule.Color == "000000" ? null : rule.Color)),
                    },
                });
                break;
            case ContentsPiece entry:
                Close();
                Put(EntryOf(entry));
                break;
            case TablePiece table:
                var read = TableOf(table);
                if (_isTop && _blocks.Count > 0 && _blocks[^1] is Table before && before.Grid.Length == read.Grid.Length && before.Rows[0].PlainText == read.Rows[0].PlainText)
                {
                    // La misma tabla, que sigue en otra página con el encabezado repetido.
                    _blocks[^1] = before with { Rows = [before.Rows[0] with { RepeatHeader = true }, .. before.Rows.Skip(1), .. read.Rows.Skip(1)] };
                    break;
                }

                if (_blocks.Count > 0 && _blocks[^1] is Paragraph { StyleId: null } title && _isCaption)
                {
                    _blocks[^1] = title with { Format = title.Format with { KeepWithNext = true } };
                }

                Put(read);
                break;
            case TextPiece text when !(_blocks.Count > 0 && _blocks[^1] is Table && Continued.IsMatch(text.Text)):
                Add(text);
                break;
        }

        static double? Indent(double points) => Math.Abs(points) < 2 ? null : Math.Round(points);
    }

    /// <summary>El aviso de una tabla que sigue en otra página.</summary>
    [GeneratedRegex(@"^\(?(Contin[uú]a|Viene de|Continued|Continues)\b.{0,40}$", RegexOptions.IgnoreCase)]
    private static partial Regex Continued { get; }

    private Paragraph EntryOf(ContentsPiece entry)
    {
        // El número va aparte de su título, con una tabulación donde este empieza.
        var at = entry.Words.Count > 1 && SectionNumber.IsMatch(entry.Words[0].Text) && entry.Words[1].Left - entry.Words[0].Right > entry.Row.Size * 0.5 ? 1 : 0;
        var title = Inlines([new Row(entry.Words.Skip(at))]);
        var last = (TextRun)title[^1];
        var tabs = ImmutableArray.CreateBuilder<TabStop>();
        if (at > 0)
        {
            title = [.. Inlines([new Row(entry.Words.Take(1))]), last with { Text = "\t", Wrapper = null }, .. title];
            tabs.Add(new TabStop(Math.Round((entry.Words[1].Left - entry.Left) * _scale, 1)));
        }

        tabs.Add(new TabStop(Math.Round((entry.Right - entry.Left) * _scale, 1), TabAlignment.Right, entry.HasDots ? TabLeader.Dot : TabLeader.None));
        return new Paragraph(null, [.. title, last with { Text = "\t" + entry.Page, Wrapper = null }])
        {
            Field = Editing.DefaultContents,
            Format = ParagraphFormat.None with { Tabs = tabs.ToImmutable(), LeftIndent = entry.Row.Left - entry.Left > 2 ? Math.Round((entry.Row.Left - entry.Left) * _scale, 1) : null },
        };
    }

    private void Add(TextPiece text)
    {
        var isPresentation = _kind == DocumentKind.Presentation;
        if (isPresentation ? IsHeading(text) : _titles.ContainsKey(text))
        {
            Close();
            var words = text.Rows[0].Words;
            var heading = Inlines(text.Rows, plain: true);
            if (isPresentation)
            {
                Put(new Paragraph(Slides.BlockTitleStyle, heading));
                return;
            }

            // El hueco entre el número y el título, si es mayor que un espacio, es una tabulación.
            var tabs = ImmutableArray<TabStop>.Empty;
            if (words.Count > 1 && SectionNumber.IsMatch(words[0].Text) && words[1].Left - words[0].Right > text.Size * 0.6 && !text.IsCentered)
            {
                heading = [.. Inlines([new Row(words.Take(1))], plain: true), new TextRun("\t"), .. Inlines([new Row(words.Skip(1)), .. text.Rows.Skip(1)], plain: true)];
                tabs = [new TabStop(Math.Round(words[1].Left - text.Left, 1))];
            }

            Put(new Paragraph(_titles[text], heading) { Unlisted = ContentsTitle.IsMatch(text.Text), Format = ParagraphFormat.None with { Tabs = tabs } });
            return;
        }

        var (box, fill) = _fills.LastOrDefault(f => f.Box.Width > (text.Edge - text.Left) * 0.6 && text.Rows.TrueForAll(r => f.Box.Contains((r.Left + r.Right) / 2, r.Baseline - (r.Size * 0.3))));
        if (text.IsCaption)
        {
            // No interrumpe el párrafo que venía de la página anterior.
            Put(new Paragraph(null, Inlines(text.Rows)) { Alignment = text.IsCentered ? ParagraphAlignment.Center : null });
            return;
        }

        if (text.Marker is { } marker && ItemOf(marker, text) is { } item)
        {
            var first = text.Rows[0];
            Put(new Paragraph(null, Inlines([new Row(first.Words.Skip(1)), .. text.Rows.Skip(1)], back: fill)) { List = item });
            (_open, _openAt) = (text, _blocks.Count - 1);
            return;
        }

        // Un párrafo cortado por el final de la columna o de la página sigue en lo primero de la siguiente.
        if (_open is { } open && text.Gap < 0 && _blocks[_openAt] is Paragraph previous && Math.Abs(open.Size - text.Size) < 0.6 && open.Rows.Count > 0
            && open.Right - open.Rows[^1].Right < open.Size * 4 && open.Text[^1] is not ('.' or ':' or '!' or '?') && (char.IsLower(text.Text[0]) || open.Text[^1] is '-' or ','))
        {
            _blocks[_openAt] = previous with { Inlines = Join(previous.Inlines, Inlines(text.Rows, back: fill)) };
            (_open, _gap, _breaks) = (text, null, false);
            return;
        }

        if (_list == 0 || text.Rows[0].Left <= _levels[0].Left + 1)
        {
            Close();
        }

        if (Numbered(text) is { } equation)
        {
            Close();
            Put(equation);
            return;
        }

        // Más estrecho que su columna, como una cita o un resumen, lleva sangría a los dos lados.
        var isPlain = !text.IsCentered && !text.IsRight;
        var left = isPlain ? text.Rows.Min(r => r.Left) - text.Left : 0;
        var right = isPlain && text.IsJustified ? text.Edge - text.Right : 0;
        var indent = text.Rows.Count > 1 && !text.IsCentered ? text.Rows[0].Left - text.Rows[1].Left : 0;
        indent = Math.Abs(indent) > text.Size * 0.6 && Math.Abs(indent) < 60 ? indent : 0;
        left = (left > 4 ? left : 0) + Math.Max(0, -indent);
        if (fill is not null && isPlain)
        {
            (left, right) = (Math.Max(0, box.Left - text.Left + 4), text.Edge - box.Right + 4); // El sombreado de Word sale 4 pt del texto.
        }

        Put(new Paragraph(null, Inlines(text.Rows, back: fill))
        {
            Alignment = text.IsCentered ? ParagraphAlignment.Center : text.IsRight ? ParagraphAlignment.Right : text.IsJustified ? ParagraphAlignment.Justify : null,
            Format = ParagraphFormat.None with
            {
                FirstLineIndent = indent != 0 ? Math.Round(indent * _scale) : null,
                LeftIndent = left > 0 ? Math.Round(left * _scale) : null,
                RightIndent = right > 4 ? Math.Round(right * _scale) : null,
                Shading = fill,
            },
        });
        (_open, _openAt) = (text, _blocks.Count - 1);
    }

    [GeneratedRegex(@"^\([\w.]{1,10}\)$")]
    private static partial Regex EquationNumber { get; }

    /// <summary>Una ecuación en un renglón con su número pegado al margen, cada uno en su tabulación; <c>null</c> si no lo es.</summary>
    private Paragraph? Numbered(TextPiece text)
    {
        if (text.Rows is not [var row] || text.Edge - row.Right > 2 || row.Left - text.Left < row.Size * 2 || row.Cells(1.5) is not [var equation, [var number]] || !EquationNumber.IsMatch(number.Text))
        {
            return null;
        }

        var middle = ((equation[0].Left + equation[^1].Right) / 2) - text.Left;
        return new Paragraph(null, [new TextRun("\t"), .. Inlines([new Row(equation)]), new TextRun("\t"), .. Inlines([new Row([number])])])
        {
            Format = ParagraphFormat.None with { Tabs = [new TabStop(Math.Round(middle * _scale, 1), TabAlignment.Center), new TabStop(Math.Round((text.Edge - text.Left) * _scale, 1), TabAlignment.Right)] },
        };
    }

    /// <summary>El nivel de un elemento según su sangría; <c>null</c> si su número no sigue a ninguno: entonces es texto.</summary>
    private ListItem? ItemOf(Marker marker, TextPiece text)
    {
        var left = text.Rows[0].Left;
        var level = _list == 0 ? 0 : _levels.FindIndex(l => Math.Abs(l.Left - left) < text.Size * 0.6);

        // En otra columna o página la misma sangría queda en otro sitio.
        if (level < 0 && text.Gap < 0)
        {
            level = Enumerable.Range(0, _levels.Count).Where(l => Look(l) is var look && look.Format == marker.Format && look.Text == TextOf(marker, l)).DefaultIfEmpty(-1).First();
        }

        if (level < 0)
        {
            level = left > _levels[^1].Left ? _levels.Count : _levels.FindLastIndex(l => l.Left <= left + 1);
        }

        level = Math.Clamp(level, 0, 8);
        var isKnown = _list != 0 && level < _levels.Count;
        var changes = isKnown && (Look(level).Format != marker.Format || (marker.Number > 0 && Look(level).Text != TextOf(marker, level)));
        if (marker.Number > 0 && marker.Number != (isKnown && !changes ? _levels[level].Last + 1 : 1))
        {
            return null;
        }

        if (_list == 0 || (changes && level == 0))
        {
            _levels.Clear();
            level = 0;
            _list = _lists.Count + 1;
            _lists[_list] = ListDefinition.Default(numbered: false, _list);
            isKnown = false;
        }

        if (!isKnown || changes)
        {
            var definition = _lists[_list];
            var own = marker.Number > 0 ? new ListLevel(marker.Format, TextOf(marker, level)) : definition.Level(level)!;
            var step = 22 * Math.Min(_scale * _size / 11, 1.2);
            _lists[_list] = definition with { Levels = definition.Levels.SetItem(level, own with { LeftIndent = step * (level + 1), FirstLineIndent = -step * 0.7 }) };
        }

        _levels.RemoveRange(Math.Min(level, _levels.Count), Math.Max(0, _levels.Count - level));
        _levels.Add((left, marker.Number));
        return new ListItem(_list, level);

        ListLevel Look(int at) => _lists[_list].Level(at)!;
        static string TextOf(Marker marker, int level) => marker.Pattern.Replace("#", "%" + (char)('1' + level), StringComparison.Ordinal);
    }

    private Table TableOf(TablePiece table)
    {
        // Con rayas, las columnas llegan de borde a borde; sin ellas, el hueco entre dos se reparte.
        var isRuled = table.Lines.Count > 0;
        var edges = new List<double> { table.Columns[0].Left - (isRuled ? 0 : 6) };
        edges.AddRange(table.Columns.Zip(table.Columns.Skip(1), (a, b) => (a.Right + b.Left) / 2));
        edges.Add(table.Columns[^1].Right + (isRuled ? 0 : 6));
        if (isRuled)
        {
            Widen(table, edges);
        }

        var fit = Math.Min(1, (_textWidth + 12) / ((edges[^1] - edges[0]) * _scale)) * _scale;
        var spare = isRuled ? 0 : Math.Min(4, Math.Max(0, _textWidth - ((edges[^1] - edges[0]) * fit)) / (edges.Count - 1));

        // Centrada en la página, salvo que esté claramente a la izquierda. En dos columnas no se sabe, y va centrada.
        var (before, after) = (edges[0] - (_page.Margins.Left.Points / _scale), ((_page.Width - _page.Margins.Right).Points / _scale) - edges[^1]);
        var isCentered = table.Column > 0 || before > 40 || after - before < 40;

        // Las mismas rayas en todas las celdas son las de la tabla; si no, cada celda lleva las suyas.
        var isGrid = isRuled && table.Lines.All(l => l is not null) && table.Lines.Select(l => (l!.Value.Width, l.Value.Color)).Distinct().Count() == 1
            && edges.TrueForAll(e => table.Sides.Any(s => IsAt(s, e)));
        var line = isGrid ? BorderOf(table.Lines[0]) : null;
        var tops = table.Rows.Select((row, i) => isRuled && table.Lines[i] is { } rule ? rule.Box.Top : row.SelectMany(c => c).Min(r => Above(r, isTitle: false))).ToList();
        var isHeaded = isRuled && table.Rows.Count > 2 && table.Lines[1] is not null;
        var isShort = isRuled && table.Box.Height < (_page.Height.Points * 0.3); // No se parte entre dos páginas.
        var rows = new List<TableRow>();
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var baseline = table.Rows[r].SelectMany(c => c).Min(c => c.Baseline);
            var rule = isRuled ? table.Lines[r] : null;
            var cells = new List<TableCell>();
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var (cell, left, right) = (table.Rows[r][c], edges[c], edges[c + 1]);
                var fill = table.Fills.LastOrDefault(f => f.Box.Width > (right - left) * 0.9 && f.Box.Contains((left + right) / 2, baseline - (_size * 0.3))).Color;
                var above = rule is { } over && cell.Count > 0 ? Above(cell[0], isTitle: false) - over.Box.Bottom : 0;
                var step = cell.Count > 1 ? (cell[^1].Baseline - cell[0].Baseline) / (cell.Count - 1) / cell[0].Size : 0;
                var text = new Paragraph(null, Inlines(cell, back: fill))
                {
                    Alignment = AlignmentOf(c),
                    Format = ParagraphFormat.None with
                    {
                        SpaceBefore = above > 0.5 ? Math.Round(Math.Min(above, 20) * 2) / 2 : null,
                        SpaceAfter = isRuled && r == table.Rows.Count - 1 && cell.Count > 0 ? Math.Round(Math.Clamp(table.Box.Bottom - Below(cell[^1]), 0, 12) * 2) / 2 : 0,
                        KeepWithNext = (r == 0 && isHeaded) || (isShort && r < table.Rows.Count - 1) ? true : null,
                        LineSpacing = step > 0.9 && Math.Abs(step - _pitch) > 0.05 ? Math.Round(Math.Clamp(step / LineHeight(Family(_font)), 0.8, 2) * 100) / 100 : null,
                    },
                };
                var own = isGrid ? default : new BorderSet(BorderOf(rule), isRuled && r == table.Rows.Count - 1 ? BorderOf(table.Lines[^1]) : null, SideOf(left), SideOf(right));
                cells.Add(new TableCell([text], Borders: own) { Shading = fill });
            }

            // De una celda de varios renglones solo se cuenta uno: con otra letra puede necesitar menos.
            var next = r + 1 < tops.Count ? tops[r + 1] : table.Box.Bottom;
            next -= table.Rows[r].Max(c => c.Count < 2 ? 0 : c[^1].Baseline - c[0].Baseline);
            rows.Add(new TableRow([.. cells])
            {
                MinHeight = Length.FromPoints(Math.Round(Math.Clamp(next - tops[r], 0, 300) * _scale * 2) / 2),
                RepeatHeader = r == 0 && isHeaded,
            });

            Border? SideOf(double x)
            {
                var side = table.Sides.FirstOrDefault(s => IsAt(s, x) && s.Box.Top < baseline && s.Box.Bottom > baseline - 4);
                return side.Color is null ? null : BorderOf(side);
            }
        }

        return new Table(null, [.. edges.Zip(edges.Skip(1), (a, b) => Length.FromPoints(((b - a) * fit) + spare))], new BorderSet(line, line, line, line, line, line), [.. rows])
        {
            FitsText = true,
            Alignment = isCentered ? ParagraphAlignment.Center : ParagraphAlignment.Left,
            Indent = isCentered ? default : Length.FromPoints(Math.Max(0, before) * _scale),
        };

        static bool IsAt(Rule side, double x) => Math.Abs(((side.Box.Left + side.Box.Right) / 2) - x) < 4;
        static Border? BorderOf(Rule? rule) => rule is { } drawn ? new Border(BorderStyle.Solid, drawn.Width, drawn.Color == "000000" ? null : drawn.Color) : null;

        // El texto que casi toca el borde de su columna no cabría con el aire de una celda: se le hace sitio con el de las
        // columnas de varios renglones.
        static void Widen(TablePiece table, List<double> edges)
        {
            const double air = 13;
            edges[0] = Math.Min(edges[0], table.Rows.SelectMany(r => r[0]).Select(r => r.Left - (air / 2)).DefaultIfEmpty(edges[0]).Min());
            edges[^1] = Math.Max(edges[^1], table.Rows.SelectMany(r => r[^1]).Select(r => r.Right + (air / 2)).DefaultIfEmpty(edges[^1]).Max());
            var widths = edges.Zip(edges.Skip(1), (a, b) => b - a).ToList();
            var needs = widths.Select((w, c) => table.Rows.All(r => r[c].Count < 2) ? table.Rows.SelectMany(r => r[c]).Select(r => ((r.Right - r.Left) * 1.06) + air).DefaultIfEmpty(0).Max() - w : 0).ToList();
            var lack = needs.Where(n => n > 0).Sum();
            var wide = widths.Where((w, c) => table.Rows.Any(r => r[c].Count > 1)).Sum();
            if (lack <= 0 || lack > wide * 0.25)
            {
                return;
            }

            for (var c = 0; c < widths.Count; c++)
            {
                edges[c + 1] = edges[c] + widths[c] + Math.Max(0, needs[c]) - (table.Rows.Any(r => r[c].Count > 1) ? lack * widths[c] / wide : 0);
            }
        }

        // Las celdas de una columna comparten el borde izquierdo, el derecho o el centro.
        ParagraphAlignment? AlignmentOf(int column)
        {
            var cells = table.Rows.SelectMany(r => r[column]).ToList();
            double Spread(Func<Row, double> side) => cells.Count < 2 ? 0 : cells.Max(side) - cells.Min(side);
            var (left, right, middle) = (Spread(r => r.Left), Spread(r => r.Right), Spread(r => (r.Left + r.Right) / 2));
            return left <= Math.Min(right, middle) + 1 ? null : right <= middle + 1 ? ParagraphAlignment.Right : ParagraphAlignment.Center;
        }
    }

    /// <summary>Una página que no se puede leer, como imagen a todo el ancho del texto.</summary>
    private void AddPicture(int number, PageContent page)
    {
        if (_file.Extract(number) is not { } bytes)
        {
            return;
        }

        (_resources, var id) = _resources.Add(new Resource("application/pdf", bytes), "pdf");
        var height = (_page.Height - _page.Margins.Top - _page.Margins.Bottom).Points * 0.93;
        var fit = Math.Min(_textWidth / page.Width, height / page.Height);
        var starts = _kind == DocumentKind.Article && _blocks.Count > 0 && (_sections.Count == 0 || _sections[^1].End < _blocks.Count - 1);
        Close();
        Put(new Paragraph(null, [new Image(id, Length.FromPoints(page.Width * fit), Length.FromPoints(page.Height * fit))])
        {
            Alignment = ParagraphAlignment.Center,
            Format = starts ? ParagraphFormat.None with { PageBreakBefore = true } : ParagraphFormat.None,
        });
    }

    // ---------------------------------------------------------------- Texto

    /// <param name="plain">Sin el tamaño, la negrita ni el color, que ya da el estilo.</param>
    /// <param name="back">El fondo del párrafo o de la celda: el de una letra que tenga otro es un resaltado.</param>
    private ImmutableArray<Inline> Inlines(IEnumerable<Row> rows, bool plain = false, string? back = null)
    {
        var inlines = ImmutableArray<Inline>.Empty;
        foreach (var row in rows)
        {
            var line = ImmutableArray.CreateBuilder<Inline>();
            var text = new StringBuilder();
            (RunFormat Format, string? Link, bool IsPlain) current = default;
            Word? previous = null;
            void Flush()
            {
                if (text.Length > 0)
                {
                    line.Add(new TextRun(text.ToString(), current.Format) { Wrapper = current.Link is { } link ? new Wrapper(Wrapper.Link) { Target = link, IsPlain = current.IsPlain } : null });
                    text.Clear();
                }
            }

            foreach (var word in row.Words)
            {
                var space = previous is not null;
                foreach (var (at, letter) in word.Letters.Index())
                {
                    // TeX escribe el grado con el círculo pequeño de las matemáticas, subido.
                    var glyph = letter.Glyph;
                    if (glyph.Text is "◦" or "∘" && glyph.Size < row.Size * 0.85 && row.Baseline - glyph.Baseline > row.Size * 0.08)
                    {
                        var beside = at + 1 < word.Letters.Count ? word.Letters[at + 1].Glyph : at > 0 ? word.Letters[at - 1].Glyph : glyph with { Font = _font };
                        glyph = glyph with { Text = "°", Size = row.Size, Baseline = row.Baseline, Font = beside.Font };
                    }

                    var next = (FormatOf(glyph, row, plain) with { Highlight = plain || letter.Back == back ? null : letter.Back }, letter.Link, letter.Link is not null && !letter.IsUnderlined);
                    if (next != current)
                    {
                        // El espacio de una letra de ancho fijo es más ancho: va con la que sigue.
                        if (space && text.Length > 0 && (current.Format.Font != _monospaced || next.Item1.Font == _monospaced) && current.Format.Script == ScriptPosition.Normal && !current.Format.Underline)
                        {
                            text.Append(' ');
                            space = false;
                        }

                        Flush();
                        current = next;
                    }

                    text.Append(space ? " " : string.Empty).Append(glyph.Text);
                    space = false;
                }

                previous = word;
            }

            Flush();
            inlines = Join(inlines, line.ToImmutable());
        }

        return inlines;
    }

    /// <summary>Junta dos renglones: con un espacio o, si el primero acaba en una palabra partida, sin el guion.</summary>
    private static ImmutableArray<Inline> Join(ImmutableArray<Inline> first, ImmutableArray<Inline> second)
    {
        if (first.IsEmpty || second.IsEmpty)
        {
            return first.AddRange(second);
        }

        var (last, next) = ((TextRun)first[^1], (TextRun)second[0]);
        var split = last.Text is [.., var letter, '-' or '\u00AD'] && char.IsLetter(letter) && char.IsLower(next.Text[0]);
        last = last with { Text = split ? last.Text[..^1] : last.Text + " " };
        return last.Format == next.Format && last.Wrapper?.Target == next.Wrapper?.Target
            ? [.. first.RemoveAt(first.Length - 1), last with { Text = last.Text + next.Text }, .. second.RemoveAt(0)]
            : [.. first.RemoveAt(first.Length - 1), last, .. second];
    }

    private RunFormat FormatOf(PdfGlyph glyph, Row row, bool plain)
    {
        var offset = row.Baseline - glyph.Baseline;
        var script = glyph.Size < row.Size * 0.85 && Math.Abs(offset) > row.Size * 0.08 ? offset > 0 ? ScriptPosition.Superscript : ScriptPosition.Subscript : ScriptPosition.Normal;

        // Los símbolos de una fórmula solo están en una letra de matemáticas.
        var isSymbol = !plain && !char.IsLetterOrDigit(glyph.Text[0]) && glyph.Text[0] > 0x7F && ParagraphReader.MathFont.IsMatch(glyph.Font.Name);
        return new RunFormat(
            Bold: !plain && glyph.Font.Bold,
            Italic: glyph.Font.Italic && !plain && !isSymbol,
            Font: isSymbol ? "Cambria Math" : glyph.Font.Monospaced && !_font.Monospaced ? _monospaced : !plain && IsOther(glyph.Font) ? Family(glyph.Font) : null,
            Size: !plain && script == ScriptPosition.Normal && Math.Abs(glyph.Size - _size) > _size * Tolerance ? Points(glyph.Size) : null,
            Color: !plain && glyph.Color != _color ? glyph.Color : null,
            Script: script);

        // Otra clase de letra que la del texto, como la de palo seco de un pie. Las de una fórmula no cuentan.
        bool IsOther(PdfFont font) => font.Serif != _font.Serif && !font.Monospaced && font.Name.Length > 4 && !ParagraphReader.MathFont.IsMatch(font.Name);
    }

    /// <summary>Letras de Windows y de Office, que se quedan como están; el nombre en el PDF no lleva espacios.</summary>
    private static readonly string[] Families =
    [
        "Aptos", "Arial", "Bahnschrift", "Book Antiqua", "Bookman Old Style", "Calibri", "Cambria", "Candara", "Century Gothic", "Century", "Comic Sans MS", "Consolas", "Constantia", "Corbel",
        "Courier New", "Franklin Gothic Book", "Garamond", "Georgia", "Gill Sans MT", "Impact", "Lucida Console", "Palatino Linotype", "Rockwell", "Segoe UI", "Tahoma", "Times New Roman", "Trebuchet MS", "Verdana",
    ];

    /// <summary>El tipo de letra de Office que es o que más se parece al del PDF, que casi nunca lleva la suya completa.</summary>
    private static string? Family(PdfFont font)
    {
        var name = font.Name.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (Families.FirstOrDefault(f => name.StartsWith(f.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase)) is { } family)
        {
            return family;
        }

        bool Has(params ReadOnlySpan<string> words)
        {
            foreach (var word in words)
            {
                if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        return Has("Charter", "Utopia") ? "Cambria"
            : Has("Palatino", "Pagella", "Palladio") ? "Palatino Linotype"
            : Has("Bookman", "Bonum") ? "Bookman Old Style"
            : name.StartsWith("Carlito", StringComparison.OrdinalIgnoreCase) ? "Calibri"
            : name.StartsWith("Caladea", StringComparison.OrdinalIgnoreCase) ? "Cambria"
            : font.Monospaced ? "Courier New"
            : font.Serif || TeXRoman.IsMatch(name) ? "Times New Roman" : "Arial";
    }

    /// <summary>El alto de un renglón sencillo de esas letras, en veces su tamaño.</summary>
    private static double LineHeight(string? family) => family switch
    {
        "Calibri" or "Candara" or "Corbel" or "Constantia" or "Verdana" => 1.22,
        "Segoe UI" or "Bahnschrift" or "Aptos" => 1.3,
        "Cambria" or "Consolas" or "Bookman Old Style" => 1.17,
        "Palatino Linotype" => 1.35,
        _ => 1.15,
    };

    [GeneratedRegex("^(CM(?!SS|TT)|LMR|SFR|SFB|KaTeX|NimbusRom)", RegexOptions.IgnoreCase)]
    private static partial Regex TeXRoman { get; }
}
