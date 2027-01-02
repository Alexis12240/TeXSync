using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using TeXSync.Model;
using Image = TeXSync.Model.Image;
using TextRun = TeXSync.Model.TextRun;

namespace TeXSync.Rendering;

/// <summary>Página maquetada: su tamaño, la caja de contenido (dentro de los márgenes) y lo que se dibuja en ella.</summary>
internal sealed record LaidOutPage(Size Size, Rect Content, ImmutableArray<Primitive> Items)
{
    /// <summary>Encabezado de la página, con los números de página ya calculados.</summary>
    public PageStory Header { get; init; } = PageStory.None(HeaderSlot.Header);

    /// <summary>Pie de la página.</summary>
    public PageStory Footer { get; init; } = PageStory.None(HeaderSlot.Footer);

    /// <summary>Número de la página con el formato y el comienzo de su sección: lo que muestra su campo PAGE.</summary>
    public string Number { get; init; } = string.Empty;

    /// <summary>Sección de la página: el párrafo que la cierra, o <c>null</c> si es la última.</summary>
    public int? Section { get; init; }

    /// <summary>Página par con márgenes simétricos: el margen interior está a la derecha.</summary>
    public bool Swapped { get; init; }

    /// <summary>Fondo de la diapositiva: va detrás de todo y no se edita.</summary>
    public ImmutableArray<Primitive> Backdrop { get; init; } = [];

    /// <summary>
    /// Lo que se lee en los marcadores vacíos de una diapositiva («Haz clic para agregar...»), por su elemento en el ancla:
    /// solo se ve en pantalla, no al imprimir ni al exportar.
    /// </summary>
    public ImmutableArray<(int Inline, Rect Box, ImmutableArray<Primitive> Items)> Prompts { get; init; } = [];

    /// <summary>Encabezado y pie juntos, para dibujarlos.</summary>
    public IEnumerable<Primitive> Decorations => Header.Items.Concat(Footer.Items);

    /// <summary>Dibuja la página como sale impresa: sin el papel ni nada de la edición.</summary>
    public void Draw(DrawingContext context)
    {
        foreach (var item in Backdrop.Concat(Decorations).Concat(Items))
        {
            item.Draw(context);
        }
    }

    /// <summary>Zona del encabezado (sobre el texto) o del pie (bajo él), donde un doble clic los edita, como en Word.</summary>
    public Rect AreaOf(bool footer) => footer
        ? new Rect(0, Content.Bottom, Size.Width, Math.Max(0, Size.Height - Content.Bottom))
        : new Rect(0, 0, Size.Width, Content.Top);
}

/// <summary>
/// Encabezado o pie de una página: el que se muestra (<c>null</c> si no hay), en qué posición de su sección va
/// (normal, primera página o par) y sus elementos, con rutas relativas a sus bloques.
/// </summary>
internal sealed record PageStory(HeaderFooter? Story, HeaderSlot Slot, ImmutableArray<Primitive> Items)
{
    public static PageStory None(HeaderSlot slot) => new(null, slot, []);
}

/// <summary>
/// Pagina un documento a tamaño real. Los bloques se descomponen en trozos indivisibles (una línea de texto,
/// una fila de tabla, una imagen en línea) y se colocan de arriba abajo dentro de los márgenes; un trozo que
/// no cabe pasa a la página siguiente. Los estilos ya vienen resueltos en <see cref="Document.Styles"/>.
/// </summary>
/// <remarks>
/// Los trozos de cada bloque se guardan en una <see cref="LayoutCache"/>: como el modelo es inmutable, un bloque
/// sin cambios es el mismo objeto y no se vuelve a maquetar. Al escribir solo se maqueta el párrafo editado y
/// se recoloca el resto. Los párrafos junto a objetos flotantes que apartan el texto se maquetan línea a línea alrededor de ellos,
/// fuera de la caché. Cada sección tiene su página y sus encabezados y pies, que empujan el texto si no caben
/// en el margen. Las líneas que deben ir juntas (viudas y huérfanas, conservar
/// líneas juntas o con el siguiente) pasan juntas a la página siguiente. Aún no hace columnas.
/// </remarks>
internal sealed partial class PageLayout
{
    /// <summary>Margen izquierdo y derecho de celda por defecto en Word (0,08 in).</summary>
    private const double CellPadding = 0.08 * Units.DipPerInch;

    private readonly Document _document;
    private readonly LayoutCache _cache;

    /// <summary>Número o viñeta de cada párrafo de lista del cuerpo (también en tablas), por identidad.</summary>
    private readonly Dictionary<Paragraph, (string Text, ListLevel Level)> _labels = new(ReferenceEqualityComparer.Instance);

    /// <summary>Número o marca de cada nota, por identidad.</summary>
    private readonly Dictionary<Note, string> _notes = new(ReferenceEqualityComparer.Instance);

    /// <summary>Primer párrafo del texto de cada nota: lleva delante su número.</summary>
    private readonly Dictionary<Paragraph, string> _openings = new(ReferenceEqualityComparer.Instance);

    private int _footnotes;
    private int _endnotes;

    /// <summary>Página de cada nota al pie en la maquetación anterior, si alguna sección las numera por página.</summary>
    private readonly Dictionary<Note, int>? _notePages;
    private int _notePage = -1;
    private int _notesOnPage;

    /// <summary>
    /// Párrafos con bordes que se unen al anterior o al siguiente porque tienen los mismos bordes y sangrías: Word los
    /// rodea con un solo marco, con el borde de entre párrafos en medio.
    /// </summary>
    private readonly Dictionary<Paragraph, (bool Previous, bool Next)> _joins = new(ReferenceEqualityComparer.Instance);

    private PageLayout(Document document, LayoutCache cache, Dictionary<Note, int>? notePages = null)
    {
        _notePages = notePages;
        _document = document;
        _cache = cache;
        _placed = document.ArePlaced();
        if (!document.Styles.Lists.IsEmpty)
        {
            Count(document.Blocks, new ListCounter(document.Styles) { OnSlides = _placed });
            foreach (var setup in _placed ? document.SlidesOf().Select(s => s.Page.Slide).OfType<SlideSheet>().Distinct() : [])
            {
                CountShapes(setup.Objects);
            }
        }

        CountNotes(document);
        Join(document.Blocks);
    }

    /// <summary>Busca los párrafos con bordes seguidos que van en un mismo marco, también en las celdas.</summary>
    private void Join(ImmutableArray<Block> blocks)
    {
        ParagraphStyle? previous = null;
        Paragraph? before = null;
        foreach (var block in blocks)
        {
            if (block is Table table && !IsPlain(table))
            {
                foreach (var cell in table.Rows.SelectMany(r => r.Cells))
                {
                    Join(cell.Blocks);
                }
            }

            var style = block is Paragraph paragraph ? _document.Styles.Resolve(paragraph) : null;
            if (block is Paragraph current && style is not null && before is not null && previous is not null && Framed(style)
                && style.Borders == previous.Borders && style.LeftIndent == previous.LeftIndent && style.RightIndent == previous.RightIndent)
            {
                _joins[before] = (_joins.GetValueOrDefault(before).Previous, true);
                _joins[current] = (true, false);
            }

            (before, previous) = block is Paragraph each && style is not null && Framed(style) ? (each, style) : (null, null);
        }
    }

    /// <summary>El párrafo lleva algún borde visible o sombreado.</summary>
    private static bool Framed(ParagraphStyle style) =>
        style.Shading is not null || style.Borders.Top is { IsVisible: true } || style.Borders.Bottom is { IsVisible: true }
        || style.Borders.Left is { IsVisible: true } || style.Borders.Right is { IsVisible: true };

    /// <summary>Numera las notas en el orden del documento, con el formato y los reinicios de cada sección.</summary>
    private void CountNotes(Document document)
    {
        var (from, footnotes, endnotes) = (0, 0, 0); // Las de las secciones anteriores.
        foreach (var (section, _) in document.SectionHeaders())
        {
            var page = document.PageOf(section);
            var (foot, end) = (page.Footnotes.CountBefore(footnotes), page.Endnotes.CountBefore(endnotes));
            (_footnotes, _endnotes) = (foot, end);
            var to = section + 1 ?? document.Blocks.Length;
            CountNotes(document.Blocks.AsSpan(from, to - from), page);
            (from, footnotes, endnotes) = (to, footnotes + _footnotes - foot, endnotes + _endnotes - end);
        }
    }

    private string CountNote(Note note, PageSetup page)
    {
        if (note.AtEnd)
        {
            return ListCounter.Format(page.Endnotes.Format, ++_endnotes);
        }

        if (_notePages?.TryGetValue(note, out var at) == true && at != _notePage)
        {
            (_notePage, _notesOnPage) = (at, 0);
        }

        _footnotes++;
        _notesOnPage++;
        return ListCounter.Format(page.Footnotes.Format, page.Footnotes.Restart == NoteRestart.EachPage ? _notesOnPage : _footnotes);
    }

    private void CountNotes(ReadOnlySpan<Block> blocks, PageSetup page)
    {
        foreach (var block in blocks)
        {
            if (block is Table table && !IsPlain(table))
            {
                foreach (var row in table.Rows)
                {
                    foreach (var cell in row.Cells)
                    {
                        CountNotes(cell.Blocks.AsSpan(), page);
                    }
                }
            }
            else if (block is Paragraph paragraph)
            {
                foreach (var inline in paragraph.Inlines)
                {
                    if (inline is Note note)
                    {
                        var mark = note.Mark ?? CountNote(note, page);
                        _notes[note] = mark;
                        if (note.Blocks.FirstOrDefault() is Paragraph opening)
                        {
                            _openings[opening] = mark;
                        }
                    }
                }
            }
        }
    }

    /// <summary>El documento es una presentación con objetos en posición fija.</summary>
    private readonly bool _placed;

    /// <summary>Color, escala y recorte del interlineado del texto de la forma que se maqueta: los da la forma y no el estilo del párrafo.</summary>
    private (string? Color, double Scale, double Tighter) _context = (null, 1, 0);

    /// <summary>Tamaño de una letra reducida para que quepa en su forma: PowerPoint lo redondea a puntos enteros.</summary>
    private static double Scaled(double points, double scale) => scale == 1 ? points : Math.Max(Math.Round(points * scale, MidpointRounding.AwayFromZero), 1);

    /// <summary>En cuántas celdas está lo que se maqueta: una tabla dentro de otra empieza en el borde de su celda.</summary>
    private int _nesting;

    /// <summary>Aspecto que el estilo de su tabla da a la celda que se maqueta.</summary>
    private TablePart? _cell;

    /// <summary>Estilo del párrafo con el color y la escala de su forma.</summary>
    private ParagraphStyle StyleOf(Paragraph paragraph)
    {
        var style = _document.Styles.Resolve(paragraph, _cell);
        return _context == (null, 1, 0) ? style : style with
        {
            Color = _context.Color ?? style.Color,
            FontSize = Scaled(style.FontSize, _context.Scale),
            LineSpacing = Math.Max(style.LineSpacing - _context.Tighter, 0.1),
            SpaceBefore = style.SpaceBefore * (_placed ? 1 : _context.Scale), // PowerPoint no encoge los espacios en puntos.
            SpaceAfter = style.SpaceAfter * (_placed ? 1 : _context.Scale),
        };
    }

    /// <summary>Las listas de una forma se numeran aparte: cada cuadro de texto empieza las suyas.</summary>
    private void CountShapes(IEnumerable<Shape> shapes)
    {
        foreach (var shape in shapes)
        {
            if (!shape.Blocks.IsEmpty)
            {
                Count(shape.Blocks, new ListCounter(_document.Styles) { OnSlides = _placed });
            }

            CountShapes(shape.Children);
            CountShapes(shape.Diagram);
        }
    }

    /// <summary>Numera los párrafos de lista en el orden del documento, entrando en las celdas de las tablas.</summary>
    private void Count(ImmutableArray<Block> blocks, ListCounter counter)
    {
        foreach (var block in blocks)
        {
            if (block is Paragraph paragraph)
            {
                if (counter.Next(paragraph) is { } label)
                {
                    _labels[paragraph] = label;
                }

                foreach (var inline in paragraph.Inlines)
                {
                    if (inline is PreservedInline { Shape: { } shape })
                    {
                        CountShapes([shape]);
                    }
                }
            }
            else if (block is Table table && !IsPlain(table))
            {
                foreach (var cell in table.Rows.SelectMany(r => r.Cells))
                {
                    Count(cell.Blocks, counter);
                }
            }
        }
    }

    /// <summary>La tabla no lleva listas, notas, formas ni párrafos con marco: no hay que recorrerla para contar ni para unir bordes.</summary>
    private bool IsPlain(Table table)
    {
        return !_placed && _cache.IsPlain(table, _document.Styles, Look);

        bool Look(Table table) => table.Rows.All(r => r.Cells.All(c => c.Blocks.All(b => b switch
        {
            Paragraph paragraph => _document.Styles.ListOf(paragraph) is null && !Framed(_document.Styles.Resolve(paragraph)) && !paragraph.Inlines.Any(i => i is Note or PreservedInline { Shape: not null }),
            Table inner => Look(inner),
            _ => true,
        })));
    }

    /// <summary>Números de lista y de nota que salen en un bloque: si cambian, el bloque se vuelve a maquetar.</summary>
    private string? LabelsOf(Block block)
    {
        if (_labels.Count == 0 && _notes.Count == 0 && _joins.Count == 0)
        {
            return null;
        }

        // Un párrafo con bordes se vuelve a maquetar si se une o se separa de sus vecinos.
        var joined = block is Paragraph framed && _joins.TryGetValue(framed, out var join)
            ? (join.Previous ? "\u0003<" : "\u0003") + (join.Next ? ">" : string.Empty)
            : null;
        return joined + block switch
        {
            Paragraph paragraph when _notes.Count > 0 && (_openings.ContainsKey(paragraph) || paragraph.Inlines.Any(i => i is Note)) =>
                string.Join('\u0002', paragraph.Inlines.OfType<Note>().Select(n => _notes.GetValueOrDefault(n))
                    .Prepend(_openings.GetValueOrDefault(paragraph)).Prepend(_labels.TryGetValue(paragraph, out var own) ? own.Text : null)),
            Paragraph paragraph => _labels.TryGetValue(paragraph, out var label) ? label.Text : null,
            Table table => IsPlain(table) ? null : string.Join('\u0001', table.Rows.SelectMany(r => r.Cells).SelectMany(c => c.Blocks).Select(LabelsOf)),
            _ => null,
        };
    }

    public static ImmutableArray<LaidOutPage> Paginate(Document document, LayoutCache? cache = null)
    {
        cache ??= new LayoutCache();
        var layout = new PageLayout(document, cache);
        layout.Prepare();
        var pages = layout.Run();
        if (layout._notes.Count == 0 || !document.SectionHeaders().Any(s => document.PageOf(s.Section).Footnotes.Restart == NoteRestart.EachPage))
        {
            return pages;
        }

        // Qué nota abre cada página solo se sabe tras maquetar, y su número puede mover el texto: se repite hasta que no cambie.
        for (var pass = 0; pass < 4; pass++)
        {
            var places = new Dictionary<Note, int>(ReferenceEqualityComparer.Instance);
            for (var p = 0; p < pages.Length; p++)
            {
                foreach (var call in pages[p].Items.OfType<NoteCallPrimitive>())
                {
                    places.TryAdd(call.Note, p);
                }
            }

            var next = new PageLayout(document, cache, places);
            if (next._notes.All(n => layout._notes[n.Key] == n.Value))
            {
                break;
            }

            layout = next;
            pages = layout.Run();
        }

        return pages;
    }

    /// <summary>Bloques por hacer a partir de los que merece la pena repartirlos: al abrir un documento largo o al cambiar sus estilos.</summary>
    private const int MostAlone = 64;

    /// <summary>
    /// Maqueta a la vez, en varios hilos, los párrafos y las tablas corrientes que falten; colocarlos en las páginas (<see cref="Run"/>) va después
    /// y en orden. Es casi todo lo que se espera al abrir un documento largo.
    /// </summary>
    private void Prepare()
    {
        if (_placed || _document.Blocks.Length <= MostAlone || Environment.ProcessorCount < 3)
        {
            return;
        }

        var missing = new List<(Block Block, double Width)>();
        var (index, binding) = (0, _document.Binding);
        foreach (var section in Sections())
        {
            var width = Math.Max(Units.Dip(section.Page.TextWidth(binding)), Units.DipPerInch);
            width = section.Page.Columns is { } columns ? ColumnSpan(columns, width, 0).Width : width;
            for (; index < _document.Blocks.Length; index++)
            {
                // Imágenes y formas se quedan para el recorrido en orden, que es quien las guarda.
                var block = _document.Blocks[index];
                if (!_cache.Holds(block, _document) && IsPlain(block))
                {
                    missing.Add((block, width));
                }

                if (block is Paragraph { Section: not null })
                {
                    index++;
                    break;
                }
            }
        }

        if (missing.Count > MostAlone)
        {
            // Cada hilo con su copia: comparten los números y las notas, ya contados, y la caché. Uno queda libre para la ventana.
            Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount - 1 }, () => (PageLayout)MemberwiseClone(), (item, _, own) =>
            {
                own.LayoutBlock(item.Block, item.Width);
                return own;
            }, _ => { });
        }

        static bool IsPlain(Block block) => block switch
        {
            Paragraph paragraph => paragraph.Inlines.All(i => i is TextRun or Bookmark or Note or Equation),
            Table table => table.Rows.All(r => r.Cells.All(c => c.Blocks.All(IsPlain))),
            _ => false,
        };
    }

    /// <summary>Dónde empieza una columna dentro del ancho del texto, y su ancho: iguales o los que dé la sección.</summary>
    private static (double X, double Width) ColumnSpan(TextColumns columns, double width, int column)
    {
        if (!columns.Widths.IsEmpty)
        {
            var x = columns.Widths.Take(column).Sum(c => Units.Dip(c.Width) + Units.Dip(c.Space));
            return (x, Units.Dip(columns.Widths[Math.Min(column, columns.Widths.Length - 1)].Width));
        }

        var gap = Units.Dip(columns.Spacing);
        var each = Math.Max(24, (width - (gap * (columns.Count - 1))) / columns.Count);
        return (column * (each + gap), each);
    }

    /// <summary>Página, encabezados (ya heredados) y comienzo de una sección.</summary>
    internal sealed record SectionLayout(PageSetup Page, HeaderSet Headers, SectionStart Start, int? Paragraph);

    /// <summary>Página en construcción: su geometría y su encabezado y pie.</summary>
    internal sealed record Sheet(Rect Page, Rect Content, PageMargins Margins, HeaderFooter? Header, HeaderFooter? Footer, PageBorders? Borders)
    {
        public HeaderSlot HeaderSlot { get; init; }

        public HeaderSlot FooterSlot { get; init; } = HeaderSlot.Footer;

        public int? Section { get; init; }

        /// <summary>Número de la página en la cuenta de su sección.</summary>
        public int Number { get; init; }

        /// <summary>El margen interior está a la derecha.</summary>
        public bool Swapped { get; init; }

        /// <summary>Orden de su sección, la primera que hay en ella.</summary>
        public int SectionIndex { get; init; }

        public PageNumbering Numbering { get; init; } = PageNumbering.Default;

        public SlideSheet? Slide { get; init; }
    }

    /// <summary>Lo que muestran los campos de una página: su número, su capítulo, y las páginas del documento y de su sección.</summary>
    private sealed record PageFields(int Page, PageNumbering Numbering, string? Chapter, int Total, int SectionTotal);

    /// <summary>Campos de la página mientras se maquetan sus encabezados y pies; <c>null</c> en el cuerpo.</summary>
    private PageFields? _fields;

    private ImmutableArray<LaidOutPage> Flow()
    {
        var sections = Sections();
        var sheets = new List<(Sheet Sheet, ImmutableArray<Primitive> Items)>();
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var section = 0;
        var firstOfSection = true;
        Sheet sheet = null!;
        var y = 0d;
        var empty = true;
        var breakPending = false;

        // La línea anterior acabó en un salto de columna: lo que sigue va en la columna siguiente (o en otra página).
        var columnPending = false;

        // Columnas de la sección: en cuál se escribe, dónde empiezan (arriba de la página o tras una sección continua) y
        // hasta dónde llegó el texto en cualquiera de ellas.
        var column = 0;
        var columnTop = 0d;
        var lowest = 0d;

        // Columnas de una diapositiva: cada una empieza a la altura de la primera y lo que sigue va debajo de la más larga.
        SlideColumn? slideColumn = null;
        var (besideTop, besideLowest, besideSheet) = (0d, 0d, 0);
        void Enter(SlideColumn? next)
        {
            if (next == slideColumn)
            {
                return;
            }

            besideLowest = slideColumn is null || besideSheet != sheets.Count ? y : Math.Max(besideLowest, y);
            if (next is null || next.Group != slideColumn?.Group || besideSheet != sheets.Count)
            {
                (y, besideTop, besideSheet) = (besideLowest, besideLowest, sheets.Count);
            }
            else
            {
                y = besideTop;
            }

            slideColumn = next;
        }

        Rect Area()
        {
            var content = sheet.Content;
            if (slideColumn is { } own)
            {
                return new Rect(content.X + (own.Left * content.Width), content.Y, Math.Max(own.Width * content.Width, 1), content.Height);
            }

            if (sections[section].Page.Columns is not { } columns)
            {
                return content;
            }

            var (x, width) = ColumnSpan(columns, content.Width, column);
            return new Rect(content.X + x, content.Y, width, content.Height);
        }

        // La línea entre columnas, si la sección la pide, a lo alto de lo escrito.
        void Separators()
        {
            if (sections[section].Page.Columns is { Separator: true } columns && lowest > columnTop + 0.01)
            {
                for (var c = 1; c < columns.Count; c++)
                {
                    var (left, width) = ColumnSpan(columns, sheet.Content.Width, c - 1);
                    var (right, _) = ColumnSpan(columns, sheet.Content.Width, c);
                    var x = sheet.Content.X + ((left + width + right) / 2);
                    items.Add(new LinePrimitive(new Point(x, columnTop), new Point(x, lowest), new Border(BorderStyle.Solid, 0.5)));
                }
            }

            columnTop = lowest;
        }

        // Trozos colocados desde donde empiezan las columnas actuales, para equilibrarlas antes de una sección continua:
        // sus primitivas, dónde y en qué columna quedaron, su alto y el espacio que los separa del anterior.
        var region = new List<(int From, int To, double Top, int Column, double Height, double Gap)>();
        var balanced = true;
        var gap = 0d;
        var apart = 0d; // Lo que se ha bajado desde lo último que se dibujó.
        void Region()
        {
            region.Clear();
            balanced = true;
        }

        // Reparte lo escrito entre las columnas para que lleguen a la misma altura, como Word antes de un salto continuo.
        void Balance()
        {
            if (sections[section].Page.Columns is not { Count: > 1 } columns || !balanced || region.Count < 2)
            {
                return;
            }

            int[]? Pack(double limit)
            {
                var assigned = new int[region.Count];
                var (col, at) = (0, 0d);
                for (var i = 0; i < region.Count; i++)
                {
                    var need = (at > 0 ? region[i].Gap : 0) + region[i].Height;
                    if (at > 0 && at + need > limit + 0.01)
                    {
                        if (++col >= columns.Count)
                        {
                            return null;
                        }

                        (at, need) = (0, region[i].Height);
                    }

                    assigned[i] = col;
                    at += need;
                }

                return assigned;
            }

            var (low, high) = (region.Max(p => p.Height), region.Sum(p => p.Gap + p.Height));
            for (var step = 0; step < 40 && high - low > 0.5; step++)
            {
                var middle = (low + high) / 2;
                (low, high) = Pack(middle) is null ? (middle, high) : (low, middle);
            }

            if (Pack(high) is not { } layout)
            {
                return;
            }

            var bottom = columnTop;
            var (current, y0) = (-1, 0d);
            for (var i = 0; i < region.Count; i++)
            {
                var p = region[i];
                if (layout[i] != current)
                {
                    (current, y0) = (layout[i], columnTop);
                }
                else
                {
                    y0 += p.Gap;
                }

                var by = new Vector(ColumnSpan(columns, sheet.Content.Width, current).X - ColumnSpan(columns, sheet.Content.Width, p.Column).X, y0 - p.Top);
                for (var k = p.From; k < p.To; k++)
                {
                    items[k] = items[k].Offset(by);
                }

                y0 += p.Height;
                bottom = Math.Max(bottom, y0);
            }

            lowest = bottom;
        }

        // La página empieza el documento o una sección: en ella sí cuenta el espacio anterior del primer párrafo.
        var opening = false;

        // El último trozo colocado iba con este: su grupo ya se comprobó al empezar.
        var kept = false;

        // Último número de línea dado, si la sección numera sus líneas.
        var lineNumber = (sections[0].Page.LineNumbers?.Start ?? 1) - 1;
        void RestartNumbers(LineNumberRestart when)
        {
            if (sections[section].Page.LineNumbers is { } numbering && numbering.Restart == when)
            {
                lineNumber = numbering.Start - 1;
            }
        }

        // Objetos flotantes de la página actual que apartan el texto.
        var obstacles = new List<Obstacle>();

        // Dónde empieza en esta página el bloque que se coloca, y si empezó en otra.
        var (blockTop, begun) = (0d, false);

        // Notas del pie de la página: sus líneas y el alto que se les guarda. Lo que no quepa sigue en la página siguiente.
        var notes = new List<Chunk>();
        var reserved = 0d;
        var endnotes = new List<Note>();
        double NotesTop() => sheet.Content.Bottom - reserved;

        // Número de la página siguiente, y en qué página empieza y acaba cada sección.
        var nextNumber = sections[0].Page.Numbering.Start ?? 1;
        var spans = new (int First, int Last)[sections.Count];

        void Start()
        {
            sheet = NewSheet(sections[section], nextNumber++, firstOfSection) with { SectionIndex = section };
            opening = firstOfSection;
            firstOfSection = false;
            y = sheet.Content.Top;
            empty = true;
            breakPending = false;
            column = 0;
            columnTop = lowest = sheet.Content.Top;
            columnPending = false;
            Region();
            RestartNumbers(LineNumberRestart.NewPage);
            reserved = notes.Count > 0 ? Math.Min(NotesHeight(notes), sheet.Content.Height * 0.8) : 0;
            obstacles.AddRange(_early.Values.Where(e => e.Page == sheets.Count).Select(e => e.Obstacle));
            (blockTop, begun) = (y, true);
        }

        // Apunta lo que flota en la página, o lo deja donde ya se supo que iba si aparta texto anterior a su ancla.
        Vector Float(Obstacle obstacle, double line)
        {
            var known = _early.TryGetValue(obstacle.Source, out var early) && early.Page == sheets.Count ? early.Obstacle : null;
            var late = obstacle.Area.Bottom > sheet.Content.Top && (begun ? line > sheet.Content.Top + 0.5 : blockTop > sheet.Content.Top + 0.5) && obstacle.Area.Top < (begun ? line : blockTop) - 0.5;
            _floats[obstacle.Source] = (sheets.Count, known ?? obstacle, late);
            obstacles.RemoveAll(o => o.Source == obstacle.Source);
            obstacles.Add(known ?? obstacle);
            return known is null ? default : known.At - obstacle.At;
        }

        // Coloca una tabla que flota o un marco, que no ocupan sitio; la tabla que no cabe sigue en la página siguiente.
        void Put(Aside aside, int index)
        {
            var at = PlaceOf(aside, sheet.Page, sheet.Content, Area(), y);
            var height = 0d;
            Vector by = default;
            void Settle(double tall)
            {
                if (tall > 0 && Wraps(aside.Placement.Wrap))
                {
                    by = Float(ObstacleOf(aside, at, tall, index), blockTop);
                }
            }

            var splits = _document.Blocks[index] is Table && aside.Placement.VerticalFrame is AnchorFrame.Paragraph && at.Y + aside.Size.Height > sheet.Content.Bottom - reserved + 0.01;
            if (!splits)
            {
                Settle(aside.Size.Height);
            }

            foreach (var (chunk, path) in aside.Lines)
            {
                if (splits && at.Y + height + chunk.Height > sheet.Content.Bottom - reserved + 0.01 && at.Y + height > sheet.Content.Top + 0.01)
                {
                    Settle(height);
                    Finish();
                    Start();
                    (at, height) = (at.WithY(sheet.Content.Top), 0);
                }

                items.AddRange(chunk.Items.Select(i => i.Place(new Vector(at.X, at.Y + height) + by, path)));
                height += chunk.Height;
            }

            if (splits)
            {
                Settle(height);
            }
        }

        // Baja lo escrito según la alineación vertical de la página, salvo lo que flota en un sitio fijo de la hoja.
        void AlignVertically(bool last)
        {
            var alignment = sections[sheet.SectionIndex].Page.VerticalAlignment;
            var spare = NotesTop() - lowest;
            if (alignment == PageAlignment.Top || spare <= 0.01 || (alignment == PageAlignment.Justify && (last || breakPending || columnPending)))
            {
                return;
            }

            var order = new Dictionary<int, int>();
            for (var i = 0; i < items.Count; i++)
            {
                order.TryAdd(items[i].Path.IsEmpty ? -1 : items[i].Path[0], order.Count);
            }

            for (var i = 0; i < items.Count; i++)
            {
                if (items[i].Floating is null or { VerticalFrame: AnchorFrame.Paragraph or AnchorFrame.Line })
                {
                    var by = alignment switch
                    {
                        PageAlignment.Center => spare / 2,
                        PageAlignment.Bottom => spare,
                        _ => spare * order[items[i].Path.IsEmpty ? -1 : items[i].Path[0]] / Math.Max(1, order.Count - 1),
                    };
                    items[i] = items[i].Offset(new Vector(0, by));
                }
            }
        }

        void Finish(bool last = false)
        {
            Separators();
            AlignVertically(last);
            if (notes.Count > 0)
            {
                notes = PlaceNotes(items, notes, sheet.Content, NotesTop());
            }

            sheets.Add((sheet, Layered(items)));
            spans[section].Last = sheets.Count;
            items.Clear();
            obstacles.Clear();
        }

        // Como la otra vez hasta el primer cambio, y desde donde vuelva a serlo después del último.
        var recorder = Recorder.For(this, sections);
        var resumed = recorder?.Resume(sheets, items, spans);
        if (resumed is not null)
        {
            (section, sheet, y, columnTop, lowest, gap, apart) = (resumed.Section, resumed.Sheet, resumed.Y, resumed.ColumnTop, resumed.Lowest, resumed.Gap, resumed.Apart);
            (empty, breakPending, columnPending, opening, kept) = (resumed.Empty, resumed.BreakPending, resumed.ColumnPending, resumed.Opening, resumed.Kept);
            (lineNumber, nextNumber, firstOfSection) = (resumed.LineNumber, resumed.NextNumber, false);
        }
        else
        {
            Start();
        }

        var reused = false;
        (int Index, IReadOnlyList<Chunk> Chunks, DropCap Drop)? dropCap = null;
        var repeated = ImmutableArray<Chunk>.Empty; // El encabezado que repite la tabla anterior.
        for (var index = resumed?.Index ?? 0; index < _document.Blocks.Length; index++)
        {
            if (recorder is not null && !recorder.Has(sheets.Count) && obstacles.Count == 0 && notes.Count == 0 && reserved == 0 && dropCap is null && repeated.IsEmpty
                && slideColumn is null && sections[section].Page.Columns is null && sections[sheet.SectionIndex].Page is { Columns: null, VerticalAlignment: PageAlignment.Top })
            {
                var mark = new Mark(index, section, sheets.Count, items.Count, sheet, y, columnTop, lowest, gap, apart, empty, breakPending, columnPending, opening, kept, lineNumber, nextNumber);
                if (recorder.Reach(mark, sheets, items, spans))
                {
                    reused = true;
                    break;
                }
            }

            recorder?.Look(index + 1);
            ReadOnlySpan<int> path = [index];
            var block = _document.Blocks[index];
            Enter(block.Column);
            var (page, content) = (sheet.Page, Area());
            IReadOnlyList<Chunk> chunks;
            (blockTop, begun) = (y, false);
            if (!_placed && AsideAt(index, content.Width) is { } aside)
            {
                if (!empty && (breakPending || (block is Paragraph moved && _document.Styles.Resolve(moved).PageBreakBefore)))
                {
                    Finish();
                    Start();
                }

                Put(aside, index);
                index += aside.Blocks - 1;
                recorder?.Look(index + 1);
                continue;
            }

            // Letra capital: su párrafo no ocupa sitio propio; se dibuja al lado de las primeras líneas del siguiente.
            if (block is Paragraph { Format.DropCap: { } drop } capital && index + 1 < _document.Blocks.Length && _document.Blocks[index + 1] is Paragraph)
            {
                dropCap = (index, LayoutBlock(capital, content.Width / 2), drop);
                continue;
            }

            if (dropCap is { } letter && block is Paragraph wrapped)
            {
                dropCap = null;
                var top = y + (empty && !opening ? 0 : SpaceBefore(_document.Blocks, index));
                var line = LayoutBlock(wrapped, content.Width).FirstOrDefault(c => !c.IsGap)?.Height ?? 0;
                var drawn = letter.Chunks.Where(c => !c.IsGap).ToList();
                var width = drawn.SelectMany(c => c.Items).Select(i => i.Bounds.Right).DefaultIfEmpty(0).Max();
                var height = line * letter.Drop.Lines;
                var left = letter.Drop.InMargin ? content.X - width - Units.FromPoints(4.5) : content.X;
                var at = top + (line * letter.Drop.Lines) - drawn.Sum(c => c.Height);
                foreach (var chunk in drawn)
                {
                    foreach (var item in chunk.Items)
                    {
                        items.Add(item.Place(new Vector(left, at), [letter.Index]));
                    }

                    at += chunk.Height;
                }

                if (!letter.Drop.InMargin)
                {
                    // El texto la rodea como a un objeto con ajuste cuadrado, con un poco de aire a su derecha.
                    obstacles.Add(new Obstacle(new Rect(left, top, width + 4, Math.Max(height - 1, 1)), new Point(left, at), TextWrap.Square, WrapSide.Both, (letter.Index, -1)));
                }
            }

            if (block is Paragraph paragraph && (obstacles.Exists(o => o.Area.Bottom > y)
                || paragraph.Inlines.Any(i => PlacementOf(i) is { } f && Wraps(f.Wrap))))
            {
                var before = empty && !opening ? 0 : SpaceBefore(_document.Blocks, index);
                if (!empty && !breakPending && !_document.Styles.TablesHangOutside && Reach(paragraph, page, content, y) is var reach && reach > content.Bottom - reserved + 0.01 && reach - y <= content.Height)
                {
                    // Un objeto que el texto rodea y no cabe hasta el margen se lleva su párrafo a la página siguiente, desde Word 2013.
                    Finish();
                    Start();
                    (page, content, before) = (sheet.Page, Area(), 0);
                }

                chunks = LayoutAround(paragraph, page, sheet.Content, content, y, y + before, obstacles, index);
            }
            else
            {
                chunks = LayoutBlock(block, content.Width);
            }

            // Una tabla al lado de lo que flota se aparta, o baja si no cabe.
            var aligned = 0d;
            if (block is Table beside && !breakPending && obstacles.Exists(o => o.Area.Bottom > y) && chunks.Count > 0)
            {
                (aligned, var down) = Beside(beside, obstacles, content, y, chunks[0].Height);
                chunks = down > 0 ? [new Chunk(down, [], []), .. chunks] : chunks;
            }

            var carried = 0d;
            if (block is Paragraph breaking && _document.Styles.Resolve(breaking).PageBreakBefore)
            {
                breakPending = true;
                carried = _document.Styles.KeepsSpaceAfterPageBreak ? SpaceBefore(_document.Blocks, index) : 0;
            }

            List<Chunk> spaced = [.. Spaced(_document.Blocks, index, chunks)];
            var joined = block is Table { Floating: null } second && index > 0 && _document.Blocks[index - 1] is Table { Floating: null } above && above.StyleId == second.StyleId && !repeated.IsEmpty;
            if (joined)
            {
                // Dos tablas seguidas son una sola en Word: en cada página se repite el encabezado de la primera.
                spaced = [.. spaced.Select(c => c with { Repeat = repeated })];
            }

            repeated = block is Table && spaced.Count > 0 ? spaced[^1].Repeat : [];
            var startedOn = sheets.Count;
            var continued = -1; // Lo que queda de una fila partida: va en la hoja siguiente aunque ahora cupiera.
            for (var c = 0; c < spaced.Count; c++)
            {
                var chunk = spaced[c];
                if (chunk.IsGap)
                {
                    // El espacio entre párrafos no se arrastra al principio de una página, salvo al empezar una sección.
                    var step = (empty && !opening) || (breakPending && !empty) ? 0 : chunk.Height;
                    (y, apart) = (y + step, apart + step);
                    gap = chunk.Height;
                    continue;
                }

                // Un grupo que debe ir junto empieza página nueva si no cabe en esta; si no cabe ni en una entera, se parte.
                var need = chunk.Height - chunk.Hang - chunk.Give;
                if (!kept && chunk.KeepWithNext && Kept(index, spaced, c, content.Width) is var group && group <= sheet.Content.Height)
                {
                    need = group;
                }

                // Las notas a las que llama van en la misma página y le quitan sitio.
                var called = _notes.Count > 0 ? NotesOf(chunk, content.Width, endnotes) : [];
                var total = called.Count > 0 ? NotesHeight([.. notes, .. called]) : reserved;
                if (c != continued && chunk.Split is { } split && need == chunk.Height - chunk.Hang && !breakPending && !columnPending
                    && y + need > sheet.Content.Bottom - Math.Max(total, reserved) + 0.01 && split(sheet.Content.Bottom - Math.Max(total, reserved) - y) is var (start, rest))
                {
                    // La fila empieza aquí y sigue en la página siguiente.
                    spaced[c] = chunk = start with { Repeat = chunk.Repeat };
                    spaced.Insert(c + 1, rest with { Repeat = chunk.Repeat, KeepWithNext = false });
                    continued = c + 1;
                    need = chunk.Height - chunk.Hang;
                    called = _notes.Count > 0 ? NotesOf(chunk, content.Width, endnotes) : [];
                    total = called.Count > 0 ? NotesHeight([.. notes, .. called]) : reserved;
                }

                if (!empty && (breakPending || columnPending || c == continued || y + need > sheet.Content.Bottom - Math.Max(total, reserved) + 0.01))
                {
                    // Unas columnas que empiezan casi al pie de la página no dan para nada: lo suyo va en la siguiente.
                    var isShort = !columnPending && columnTop > sheet.Content.Top + 0.5 && columnTop + need > sheet.Content.Bottom - Math.Max(total, reserved) + 0.01;
                    columnPending = false;
                    continued = -1;
                    if (!breakPending && !isShort && column + 1 < (sections[section].Page.Columns?.Count ?? 1))
                    {
                        // Sigue en la columna siguiente, desde arriba.
                        column++;
                        y = columnTop;
                        empty = true;
                    }
                    else
                    {
                        Finish();
                        Start();
                        y += carried;
                    }

                    if (chunk.Split is not null && y + chunk.Height - chunk.Hang > sheet.Content.Bottom + 0.01)
                    {
                        // La fila no pudo empezar en la página anterior y tampoco cabe entera en esta: ahora se parte aquí.
                        carried = 0;
                        c--;
                        continue;
                    }
                }

                carried = 0;
                var (from, top) = (items.Count, y);

                // Una tabla que sigue en otra página repite antes sus filas de encabezado.
                if (empty && !chunk.Repeat.IsDefaultOrEmpty && (c > 0 || joined))
                {
                    foreach (var header in chunk.Repeat)
                    {
                        var at = new Vector(Area().X, y);
                        foreach (var item in header.Items)
                        {
                            items.Add(item.Place(at, path));
                        }

                        y += header.Height;
                    }
                }

                if (called.Count > 0)
                {
                    notes.AddRange(called);
                    reserved = Math.Max(reserved, Math.Min(NotesHeight(notes), Math.Max(sheet.Content.Bottom - y - chunk.Height, 0)));
                }

                var offset = new Vector(Area().X + (sheets.Count == startedOn ? aligned : 0), y);
                foreach (var item in empty || apart <= 0 || chunk.Wall is null ? chunk.Items : chunk.Wall(-apart, 0).AddRange(chunk.Items))
                {
                    items.Add(item.Place(offset, path));
                }

                foreach (var floating in chunk.Floating)
                {
                    var drawn = Anchor(floating, sheet.Page, sheet.Content, blockTop, y, Area());
                    items.Add(drawn.Place(Wraps(floating.Placement.Wrap)
                        ? Float(ObstacleOf(floating.Placement, BoxOf(floating, sheet.Page, sheet.Content, Area(), blockTop, y), (index, floating.Inline)), y) : default, path));
                }

                if (block is Paragraph numbered && sections[section].Page.LineNumbers is { } numbering
                    && chunk.Items.OfType<TextPrimitive>().FirstOrDefault() is { } line && !_document.Styles.Resolve(numbered).SuppressLineNumbers
                    && ++lineNumber % numbering.CountBy == 0)
                {
                    items.Add(LineNumber(lineNumber, line, numbering).Place(offset, path));
                }

                y += chunk.Height;
                region.Add((from, items.Count, top, column, y - top, gap));
                balanced &= chunk.Floating.IsDefaultOrEmpty && !chunk.ColumnBreakAfter && called.Count == 0;
                (gap, apart) = (0, 0);
                lowest = Math.Max(lowest, y);
                empty = opening = false;
                var ends = chunk.EndsPage(sheet.Content.Bottom - y);
                var isLastColumn = column + 1 >= (sections[section].Page.Columns?.Count ?? 1);
                breakPending = chunk.BreakAfter || (ends && isLastColumn);
                columnPending = chunk.ColumnBreakAfter || (ends && !isLastColumn);
                kept = chunk.KeepWithNext;
            }

            // Fin de sección: la siguiente empieza en una página nueva (par o impar si lo pide) o sigue en esta.
            if (block is Paragraph { Section: not null } && index < _document.Blocks.Length - 1)
            {
                var next = sections[section + 1];
                if (next.Start == SectionStart.Continuous && obstacles.Count == 0)
                {
                    Balance();
                }

                Separators();
                section++;
                RestartNumbers(LineNumberRestart.NewSection);
                Region();
                if (next.Start == SectionStart.Continuous)
                {
                    // La sección sigue en la misma página, debajo de lo más bajo que llegó la anterior. Si empieza su cuenta,
                    // esta es su primera página aunque muestre el número de la anterior, como en Word.
                    spans[section - 1].Last = spans[section].First = sheets.Count + 1;
                    nextNumber = next.Page.Numbering.Start + 1 ?? nextNumber;
                    // El espacio que deja su último párrafo también la separa, si no iba en columnas.
                    y = columnTop = lowest = column == 0 && sections[section - 1].Page.Columns is not { Count: > 1 } ? Math.Max(lowest, y) : lowest;
                    column = 0;
                    continue;
                }

                Finish(last: true);
                spans[section - 1].Last = sheets.Count;
                firstOfSection = true;
                var number = next.Page.Numbering.Start ?? nextNumber;
                var blank = false;
                if ((next.Start == SectionStart.EvenPage && number % 2 != 0) || (next.Start == SectionStart.OddPage && number % 2 == 0))
                {
                    // La sección empieza en la paridad pedida: con una página en blanco si sigue la cuenta de la anterior.
                    blank = next.Page.Numbering.Start is null;
                    number++;
                }

                if (blank || (_document.EvenAndOddHeaders && number % 2 != nextNumber % 2))
                {
                    // Tampoco van seguidas dos páginas pares o dos impares si tienen encabezados diferentes.
                    var setup = sections[section].Page;
                    sheets.Add((new Sheet(new Rect(0, 0, Units.Dip(setup.Width), Units.Dip(setup.Height)), sheet.Content, setup.Margins, null, null, null) { Section = sections[section].Paragraph, SectionIndex = -1 }, []));
                }

                nextNumber = number;
                spans[section].First = sheets.Count + 1;
                Start();
            }
        }

        // Las notas al final siguen al texto, y las del pie que no cupieron piden más páginas.
        for (var i = 0; i < endnotes.Count; i++)
        {
            var lines = LayoutNote(endnotes[i], sheet.Content.Width);
            for (var j = 0; j < lines.Count; j++)
            {
                var chunk = lines[j];
                var space = i == 0 && j == 0 ? NoteSeparator : 0;
                if (!empty && y + space + chunk.Height > NotesTop() + 0.01)
                {
                    Finish();
                    Start();
                }

                items.Add(new NotesPrimitive([.. chunk.Items.Select(p => p.Offset(new Vector(sheet.Content.X, y + space)))], new Rect(sheet.Content.X, y, sheet.Content.Width, space + chunk.Height), space > 0) { Owners = [(endnotes[i], 0, chunk.Items.Length)] });
                y += space + chunk.Height;
                empty = false;
            }
        }

        if (!reused)
        {
            Finish(last: true);
        }

        while (notes.Count > 0)
        {
            Start();
            Finish();
        }

        var count = sheets.Count;
        var chapters = new Dictionary<int, string?>(); // Último título numerado de cada nivel que usan las secciones.
        ImmutableArray<LaidOutPage> pages = [.. sheets.Select((s, i) =>
        {
            var numbering = s.Sheet.Numbering;
            foreach (var level in sections.Select(x => x.Page.Numbering.ChapterLevel).OfType<int>().Distinct())
            {
                chapters[level] = ChapterOn(s.Items, level, first: numbering.ChapterLevel == level) ?? chapters.GetValueOrDefault(level);
            }

            var (header, footer, number) = (PageStory.None(s.Sheet.HeaderSlot), PageStory.None(s.Sheet.FooterSlot), string.Empty);
            if (s.Sheet.SectionIndex >= 0)
            {
                var (from, to) = spans[s.Sheet.SectionIndex];
                var fields = new PageFields(s.Sheet.Number, numbering, numbering.ChapterLevel is { } l ? chapters.GetValueOrDefault(l) : null, count, to - Math.Max(from, 1) + 1);
                (header, footer) = Decorate(s.Sheet, fields);
                number = numbering.Text(fields.Page, fields.Chapter);
            }

            if (recorder?.Kept(i, s, header, footer, number) is { } same)
            {
                return same;
            }

            return new LaidOutPage(s.Sheet.Page.Size, s.Sheet.Content, s.Items.InsertRange(0, PageBorder(s.Sheet)))
            {
                Header = header, Footer = footer, Section = s.Sheet.Section, Number = number, Swapped = s.Sheet.Swapped, Backdrop = Backdrop(s.Sheet), Prompts = Prompts(s.Sheet),
            };
        })];
        _trace = recorder?.Trace(sheets, spans, pages);
        return pages;
    }

    /// <summary>Número del primer título de un nivel que hay en una página (o del último), sin su punto; <c>null</c> si no hay.</summary>
    private string? ChapterOn(ImmutableArray<Primitive> items, int level, bool first)
    {
        var numbers = items.Where(i => i.Path.Length == 1).Select(i => _document.Blocks[i.Path[0]]).OfType<Paragraph>().Distinct(ReferenceEqualityComparer.Instance).Cast<Paragraph>()
            .Where(p => _labels.ContainsKey(p) && _document.Styles.Resolve(p).HeadingLevel == level)
            .Select(p => string.Concat(_labels[p].Text.Where(c => char.IsLetterOrDigit(c) || c == '.')).Trim('.'));
        return first ? numbers.FirstOrDefault() : numbers.LastOrDefault();
    }

    /// <summary>Fondo y dibujos fijos de la diapositiva de esta página.</summary>
    private ImmutableArray<Primitive> Backdrop(Sheet sheet)
    {
        if (sheet.Slide is not { } slide)
        {
            return Colored(sheet.Page);
        }

        var items = ImmutableArray.CreateBuilder<Primitive>();
        if (slide.Background is { } background)
        {
            items.Add(Draw(background, sheet.Page, -1));
        }

        items.AddRange(slide.Objects.Select(o => (Primitive)Draw(o, new Rect(Units.Dip(o.X), Units.Dip(o.Y), Units.Dip(o.Width), Units.Dip(o.Height)), -1)));
        return items.ToImmutable();
    }

    /// <summary>Los marcadores sin contenido de la diapositiva, con lo que invitan a escribir en ellos.</summary>
    private ImmutableArray<(int Inline, Rect Box, ImmutableArray<Primitive> Items)> Prompts(Sheet sheet)
    {
        var index = sheet.Section ?? _document.Blocks.Length - 1;
        if (sheet.Slide is null || !_document.IsAnchor(index))
        {
            return [];
        }

        var prompts = ImmutableArray.CreateBuilder<(int, Rect, ImmutableArray<Primitive>)>();
        foreach (var (inline, shape) in _document.ObjectsOf(index))
        {
            if (shape is not { Role: SlideRole.Title or SlideRole.Subtitle or SlideRole.Body, Picture: null, Chart: null, Rotation: 0, Floating: { } floating }
                || shape.Blocks is not [Paragraph { Inlines.IsEmpty: true } first])
            {
                continue;
            }

            var text = shape.Role switch
            {
                SlideRole.Title => "Haz clic para agregar un título",
                SlideRole.Subtitle => "Haz clic para agregar un subtítulo",
                _ => "Haz clic para agregar texto",
            };
            var box = new Rect(Units.Dip(floating.OffsetX ?? default), Units.Dip(floating.OffsetY ?? default), Units.Dip(shape.Width), Units.Dip(shape.Height));
            var prompt = shape with { Blocks = [first with { Inlines = [new TextRun(text)] }], Fill = null, Gradient = null, Pattern = null, FillPicture = null, Line = null, Effects = null, TextColor = "8C8C8C" };
            prompts.Add((inline, box, Draw(prompt, box, inline).Items));
        }

        return prompts.ToImmutable();
    }

    /// <summary>Alto de la raya que separa las notas del texto, con su aire.</summary>
    private const double NoteSeparator = 12;

    private static double NotesHeight(IEnumerable<Chunk> notes) => NoteSeparator + notes.Sum(n => n.Height);

    /// <summary>Líneas de las notas al pie a las que llama un trozo; las del final se apuntan en <paramref name="endnotes"/>.</summary>
    private List<Chunk> NotesOf(Chunk chunk, double width, List<Note> endnotes)
    {
        var lines = new List<Chunk>();
        foreach (var item in chunk.Items)
        {
            if (item is NoteCallPrimitive { Note.AtEnd: true } end)
            {
                endnotes.Add(end.Note);
            }
            else if (item is NoteCallPrimitive call)
            {
                lines.AddRange(LayoutNote(call.Note, width));
            }
        }

        return lines;
    }

    private IReadOnlyList<Chunk> LayoutNote(Note note, double width) => _cache.Note(note, (width, _document.Styles, StoryLabels(note.Blocks)), () => ComposeNote(note, width));

    private List<Chunk> ComposeNote(Note note, double width)
    {
        var lines = new List<Chunk>();
        for (var b = 0; b < note.Blocks.Length; b++)
        {
            // Con el índice del bloque en la nota, como lleva el del cuerpo el suyo: así se edita en la página.
            var index = b;
            lines.AddRange(Spaced(note.Blocks, b, LayoutBlock(note.Blocks[b], width)).Select(c => c with { Note = note, Items = [.. c.Items.Select(i => i.Place(default, [index]))] }));
        }

        return lines;
    }

    /// <summary>Pone al pie las líneas de notas que caben bajo <paramref name="top"/> y devuelve las demás.</summary>
    private static List<Chunk> PlaceNotes(ImmutableArray<Primitive>.Builder items, List<Chunk> notes, Rect content, double top)
    {
        var placed = ImmutableArray.CreateBuilder<Primitive>();
        var owners = ImmutableArray.CreateBuilder<(Note, int, int)>();
        var y = top + NoteSeparator;
        var n = 0;
        for (; n < notes.Count && (y + notes[n].Height <= content.Bottom + 0.01 || (n == 0 && top <= content.Top + (content.Height * 0.5))); n++)
        {
            if (notes[n].Note is { } note)
            {
                owners.Add((note, placed.Count, notes[n].Items.Length));
            }

            placed.AddRange(notes[n].Items.Select(i => i.Offset(new Vector(content.X, y))));
            y += notes[n].Height;
        }

        if (n > 0)
        {
            items.Add(new NotesPrimitive(placed.ToImmutable(), new Rect(content.X, top, content.Width, y - top), Separated: true) { Owners = owners.ToImmutable() });
        }

        return notes[n..];
    }

    /// <summary>Distancia automática de los números de línea al texto (0,25 in, como Word).</summary>
    private const double LineNumberDistance = 0.25 * Units.DipPerInch;

    /// <summary>Número de línea a la izquierda del texto, alineado a la derecha y en la línea base de la línea.</summary>
    private LabelPrimitive LineNumber(int number, TextPrimitive line, LineNumbering numbering)
    {
        var normal = _document.Styles.DefaultParagraph;
        var layout = new TextLayout(number.ToString(CultureInfo.InvariantCulture), new Typeface(Family(normal.FontFamily)),
            Units.FromPoints(normal.FontSize), Brushes.Black);
        var right = -(numbering.Distance is { } distance ? Units.Dip(distance) : LineNumberDistance);
        var baseline = line.Origin.Y + line.Line.Baseline;
        return new LabelPrimitive(new Rect(right - layout.Width, baseline - layout.Baseline, layout.Width, layout.Height), layout);
    }

    /// <summary>
    /// Alto del grupo que empieza en el trozo <paramref name="start"/> del bloque <paramref name="index"/>: ese trozo y
    /// los que le siguen mientras cada uno vaya con el siguiente, también en los bloques de después, con los espacios
    /// entre ellos. Se corta en un fin de sección y antes de un párrafo con salto de página anterior.
    /// </summary>
    private double Kept(int index, List<Chunk> chunks, int start, double width)
    {
        var height = 0d;
        var gaps = 0d;
        var list = chunks;
        for (var b = index; ;)
        {
            for (var i = start; i < list.Count; i++)
            {
                var chunk = list[i];
                if (chunk.IsGap)
                {
                    gaps += chunk.Height;
                    continue;
                }

                height += gaps + chunk.Height;
                gaps = 0;
                if (!chunk.KeepWithNext)
                {
                    return height - chunk.Hang - chunk.Give;
                }
            }

            if (_document.Blocks[b] is Paragraph { Section: not null } || ++b >= _document.Blocks.Length
                || (_document.Blocks[b] is Paragraph next && _document.Styles.Resolve(next).PageBreakBefore))
            {
                return height;
            }

            _looked = Math.Max(_looked, b + 1);
            list = [.. Spaced(_document.Blocks, b, LayoutBlock(_document.Blocks[b], width))];
            start = 0;
            if (_document.Blocks[b] is Paragraph anchor && Reach(anchor, default, default, 0) is > 0 and var reach)
            {
                return height + gaps + reach; // Lo que el texto rodea tampoco se separa de su título.
            }
        }
    }

    /// <summary>
    /// Capas de una página, como en Word: los objetos detrás del texto, el texto y lo que va en él, y encima los
    /// demás objetos flotantes; cada grupo de objetos en su orden de apilado.
    /// </summary>
    private static ImmutableArray<Primitive> Layered(ImmutableArray<Primitive>.Builder items) => items.All(i => i.Floating is null) ? items.ToImmutable() :
    [
        .. items.Where(i => i.Floating is { Wrap: TextWrap.BehindText }).OrderBy(i => i.Floating!.Order),
        .. items.Where(i => i.Floating is null),
        .. items.Where(i => i.Floating is { Wrap: not TextWrap.BehindText }).OrderBy(i => i.Floating!.Order),
    ];

    /// <summary>Secciones del documento en orden: cada párrafo con salto de sección cierra una; la última es la del documento.</summary>
    private List<SectionLayout> Sections()
    {
        var sections = new List<SectionLayout>();
        var inherited = HeaderSet.Empty;
        var fallback = _document.Page ?? PageSetup.Default;
        for (var i = 0; i < _document.Blocks.Length; i++)
        {
            if (_document.Blocks[i] is Paragraph { Section: { } section })
            {
                inherited = section.Headers.Inherit(inherited);
                sections.Add(new SectionLayout(section.Page ?? fallback, inherited, section.Start, i));
            }
        }

        sections.Add(new SectionLayout(fallback, _document.Headers.Inherit(inherited), _document.LastSectionStart, null));
        return sections;
    }

    /// <summary>
    /// Geometría de una página nueva. El texto empieza en el margen superior o, si el encabezado no cabe en él,
    /// bajo el encabezado; igual abajo con el pie. Un margen negativo fija la distancia sin que lo empujen.
    /// </summary>
    private Sheet NewSheet(SectionLayout section, int number, bool firstOfSection)
    {
        var setup = section.Page;
        var slots = section.Headers.SlotsFor(firstOfSection, number % 2 == 0, _document.EvenAndOddHeaders);
        var (header, footer) = (section.Headers[slots.Header], section.Headers[slots.Footer]);
        var page = new Rect(0, 0, Units.Dip(setup.Width), Units.Dip(setup.Height));
        var m = setup.Margins;
        var binding = _document.Binding;
        var left = Units.Dip(binding.Swaps(number) ? m.Right : binding.GutterAtTop ? m.Left : m.Left + m.Gutter);
        var width = Math.Max(Units.Dip(setup.TextWidth(binding)), Units.DipPerInch);
        if (binding.GutterAtTop && m.Top >= Length.Zero)
        {
            m = m with { Top = m.Top + m.Gutter };
        }

        var frame = new Rect(left, Math.Abs(Units.Dip(m.Top)), width, 0);
        var measured = new PageFields(number, setup.Numbering, null, number, number);
        var headerHeight = header is null ? 0 : Story(header, page, frame, 0, measured).Height;
        var footerHeight = footer is null ? 0 : Story(footer, page, frame, 0, measured).Height;
        var top = Units.Dip(m.Top) < 0 ? -Units.Dip(m.Top) : Math.Max(Units.Dip(m.Top), Units.Dip(m.Header) + headerHeight);
        var bottom = Units.Dip(m.Bottom) < 0 ? -Units.Dip(m.Bottom) : Math.Max(Units.Dip(m.Bottom), Units.Dip(m.Footer) + footerHeight);
        var content = new Rect(left, top, width, Math.Max(page.Height - top - bottom, Units.DipPerInch));
        return new Sheet(page, content, m, header, footer, setup.Borders) { Swapped = binding.Swaps(number), HeaderSlot = slots.Header, FooterSlot = slots.Footer, Section = section.Paragraph, Number = number, Numbering = setup.Numbering, Slide = setup.Slide };
    }

    /// <summary>
    /// Borde de página: cada lado a su distancia del borde del papel o, si se mide desde el texto, por fuera
    /// de los márgenes.
    /// </summary>
    private static ImmutableArray<Primitive> PageBorder(Sheet sheet)
    {
        if (sheet.Borders is not { } b)
        {
            return [];
        }

        var page = sheet.Page;
        var m = sheet.Margins;
        var (top, right, bottom, left) = (Units.FromPoints(b.TopSpace), Units.FromPoints(b.RightSpace), Units.FromPoints(b.BottomSpace), Units.FromPoints(b.LeftSpace));
        var box = b.FromPageEdge
            ? new Rect(new Point(left, top), new Point(page.Width - right, page.Height - bottom))
            : new Rect(
                new Point(sheet.Content.Left - left, Math.Abs(Units.Dip(m.Top)) - top),
                new Point(sheet.Content.Right + right, page.Height - Math.Abs(Units.Dip(m.Bottom)) + bottom));
        var items = ImmutableArray.CreateBuilder<Primitive>();
        AddBox(items, box, b.Sides);
        return items.ToImmutable();
    }

    /// <summary>Encabezado y pie de una página ya numerada.</summary>
    private (PageStory Header, PageStory Footer) Decorate(Sheet sheet, PageFields fields)
    {
        var header = sheet.Header is { } top
            ? new PageStory(top, sheet.HeaderSlot, Story(top, sheet.Page, sheet.Content, Units.Dip(sheet.Margins.Header), fields).Items)
            : PageStory.None(sheet.HeaderSlot);
        var footer = PageStory.None(sheet.FooterSlot);
        if (sheet.Footer is { } bottom)
        {
            var height = Story(bottom, sheet.Page, sheet.Content, 0, fields).Height;
            footer = new PageStory(bottom, sheet.FooterSlot, Story(bottom, sheet.Page, sheet.Content, sheet.Page.Height - Units.Dip(sheet.Margins.Footer) - height, fields).Items);
        }

        return (header, footer);
    }

    /// <summary>Maqueta un encabezado o pie a partir de <paramref name="top"/>, con los campos de página calculados.</summary>
    private (ImmutableArray<Primitive> Items, double Height) Story(HeaderFooter story, Rect page, Rect content, double top, PageFields fields) =>
        _cache.Story(story, _document, (page, content, top, _placed, fields, StoryLabels(story.Blocks)), () => ComposeStory(story, page, content, top, fields));

    /// <summary>Los números que salen en un encabezado, un pie o una nota.</summary>
    private string? StoryLabels(ImmutableArray<Block> blocks) =>
        blocks.Length == 1 ? LabelsOf(blocks[0]) : string.Join('\u0005', blocks.Select(LabelsOf));

    private (ImmutableArray<Primitive> Items, double Height) ComposeStory(HeaderFooter story, Rect page, Rect content, double top, PageFields fields)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var y = top;
        _fields = fields;
        try
        {
            for (var b = 0; b < story.Blocks.Length; b++)
            {
                var start = y;
                ReadOnlySpan<int> path = [b];
                if (!_placed && story.Blocks[b] is Paragraph { Frame: { } frame } framed)
                {
                    // Un párrafo con marco flota al lado del texto que lo sigue y no ocupa sitio.
                    items.AddRange(Framed(framed, frame, page, content, y).Select(i => i.Place(default, [b])));
                    continue;
                }

                foreach (var chunk in Spaced(story.Blocks, b, LayoutBlock(story.Blocks[b], content.Width)))
                {
                    foreach (var item in chunk.Items)
                    {
                        items.Add(item.Place(new Vector(content.X, y), path));
                    }

                    foreach (var floating in chunk.Floating)
                    {
                        items.Add(Anchor(floating, page, content, start, y).Place(default, path));
                    }

                    y += chunk.Height;
                }
            }
        }
        finally
        {
            _fields = null;
        }

        return (items.ToImmutable(), y - top);
    }

    /// <summary>Lo que se dibuja de un párrafo con marco, en su sitio de la página.</summary>
    private ImmutableArray<Primitive> Framed(Paragraph paragraph, ParagraphFrame frame, Rect page, Rect content, double y)
    {
        double Used(IEnumerable<Chunk> chunks) => chunks.SelectMany(c => c.Items).OfType<TextPrimitive>().Select(t => t.Line.WidthIncludingTrailingWhitespace).DefaultIfEmpty(0).Max();
        var width = frame.Width is { } own ? Units.Dip(own) : Math.Min(Used(LayoutBlock(paragraph with { Alignment = ParagraphAlignment.Left }, content.Width)) + 0.5, content.Width);
        var (from, room) = frame.Horizontal == FrameAnchor.Page ? (page.X, page.Width) : (content.X, content.Width);
        var x = frame.Alignment == PositionAlignment.None ? from + Units.Dip(frame.X) : Align(frame.Alignment, from, room, width);
        var top = Units.Dip(frame.Y) + (frame.Vertical switch { FrameAnchor.Page => page.Y, FrameAnchor.Margin => content.Y, _ => y });
        var items = ImmutableArray.CreateBuilder<Primitive>();
        foreach (var chunk in LayoutBlock(paragraph, Math.Max(width, 1)))
        {
            items.AddRange(chunk.Items.Select(i => i.Offset(new Vector(x, top))));
            top += chunk.Height;
        }

        return items.ToImmutable();
    }

    /// <summary>
    /// Texto que muestra un elemento con campo: el número de página, el total o las de la sección en encabezados y pies. El resto de
    /// fragmentos de un mismo resultado no muestran nada. <c>null</c> si se muestra su texto guardado.
    /// </summary>
    private string? FieldText(Inline inline, Inline? previous)
    {
        if (_fields is not { } fields || FieldCode.Parse(inline.Field) is not { } code)
        {
            return null;
        }

        var value = code.Name switch
        {
            "PAGE" => code.Format is { } format ? ListCounter.Format(format, fields.Page) : fields.Numbering.Text(fields.Page, fields.Chapter),
            "NUMPAGES" => ListCounter.Format(code.Format ?? NumberFormat.Arabic, fields.Total),
            "SECTIONPAGES" => ListCounter.Format(code.Format ?? NumberFormat.Arabic, fields.SectionTotal),
            _ => null,
        };
        return value is null ? null : previous?.Field == inline.Field ? string.Empty : value;
    }

    /// <summary>Imagen flotante pendiente de colocar, anclada al párrafo de <see cref="Path"/>.</summary>
    internal sealed record Floating(Inline Source, int Inline, ImmutableArray<int> Path)
    {
        /// <summary>Distancia de su ancla al borde de la columna.</summary>
        public double X { get; init; }

        public FloatingPlacement Placement => PlacementOf(Source)!;
    }

    /// <summary>Colocación de un objeto flotante (imagen o forma); <c>null</c> si va en línea.</summary>
    internal static FloatingPlacement? PlacementOf(Inline inline) => inline switch
    {
        Image image => image.Floating,
        PreservedInline { Shape: { } shape } => shape.Floating,
        PreservedInline { View: { } view } => view.Floating,
        _ => null,
    };

    /// <summary>Trozo indivisible del flujo, con sus elementos relativos a su esquina superior izquierda.</summary>
    /// <param name="Floating">Imágenes flotantes ancladas al párrafo que empieza en este trozo.</param>
    /// <param name="IsGap">Espacio antes o después de un párrafo.</param>
    /// <param name="BreakAfter">La línea termina en un salto de página: lo que sigue empieza página nueva.</param>
    /// <param name="KeepWithNext">
    /// Va en la misma página que el trozo siguiente (líneas viudas y huérfanas, conservar líneas juntas o con el siguiente).
    /// </param>
    internal sealed partial record Chunk(
        double Height, ImmutableArray<Primitive> Items, ImmutableArray<Floating> Floating, bool IsGap = false, bool BreakAfter = false, bool KeepWithNext = false)
    {
        private readonly ImmutableArray<Primitive> _items = Items;
        private readonly Lazy<ImmutableArray<Primitive>>? _drawing;

        public ImmutableArray<Primitive> Items
        {
            get => _drawing?.Value ?? _items;
            init => (_items, _drawing) = (value, null);
        }

        /// <summary>
        /// Trozo que no se dibuja hasta que se pide su contenido. Una fila que sigue en muchas páginas se parte en cada una: lo que
        /// queda se vuelve a partir, y dibujarlo entero cada vez, en cada tabla anidada, no servía de nada.
        /// </summary>
        public Chunk(double height, Func<ImmutableArray<Primitive>> draw)
            : this(height, [], []) => _drawing = new(draw);

        /// <summary>La línea termina en un salto de columna: lo que sigue va en la columna siguiente.</summary>
        public bool ColumnBreakAfter { get; init; }

        /// <summary>
        /// Lo que el interlineado múltiple deja vacío debajo del texto. Al final de la página puede salirse del margen, como en Word.
        /// </summary>
        public double Hang { get; init; }

        /// <summary>Lo que cambia el alto del texto si este trozo es el último: una línea de PowerPoint baja entonces lo que baja su letra.</summary>
        public double Foot { get; init; }

        /// <summary>Alto de una línea sencilla de su letra más alta, con el que PowerPoint mide los espacios que van en líneas.</summary>
        public double Letters { get; init; }

        /// <summary>Nota cuyo texto es este trozo, para editarla en la página.</summary>
        public Note? Note { get; init; }

        /// <summary>Filas de encabezado de su tabla, que se repiten si este trozo empieza página.</summary>
        public ImmutableArray<Chunk> Repeat { get; init; } = [];

        /// <summary>
        /// Parte el trozo, que es una fila de tabla, para que su comienzo quepa en el alto dado; devuelve ese comienzo y lo que
        /// sigue en la página siguiente, o <c>null</c> si no se puede. Es <c>null</c> en lo que no se parte.
        /// </summary>
        public Func<double, (Chunk Head, Chunk Tail)?>? Split { get; init; }

        /// <summary>
        /// El fondo y los lados del marco que su párrafo comparte con el anterior, de una altura a otra: el espacio que los separa también
        /// está dentro. <c>null</c> si no lo comparte.
        /// </summary>
        public Func<double, double, ImmutableArray<Primitive>>? Wall { get; init; }

        public static Chunk Gap(double height) => new(height, [], [], IsGap: true);
    }

    /// <summary>Trozos de un bloque (de la caché si el mismo bloque ya se maquetó con el mismo ancho).</summary>
    private IReadOnlyList<Chunk> LayoutBlock(Block block, double width)
    {
        // Los encabezados y pies se maquetan por página: sus campos cambian de una a otra.
        var labels = LabelsOf(block);
        if (_context != (null, 1, 0))
        {
            labels += string.Create(System.Globalization.CultureInfo.InvariantCulture, $"\u0004{_context.Color}\u0004{_context.Scale}\u0004{_context.Tighter}");
        }

        if (_fields is null && _cache.Find(block, width, _document, labels, _cell) is { } cached)
        {
            return cached;
        }

        var chunks = new List<Chunk>();
        switch (block)
        {
            case Paragraph paragraph:
                LayoutParagraph(paragraph, width, chunks);
                break;
            case Table table:
                LayoutTable(table, width, chunks);
                break;
            default:
                // Bloque conservado sin editar: se muestra su texto en gris.
                LayoutPreserved(block, width, chunks);
                break;
        }

        if (_fields is null)
        {
            _cache.Store(block, width, _document, labels, _cell, chunks);
        }

        return chunks;
    }

    /// <param name="band">
    /// Franja libre para una línea que empieza a cierta altura (relativa al comienzo del texto del párrafo) y
    /// tiene cierta altura; <c>null</c> si nada flota a su lado.
    /// </param>
    private void LayoutParagraph(Paragraph paragraph, double width, List<Chunk> chunks, Func<double, double, Band>? band = null)
    {
        var style = StyleOf(paragraph);
        var written = style;
        if (!_placed && !paragraph.PlainText.AsSpan().ContainsAnyExcept(' ', '\t'))
        {
            style = style with { FontFamily = paragraph.Mark.Font ?? style.FontFamily, FontSize = paragraph.Mark.Size ?? style.FontSize };
        }

        var alignment = paragraph.Alignment ?? style.Alignment;
        alignment = !style.RightToLeft ? alignment : alignment switch { ParagraphAlignment.Left => ParagraphAlignment.Right, ParagraphAlignment.Right => ParagraphAlignment.Left, _ => alignment };
        if (style.SpaceBefore > 0 && !_placed)
        {
            chunks.Add(Chunk.Gap(Units.FromPoints(style.SpaceBefore)));
        }

        var first = chunks.Count;
        var text = new TextBuilder(style, alignment, width, Units.FromPoints(style.DefaultTabStop ?? _document.Styles.DefaultTabStop), _document.Styles.FontSubstitutes)
        {
            Band = band is null ? null : height => band(chunks.Skip(first).Sum(c => c.Height), height),
            Scale = _context.Scale,
            FitsText = _placed,
            RightToLeft = style.RightToLeft,
            CountsSpaces = _document.Styles.OnlyStretchesSpaces,
            KeepsSlashes = !_placed,
            StretchesBreaks = !_placed && _document.Styles.KernsOnRequest && !_document.Styles.KeepsBrokenLines,
            MarkSize = _placed && paragraph.Mark.Size is { } ending ? Units.FromPoints(Scaled(ending, _context.Scale)) : null,
            KernFrom = _placed ? style.KernFrom ?? 0 : !_document.Styles.KernsOnRequest ? 0 : style.KernFrom ?? double.PositiveInfinity,
            Shrinks = !_placed && alignment == ParagraphAlignment.Justify && !_document.Styles.OnlyStretchesSpaces && !_document.Styles.JustifiesLow,
            Hyphenation = _document.Hyphenation.Automatic && !style.SuppressHyphenation ? _document.Hyphenation : null,
            Breaks = BreaksOf(paragraph, style, width),
        };
        if (_labels.TryGetValue(paragraph, out var label))
        {
            if (_placed)
            {
                text.SetSlideLabel(label.Text, label.Level, paragraph.Inlines.OfType<TextRun>().FirstOrDefault()?.Format ?? default);
            }
            else
            {
                // En Word el número va al tamaño de la marca de párrafo.
                text.SetLabel(label.Text, label.Level, _document.Styles.Shown(LabelLook(label.Level, paragraph.Mark), style));
            }
        }

        if (_openings.TryGetValue(paragraph, out var opening))
        {
            text.AppendMark(opening);
            text.Append(" ", default, null);
        }

        var contents = FieldCode.Parse(paragraph.Field) is { IsList: true };
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            switch (paragraph.Inlines[i])
            {
                case TextRun run when !_placed && run.Text.Length > 0 && _document.Styles.Shown(run.Format, style).Hidden:
                    text.AppendObject(run.Text.Length, default, frame => new PicturePrimitive([], frame));
                    break;
                case TextRun run:
                    var linkStart = text.Length;
                    text.Append(FieldText(run, i > 0 ? paragraph.Inlines[i - 1] : null) ?? run.Text, _placed ? run.Format : _document.Styles.Shown(run.Format, style),
                        KindOf(run.Wrapper) is var kind && kind == "hyperlink" && (contents || IsPlainLink(run)) ? null : kind); // Un índice no se ve como un enlace.
                    if (LinkTarget(run.Wrapper) is { Length: > 0 } target)
                    {
                        text.AddLink(linkStart, target);
                    }

                    break;
                case Bookmark { IsEnd: false } mark:
                    text.AddAnchor(mark.Name);
                    break;
                case PreservedInline { Shape.Floating: not null } preserved:
                    text.AppendFloating(new Floating(preserved, i, []));
                    break;
                case PreservedInline { Shape: { } shape } preserved:
                    AppendShape(text, shape, i, preserved.Text.Length, _document.Styles.Shown(preserved.Format, written), written);
                    break;
                case PreservedInline { CheckBox: { } box } preserved:
                    text.AppendCheckBox(box, preserved.Text.Length, _document.Styles.Shown(preserved.Format, style));
                    break;
                case PreservedInline { Ruby: { } ruby } preserved:
                    text.AppendRuby(ruby with { Format = _document.Styles.Shown(ruby.Format, style) }, preserved.Text, _document.Styles.Shown(preserved.Format, style));
                    break;
                case PreservedInline { View.Floating: not null } preserved:
                    text.AppendFloating(new Floating(preserved, i, []));
                    if (preserved.Text.Length > 0)
                    {
                        text.AppendObject(preserved.Text.Length, default, frame => new PicturePrimitive([], frame)); // Su texto se ve dentro del dibujo.
                    }

                    break;
                case PreservedInline { View: { } view } preserved:
                    var place = i;
                    var line = view.Width == Length.Zero; // Una línea horizontal ocupa el ancho del texto y Word le deja aire arriba y abajo.
                    var air = line ? Units.FromPoints(2.5) : 0;
                    var size = new Size(line ? Math.Max(width - Units.FromPoints(Math.Max(style.LeftIndent, 0) + Math.Max(style.RightIndent, 0)), 1) : Units.Dip(view.Width), Units.Dip(view.Height) + (2 * air));
                    text.AppendObject(preserved.Text.Length, size, frame => new PicturePrimitive([Draw(view, frame.Deflate(new Thickness(0, air)), place)], frame), _document.Styles.Shown(preserved.Format, written), written);
                    break;
                case PreservedInline { MarginTab: { } side } preserved when !_placed:
                    text.AppendMarginTab(side, _document.Styles.Shown(preserved.Format, style));
                    break;
                case PreservedInline preserved:
                    text.Append(preserved.Text, _placed ? preserved.Format : _document.Styles.Shown(preserved.Format, style), preserved.Kind);
                    break;
                case Image { Floating: not null } image:
                    text.AppendFloating(new Floating(image, i, []));
                    break;
                case Image image:
                    text.AppendImage(image, i, _cache.Bitmap(_document, image.ResourceId), Framed, _document.Styles.Shown(image.Format, written), written);
                    break;
                case Equation equation:
                    text.AppendEquation(equation, i);
                    break;
                case Note note:
                    text.AppendMark(_notes.GetValueOrDefault(note) ?? note.Mark ?? "*", note);
                    break;
            }
        }

        text.Flush(chunks);
        if (_placed)
        {
            SpaceOut(chunks, first, style);
        }
        else if (text.EndsInPageBreak && chunks.Count > first + 1)
        {
            chunks.RemoveAt(chunks.Count - 1); // Tras un salto de página al final, la marca del párrafo se queda en su línea y no abre otra, como en Word.
        }

        if (style.HeadingLevel is >= 1 and <= 9 and var level && !paragraph.Unlisted && paragraph.PlainText.Trim() is { Length: > 0 } title)
        {
            // La primera línea del título lo lleva, para los marcadores del PDF.
            for (var c = first; c < chunks.Count; c++)
            {
                var k = chunks[c].Items.IndexOf(chunks[c].Items.FirstOrDefault(i => i is TextPrimitive)!);
                if (k >= 0)
                {
                    chunks[c] = chunks[c] with { Items = chunks[c].Items.SetItem(k, (TextPrimitive)chunks[c].Items[k] with { Heading = (level, title) }) };
                    break;
                }
            }
        }

        if (IsHidden(paragraph))
        {
            // Un párrafo oculto, con su marca, no ocupa sitio.
            for (var c = first; c < chunks.Count; c++)
            {
                chunks[c] = chunks[c] with { Height = 0, Hang = 0 };
            }

            return;
        }

        Keep(chunks, first, style);
        ReleaseWritten(chunks, first);
        Frame(paragraph, style, width, chunks, first);

        if (style.SpaceAfter > 0 && !_placed)
        {
            chunks.Add(Chunk.Gap(Units.FromPoints(style.SpaceAfter)));
        }
    }

    /// <summary>
    /// Sombreado y bordes del párrafo, detrás de sus líneas: de la sangría izquierda a la derecha y un poco más, como Word. Cada
    /// borde visible pide su separación y su grosor. Los párrafos unidos a sus vecinos comparten el marco.
    /// </summary>
    private void Frame(Paragraph paragraph, ParagraphStyle style, double width, List<Chunk> chunks, int first)
    {
        if (!Framed(style) || chunks.Count == first)
        {
            return;
        }

        var (joinedBefore, joinedAfter) = _joins.GetValueOrDefault(paragraph);
        var borders = style.Borders;
        static double Thick(Border? border) => border is { IsVisible: true } b ? Units.FromPoints(b.Thickness) : 0;
        static double Room(Border? border, double usual) => border is { IsVisible: true } b ? Units.FromPoints(b.Space ?? usual) : 0;
        var beyond = Units.FromPoints(1.5);
        var left = Units.FromPoints(Math.Min(style.LeftIndent, style.LeftIndent + style.FirstLineIndent)) - beyond - Room(borders.Left, 4);
        var right = width - Units.FromPoints(style.RightIndent) + beyond + Room(borders.Right, 4);
        var fill = Units.Brush(style.Shading);

        // Aire arriba y abajo: un trozo más, pegado a la línea de al lado para que no se separen entre páginas.
        var top = joinedBefore ? borders.InsideHorizontal : borders.Top;
        if (top is { IsVisible: true })
        {
            chunks.Insert(first, new Chunk(Room(top, 1) + Thick(top), [], [], KeepWithNext: true));
        }

        if (!joinedAfter && borders.Bottom is { IsVisible: true })
        {
            chunks[^1] = chunks[^1] with { KeepWithNext = true };
            chunks.Add(new Chunk(Room(borders.Bottom, 1) + Thick(borders.Bottom), [], []));
        }

        // El fondo y los lados, entre dos alturas de un trozo.
        ImmutableArray<Primitive> Wall(double from, double to)
        {
            var drawn = ImmutableArray.CreateBuilder<Primitive>();
            if (fill is not null)
            {
                drawn.Add(new FillPrimitive(new Rect(left, from, right - left, to - from), fill));
            }

            if (borders.Left is { IsVisible: true } l)
            {
                drawn.Add(new LinePrimitive(new Point(left - (Thick(l) / 2), from), new Point(left - (Thick(l) / 2), to), l));
            }

            if (borders.Right is { IsVisible: true } r)
            {
                drawn.Add(new LinePrimitive(new Point(right + (Thick(r) / 2), from), new Point(right + (Thick(r) / 2), to), r));
            }

            return drawn.ToImmutable();
        }

        for (var i = first; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            var height = chunk.Height;
            var drawn = Wall(0, height).ToBuilder();
            if (i == first && top is { IsVisible: true } t)
            {
                drawn.Add(new LinePrimitive(new Point(left, Thick(t) / 2), new Point(right, Thick(t) / 2), t));
            }

            if (i == chunks.Count - 1 && !joinedAfter && borders.Bottom is { IsVisible: true } b)
            {
                drawn.Add(new LinePrimitive(new Point(left, height - (Thick(b) / 2)), new Point(right, height - (Thick(b) / 2)), b));
            }

            chunks[i] = chunk with { Items = drawn.ToImmutable().AddRange(chunk.Items), Wall = i == first && joinedBefore ? Wall : null };
        }
    }

    /// <summary>
    /// Marca qué líneas del párrafo (desde <paramref name="first"/>) van con la siguiente, como Word: todas si se
    /// conservan juntas; la primera y la penúltima con control de viudas y huérfanas, para que ninguna quede
    /// sola; y la última si el párrafo se conserva con el siguiente. Un salto de página manual corta la cadena.
    /// </summary>
    private static void Keep(List<Chunk> chunks, int first, ParagraphStyle style)
    {
        var count = chunks.Count - first;
        for (var i = 0; i < count; i++)
        {
            var chunk = chunks[first + i];
            var keep = i == count - 1
                ? style.KeepWithNext
                : style.KeepLinesTogether || (style.WidowControl && (i == 0 || i == count - 2));
            if (keep && !chunk.BreakAfter)
            {
                chunks[first + i] = chunk with { KeepWithNext = true };
            }
        }
    }

    /// <summary>
    /// Forma o cuadro de texto en línea: ocupa en la línea su tamaño, como una imagen, y dentro se maquetan sus
    /// párrafos con su margen interior. Lo que no cabe en su alto queda recortado, como en Word.
    /// </summary>
    /// <summary>A dónde lleva el vínculo de la cadena de envoltorios, si hay uno.</summary>
    private static string? LinkTarget(Wrapper? wrapper)
    {
        for (; wrapper is not null; wrapper = wrapper.Outer)
        {
            if (wrapper.Kind == Wrapper.Link)
            {
                return wrapper.Target;
            }
        }

        return null;
    }

    /// <summary>El vínculo no se distingue del texto: lo dice él o, en un archivo de Word, la falta de un estilo de carácter.</summary>
    private bool IsPlainLink(TextRun run)
    {
        var link = run.Wrapper;
        while (link is not null && link.Kind != Wrapper.Link)
        {
            link = link.Outer;
        }

        return link is not null && (link.IsPlain || (_document.Styles.StylesLinks && link.Origin is not null && (run.Format.Style is not { } id || _document.Styles.Characters.GetValueOrDefault(id) is { Color: not null })));
    }

    private void AppendShape(TextBuilder text, Shape shape, int inline, int length, RunFormat format, ParagraphStyle style) =>
        text.AppendObject(length, TextBuilder.Turned(new Size(Units.Dip(shape.Width), Units.Dip(shape.Height)), shape.Rotation),
            frame => Draw(shape, TextBuilder.Within(frame, new Size(Units.Dip(shape.Width), Units.Dip(shape.Height))), inline) with { Inline = inline }, format, style);

    /// <summary>
    /// Forma maquetada dentro de <paramref name="frame"/>: su contorno, su texto con el margen interior (arriba, en
    /// medio o abajo) y, si es un grupo, sus formas, imágenes y grupos en su sitio dentro de él.
    /// </summary>
    /// <param name="inline">Elemento del párrafo que es la forma: las rutas de su texto son <c>[elemento, hija, bloque...]</c>.</param>
    /// <param name="child">
    /// Forma suelta del grupo (<see cref="Shape.Leaves"/>) o, en un grupo anidado, la primera de las suyas; -1 si
    /// es la forma entera.
    /// </param>
    private ShapePrimitive Draw(Shape shape, Rect frame, int inline, int child = -1)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var leaf = Math.Max(child, 0);
        foreach (var part in shape.Children)
        {
            items.Add(Draw(part, new Rect(frame.X + Units.Dip(part.X), frame.Y + Units.Dip(part.Y), Units.Dip(part.Width), Units.Dip(part.Height)), inline, leaf));
            leaf += part.Leaves().Length;
        }

        if (shape.Picture is { } picture)
        {
            var bitmap = picture.Length == 0 ? null : _cache.Bitmap(_document, picture, shape.PictureLook);
            items.Add(new ImagePrimitive(bitmap, frame, new Image(picture, shape.Width, shape.Height, null, shape.Crop), inline));
        }

        if (shape.Chart is { } chart)
        {
            items.Add(new ChartPrimitive(chart, frame));
        }

        if (!shape.Diagram.IsEmpty)
        {
            // Sus formas se dibujan dentro de un dibujo cerrado: su texto se ve, pero no es una historia que editar.
            var parts = Fitted(shape.Diagram, inline).Select(p => (Primitive)Draw(p, new Rect(frame.X + Units.Dip(p.X), frame.Y + Units.Dip(p.Y), Units.Dip(p.Width), Units.Dip(p.Height)), inline));
            items.Add(new PicturePrimitive([.. parts], frame));
        }

        if (!shape.Blocks.IsEmpty)
        {
            // El texto va en el rectángulo de su geometría: en una elipse, el inscrito, como en Office.
            var inscribed = shape.TextBox ?? (shape.Geometry == ShapeGeometry.Ellipse && shape.Paths.IsEmpty ? new InnerBox(0.1464, 0.1464, 0.8536, 0.8536) : new InnerBox(0, 0, 1, 1));
            var padding = new Thickness(
                Units.Dip(shape.PaddingLeft) + (frame.Width * inscribed.Left),
                Units.Dip(shape.PaddingTop) + (frame.Height * inscribed.Top),
                Units.Dip(shape.PaddingRight) + (frame.Width * (1 - inscribed.Right)),
                Units.Dip(shape.PaddingBottom) + (frame.Height * (1 - inscribed.Bottom)));
            var blocks = shape.Blocks;
            var outer = _context;
            _context = (shape.TextColor, shape.TextScale, shape.LineReduction);
            // El texto girado se maqueta en su propia caja, derecha y centrada en la de la forma, y luego se gira.
            var turn = ((shape.TextAngle % 360) + 360) % 360;
            var area = frame;
            if (Math.Abs((turn % 180) - 90) < 45)
            {
                area = frame.CenterRect(new Rect(0, 0, frame.Height, frame.Width));
                padding = turn < 180
                    ? new Thickness(padding.Top, padding.Right, padding.Bottom, padding.Left)
                    : new Thickness(padding.Bottom, padding.Left, padding.Top, padding.Right);
            }

            var width = Math.Max(area.Width - padding.Left - padding.Right, 1);
            if (shape.Warp != TextWarp.None)
            {
                // El texto curvado de Word no se parte en líneas: la curva lo encoge o lo estira entero.
                var (wide, _) = Compose(blocks, 100_000, [inline, child]);
                width = Math.Max(width, wide.OfType<TextPrimitive>().Select(t => t.Line.WidthIncludingTrailingWhitespace + 1).DefaultIfEmpty(0).Max());
            }

            var room = area.Height - padding.Top - padding.Bottom;
            var shift = 0d;
            if (shape.NoWrap && shape.Warp == TextWarp.None)
            {
                // Sin ajuste de línea el texto sale de su caja, a los lados que diga su alineación.
                var (wide, _) = Compose(blocks, 100_000, [inline, child]);
                var needed = wide.OfType<TextPrimitive>().Select(t => t.Line.WidthIncludingTrailingWhitespace + t.Line.Start + 1).DefaultIfEmpty(0).Max();
                if (blocks.OfType<Paragraph>().FirstOrDefault() is { } first && needed is > 0 and < 100_000 && needed > width)
                {
                    shift = (first.Alignment ?? StyleOf(first).Alignment) switch
                    {
                        _ when shape.CentersText => (width - needed) / 2,
                        ParagraphAlignment.Center => (width - needed) / 2,
                        ParagraphAlignment.Right => width - needed,
                        _ => 0,
                    };
                    width = needed;
                }
            }

            var (text, height) = _placed ? ComposeSlideText(shape, ref width, ref shift, room, [inline, child]) : Compose(blocks, width, [inline, child]);
            _context = outer;
            var top = shape.TextAnchor switch
            {
                ShapeTextAnchor.Center => (room - height) / 2,
                ShapeTextAnchor.Bottom => room - height,
                _ => 0,
            };
            var inner = new Vector(area.X + padding.Left + shift, area.Y + padding.Top + top);
            var placed = text.Select(i => i.Offset(inner));
            if (turn == 0)
            {
                items.AddRange(placed);
            }
            else
            {
                items.Add(new ShapePrimitive([.. placed], area) { Angle = turn, Overflows = _placed });
            }
        }

        return new ShapePrimitive(items.ToImmutable(), frame)
        {
            Geometry = shape.Geometry,
            WarpCurves = shape.Warp == TextWarp.None ? [] : shape.WarpCurves.IsEmpty ? ShapeOutlines.Curves(shape.Warp) : shape.WarpCurves,
            Flow = shape.Blocks.OfType<Paragraph>().FirstOrDefault() is not { } led ? 0
                : (led.Alignment ?? StyleOf(led).Alignment) switch { ParagraphAlignment.Center => 0.5, ParagraphAlignment.Right => 1, _ => 0 },
            Paths = shape.Outline(),
            Angle = shape.Rotation,
            Corner = shape.Corner,
            Fill = ShapeBrushes.Fill(shape, id => _cache.Bitmap(_document, id, shape.PictureLook).Value),
            Outline = ShapeBrushes.Pen(shape),
            Bands = shape.LineBands,
            HeadEnd = shape.HeadArrow ? shape.HeadEnd ?? new LineEnd() : null,
            TailEnd = shape.TailArrow ? shape.TailEnd ?? new LineEnd() : null,
            Effects = _cache.Effects(shape),
            FlipHorizontal = shape.FlipHorizontal,
            FlipVertical = shape.FlipVertical,
            Overflows = _placed,
        };
    }

    /// <summary>La forma que dibuja una imagen que no es un simple rectángulo; <c>null</c> en las demás.</summary>
    private ShapePrimitive? Framed(Image image, Rect box, int inline) =>
        image.Frame is null ? null : Draw(image.AsShape(), box, inline);

    /// <summary>Aspecto del texto según su envoltorio: lo eliminado manda sobre lo insertado y esto sobre un enlace.</summary>
    private static string? KindOf(Wrapper? wrapper) =>
        wrapper is null ? null
        : wrapper.Is(Wrapper.Deletion) ? "del"
        : wrapper.Is(Wrapper.Insertion) ? "ins"
        : wrapper.Is(Wrapper.Link) ? "hyperlink"
        : null;

    private void LayoutPreserved(Block block, double width, List<Chunk> chunks)
    {
        var text = new TextBuilder(_document.Styles.DefaultParagraph, ParagraphAlignment.Left, width, Units.FromPoints(_document.Styles.DefaultTabStop), _document.Styles.FontSubstitutes);
        text.Append(block.PlainText, default, "preserved");
        var first = chunks.Count;
        text.Flush(chunks);
        if (block is PreservedBlock { IsMark: true })
        {
            chunks[first] = chunks[first] with { Height = 0, Hang = 0 };
        }
    }

    /// <summary>Imagen o forma flotante en su marco de referencia, por desplazamiento o alineación.</summary>
    private Primitive Anchor(Floating floating, Rect page, Rect content, double paragraphTop, double lineTop, Rect? column = null)
    {
        var f = floating.Placement;
        var (frame, _) = FrameOf(f, page, content, column ?? content, paragraphTop, lineTop);
        var box = BoxOf(floating, page, content, column ?? content, paragraphTop, lineTop);
        if (floating.Source is PreservedInline { Shape: { } drawing })
        {
            ShapePrimitive drawn = Draw(drawing, box, floating.Inline) with { Placement = f, Inline = floating.Inline, Frame = frame, Path = floating.Path };
            return drawn;
        }

        if (floating.Source is PreservedInline { View: { } view })
        {
            return new PicturePrimitive([Draw(view, box, floating.Inline)], box) { Placement = f };
        }

        var source = (Image)floating.Source;
        return new ImagePrimitive(_cache.Bitmap(_document, source.ResourceId), box, source, floating.Inline, frame) { Path = floating.Path, Framed = Framed(source, box, floating.Inline) };
    }

    private static double Align(PositionAlignment align, double start, double size, double extent) => align switch
    {
        PositionAlignment.Center => start + ((size - extent) / 2),
        PositionAlignment.End or PositionAlignment.Outside => start + size - extent,
        _ => start,
    };

    /// <summary>Celda ya maquetada: su columna, su ancho, su contenido y las filas que abarca si está combinada.</summary>
    private sealed record LaidOutCell(TableCell Cell, int Column, int Span, double X, double Width, Strip Lines, double Height, int Rows, Thickness Padding, TablePart? Part)
    {
        /// <summary>Ancho de su contenido.</summary>
        public double Inside => Math.Max(Width - Padding.Left - Padding.Right, 1);
    }

    /// <summary>Aire de una celda: el suyo, el de su tabla, el del estilo de esta o el de Word o PowerPoint.</summary>
    private Thickness PaddingOf(TableCell cell, CellMargins table) => cell.Padding is { } own
        ? new Thickness(Units.Dip(own.Left), Units.Dip(own.Top), Units.Dip(own.Right), Units.Dip(own.Bottom))
        : _placed ? new Thickness(0.1 * Units.DipPerInch, 0.05 * Units.DipPerInch) : cell.Margins.Or(table) is var margins ? new Thickness(
            margins.Left is { } l ? Units.Dip(l) : CellPadding, Units.Dip(margins.Top ?? Length.Zero), margins.Right is { } r ? Units.Dip(r) : CellPadding, Units.Dip(margins.Bottom ?? Length.Zero))
        : default;

    /// <summary>
    /// Maqueta una tabla fila a fila, como Word: cada fila mide lo que su contenido o su alto mínimo, y una celda
    /// combinada en vertical reparte su contenido entre las filas que abarca (solo la última crece si no cabe).
    /// El contenido se coloca arriba, en medio o abajo de su celda. La sangría desplaza toda la tabla, también
    /// fuera del margen si es negativa.
    /// </summary>
    private void LayoutTable(Table table, double width, List<Chunk> chunks)
    {
        var surroundings = (_context, _cell, _nesting);
        var look = _document.Styles.StyleOf(table);
        var margins = table.Margins.Or(look?.Margins ?? default);
        var spacing = !_placed && table.CellSpacing is { } apart ? Units.Dip(apart) : (double?)null;
        var (columns, beyond) = GridOf(table, width);
        var borders = _document.Styles.BordersOf(table);
        var total = columns.Sum();
        var indent = table.Floating is not null ? -beyond.Left : table.Alignment switch
        {
            ParagraphAlignment.Center => (width - total) / 2,
            ParagraphAlignment.Right => width - total + beyond.Right,
            _ => Units.Dip(table.Indent) - beyond.Left,
        };
        if (beyond == default && !_placed && spacing is null or 0 && table.Alignment == ParagraphAlignment.Left && table.Rows is [{ Cells: [var edge, ..] }, ..]
            && (edge.Borders.Left ?? table.Borders.Left ?? look?.PartOf(table.Look, 0, table.Rows.Length, 0, Math.Max(edge.GridSpan, 1), columns.Length).Borders.Left ?? borders.Left) is { IsVisible: true } side)
        {
            indent += Units.FromPoints(side.Thickness) / 2; // El borde va dentro del margen.
        }

        static double Thick(Border? border) => border is { IsVisible: true } line ? Units.FromPoints(line.Thickness) : 0;
        var frame = table.Borders.Or(borders);

        // Primero el contenido de cada celda, para conocer el alto de las filas.
        var rows = new List<List<LaidOutCell>>();
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var cells = new List<LaidOutCell>();
            var (column, x) = (0, indent);
            var row = table.Rows[r];
            for (var c = 0; c < row.Cells.Length; c++)
            {
                var cell = row.Cells[c];
                var span = Math.Max(cell.GridSpan, 1);
                var w = ColumnsWidth(columns, column, span);
                var padding = PaddingOf(cell, margins);
                var part = look?.PartOf(table.Look, r, table.Rows.Length, column, span, columns.Length);
                if (spacing is { } gap)
                {
                    // Con espacio entre celdas, cada una tiene su recuadro dentro de su hueco.
                    var own = Sides(new LaidOutCell(cell, column, span, x, w, new Strip([]), 0, 1, padding, part), r);
                    var around = Around(gap, r, column, span);
                    var (left, right) = gap > 0 ? (Thick(own.Left), Thick(own.Right)) : (0, 0); // Sin separación, el borde va entre las dos celdas.
                    padding = new Thickness(padding.Left + around.Left + left, padding.Top + around.Top + Thick(own.Top), padding.Right + around.Right + right, padding.Bottom + around.Bottom + Thick(own.Bottom));
                }

                var outer = _cell;
                _cell = part;
                _nesting++;
                var lines = cell.Merge == VerticalMerge.Continue ? new Strip([]) : new Strip(Lines(cell.Blocks, Math.Max(w - padding.Left - padding.Right, 1), [r, c]));
                _nesting--;
                _cell = outer;
                var h = lines.Height + lines.Foot + padding.Top + padding.Bottom;
                var merged = cell.Merge == VerticalMerge.Restart ? 1 + MergedBelow(table, r, column) : 1;
                cells.Add(new LaidOutCell(cell, column, span, x, w, lines, h, merged, padding, part));
                column += span;
                x += w;
            }

            rows.Add(cells);
        }

        var heights = new double[table.Rows.Length];
        for (var r = 0; r < heights.Length; r++)
        {
            // En Word el alto que pide una fila no cuenta los márgenes de sus celdas; si es exacto, solo le suma el de arriba.
            var (above, below) = _placed || rows[r].Count == 0 ? (0, 0) : (rows[r].Max(c => c.Padding.Top), rows[r].Max(c => c.Padding.Bottom));
            heights[r] = table.Rows[r] is { FixedHeight: true, MinHeight: var exact } ? Units.Dip(exact) + above : Math.Max(table.Rows[r].MinHeight.Emu > 0 ? Units.Dip(table.Rows[r].MinHeight) + above + below : 0, rows[r].Where(c => c.Rows == 1).Select(c => c.Height).DefaultIfEmpty(0).Max());
        }

        // En Word el borde de arriba de una fila le añade su grosor, y el de abajo, a la última.
        var ruled = new double[heights.Length + 1];
        if (spacing is not null)
        {
            (ruled[0], ruled[^1]) = (Thick(frame.Top), Thick(frame.Bottom));
            heights[0] += ruled[0];
            heights[^1] += ruled[^1];
        }
        else if (!_placed)
        {
            for (var r = 0; r < heights.Length; r++)
            {
                var (top, bottom) = (0d, 0d);
                foreach (var cell in rows[r])
                {
                    var sides = Sides(cell, r);
                    top = Math.Max(top, sides.Top is { IsVisible: true } above ? above.Thickness : 0);
                    bottom = Math.Max(bottom, sides.Bottom is { IsVisible: true } below ? below.Thickness : 0);
                }

                // El que solo pone la fila de encima cabe en el margen de arriba de las celdas; el de la fila se le suma.
                ruled[r] = top > 0 ? Math.Max(ruled[r], Units.FromPoints(top)) : Math.Max(ruled[r] - rows[r].Select(c => c.Padding.Top).DefaultIfEmpty(0).Max(), 0);
                ruled[r + 1] = Units.FromPoints(bottom);
            }

            for (var r = 0; r < heights.Length; r++)
            {
                heights[r] += ruled[r] + (r == heights.Length - 1 ? ruled[r + 1] : 0);
            }
        }

        // El espacio entre dos celdas lo ponen a medias; el del borde de la tabla mide lo mismo y es todo de la celda, como en Word.
        Thickness Around(double gap, int r, int column, int span) =>
            new(column == 0 ? 2 * gap : gap, r == 0 ? 2 * gap : gap, column + span >= columns.Length ? 2 * gap : gap, r == table.Rows.Length - 1 ? 2 * gap : gap);

        // Bordes de una celda: los suyos, los de la tabla, los de la parte del estilo en la que está y los de todo el estilo.
        BorderSet Sides(LaidOutCell cell, int r)
        {
            var (top, bottom, left, right) = spacing is null ? (r == 0, r == table.Rows.Length - 1, cell.Column == 0, cell.Column + cell.Span >= columns.Length) : default;
            BorderSet Of(BorderSet set) => new(top ? set.Top : set.InsideHorizontal, bottom ? set.Bottom : set.InsideHorizontal, left ? set.Left : set.InsideVertical, right ? set.Right : set.InsideVertical);
            var all = cell.Cell.Borders.Or(Of(table.Rows[r].Borders)).Or(Of(table.Borders)).Or(cell.Part?.Borders ?? default).Or(Of(borders));
            return all with { Top = cell.Cell.Merge == VerticalMerge.Continue ? null : all.Top, Bottom = ContinuesBelow(table, r, cell.Column) ? null : all.Bottom };
        }

        // Una celda combinada que no cabe en sus filas agranda la última de ellas.
        for (var r = 0; r < heights.Length; r++)
        {
            foreach (var cell in rows[r].Where(c => c.Rows > 1))
            {
                var last = Math.Min(r + cell.Rows, heights.Length) - 1;
                var available = heights.Skip(r).Take(last - r + 1).Sum();
                heights[last] += Math.Max(cell.Height - available, 0);
            }
        }

        for (var r = 0; r < table.Rows.Length; r++)
        {
            var splits = !_placed && !table.Rows[r].KeepTogether && !table.Rows[r].RepeatHeader && rows[r].TrueForAll(c => c.Rows == 1 && c.Cell.Merge == VerticalMerge.None);
            chunks.Add((splits ? Rest(r, rows[r], heights[r]) : Piece(r, rows[r], heights[r])) with { KeepWithNext = RoomOf(rows[r]) is null && KeepsRow(table, rows, r), Room = RoomOf(rows[r]) });
        }

        // El último corte se recuerda: al escribir en otra parte, la tabla sale de la caché y se parte por los mismos sitios. Los
        // de una tabla anidada ya van en el de la de fuera.
        Func<double, (Chunk Head, Chunk Tail)?> Once(Func<double, (Chunk Head, Chunk Tail)?> split)
        {
            if (surroundings._nesting > 0)
            {
                return split;
            }

            (double Room, (Chunk Head, Chunk Tail)? Parts)? last = null;
            return room => (last is { } known && known.Room == room ? known : (last = (room, split(room))).Value).Parts;
        }

        // Una fila que no cabe sigue en la página siguiente: cada celda se parte por donde le toca, si en todas cabe algo.
        (Chunk Head, Chunk Tail)? Break(int r, List<LaidOutCell> cells, double room)
        {
            var (heads, tails) = (new List<LaidOutCell>(), new List<LaidOutCell>());
            var more = false;
            foreach (var cell in cells)
            {
                var frame = cell.Padding.Top + cell.Padding.Bottom;
                var (head, tail) = cell.Lines.Part(room - frame - ruled[r], _document.Styles.SplitsRowsAnywhere);
                if (head.Count == 0 && tail.Count > 0)
                {
                    return null;
                }

                more |= tail.Count > 0;
                heads.Add(cell with { Lines = head, Height = head.Height + frame });
                tails.Add(cell with { Lines = tail, Height = tail.Height + frame });
            }

            if (!more)
            {
                return null;
            }

            var (top, bottom) = (Math.Min(heads.Max(c => c.Height) + ruled[r], room), tails.Max(c => c.Height) + ruled[r] + (r == heights.Length - 1 ? ruled[r + 1] : 0));
            return (Piece(r, heads, top), Rest(r, tails, bottom));
        }

        // Cada trozo recuerda solo sus celdas: si compartieran función, lo que queda de la tabla retendría todas las páginas anteriores.
        Chunk Piece(int r, List<LaidOutCell> cells, double height) => new(height, () => Draw(r, cells, height));
        Chunk Rest(int r, List<LaidOutCell> cells, double height) => Piece(r, cells, height) with { Split = Once(room => Break(r, cells, room)) };

        // Se dibuja más tarde, con lo que rodeaba a la tabla al maquetarla: de ello depende el texto de las formas de sus celdas.
        ImmutableArray<Primitive> Draw(int r, List<LaidOutCell> cells, double height)
        {
            var now = (_context, _cell, _nesting);
            (_context, _cell, _nesting) = surroundings;
            try
            {
                return DrawRow(r, cells, height);
            }
            finally
            {
                (_context, _cell, _nesting) = now;
            }
        }

        ImmutableArray<Primitive> DrawRow(int r, List<LaidOutCell> cells, double height)
        {
            var primitives = ImmutableArray.CreateBuilder<Primitive>();
            var start = table.RightToLeft ? width - indent - total : indent;
            foreach (var cell in cells)
            {
                var (cx, w) = (table.RightToLeft ? width - cell.X - cell.Width : cell.X, cell.Width);
                var box = cell.Rows == 1 ? height : heights.Skip(r).Take(cell.Rows).Sum();
                var top = cell.Cell.VerticalAlignment switch
                {
                    CellAlignment.Center => ruled[r] + ((box - ruled[r] - cell.Height) / 2),
                    CellAlignment.Bottom => box - cell.Height,
                    _ => ruled[r],
                };
                // El fondo va primero; el de una celda combinada cubre todas sus filas (las que la continúan no pintan).
                if (cell.Cell.Merge != VerticalMerge.Continue && Units.Brush(cell.Cell.Shading ?? cell.Part?.Shading) is { } fill)
                {
                    primitives.Add(new FillPrimitive(new Rect(cx, 0, w, box).Deflate(spacing is { } inset ? Around(inset, r, cell.Column, cell.Span) : default), fill));
                }

                var cellIndex = cells.IndexOf(cell);
                primitives.Add(new CellPrimitive(new Rect(cx, 0, w, box)) { Path = [r, cellIndex], Air = _placed ? 0 : ruled[r] + cells.Max(c => c.Padding.Top) + cells.Max(c => c.Padding.Bottom) });
                var offset = new Vector(cx + cell.Padding.Left, Math.Max(top, 0) + cell.Padding.Top);
                foreach (var item in Stack(cell.Lines.All(), cell.Inside).Items)
                {
                    primitives.Add(item.Offset(offset));
                }

                var sides = Sides(cell, r);
                sides = table.RightToLeft ? sides with { Left = sides.Right, Right = sides.Left } : sides;
                if (spacing is { } gap)
                {
                    AddBox(primitives, new Rect(cx, r == 0 ? ruled[0] : 0, w, box - (r == 0 ? ruled[0] : 0)).Deflate(Around(gap, r, cell.Column, cell.Span)), sides);
                    AddBox(primitives, new Rect(cx, 0, w, height), new BorderSet(
                        r == 0 ? frame.Top : null, r == heights.Length - 1 ? frame.Bottom : null, cell.Column == 0 ? frame.Left : null, cell.Column + cell.Span >= columns.Length ? frame.Right : null));
                }
                else
                {
                    // El borde de arriba va dentro de la fila y el de abajo lo comparte con la siguiente.
                    var last = r == heights.Length - 1;
                    var ends = new Sides4(cx <= start + 0.1, r == 0, cx + w >= start + total - 0.1, last);
                    AddBox(primitives, new Rect(new Point(cx, ruled[r] / 2), new Point(cx + w, height + (last ? -ruled[r + 1] / 2 : ruled[r + 1] / 2))), sides, ends);
                }
            }

            return primitives.ToImmutable();
        }

        // Las primeras filas marcadas como encabezado se repiten arriba de cada página por la que sigue la tabla, como en Word.
        var headers = table.Rows.TakeWhile(r => r.RepeatHeader).Count();
        if (headers > 0 && headers < table.Rows.Length)
        {
            var first = chunks.Count - table.Rows.Length;
            ImmutableArray<Chunk> repeat = [.. chunks.Skip(first).Take(headers).Select(c => new Chunk(c.Height, [new RepeatedPrimitive(c.Items)], []))];
            for (var r = first + headers; r < chunks.Count; r++)
            {
                chunks[r] = chunks[r] with { Repeat = repeat };
            }
        }
        else if (spacing is > 0 and var apartRows)
        {
            // La fila que empieza página tiene encima el espacio entero, como la primera.
            for (var r = chunks.Count - table.Rows.Length + 1; r < chunks.Count; r++)
            {
                chunks[r] = chunks[r] with { Repeat = [new Chunk(apartRows, [], [])] };
            }
        }
    }

    /// <summary>
    /// Verdadero si la fila va en la misma página que la siguiente: un párrafo suyo se conserva con el siguiente
    /// (así se mantiene junta una tabla en Word) o una celda combinada en vertical sigue en la fila de abajo.
    /// </summary>
    private bool KeepsRow(Table table, List<List<LaidOutCell>> rows, int row)
    {
        for (var r = 0; r <= row; r++)
        {
            if (rows[r].Exists(c => c.Rows > 1 && r + c.Rows - 1 > row) && row < table.Rows.Length - 1)
            {
                return true;
            }
        }

        return table.Rows[row].Cells.Any(c => c.Blocks.OfType<Paragraph>().Any(p => _document.Styles.Resolve(p).KeepWithNext));
    }

    /// <summary>Filas siguientes que continúan la combinación vertical que empieza en <paramref name="row"/>.</summary>
    private static int MergedBelow(Table table, int row, int column)
    {
        var count = 0;
        while (ContinuesBelow(table, row + count, column))
        {
            count++;
        }

        return count;
    }

    /// <summary>Los lados de una celda que son de fuera de su tabla.</summary>
    private readonly record struct Sides4(bool Left, bool Top, bool Right, bool Bottom);

    private static void AddBox(ImmutableArray<Primitive>.Builder items, Rect box, BorderSet sides, Sides4? edges = null)
    {
        var outer = edges ?? new Sides4(true, true, true, true);
        Add(box.TopLeft, box.TopRight, sides.Top, outer.Top, 1, outer.Left, outer.Right);
        Add(box.BottomLeft, box.BottomRight, sides.Bottom, outer.Bottom, -1, outer.Left, outer.Right);
        Add(box.TopLeft, box.BottomLeft, sides.Left, outer.Left, 1, outer.Top, outer.Bottom);
        Add(box.TopRight, box.BottomRight, sides.Right, outer.Right, -1, outer.Top, outer.Bottom);

        // En una esquina de la tabla cada trazo de un borde múltiple sigue en el del otro lado; los de dentro acaban en el de fuera.
        void Add(Point from, Point to, Border? border, bool isOuter, int inward, bool atStart, bool atEnd)
        {
            if (border is { IsVisible: true } visible)
            {
                items.Add(new LinePrimitive(from, to, visible) { Start = End(atStart), End = End(atEnd) });
            }

            StripeEnd End(bool atEdge) => !atEdge ? default : isOuter ? new StripeEnd(inward, false) : new StripeEnd(0, true);
        }
    }

    /// <summary>Verdadero si la celda de la fila siguiente en la misma columna continúa una combinación vertical.</summary>
    private static bool ContinuesBelow(Table table, int row, int column)
    {
        if (row + 1 >= table.Rows.Length)
        {
            return false;
        }

        var start = 0;
        foreach (var cell in table.Rows[row + 1].Cells)
        {
            if (start == column)
            {
                return cell.Merge == VerticalMerge.Continue;
            }

            start += Math.Max(cell.GridSpan, 1);
        }

        return false;
    }

    private static double ColumnsWidth(double[] columns, int start, int span)
    {
        var width = 0d;
        for (var c = start; c < start + span && c < columns.Length; c++)
        {
            width += columns[c];
        }

        return width;
    }

    /// <summary>
    /// Trozos del bloque <paramref name="index"/> sin el espacio que se come "No agregar espacio entre párrafos
    /// del mismo estilo": el de después si el siguiente párrafo tiene su estilo y el de antes si lo tiene el
    /// anterior, cada uno según el párrafo que lo pone.
    /// </summary>
    private IEnumerable<Chunk> Spaced(ImmutableArray<Block> blocks, int index, IReadOnlyList<Chunk> chunks)
    {
        if (blocks[index] is not Paragraph paragraph || chunks.Count < 2)
        {
            return chunks;
        }

        if (_placed)
        {
            return SpacedOnSlide(chunks, index == 0, index == blocks.Length - 1);
        }

        var hasBefore = chunks[0].IsGap;
        var before = hasBefore ? SpaceBefore(blocks, index) : 0;
        var ends = index == blocks.Length - 1 && !_placed && blocks != _document.Blocks && _document.Styles.Resolve(paragraph, _cell).SpaceAfter == ParagraphFormat.WebSpace;
        var skipLast = chunks[^1].IsGap && (ends || IsHidden(paragraph) || _document.Styles.SpaceBelow(paragraph, index + 1 < blocks.Length ? blocks[index + 1] as Paragraph : null, _cell) == 0);

        // Esto corre con cada párrafo del documento a cada tecla.
        var spaced = new List<Chunk>(chunks.Count);
        if (before > 0)
        {
            spaced.Add(Chunk.Gap(before));
        }

        for (var i = hasBefore ? 1 : 0; i < chunks.Count - (skipLast ? 1 : 0); i++)
        {
            spaced.Add(chunks[i]);
        }

        return spaced;
    }

    /// <summary>La fuente o, si el equipo no la tiene, otra que mida lo mismo.</summary>
    private static FontFamily Family(string? font, ImmutableDictionary<string, string>? substitutes = null)
    {
        var names = Fonts.WithSubstitutes(font ?? Fonts.Default);
        return OfficeFonts.Family(font is not null && substitutes?.GetValueOrDefault(font) is { } other ? names.Concat(Fonts.WithSubstitutes(other)) : names);
    }

    /// <summary>Un párrafo oculto, con su marca: no ocupa sitio ni separa a sus vecinos.</summary>
    private bool IsHidden(Paragraph paragraph) => !_placed && _document.Styles.Resolve(paragraph, _cell) is var style && _document.Styles.Shown(paragraph.Mark, style).Hidden
        && paragraph.Inlines.All(i => i is Bookmark or CommentMark || (i is TextRun run && (run.Text.Length == 0 || _document.Styles.Shown(run.Format, style).Hidden)));

    /// <summary>El bloque anterior, sin contar los párrafos ocultos.</summary>
    private int Before(ImmutableArray<Block> blocks, int index)
    {
        do
        {
            index--;
        }
        while (index >= 0 && blocks[index] is Paragraph paragraph && IsHidden(paragraph));

        return index;
    }

    private double SpaceBefore(ImmutableArray<Block> blocks, int index) => IsHidden((Paragraph)blocks[index]) ? 0 : index == 0 && _document.Styles.Resolve((Paragraph)blocks[0], _cell).SpaceBefore == ParagraphFormat.WebSpace ? 0 // PowerPoint no lo pone en el primer párrafo de un cuadro.
        : _context.Scale * Units.FromPoints(_document.Styles.SpaceAbove(Before(blocks, index) is >= 0 and var before ? blocks[before] as Paragraph : null, (Paragraph)blocks[index], _cell));

    /// <summary>
    /// Maqueta los bloques de una celda en un solo bloque, con rutas <c>[fila, celda, bloque, ...]</c>; las
    /// flotantes se anclan a la celda.
    /// </summary>
    private (ImmutableArray<Primitive> Items, double Height) Compose(ImmutableArray<Block> blocks, double width, ReadOnlySpan<int> cell)
    {
        return Stack(Lines(blocks, width, cell), width);
    }

    /// <summary>Los trozos de los bloques de una celda, cada uno con la ruta de su bloque.</summary>
    private List<(Chunk Chunk, int[] Path)> Lines(ImmutableArray<Block> blocks, double width, ReadOnlySpan<int> cell)
    {
        var lines = new List<(Chunk Chunk, int[])>();
        var obstacles = new List<Obstacle>();
        for (var b = 0; b < blocks.Length; b++)
        {
            int[] prefix = [.. cell, b];
            if (!_placed && b > 0 && b == blocks.Length - 1 && blocks[b - 1] is Table && blocks[b] is Paragraph { Inlines: var inlines } && inlines.All(i => i is Bookmark or TextRun { Text.Length: 0 }))
            {
                // El párrafo vacío que Word pide detrás de una tabla que acaba la celda no ocupa sitio.
                lines.AddRange(Spaced(blocks, b, LayoutBlock(blocks[b], width)).Where(c => !c.IsGap).Select(c => (c with { Height = 0, Hang = 0 }, prefix)));
                continue;
            }

            lines.AddRange(Spaced(blocks, b, _placed ? LayoutBlock(blocks[b], width) : LayoutInside(blocks, b, width, lines.Sum(l => l.Chunk.Height), obstacles)).Select(c => (c, prefix)));
        }

        return lines;
    }

    /// <summary>Pone unos trozos uno debajo de otro.</summary>
    private (ImmutableArray<Primitive> Items, double Height) Stack(IEnumerable<(Chunk Chunk, int[] Path)> lines, double width)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var (y, start, block, foot) = (0d, 0d, (int[]?)null, 0d);
        foreach (var (chunk, path) in lines)
        {
            (start, block) = (path == block ? start : y, path);
            foreach (var item in chunk.Items)
            {
                items.Add(item.Place(new Vector(0, y), path));
            }

            var frame = new Rect(0, 0, width, y);
            foreach (var floating in chunk.Floating)
            {
                items.Add(Anchor(floating, frame, frame, start, y).Place(default, path));
            }

            (y, foot) = (y + chunk.Height, chunk.Foot);
        }

        return (items.ToImmutable(), y + foot);
    }

    /// <summary>
    /// Los trozos de una celda, o los que quedan de ella en las páginas siguientes. Lo que queda comparte la lista de la celda
    /// entera: partirla cuesta lo que cabe en la página y no todo lo que falta.
    /// </summary>
    private sealed class Strip
    {
        private readonly List<(Chunk Chunk, int[] Path)> _lines;
        private readonly int _start;

        /// <summary>Lo que queda del trozo <see cref="_start"/> si se partió.</summary>
        private readonly Chunk? _rest;

        public Strip(List<(Chunk Chunk, int[] Path)> lines) => (_lines, Height) = (lines, lines.Sum(l => l.Chunk.Height));

        private Strip(List<(Chunk Chunk, int[] Path)> lines, int start, Chunk? rest, double height) => (_lines, _start, _rest, Height) = (lines, start, rest, height);

        public double Height { get; }

        /// <summary>Lo que la última línea baja de su alto: en PowerPoint, con menos interlineado.</summary>
        public double Foot => Count > 0 ? this[_lines.Count - 1].Chunk.Foot : 0;

        /// <summary>El sitio que quedaba debajo de su último renglón, si acababa página en el original.</summary>
        public double? Room => Count > 0 ? this[_lines.Count - 1].Chunk.Room : null;

        public int Count => _lines.Count - _start;

        private (Chunk Chunk, int[] Path) this[int index] => index == _start && _rest is not null ? (_rest, _lines[index].Path) : _lines[index];

        public IEnumerable<(Chunk Chunk, int[] Path)> All()
        {
            for (var i = _start; i < _lines.Count; i++)
            {
                yield return this[i];
            }
        }

        /// <summary>
        /// Lo parte para que los primeros trozos quepan en <paramref name="room"/>. Salvo <paramref name="anywhere"/>, no separa
        /// los que van juntos (líneas viudas y huérfanas); el espacio entre párrafos no pasa a la página siguiente.
        /// </summary>
        public (Strip Head, Strip Tail) Part(double room, bool anywhere)
        {
            var (y, n) = (0d, _start);
            while (n < _lines.Count && y + this[n].Chunk.Height <= room + 0.01)
            {
                y += this[n++].Chunk.Height;
            }

            if (n == _lines.Count)
            {
                return (this, new Strip([]));
            }

            if (this[n].Chunk.Split?.Invoke(room - y) is var (start, rest))
            {
                return (new Strip([.. All().Take(n - _start), (start, this[n].Path)]), new Strip(_lines, n, rest, Height - y - this[n].Chunk.Height + rest.Height));
            }

            while (n > _start && (this[n - 1].Chunk.IsGap || (!anywhere && this[n - 1].Chunk.KeepWithNext)))
            {
                n--;
            }

            var head = new Strip([.. All().Take(n - _start)]);
            var height = Height - head.Height;
            while (n < _lines.Count && this[n].Chunk.IsGap)
            {
                height -= this[n++].Chunk.Height;
            }

            return (head, new Strip(_lines, n, n == _start ? _rest : null, height));
        }
    }

    /// <summary>
    /// Acumula el texto de un párrafo con el formato de cada fragmento y lo parte en líneas. Cada imagen en línea
    /// ocupa un carácter de relleno y se maqueta como un objeto del tamaño de la imagen apoyado en la línea base,
    /// igual que en Word: comparte línea con el texto y con otras imágenes y salta de línea si no cabe.
    /// </summary>
    private sealed partial class TextBuilder(
        ParagraphStyle style, ParagraphAlignment alignment, double width, double defaultTab, ImmutableDictionary<string, string> substitutes)
    {
        private static readonly IBrush Link = new ImmutableSolidColorBrush(Color.FromRgb(0x05, 0x63, 0xC1));
        /// <summary>Texto insertado con control de cambios: subrayado y en color, para distinguirlo del original.</summary>
        private static readonly IBrush Inserted = new ImmutableSolidColorBrush(Color.FromRgb(0x1D, 0x6F, 0x42));

        private static readonly IBrush Deleted = new ImmutableSolidColorBrush(Color.FromRgb(0xC0, 0x00, 0x00));

        /// <summary>Carácter que ocupa el sitio de una imagen en el texto maquetado.</summary>
        private const char ObjectMark = '￼';

        private readonly StringBuilder _text = new();
        private readonly List<int> _pageBreaks = [];

        private readonly List<int> _columnBreaks = [];
        private readonly List<ValueSpan<TextRunProperties>> _spans = [];
        private readonly List<InlineObject> _objects = [];

        /// <summary>Los vínculos del texto acumulado: de dónde a dónde y a dónde llevan.</summary>
        private readonly List<(int From, int To, string Target)> _links = [];

        /// <summary>Los marcadores del texto acumulado, por su posición.</summary>
        private readonly List<(int At, string Name)> _anchors = [];

        /// <summary>El texto acaba en un salto de página.</summary>
        public bool EndsInPageBreak => _text.Length > 0 && _pageBreaks.Count > 0 && _pageBreaks[^1] == _text.Length - 1;

        /// <summary>Caracteres del texto acumulado.</summary>
        public int Length => _text.Length;

        /// <summary>Lo añadido desde <paramref name="from"/> es un vínculo; se une al anterior si lleva al mismo sitio y lo toca.</summary>
        public void AddLink(int from, string target)
        {
            if (_text.Length <= from)
            {
                return;
            }

            if (_links.Count > 0 && _links[^1].To == from && _links[^1].Target == target)
            {
                _links[^1] = (_links[^1].From, _text.Length, target);
            }
            else
            {
                _links.Add((from, _text.Length, target));
            }
        }

        /// <summary>Un marcador en la posición actual del texto acumulado.</summary>
        public void AddAnchor(string name) => _anchors.Add((_text.Length, name));

        /// <summary>Saltos de línea del texto acumulado que no están en el documento: los que aíslan una ecuación de bloque.</summary>
        private readonly List<int> _breaks = [];

        /// <summary>Lo último añadido es una ecuación de bloque: lo que siga empieza en otra línea.</summary>
        private bool _afterDisplay;
        /// <summary>Escala del texto con tamaño propio; la del estilo ya viene en él.</summary>
        public double Scale { get; init; } = 1;

        /// <summary>Las líneas miden lo que sus letras, aunque sean menores que las del estilo.</summary>
        public bool FitsText { get; init; }

        /// <summary>Los espacios que preceden a un dibujo solo en su línea piden el alto de su letra, como hasta Word 2010.</summary>
        public bool CountsSpaces { get; init; }

        /// <summary>Guardado: pedirlo a Avalonia hace esperar a los demás hilos.</summary>
        private static readonly IBrush Black = Brushes.Black;

        private readonly double _size = Units.FromPoints(style.FontSize);
        private readonly IBrush _foreground = Units.Brush(style.Color) ?? Black;
        private readonly FontFamily _family = Family(style.FontFamily, substitutes);
        private readonly double _left = Units.FromPoints(style.LeftIndent);
        private readonly double _first = Units.FromPoints(style.FirstLineIndent);

        /// <summary>Ancho de cada tabulación del texto acumulado, por posición; se calcula al maquetar.</summary>
        private readonly Dictionary<int, double> _tabWidths = [];
        private readonly Dictionary<int, TabAlignment> _marginTabs = [];

        /// <summary>Relleno de cada tabulación con relleno, por posición.</summary>
        private readonly Dictionary<int, (TabLeader Leader, TextRunProperties Properties)> _leaders = [];

        /// <summary>Ancho del texto entre las sangrías izquierda y derecha.</summary>
        private readonly double _body = Math.Max(width - Units.FromPoints(style.LeftIndent) - Units.FromPoints(style.RightIndent), 1);

        /// <summary>
        /// Objeto en línea (imagen o cuadro de texto) en la posición <see cref="Position"/> del texto acumulado.
        /// <see cref="Length"/> son los caracteres que ocupa en el texto del párrafo del modelo y
        /// <see cref="Draw"/> lo dibuja en la caja que le toca en la línea.
        /// </summary>
        /// <see cref="Ascent"/> es la distancia de su borde superior a la línea base: una imagen se apoya en ella
        /// y una fórmula baja por debajo (el denominador de una fracción).
        private sealed record InlineObject(int Position, int Length, Size Size, double Ascent, Func<Rect, Primitive> Draw)
        {
            /// <summary>Si es un dibujo, lo que baja su línea y el alto de la letra en la que va, que es lo menos que mide la línea.</summary>
            public (double Drop, double Letter)? Drawing { get; init; }

            /// <summary>Una fórmula entre el texto: su línea mide al menos lo que una de letras, aunque no haya ninguna.</summary>
            public bool IsText { get; init; }
        }

        /// <summary>
        /// Añade un dibujo, que se apoya en la línea base o donde diga la posición de su fragmento (<see cref="RunFormat.Raise"/>);
        /// por mucho que baje, su borde de arriba no pasa de la línea base, como en Word.
        /// </summary>
        /// <param name="around">Estilo de su párrafo.</param>
        public void AppendObject(int length, Size size, Func<Rect, Primitive> draw, RunFormat format, ParagraphStyle around)
        {
            var raise = Units.FromPoints(format.Raise ?? 0);
            var family = format.Font is { } font ? Family(font, substitutes) : Family(around.FontFamily, substitutes);
            var (above, below, _) = FontAscent.Of(Typeface(family, format.Bold, format.Italic).GlyphTypeface);
            AppendObject(length, size, draw, Math.Max(size.Height + raise, 0));
            _objects[^1] = _objects[^1] with { Drawing = (-raise, (above + below) * Units.FromPoints(Scaled(format.Size ?? around.FontSize, Scale))) };
        }

        public void AppendImage(Image image, int inline, Lazy<Bitmap?> bitmap, Func<Image, Rect, int, ShapePrimitive?> framed, RunFormat format, ParagraphStyle around)
        {
            var line = image.Border is { IsVisible: true } border ? Units.FromPoints(border.Thickness) : 0;
            var room = new Thickness(Units.Dip(image.Room.Left) + line, Units.Dip(image.Room.Top) + line, Units.Dip(image.Room.Right) + line, Units.Dip(image.Room.Bottom) + line);
            var size = new Size(Units.Dip(image.Width), Units.Dip(image.Height));
            var turn = image.Frame?.Rotation ?? 0;
            AppendObject(0, Turned(size, turn).Inflate(room), box => Drawn(Within(box.Deflate(room), size)), format, around);

            ImagePrimitive Drawn(Rect box) => new(bitmap, box, image, inline) { Framed = framed(image, box, inline) };
        }

        /// <summary>Sitio que ocupa en su línea un dibujo girado: más cerca de estar de lado que derecho, Word le cambia el ancho por el alto.</summary>
        public static Size Turned(Size size, double rotation) => Math.Abs(Math.Sin(rotation * Math.PI / 180)) > Math.Sqrt(0.5) ? new Size(size.Height, size.Width) : size;

        /// <summary>La caja sin girar de un dibujo, con el mismo centro que su sitio en la línea.</summary>
        public static Rect Within(Rect box, Size size) => box.Size == size ? box : box.CenterRect(new Rect(size));

        /// <summary>
        /// Ecuación al tamaño de letra del párrafo. Una de bloque ocupa sola su línea, centrada y con un poco de
        /// aire arriba y abajo, como en Word.
        /// </summary>
        public void AppendEquation(Equation equation, int inline)
        {
            Formula Of(string latex) => Formula.For(equation.Color is { } color && !string.IsNullOrWhiteSpace(latex) ? $"\\textcolor{{#{color}}}{{{latex}}}" : latex, equation.Display);
            var formula = Of(equation.Latex);
            var (size, ascent) = formula.Measure(_size);
            if (!equation.Display)
            {
                // La que no cabe en un renglón sigue en el siguiente, cortada detrás de un signo.
                foreach (var part in size.Width > _body && formula.Error is null && equation.Parts().ConvertAll(Of) is var parts && parts.TrueForAll(p => p.Error is null) ? parts : [formula])
                {
                    var (own, above) = part.Measure(_size);
                    AppendObject(0, own, box => new EquationPrimitive(part, box, _size, 0, 0, inline), above);
                    _objects[^1] = _objects[^1] with { IsText = true };
                }

                return;
            }

            if (_text.Length > 0 && _text[^1] != '\n')
            {
                Break();
            }

            // Con un alto mínimo no lleva más aire que el que falte para llegar a él, y ese va encima (Spread).
            var air = equation.Space is { } space ? Units.FromPoints(space) : style.MinimumLineHeight is null ? _size * 0.3 : 0;
            var indent = _text.Length == 0 ? _first : 0;
            var line = new Size(Math.Max(size.Width, _body - indent - 1), size.Height + (2 * air));
            var numbers = Numbers(equation, size.Height);
            var reserve = numbers.Length > 0 ? numbers.Max(n => n.Layout.WidthIncludingTrailingWhitespace) + (_size * 0.5) : 0;

            // En su lado de la línea; si choca con el número, se aparta de él.
            var share = equation.Side switch { ParagraphAlignment.Left => 0, ParagraphAlignment.Right => 1, _ => 0.5 };
            AppendObject(0, line, box => new EquationPrimitive(
                formula, box, _size, Math.Max(Math.Min((box.Width - size.Width) * share, box.Width - size.Width - reserve), 0), air, inline) { Numbers = numbers }, ascent + air);
            _afterDisplay = true;
        }

        /// <summary>
        /// Números de una ecuación, con la altura de su centro desde el borde superior de la fórmula: en medio de ella o,
        /// si se numera por renglones, en medio de cada uno según lo alto que sea.
        /// </summary>
        private ImmutableArray<(TextLayout Layout, double Center)> Numbers(Equation equation, double height)
        {
            if (!equation.Numbers.Any(n => n is not null))
            {
                return [];
            }

            double[] rows = equation.Numbers.Length == 1 ? [1]
                : equation.Rows() is var parts && parts.Count == equation.Numbers.Length
                    ? [.. parts.Select(r => Formula.For(r.Replace("&", string.Empty, StringComparison.Ordinal), true) is { Error: null } row ? row.Measure(_size).Size.Height + (_size * 0.3) : _size)]
                    : [.. equation.Numbers.Select(_ => 1d)];
            var scale = height / rows.Sum();
            var numbers = ImmutableArray.CreateBuilder<(TextLayout, double)>();
            var top = 0d;
            for (var i = 0; i < rows.Length; i++)
            {
                if (equation.Numbers[i] is { } number)
                {
                    numbers.Add((new TextLayout("(" + number.Text + ")", Typeface(_family, false, false), _size, _foreground), top + (rows[i] * scale / 2)));
                }

                top += rows[i] * scale;
            }

            return numbers.ToImmutable();
        }

        /// <summary>Número de una nota en superíndice: la llamada dentro del texto (<paramref name="note"/>) o el que va delante del suyo.</summary>
        public void AppendMark(string mark, Note? note = null)
        {
            var layout = new TextLayout(mark, Typeface(_family, style.Bold, style.Italic), _size * 0.65, _foreground);
            var size = new Size(layout.WidthIncludingTrailingWhitespace, layout.Height);
            AppendObject(0, size, box => note is null ? new LabelPrimitive(box, layout) : new NoteCallPrimitive(box, layout, note), layout.Baseline + (_size * 0.33));
        }

        /// <summary>Corta la línea: así la de antes de una ecuación de bloque no se estira al justificar.</summary>
        private void Break()
        {
            _breaks.Add(_text.Length);
            _text.Append('\n');
            _afterDisplay = false;
        }

        /// <summary>Número o viñeta de lista ya maquetado; va delante de la primera línea, fuera del texto.</summary>
        private (TextLayout Layout, ListSuffix Suffix, ParagraphAlignment Alignment)? _label;

        /// <summary>
        /// Pone el número o la viñeta de lista del párrafo. Se dibuja en la sangría de primera línea y el texto
        /// empieza tras él en la tabulación siguiente (o tras un espacio), como en Word. No forma parte del texto:
        /// el cursor no puede ponerse en él.
        /// </summary>
        /// <param name="text">El número o la viñeta.</param>
        /// <param name="level">Su nivel de la lista.</param>
        /// <param name="look">Aspecto del número; lo que no diga es del estilo.</param>
        public void SetLabel(string text, ListLevel level, RunFormat look)
        {
            var family = (level.Font ?? look.Font) is { } font ? Family(font, substitutes) : _family;
            var typeface = Typeface(family, (style.Bold || level.Bold || look.Bold) && !look.Off.HasFlag(RunToggles.Bold), (style.Italic || look.Italic) && !look.Off.HasFlag(RunToggles.Italic));
            var size = (look.Size is { } own ? Units.FromPoints(own) : _size) * level.Scale;
            var shown = look.Hidden ? string.Empty : look.AllCaps ? text.ToUpper(CultureInfo.CurrentCulture) : text;
            _label = (new TextLayout(shown, typeface, size, Units.Brush(look.Color) ?? _foreground, textDecorations: look.Underline ? [TextRules.Underline] : null, flowDirection: RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight), level.Suffix, level.Alignment);
            _labelSpace = level.Suffix == ListSuffix.Space ? new TextLayout(" ", typeface, size, _foreground).WidthIncludingTrailingWhitespace : 0;
            _labelAbove = FitsText ? 0 : (level.SymbolFont is { } symbols ? FontAscent.OfSymbols(symbols).Above : FontAscent.Of(typeface.GlyphTypeface).Above) * size;
        }

        /// <summary>Borde izquierdo del número: empieza, se centra o termina en la sangría de primera línea.</summary>
        private double LabelLeft(double start) => _label switch
        {
            { Alignment: ParagraphAlignment.Right } label => start - label.Layout.WidthIncludingTrailingWhitespace,
            { Alignment: ParagraphAlignment.Center } label => start - (label.Layout.WidthIncludingTrailingWhitespace / 2),
            _ => start,
        };

        /// <summary>Lo que el número o la viñeta sube de la línea base; lo que baja no cuenta en Word.</summary>
        private double _labelAbove;

        private double _labelSpace;

        /// <summary>Lo que el número o la viñeta empuja el comienzo de la primera línea.</summary>
        private double LabelAdvance(double start)
        {
            if (_label is not { } label)
            {
                return 0;
            }

            if (_tight)
            {
                return SlideLabelAdvance(label.Layout);
            }

            var end = LabelLeft(start) + label.Layout.WidthIncludingTrailingWhitespace;
            return label.Suffix switch
            {
                ListSuffix.Tab => NextStop(end).Position - start,
                ListSuffix.Space => end - start + _labelSpace,
                _ => end - start,
            };
        }

        /// <summary>Añade un objeto que ocupa <paramref name="length"/> caracteres del párrafo y se dibuja con <paramref name="draw"/>.</summary>
        /// <summary>Tabulación que va a un lado o al centro del texto, estén donde estén las del párrafo.</summary>
        public void AppendMarginTab(TabAlignment side, RunFormat format)
        {
            _marginTabs[_text.Length] = side;
            Append("\t", format, null);
        }

        public void AppendObject(int length, Size size, Func<Rect, Primitive> draw, double? ascent = null)
        {
            if (_afterDisplay)
            {
                Break();
            }

            _objects.Add(new InlineObject(_text.Length, length, size, ascent ?? size.Height, draw));
            _text.Append(ObjectMark);
        }

        /// <summary>
        /// Tamaño del subíndice y el superíndice respecto al del texto. Medido en Word: el 65 %, redondeado al medio punto. En
        /// PowerPoint, dos tercios.
        /// </summary>
        private double ScriptScale(double size) => FitsText ? 2d / 3 : Units.FromPoints(Math.Round(size * 72 / Units.DipPerInch * 1.3) / 2) / size;

        /// <summary>Tamaño de las minúsculas en versalitas respecto al del texto, como las sintetiza Word.</summary>
        private const double SmallCapsScale = 0.8;

        /// <summary>Subrayado y tachado del texto; <paramref name="underline"/> falso deja fuera el subrayado (los espacios de «solo palabras»).</summary>
        private static TextDecorationCollection? Decorations(RunFormat format, bool underline = true)
        {
            var decorations = new TextDecorationCollection();
            if (format.Underline && underline)
            {
                switch (format.UnderlineKind)
                {
                    case UnderlineKind.DoubleLine:
                        decorations.Add(TextRules.Underline);
                        decorations.Add(TextRules.SecondUnderline);
                        break;
                    default:
                        decorations.Add(format.UnderlineKind switch
                        {
                            UnderlineKind.Thick => TextRules.Thick,
                            UnderlineKind.Dotted => TextRules.Dotted,
                            UnderlineKind.Dashed => TextRules.Dashed,
                            UnderlineKind.Wave => TextRules.Wave,
                            _ => TextRules.Underline,
                        });
                        break;
                }
            }

            if (format.Strike || format.DoubleStrike)
            {
                decorations.Add(TextRules.Strike);
            }

            if (format.DoubleStrike)
            {
                decorations.Add(TextRules.SecondStrike);
            }

            return decorations.Count > 0 ? decorations : null;
        }

        public void Append(string text, RunFormat format, string? kind)
        {
            if (text.Length == 0)
            {
                return;
            }

            if (_afterDisplay && text[0] is not ('\n' or '\f' or '\v'))
            {
                Break();
            }

            _afterDisplay = false;
            var bold = format.Bold || (style.Bold && !format.Off.HasFlag(RunToggles.Bold));
            var italic = format.Italic || (style.Italic && !format.Off.HasFlag(RunToggles.Italic)) || kind == "preserved";
            (IBrush brush, TextDecorationCollection? decorations) = kind switch
            {
                "hyperlink" => (Link, [TextRules.Underline]),
                "ins" => (Inserted, [TextRules.Underline]),
                "del" => (Deleted, [TextRules.Strike]),
                "preserved" => (Brushes.Gray, null),
                _ => (Units.Brush(format.Color) ?? _foreground, Decorations(format)),
            };
            var family = format.Font is { } font ? Family(font, substitutes) : _family;
            var size = format.Size is { } points ? Units.FromPoints(Scaled(points, Scale)) : _size;

            // Subíndice y superíndice: más pequeños y desplazados de la línea base.
            var (scale, baseline) = format.Script switch
            {
                ScriptPosition.Superscript => (ScriptScale(size), BaselineAlignment.Superscript),
                ScriptPosition.Subscript => (ScriptScale(size), BaselineAlignment.Subscript),
                _ => (1d, BaselineAlignment.Baseline),
            };
            var lift = Units.FromPoints(format.Raise ?? 0);
            var raise = lift;
            if (!FitsText && format.Script != ScriptPosition.Normal && LetterMetrics.Shapes(text))
            {
                // Avalonia lo mide desde el borde de la línea y Word, desde la línea base, según la letra.
                baseline = BaselineAlignment.Baseline;
                raise += size * FontAscent.ScriptOffset(Typeface(family, bold, italic).GlyphTypeface, format.Script);
            }

            var words = format.Underline && format.UnderlineKind == UnderlineKind.Words && kind is null;
            var spaced = words ? Decorations(format, underline: false) : decorations;
            var look = kind is null ? TextPaint.Of(format, brush is ISolidColorBrush { Color: var tone } ? $"{tone.R:X2}{tone.G:X2}{tone.B:X2}" : null) : null;
            if (look is not null)
            {
                look = look with { Width = Model.Length.FromPoints(size * 0.375 * Math.Max(text.Length, 1)), Height = Model.Length.FromPoints(size * 0.75) };
                brush = ShapeBrushes.Fill(look, _ => null) ?? Brushes.Transparent;
            }

            var features = Units.FeaturesOf(text, kerns: (format.KernFrom ?? KernFrom) is var kern && (format.KernFrom != 0 && size >= Units.FromPoints(kern) - 0.01));
            var letters = new LetterMetrics(Units.FromPoints((format.LetterSpacing ?? 0) * Scale), format.LetterScale is > 0 and var wide ? wide : 1, raise);
            var ink = brush;
            if (letters.Scale != 1)
            {
                // Las letras se dibujan aparte (LetterMetrics.DrawScaled): la línea solo pinta su fondo y sus rayas.
                brush = Brushes.Transparent;
            }

            var symbolic = !FitsText && format.Font is ("Symbol" or "Wingdings" or "Wingdings 2" or "Wingdings 3" or "Webdings") ? format.Font : null;
            ScaledRunProperties Properties(double factor, bool space) => look is null or { Effects: null, Line: null, Gradient: null }
                ? new ScaledRunProperties(Typeface(family, bold, italic), size * scale * factor, space ? spaced : decorations, brush, Units.Brush(format.Highlight), baseline, size * factor, features) { Letters = letters, Lift = lift, Symbols = symbolic, Ink = ink }
                : new EffectRunProperties(Typeface(family, bold, italic), size * scale * factor, space ? spaced : decorations, ShapeBrushes.OnFont(brush, Typeface(family, bold, italic), size * scale * factor), Units.Brush(format.Highlight), baseline, look, size * factor, features) { Letters = letters, Lift = lift, Symbols = symbolic, Ink = ShapeBrushes.OnFont(ink, Typeface(family, bold, italic), size * scale * factor) };
            var smallCaps = format.SmallCaps && !format.AllCaps;
            if (smallCaps || words)
            {
                // Versalitas: cada racha de minúsculas va en mayúsculas más pequeñas. Subrayado de palabras: los espacios
                // van sin subrayar. Se cambia carácter a carácter, así que los desplazamientos no se mueven.
                (bool Lower, bool Space) Kind(char c) => (smallCaps && char.IsLower(c), words && char.IsWhiteSpace(c));
                for (var start = 0; start < text.Length;)
                {
                    var current = Kind(text[start]);
                    var end = start + 1;
                    while (end < text.Length && Kind(text[end]) == current)
                    {
                        end++;
                    }

                    _spans.Add(new ValueSpan<TextRunProperties>(_text.Length + start, end - start, Properties(current.Lower ? SmallCapsScale : 1, current.Space)));
                    start = end;
                }
            }
            else
            {
                _spans.Add(new ValueSpan<TextRunProperties>(_text.Length, text.Length, Properties(1, space: false)));
            }

            if (format.SmallCaps || format.AllCaps)
            {
                text = string.Create(text.Length, text, (chars, source) =>
                {
                    for (var i = 0; i < source.Length; i++)
                    {
                        chars[i] = char.ToUpperInvariant(source[i]);
                    }
                });
            }

            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\f')
                {
                    _pageBreaks.Add(_text.Length + i);
                }
                else if (text[i] == '\v')
                {
                    _columnBreaks.Add(_text.Length + i);
                }
            }

            // Los saltos de página y de columna cortan la línea; la paginación se encarga del resto.
            // Se sustituyen por un carácter de igual longitud para que los desplazamientos no cambien.
            _text.Append(text.Replace('\f', '\n').Replace('\v', '\n'));
        }

        /// <summary>
        /// Franja libre para la línea siguiente, dada su altura estimada. Si es <c>null</c>, todas las líneas
        /// usan el ancho completo y se maquetan de una vez.
        /// </summary>
        public Func<double, Band>? Band { get; init; }

        /// <summary>Tamaño en puntos desde el que se ajusta el espacio entre pares de letras.</summary>
        public double KernFrom { get; init; }

        /// <summary>En un párrafo justificado también se estira la línea que acaba en un salto.</summary>
        public bool StretchesBreaks { get; init; }

        /// <summary>Una línea no se corta detrás de una barra: «V/I» va entero, como en Word.</summary>
        public bool KeepsSlashes { get; init; }

        /// <summary>El párrafo va justificado y encoge sus espacios si así cabe una palabra más.</summary>
        public bool Shrinks { get; init; }

        /// <summary>División con guiones al final de línea; <c>null</c> si el párrafo no se divide.</summary>
        public Hyphenation? Hyphenation { get; init; }

        /// <summary>Convierte el texto acumulado en un trozo por línea. Un párrafo vacío ocupa igualmente una línea.</summary>
        public void Flush(List<Chunk> chunks)
        {
            var text = _text.ToString();
            ImmutableArray<(int Position, int Length)> objects = [.. _objects.Select(o => (o.Position, o.Length)).Concat(_breaks.Select(b => (b, 0))).OrderBy(o => o.Item1)];
            if (Breaks.Count == 0 && Band is null && Hyphenation is null && _first == 0 && _label is null && !Shrinks && !(KeepsSlashes && (text.Contains('/', StringComparison.Ordinal) || text.Contains(" .", StringComparison.Ordinal) || HasDashedNumber(text) || HasFalseBreak(text))))
            {
                var end = 0;
                foreach (var line in Layout(text, 0, _body, _left).TextLines)
                {
                    if (end > line.FirstTextSourceIndex)
                    {
                        break; // Los espacios del final no abren otra línea.
                    }

                    var next = Tail(text, line.FirstTextSourceIndex + line.Length);
                    AddLine(chunks, line, 0, _left, objects, length: next - line.FirstTextSourceIndex, box: _body);
                    end = next;
                }
            }
            else if (Band is not null)
            {
                FlushAround(chunks, text, objects, Band);
            }
            else
            {
                FlushByLine(chunks, text, objects);
            }
        }

        /// <summary>
        /// Maqueta línea a línea, cada una con su caja: la primera con su sangría y, si algo flota, el ancho libre
        /// a su altura (el texto rodea los objetos flotantes). Cada línea sale de maquetar el resto del texto con
        /// ese ancho y quedarse con la primera.
        /// </summary>
        private void FlushByLine(List<Chunk> chunks, string text, ImmutableArray<(int Position, int Length)> objects)
        {
            var offset = 0;
            var first = true;
            var hyphenated = 0;
            var estimate = double.IsNaN(LineHeight()) ? Spread(_size * 1.2, _size * 1.2).Height : LineHeight();
            for (var guard = 0; guard < 100_000; guard++)
            {
                var advance = first ? LabelAdvance(_left + _first) : 0;
                var (left, boxWidth) = first ? (_left + _first + advance, Math.Max(_body - _first - advance, 1)) : (_left, _body);
                if (first && _label is not null && !FitsText && FirstWord(text) is var word && word > boxWidth && word <= _body)
                {
                    // El número y su tabulación llenan el renglón, como en «Capítulo 1»: el texto empieza debajo, sin partir la palabra.
                    AddLine(chunks, Layout(string.Empty, 0, boxWidth, left).TextLines[0], offset, left, objects, left - advance, 0);
                    first = false;
                    continue;
                }

                if (Band is null && AsWritten(text, offset, boxWidth, left) is { } written)
                {
                    AddLine(chunks, written.Line, offset, left, objects, first ? left - advance : null, written.Length, written.Hyphen);
                    chunks[^1] = chunks[^1] with { IsAsWritten = true, Room = written.Room };
                    offset += written.Length;
                    first = false;
                    if (offset >= text.Length)
                    {
                        return;
                    }

                    continue;
                }

                var lines = Layout(text, offset, boxWidth, left).TextLines;
                if (Hyphenation is null && !first)
                {
                    // Sin nada flotante, las líneas tras la primera comparten caja: se añaden de una vez.
                    var from = offset;
                    var tail = offset;
                    foreach (var rest in lines)
                    {
                        if (tail > from + rest.FirstTextSourceIndex)
                        {
                            break;
                        }

                        if (Refit(text, offset, rest, boxWidth, left) is { } tight)
                        {
                            offset += rest.FirstTextSourceIndex;
                            var end = Tail(text, offset + tight.Length);
                            AddLine(chunks, tight, offset, left, objects, length: end - offset, box: boxWidth);
                            offset = end;
                            break;
                        }

                        tail = Tail(text, from + rest.FirstTextSourceIndex + rest.Length);
                        AddLine(chunks, rest, from, left, objects, length: tail - from - rest.FirstTextSourceIndex, box: boxWidth);
                    }

                    if (offset == from || offset >= text.Length)
                    {
                        return;
                    }

                    continue; // Tras una línea cortada en otro sitio, lo que sigue se parte de otro modo.
                }

                var line = Refit(text, offset, lines[0], boxWidth, left) ?? lines[0];
                var length = Tail(text, offset + line.Length) - offset;
                Primitive? hyphen = null;
                if (lines.Count > 1 && line == lines[0] && Hyphenation is { } hyphenation
                    && (hyphenation.ConsecutiveLimit == 0 || hyphenated < hyphenation.ConsecutiveLimit)
                    && Divide(text, offset, line, boxWidth, left, hyphenation) is { } divided)
                {
                    (line, length, hyphen) = divided;
                }

                hyphenated = hyphen is null ? 0 : hyphenated + 1;
                AddLine(chunks, line, offset, left, objects, first ? left - advance : null, length, hyphen, hyphen is null ? boxWidth : null);
                offset += length;
                var (whole, _, letters) = Natural(line);
                estimate = Spread(whole, letters).Height;
                first = false;
                if (FitsText && offset == text.Length && lines is [_, { Length: 0 } empty])
                {
                    AddLine(chunks, empty, offset - empty.FirstTextSourceIndex, _left, objects); // La línea vacía que deja un salto al final.
                }

                if (lines.Count == 1 || line.Length == 0 || offset >= text.Length)
                {
                    return;
                }
            }
        }

        /// <summary>
        /// Añade una línea maquetada a partir de <paramref name="offset"/> del texto acumulado, con las imágenes
        /// en línea que caen en ella apoyadas en su línea base.
        /// </summary>
        /// <param name="label">Dónde va el número o la viñeta de lista, si esta es la primera línea.</param>
        /// <param name="length">Caracteres de la línea, si no son los de <paramref name="line"/>.</param>
        /// <param name="extra">Lo que se dibuja además en la línea: el guion de una palabra dividida.</param>
        /// <param name="box">Ancho de su caja: alineada a la derecha, los espacios del final quedan fuera, como en Word.</param>
        private void AddLine(
            List<Chunk> chunks, TextLine line, int offset, double left, ImmutableArray<(int Position, int Length)> objects, double? label = null, int? length = null, Primitive? extra = null, double? box = null)
        {
            var edge = left;
            if (RightToLeft)
            {
                left = Mirror(line, left, box);
            }
            else
            {
                left += alignment == ParagraphAlignment.Right && box is { } room ? Math.Max(room - line.Width, 0) - line.Start : 0;
                left -= alignment switch { ParagraphAlignment.Right => FixedTail(line), ParagraphAlignment.Center => FixedTail(line) / 2, _ => 0 };
            }

            // La línea ya lleva su desplazamiento por alineación (Start): se dibuja desde el borde de la caja.
            var start = offset + line.FirstTextSourceIndex;
            var end = start + (length ?? line.Length);
            var breakAfter = _pageBreaks.Exists(b => b >= start && b < end);
            var columnAfter = _columnBreaks.Exists(b => b >= start && b < end);
            var items = ImmutableArray.CreateBuilder<Primitive>();
            var last = end >= _text.Length;
            items.Add(new TextPrimitive(line, new Point(left, 0), offset, width, objects)
            {
                Indent = left,
                Extra = line.Length - (end - start),
                Links = [.. _links.Where(l => l.To > start && l.From < end).Select(l => (Math.Max(l.From, start), Math.Min(l.To, end), l.Target))],
                Anchors = [.. _anchors.Where(a => a.At >= start && (a.At < end || last))],
            });
            foreach (var item in _objects)
            {
                if (item.Position >= start && item.Position < end)
                {
                    var x = line.GetDistanceFromCharacterHit(new CharacterHit(item.Position - offset));
                    var size = item.Size;
                    x -= RightToLeft ? size.Width : 0;
                    items.Add(item.Draw(new Rect(left + x, line.Baseline - item.Ascent, size.Width, size.Height)));
                }
            }

            foreach (var (position, (leader, properties)) in _leaders)
            {
                if (position >= start && position < end && _tabWidths.GetValueOrDefault(position) is > 1 and var tab)
                {
                    var x = line.GetDistanceFromCharacterHit(new CharacterHit(position - offset));
                    var fill = leader switch { TabLeader.Hyphen => '-', TabLeader.Underscore => '_', TabLeader.MiddleDot => '·', _ => '.' };
                    items.Add(new LeaderPrimitive(new Rect(left + x - (RightToLeft ? tab : 0), 0, tab, line.Baseline), fill, properties.Typeface, properties.FontRenderingEmSize, InkOf(properties)));
                }
            }

            if (extra is not null)
            {
                items.Add(extra);
            }

            if (label is { } at && _label is { } mark)
            {
                // En un párrafo centrado o a la derecha, el número va con su texto y no en el margen.
                var layout = mark.Layout;
                var beside = alignment is ParagraphAlignment.Center or ParagraphAlignment.Right ? left - edge + line.Start : 0;
                var place = RightToLeft ? width - LabelLeft(at) - layout.WidthIncludingTrailingWhitespace : LabelLeft(_tight ? Math.Min(at, _left) + line.Start : at + beside);
                items.Add(new LabelPrimitive(new Rect(place, line.Baseline - layout.Baseline, layout.WidthIncludingTrailingWhitespace, layout.Height), layout));
            }

            if (FitsText)
            {
                chunks.Add(SlideLine(line, start, items) with { Floating = FloatingIn(line, offset, left, start, end), BreakAfter = breakAfter, ColumnBreakAfter = columnAfter });
                return;
            }

            var (natural, lead, letters) = Natural(line, label is null ? 0 : _labelAbove);
            var (height, top) = Spread(natural, letters);
            top += lead;
            chunks.Add(new Chunk(height, top != 0 ? [.. items.Select(i => i.Offset(new Vector(0, top)))] : items.ToImmutable(), FloatingIn(line, offset, left, start, end), BreakAfter: breakAfter) { ColumnBreakAfter = columnAfter, Hang = top == lead ? Math.Max(height - natural, 0) : 0 });
        }

        /// <summary>Lo más que se encoge un espacio, medido en Word: casi una cuarta parte.</summary>
        private const double TightestSpace = 0.24;

        /// <summary>La línea cortada donde la corta Word, o <c>null</c> si ya lo está.</summary>
        private TextLine? Refit(string text, int offset, TextLine line, double width, double left)
        {
            var start = offset + line.FirstTextSourceIndex;
            var next = start + line.Length;
            TextLine? longest = null;
            while (KeepsSlashes && (Longer(text, start, next, width, left) ?? Dashed(text, start, next, width, left)) is { } longer)
            {
                longest = longer;
                next = start + longer.Length;
            }

            if (longest is not null)
            {
                return longest;
            }

            if (!KeepsSlashes || next >= text.Length || next - start < 2 || !IsFalseBreak(text[next - 1], text[next]))
            {
                return Shrink(text, start, next, width, left);
            }

            var cut = next - 1;
            while (cut > start && text[cut - 1] != ' ')
            {
                cut--;
            }

            if (cut == start)
            {
                return null; // Una dirección larga sí se corta: no cabe entera en ninguna línea.
            }

            if (Shrink(text, start, cut, width, left) is { } tight)
            {
                return tight;
            }

            var shorter = Layout(text[..cut], start, width, left, ragged: true).TextLines[0];
            if (alignment == ParagraphAlignment.Justify)
            {
                shorter.Justify(new SpaceJustification(width));
            }

            return shorter;
        }

        /// <summary>Lo que mide la primera palabra del párrafo.</summary>
        private double FirstWord(string text)
        {
            var end = 0;
            while (end < text.Length && !IsGap(text[end]))
            {
                end++;
            }

            return end == 0 ? 0 : Layout(text[..end], 0, 100_000, 0, ragged: true).TextLines[0].Width;
        }

        /// <summary>Un espacio que separa palabras: el duro no, que las mantiene en la misma línea.</summary>
        private static bool IsGap(char c) => char.IsWhiteSpace(c) && c is not ('\u00A0' or '\u202F');

        /// <summary>
        /// La línea con la palabra siguiente, si cabe: no se había puesto porque detrás de su espacio hay un punto u otro signo
        /// («archivos .docx») y Avalonia no corta ahí, aunque Word sí.
        /// </summary>
        private TextLine? Longer(string text, int start, int next, double width, double left)
        {
            var end = next;
            while (end < text.Length && !IsGap(text[end]))
            {
                end++;
            }

            while (end < text.Length && text[end] == ' ')
            {
                end++;
            }

            if (next == start || text[next - 1] != ' ' || end >= text.Length || text[end - 1] != ' ' || text[end] is not ('.' or ',' or ':' or ';' or '!' or '?' or '/' or ')' or ']' or '}' or '»')
                || Layout(text[..end], start, width, left, ragged: true).TextLines is not [var line])
            {
                return null;
            }

            if (alignment == ParagraphAlignment.Justify)
            {
                line.Justify(new SpaceJustification(width));
            }

            return line;
        }

        /// <summary>
        /// La línea con una palabra más, encogiendo sus espacios, si Word lo haría: cuando ensancharlos sin ella costaría más del
        /// doble que encogerlos con ella. <c>null</c> si se queda como está.
        /// </summary>
        private TextLine? Shrink(string text, int start, int next, double width, double left)
        {
            if (!Shrinks || next >= text.Length || next == start || text[next - 1] is not (' ' or '-' or '–') || text.IndexOf('\t', start, next - start) >= 0)
            {
                return null;
            }

            var end = next;
            while (end < text.Length && !IsGap(text[end]) && !(end > next && text[end - 1] is '-' or '–' && char.IsLetterOrDigit(text[end])))
            {
                end++;
            }

            var word = end;
            while (end < text.Length && text[end] == ' ')
            {
                end++;
            }

            // Un salto de línea justo detrás es de esta línea.
            var closes = end < text.Length && text[end] == '\n';
            if (word == next || Layout(text[..end], start, 100_000, left, ragged: true).TextLines is not [var longer])
            {
                return null;
            }

            double X(int position) => longer.GetDistanceFromCharacterHit(new CharacterHit(position - start));
            var last = next;
            while (last > start && text[last - 1] == ' ')
            {
                last--;
            }

            var (spaces, inside) = (0.0, 0.0);
            for (var i = start; i < word; i++)
            {
                if (text[i] == ' ')
                {
                    var size = X(i + 1) - X(i);
                    spaces += size;
                    inside += i < last ? size : 0;
                }
            }

            var (shrink, stretch) = ((longer.Width - width) / spaces, (width - X(last)) / inside);
            if (closes || !(shrink is > 0 and <= TightestSpace) || !(stretch > 2 * shrink))
            {
                return null;
            }

            longer.Justify(new SpaceJustification(width));
            return longer;
        }

        /// <summary>
        /// Divide con guion la palabra con la que empieza la línea siguiente, como Word: solo si la línea acaba en un
        /// espacio y deja un hueco mayor que la zona de división. Se prueba de la última sílaba posible hacia atrás
        /// hasta que el trozo y el guion caben; la línea dividida se justifica si el párrafo va justificado.
        /// </summary>
        /// <returns>La línea con el trozo de palabra, sus caracteres y el guion que va detrás.</returns>
        private (TextLine Line, int Length, Primitive Hyphen)? Divide(string text, int offset, TextLine line, double width, double left, Hyphenation hyphenation)
        {
            var next = offset + line.Length;
            if (next <= offset || next >= text.Length || !IsGap(text[next - 1]))
            {
                return null;
            }

            // Una línea justificada ya viene estirada: el hueco se mide con su ancho natural.
            var natural = alignment == ParagraphAlignment.Justify ? Layout(text, offset, width, left, ragged: true).TextLines[0].Width : line.Width;
            if (width - natural <= Units.Dip(hyphenation.Zone))
            {
                return null;
            }

            var end = next;
            while (end < text.Length && char.IsLetter(text[end]))
            {
                end++;
            }

            var word = text[next..end];
            if (PropertiesAt(next).Typeface.FontFamily.Name.Contains("LM Mono", StringComparison.Ordinal))
            {
                return null; // LaTeX no divide lo escrito a máquina; a Word se le dice con w:noProof.
            }

            if (!hyphenation.Capitals && word.Length > 0 && word.All(char.IsUpper))
            {
                return null;
            }

            var points = Hyphenator.Points(word, style.Language);
            for (var i = points.Count - 1; i >= 0; i--)
            {
                var cut = next + points[i];
                var properties = PropertiesAt(cut - 1);
                var dash = new TextLayout("-", properties.Typeface, properties.FontRenderingEmSize, InkOf(properties));
                var room = width - dash.WidthIncludingTrailingWhitespace;

                var lines = Layout(text[..cut], offset, room, left, ragged: true).TextLines;
                if (lines.Count != 1 || lines[0].Length != cut - offset)
                {
                    continue;
                }

                var shown = lines[0];
                var justify = alignment == ParagraphAlignment.Justify;
                if (justify)
                {
                    shown.Justify(new SpaceJustification(room));
                }

                var x = justify ? room : shown.Start + shown.Width;
                return (shown, cut - offset, new LabelPrimitive(new Rect(left + x, shown.Baseline - dash.Baseline, dash.WidthIncludingTrailingWhitespace, dash.Height), dash));
            }

            return null;
        }

        /// <summary>
        /// Maqueta el texto acumulado desde <paramref name="offset"/> con el ancho dado, en una caja cuyo borde
        /// izquierdo está a <paramref name="left"/> del borde del texto. Cada tabulación ocupa el hueco hasta su
        /// posición: como su ancho depende de dónde cae, se mide, se ajusta y se vuelve a maquetar hasta que
        /// ninguna cambia (dos pasadas en la práctica).
        /// </summary>
        /// <param name="ragged">Sin justificar, aunque el párrafo vaya justificado: para medir el ancho natural.</param>
        private TextLayout Layout(string text, int offset, double maxWidth, double left, bool ragged = false)
        {
            var layout = Build(text, offset, maxWidth);
            for (var pass = 0; pass < 4 && text.IndexOf('\t', offset) >= 0 && ResolveTabs(layout, text, offset, maxWidth, left); pass++)
            {
                layout.Dispose();
                layout = Build(text, offset, maxWidth);
            }

            if (alignment == ParagraphAlignment.Justify && !ragged)
            {
                // La última línea no se estira; las que acaban en un salto, solo en Word.
                foreach (var line in layout.TextLines.SkipLast(1).Where(l => StretchesBreaks || text[offset + l.FirstTextSourceIndex + l.Length - 1] != '\n'))
                {
                    line.Justify(new SpaceJustification(maxWidth));
                }
            }

            return layout;
        }

        /// <summary>Recalcula el ancho de las tabulaciones de cada línea; <c>true</c> si alguno cambió.</summary>
        private bool ResolveTabs(TextLayout layout, string text, int offset, double maxWidth, double left)
        {
            var changed = false;
            foreach (var line in layout.TextLines)
            {
                var start = offset + line.FirstTextSourceIndex;
                var end = Math.Min(start + line.Length, text.Length);
                double X(int position) => line.GetDistanceFromCharacterHit(new CharacterHit(position - offset)) is var at && RightToLeft
                    ? line.Start + line.WidthIncludingTrailingWhitespace - at : at;
                var shift = 0.0; // Lo que se movió esta línea por las tabulaciones ya recalculadas en ella.
                for (var tab = text.IndexOf('\t', start, end - start); tab >= 0; tab = tab + 1 < end ? text.IndexOf('\t', tab + 1, end - tab - 1) : -1)
                {
                    var old = _tabWidths.GetValueOrDefault(tab);
                    var x = X(tab) + shift;
                    var next = tab + 1 < end ? text.IndexOf('\t', tab + 1, end - tab - 1) : -1;
                    var segmentEnd = next < 0 ? end : next;
                    var segment = X(segmentEnd) - X(tab + 1);
                    var (stop, alignment, leader) = _marginTabs.TryGetValue(tab, out var side)
                        ? (side switch { TabAlignment.Right => width, TabAlignment.Center => width / 2, _ => 0 }, side, TabLeader.None)
                        : NextStop(left + x);
                    var before = alignment switch
                    {
                        TabAlignment.Right => segment,
                        TabAlignment.Center => segment / 2,
                        TabAlignment.DecimalPoint when text.IndexOfAny(['.', ','], tab + 1, segmentEnd - tab - 1) is >= 0 and var point => X(point) - X(tab + 1),
                        TabAlignment.DecimalPoint => segment,
                        _ => 0,
                    };
                    var room = Math.Clamp(stop - left - x - before, 0, Math.Max(maxWidth - x - (before > 0 ? before + 0.01 : 0), 0)); // Lo alineado a la derecha no salta de línea.
                    if (Math.Abs(room - old) > 0.01)
                    {
                        _tabWidths[tab] = room;
                        changed = true;
                    }

                    if (leader != TabLeader.None)
                    {
                        _leaders[tab] = (leader, PropertiesAt(tab));
                    }

                    shift += room - old;
                }
            }

            return changed;
        }

        /// <summary>
        /// Siguiente tabulación tras <paramref name="x"/> (desde el borde del texto): la más cercana del párrafo
        /// o, en uno con sangría francesa, la sangría izquierda; si no hay, la predeterminada siguiente.
        /// </summary>
        private (double Position, TabAlignment Alignment, TabLeader Leader) NextStop(double x)
        {
            foreach (var tab in style.Tabs)
            {
                var at = Units.FromPoints(tab.Position);
                if (at > x + 0.5 && !(_first < 0 && _left > x + 0.5 && _left < at))
                {
                    return (at, tab.Alignment, tab.Leader);
                }
            }

            if (_first < 0 && _left > x + 0.5)
            {
                return (_left, TabAlignment.Left, TabLeader.None);
            }

            var step = defaultTab > 0 ? defaultTab : Units.FromPoints(36);
            return ((Math.Floor((x + 0.5) / step) + 1) * step, TabAlignment.Left, TabLeader.None);
        }

        private TextRunProperties PropertiesAt(int position)
        {
            foreach (var span in _spans)
            {
                if (position >= span.Start && position < span.Start + span.Length)
                {
                    return span.Value;
                }
            }

            return new GenericTextRunProperties(Typeface(_family, style.Bold, style.Italic), _size, null, _foreground);
        }

        /// <summary>Una maquetación con los anchos de tabulación que haya en ese momento.</summary>
        private TextLayout Build(string text, int offset, double maxWidth)
        {
            var defaults = new GenericTextRunProperties(Typeface(_family, style.Bold, style.Italic), _size, null, _foreground);

            // El alto de una línea lo dan sus letras: ni el tamaño ni la fuente del estilo la agrandan. Sí la de una que solo
            // tiene una imagen y la vacía que deja un salto al final.
            var smallest = _spans.Count > 0 && (FitsText || _objects.Count == 0) && !text.EndsWith('\n') ? 0.1 : MarkSize ?? _size;
            var paragraph = new GenericTextParagraphProperties(
                RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                alignment switch
                {
                    ParagraphAlignment.Center => TextAlignment.Center,
                    ParagraphAlignment.Right => TextAlignment.Right,
                    ParagraphAlignment.Justify when RightToLeft => TextAlignment.Right,
                    _ => TextAlignment.Left,
                },
                true,
                false,
                smallest != _size ? new GenericTextRunProperties(Typeface(_family, style.Bold, style.Italic), smallest, null, _foreground) : defaults,
                TextWrapping.Wrap,
                LineHeight(),
                0,
                0);
            return new TextLayout(new Source(text, offset, _spans, _objects, defaults, _tabWidths, _size), paragraph, null, maxWidth);
        }

        /// <summary>Texto acumulado visto desde <c>offset</c>: fragmentos con su formato y un objeto por imagen.</summary>
        private sealed class Source(
            string text, int offset, List<ValueSpan<TextRunProperties>> spans, List<InlineObject> objects, TextRunProperties defaults, Dictionary<int, double> tabs, double size)
            : ITextSource
        {
            /// <summary>
            /// Con letras de dos <c>char</c>, como 𝑝, Avalonia cuenta mal los trozos ya compuestos aquí y falla al llegar a uno que no lo esté:
            /// se componen aquí todos (<c>true</c>) o, con escritura de derecha a izquierda, ninguno (<c>false</c>).
            /// </summary>
            private readonly bool? _shapesAll = text.AsSpan(offset).ContainsAnyInRange('\uD800', '\uDFFF') && spans.Exists(s => IsShaped(s.Value)) ? LetterMetrics.Shapes(text.AsSpan(offset)) : null;

            private static bool IsShaped(TextRunProperties properties) => properties is ScaledRunProperties { Letters: var letters, Symbols: var symbols } && (letters != LetterMetrics.None || symbols is not null);

            public Avalonia.Media.TextFormatting.TextRun? GetTextRun(int textSourceIndex)
            {
                // Sin marca de fin de párrafo: ocuparía una posición más y la última línea no acabaría en el texto.
                var at = offset + textSourceIndex;
                if (at >= text.Length)
                {
                    return null;
                }

                var end = text.Length;
                foreach (var item in objects)
                {
                    if (item.Position == at)
                    {
                        return new ObjectRun(item.Size, item.Ascent, defaults) { Drawing = item.Drawing, IsText = item.IsText };
                    }

                    if (item.Position > at)
                    {
                        end = Math.Min(item.Position, text.Length); // El texto puede venir recortado para probar una línea.
                        break;
                    }
                }

                // Cada tabulación es un hueco del ancho que le tocó; el texto se corta antes de la siguiente.
                if (text[at] == '\t')
                {
                    return new ObjectRun(new Size(tabs.GetValueOrDefault(at), size), size * 0.8, defaults) { IsTab = true };
                }

                if (text.IndexOf('\t', at, end - at) is > 0 and var tab)
                {
                    end = tab;
                }

                var properties = defaults;
                foreach (var span in spans)
                {
                    if (span.Start > at)
                    {
                        end = Math.Min(end, span.Start);
                        break;
                    }

                    if (at < span.Start + span.Length)
                    {
                        properties = span.Value;
                        end = Math.Min(end, span.Start + span.Length);
                        break;
                    }
                }

                if (_shapesAll == true && text[at] == '\n')
                {
                    return new TextEndOfLine();
                }

                // Los símbolos también: si Avalonia les cambia la letra, pierden de qué fuente eran.
                return (_shapesAll ?? IsShaped(properties)) && ((properties as ScaledRunProperties)?.Letters ?? LetterMetrics.None).Shape(text.AsMemory(at, end - at), properties) is { } shaped
                    ? shaped
                    : new TextCharacters(text.AsMemory(at, end - at), properties);
            }
        }

        /// <summary>Hueco del tamaño de una imagen en la línea; la imagen la dibuja su <see cref="ImagePrimitive"/>.</summary>
        private sealed class ObjectRun(Size size, double ascent, TextRunProperties properties) : DrawableTextRun, ITab
        {
            /// <summary>Es una tabulación: no cuenta para el alto de una línea con texto, como en Word.</summary>
            public bool IsTab { get; init; }

            public (double Drop, double Letter)? Drawing { get; init; }

            public bool IsText { get; init; }

            public override Size Size => size;

            public override double Baseline => ascent;

            public override TextRunProperties Properties => properties;

            public override void Draw(DrawingContext drawingContext, Point origin)
            {
            }
        }

        private static Typeface Typeface(FontFamily family, bool bold, bool italic) =>
            new(family, italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);

        /// <summary>
        /// Altura fija de las líneas con interlineado exacto; <c>NaN</c> para las demás, que se maquetan con su alto
        /// natural y se ajustan después (<see cref="Spread"/>).
        /// </summary>
        private double LineHeight() => style.ExactLineHeight is { } exact ? Units.FromPoints(exact) : double.NaN;

        /// <summary>
        /// Alto de una línea según el interlineado y cuánto baja el texto dentro de ella. El múltiple multiplica el
        /// alto natural de la línea (el de su letra más alta) y deja el espacio de más debajo del texto; "Como mínimo"
        /// solo agranda las más bajas y lo deja encima, como en Word.
        /// </summary>
        /// <param name="natural">Lo que mide la línea sencilla.</param>
        /// <param name="letters">Lo que miden sus letras, lo único que multiplica el interlineado de Word: el alto de una imagen, no.</param>
        private (double Height, double Top) Spread(double natural, double letters)
        {
            if (style.ExactLineHeight is not null)
            {
                return (natural, 0);
            }

            if (style.MinimumLineHeight is { } minimum)
            {
                var least = Math.Max(natural, Units.FromPoints(minimum));
                return (least, least - natural);
            }

            var height = Math.Max(natural + (letters * (Math.Max(style.LineSpacing, 0.06) - 1)), 0.1);
            return (height, height < natural ? height - natural : 0);
        }

        /// <summary>
        /// Alto de una línea sencilla y cuánto baja (o sube) su línea base para quedar donde la pone Word: toda la
        /// interlínea de la letra va encima, no repartida arriba y abajo.
        /// </summary>
        /// <returns>Además, lo que miden sus letras (o las de la marca del párrafo, si no tiene).</returns>
        private (double Height, double Lead, double Letters) Natural(TextLine line, double label = 0)
        {
            if (style.ExactLineHeight is not null)
            {
                return (line.Height, 0, line.Height);
            }

            var (ascent, descent) = (0.0, 0.0);
            var (over, under, picture, letter) = (0.0, 0.0, false, 0.0);
            var (bare, before, spaces) = (((double Above, double Below)?)null, 0.0, 0.0);
            var written = line.TextRuns.Any(r => r is ShapedTextRun shaped && !IsBlank(shaped));
            foreach (var run in line.TextRuns)
            {
                switch (run)
                {
                    case ShapedTextRun blank when IsBlank(blank):
                        // En Word los espacios no piden sitio, midan lo que midan; un salto, solo si no hay nada más en su línea.
                        var (high, low, _) = FontAscent.Of(blank.ShapedBuffer.GlyphTypeface);
                        var em = blank.Properties is ScaledRunProperties { FullSize: var whole } ? whole : blank.ShapedBuffer.FontRenderingEmSize;
                        var breaks = blank.Text.Span.ContainsAnyExcept(' ');
                        (bare, before) = (breaks ? (high * em, low * em) : bare, Math.Max(before, (high + low) * em));
                        spaces = breaks ? Math.Max(spaces, before) : spaces;
                        break;
                    case ShapedTextRun shaped:
                        var (above, below, _) = FontAscent.Of(shaped.ShapedBuffer.GlyphTypeface);
                        if (shaped.Properties is ScaledRunProperties { Symbols: { } own } && FontAscent.OfSymbols(own) is { Above: > 0 } symbols)
                        {
                            (above, below) = symbols;
                        }

                        // Un subíndice o un superíndice pide el sitio de su letra entera, sin reducir, como en Word.
                        var size = shaped.Properties is ScaledRunProperties { FullSize: var full } ? full : shaped.ShapedBuffer.FontRenderingEmSize;
                        var raise = shaped.Properties is ScaledRunProperties { Lift: var up } ? up : 0;
                        ascent = Math.Max(ascent, (above * size) + raise);
                        descent = Math.Max(descent, (below * size) - raise);
                        (over, under) = (Math.Max(over, above * size), Math.Max(under, below * size));
                        break;
                    case ObjectRun { Size.Height: > 0 } item when !item.IsTab || (FitsText && !written):
                        ascent = Math.Max(ascent, item.Baseline);
                        descent = Math.Max(descent, item.Drawing is { Drop: var drop } ? drop : item.Size.Height - item.Baseline);
                        (ascent, descent) = item.IsText && !written ? (Math.Max(ascent, Mark.Above), Math.Max(descent, Mark.Below)) : (ascent, descent);
                        picture |= item.Drawing is not null;
                        (letter, spaces) = (Math.Max(letter, item.Drawing?.Letter ?? 0), item.Drawing is null ? spaces : before);
                        break;
                }
            }

            if (label > 0)
            {
                (ascent, descent) = ascent == 0 && descent == 0 ? bare ?? Mark : (ascent, descent);
                (ascent, over) = (Math.Max(ascent, label), Math.Max(over, label));
            }

            if (picture)
            {
                if (!written)
                {
                    // Una imagen sola se apoya en el fondo de su línea, que mide al menos lo que una de texto.
                    (over, under) = (letter = Math.Max(letter, CountsSpaces ? spaces : 0), 0);
                    ascent = Math.Max(ascent, letter - descent);
                }

                return (ascent + descent, ascent - line.Baseline, over + under);
            }

            if (ascent == 0 && descent == 0)
            {
                (ascent, descent) = bare ?? Mark; // Una línea que solo tiene espacios o tabulaciones mide como una vacía.
            }

            var natural = ascent == 0 ? line.Height : ascent + descent;
            return (natural, ascent == 0 ? 0 : ascent - line.Baseline, natural);
        }

        /// <summary>Lo que sube y baja de la línea base la letra de la marca del párrafo.</summary>
        private (double Above, double Below) Mark => FontAscent.Of(Typeface(_family, style.Bold, style.Italic).GlyphTypeface) is var (above, below, _) ? (above * _size, below * _size) : default;

        /// <summary>Lo que baja de la línea base la letra de la marca del párrafo.</summary>
        public double Below => Mark.Below;

        /// <summary>Un fragmento con solo espacios normales y saltos.</summary>
        private static bool IsBlank(ShapedTextRun run) => !run.Text.Span.ContainsAnyExcept(" \n\v\f");
    }
}

/// <summary>
/// Trozos ya maquetados por bloque y mapas de bits decodificados, para no rehacer trabajo entre una
/// paginación y la siguiente. Se indexa por identidad del bloque: el modelo es inmutable.
/// </summary>
internal sealed class LayoutCache
{
    private readonly ConditionalWeakTable<Block, Entry> _blocks = [];

    /// <summary>La última paginación, para rehacer solo lo que cambie en la siguiente.</summary>
    public PageLayout.Trace? Last { get; set; }

    private readonly Dictionary<string, Lazy<Bitmap?>> _bitmaps = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Resource, PictureLook Look), Lazy<Bitmap?>> _corrected = [];
    private readonly ConditionalWeakTable<Shape, EffectLayers> _effects = [];
    private readonly ConditionalWeakTable<Table, Tuple<double, StyleSheet, string?, double[]>> _columns = [];
    private readonly ConditionalWeakTable<Table, Tuple<StyleSheet, bool>> _plain = [];
    private readonly ConditionalWeakTable<Note, Tuple<object, IReadOnlyList<PageLayout.Chunk>>> _notes = [];
    private readonly ConditionalWeakTable<HeaderFooter, Stories> _stories = [];
    private ResourceSet? _resources;

    /// <summary>Un encabezado o pie en cada una de sus páginas, con los estilos y las imágenes con que se compuso.</summary>
    private sealed record Stories(StyleSheet Styles, ResourceSet Resources, Dictionary<object, (ImmutableArray<Primitive> Items, double Height)> Pages);

    /// <summary>Páginas que se guardan de un encabezado antes de empezar de nuevo: al cambiar el total de páginas, las anteriores ya no sirven.</summary>
    private const int MostStories = 8192;

    /// <summary>Un encabezado o pie en una página: casi todos quedan igual con cada tecla.</summary>
    /// <param name="key">Todo lo que cambia lo que se ve en él, aparte de los estilos y las imágenes.</param>
    public (ImmutableArray<Primitive> Items, double Height) Story(HeaderFooter story, Document document, object key, Func<(ImmutableArray<Primitive> Items, double Height)> compose)
    {
        if (!_stories.TryGetValue(story, out var known) || !ReferenceEquals(known.Styles, document.Styles) || !ReferenceEquals(known.Resources, document.Resources) || known.Pages.Count >= MostStories)
        {
            _stories.AddOrUpdate(story, known = new Stories(document.Styles, document.Resources, []));
        }

        if (!known.Pages.TryGetValue(key, out var composed))
        {
            known.Pages[key] = composed = compose();
        }

        return composed;
    }

    /// <summary>Las líneas de una nota, que valen mientras no cambie <paramref name="key"/>.</summary>
    public IReadOnlyList<PageLayout.Chunk> Note(Note note, (double Width, StyleSheet Styles, string? Labels) key, Func<IReadOnlyList<PageLayout.Chunk>> compose)
    {
        if (!_notes.TryGetValue(note, out var known) || known.Item1 is not ValueTuple<double, StyleSheet, string?> own || own.Item1 != key.Width || !ReferenceEquals(own.Item2, key.Styles) || own.Item3 != key.Labels)
        {
            _notes.AddOrUpdate(note, known = new(key, compose()));
        }

        return known.Item2;
    }

    private sealed record Entry(double Width, StyleSheet Styles, string? Labels, TablePart? Cell, IReadOnlyList<PageLayout.Chunk> Chunks);

    /// <param name="labels">Números de lista que salen en el bloque: dependen de los párrafos anteriores.</param>
    /// <param name="cell">Aspecto de la celda en la que está.</param>
    public IReadOnlyList<PageLayout.Chunk>? Find(Block block, double width, Document document, string? labels, TablePart? cell) =>
        _blocks.TryGetValue(block, out var entry) && entry.Width == width && ReferenceEquals(entry.Styles, document.Styles) && entry.Labels == labels && entry.Cell == cell
            ? entry.Chunks
            : null;

    /// <summary>¿Está hecho con estos estilos, sea cual sea su ancho?</summary>
    public bool Holds(Block block, Document document) => _blocks.TryGetValue(block, out var entry) && ReferenceEquals(entry.Styles, document.Styles);

    public void Store(Block block, double width, Document document, string? labels, TablePart? cell, IReadOnlyList<PageLayout.Chunk> chunks) =>
        _blocks.AddOrUpdate(block, new Entry(width, document.Styles, labels, cell, chunks));

    /// <summary>¿No hay en la tabla nada que se cuente ni que dependa de sus vecinos? Se pregunta de cada una con cada tecla.</summary>
    public bool IsPlain(Table table, StyleSheet styles, Func<Table, bool> look)
    {
        if (!_plain.TryGetValue(table, out var known) || !ReferenceEquals(known.Item1, styles))
        {
            _plain.AddOrUpdate(table, known = new(styles, look(table)));
        }

        return known.Item2;
    }

    public Lazy<Bitmap?> Bitmap(Document document, string resourceId)
    {
        if (!ReferenceEquals(_resources, document.Resources))
        {
            _bitmaps.Clear();
            _corrected.Clear();
            _resources = document.Resources;
        }

        if (!_bitmaps.TryGetValue(resourceId, out var bitmap))
        {
            var resource = document.Resources.Find(resourceId);
            bitmap = new Lazy<Bitmap?>(() => resource is null ? null : Pictures.Decode(resource.Bytes.ToArray(), resource.Page));
            _bitmaps[resourceId] = bitmap;
        }

        return bitmap;
    }

    /// <summary>La imagen con sus correcciones de color.</summary>
    public Lazy<Bitmap?> Bitmap(Document document, string resourceId, PictureLook? look)
    {
        var original = Bitmap(document, resourceId);
        if (look is null)
        {
            return original;
        }

        if (!_corrected.TryGetValue((resourceId, look), out var corrected))
        {
            corrected = new Lazy<Bitmap?>(() => original.Value is { } bitmap ? PictureColors.Correct(bitmap, look) : null);
            _corrected[(resourceId, look)] = corrected;
        }

        return corrected;
    }

    /// <summary>Los anchos de las columnas de una tabla, que se calculan una vez y valen mientras no cambien ella ni su sitio.</summary>
    /// <param name="labels">Los números de lista y de nota que salen en ella, que también ocupan.</param>
    public double[] Columns(Table table, double width, StyleSheet styles, string? labels, Func<double[]> measure)
    {
        if (!_columns.TryGetValue(table, out var known) || known.Item1 != width || !ReferenceEquals(known.Item2, styles) || known.Item3 != labels)
        {
            _columns.AddOrUpdate(table, known = new(width, styles, labels, measure()));
        }

        return known.Item4;
    }

    /// <summary>Los efectos de una forma, que se calculan una vez y valen mientras no cambie; <c>null</c> si no tiene.</summary>
    public EffectLayers? Effects(Shape shape) => shape.Effects is { } effects ? _effects.GetValue(shape, _ => new EffectLayers(effects)) : null;
}
