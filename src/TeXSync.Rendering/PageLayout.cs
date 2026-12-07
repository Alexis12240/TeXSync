using System.Collections.Immutable;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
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
/// Aún no hace: ajuste del texto alrededor de objetos flotantes, encabezados y pies, varias secciones,
/// sangrías ni "conservar con el siguiente".
/// </remarks>
internal sealed class PageLayout
{
    /// <summary>Margen izquierdo y derecho de celda por defecto en Word (0,08 in).</summary>
    private const double CellPadding = 0.08 * Units.DipPerInch;

    /// <summary>Fuente de Word cuando el documento no define ninguna.</summary>
    private const string DefaultFont = "Times New Roman";

    private readonly Document _document;
    private readonly Dictionary<string, Bitmap?> _bitmaps = new(StringComparer.Ordinal);

    private PageLayout(Document document) => _document = document;

    public static ImmutableArray<LaidOutPage> Paginate(Document document) => new PageLayout(document).Run();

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
        foreach (var chunk in LayoutBlocks(_document.Blocks, content.Width))
        {
            if (chunk.IsGap)
            {
                // El espacio entre párrafos no se arrastra al principio de una página.
                y += empty ? 0 : chunk.Height;
                continue;
            }

            if (!empty && y + chunk.Height > content.Bottom + 0.01)
            {
                pages.Add(new LaidOutPage(page.Size, content, items.ToImmutable()));
                items.Clear();
                y = content.Top;
            }

            var offset = new Vector(content.X, y);
            foreach (var item in chunk.Items)
            {
                items.Add(item.Offset(offset));
            }

            foreach (var image in chunk.Floating)
            {
                items.Add(new ImagePrimitive(BitmapOf(image.ResourceId), Anchor(image, page, content, y)));
            }

            y += chunk.Height;
            empty = false;
        }

        pages.Add(new LaidOutPage(page.Size, content, items.ToImmutable()));
        return pages.ToImmutable();
    }

    /// <summary>Trozo indivisible del flujo, con sus elementos relativos a su esquina superior izquierda.</summary>
    /// <param name="Floating">Imágenes flotantes ancladas al párrafo que empieza en este trozo.</param>
    /// <param name="IsGap">Espacio antes o después de un párrafo.</param>
    private sealed record Chunk(double Height, ImmutableArray<Primitive> Items, ImmutableArray<Image> Floating, bool IsGap = false)
    {
        public static Chunk Gap(double height) => new(height, [], [], IsGap: true);
    }

    private List<Chunk> LayoutBlocks(IEnumerable<Block> blocks, double width)
    {
        var chunks = new List<Chunk>();
        foreach (var block in blocks)
        {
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
        }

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
        var floating = ImmutableArray.CreateBuilder<Image>();
        foreach (var inline in paragraph.Inlines)
        {
            switch (inline)
            {
                case TextRun run:
                    text.Append(run.Text, run.Format, kind: null);
                    break;
                case PreservedInline preserved:
                    text.Append(preserved.Text, default, preserved.Kind);
                    break;
                case Image { Floating: not null } image:
                    floating.Add(image);
                    break;
                case Image image:
                    text.Flush(chunks, force: false);
                    chunks.Add(InlineImage(image, width, alignment));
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

    private void LayoutPreserved(Block block, double width, List<Chunk> chunks)
    {
        var text = new TextBuilder(_document.Styles.DefaultParagraph, ParagraphAlignment.Left, width);
        text.Append(block.PlainText, default, "preserved");
        text.Flush(chunks, force: true);
    }

    private Chunk InlineImage(Image image, double width, ParagraphAlignment alignment)
    {
        var (w, h) = (Units.Dip(image.Width), Units.Dip(image.Height));
        var x = alignment switch
        {
            ParagraphAlignment.Center => (width - w) / 2,
            ParagraphAlignment.Right => width - w,
            _ => 0,
        };
        return new Chunk(h, [new ImagePrimitive(BitmapOf(image.ResourceId), new Rect(Math.Max(x, 0), 0, w, h))], []);
    }

    /// <summary>Caja de una imagen flotante según su marco de referencia, desplazamiento o alineación.</summary>
    private static Rect Anchor(Image image, Rect page, Rect content, double paragraphTop)
    {
        var f = image.Floating!;
        var (w, h) = (Units.Dip(image.Width), Units.Dip(image.Height));
        var (left, width) = f.HorizontalFrame == AnchorFrame.Page ? (page.X, page.Width) : (content.X, content.Width);
        var (top, height) = f.VerticalFrame switch
        {
            AnchorFrame.Page => (page.Y, page.Height),
            AnchorFrame.Margin => (content.Y, content.Height),
            _ => (paragraphTop, 0d),
        };
        var x = f.OffsetX is { } ox ? left + Units.Dip(ox) : Align(f.AlignX, left, width, w);
        var y = f.OffsetY is { } oy ? top + Units.Dip(oy) : Align(f.AlignY, top, height, h);
        return new Rect(x, y, w, h);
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
            foreach (var cell in table.Rows[r].Cells)
            {
                var span = Math.Max(cell.GridSpan, 1);
                var w = ColumnsWidth(columns, column, span);
                var items = ImmutableArray<Primitive>.Empty;
                if (cell.Merge != VerticalMerge.Continue)
                {
                    (items, var h) = Compose(LayoutBlocks(cell.Blocks, Math.Max(w - (2 * CellPadding), 1)));
                    height = Math.Max(height, h);
                }

                cells.Add((cell, column, span, x, w, items));
                column += span;
                x += w;
            }

            var row = ImmutableArray.CreateBuilder<Primitive>();
            foreach (var (cell, col, span, cx, w, items) in cells)
            {
                var offset = new Vector(cx + CellPadding, 0);
                foreach (var item in items)
                {
                    row.Add(item.Offset(offset));
                }

                var last = col + span >= columns.Length;
                var own = cell.Borders;
                AddBorder(row, new Point(cx, 0), new Point(cx + w, 0),
                    cell.Merge == VerticalMerge.Continue ? null : own.Top ?? (r == 0 ? borders.Top : borders.InsideHorizontal));
                AddBorder(row, new Point(cx, height), new Point(cx + w, height),
                    ContinuesBelow(table, r, col) ? null : own.Bottom ?? (r == table.Rows.Length - 1 ? borders.Bottom : borders.InsideHorizontal));
                AddBorder(row, new Point(cx, 0), new Point(cx, height), own.Left ?? (col == 0 ? borders.Left : borders.InsideVertical));
                AddBorder(row, new Point(cx + w, 0), new Point(cx + w, height), own.Right ?? (last ? borders.Right : borders.InsideVertical));
            }

            chunks.Add(new Chunk(height, row.ToImmutable(), []));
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

    /// <summary>Junta los trozos de una celda en un solo bloque; las flotantes se anclan a la celda.</summary>
    private (ImmutableArray<Primitive> Items, double Height) Compose(List<Chunk> chunks)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>();
        var y = 0d;
        var width = chunks.SelectMany(c => c.Items).Select(i => i.Bounds.Right).DefaultIfEmpty(0).Max();
        foreach (var chunk in chunks)
        {
            foreach (var item in chunk.Items)
            {
                items.Add(item.Offset(new Vector(0, y)));
            }

            var frame = new Rect(0, 0, width, y);
            foreach (var image in chunk.Floating)
            {
                items.Add(new ImagePrimitive(BitmapOf(image.ResourceId), Anchor(image, frame, frame, y)));
            }

            y += chunk.Height;
        }

        return (items.ToImmutable(), y);
    }

    private Bitmap? BitmapOf(string resourceId)
    {
        if (!_bitmaps.TryGetValue(resourceId, out var bitmap))
        {
            bitmap = Decode(_document.Resources.Find(resourceId));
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

    /// <summary>Acumula el texto de un párrafo con el formato de cada fragmento y lo parte en líneas.</summary>
    private sealed class TextBuilder(ParagraphStyle style, ParagraphAlignment alignment, double width)
    {
        private static readonly IBrush Link = new ImmutableSolidColorBrush(Color.FromRgb(0x05, 0x63, 0xC1));
        private static readonly IBrush Deleted = new ImmutableSolidColorBrush(Color.FromRgb(0xC0, 0x00, 0x00));

        private readonly StringBuilder _text = new();
        private readonly List<ValueSpan<TextRunProperties>> _spans = [];
        private readonly double _size = Units.FromPoints(style.FontSize);
        private readonly IBrush _foreground = Units.Brush(style.Color) ?? Brushes.Black;
        private readonly FontFamily _family = new(style.FontFamily ?? DefaultFont);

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
            _text.Append(text);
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
                chunks.Add(new Chunk(line.Height, [new TextPrimitive(line, new Point(line.Start, 0))], []));
            }

            _text.Clear();
            _spans.Clear();
        }

        private Typeface Typeface(bool bold, bool italic) =>
            new(_family, italic ? FontStyle.Italic : FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal);

        /// <summary>Altura de línea fija, proporcional (respecto a 1,15 × tamaño) o natural (<c>NaN</c>).</summary>
        private double LineHeight() => style.ExactLineHeight is { } exact
            ? Units.FromPoints(exact)
            : Math.Abs(style.LineSpacing - 1) > 0.01 ? _size * 1.15 * style.LineSpacing : double.NaN;
    }
}
