using System.Collections.Immutable;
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
    /// <summary>Encabezado y pie de la página, con los números de página ya calculados. No se editan.</summary>
    public ImmutableArray<Primitive> Decorations { get; init; } = [];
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
/// en el margen. Aún no hace: columnas, sangrías ni "conservar con el siguiente".
/// </remarks>
internal sealed class PageLayout
{
    /// <summary>Margen izquierdo y derecho de celda por defecto en Word (0,08 in).</summary>
    private const double CellPadding = 0.08 * Units.DipPerInch;

    /// <summary>Fuente de Word cuando el documento no define ninguna.</summary>
    private const string DefaultFont = "Times New Roman";

    private readonly Document _document;
    private readonly LayoutCache _cache;

    private PageLayout(Document document, LayoutCache cache)
    {
        _document = document;
        _cache = cache;
    }

    public static ImmutableArray<LaidOutPage> Paginate(Document document, LayoutCache? cache = null) =>
        new PageLayout(document, cache ?? new LayoutCache()).Run();

    /// <summary>Página, encabezados (ya heredados) y comienzo de una sección.</summary>
    private sealed record SectionLayout(PageSetup Page, HeaderSet Headers, SectionStart Start);

    /// <summary>Página en construcción: su geometría y su encabezado y pie.</summary>
    private sealed record Sheet(Rect Page, Rect Content, PageMargins Margins, HeaderFooter? Header, HeaderFooter? Footer);

    /// <summary>Número de página y total mientras se maquetan encabezados y pies; <c>null</c> en el cuerpo.</summary>
    private (int Page, int Total)? _fields;

    private ImmutableArray<LaidOutPage> Run()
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

        // Objetos flotantes de la página actual que apartan el texto.
        var exclusions = new List<(Rect Box, TextWrap Wrap)>();

        void Start()
        {
            sheet = NewSheet(sections[section], sheets.Count + 1, firstOfSection);
            firstOfSection = false;
            y = sheet.Content.Top;
            empty = true;
            breakPending = false;
        }

        void Finish()
        {
            sheets.Add((sheet, items.ToImmutable()));
            items.Clear();
            exclusions.Clear();
        }

        Start();
        for (var index = 0; index < _document.Blocks.Length; index++)
        {
            ReadOnlySpan<int> path = [index];
            var block = _document.Blocks[index];
            var (page, content) = (sheet.Page, sheet.Content);
            IReadOnlyList<Chunk> chunks;
            if (block is Paragraph paragraph && (exclusions.Exists(e => e.Box.Bottom + WrapDistance > y)
                || paragraph.Inlines.Any(i => i is Image { Floating: { } f } && Wraps(f.Wrap))))
            {
                var before = empty ? 0 : Units.FromPoints(_document.Styles.Resolve(paragraph.StyleId).SpaceBefore);
                chunks = LayoutAround(paragraph, page, content, y + before, exclusions);
            }
            else
            {
                chunks = LayoutBlock(block, content.Width);
            }

            foreach (var chunk in chunks)
            {
                if (chunk.IsGap)
                {
                    // El espacio entre párrafos no se arrastra al principio de una página.
                    y += empty || breakPending ? 0 : chunk.Height;
                    continue;
                }

                if (!empty && (breakPending || y + chunk.Height > sheet.Content.Bottom + 0.01))
                {
                    Finish();
                    Start();
                }

                var offset = new Vector(sheet.Content.X, y);
                foreach (var item in chunk.Items)
                {
                    items.Add(item.Place(offset, path));
                }

                foreach (var floating in chunk.Floating)
                {
                    var placed = Anchor(floating, sheet.Page, sheet.Content, y);
                    items.Add(placed.Place(default, path));
                    if (Wraps(floating.Image.Floating!.Wrap))
                    {
                        exclusions.Add((placed.Box, floating.Image.Floating.Wrap));
                    }
                }

                y += chunk.Height;
                empty = false;
                breakPending = chunk.BreakAfter;
            }

            // Fin de sección: la siguiente empieza en una página nueva (par o impar si lo pide) o sigue en esta.
            if (block is Paragraph { Section: not null } && index < _document.Blocks.Length - 1)
            {
                section++;
                var next = sections[section];
                if (next.Start == SectionStart.Continuous)
                {
                    continue;
                }

                Finish();
                firstOfSection = true;
                var number = sheets.Count + 1;
                if ((next.Start == SectionStart.EvenPage && number % 2 == 1) || (next.Start == SectionStart.OddPage && number % 2 == 0))
                {
                    // Página en blanco para que la sección empiece en la paridad pedida.
                    Start();
                    Finish();
                    firstOfSection = true;
                }

                Start();
            }
        }

        Finish();
        var total = sheets.Count;
        return [.. sheets.Select((s, i) => new LaidOutPage(s.Sheet.Page.Size, s.Sheet.Content, s.Items) { Decorations = Decorate(s.Sheet, i + 1, total) })];
    }

    /// <summary>Secciones del documento en orden: cada párrafo con salto de sección cierra una; la última es la del documento.</summary>
    private List<SectionLayout> Sections()
    {
        var sections = new List<SectionLayout>();
        var inherited = HeaderSet.Empty;
        var fallback = _document.Page ?? PageSetup.Default;
        foreach (var block in _document.Blocks)
        {
            if (block is Paragraph { Section: { } section })
            {
                inherited = section.Headers.Inherit(inherited);
                sections.Add(new SectionLayout(section.Page ?? fallback, inherited, section.Start));
            }
        }

        sections.Add(new SectionLayout(fallback, _document.Headers.Inherit(inherited), _document.LastSectionStart));
        return sections;
    }

    /// <summary>
    /// Geometría de una página nueva. El texto empieza en el margen superior o, si el encabezado no cabe en él,
    /// bajo el encabezado; igual abajo con el pie. Un margen negativo fija la distancia sin que lo empujen.
    /// </summary>
    private Sheet NewSheet(SectionLayout section, int number, bool firstOfSection)
    {
        var setup = section.Page;
        var (header, footer) = section.Headers.For(firstOfSection, number % 2 == 0, _document.EvenAndOddHeaders);
        var page = new Rect(0, 0, Units.Dip(setup.Width), Units.Dip(setup.Height));
        var m = setup.Margins;
        var left = Units.Dip(m.Left + m.Gutter);
        var width = Math.Max(page.Width - left - Units.Dip(m.Right), Units.DipPerInch);
        var frame = new Rect(left, Math.Abs(Units.Dip(m.Top)), width, 0);
        var headerHeight = header is null ? 0 : Story(header, page, frame, 0, number, number).Height;
        var footerHeight = footer is null ? 0 : Story(footer, page, frame, 0, number, number).Height;
        var top = Units.Dip(m.Top) < 0 ? -Units.Dip(m.Top) : Math.Max(Units.Dip(m.Top), Units.Dip(m.Header) + headerHeight);
        var bottom = Units.Dip(m.Bottom) < 0 ? -Units.Dip(m.Bottom) : Math.Max(Units.Dip(m.Bottom), Units.Dip(m.Footer) + footerHeight);
        var content = new Rect(left, top, width, Math.Max(page.Height - top - bottom, Units.DipPerInch));
        return new Sheet(page, content, m, header, footer);
    }

    /// <summary>Encabezado y pie de una página ya numerada.</summary>
    private ImmutableArray<Primitive> Decorate(Sheet sheet, int number, int total)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>();
        if (sheet.Header is { } header)
        {
            items.AddRange(Story(header, sheet.Page, sheet.Content, Units.Dip(sheet.Margins.Header), number, total).Items);
        }

        if (sheet.Footer is { } footer)
        {
            var height = Story(footer, sheet.Page, sheet.Content, 0, number, total).Height;
            items.AddRange(Story(footer, sheet.Page, sheet.Content, sheet.Page.Height - Units.Dip(sheet.Margins.Footer) - height, number, total).Items);
        }

        return items.ToImmutable();
    }

    /// <summary>Maqueta un encabezado o pie a partir de <paramref name="top"/>, con los campos de página calculados.</summary>
    private (ImmutableArray<Primitive> Items, double Height) Story(HeaderFooter story, Rect page, Rect content, double top, int number, int total)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var y = top;
        _fields = (number, total);
        try
        {
            for (var b = 0; b < story.Blocks.Length; b++)
            {
                ReadOnlySpan<int> path = [b];
                foreach (var chunk in LayoutBlock(story.Blocks[b], content.Width))
                {
                    foreach (var item in chunk.Items)
                    {
                        items.Add(item.Place(new Vector(content.X, y), path));
                    }

                    foreach (var floating in chunk.Floating)
                    {
                        items.Add(Anchor(floating, page, content, y).Place(default, path));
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

    /// <summary>
    /// Texto que muestra un elemento con campo: el número de página o el total en encabezados y pies. El resto de
    /// fragmentos de un mismo resultado no muestran nada. <c>null</c> si se muestra su texto guardado.
    /// </summary>
    private string? FieldText(Inline inline, Inline? previous)
    {
        if (_fields is not { } fields || inline.Field is not { } instruction)
        {
            return null;
        }

        var name = instruction.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant();
        var value = name switch
        {
            "PAGE" => fields.Page,
            "NUMPAGES" or "SECTIONPAGES" => fields.Total,
            _ => (int?)null,
        };
        return value is null ? null
            : previous?.Field == instruction ? string.Empty
            : value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Distancia por defecto entre el texto y un objeto que lo aparta (0,125 in, como Word).</summary>
    private const double WrapDistance = 0.125 * Units.DipPerInch;

    /// <summary>Ancho mínimo para escribir al lado de un objeto; si queda menos, la línea baja.</summary>
    private const double MinimumWrapWidth = 0.75 * Units.DipPerInch;

    /// <summary>Verdadero si el texto rodea el objeto o salta por encima y por debajo de él.</summary>
    private static bool Wraps(TextWrap wrap) => wrap is TextWrap.Square or TextWrap.Tight or TextWrap.Through or TextWrap.TopAndBottom;

    /// <summary>
    /// Maqueta un párrafo rodeando los objetos de la página y los suyos propios (anclados a la altura
    /// <paramref name="top"/>, donde empieza su texto). No se guarda en la caché: depende de su posición.
    /// </summary>
    private List<Chunk> LayoutAround(Paragraph paragraph, Rect page, Rect content, double top, List<(Rect Box, TextWrap Wrap)> exclusions)
    {
        var around = new List<(Rect, TextWrap)>(exclusions);
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            if (paragraph.Inlines[i] is Image { Floating: { } f } image && Wraps(f.Wrap))
            {
                around.Add((Anchor(new Floating(image, i, []), page, content, top).Box, f.Wrap));
            }
        }

        var chunks = new List<Chunk>();
        LayoutParagraph(paragraph, content.Width, chunks, (y, height) => FreeBand(around, content, top + y, height));
        return chunks;
    }

    /// <summary>
    /// Franja horizontal libre para una línea en <c>[top, top + height]</c>: la más ancha que dejan los objetos que
    /// la apartan. Un objeto de ajuste arriba y abajo, o uno que no deja sitio suficiente, baja la línea.
    /// </summary>
    private static Band FreeBand(List<(Rect Box, TextWrap Wrap)> exclusions, Rect content, double top, double height)
    {
        List<(double Left, double Right)> free = [(content.Left, content.Right)];
        var down = 0d;
        var below = 0d;
        foreach (var (box, wrap) in exclusions)
        {
            if (box.Top - WrapDistance >= top + height || box.Bottom + WrapDistance <= top
                || box.Right + WrapDistance <= content.Left || box.Left - WrapDistance >= content.Right)
            {
                continue;
            }

            below = Math.Max(below, box.Bottom + WrapDistance - top);
            if (wrap == TextWrap.TopAndBottom)
            {
                down = below;
                continue;
            }

            var (cutLeft, cutRight) = (box.Left - WrapDistance, box.Right + WrapDistance);
            free = [.. free.SelectMany<(double Left, double Right), (double Left, double Right)>(f =>
                cutRight <= f.Left || cutLeft >= f.Right ? [f] : [(f.Left, Math.Max(f.Left, cutLeft)), (Math.Min(f.Right, cutRight), f.Right)])
                .Where(f => f.Right - f.Left > 0.5)];
        }

        if (down > 0)
        {
            return new Band(0, 0, down);
        }

        var best = free.OrderByDescending(f => f.Right - f.Left).FirstOrDefault();
        return free.Count == 0 || best.Right - best.Left < MinimumWrapWidth
            ? new Band(0, 0, Math.Max(below, 1))
            : new Band(best.Left - content.Left, best.Right - best.Left, 0);
    }

    /// <summary>Franja libre para una línea: desplazamiento y ancho dentro de la caja, o cuánto bajar antes de escribirla.</summary>
    internal readonly record struct Band(double Left, double Width, double Down);

    /// <summary>Imagen flotante pendiente de colocar, anclada al párrafo de <see cref="Path"/>.</summary>
    internal sealed record Floating(Image Image, int Inline, ImmutableArray<int> Path);

    /// <summary>Trozo indivisible del flujo, con sus elementos relativos a su esquina superior izquierda.</summary>
    /// <param name="Floating">Imágenes flotantes ancladas al párrafo que empieza en este trozo.</param>
    /// <param name="IsGap">Espacio antes o después de un párrafo.</param>
    /// <param name="BreakAfter">La línea termina en un salto de página: lo que sigue empieza página nueva.</param>
    internal sealed record Chunk(double Height, ImmutableArray<Primitive> Items, ImmutableArray<Floating> Floating, bool IsGap = false, bool BreakAfter = false)
    {
        public static Chunk Gap(double height) => new(height, [], [], IsGap: true);
    }

    /// <summary>Trozos de un bloque (de la caché si el mismo bloque ya se maquetó con el mismo ancho).</summary>
    private IReadOnlyList<Chunk> LayoutBlock(Block block, double width)
    {
        // Los encabezados y pies se maquetan por página: sus campos cambian de una a otra.
        if (_fields is null && _cache.Find(block, width, _document) is { } cached)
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
            _cache.Store(block, width, _document, chunks);
        }

        return chunks;
    }

    /// <param name="band">
    /// Franja libre para una línea que empieza a cierta altura (relativa al comienzo del texto del párrafo) y
    /// tiene cierta altura; <c>null</c> si nada flota a su lado.
    /// </param>
    private void LayoutParagraph(Paragraph paragraph, double width, List<Chunk> chunks, Func<double, double, Band>? band = null)
    {
        var style = _document.Styles.Resolve(paragraph.StyleId);
        var alignment = paragraph.Alignment ?? style.Alignment;
        if (style.SpaceBefore > 0)
        {
            chunks.Add(Chunk.Gap(Units.FromPoints(style.SpaceBefore)));
        }

        var first = chunks.Count;
        var text = new TextBuilder(style, alignment, width)
        {
            Band = band is null ? null : height => band(chunks.Skip(first).Sum(c => c.Height), height),
        };
        var floating = ImmutableArray.CreateBuilder<Floating>();
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            switch (paragraph.Inlines[i])
            {
                case TextRun run:
                    text.Append(FieldText(run, i > 0 ? paragraph.Inlines[i - 1] : null) ?? run.Text, run.Format, KindOf(run.Wrapper));
                    break;
                case PreservedInline preserved:
                    text.Append(preserved.Text, default, preserved.Kind);
                    break;
                case Image { Floating: not null } image:
                    floating.Add(new Floating(image, i, []));
                    break;
                case Image image:
                    text.Flush(chunks, force: false);
                    chunks.Add(InlineImage(image, i, width, alignment));
                    break;
            }
        }

        // Un párrafo vacío ocupa igualmente una línea.
        text.Flush(chunks, force: chunks.Count == first);
        if (floating.Count > 0)
        {
            chunks[first] = chunks[first] with { Floating = chunks[first].Floating.AddRange(floating) };
        }

        if (style.SpaceAfter > 0)
        {
            chunks.Add(Chunk.Gap(Units.FromPoints(style.SpaceAfter)));
        }
    }

    /// <summary>Aspecto del texto según su envoltorio: lo eliminado manda sobre lo insertado y esto sobre un enlace.</summary>
    private static string? KindOf(Wrapper? wrapper) =>
        wrapper is null ? null
        : wrapper.Is(Wrapper.Deletion) ? "del"
        : wrapper.Is(Wrapper.Insertion) ? "ins"
        : wrapper.Is(Wrapper.Link) ? "hyperlink"
        : null;

    private void LayoutPreserved(Block block, double width, List<Chunk> chunks)
    {
        var text = new TextBuilder(_document.Styles.DefaultParagraph, ParagraphAlignment.Left, width);
        text.Append(block.PlainText, default, "preserved");
        text.Flush(chunks, force: true);
    }

    private Chunk InlineImage(Image image, int inline, double width, ParagraphAlignment alignment)
    {
        var (w, h) = (Units.Dip(image.Width), Units.Dip(image.Height));
        var x = alignment switch
        {
            ParagraphAlignment.Center => (width - w) / 2,
            ParagraphAlignment.Right => width - w,
            _ => 0,
        };
        return new Chunk(h, [new ImagePrimitive(_cache.Bitmap(_document, image.ResourceId), new Rect(Math.Max(x, 0), 0, w, h), image, inline)], []);
    }

    /// <summary>Imagen flotante en su marco de referencia, por desplazamiento o alineación.</summary>
    private ImagePrimitive Anchor(Floating floating, Rect page, Rect content, double paragraphTop)
    {
        var f = floating.Image.Floating!;
        var (w, h) = (Units.Dip(floating.Image.Width), Units.Dip(floating.Image.Height));
        var (left, width) = f.HorizontalFrame == AnchorFrame.Page ? (page.X, page.Width) : (content.X, content.Width);
        var (top, height) = f.VerticalFrame switch
        {
            AnchorFrame.Page => (page.Y, page.Height),
            AnchorFrame.Margin => (content.Y, content.Height),
            _ => (paragraphTop, 0d),
        };
        var x = f.OffsetX is { } ox ? left + Units.Dip(ox) : Align(f.AlignX, left, width, w);
        var y = f.OffsetY is { } oy ? top + Units.Dip(oy) : Align(f.AlignY, top, height, h);
        var bitmap = _cache.Bitmap(_document, floating.Image.ResourceId);
        return new ImagePrimitive(bitmap, new Rect(x, y, w, h), floating.Image, floating.Inline, new Point(left, top)) { Path = floating.Path };
    }

    private static double Align(PositionAlignment align, double start, double size, double extent) => align switch
    {
        PositionAlignment.Center => start + ((size - extent) / 2),
        PositionAlignment.End or PositionAlignment.Outside => start + size - extent,
        _ => start,
    };

    private void LayoutTable(Table table, double width, List<Chunk> chunks)
    {
        var columns = Columns(table, width);
        var borders = _document.Styles.BordersOf(table);
        for (var r = 0; r < table.Rows.Length; r++)
        {
            var cells = new List<(TableCell Cell, int Column, int Span, double X, double Width, ImmutableArray<Primitive> Items)>();
            var height = 0d;
            var (column, x) = (0, 0d);
            var row = table.Rows[r];
            for (var c = 0; c < row.Cells.Length; c++)
            {
                var cell = row.Cells[c];
                var span = Math.Max(cell.GridSpan, 1);
                var w = ColumnsWidth(columns, column, span);
                var items = ImmutableArray<Primitive>.Empty;
                if (cell.Merge != VerticalMerge.Continue)
                {
                    (items, var h) = Compose(cell.Blocks, Math.Max(w - (2 * CellPadding), 1), [r, c]);
                    height = Math.Max(height, h);
                }

                cells.Add((cell, column, span, x, w, items));
                column += span;
                x += w;
            }

            var primitives = ImmutableArray.CreateBuilder<Primitive>();
            foreach (var (cell, col, span, cx, w, items) in cells)
            {
                var offset = new Vector(cx + CellPadding, 0);
                foreach (var item in items)
                {
                    primitives.Add(item.Offset(offset));
                }

                var last = col + span >= columns.Length;
                var own = cell.Borders;
                AddBorder(primitives, new Point(cx, 0), new Point(cx + w, 0),
                    cell.Merge == VerticalMerge.Continue ? null : own.Top ?? (r == 0 ? borders.Top : borders.InsideHorizontal));
                AddBorder(primitives, new Point(cx, height), new Point(cx + w, height),
                    ContinuesBelow(table, r, col) ? null : own.Bottom ?? (r == table.Rows.Length - 1 ? borders.Bottom : borders.InsideHorizontal));
                AddBorder(primitives, new Point(cx, 0), new Point(cx, height), own.Left ?? (col == 0 ? borders.Left : borders.InsideVertical));
                AddBorder(primitives, new Point(cx + w, 0), new Point(cx + w, height), own.Right ?? (last ? borders.Right : borders.InsideVertical));
            }

            chunks.Add(new Chunk(height, primitives.ToImmutable(), []));
        }
    }

    private static void AddBorder(ImmutableArray<Primitive>.Builder items, Point from, Point to, Border? border)
    {
        if (border is { IsVisible: true } visible)
        {
            items.Add(new LinePrimitive(from, to, visible));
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

    /// <summary>Anchos de columna: los de la rejilla o, si no hay, el ancho disponible repartido por igual.</summary>
    private static double[] Columns(Table table, double width)
    {
        var count = table.Rows.Select(r => r.Cells.Sum(c => Math.Max(c.GridSpan, 1))).DefaultIfEmpty(1).Max();
        var grid = table.Grid.Select(Units.Dip).ToList();
        if (grid.Sum() <= 0)
        {
            return [.. Enumerable.Repeat(width / Math.Max(count, 1), Math.Max(count, 1))];
        }

        var average = grid.Average();
        while (grid.Count < count)
        {
            grid.Add(average);
        }

        return [.. grid];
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
    /// Maqueta los bloques de una celda en un solo bloque, con rutas <c>[fila, celda, bloque, ...]</c>; las
    /// flotantes se anclan a la celda.
    /// </summary>
    private (ImmutableArray<Primitive> Items, double Height) Compose(ImmutableArray<Block> blocks, double width, ReadOnlySpan<int> cell)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var y = 0d;
        for (var b = 0; b < blocks.Length; b++)
        {
            int[] prefix = [.. cell, b];
            foreach (var chunk in LayoutBlock(blocks[b], width))
            {
                foreach (var item in chunk.Items)
                {
                    items.Add(item.Place(new Vector(0, y), prefix));
                }

                var frame = new Rect(0, 0, width, y);
                foreach (var floating in chunk.Floating)
                {
                    items.Add(Anchor(floating, frame, frame, y).Place(default, prefix));
                }

                y += chunk.Height;
            }
        }

        return (items.ToImmutable(), y);
    }

    /// <summary>Acumula el texto de un párrafo con el formato de cada fragmento y lo parte en líneas.</summary>
    private sealed class TextBuilder(ParagraphStyle style, ParagraphAlignment alignment, double width)
    {
        private static readonly IBrush Link = new ImmutableSolidColorBrush(Color.FromRgb(0x05, 0x63, 0xC1));
        private static readonly IBrush Deleted = new ImmutableSolidColorBrush(Color.FromRgb(0xC0, 0x00, 0x00));

        private readonly StringBuilder _text = new();
        private readonly List<int> _pageBreaks = [];
        private readonly List<ValueSpan<TextRunProperties>> _spans = [];
        private readonly double _size = Units.FromPoints(style.FontSize);
        private readonly IBrush _foreground = Units.Brush(style.Color) ?? Brushes.Black;
        private readonly FontFamily _family = new(style.FontFamily ?? DefaultFont);

        /// <summary>Desplazamiento en el párrafo del texto aún sin maquetar.</summary>
        private int _start;

        public void Append(string text, RunFormat format, string? kind)
        {
            if (text.Length == 0)
            {
                return;
            }

            var bold = style.Bold || format.Bold;
            var italic = style.Italic || format.Italic || kind == "preserved";
            var (brush, decorations) = kind switch
            {
                "hyperlink" => (Link, TextDecorations.Underline),
                "ins" => (_foreground, TextDecorations.Underline),
                "del" => (Deleted, TextDecorations.Strikethrough),
                "preserved" => (Brushes.Gray, null),
                _ => (_foreground, format.Underline ? TextDecorations.Underline : null),
            };
            var family = format.Font is { } font ? new FontFamily(font) : _family;
            var size = format.Size is { } points ? Units.FromPoints(points) : _size;
            var properties = new GenericTextRunProperties(Typeface(family, bold, italic), size, decorations, brush);
            _spans.Add(new ValueSpan<TextRunProperties>(_text.Length, text.Length, properties));
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\f')
                {
                    _pageBreaks.Add(_text.Length + i);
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

        /// <summary>Convierte el texto acumulado en un trozo por línea y vacía el acumulador.</summary>
        public void Flush(List<Chunk> chunks, bool force)
        {
            if (_text.Length == 0 && !force)
            {
                return;
            }

            var text = _text.ToString();
            if (Band is null)
            {
                foreach (var line in Layout(text, _spans, width).TextLines)
                {
                    AddLine(chunks, line, 0, 0, width);
                }
            }
            else
            {
                FlushAround(chunks, text);
            }

            _start += _text.Length;
            _text.Clear();
            _spans.Clear();
            _pageBreaks.Clear();
        }

        /// <summary>
        /// Maqueta línea a línea, cada una con el ancho libre a su altura: el texto rodea los objetos flotantes.
        /// Cada línea sale de maquetar el resto del texto con ese ancho y quedarse con la primera.
        /// </summary>
        private void FlushAround(List<Chunk> chunks, string text)
        {
            var offset = 0;
            var estimate = double.IsNaN(LineHeight()) ? _size * 1.2 : LineHeight();
            for (var guard = 0; guard < 100_000; guard++)
            {
                var band = Band!(estimate);
                if (band.Down > 0)
                {
                    chunks.Add(new Chunk(band.Down, [], [])); // Baja la línea por debajo del objeto.
                    continue;
                }

                var lines = Layout(text[offset..], Slice(offset, text.Length), band.Width).TextLines;
                var line = lines[0];
                AddLine(chunks, line, offset, band.Left, band.Width);
                offset += line.Length;
                estimate = line.Height;
                if (lines.Count == 1 || line.Length == 0 || offset >= text.Length)
                {
                    return;
                }
            }
        }

        /// <summary>Estilos de <c>[from..to]</c> del texto acumulado, con posiciones relativas a <paramref name="from"/>.</summary>
        private List<ValueSpan<TextRunProperties>> Slice(int from, int to)
        {
            var result = new List<ValueSpan<TextRunProperties>>(_spans.Count);
            foreach (var span in _spans)
            {
                var (a, b) = (Math.Max(span.Start, from), Math.Min(span.Start + span.Length, to));
                if (b > a)
                {
                    result.Add(new ValueSpan<TextRunProperties>(a - from, b - a, span.Value));
                }
            }

            return result;
        }

        /// <summary>Añade una línea maquetada a partir de <paramref name="offset"/> del texto acumulado.</summary>
        private void AddLine(List<Chunk> chunks, TextLine line, int offset, double left, double boxWidth)
        {
            // La línea ya lleva su desplazamiento por alineación (Start): se dibuja desde el borde de la caja.
            var start = offset + line.FirstTextSourceIndex;
            var end = start + line.Length;
            var breakAfter = _pageBreaks.Exists(b => b >= start && b < end);
            chunks.Add(new Chunk(line.Height, [new TextPrimitive(line, new Point(left, 0), _start + offset, boxWidth)], [], BreakAfter: breakAfter));
        }

        private TextLayout Layout(string text, List<ValueSpan<TextRunProperties>> spans, double maxWidth) =>
            new(
                text,
                Typeface(_family, style.Bold, style.Italic),
                _size,
                _foreground,
                textAlignment: alignment switch
                {
                    ParagraphAlignment.Center => TextAlignment.Center,
                    ParagraphAlignment.Right => TextAlignment.Right,
                    ParagraphAlignment.Justify => TextAlignment.Justify,
                    _ => TextAlignment.Left,
                },
                textWrapping: TextWrapping.Wrap,
                maxWidth: maxWidth,
                lineHeight: LineHeight(),
                textStyleOverrides: [.. spans]);

        private static Typeface Typeface(FontFamily family, bool bold, bool italic) =>
            new(family, italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);

        /// <summary>Altura de línea fija, proporcional (respecto a 1,15 × tamaño) o natural (<c>NaN</c>).</summary>
        private double LineHeight() => style.ExactLineHeight is { } exact
            ? Units.FromPoints(exact)
            : Math.Abs(style.LineSpacing - 1) > 0.01 ? _size * 1.15 * style.LineSpacing : double.NaN;
    }
}

/// <summary>
/// Trozos ya maquetados por bloque y mapas de bits decodificados, para no rehacer trabajo entre una
/// paginación y la siguiente. Se indexa por identidad del bloque: el modelo es inmutable.
/// </summary>
internal sealed class LayoutCache
{
    private readonly ConditionalWeakTable<Block, Entry> _blocks = [];
    private readonly Dictionary<string, Bitmap?> _bitmaps = new(StringComparer.Ordinal);
    private ResourceSet? _resources;

    private sealed record Entry(double Width, StyleSheet Styles, IReadOnlyList<PageLayout.Chunk> Chunks);

    public IReadOnlyList<PageLayout.Chunk>? Find(Block block, double width, Document document) =>
        _blocks.TryGetValue(block, out var entry) && entry.Width == width && ReferenceEquals(entry.Styles, document.Styles)
            ? entry.Chunks
            : null;

    public void Store(Block block, double width, Document document, IReadOnlyList<PageLayout.Chunk> chunks) =>
        _blocks.AddOrUpdate(block, new Entry(width, document.Styles, chunks));

    public Bitmap? Bitmap(Document document, string resourceId)
    {
        if (!ReferenceEquals(_resources, document.Resources))
        {
            _bitmaps.Clear();
            _resources = document.Resources;
        }

        if (!_bitmaps.TryGetValue(resourceId, out var bitmap))
        {
            bitmap = Decode(document.Resources.Find(resourceId));
            _bitmaps[resourceId] = bitmap;
        }

        return bitmap;
    }

    private static Bitmap? Decode(Resource? resource)
    {
        if (resource is null)
        {
            return null;
        }

        try
        {
            return new Bitmap(new MemoryStream(resource.Bytes.ToArray(), writable: false));
        }
#pragma warning disable CA1031 // Cualquier imagen ilegible (EMF, WMF, dañada) se muestra como un marco vacío.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
