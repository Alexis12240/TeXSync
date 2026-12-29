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
    private readonly Declared _declared;

    /// <summary>La página de la parte que se está leyendo: las verticales y las apaisadas de un PDF tienen cada una la suya.</summary>
    private PageSetup _page;

    private readonly Dictionary<PageContent, List<PageContent>> _parts;
    private readonly double _scale;
    private double _textWidth;

    /// <summary>Dónde empieza el texto: en el margen o en la segunda columna.</summary>
    private double _textLeft;

    /// <summary>Lo que la página que se lee está más a la izquierda que las impares (<see cref="ShiftOf"/>).</summary>
    private double _shift;

    /// <summary>El blanco entre las dos columnas de las páginas que las tienen.</summary>
    private double _gap;

    /// <summary>Cómo empieza la sección que se está leyendo.</summary>
    private SectionStart _start = SectionStart.NextPage;

    /// <summary>Dónde acaba cada sección, menos la última: su último bloque y su página.</summary>
    private readonly List<(int End, PageSetup Page, SectionStart Start)> _sections = [];

    /// <summary>El tamaño de letra normal, en puntos del PDF, y con el que queda en el documento.</summary>
    private readonly double _size, _points;

    /// <summary>Distancia normal entre renglones, en veces su letra, y el interlineado que la da.</summary>
    private readonly double _pitch;
    private double _spacing;
    private (double Pitch, double Width)? _spread;
    private readonly PdfFont _font;
    private readonly string? _family;
    private readonly bool _isJustified;
    private readonly string _color;
    private readonly string _monospaced;
    private readonly FontMatcher _fonts;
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

    /// <summary>El original deja un renglón suelto al final de una página o al empezarla: si aquí no se dejara, pasaría a la otra.</summary>
    private bool _leavesWidows;
    private int _openAt;

    public DocumentBuilder(PdfFile file, IReadOnlyList<PageContent> pages, DocumentKind kind, Declared declared, PdfFonts? fonts = null)
    {
        (_file, _pages, _kind, _declared, _parts) = (file, pages, kind, declared, PartsOf(pages, kind));
        var letters = pages.SelectMany(p => p.Texts).SelectMany(r => r.Words).SelectMany(w => w.Letters).Select(l => l.Glyph).ToList();
        _fonts = new FontMatcher(fonts, letters);
        var usual = Most(letters.Select(g => Math.Round(g.Size * 2) / 2), 11);
        var body = letters.Where(g => Math.Abs(g.Size - usual) < 0.5).ToList();
        _size = Most(body.Select(g => Math.Round(g.Size, 2)), usual);
        _font = Most(body.Select(g => g.Font), new PdfFont(string.Empty, false, false, false, true));
        _color = Most(body.Select(g => g.Color), "000000");

        // Las letras de máquina de TeX son más estrechas que Courier, que no cabría en su sitio.
        var advances = letters.Where(g => g.Font.Monospaced).Select(g => (g.Right - g.Left) / g.Size).Order().ToList();
        _monospaced = letters.Where(g => g.Font.Monospaced).Select(g => g.Font).FirstOrDefault(f => TeXFonts.Of(f) is not null) is { } typewriter ? _fonts.Family(typewriter) : advances.Count > 0 && advances[advances.Count / 2] < 0.575 ? "Consolas" : "Courier New";
        _family = _fonts.Family(_font);
        var pairs = pages.SelectMany(p => p.Rows.Zip(p.Rows.Skip(1))).Where(r => r.First.Block is null && r.Second.Block is null && r.Second.Size > _size * 0.9).ToList();

        // Lo dicen los renglones de texto seguido: los de una tabla o una lista de datos van más separados.
        var running = pairs.FindAll(r => r.First.Words.Count > 5 && Math.Abs(r.First.Left - r.Second.Left) < 1 && r.First.Cells().Count == 1 && r.Second.Cells().Count == 1);
        var leads = (running.Count > 1 ? running : pairs)
            .Select(r => (r.Second.Baseline - r.First.Baseline) / r.Second.Size).Where(p => p is > 0.9 and < 2.6).ToList();
        var lead = Most(leads.Select(p => Math.Round(p * 50) / 50), 1.2);
        _pitch = Math.Clamp(leads.Where(p => Math.Abs(p - lead) <= 0.02).Order().ToList() is { Count: > 0 } near ? near[near.Count / 2] : lead, 1, 2.5);

        var shape = pages.GroupBy(p => (Math.Round(p.Width), Math.Round(p.Height))).MaxBy(g => g.Count())!.First();

        // Una presentación se lleva al tamaño de las de Beamer, con el que trabaja el texto seguido.
        _scale = kind == DocumentKind.Presentation ? Length.FromMillimeters(shape.Width >= shape.Height * 1.5 ? 90 : 96).Points / shape.Height : 1;
        _points = Points(_size, _font);
        var (above, below) = _fonts.MetricsOf(_family, _font.Bold);
        _spacing = kind == DocumentKind.Presentation ? 1 : Multiple(_pitch * _size / ((above + below) * _points));

        // Va justificado si casi todos los renglones a los que sigue otro de su párrafo llegan al mismo borde.
        var inside = pages.SelectMany(p => p.Rows.Zip(p.Rows.Skip(1)).Where(r => r.First.Block is null && r.Second.Block is null && Math.Abs(r.Second.Left - r.First.Left) < 1 && r.First.Words.Count > 5
            && Math.Abs((r.Second.Baseline - r.First.Baseline) - (_pitch * _size)) < 0.5).Select(r => p.Width - r.First.Right)).ToList();
        _isJustified = kind == DocumentKind.Article && Common(inside, 0.6) is not null;
        foreach (var (i, page) in pages.Index())
        {
            _sides[page] = i % 2 == 1 && !IsWide(page);
        }

        _mirror = kind == DocumentKind.Article ? MirrorOf(pages) : 0;
        _page = SetupOf(shape);
        (_textLeft, _textWidth) = (_page.Margins.Left.Points, (_page.Width - _page.Margins.Left - _page.Margins.Right).Points);
    }

    /// <summary>
    /// Lo que el texto de las páginas pares está más a la izquierda que el de las impares: en un libro, el margen de dentro y el de
    /// fuera se cambian de lado. Cero si no se cambian.
    /// </summary>
    private readonly double _mirror;

    private static double MirrorOf(IReadOnlyList<PageContent> pages)
    {
        List<(double Left, double Right)> Sides(int parity) => [.. pages.Where((p, i) => i % 2 == parity && !IsWide(p) && p.Rows.Count(r => r.Block is null) > 12)
            .Select(p => p.Rows.Where(r => r.Block is null).ToList() is var rows ? (rows.Min(r => r.Left), p.Width - rows.Max(r => r.Right)) : default)];
        var (odd, even) = (Sides(0), Sides(1));
        return odd.Count > 2 && even.Count > 2
            && Common([.. odd.Select(s => s.Left)], 0.5) is { } inner && Common([.. odd.Select(s => s.Right)], 0.4) is { } outer
            && Common([.. even.Select(s => s.Left)], 0.5) is { } first && Common([.. even.Select(s => s.Right)], 0.4) is { } last
            && Math.Abs(inner - outer) > 1 && Math.Abs(inner - last) < 2 && Math.Abs(outer - first) < 2 ? inner - first : 0;
    }

    /// <summary>Lo que hay que llevar a la derecha una página para que su texto caiga donde en las impares.</summary>
    private double ShiftOf(PageContent page) => _mirror != 0 && _sides.GetValueOrDefault(page) ? _mirror : 0;

    /// <summary>Las páginas pares.</summary>
    private readonly Dictionary<PageContent, bool> _sides = new(ReferenceEqualityComparer.Instance);

    private static bool IsWide(PageContent page) => page.Width > page.Height;

    /// <summary>Las páginas con el texto más ancho que las demás por los dos lados: llevan sus propios márgenes.</summary>
    private readonly HashSet<PageContent> _apart = new(ReferenceEqualityComparer.Instance);

    /// <summary>Si dos páginas pueden ir en la misma sección.</summary>
    private bool IsAlike(PageContent page, PageContent other) => IsWide(page) == IsWide(other) && _apart.Contains(page) == _apart.Contains(other);

    /// <summary>
    /// Busca las páginas llenas de texto que se salen por los dos lados de los márgenes de las otras de su forma, como un artículo
    /// pegado en otro documento: con esos márgenes le saldrían más renglones y no cabría en su página.
    /// </summary>
    private void FindApart(IReadOnlyList<PageContent> pages, DocumentKind kind)
    {
        const double beyond = 18;
        foreach (var alike in kind == DocumentKind.Article ? pages.GroupBy(IsWide) : [])
        {
            var full = alike.Select(p => (Page: p, Rows: p.Rows.Where(r => r.Block is null).ToList())).Where(p => p.Rows.Count > 12)
                .Select(p => (p.Page, p.Rows, Left: p.Rows.Min(r => r.Left), Right: p.Rows.Max(r => r.Right))).ToList();
            if (full.Count < 4)
            {
                continue;
            }

            var left = full.Select(p => p.Left).Order().ElementAt(full.Count / 4);
            var right = full.Select(p => p.Right).OrderDescending().ElementAt(full.Count / 4);
            _apart.UnionWith(full.Where(p => p.Rows.Count(r => r.Left < left - beyond) > p.Rows.Count / 2 && p.Rows.Count(r => r.Right > right + beyond) > p.Rows.Count / 4).Select(p => p.Page));
        }
    }

    /// <summary>
    /// Las páginas que comparten márgenes con cada una: las seguidas de su misma forma, que serán su sección, o todas las de esa
    /// forma si son tan pocas que no se sabe.
    /// </summary>
    private Dictionary<PageContent, List<PageContent>> PartsOf(IReadOnlyList<PageContent> pages, DocumentKind kind)
    {
        FindApart(pages, kind);
        var parts = new Dictionary<PageContent, List<PageContent>>(ReferenceEqualityComparer.Instance);
        for (var (i, end) = (0, 0); i < pages.Count; i = end)
        {
            for (end = i + 1; end < pages.Count && IsWide(pages[end]) == IsWide(pages[i]); end++)
            {
            }

            var run = pages.Skip(i).Take(end - i).ToList();
            var part = kind == DocumentKind.Article && run.Count(p => p.Rows.Count > 0) > 2 ? run : pages.Where(p => IsWide(p) == IsWide(run[0])).ToList();
            var sides = part.ToLookup(_apart.Contains);
            var (usual, apart) = (sides[false].ToList(), sides[true].ToList());
            foreach (var page in run)
            {
                parts[page] = _apart.Contains(page) ? apart : usual;
            }
        }

        return parts;
    }

    /// <summary>La página de las que son como esta, con los márgenes que deja su texto.</summary>
    private PageSetup SetupOf(PageContent shape)
    {
        if (shape.Width < 1 || shape.Height < 1)
        {
            return new PageSetup(Length.FromPoints(612), Length.FromPoints(792), PageOrientation.Portrait, PageSetup.Default.Margins); // Sin tamaño es carta, como en los lectores de PDF.
        }

        var text = _parts[shape].Where(p => p.Rows.Count > 0).Select(p => (Left: LettersOf(p).Min(r => r.Left) + ShiftOf(p), Right: p.Width - RightEnd(p) - ShiftOf(p), Top: p.Rows.Min(TopOf), Bottom: p.Height - p.Rows.Max(BottomOf), Rows: p.Rows.Count, HasText: p.Rows.Exists(r => r.Block is null))).ToList();

        // En una sección que es casi toda una tabla, los lados los dice lo que lleva encima: la tabla puede salirse un poco.
        var beside = text.Where(t => t.HasText).ToList();
        double Beside(double own, Func<(double Left, double Right, double Top, double Bottom, int Rows, bool HasText), double> side) =>
            beside.Count is > 0 and < 4 && text.Count > beside.Count * 3 && beside.Min(side) is var other && other > own && other < own + 20 ? other : own;

        // Las rayas de una tabla pueden asomar un poco: los lados los dice el texto.
        static IEnumerable<Row> LettersOf(PageContent page) => page.Rows.Exists(r => r.Block is null) ? page.Rows.Where(r => r.Block is null) : page.Rows;

        // Con pocos renglones, y cortos, el borde derecho lo dicen las barras de color, los recuadros y las tablas que llegan más allá.
        double RightEnd(PageContent page)
        {
            var end = LettersOf(page).Max(r => r.Right);

            // Justificado, el borde es donde acaban casi todos: la tinta de una «f» o de un signo asoma un poco.
            end = _isJustified && Common([.. LettersOf(page).Where(r => r.Words.Count > 4).Select(r => r.Right)], 0.4) is { } usual && end - usual is > 0.6 and < 3 ? usual : end;
            var wide = page.Panels.Where(p => p.Holds(LettersOf(page).FirstOrDefault(p.Holds) ?? page.Rows[0])).Select(p => p.Box.Right)
                .Concat(page.Rows.Where(r => r.Block is TablePiece).Select(r => r.Right)).Where(r => r > end + 12 && r < page.Width - 20).DefaultIfEmpty(end).Max();
            return _kind == DocumentKind.Article ? wide : end;
        }

        // Casi todas las páginas empiezan y acaban en el mismo sitio; si no, se toma el de las que más se acercan al borde.
        Length Margin(Func<(double Left, double Right, double Top, double Bottom, int Rows, bool HasText), double> side, double most, bool isSide = false)
        {
            var filled = text.Where(t => t.Rows > 12).ToList();
            var own = Narrowest([.. filled.Select(side)]) ?? (filled.Count > 1 ? filled.Min(side) : null);
            var found = own ?? (text.Count == 0 ? most : text.Select(side).Order().ElementAt(text.Count / 4));
            return Length.FromPoints(Math.Clamp(isSide ? Beside(found, side) : found, Math.Min(28, most), own is null ? most : shape.Width * 0.35) * _scale);
        }

        // El de abajo es el de las más llenas, que muchas acaban antes. Una sola que se pase, como una portada, no cuenta.
        Length Lowest()
        {
            var ends = text.Select(t => t.Bottom).Order().ToList();
            var at = ends.Count < 3 ? 0 : Enumerable.Range(0, ends.Count - 1).FirstOrDefault(i => ends[i + 1] - ends[i] < 4);
            // Se deja algo menos de medio renglón, que no da para otro: así el último cabe aunque Word haya bajado un poco lo anterior.
            // A dos columnas no: TeX las llena justas, y lo que cupiera de más en una correría la otra.
            var slack = ends.Count < 3 || _gap == 0 ? _size * 0.4 : Drift;
            return Length.FromPoints(Math.Clamp(ends.Count == 0 ? 72 : ends[at] - slack, ends.Count < 3 ? 0 : 20, 110) * _scale);
        }

        var margins = _kind == DocumentKind.Presentation
            ? new PageMargins(Length.FromMillimeters(4), Length.FromMillimeters(10), Length.FromMillimeters(5), Length.FromMillimeters(10), default, default, default)
            : PageSetup.Default.Margins with { Left = Margin(t => t.Left, 130, isSide: true), Right = Margin(t => t.Right, 130, isSide: true), Top = Margin(t => t.Top, 110), Bottom = Lowest() };

        // Un pie que empieza más arriba que el margen lo empuja, aunque esté vacío.
        margins = margins.Footer > margins.Bottom && _kind == DocumentKind.Article ? margins with { Footer = margins.Bottom } : margins;
        return new PageSetup(Length.FromPoints(shape.Width * _scale), Length.FromPoints(shape.Height * _scale), shape.Width > shape.Height ? PageOrientation.Landscape : PageOrientation.Portrait, margins);
    }

    /// <summary>El borde derecho del texto de una página. Un renglón suelto que se sale del margen no lo mueve, ni la tinta de una «f», que sobresale.</summary>
    private static double RightOf(PageContent page, double margin) =>
        page.Rows.Count(r => r.Right > margin + Math.Max(1, r.Size * 0.12)) is var over && (over == 0 || over < page.Rows.Count * 0.1) ? margin : page.Rows.Max(r => r.Right);

    /// <summary>El borde izquierdo, igual: ni una tabla o una raya que asoma ni el número de un título que cuelga lo mueven.</summary>
    private double LeftOf(PageContent page, double margin)
    {
        var rows = page.Rows.Where(r => _kind != DocumentKind.Article || r.Block is null).Where(r => !Hangs(r));
        return rows.Select(r => r.Left).Append(margin).Min();

        bool Hangs(Row row) => _kind == DocumentKind.Article && row.Block is null && row.Left < margin - 1 && row.Words.Count > 1 && row.Words[1].Left > margin && SectionNumber.IsMatch(row.Words[0].Bare);
    }

    private static T Most<T>(IEnumerable<T> values, T none)
        where T : notnull => values.GroupBy(v => v).MaxBy(g => g.Count()) is { } most ? most.Key : none;

    public Document Build()
    {
        // Los bordes del texto en casi todas las páginas: en una portada, ningún renglón llega a ellos.
        var edges = _pages.Where(p => p.Rows.Count > 0).GroupBy(p => _parts[p]).ToDictionary(g => g.Key, g => (
            Left: _kind == DocumentKind.Article ? SetupOf(g.First()).Margins.Left.Points : g.Select(p => p.Rows.Min(r => r.Left)).Order().ElementAt(g.Count() / 5),
            Right: _kind == DocumentKind.Article ? g.First().Width - SetupOf(g.First()).Margins.Right.Points : g.Select(p => p.Rows.Max(r => r.Right)).Order().ElementAt(g.Count() * 4 / 5)));
        var pages = _pages.Select((page, i) => (Number: i + 1, page.IsPicture, Page: page, Pieces: PageReader.Columns(page.Rows,
                LeftOf(page, edges.GetValueOrDefault(_parts[page]).Left - ShiftOf(page)), RightOf(page, edges.GetValueOrDefault(_parts[page]).Right - ShiftOf(page)), page.HasCode)
            .SelectMany((column, at) => new ParagraphReader(_pitch, page, _declared, box => _file.Extract(i + 1, box)).Read(column).Select(p => p with { Column = at, Lane = _kind == DocumentKind.Article ? column.Lane : null })).ToList())).ToList();
        foreach (var (i, page) in _pages.Index())
        {
            foreach (var box in page.Rows.Select(r => r.Block).OfType<BoxPiece>())
            {
                _readers[box.Panel] = new ParagraphReader(_pitch, page, _declared, cut => _file.Extract(i + 1, cut)).Read;
            }
        }

        var gaps = pages.SelectMany(p => p.Pieces).Select(p => p.Lane?.Gap).OfType<double>().ToList();
        _gap = Common(gaps, 0.3) ?? gaps.DefaultIfEmpty(0).Min();
        FindPanels(pages.SelectMany(p => p.Pieces.OfType<TextPiece>().Select(t => (p.Page, t))));
        MeasureSpace(pages.SelectMany(p => p.Pieces).OfType<TextPiece>());
        FindHeadings([.. pages.SelectMany(p => p.Pieces.OfType<TextPiece>().Select(t => (t, p.Number, _declared.LevelOf(p.Page, t))))]);
        var isBlank = false; // La página anterior no tiene nada.
        var room = 0d; // Lo que quedó en blanco al final de la página anterior.
        for (var i = 0; i < pages.Count; i++)
        {
            var (number, isPicture, page, pieces) = pages[i];
            var turns = _kind == DocumentKind.Article && (i == 0 || !IsAlike(page, _pages[i - 1]));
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

            // Una página en blanco en medio, como la que deja una portada o un capítulo que empieza en página impar.
            if (_kind == DocumentKind.Article && pieces.Count == 0)
            {
                Close();
                (_breaks, _next, _pageTop, isBlank) = (!turns && _blocks.Count > 0, default, null, true);
                Put(new Paragraph(null, []) { Format = ParagraphFormat.None with { SpaceBefore = 0, SpaceAfter = 0 } });
                _blankAt = _blocks.Count;
                continue;
            }

            // Una página que empieza habiendo sitio en la anterior es un salto que alguien pidió, como el de un capítulo.
            if (_kind == DocumentKind.Article && pieces.Count > 0)
            {
                _first = (pieces[0] as TextPiece)?.Rows;
                var (top, bottom) = Extent(pieces[0]);
                _breaks = !turns && (isBlank || room > NeededBy(pieces[0], bottom - top) || (pieces[0] is TextPiece first && (_titles.ContainsKey(first) || ChapterLabel.IsMatch(first.Text)) && top - _page.Margins.Top.Points > _size * 3));
                _spare = turns ? 0 : room;
                room = page.Height - _page.Margins.Bottom.Points - pieces.Max(p => Extent(p).Bottom);
            }

            isBlank = false;
            _shift = ShiftOf(page);
            var starts = turns || _breaks;
            var from = _blocks.Count;
            Fit(pieces);
            _isTop = true;
            _table = _table is { } cut && !IsLast(cut) ? cut with { Cut = default, Ends = null } : _table;
            _pageTop = _kind == DocumentKind.Article ? _page.Margins.Top.Points : null;
            bool IsLast(TablePiece table) => i > 0 && pages[i - 1].Pieces is [.., TablePiece end] && end.Box == table.Box;
            Piece? previous = null;
            foreach (var piece in pieces)
            {
                Divide(piece.Lane);
                Aim(piece, previous);

                // Si la siguiente es de otra forma empieza una sección, que ya pasa de página.
                _room = _kind == DocumentKind.Article && (i + 1 < pages.Count && IsAlike(page, pages[i + 1].Page) && ReferenceEquals(piece, pieces[^1]) && pieces.TrueForAll(p => p.Column == 0 || p.Lane is not null)
                    || EndsColumn(pieces, piece)) ? page.Height - _page.Margins.Bottom.Points - Extent(piece).Bottom : null;
                Add(piece);
                _isCaption = piece is TextPiece { IsCaption: true };
                _isTop &= piece is FigurePiece { IsFormula: false } or TablePiece or TextPiece { IsCaption: true };
                previous = piece;
            }

            if (starts && room < 0)
            {
                Tighten(from, Drift - room);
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
        foreach (var (end, own, start) in _sections)
        {
            var (page, story) = WithRunningText(own, isFirst: end == _sections[0].End);
            _blocks[end] = (Paragraph)_blocks[end] with { Section = new Section(page, story, start) };
        }

        // Una portada sin contar, o un capítulo suelto: la numeración empieza donde en el PDF.
        if (_firstNumber is { } opening and not 1)
        {
            if (_sections.Count == 0)
            {
                setup = setup with { Numbering = setup.Numbering with { Start = opening } };
            }
            else if (_blocks[_sections[0].End] is Paragraph { Section: { Page: { } own } part } end)
            {
                _blocks[_sections[0].End] = end with { Section = part with { Page = own with { Numbering = own.Numbering with { Start = opening } } } };
            }
        }

        var sheet = new StyleSheet(styles.ToImmutableDictionary(s => s.Key, s => s.Value with { Language = normal.Language }, StringComparer.Ordinal), ImmutableDictionary<string, BorderSet>.Empty, normal) { Lists = _lists.ToImmutable(), AddsParagraphSpacing = _kind == DocumentKind.Presentation, KernsOnRequest = _kind != DocumentKind.Presentation, JustifiesLow = _onlyStretches, FontSubstitutes = _fonts.Missing };
        return new Document(_blocks.Count > 0 ? [.. _blocks.Select(b => Seal(b, sheet))] : [new Paragraph(null, [])])
        {
            Kind = _kind,
            Page = setup,
            Binding = new PageBinding(Mirrored: _mirror != 0),
            LastSectionStart = _start,
            Headers = headers,
            Resources = _resources,
            Styles = sheet,

            // Si el original partía palabras, lo que se escriba en él también.
            Hyphenation = normal.Language is not null && _blocks.OfType<Paragraph>().SelectMany(p => p.Breaks?.Ends ?? []).ToList() is var ends
                && ends.Count(e => e.IsDivided) is var divided && (divided > 5 || (divided > 1 && divided > ends.Count * 0.02)) ? Hyphenation.Off with { Automatic = true } : Hyphenation.Off,
        };
    }

    /// <summary>Empieza una parte con otra página: lo anterior queda como una sección, que acaba en un párrafo.</summary>
    private void Turn(PageContent page)
    {
        EndSection();
        _start = SectionStart.NextPage;
        _page = SetupOf(page);
        (_textLeft, _textWidth) = (_page.Margins.Left.Points, (_page.Width - _page.Margins.Left - _page.Margins.Right).Points);
    }

    /// <summary>Pasa a dos columnas o vuelve a una, en una sección que sigue en la misma página.</summary>
    private void Divide(Lane? lane)
    {
        var full = (_page.Width - _page.Margins.Left - _page.Margins.Right).Points;
        if (lane is null == _page.Columns is not null)
        {
            _start = EndSection() ? SectionStart.Continuous : _start;
            _page = _page with { Columns = lane is null ? null : new TextColumns(2, Length.FromPoints(_gap)) };
        }

        _textWidth = lane is null ? full : (full - _gap) / 2;
        _textLeft = _page.Margins.Left.Points - _shift + (lane is { IsSecond: true } ? _textWidth + _gap : 0);
    }

    /// <summary>
    /// El sitio que tendría que haber en una página para que lo primero de la siguiente ya empezara en ella: de un párrafo largo
    /// bastan dos renglones.
    /// </summary>
    private double NeededBy(Piece piece, double height) => piece is ListingPiece ? _size * _pitch * 4 // Se parte entre dos páginas.
        : piece is TextPiece { IsCaption: false, Rows.Count: 1 } line && !_titles.ContainsKey(line) ? height + (_size * 0.15) // Un renglón solo habría cabido.
        : piece is TextPiece { IsCaption: false } text && !_titles.ContainsKey(text)
        ? Math.Max(_size * _pitch * 3, (text.Rows.Count > 3 ? height * 2 / text.Rows.Count : height) + (_size * 2))
        : piece is TextPiece title && _titles.ContainsKey(title) ? height + (_size * (2 + _pitch)) // Con su espacio y un renglón detrás ya habría cabido.
        : Math.Max(_size * _pitch * 6, height + (_size * 2));

    /// <summary>Si es lo último de una primera columna que llega al final de la página: tras ella solo está la segunda.</summary>
    private static bool EndsColumn(List<Piece> pieces, Piece piece) => piece.Lane is { IsSecond: false }
        && pieces.SkipWhile(p => !ReferenceEquals(p, piece)).Skip(1).ToList() is { Count: > 0 } rest && rest.TrueForAll(p => p.Lane is { IsSecond: true });

    /// <summary>Cuántos bloques había tras el párrafo de la última página en blanco.</summary>
    private int _blankAt;

    /// <summary>Lo leído hasta aquí queda como una sección, si hay algo.</summary>
    private bool EndSection()
    {
        Close();
        if (_blocks.Count > 0)
        {
            // Word no abre página para un párrafo vacío que solo cierra una sección: la de una página en blanco va detrás de él.
            if (_blocks[^1] is not Paragraph || _blankAt == _blocks.Count)
            {
                Put(new Paragraph(null, []) { Format = ParagraphFormat.None with { ExactLineHeight = 1, SpaceAfter = 0 } });
            }

            _sections.Add((_blocks.Count - 1, _page, _start));
            return true;
        }

        return false;
    }

    /// <summary>El ancho de las letras de un estilo, si la letra que sustituye a la suya no mide lo mismo.</summary>
    private CharacterLook? WidthOf(PdfFont font) => _fonts.Scale(font) is { } scale ? new CharacterLook { LetterScale = scale } : null;

    private ParagraphStyle Normal() => ParagraphStyle.Default with
    {
        FontFamily = _family,
        FontSize = _points,
        KernFrom = _isKerned || IsTeX(_font) ? 1 : null, // TeX ajusta siempre el espacio entre pares de letras.
        Alignment = _isJustified ? ParagraphAlignment.Justify : ParagraphAlignment.Left,
        RightIndent = _onlyStretches ? 0.05 : 0, // La más pequeña que hay: véase StyleSheet.JustifiesLow.
        Color = _color == "000000" ? null : _color,
        Text = WidthOf(_font),
        SpaceAfter = _kind == DocumentKind.Presentation ? 4 : 6,
        LineSpacing = _spacing,
        WidowControl = !_leavesWidows,
        Language = Language(),
        Quick = true,
        Priority = 1,
    };

    private static readonly string[] Spanish = ["de", "la", "el", "que", "y", "en", "los", "las", "un", "una", "del", "por", "con", "es"];
    private static readonly string[] English = ["the", "of", "and", "to", "in", "is", "that", "for", "with", "are", "on", "by", "this", "was"];

    /// <summary>El idioma, por sus palabras más corrientes: el PDF casi nunca lo dice. <c>null</c> si no es español ni inglés, los que se revisan.</summary>
    private string? Language()
    {
        var words = _pages.SelectMany(p => p.Texts).SelectMany(r => r.Words).Select(w => w.Text.ToLowerInvariant()).ToList();
        var (spanish, english) = (words.Count(Spanish.Contains), words.Count(English.Contains));
        return spanish > english * 1.5 && spanish > 1 ? "es-ES" : english > spanish * 1.5 && english > 1 ? "en-US" : null;
    }

    /// <summary>El tamaño de una letra en el documento: el de TeX es justo ese y el de los demás programas va al medio punto.</summary>
    private double Points(double size, PdfFont font) =>
        _kind == DocumentKind.Article && (IsTeX(font) || Math.Abs((size * 2) - Math.Round(size * 2)) > 0.12) ? Math.Round(size, 2) : Math.Round(size * _scale * 2) / 2;

    private static bool IsTeX(PdfFont font) => TeXFonts.Of(font) is not null || ParagraphReader.MathFont.IsMatch(font.Name);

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

        Put(new Paragraph(Slides.TitleStyle, title is null ? [] : Inlines(title.Rows, plain: true).Inlines));
        return [.. pieces.Where(p => !ReferenceEquals(p, title))];
    }

    // ---------------------------------------------------------------- Títulos

    [GeneratedRegex(@"^((\d{1,2}|[IVXLC]+|[A-Z])(\.\d{1,2})+|\d{1,2}|[IVXLC]+(?=\.))\.?$")]
    internal static partial Regex SectionNumber { get; }

    [GeneratedRegex(@"^(Cap[ií]tulo|Chapter|Parte|Part|Ap[eé]ndice|Appendix|Anexo)\s+([IVXLC]+|\d{1,2}|[A-Z])$", RegexOptions.IgnoreCase)]
    private static partial Regex ChapterLabel { get; }

    /// <summary>
    /// Da su estilo a cada título. El nivel sale del tamaño de letra y, entre los del mismo tamaño, de su número (2.1): un
    /// «1» en letra pequeña dentro de un capítulo no es un capítulo.
    /// </summary>
    private void FindHeadings(List<(TextPiece Piece, int Page, int? Level)> pieces)
    {
        // Lo que el archivo dice que es un título manda; de lo demás solo lo es lo que se ve igual que uno de ellos.
        // Un mismo título puede estar también en una frase de su página: el de verdad es el que más destaca.
        var told = pieces.Where(p => p.Level is not null).ToList();
        var twins = _declared.HasTitles ? [] : told.GroupBy(p => (p.Page, p.Level, Declared.KeyOf(p.Piece.Text))).Where(g => g.Count() > 1)
            .SelectMany(g => g.OrderByDescending(p => p.Piece.Size + (p.Piece.IsBold ? 1 : 0)).Skip(1)).Select(p => p.Piece).ToHashSet<TextPiece>(ReferenceEqualityComparer.Instance);
        told.RemoveAll(p => twins.Contains(p.Piece));
        pieces.RemoveAll(p => twins.Contains(p.Piece));

        // Muchos marcadores solo llevan los capítulos: un apartado con su número (2.1) también es un título.
        bool IsNumbered(TextPiece piece) => DepthOf(piece) > 1 && IsHeading(piece);
        var looks = told.Select(p => p.Piece).Concat(told.Count < 3 ? [] : pieces.Select(p => p.Piece).Where(IsNumbered)).Select(p => (Math.Round(p.Size, 1), p.IsBold, LookOf(p).Color)).ToHashSet();
        bool IsKnown((TextPiece Piece, int Page, int? Level) p) => p.Level is not null
            || (!_declared.HasTitles && IsHeading(p.Piece) && (!_declared.HasOutline || told.Count < 3 || (p.Piece.Text.Length > 3 && looks.Contains((Math.Round(p.Piece.Size, 1), p.Piece.IsBold, LookOf(p.Piece).Color)))));

        // El título del documento es lo más grande de la primera página: va centrado o es el único de su tamaño. Va antes que los que dice el archivo.
        var headings = pieces.Where(p => p.Level is not null || IsHeading(p.Piece)).ToList();
        if (told.Find(p => p.Level == 0).Piece is { } named)
        {
            _titles[named] = "Title";
        }
        else if (_kind == DocumentKind.Article && headings.Where(p => p.Page == 1).Select(p => p.Piece).MaxBy(p => p.Size) is { } title && DepthOf(title) == 0 && (told.Count == 0 || pieces.FindIndex(p => p.Piece == title) < pieces.FindIndex(p => p.Level is not null))
            && (title.IsCentered || (headings.Count(p => p.Piece.Size > title.Size * (1 - Tolerance)) == 1 && headings.Count > 1)))
        {
            _titles[title] = "Title";

            // Lo de encima, y los autores, el centro y la fecha, que van centrados debajo, no son títulos.
            var at = pieces.FindIndex(p => ReferenceEquals(p.Piece, title));
            var front = pieces.Where((p, i) => i <= at || pieces.Skip(at).Take(i - at + 1).All(q => q.Page == 1 && q.Piece.IsCentered)).Select(p => p.Piece).ToHashSet<TextPiece>(ReferenceEqualityComparer.Instance);
            headings.RemoveAll(p => front.Contains(p.Piece));
        }

        headings.RemoveAll(p => _titles.ContainsKey(p.Piece) || !IsKnown(p));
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

        if (told.Count > 0)
        {
            Level(headings);
        }

        // El aspecto de un estilo es el de la mayoría de sus títulos.
        foreach (var style in _titles.GroupBy(t => t.Value, t => t.Key))
        {
            // Uno blanco sobre una barra lleva su color: el del estilo tiene que leerse sobre el papel.
            var open = style.Where(t => !_panels.ContainsKey(t)).DefaultIfEmpty().ToList() is [not null, ..] outside ? outside.OfType<TextPiece>() : style;
            var (font, size, color, isBold, isCentered) = Most(open.Select(t => (_fonts.Family(LookOf(t).Font), Points(t.Size, LookOf(t).Font), LookOf(t).Color, t.IsBold, t.IsCentered)), default);
            var (above, below) = _fonts.MetricsOf(font, isBold);
            var pitches = style.Where(t => t.Rows.Count > 1).Select(t => (t.Rows[^1].Baseline - t.Rows[0].Baseline) / (t.Rows.Count - 1)).Order().ToList();
            _headings[style.Key] = StyleSheet.Headings[style.Key] with
            {
                FontFamily = font,
                FontSize = size,
                Bold = isBold,
                Italic = TeXFonts.Of(LookOf(style.First()).Font)?.Italic ?? LookOf(style.First()).Font.Italic,
                Text = WidthOf(LookOf(style.First()).Font),
                KernFrom = _isKerned || IsTeX(LookOf(style.First()).Font) ? 1 : null,
                LineSpacing = Multiple((pitches.Count > 0 ? pitches[pitches.Count / 2] : size * 1.2) / ((above + below) * size)),
                Color = color == "000000" || ReferenceEquals(open, style) && style.All(_panels.ContainsKey) ? null : color,
                Alignment = isCentered ? ParagraphAlignment.Center : ParagraphAlignment.Left,
                SpaceBefore = 0,
                KeepWithNext = style.Key != "Title",
            };
        }

        // El nivel que dice el archivo; los que se ven igual que uno de ellos llevan el suyo.
        void Level(List<(TextPiece Piece, int Page, int? Level)> all)
        {
            // Los que no están entre sus marcadores, por su número, contando desde el de los que sí.
            var first = all.Where(p => p.Level is > 0 && DepthOf(p.Piece) > 0).GroupBy(p => p.Level!.Value - DepthOf(p.Piece)).MaxBy(g => g.Count())?.Key ?? 0;
            all = all.ConvertAll(p => p.Level is null && DepthOf(p.Piece) > 1 ? p with { Level = Math.Max(1, DepthOf(p.Piece) + first) } : p);
            var known = all.Where(p => p.Level is > 0).ToList();
            foreach (var (piece, _, own) in all)
            {
                var like = known.Where(p => Math.Abs(p.Piece.Size - piece.Size) < 0.1 && p.Piece.IsBold == piece.IsBold).GroupBy(p => p.Level).MaxBy(g => g.Count())?.Key;
                _titles[piece] = own == 0 ? "Title" : (own ?? like) is { } told ? $"Heading{Math.Clamp(told, 1, 6)}" : _titles[piece];
            }
        }

        static PdfGlyph LookOf(TextPiece piece) => piece.Rows[0].Words[^1].Main;
        static int DepthOf(TextPiece piece) => SectionNumber.Match(piece.Rows[0].Words[0].Bare) is { Success: true, Value: var number } ? number.TrimEnd('.').Count(c => c == '.') + 1 : 0;
    }

    /// <summary>Un texto corto con letra mayor que la normal, o en negrita y sin punto final.</summary>
    private bool IsHeading(TextPiece piece)
    {
        if (piece.Rows.Count > 3 || piece.IsCaption || ChapterLabel.IsMatch(piece.Text) || piece.Text is not { Length: < 200 } text || !text.Any(char.IsLetter) || (piece.Marker is not null && !piece.IsBold))
        {
            return false;
        }

        // Una frase corriente en letra algo mayor, como la de una carta, no es un título.
        if (!piece.IsBold && piece.Size < _size * 1.4 && (text[^1] is '.' or ',' or ';' || text.Length > 120))
        {
            return false;
        }

        return piece.Size > _size * 1.12 || (piece.IsBold && !_font.Bold && piece.Size > _size * 0.95 && text[^1] is not ('.' or ',' or ';' or ':') && !piece.IsCentered);
    }

    // ---------------------------------------------------------------- Bloques

    [GeneratedRegex(@"^([IÍ]ndice( general| de .{3,20})?|Contenidos?|Tabla de contenidos?|(Table of )?Contents)$", RegexOptions.IgnoreCase)]
    private static partial Regex ContentsTitle { get; }

    /// <summary>El título que se escribe va entero sobre un color, que ya lleva su párrafo.</summary>
    private bool _isBar = true;

    private bool _breaks;
    private bool _isTop;

    /// <summary>La última tabla, para saber si la siguiente página la continúa.</summary>
    private TablePiece? _table;

    /// <summary>Lo que quedó en blanco al final de la página anterior a la que se lee.</summary>
    private double _spare;

    /// <summary>Lo que cada fila de la última tabla leída mide de más que su texto.</summary>
    private readonly List<double> _loose = [];
    private bool _isCaption;

    /// <summary>Los puntos que quedan libres en la página debajo de la pieza que se añade, si es la última.</summary>
    private double? _room;

    /// <summary>Guarda los bytes de una figura en el documento.</summary>
    private string ResourceOf(Figure figure)
    {
        (_resources, var id) = _resources.Add(new Resource(figure.ContentType, figure.Bytes), figure.ContentType switch { "image/jpeg" => "jpg", "image/png" => "png", _ => "pdf" });
        return id;
    }

    private void Close()
    {
        _open = null;
        _list = 0;
        _levels.Clear();
    }

    private void Add(Piece piece)
    {
        _beside = piece.Beside;
        switch (piece)
        {
            case FigurePiece { Figure: var figure, IsFormula: var isFormula }:
                if (isFormula)
                {
                    Close();
                }

                var id = ResourceOf(figure);
                var fit = Math.Min(1, _textWidth / (figure.Box.Width * _scale)) * _scale;

                // Una fórmula con su número al margen no está centrada: el recorte llega hasta el borde del texto.
                var (start, end) = ((figure.Box.Left * _scale) - _textLeft, _textLeft + _textWidth - (figure.Box.Right * _scale));
                var isNumbered = isFormula && Math.Abs(end) < 5 && start > 10;

                // Una figura va centrada, salvo la que está claramente a un lado.
                var isAside = !isFormula && _kind == DocumentKind.Article && piece.Lane is null && piece.Column == 0 && fit == _scale && Math.Abs(start - end) > _textWidth * 0.06;
                var isRight = isNumbered || (isAside && start > end);
                Put(new Paragraph(null, [new Image(id, Length.FromPoints(figure.Box.Width * fit), Length.FromPoints(figure.Box.Height * fit))])
                {
                    Alignment = isRight ? ParagraphAlignment.Right : isAside ? ParagraphAlignment.Left : ParagraphAlignment.Center,
                    Format = ParagraphFormat.None with { LineSpacing = 1, LeftIndent = isAside && !isRight ? Indent(start) : null, RightIndent = isRight ? Indent(end) : null }, // El interlineado también estira el renglón de una imagen.
                });
                break;
            case EquationPiece equation:
                Close();
                Put(new Paragraph(null, [new Equation(equation.Latex, Display: true) { Numbers = equation.Number is { } own ? [new EquationNumber(own) { Automatic = false }] : [] }])
                {
                    Alignment = ParagraphAlignment.Center,

                    // Con un mínimo se compone sin aire alrededor, como en Word, y lo que sigue queda en los dos en el mismo sitio.
                    Format = ParagraphFormat.None with { MinimumLineHeight = Math.Floor(HeightOf(equation) * 20) / 20 },
                });
                break;
            case RulePiece { Rule: var rule }:
                // Una raya entre párrafos: el borde de uno vacío, con las sangrías que la dejan en su sitio.
                Close();
                var left = _textLeft;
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
            case ListingPiece listing:
                Close();
                PutListing(listing);
                break;
            case BoxPiece box:
                Close();
                Part();
                Put(BoxOf(box));
                break;
            case TablePiece table:
                var read = TableOf(table);
                var heading = Math.Max(1, read.Rows.TakeWhile(r => r.RepeatHeader).Count());
                var (last, isFirst) = (_table, _isTop && _blocks.Count > 0 && _blocks[^1] is Table);

                // Solo sigue en la página siguiente, no en otra de la suya.
                last = last is not null && last.Box.Bottom < table.Box.Top && last.Ends is not null ? last with { Cut = default, Ends = null } : last;
                _table = table;
                var isCut = last is { Ends.Last: var cutRow } && cutRow == table.Ends?.First; // Una fila empieza en una página y acaba en esta.
                var isTold = last is { Cut.After: true } ? table.Cut.Before || isCut : table.Cut.Before && isCut; // El archivo dice que es la misma.
                if (isFirst && _blocks[^1] is Table before && before.Grid.Length == read.Grid.Length
                    && ((isTold ? table.Heading is not null : before.Rows.Take(heading).Select(r => r.PlainText).SequenceEqual(read.Rows.Take(heading).Select(r => r.PlainText))) is var repeats && repeats || isTold || Follows(last, table)))
                {
                    // El aire de la tabla es el de su primera página; si aquí se ve otro, lo llevan sus celdas.
                    read = read.Margins == before.Margins ? read : read with { Rows = [.. read.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Margins = read.Margins })] })] };

                    // La misma tabla, que sigue en otra página. Si allí no se repite el encabezado, no es de los que se repiten.
                    // Las del encabezado las dice la primera: aquí las repetidas se leen como una sola.
                    var titles = isTold ? Math.Max(1, before.Rows.TakeWhile(r => r.RepeatHeader).Count()) : heading;
                    var (above, below) = (before.Rows, repeats ? read.Rows.Skip(heading).ToImmutableArray() : read.Rows);
                    if (isTold && isCut && above.Length > 0 && below.Length > 0 && above[^1].Cells.Length == below[0].Cells.Length)
                    {
                        (above, below) = (above.SetItem(above.Length - 1, Join(above[^1], below[0])), below.RemoveAt(0));
                    }

                    ImmutableArray<TableRow> all = repeats
                        ? [.. above.Take(titles).Select(r => r with { RepeatHeader = true }), .. above.Skip(titles), .. below]
                        : [.. above.Concat(below).Select(r => r with { RepeatHeader = false })];

                    // Una fila de varios renglones que pasó entera habiendo sitio para los primeros: las de esta tabla no se parten.
                    var isWhole = before.Rows[^1].KeepTogether || (_spare > _size * _pitch * 2 && !(isTold && isCut) && table.Rows[repeats && table.Rows.Count > heading ? heading : 0].Max(c => c.Count) > 2);
                    _blocks[^1] = before with { Rows = isWhole ? [.. all.Select(r => r with { KeepTogether = true })] : all };

                    // Lo que venga detrás se mide desde donde acaba en esta página.
                    _places[^1] = _places[^1] with { End = table.Box.Bottom };
                    (_next, _pageTop, _breaks) = (default, null, false);
                    break;
                }

                if (_blocks.Count > 0 && _blocks[^1] is Paragraph { StyleId: null } title && _isCaption)
                {
                    _blocks[^1] = title with { Format = title.Format with { KeepWithNext = true } };
                }

                Part();
                Put(read);
                _places[^1] = _places[^1] with { Loose = [.. _loose] };
                break;
            case TextPiece text when !(_blocks.Count > 0 && _blocks[^1] is Table && Continued.IsMatch(text.Text)):
                Add(text);
                break;
        }

        static double? Indent(double points) => Math.Abs(points) < 2 ? null : Math.Round(points);
    }

    /// <summary>Una fila partida entre dos páginas: lo de cada celda en la segunda sigue lo de la primera.</summary>
    private static TableRow Join(TableRow above, TableRow below) => above with
    {
        MinHeight = default,
        Cells = [.. above.Cells.Zip(below.Cells, (a, b) => b.PlainText.Length == 0 && b.Blocks.All(o => o is Paragraph { Inlines.Length: 0 }) ? a
            : a.Blocks is [.., Paragraph last] && b.Blocks is [Paragraph next, ..]
                ? a with { Blocks = [.. a.Blocks.SkipLast(1), last with { Inlines = last.Inlines.Length == 0 ? next.Inlines : [.. last.Inlines, new TextRun(" ", last.Inlines[^1] is TextRun end ? end.Format : default), .. next.Inlines], Breaks = null }, .. b.Blocks.Skip(1)] }
                : a with { Blocks = [.. a.Blocks, .. b.Blocks] })],
    };

    /// <summary>¿Sigue una tabla a la de la página anterior? Tiene sus rayas verticales en los mismos sitios.</summary>
    private static bool Follows(TablePiece? before, TablePiece table) => before is { Spans.Count: > 0 } && table.Spans.Count > 0
        && before.Columns.Zip(table.Columns).All(c => Math.Abs(c.First.Left - c.Second.Left) < 2 && Math.Abs(c.First.Right - c.Second.Right) < 2);

    /// <summary>El aviso de una tabla que sigue en otra página.</summary>
    [GeneratedRegex(@"^\(?(Contin[uú]a|Viene de|Continued|Continues)\b.{0,40}$", RegexOptions.IgnoreCase)]
    private static partial Regex Continued { get; }

    private Paragraph EntryOf(ContentsPiece entry)
    {
        // El número va aparte de su título, con una tabulación donde este empieza.
        var at = entry.Words.Count > 1 && SectionNumber.IsMatch(entry.Words[0].Text) && entry.Words[1].Left - entry.Words[0].Right > entry.Row.Size * 0.5 ? 1 : 0;
        var title = Inlines([new Row(entry.Words.Skip(at))]).Inlines;
        var last = (TextRun)title[^1];
        var tabs = ImmutableArray.CreateBuilder<TabStop>();
        if (at > 0)
        {
            title = [.. Inlines([new Row(entry.Words.Take(1))]).Inlines, last with { Text = "\t", Wrapper = null }, .. title];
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
            _heading = TitleOf(text);

            // Todo él sobre un color es una barra; solo su número, una etiqueta.
            _isBar = text.Rows.TrueForAll(r => r.Words.All(w => w.Letters.All(l => l.Back is not null)));
            var heading = Inlines(text.Rows, plain: true);
            if (isPresentation)
            {
                Put(new Paragraph(Slides.BlockTitleStyle, heading.Inlines));
                return;
            }

            // El hueco entre el número y el título, si es mayor que un espacio, es una tabulación.
            var format = ParagraphFormat.None;
            if (words.Count > 1 && SectionNumber.IsMatch(words[0].Bare) && words[1].Left - words[0].Right > text.Size * 0.6 && !text.IsCentered)
            {
                heading = Inlines([new Row(words.Skip(1)), .. text.Rows.Skip(1)], plain: true).After([.. Inlines([new Row(words.Take(1))], plain: true).Inlines, new TextRun("\t")]);
                var at = Tenths(words[1].Left - text.Left);

                // Los renglones que siguen empiezan bajo el texto del primero, no bajo el número.
                format = text.Rows.Count > 1 && Math.Abs(text.Rows[1].Left - words[1].Left) < 2
                    ? format with { LeftIndent = at, FirstLineIndent = Tenths(words[0].Left - words[1].Left), Tabs = [new TabStop(at)] }
                    : format with { Tabs = [new TabStop(at)] };
            }

            // Un título que cierra su página se queda en ella, aunque lo que sigue esté en la otra.
            var isCentered = _headings.GetValueOrDefault(_titles[text])?.Alignment == ParagraphAlignment.Center;
            // El que no empieza en el margen, como el que va al lado de un logotipo, lleva su sangría.
            if (format.LeftIndent is null && !text.IsCentered && !text.IsRight && text.Rows.Min(r => r.Left) - text.Left is > 4 and var aside)
            {
                format = format with { LeftIndent = Tenths(aside) };
            }

            Put(text, new Paragraph(_titles[text], heading.Inlines) { Alignment = text.IsCentered == isCentered || _kind != DocumentKind.Article ? null : isCentered ? ParagraphAlignment.Left : ParagraphAlignment.Center, Unlisted = ContentsTitle.IsMatch(text.Text), Format = format with { LineSpacing = SpacingOf(text), KeepWithNext = _room is null ? null : false, RightIndent = text.IsCentered || text.IsRight ? null : Slack(text) }, Breaks = BreaksOf(heading, text) });
            return;
        }

        if (text.IsCaption)
        {
            // No interrumpe el párrafo que venía de la página anterior.
            var caption = Inlines(text.Rows);
            Put(text, new Paragraph(null, caption.Inlines) { Alignment = text.IsCentered ? ParagraphAlignment.Center : null, Format = ParagraphFormat.None with { LineSpacing = SpacingOf(text) }, Breaks = BreaksOf(caption, text) });
            return;
        }

        if (text.Marker is { } marker && ItemOf(marker, text) is { } item)
        {
            var first = text.Rows[0];
            var words = Inlines([new Row(first.Words.Skip(1)), .. text.Rows.Skip(1)]);
            Put(text, new Paragraph(null, words.Inlines) { List = item, Alignment = AlignmentOf(text), Format = ParagraphFormat.None with { LineSpacing = SpacingOf(text) }, Breaks = BreaksOf(words, text) });
            (_open, _openAt) = (text, _blocks.Count - 1);
            return;
        }

        // Un párrafo cortado por el final de la columna o de la página sigue en lo primero de la siguiente.
        if (_open is { } open && text.Gap < 0 && text.Beside.Count == 0 && !_panels.ContainsKey(text) && _blocks[_openAt] is Paragraph previous && Math.Abs(open.Size - text.Size) < 0.6 && open.Rows.Count > 0
            && open.Right - open.Rows[^1].Right < open.Size * 4 && open.Text[^1] is not ('.' or ':' or '!' or '?') && (char.IsLower(text.Text[0]) || open.Text[^1] is '-' or ','))
        {
            var rest = Inlines(text.Rows);
            var whole = Append(new Written(previous.Inlines, previous.Breaks?.Ends ?? []), rest with { Ends = BreaksOf(rest, text)?.Ends ?? [] });
            // Las palabras se parten en los dos trozos o en ninguno.
            var keeps = previous.Format.SuppressHyphenation == true && !text.Rows.SkipLast(1).Any(EndsInHyphen) ? true : (bool?)null;
            _blocks[_openAt] = previous with { Inlines = whole.Inlines, Format = previous.Format with { SuppressHyphenation = keeps }, Breaks = whole.Ends.IsEmpty ? null : new LineBreaks(_textWidth, whole.Ends) };

            _leavesWidows |= open.Rows.Count == 1 || text.Rows.Count == 1;

            // Lo que venga detrás se mide desde aquí, y ya no es lo primero de la página.
            _places[^1] = _places[^1] with { End = Extent(text).Bottom };
            (_open, _next, _pageTop, _breaks) = (text, default, null, false);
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
        var body = Inlines(text.Rows);

        // Una etiqueta, como «[1]» o «2.1.», se separa con una tabulación hasta donde empieza su texto.
        TabStop? stop = null;
        if (isPlain && text.Rows[0].Words is [{ Text: var label } tag, var start, ..])
        {
            var row = text.Rows[0];
            var hangs = ReferenceLabel.IsMatch(label) && (text.Rows.Count == 1 || Math.Abs(text.Rows[1].Left - start.Left) < 1.5);
            var others = row.Words.Skip(1).Zip(row.Words.Skip(2), (a, b) => b.Left - a.Right).DefaultIfEmpty(_space * row.Size).Max();
            if (hangs || (NumberLabel.IsMatch(label) && start.Left - tag.Right > Math.Max(others * 1.5, row.Size * 0.6)))
            {
                body = Inlines([new Row(row.Words.Skip(1)), .. text.Rows.Skip(1)]).After([.. Inlines([new Row(row.Words.Take(1))]).Inlines, new TextRun("\t")]);
                stop = new TabStop(Tenths(start.Left - text.Left));
                (left, indent, stop) = hangs ? (start.Left - text.Left, row.Left - start.Left, null) : (left, indent, stop);
            }
        }

        Put(text, new Paragraph(null, body.Inlines)
        {
            Alignment = text.IsCentered ? ParagraphAlignment.Center : text.IsRight ? ParagraphAlignment.Right : AlignmentOf(text),
            Breaks = BreaksOf(body, text),
            Format = ParagraphFormat.None with
            {
                FirstLineIndent = indent != 0 ? Tenths(indent) : null,
                LeftIndent = left > 0 ? Tenths(left) : null,
                RightIndent = right > 4 ? Tenths(right) : isPlain && !_panels.ContainsKey(text) ? Slack(text) : null,
                LineSpacing = SpacingOf(text),
                SuppressHyphenation = KeepsWords(text) ? true : null,
                Tabs = stop is { } tab ? [tab] : [],
            },
        });
        (_open, _openAt) = (text, _blocks.Count - 1);
    }

    /// <summary>
    /// Lo que sale del margen derecho un texto sin justificar para que su renglón más largo quepa: el que lo llena, o se pasa un
    /// poco, saltaría al siguiente en Word,
    /// que solo guarda medios puntos y anchos enteros en tanto por ciento, y mide cada letra una pizca más ancha. <c>null</c> si le sobra sitio.
    /// </summary>
    /// <param name="beyond">Lo que ese renglón pasa del margen; negativo si no llega.</param>
    /// <param name="width">El ancho del texto.</param>
    /// <param name="lines">Sus renglones.</param>
    private double? Slack(double beyond, double width, int lines)
    {
        var room = width * (lines == 1 ? 0.02 : 0.01); // Con varios renglones, más holgura subiría palabras del siguiente.
        return beyond > -room && beyond < 12 ? -Tenths(beyond + room) : null;
    }

    /// <summary>La holgura de un texto que va a todo el ancho; una columna más estrecha aquí se ensancha, y no la necesita.</summary>
    private double? Slack(TextPiece text)
    {
        if (Math.Abs(text.Edge - text.Left - _textWidth) > 3)
        {
            return null;
        }

        var isJustified = text.IsJustified || _isJustified;
        if (text.Rows.Count == 1 || !text.Rows.TrueForAll(r => r.Block is null))
        {
            return isJustified && text.Rows.Count > 1 ? null : Slack(text.Rows.Max(r => r.Right + Grown(r)) - text.Edge, text.Edge - text.Left, text.Rows.Count);
        }

        var own = Widening(text, isJustified, usual: isJustified ? 0 : (text.Edge - text.Left) * 0.01);
        return Math.Abs(own) > 0.05 ? -Tenths(own) : null;
    }

    /// <summary>Una medida del PDF en el documento, a la décima de punto.</summary>
    private double Tenths(double points) => Math.Round(points * _scale, 1);

    /// <summary>El interlineado de un texto si no es el de su estilo.</summary>
    private double? SpacingOf(TextPiece text) => _kind == DocumentKind.Article ? Measure(text.Rows, TitleOf(text)).Spacing : null;

    /// <summary>La alineación de un texto que no va centrado ni a la derecha, si no es la normal.</summary>
    private ParagraphAlignment? AlignmentOf(TextPiece text) =>
        !_isJustified ? text.IsJustified ? ParagraphAlignment.Justify : null
        : text.Rows.Count > 2 && text.Rows.SkipLast(1).Count(r => text.Right - r.Right < 2) * 2 < text.Rows.Count - 1 ? ParagraphAlignment.Left : null;

    [GeneratedRegex(@"^\[[\w+.]{1,12}\]$")]
    private static partial Regex ReferenceLabel { get; }

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3})*[.)]?$")]
    private static partial Regex NumberLabel { get; }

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
        return new Paragraph(null, [new TextRun("\t"), .. Inlines([new Row(equation)]).Inlines, new TextRun("\t"), .. Inlines([new Row([number])]).Inlines])
        {
            Format = ParagraphFormat.None with { Tabs = [new TabStop(Math.Round(middle * _scale, 1), TabAlignment.Center), new TabStop(Math.Round((text.Edge - text.Left) * _scale, 1), TabAlignment.Right)] },
        };
    }

    /// <summary>El nivel de un elemento según su sangría; <c>null</c> si su número no sigue a ninguno: entonces es texto.</summary>
    private ListItem? ItemOf(Marker marker, TextPiece text)
    {
        var left = text.Rows[0].Left;
        var level = _list == 0 ? 0 : marker.Level is { } told ? Math.Min(told, _levels.Count) : _levels.FindIndex(l => Math.Abs(l.Left - left) < text.Size * 0.6);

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
            if (!marker.IsDeclared)
            {
                return null;
            }

            changes = isKnown;
            (_list, level) = level == 0 ? (0, 0) : (_list, level);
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
            var own = marker.Number > 0 ? new ListLevel(marker.Format, TextOf(marker, level), Math.Max(marker.Number, 1)) : definition.Level(level)!;
            var step = 22 * Math.Min(_scale * _size / 11, 1.2);
            var words = text.Rows[0].Words;
            own = _kind == DocumentKind.Article && (text.Column == 0 || text.Lane is not null)
                ? own with { LeftIndent = Tenths(words[1].Left - text.Left), FirstLineIndent = Tenths(words[0].Left - words[1].Left) }
                : own with { LeftIndent = step * (level + 1), FirstLineIndent = -step * 0.7 };
            _lists[_list] = definition with { Levels = definition.Levels.SetItem(level, own) };
        }

        _levels.RemoveRange(Math.Min(level, _levels.Count), Math.Max(0, _levels.Count - level));
        _levels.Add((left, marker.Number));
        return new ListItem(_list, level);

        ListLevel Look(int at) => _lists[_list].Level(at)!;
        static string TextOf(Marker marker, int level) => marker.Pattern.Replace("#", "%" + (char)('1' + level), StringComparison.Ordinal);
    }

    /// <summary>
    /// Separa los renglones de una celda donde el hueco es mayor que un renglón, como en las filas con celdas combinadas: con un
    /// solo interlineado para todos, el hueco se repetiría en cada uno y también debajo del último. Y donde uno acaba habiendo sitio
    /// para la primera palabra del siguiente, que entonces es otro párrafo.
    /// </summary>
    /// <param name="width">El ancho de la celda sin su aire.</param>
    private List<List<Row>> Apart(List<Row> cell, double width)
    {
        var parts = new List<List<Row>> { new() { cell[0] } };
        bool EndsShort(Row above, Row row) => !EndsInHyphen(above) && width - (above.Right - above.Left) > row.Words[0].Right - row.Words[0].Left + (_space * row.Size) + (row.Size * 0.3);

        // En una lista de datos, uno por renglón, también acaba donde hay punto y el siguiente empieza en mayúscula.
        var isList = cell.Zip(cell.Skip(1)).Count(p => EndsShort(p.First, p.Second)) > 2;
        foreach (var (above, row) in cell.Zip(cell.Skip(1)))
        {
            var isNext = isList && above.Text[^1] is ('.' or ';' or ':') && width - (above.Right - above.Left) > row.Size * 2 && char.IsUpper(row.Text[0]);
            if (row.Baseline - above.Baseline > _pitch * Math.Max(above.Size, row.Size) * 1.5 || EndsShort(above, row) || isNext)
            {
                parts.Add([]);
            }

            parts[^1].Add(row);
        }

        return parts;
    }

    /// <summary>El aire a los lados del texto de una celda de Word, entre los dos.</summary>
    private const double CellAir = 10.8;

    private Table TableOf(TablePiece table)
    {
        // Con rayas, las columnas llegan de borde a borde; sin ellas, el hueco entre dos se reparte.
        var isRuled = table.Lines.Count > 0;

        // El encabezado es la primera fila, o las que ocupe si alguna de sus celdas baja más.
        var heading = Enumerable.Range(0, table.Columns.Count).Max(c => table.SpanOf(0, c).Rows);
        heading = table.Heading ?? (isRuled && table.Rows.Count > Math.Max(2, heading) && heading <= 3 && table.Lines[heading] is not null ? heading : 0);
        var edges = new List<double> { table.Columns[0].Left - (isRuled ? 0 : 6) };
        edges.AddRange(table.Columns.Zip(table.Columns.Skip(1), (a, b) => (a.Right + b.Left) / 2));
        edges.Add(table.Columns[^1].Right + (isRuled ? 0 : 6));
        var bands = isRuled ? [] : table.Fills.Where(f => f.Box.Left < table.Columns[0].Left + 1 && f.Box.Right > table.Columns[^1].Right - 1).Select(f => f.Box).ToList();
        if (bands.Count > 0)
        {
            (edges[0], edges[^1]) = (bands.Min(b => b.Left), bands.Max(b => b.Right)); // El color de una fila llega a sus bordes.
        }

        // Cada columna mide lo que en el original: el aire de sus celdas y dónde empieza su texto lo dicen.
        var isExact = _kind == DocumentKind.Article;
        var isSameFont = IsTeX(_font);
        var air = CellAir / 2;
        if (isExact)
        {
            // Entre rayas verticales, el de la celda más llena: el texto de la primera columna puede ir centrado.
            var gaps = table.Sides.Count == 0 ? table.Rows.SelectMany(r => r[0]).Select(r => r.Left - edges[0])
                : table.Rows.SelectMany((r, at) => r.SelectMany((cell, c) => cell.Select(row => Math.Min(row.Left - edges[c], edges[c + table.SpanOf(at, c).Columns] - row.Right)))).Where(g => g > 0).ToList();

            // El más corriente de los que van pegados a un lado: lo centrado no dice nada.
            var usual = table.Sides.Count == 0 ? null : table.Rows.SelectMany((r, at) => r.SelectMany((cell, c) => cell.Select(row => (Left: row.Left - edges[c], Right: edges[c + table.SpanOf(at, c).Columns] - row.Right))))
                .Where(g => Math.Abs(g.Left - g.Right) > 1).Select(g => Math.Min(g.Left, g.Right)).Where(g => g is > 0 and < 12).GroupBy(g => Math.Round(g * 2) / 2).MaxBy(g => g.Count());
            air = isRuled ? Math.Clamp(gaps.DefaultIfEmpty(air).Min(), 0, table.Sides.Count == 0 ? 12 : CellAir / 2) : air;

            // Salvo que casi todas tengan más: entonces a esa se le deja entrar en él.
            air = isRuled && usual is not null && usual.Count() > Math.Max(3, gaps.Count() * 0.2) ? Math.Max(usual.Average(), air) : air;
            air = Math.Round(air, 1);
            Place(edges, air);
        }

        if (isRuled && !(isExact && isSameFont))
        {
            Widen(table, edges, isExact ? air * 2 : 13);
        }

        if (isExact && isRuled)
        {
            // Una palabra que en el original cabía justa se partiría: el aire cede lo poco que le falta.
            var most = Enumerable.Range(0, table.Columns.Count).SelectMany(c => table.CellsOf(c).SelectMany(r => r).SelectMany(r => r.Words)
                .Select(w => (edges[c + 1] - edges[c] - ((w.Right - w.Left) * 1.02)) / 2)).DefaultIfEmpty(air).Min();
            air = most < air && most > air * 0.8 ? Math.Floor(most * 10) / 10 : air;
        }

        // La que se sale de los márgenes en el original, sin salirse del papel, se queda como está.
        var isBeyond = isExact && isRuled && table.Lane is null && edges[^1] - edges[0] > _textWidth && edges[0] > 4 && edges[^1] < _page.Width.Points - 4;
        var fit = isBeyond ? 1 : Math.Min(1, (_textWidth + 12) / ((edges[^1] - edges[0]) * _scale)) * _scale;
        var spare = isRuled ? 0 : Math.Min(4, Math.Max(0, _textWidth - ((edges[^1] - edges[0]) * fit)) / (edges.Count - 1));

        // Centrada en la página, salvo que esté claramente a la izquierda. En dos columnas no se sabe, y va centrada.
        var (before, after) = (edges[0] - (_textLeft / _scale), ((_textLeft + _textWidth) / _scale) - edges[^1]);
        var isCentered = !isBeyond && ((table.Column > 0 && table.Lane is null) || (isExact ? Math.Abs(after - before) < 2 : before > 40 || after - before < 40));

        // Las mismas rayas en todas las celdas son las de la tabla; si no, cada celda lleva las suyas.
        var isGrid = isRuled && table.Lines.All(l => l is not null) && table.Lines.Select(l => (l!.Value.Width, l.Value.Color)).Distinct().Count() == 1
            && table.Across.Select(l => (l.Width, l.Color)).Distinct().Count() <= 1 && edges.TrueForAll(e => table.Sides.Any(s => IsAt(s, e)))
            && Enumerable.Range(0, table.Rows.Count).All(r => Enumerable.Range(0, table.Columns.Count).All(c => table.SpanOf(r, c) is not { Rows: > 0 } span || IsClosed(r, c, span)));
        var line = isGrid ? BorderOf(table.Lines[0]) : null;
        var tops = table.Rows.Select((row, i) => isRuled && table.Lines[i] is { } rule ? rule.Box.Top : row.Where(c => c.Count > 0).Select(c => Measure(c).Top).DefaultIfEmpty(table.Box.Top).Min()).ToList();
                for (var r = 0; r < tops.Count && bands.Count > 0; r++)
        {
            // Una fila con fondo empieza donde él, y la de debajo donde acaba.
            var lowest = table.Rows[r].SelectMany(c => c).Select(c => c.Baseline).DefaultIfEmpty(tops[r]).Min();
            tops[r] = bands.Where(b => b.Top <= tops[r] + 1 && b.Bottom > lowest).Select(b => b.Top)
                .Concat(bands.Where(b => b.Bottom <= tops[r] + 1 && b.Bottom > tops[r] - _size && r > 0).Select(b => b.Bottom)).DefaultIfEmpty(tops[r]).Max();
        }

        var isShort = isRuled && table.Box.Height < (_page.Height.Points * 0.3); // No se parte entre dos páginas.

        // Una tabla de LaTeX no suele partir palabras con guion: aquí tampoco, si no lo hace en ninguna celda.
        var isWhole = !table.Rows.SelectMany(r => r).Any(c => Inlines(c).Ends is { IsDefault: false } ends && ends.Any(e => e.IsDivided));
        var rows = new List<TableRow>();
        _loose.Clear();
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var baseline = table.Rows[r].Where((_, c) => table.SpanOf(r, c).Rows == 1).SelectMany(c => c).Select(c => c.Baseline).DefaultIfEmpty(tops[r] + _size).Min();
            var rule = isRuled ? table.Lines[r] : null;
            // Dónde acaba la fila, sin las rayas, que miden aparte.
            double EndOf(int row) => (row + 1 < tops.Count ? tops[row + 1] : table.Box.Bottom) - (rule?.Width ?? 0) - (isRuled && row == tops.Count - 1 ? table.Lines[^1]?.Width ?? 0 : 0);
            var next = EndOf(r);
            var cells = new List<TableCell>();
            // Una celda vacía mide lo que un renglón con su letra: la de su fila.
            var mark = isExact && table.Rows[r].SelectMany(c => c).Concat(table.Rows.SelectMany(x => x).SelectMany(c => c)).FirstOrDefault() is { } near
                && FormatOf(near.Words[0].Main, near, plain: false) is var look ? new RunFormat(Font: look.Font, Size: look.Size) : default;
            var filled = 0d; // Lo que ocupa el texto de la celda más llena.
            for (var (c, wide) = (0, 1); c < table.Columns.Count; c += wide)
            {
                // Bajo una celda combinada va otra vacía, que la continúa.
                var from = table.OwnerOf(r, c);
                var span = table.SpanOf(from.Row, from.Column);
                wide = span.Columns;
                var isOver = from.Row + span.Rows == table.Rows.Count;
                var (cell, left, right) = (table.Rows[r][c], edges[c], edges[c + wide]);
                var alignment = r < heading ? HeadingOf(r, c) : wide > 1 ? AlignmentIn(cell, c, wide) : OwnAlignment(cell, out var shown) ? shown : AlignmentOf(c);
                var fill = table.Fills.LastOrDefault(f => f.Box.Width > (right - left) * 0.9 && f.Box.Contains((left + right) / 2, baseline - (_size * 0.3))).Color;
                var parts = isExact && cell.Count > 0 ? Apart(cell, right - left - (air * 2)) : [cell];
                if (isExact && r >= heading && parts.Exists(IsStretched) && parts.TrueForAll(p => p.Count < 2 || IsStretched(p)))
                {
                    alignment = _isJustified ? null : ParagraphAlignment.Justify;
                }

                // Justificado: menos el último, sus renglones llegan al borde, y a alguno se le estiraron los espacios.
                bool IsStretched(List<Row> part) => part.Count > 1 && part.SkipLast(1).All(l => Math.Abs(right - air - l.Right) < 1.5)
                    && part.SkipLast(1).Any(l => l.Words.Zip(l.Words.Skip(1)).Any(w => w.Second.Left - w.First.Right > _space * l.Size * 1.15));
                var above = rule is { } over && cell.Count > 0 ? Measure(parts[0]).Top - over.Box.Bottom : bands.Count > 0 && cell.Count > 0 ? Math.Max(0, Measure(parts[0]).Top - tops[r]) : 0;

                // A media altura de su fila, si le sobra lo mismo por debajo que por encima.
                var under = isRuled && cell.Count > 0 && Measure(parts[^1]) is var foot ? EndOf(from.Row + span.Rows - 1) + (rule?.Width ?? 0) - foot.Bottom : 0;
                var isMiddle = isExact && span.Rows == 1 && above > _size * 0.3 && Math.Abs(above - under) < _size * 0.3;
                above = isMiddle ? 0 : above;

                // El texto que en el original entra en el aire de su celda, aquí también.
                var inside = right - left - (air * 2);
                var isWider = isRuled && cell.Count > 0 && cell.Max(l => l.Right + Grown(l) - l.Left) > inside * 0.98;
                var beyond = isExact && (isSameFont || isWider) && cell.Count > 0 && alignment is null or ParagraphAlignment.Left ? cell.Max(l => l.Right + Grown(l)) - (right - air) : double.NegativeInfinity;
                // Centrado o a la derecha, la holgura va también a la izquierda.
                var isShifted = isExact && (isSameFont || isWider) && cell.Count > 0 && alignment is ParagraphAlignment.Center or ParagraphAlignment.Right;
                var spill = isShifted ? Slack(cell.Max(l => l.Right + Grown(l) - l.Left) - inside, inside, 1) : null;
                var bottom = 0d; // Dónde acaba lo anterior de la celda.

                // El hueco de encima no pasa del que dejan sus renglones. Si ni así caben, por décimas, se juntan una pizca: la fila
                // crecería, y unas décimas en cada una acaban en otra página.
                var (heights, room) = (0d, double.PositiveInfinity);
                if (cell.Count > 0 && (rule is not null || (isExact && isRuled)))
                {
                    var measured = parts.ConvertAll(p => Measure(p));
                    heights = measured.Sum(m => m.Height);
                    room = EndOf(from.Row + span.Rows - 1) - tops[r];
                }

                var squeeze = heights > room + 0.05 && heights < room * 1.04 ? room / heights : 1;
                var spareRoom = Math.Max(0, room - heights - (parts.Count > 1 ? parts.Zip(parts.Skip(1), (a, b) => Math.Max(0, Measure(b).Top - Measure(a).Top - Measure(a).Height)).Sum() : 0));
                var texts = ImmutableArray.CreateBuilder<Block>();
                foreach (var lines in parts)
                {
                    var (isFirst, isLast) = (texts.Count == 0, ReferenceEquals(lines, parts[^1]));
                    var part = lines.Count > 0 ? Measure(lines) : default;

                    // Lo que el último pase del alto de la fila se quita del hueco: unas décimas en cada una acabarían en otra página.
                    var excess = isLast ? Math.Max(0, part.Top + part.Height - (EndOf(from.Row + span.Rows - 1) + (rule?.Width ?? 0))) : 0;
                    var words = Inlines(lines, back: fill);
                    texts.Add(new Paragraph(null, words.Inlines)
                    {
                        Mark = cell.Count == 0 ? mark : default,
                        Alignment = alignment,
                        Breaks = isExact && cell.Count > 0 ? new LineBreaks(((right - left) * fit) + (spare * wide) - (air * 2), isLast && isOver ? WithRoom(words.Ends) : words.Ends) : null,
                        Format = ParagraphFormat.None with
                        {
                            SpaceBefore = !isFirst ? Tenths(Math.Max(0, part.Top - bottom - excess)) : above > 0.1 ? Tenths(span.Rows > 1 ? Math.Max(0, above - excess) : Math.Clamp(isRuled ? Math.Min(above, spareRoom) : above, 0, 20)) : null,
                            SpaceAfter = isMiddle ? 0 : isLast && isRuled && isOver && cell.Count > 0 ? Tenths(Math.Clamp(table.Box.Bottom - (table.Lines[^1]?.Width ?? 0) - part.Bottom, 0, 12)) : 0,
                            KeepWithNext = r < heading || (isShort && r < table.Rows.Count - 1) ? true : null,
                            LineSpacing = squeeze < 1 ? Multiple((part.Spacing ?? _spacing) * squeeze) : part.Spacing,
                            SuppressHyphenation = isWhole && cell.Count > 0 ? true : null,
                            LeftIndent = alignment is ParagraphAlignment.Center ? spill / 2 : spill,
                            RightIndent = alignment is ParagraphAlignment.Center ? spill / 2 : Slack(beyond, right - left - (air * 2), lines.Count),
                        },
                    });
                    bottom = part.Top + part.Height;
                }

                filled = Math.Max(filled, texts.Cast<Paragraph>().Zip(parts, (p, lines) => (p.Format.SpaceBefore ?? 0) + (p.Format.SpaceAfter ?? 0) + (lines.Count > 0 ? Measure(lines).Height : 0)).Sum());
                var own = isGrid ? default : new BorderSet(BorderOf(Over(r, c, wide)), isRuled && r == table.Rows.Count - 1 ? BorderOf(Over(r + 1, c, wide)) : null, SideOf(table.Columns[c].Left), SideOf(table.Columns[c + wide - 1].Right));
                cells.Add(new TableCell(texts.ToImmutable(), wide, span.Rows == 1 ? VerticalMerge.None : from.Row == r ? VerticalMerge.Restart : VerticalMerge.Continue, own) { Shading = fill, VerticalAlignment = isMiddle ? CellAlignment.Center : CellAlignment.Top });
            }

            // De una celda de varios renglones solo se cuenta uno: con otra letra puede necesitar menos.
            next -= isExact ? 0 : table.Rows[r].Where((_, c) => table.SpanOf(r, c).Rows == 1).Select(c => c.Count < 2 ? 0 : c[^1].Baseline - c[0].Baseline).DefaultIfEmpty(0).Max();
            // Lo que mide de más que su texto; de una con celdas combinadas no se sabe.
            var isMerged = Enumerable.Range(0, table.Columns.Count).Any(c => table.SpanOf(table.OwnerOf(r, c).Row, table.OwnerOf(r, c).Column).Rows > 1);
            _loose.Add(isMerged ? 0 : Math.Max(0, next - tops[r] - filled));
            rows.Add(new TableRow([.. cells])
            {
                MinHeight = Length.FromPoints(Tenths(Math.Clamp(next - tops[r], 0, 300))),
                RepeatHeader = r < heading,
            });

            Border? SideOf(double x)
            {
                var side = table.Sides.FirstOrDefault(s => IsAt(s, x) && s.Box.Top < baseline && s.Box.Bottom > baseline - 4);
                return side.Color is null ? null : BorderOf(side);
            }
        }

        return new Table(null, [.. edges.Zip(edges.Skip(1), (a, b) => Length.FromPoints(((b - a) * fit) + spare))], new BorderSet(line, line, line, line, line, line), [.. rows])
        {
            FitsText = !isBeyond,
            Alignment = isCentered ? ParagraphAlignment.Center : ParagraphAlignment.Left,
            Indent = isCentered ? default : Length.FromPoints(Math.Max(isBeyond ? before : isExact ? -air - 1 : 0, before) * _scale),
            Margins = isExact ? new CellMargins(Left: Length.FromPoints(air), Right: Length.FromPoints(air)) : default,
        };

        // La raya de encima de una celda, que puede no llegar a las demás de su fila.
        Rule? Over(int row, int column, int wide) => !isRuled || table.Lines[row] is not { } line ? null : table.Across.Count == 0 ? line
            : table.Across.Where(a => Math.Abs(a.Box.Top - line.Box.Top) < 4 && Math.Min(a.Box.Right, table.Columns[column + wide - 1].Right) - Math.Max(a.Box.Left, table.Columns[column].Left) > (table.Columns[column + wide - 1].Right - table.Columns[column].Left) / 2)
                .Select(a => (Rule?)a).FirstOrDefault();

        bool IsClosed(int row, int column, Span span) => Over(row, column, span.Columns) is not null && Over(row + span.Rows, column, span.Columns) is not null
            && IsBeside(table.Columns[column].Left, row, span) && IsBeside(table.Columns[column + span.Columns - 1].Right, row, span);

        bool IsBeside(double x, int row, Span span) => table.Sides.Any(s => IsAt(s, x) && s.Box.Top < table.Lines[row]!.Value.Box.Bottom + 4 && s.Box.Bottom > table.Lines[row + span.Rows]!.Value.Box.Top - 4);

        // La raya que hay entre dos columnas no se ve: va a la izquierda del texto de la segunda o, si este va a la derecha, a la
        // derecha del de la primera.
        void Place(List<double> edges, double air)
        {
            for (var c = 1; c < table.Columns.Count; c++)
            {
                if (table.Sides.Any(s => IsAt(s, edges[c])))
                {
                    continue;
                }

                var (own, before) = (AlignmentOf(c), AlignmentOf(c - 1));
                var left = table.Rows.SelectMany(r => r[c]).Select(r => r.Left).DefaultIfEmpty(edges[c]).Min() - air;
                var right = table.Rows.SelectMany(r => r[c - 1]).Select(r => r.Right).DefaultIfEmpty(edges[c]).Max() + air;
                edges[c] = own is null or ParagraphAlignment.Left ? left : before == ParagraphAlignment.Right ? right : edges[c];
            }
        }

        static bool IsAt(Rule side, double x) => Math.Abs(((side.Box.Left + side.Box.Right) / 2) - x) < 4;
        static Border? BorderOf(Rule? rule) => rule is { } drawn ? new Border(BorderStyle.Solid, drawn.Width, drawn.Color == "000000" ? null : drawn.Color) : null;

        // El texto que casi toca el borde de su columna no cabría con el aire de una celda: se le hace sitio con el de las
        // columnas de varios renglones.
        static void Widen(TablePiece table, List<double> edges, double air)
        {
            edges[0] = Math.Min(edges[0], table.Rows.SelectMany(r => r[0]).Select(r => r.Left - (air / 2)).DefaultIfEmpty(edges[0]).Min());
            edges[^1] = Math.Max(edges[^1], table.Rows.SelectMany(r => r[^1]).Select(r => r.Right + (air / 2)).DefaultIfEmpty(edges[^1]).Max());
            var widths = edges.Zip(edges.Skip(1), (a, b) => b - a).ToList();
            var needs = widths.Select((w, c) => table.CellsOf(c).All(r => r.Count < 2) ? table.CellsOf(c).SelectMany(r => r).Select(r => ((r.Right - r.Left) * 1.06) + air).DefaultIfEmpty(0).Max() - w : 0).ToList();
            var lack = needs.Where(n => n > 0).Sum();
            var wide = widths.Where((w, c) => table.CellsOf(c).Any(r => r.Count > 1)).Sum();
            // Las que ceden sitio no pueden quedarse sin el de su palabra más larga.
            bool Breaks(double width, int column) => table.CellsOf(column).Any(r => r.Count > 1)
                && table.CellsOf(column).SelectMany(r => r).SelectMany(r => r.Words).Any(w => ((w.Right - w.Left) * 1.06) + air > width * (1 - (lack / wide)));
            if (lack <= 0 || lack > wide * 0.25 || widths.Where(Breaks).Any())
            {
                return;
            }

            for (var c = 0; c < widths.Count; c++)
            {
                edges[c + 1] = edges[c] + widths[c] + Math.Max(0, needs[c]) - (table.CellsOf(c).Any(r => r.Count > 1) ? lack * widths[c] / wide : 0);
            }
        }

        bool IsMiddle(Row row, int column, int wide = 1) => row.Left - edges[column] > air + 3 && Math.Abs(row.Left - edges[column] - (edges[column + wide] - row.Right)) < 3;

        // Un rótulo va como su columna, salvo que esté en medio y ella no.
        ParagraphAlignment? HeadingOf(int row, int column) => table.SpanOf(row, column).Columns is > 1 and var wide ? AlignmentIn(table.Rows[row][column], column, wide)
            : table.Rows[row][column] is { Count: > 0 } cell && cell.TrueForAll(r => IsMiddle(r, column)) ? ParagraphAlignment.Center : AlignmentOf(column);

        // Una celda de varias columnas no comparte bordes con otras: lo dice su sitio entre las rayas.
        ParagraphAlignment? AlignmentIn(List<Row> cell, int column, int wide) =>
            cell.Count > 0 && cell.TrueForAll(r => IsMiddle(r, column, wide)) ? ParagraphAlignment.Center
            : cell.Count > 0 && cell.TrueForAll(r => edges[column + wide] - r.Right < air + 3 && r.Left - edges[column] > air + 3) ? ParagraphAlignment.Right
            : _isJustified ? ParagraphAlignment.Left : null;

        // Los renglones de una celda dicen su alineación si comparten un solo borde o el centro.
        bool OwnAlignment(List<Row> cell, out ParagraphAlignment? own)
        {
            double Spread(Func<Row, double> side) => cell.Max(side) - cell.Min(side);
            own = null;
            if (!isExact || cell.Count < 2)
            {
                return false;
            }

            var (same, apart) = (0.7, 3);
            var (left, right, middle) = (Spread(r => r.Left), Spread(r => r.Right), Spread(r => (r.Left + r.Right) / 2));
            own = left < same ? _isJustified ? ParagraphAlignment.Left : null : right < same ? ParagraphAlignment.Right : ParagraphAlignment.Center;
            return (left < same && right > apart) || (left > apart && (right < same || middle < same));
        }

        // Las celdas de una columna comparten el borde izquierdo, el derecho o el centro.
        ParagraphAlignment? AlignmentOf(int column)
        {
            var cells = table.CellsOf(column, heading).SelectMany(r => r).ToList(); // El rótulo puede ir de otra manera.
            double Spread(Func<Row, double> side) => cells.Count < 2 ? 0 : cells.Max(side) - cells.Min(side);
            var (left, right, middle) = (Spread(r => r.Left), Spread(r => r.Right), Spread(r => (r.Left + r.Right) / 2));
            var isFilled = _isJustified && table.CellsOf(column).Where(c => c.Count > 2).ToList() is { Count: > 0 } full && full.TrueForAll(c => c.SkipLast(1).Max(r => r.Right) - c.SkipLast(1).Min(r => r.Right) < 2);
            if (isRuled && !isFilled && Math.Max(left, right) < 1 && cells.Count > 0 && IsMiddle(cells[0], column))
            {
                return ParagraphAlignment.Center; // Todas miden lo mismo: lo dice su sitio entre las rayas.
            }

            // Y si acaban donde acaba su rótulo pero no empiezan donde él, van a la derecha.
            if (!isFilled && Math.Max(left, right) < 1 && heading > 0 && cells.Count > 1 && table.SpanOf(heading - 1, column).Columns == 1 && table.Rows[heading - 1][column] is [var title]
                && Math.Abs(title.Right - cells[0].Right) < 1 && Math.Abs(title.Left - cells[0].Left) > 3)
            {
                return ParagraphAlignment.Right;
            }

            return left <= Math.Min(right, middle) + 1 || isFilled ? !_isJustified || isFilled ? null : ParagraphAlignment.Left : right <= middle + 1 ? ParagraphAlignment.Right : ParagraphAlignment.Center;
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

    /// <summary>Lo que se abren las letras de un renglón de código; si son todas sueltas, lo mismo que en el anterior.</summary>
    private (double Pitch, double Width)? SpreadOf(Row row) => row.Words.Any(w => w.Letters.Count > 1) ? _spread = Row.Spread([row]) : _spread;

    /// <summary>
    /// Las palabras del renglón con sus fórmulas reunidas. En un título o en una nota se quedan como texto: la fórmula saldría con la
    /// letra y el tamaño del párrafo, que no son los suyos.
    /// </summary>
    private IReadOnlyList<Word> Gathered(Row row, bool plain) =>
        plain || _kind != DocumentKind.Article || Math.Abs(row.Size - _size) > _size * 0.03 ? row.Words
        : _gathered.TryGetValue(row, out var known) ? known : _gathered[row] = InlineFormulas.Gather(row);

    /// <summary>Lo ya reunido: un renglón se mide muchas veces antes de escribirse.</summary>
    private readonly Dictionary<Row, IReadOnlyList<Word>> _gathered = new(ReferenceEqualityComparer.Instance);

    /// <param name="plain">Sin el tamaño, la negrita ni el color, que ya da el estilo.</param>
    /// <param name="back">El fondo del párrafo o de la celda: el de una letra que tenga otro es un resaltado.</param>
    private Written Inlines(IEnumerable<Row> rows, bool plain = false, string? back = null)
    {
        var written = new Written([], []);
        var isAlone = _kind == DocumentKind.Article && rows.Take(2).Count() == 1;
        foreach (var row in rows)
        {
            var line = ImmutableArray.CreateBuilder<Inline>();
            var text = new StringBuilder();
            (RunFormat Format, string? Link, bool IsPlain) current = default;
            Word? previous = null;
            var spread = row.IsFixed && !_font.Monospaced ? SpreadOf(row) : null;
            void Flush()
            {
                if (text.Length > 0)
                {
                    line.Add(new TextRun(text.ToString(), current.Format) { Wrapper = current.Link is { } link ? new Wrapper(Wrapper.Link) { Target = link, IsPlain = current.IsPlain } : null });
                    text.Clear();
                }
            }

            foreach (var word in Gathered(row, plain))
            {
                var space = previous is not null;
                if (previous is not null && spread is { } open)
                {
                    var (end, start) = (previous.Letters[^1].Glyph, word.Letters[0].Glyph);
                    var apart = ((start.Left + start.Right - end.Left - end.Right) / 2 / open.Pitch) - 1;
                    var skipped = apart is > 0.15 and < 1 ? 1 : (int)Math.Clamp(Math.Round(apart), 0, 80); // Fuera de su casilla es un espacio encogido.
                    text.Append(' ', Math.Max(0, skipped - 1));
                    space = skipped > 0;
                }
                else if (previous is not null && row.IsFixed && !_font.Monospaced)
                {
                    // En un renglón de código los huecos son espacios de los de su letra: se guardan todos.
                    var wide = previous.Letters[^1].Glyph is var end ? end.Right - end.Left : 0;
                    text.Append(' ', (int)Math.Clamp(Math.Round((word.Left - previous.Right) / Math.Max(wide, 1)) - 1, 0, 80));
                }

                else if (previous is not null && _kind == DocumentKind.Article && word.Left - previous.Right is var thin && thin < (_space * row.Size) - 0.4
                    && (IsMath(previous.Letters[^1].Glyph) || IsMath(word.Letters[0].Glyph)) && text.Length > 0)
                {
                    // El hueco de una fórmula es más estrecho que un espacio.
                    Flush();
                    line.Add(new TextRun(" ", current.Format with { Script = ScriptPosition.Normal, LetterSpacing = Math.Round((thin - (_space * row.Size)) * _scale, 1) }));
                    space = false;
                }
                else if (previous is not null && isAlone && (word.Left - previous.Right) / row.Size is > 0.75 and < 4 and var gap)
                {
                    text.Append(' ', (int)Math.Round(gap / _space) - 1); // Un hueco puesto a mano: con un solo espacio, lo que sigue se correría.
                }

                foreach (var (at, letter) in word.Letters.Index())
                {
                    if (letter.Latex is { } latex)
                    {
                        text.Append(space && text.Length + line.Count > 0 ? " " : string.Empty);
                        Flush();
                        line.Add(new Equation(latex) { Color = letter.Glyph.Color == _color ? null : letter.Glyph.Color });
                        space = false;
                        continue;
                    }

                    // TeX escribe el grado con el círculo pequeño de las matemáticas, subido.
                    var glyph = letter.Glyph;
                    if (glyph.Text is "◦" or "∘" && glyph.Size < row.Size * 0.85 && row.Baseline - glyph.Baseline > row.Size * 0.08)
                    {
                        var beside = at + 1 < word.Letters.Count ? word.Letters[at + 1].Glyph : at > 0 ? word.Letters[at - 1].Glyph : glyph with { Font = _font };
                        glyph = glyph with { Text = "°", Size = row.Size, Baseline = row.Baseline, Font = beside.Font };
                    }

                    var own = FormatOf(glyph, row, plain);
                    var next = (own with { Highlight = (plain && _isBar) || letter.Back == back ? null : letter.Back, LetterSpacing = spread is { } wide ? Math.Round((wide.Pitch - wide.Width) * _scale * 20) / 20 : own.LetterSpacing }, letter.Link, letter.Link is not null && !letter.IsUnderlined);
                    if (next != current)
                    {
                        // El espacio de una letra de ancho fijo es más ancho: va con la que sigue.
                        if (space && text.Length > 0 && (!IsFixed(current.Format.Font) || IsFixed(next.Item1.Font)) && current.Format.Script == ScriptPosition.Normal && !current.Format.Underline)
                        {
                            text.Append(' ');
                            space = false;
                        }

                        Flush();
                        current = next;
                    }

                    text.Append(space ? " " : string.Empty).Append(glyph.Text).Append(letter.IsOverlined ? "\u0304" : string.Empty);
                    space = false;
                }

                previous = word;
            }

            Flush();
            written = Append(written, line.ToImmutable());
        }

        return written;
    }

    /// <summary>¿Es de una fórmula? TeX toma el «+» y el «=» de la letra del texto.</summary>
    private static bool IsMath(PdfGlyph glyph) => ParagraphReader.MathFont.IsMatch(glyph.Font.Name) || (glyph.Text is "+" or "=" && IsTeX(glyph.Font));

    private RunFormat FormatOf(PdfGlyph glyph, Row row, bool plain)
    {
        var offset = row.Baseline - glyph.Baseline;
        var script = glyph.Size < row.Size * 0.85 && Math.Abs(offset) > row.Size * 0.08 ? offset > 0 ? ScriptPosition.Superscript : ScriptPosition.Subscript : ScriptPosition.Normal;

        var family = _fonts.Family(glyph.Font);
        var isTeX = IsTeX(glyph.Font) && _kind == DocumentKind.Article;

        // Los símbolos de una fórmula solo están en una letra de matemáticas.
        var isMath = !char.IsLetterOrDigit(glyph.Text[0]) && ParagraphReader.MathFont.IsMatch(glyph.Font.Name) && TeXFonts.Of(glyph.Font) is null;
        var isSymbol = !plain && isMath && glyph.Text[0] > 0x7F && !(IsTeX(_font) && TeXFonts.Signs.Contains(glyph.Text[0]));
        var isFixed = glyph.Font.Monospaced && !_font.Monospaced;
        var isOther = !plain && IsOther(glyph.Font);
        return new RunFormat(
            Bold: !plain && glyph.Font.Bold,
            Italic: !plain && !isMath && (char.IsLetter(glyph.Text[0]) || !ParagraphReader.MathFont.IsMatch(glyph.Font.Name)) && (TeXFonts.Of(glyph.Font)?.Italic ?? glyph.Font.Italic),
            Font: isSymbol ? "Cambria Math" : isFixed ? isTeX && script == ScriptPosition.Normal ? family : _monospaced : isOther ? family : null,
            Size: !plain && script == ScriptPosition.Normal && Math.Abs(glyph.Size - _size) > (isTeX ? _size * 0.015 : _kind == DocumentKind.Article ? 0.35 : _size * Tolerance) ? Points(glyph.Size, glyph.Font) : null,
            Color: glyph.Color != (!plain ? _color : _heading is null ? glyph.Color : _heading.Color ?? "000000") ? glyph.Color : null,
            Script: script)
        {
            Off = plain && _heading is { Bold: true } && !glyph.Font.Bold ? RunToggles.Bold : RunToggles.None,
            LetterScale = !plain && !isSymbol && !isFixed && _fonts.Scale(glyph.Font) is var scale && scale != _fonts.Scale(_font) ? scale ?? 1 : null,
        };

        // Otra letra que la del texto, como la de un pie, o la que TeX dibuja aparte para otro tamaño. Las de una fórmula y las de un
        // índice no cuentan.
        bool IsOther(PdfFont font) => IsTeX(_font) && TeXFonts.Of(font) is not null ? script == ScriptPosition.Normal && family != _family : family != _family && !font.Monospaced && FontMatcher.IsNamed(font) && !ParagraphReader.MathFont.IsMatch(font.Name);
    }

    private static bool IsFixed(string? family) => family is "Consolas" or "Courier New" || family?.StartsWith("LM Mono", StringComparison.Ordinal) == true;
}
