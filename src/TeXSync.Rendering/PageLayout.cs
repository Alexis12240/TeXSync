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
internal sealed record LaidOutPage(Size Size, Rect Content, ImmutableArray<Primitive> Items);

/// <summary>
/// Pagina un documento a tamaño real. Los bloques se descomponen en trozos indivisibles (una línea de texto,
/// una fila de tabla, una imagen en línea) y se colocan de arriba abajo dentro de los márgenes; un trozo que
/// no cabe pasa a la página siguiente. Los estilos ya vienen resueltos en <see cref="Document.Styles"/>.
/// </summary>
/// <remarks>
/// Los trozos de cada bloque se guardan en una <see cref="LayoutCache"/>: como el modelo es inmutable, un bloque
/// sin cambios es el mismo objeto y no se vuelve a maquetar. Al escribir solo se maqueta el párrafo editado y
/// se recoloca el resto. Aún no hace: ajuste del texto alrededor de objetos flotantes, encabezados y pies,
/// varias secciones, sangrías ni "conservar con el siguiente".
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

    private ImmutableArray<LaidOutPage> Run()
    {
        var setup = _document.Page ?? PageSetup.Default;
        var page = new Rect(0, 0, Units.Dip(setup.Width), Units.Dip(setup.Height));
        var m = setup.Margins;
        // Un margen negativo arriba o abajo fija la distancia sin que el encabezado la empuje.
        var left = Units.Dip(m.Left + m.Gutter);
        var top = Math.Abs(Units.Dip(m.Top));
        var content = new Rect(
            left,
            top,
            Math.Max(page.Width - left - Units.Dip(m.Right), Units.DipPerInch),
            Math.Max(page.Height - top - Math.Abs(Units.Dip(m.Bottom)), Units.DipPerInch));

        var pages = ImmutableArray.CreateBuilder<LaidOutPage>();
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var y = content.Top;
        var empty = true;
        var breakPending = false;
        for (var index = 0; index < _document.Blocks.Length; index++)
        {
            ReadOnlySpan<int> path = [index];
            foreach (var chunk in LayoutBlock(_document.Blocks[index], content.Width))
            {
                if (chunk.IsGap)
                {
                    // El espacio entre párrafos no se arrastra al principio de una página.
                    y += empty || breakPending ? 0 : chunk.Height;
                    continue;
                }

                if (!empty && (breakPending || y + chunk.Height > content.Bottom + 0.01))
                {
                    pages.Add(new LaidOutPage(page.Size, content, items.ToImmutable()));
                    items.Clear();
                    y = content.Top;
                }

                var offset = new Vector(content.X, y);
                foreach (var item in chunk.Items)
                {
                    items.Add(item.Place(offset, path));
                }

                foreach (var floating in chunk.Floating)
                {
                    items.Add(Anchor(floating, page, content, y).Place(default, path));
                }

                y += chunk.Height;
                empty = false;
                breakPending = chunk.BreakAfter;
            }
        }

        pages.Add(new LaidOutPage(page.Size, content, items.ToImmutable()));
        return pages.ToImmutable();
    }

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
        if (_cache.Find(block, width, _document) is { } cached)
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

        _cache.Store(block, width, _document, chunks);
        return chunks;
    }

    private void LayoutParagraph(Paragraph paragraph, double width, List<Chunk> chunks)
    {
        var style = _document.Styles.Resolve(paragraph.StyleId);
        var alignment = paragraph.Alignment ?? style.Alignment;
        if (style.SpaceBefore > 0)
        {
            chunks.Add(Chunk.Gap(Units.FromPoints(style.SpaceBefore)));
        }

        var first = chunks.Count;
        var text = new TextBuilder(style, alignment, width);
        var floating = ImmutableArray.CreateBuilder<Floating>();
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            switch (paragraph.Inlines[i])
            {
                case TextRun run:
                    text.Append(run.Text, run.Format, KindOf(run.Wrapper));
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
            var properties = new GenericTextRunProperties(Typeface(bold, italic), _size, decorations, brush);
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

        /// <summary>Convierte el texto acumulado en un trozo por línea y vacía el acumulador.</summary>
        public void Flush(List<Chunk> chunks, bool force)
        {
            if (_text.Length == 0 && !force)
            {
                return;
            }

            var layout = new TextLayout(
                _text.ToString(),
                Typeface(style.Bold, style.Italic),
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
                maxWidth: width,
                lineHeight: LineHeight(),
                textStyleOverrides: [.. _spans]);
            foreach (var line in layout.TextLines)
            {
                // La línea ya lleva su desplazamiento por alineación (Start): se dibuja desde el borde de la caja.
                var end = line.FirstTextSourceIndex + line.Length;
                var breakAfter = _pageBreaks.Exists(b => b >= line.FirstTextSourceIndex && b < end);
                chunks.Add(new Chunk(line.Height, [new TextPrimitive(line, default, _start, width)], [], BreakAfter: breakAfter));
            }

            _start += _text.Length;
            _text.Clear();
            _spans.Clear();
            _pageBreaks.Clear();
        }

        private Typeface Typeface(bool bold, bool italic) =>
            new(_family, italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);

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
