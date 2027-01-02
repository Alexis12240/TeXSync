using System.Collections.Immutable;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Formats.Pdf;

/// <summary>
/// Dónde cae cada cosa: se calcula lo que medirá cada bloque al componerlo y se le pide justo el espacio que lo deja a la altura
/// que tiene en el PDF.
/// </summary>
internal sealed partial class DocumentBuilder
{
    /// <summary>Cuánto puede separarse un bloque de su sitio, en puntos, antes de darle un espacio propio.</summary>
    private const double Drift = 0.35;

    /// <summary>Lo que se sabe del sitio de un bloque.</summary>
    /// <param name="Top">La altura a la que empieza en su página, en puntos; <c>null</c> si no se sabe (empieza columna).</param>
    /// <param name="Height">Lo que medirá.</param>
    /// <param name="PageTop">Dónde empieza el texto de su página, si es lo primero de ella; <c>null</c> si no lo es.</param>
    private readonly record struct Place(double? Top, double Height, double? PageTop)
    {
        /// <summary>Dónde acabará si sigue en otra página.</summary>
        public double? End { get; init; }

        /// <summary>Lo que cada fila mide de más que su texto, si es una tabla.</summary>
        public ImmutableArray<double> Loose { get; init; } = [];

        /// <summary>Es lo primero de dos columnas que empiezan debajo de otro texto.</summary>
        public bool OpensColumns { get; init; }
    }

    private readonly List<Place> _places = [];

    /// <summary>El sitio del próximo bloque.</summary>
    private (double? Top, double Height) _next;

    /// <summary>Dónde empieza el texto de la página que se está leyendo, o el de su segunda columna, hasta que se pone su primer bloque.</summary>
    private double? _pageTop;

    /// <summary>Dónde empiezan las dos columnas que se están leyendo.</summary>
    private double _columnTop;

    /// <summary>El próximo bloque es lo primero de dos columnas.</summary>
    private bool _opensColumns;

    /// <summary>
    /// Prepara el sitio de una pieza. La segunda columna empieza a la altura de la primera, como una página más; de lo que viene tras
    /// las dos, o en una columna que no es de las del documento, no se sabe cuánto lo separa de lo anterior.
    /// </summary>
    private void Aim(Piece piece, Piece? previous)
    {
        double? top = _kind == DocumentKind.Article ? Extent(piece).Top : null;
        if (previous is null)
        {
            _columnTop = _page.Margins.Top.Points;
        }
        else if (piece.Column != previous.Column)
        {
            if (piece.Lane is { IsSecond: true } && previous.Lane is { IsSecond: false })
            {
                _pageTop = _columnTop;
            }
            else if (piece.Lane is { IsSecond: false } && previous.Lane is null && top is { } own)
            {
                (_columnTop, _opensColumns) = (own, true);
            }
            else
            {
                top = null;
            }
        }

        _next = (top, HeightOf(piece));
    }

    // ---------------------------------------------------------------- Lo que mide un renglón

    /// <summary>Interlineado como lo guarda Word: en 240 partes de un renglón sencillo.</summary>
    private static double Multiple(double value) => Math.Round(Math.Clamp(value, 0.5, 3) * 240) / 240;

    /// <summary>Lo que sube y baja de la línea base un renglón sencillo con estas letras.</summary>
    private (double Above, double Below) Natural(Row row, ParagraphStyle? title)
    {
        // Un renglón se mide muchas veces, y siempre mide lo mismo una vez decidida la letra del documento.
        if (title is not null || _points == 0)
        {
            return Reach(row, title);
        }

        return _reaches.TryGetValue(row, out var known) ? known : _reaches[row] = Reach(row, null);
    }

    private readonly Dictionary<Row, (double Above, double Below)> _reaches = new(ReferenceEqualityComparer.Instance);

    private (double Above, double Below) Reach(Row row, ParagraphStyle? title)
    {
        var (above, below) = (0.0, 0.0);
        // Una fórmula mide lo que la letra del párrafo, no lo que la fuente de la que salió.
        foreach (var letter in Gathered(row, title is not null).SelectMany(w => w.Letters).Where(l => l.Latex is null).Select(l => l.Glyph).DistinctBy(g => (g.Font, Math.Round(g.Size, 1), Math.Round(g.Baseline - row.Baseline))))
        {
            var format = FormatOf(letter, row, plain: title is not null);
            var (up, down) = _fonts.MetricsOf(format.Font ?? title?.FontFamily ?? _family, format.Bold || title?.Bold == true || (title is null && _font.Bold));
            var size = format.Size ?? title?.FontSize ?? _points;
            (above, below) = (Math.Max(above, up * size), Math.Max(below, down * size));
        }

        return above > 0 ? (above, below) : (_fonts.MetricsOf(_family, _font.Bold).Above * _points, _fonts.MetricsOf(_family, _font.Bold).Below * _points);
    }

    /// <summary>
    /// Lo que un renglón ocupa por encima de su línea base y por debajo con ese interlineado: si es más junto que el sencillo se
    /// quita de arriba, y si es más suelto se añade abajo, como en Word.
    /// </summary>
    private static (double Above, double Below) Spaced((double Above, double Below) natural, double spacing)
    {
        var height = (natural.Above + natural.Below) * spacing;
        return spacing < 1 ? (height - natural.Below, natural.Below) : (natural.Above, height - natural.Above);
    }

    /// <summary>Los renglones del texto con el que empieza la página que se lee.</summary>
    private List<Row>? _first;

    /// <summary>Lo que mide un texto y su interlineado, si no es el de su estilo.</summary>
    private (double Top, double Bottom, double Height, double? Spacing) Measure(List<Row> rows, ParagraphStyle? title = null)
    {
        var style = title?.LineSpacing ?? _spacing;
        var natural = rows.Select(r => Natural(r, title)).ToList();
        double? own = null;
        if (rows.Count > 1)
        {
            // El interlineado de sus renglones, si con el del estilo el último quedaría en otro sitio.
            var single = natural.Skip(1).Average(n => n.Above + n.Below);
            var spacing = Multiple((rows[^1].Baseline - rows[0].Baseline) / (rows.Count - 1) / single);
            own = Math.Abs(spacing - style) * single * (rows.Count - 1) > Drift ? spacing : null;
        }
        else if (ReferenceEquals(rows, _first) && rows[0].Baseline - Spaced(natural[0], style).Above < _page.Margins.Top.Points - Drift)
        {
            // Lo primero de una página, con letra mayor: TeX pone su línea base donde la del texto normal y deja que asome arriba.
            own = Multiple((rows[0].Baseline - _page.Margins.Top.Points + natural[0].Below) / (natural[0].Above + natural[0].Below));
        }

        var used = own ?? style;
        var spaced = natural.Select(n => Spaced(n, used)).ToList();
        return (rows[0].Baseline - spaced[0].Above, rows[^1].Baseline + Math.Min(spaced[^1].Below, natural[^1].Below), spaced.Sum(s => s.Above + s.Below), own);
    }

    /// <summary>De dónde a dónde llega un renglón en la página, con el interlineado normal.</summary>
    private double TopOf(Row row) => row.Block is null ? row.Baseline - Spaced(Natural(row, null), _spacing).Above : row.Top;

    private double BottomOf(Row row) => row.Block is null ? row.Baseline + Natural(row, null).Below : row.Baseline;

    private ParagraphStyle? TitleOf(TextPiece text) => _titles.TryGetValue(text, out var id) ? _headings.GetValueOrDefault(id) : null;

    /// <summary>De dónde a dónde llega una pieza.</summary>
    private (double Top, double Bottom) Extent(Piece piece)
    {
        switch (piece)
        {
            case TextPiece text:
                var (top, bottom, _, _) = Measure(text.Rows, TitleOf(text));
                return (top, bottom);
            case ContentsPiece { Row: var row }:
                return (TopOf(row), BottomOf(row));
            case TablePiece { Lines.Count: 0, Box: var body, Rows: [var cells, ..] } when cells.Any(c => c.Count > 0):
                return (Math.Min(cells.Where(c => c.Count > 0).Min(c => Measure(c).Top), body.Top), body.Bottom); // Sin rayas empieza donde su texto.
            case TablePiece { Lines: [null, ..], Sides.Count: 0, Box: var open, Rows: [var upper, ..] } when upper.Any(c => c.Count > 0):
                return (upper.Where(c => c.Count > 0).Min(c => Measure(c).Top), open.Bottom); // Ni la que no tiene raya encima.
            case TablePiece { Box: var box }:
                return (box.Top, box.Bottom);
            case ListingPiece { Lines: var lines, Panel: null }:
                return (TopOf(lines[0].Row), BottomOf(lines[^1].Row));
            case ListingPiece { Panel.Box: var frame }:
                return (frame.Top, frame.Bottom);
            case BoxPiece { Panel.Box: var frame }:
                return (frame.Top, frame.Bottom);
            case RulePiece { Rule.Box: var line }:
                return (line.Top - 2, line.Bottom);
            case EquationPiece { Box: var formula, Latex: var latex }:
                // Aquí no mide justo lo que en TeX: se deja en el mismo centro.
                var half = (_fonts.FormulaHeight(latex) * _points / _scale ?? formula.Height) / 2;
                var center = (formula.Top + formula.Bottom) / 2;
                return (center - half, center + half);
            case FigurePiece { Figure.Box: var picture }:
                return (picture.Top, picture.Bottom);
            default:
                return default;
        }
    }

    /// <summary>Lo que medirá una pieza en el documento.</summary>
    private double HeightOf(Piece piece) => piece switch
    {
        TextPiece text => Measure(text.Rows, TitleOf(text)).Height,
        ContentsPiece { Row: var row } => Spaced(Natural(row, null), _spacing) is var (above, below) ? above + below : 0,

        FigurePiece { Figure.Box: var picture } => picture.Height * Math.Min(1, _textWidth / picture.Width),
        _ => Extent(piece).Bottom - Extent(piece).Top,
    };

    // ---------------------------------------------------------------- Márgenes

    /// <summary>
    /// El valor más repetido, con tres décimas de margen: los renglones de un texto empiezan, acaban y bajan siempre hasta el mismo
    /// sitio. <c>null</c> si ninguno se repite lo bastante.
    /// </summary>
    private static double? Common(List<double> values, double share)
    {
        const double same = 0.3;
        var best = values.Select(v => (Value: v, Count: values.Count(o => Math.Abs(o - v) <= same))).OrderByDescending(v => v.Count).FirstOrDefault();
        return best.Count >= Math.Max(2, values.Count * share) ? values.Where(o => Math.Abs(o - best.Value) <= same).Order().ElementAt(best.Count / 2) : null;
    }

    /// <summary>El margen más estrecho de los que se repiten: una parte del documento puede llevarlos más anchos que otra.</summary>
    private static double? Narrowest(List<double> values)
    {
        const double same = 0.3;
        var usual = values.Where(v => values.Count(o => Math.Abs(o - v) <= same) >= Math.Max(2, values.Count * 0.15)).ToList();
        return usual.Count == 0 ? null : usual.Where(v => v - usual.Min() <= same).Order().ToList() is var group ? group[group.Count / 2] : null;
    }

    // ---------------------------------------------------------------- Espacios

    /// <summary>Las figuras que tiene al lado la pieza que se añade.</summary>
    private IReadOnlyList<Figure> _beside = [];

    /// <summary>Una figura anclada al párrafo que se pone, en su sitio y con el texto alrededor.</summary>
    private Image Floating(Figure figure)
    {
        var place = new FloatingPlacement(
            AnchorFrame.Column, Length.FromPoints(Tenths(figure.Box.Left) - _textLeft), PositionAlignment.None,
            AnchorFrame.Paragraph, Length.FromPoints(Tenths(figure.Box.Top - (_next.Top ?? figure.Box.Top))), PositionAlignment.None, TextWrap.Square)
        {
            Distance = new WrapMargins(Length.FromPoints(4), default, Length.FromPoints(4), default),
        };
        return new Image(ResourceOf(figure), Length.FromPoints(figure.Box.Width * _scale), Length.FromPoints(figure.Box.Height * _scale), place);
    }

    /// <summary>Pone un bloque y anota su sitio; si toca, empieza página.</summary>
    private void Put(Block block)
    {
        if (_beside.Count > 0)
        {
            var figures = _beside;
            _beside = [];
            if (block is Paragraph beside)
            {
                block = beside with { Inlines = [.. beside.Inlines, .. figures.Select(Floating)] };
            }
            else
            {
                // Una tabla no las lleva: van en un párrafo mínimo delante de ella.
                var (top, height) = _next;
                _next = (top - 1, 1);
                Put(new Paragraph(null, [.. figures.Select(Floating)]) { Format = ParagraphFormat.None with { ExactLineHeight = 1, SpaceAfter = 0 } });
                _next = (top, height);
            }
        }

        if (_breaks)
        {
            _breaks = false;
            if (block is Paragraph paragraph)
            {
                block = paragraph with { Format = paragraph.Format with { PageBreakBefore = true } };
            }
            else
            {
                // Una tabla no lleva el salto: va en un párrafo vacío delante de ella.
                _blocks.Add(new Paragraph(null, []) { Format = ParagraphFormat.None with { PageBreakBefore = true, ExactLineHeight = 1, SpaceBefore = 0, SpaceAfter = 0 } });
                _places.Add(new Place(_pageTop, 1, _pageTop));
                _pageTop = null;
            }
        }

        _blocks.Add(block);
        _places.Add(new Place(_next.Top, _next.Height, _pageTop) { OpensColumns = _opensColumns });
        (_next, _pageTop, _opensColumns) = (default, null, false);
    }

    /// <summary>
    /// Separa una tabla de la que tiene justo encima: Word toma dos seguidas por una sola y repetiría en cada página el encabezado de
    /// la primera.
    /// </summary>
    private void Part()
    {
        if (_blocks.Count > 0 && _blocks[^1] is Table)
        {
            Separate();
        }
    }

    /// <summary>Un párrafo vacío y mínimo, para que no se junten dos bloques.</summary>
    private void Separate()
    {
        _blocks.Add(new Paragraph(null, []) { Format = ParagraphFormat.None with { ExactLineHeight = 1, SpaceAfter = 0 } });
        _places.Add(new Place(_places[^1].End ?? (_places[^1].Top + _places[^1].Height), 1, null));
    }

    /// <summary>
    /// Acorta el mayor espacio de una página que en el PDF llega más abajo que las demás, como muchas portadas: si no, sus últimos
    /// renglones pasarían solos a la siguiente.
    /// </summary>
    private void Tighten(int from, double excess)
    {
        double Gap(int i) => i > from && _places[i].Top is { } top && _places[i - 1] is { Top: { } last, Height: var height } ? top - last - height : i == from && _places[i] is { Top: { } first, PageTop: { } page } ? first - page : 0;
        var at = Enumerable.Range(from, _blocks.Count - from).DefaultIfEmpty(-1).MaxBy(i => i < 0 ? 0 : Gap(i));
        if (at < 0 || Gap(at) <= excess * 2)
        {
            return;
        }

        for (var i = at; i < _places.Count; i++)
        {
            _places[i] = _places[i] with { Top = _places[i].Top - excess };
        }
    }

    /// <summary>Quita a las filas de una tabla lo que les sobra hasta bajar en total <paramref name="late"/>, y devuelve lo que se quitó.</summary>
    private double TightenRows(int at, double late)
    {
        var (table, left) = ((Table)_blocks[at], late);
        var rows = table.Rows.ToBuilder();
        for (var r = 0; r < Math.Min(rows.Count, _places[at].Loose.Length) && left > 0.05; r++)
        {
            var less = Math.Floor(Math.Min(_places[at].Loose[r], left) * 20) / 20;
            rows[r] = less > 0 && rows[r].MinHeight is { } height ? rows[r] with { MinHeight = height - Length.FromPoints(less) } : rows[r];
            left -= less;
        }

        _blocks[at] = table with { Rows = rows.ToImmutable() };
        return late - left;
    }

    /// <summary>
    /// Lleva a los estilos el espacio más corriente entre párrafos y alrededor de cada clase de título, y deja como formato propio
    /// solo el que hace falta para que nada se aparte de su sitio. Devuelve el estilo normal con el suyo.
    /// </summary>
    private ParagraphStyle Space(ParagraphStyle normal)
    {
        static bool IsText(Block block) => block is Paragraph { StyleId: null, List: null, Field: null, Inlines: [TextRun, ..] };
        // Word baja una fórmula que va sola tanto como su espacio anterior pasa del posterior del párrafo de arriba, sin apartar lo
        // de abajo: quedaría encima. Por eso el sitio de una fórmula va detrás del párrafo de arriba.
        static bool IsFormula(Block block) => block is Paragraph { Inlines: [Equation { Display: true }] };
        static double Middle(IEnumerable<double> values, double none) => values.Order().ToList() is { Count: > 0 } sorted ? sorted[sorted.Count / 2] : none;
        static double Twips(double points) => Math.Round(Math.Clamp(points, 0, 700) * 20) / 20;
        double After(int i) => _blocks[i] is Paragraph p ? p.Format.SpaceAfter ?? (p.StyleId is { } id ? _headings[id].SpaceAfter : normal.SpaceAfter) : 0;
        double? Gap(int i) => _places[i] is { PageTop: null, Top: { } top } && _places[i - 1] is { Top: { } last, Height: var height, End: var end } ? top - (end ?? (last + height)) : null;

        // Lo más corriente, a los estilos.
        var pairs = Enumerable.Range(1, Math.Max(0, _blocks.Count - 1)).Where(i => Gap(i) is not null).ToList();
        normal = normal with { SpaceAfter = Math.Round(Math.Clamp(Middle(pairs.Where(i => IsText(_blocks[i - 1]) && IsText(_blocks[i])).Select(i => Gap(i)!.Value), 6), 0, 18), 1) };
        foreach (var (id, style) in _headings.ToList())
        {
            double Usual(IEnumerable<int> at, double none) => Math.Round(Math.Clamp(Middle(at.Select(i => Gap(i)!.Value), none), 0, 60), 1);
            _headings[id] = style with
            {
                SpaceAfter = Usual(pairs.Where(i => _blocks[i - 1] is Paragraph { StyleId: { } own } && own == id), 6),
                SpaceBefore = Usual(pairs.Where(i => _blocks[i] is Paragraph { StyleId: { } own } && own == id && IsText(_blocks[i - 1])), 12 + normal.SpaceAfter),
            };
        }

        // De arriba abajo, dónde queda cada bloque y cuánto le falta para estar en su sitio.
        double? cursor = null;
        for (var i = 0; i < _blocks.Count; i++)
        {
            var place = _places[i];
            var opens = i == 0 || _blocks[i] is Paragraph { Format.PageBreakBefore: true } || _sections.Exists(s => s.End == i - 1);
            if (place.PageTop is { } page)
            {
                cursor = page;
                if (!opens)
                {
                    // Arriba de una página no se deja espacio. El que le falte va detrás, salvo que sea el título de una tabla, que va con ella.
                    cursor = place.End ?? ((_blocks[i] is Paragraph { Format.KeepWithNext: true } ? place.Top ?? page : page) + place.Height);
                    continue;
                }
            }

            var before = i == 0 || place.PageTop is not null ? 0 : After(i - 1);
            var own = _blocks[i] is Paragraph { StyleId: { } style } ? _headings[style].SpaceBefore : 0;
            var usual = Math.Max(before, own);
            var gap = place.Top is { } top && cursor is { } at ? top - at : usual;
            if (place.OpensColumns && _blocks[i - 1] is Paragraph over && _blocks[i] is Paragraph or Table)
            {
                // Todo el espacio va encima de las columnas: el que llevara la primera no bajaría la segunda.
                gap = Twips(gap);
                _blocks[i - 1] = over with { Format = over.Format with { SpaceAfter = gap } };
                _blocks[i] = _blocks[i] is Paragraph { StyleId: not null } first ? first with { Format = first.Format with { SpaceBefore = 0 } } : _blocks[i];
            }
            else if (Math.Abs(gap - usual) <= Drift)
            {
                gap = usual;
            }
            else if (_blocks[i] is Paragraph { Inlines: [], Format.Borders: not null } && place.PageTop is null && i > 0 && _blocks[i - 1] is Paragraph { StyleId: null } text)
            {
                // Una raya: Word la acorta si el espacio que lleva encima toca una figura de al lado. Detrás del texto, no.
                gap = Twips(gap);
                _blocks[i - 1] = text with { Format = text.Format with { SpaceAfter = gap } };
            }
            else if (_blocks[i] is Paragraph paragraph && (gap >= before || own > 0) && !(IsFormula(paragraph) && place.PageTop is null && i > 0 && _blocks[i - 1] is Paragraph))
            {
                gap = Twips(gap);
                _blocks[i] = paragraph with { Format = paragraph.Format with { SpaceBefore = gap } };
                if (gap < before && _blocks[i - 1] is Paragraph above)
                {
                    _blocks[i - 1] = above with { Format = above.Format with { SpaceAfter = gap } };
                }
            }
            else if (i > 0 && place.PageTop is null && _blocks[i - 1] is Paragraph previous)
            {
                gap = Twips(gap);
                _blocks[i - 1] = previous with { Format = previous.Format with { SpaceAfter = gap } };
            }
            else
            {
                gap = usual;
            }

            // Word mide el sitio de una figura anclada desde antes del espacio anterior de su párrafo.
            if (_blocks[i] is Paragraph { Format.PageBreakBefore: not true } anchor && gap - Math.Min(place.PageTop is null && i > 0 ? After(i - 1) : 0, gap) is > 0 and var lead)
            {
                _blocks[i] = anchor with { Inlines = [.. anchor.Inlines.Select(n => n is Image { Floating: { VerticalFrame: AnchorFrame.Paragraph, OffsetY: { } offset } floating } figure
                    ? figure with { Floating = floating with { OffsetY = offset + Length.FromPoints(lead) } } : n)] };
            }

            // Una tabla que quedaría baja, como la que sigue a otra, recupera su sitio con filas menos holgadas: si no, la última
            // de una página llena pasaría a la siguiente.
            var late = place.Top is { } wanted && cursor is { } reached ? reached + gap - wanted : 0;
            var recovered = late > Drift && _blocks[i] is Table ? TightenRows(i, late) : 0;
            cursor = place.End ?? ((cursor ?? place.Top) + gap + place.Height - recovered);
            cursor = place.Top is null ? null : cursor;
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
                || (format.SpaceBefore ?? (paragraph.StyleId is { } id ? _headings[id].SpaceBefore : 0)) is not (> 0.5 and var space))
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

    // ---------------------------------------------------------------- Renglones

    /// <summary>Fija los renglones de cada párrafo con el estilo que le quedó: su ancho sin las sangrías y la huella de su texto.</summary>
    private static Block Seal(Block block, StyleSheet styles) => block switch
    {
        Paragraph { Breaks: { } breaks } paragraph when styles.Resolve(paragraph) is var style =>
            paragraph with { Breaks = (breaks with { Width = Math.Round(breaks.Width - style.LeftIndent - style.RightIndent, 2) }).Sealed(paragraph, style) },
        Table table => table with { Rows = [.. table.Rows.Select(r => r with { Cells = [.. r.Cells.Select(c => c with { Blocks = [.. c.Blocks.Select(b => Seal(b, styles))] })] })] },
        _ => block,
    };
}
