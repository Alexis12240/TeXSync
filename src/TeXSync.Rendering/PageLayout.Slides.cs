using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using TeXSync.Model;
using TextRun = TeXSync.Model.TextRun;

namespace TeXSync.Rendering;

/// <content>El texto de las diapositivas, con las reglas medidas en PowerPoint 16.</content>
internal sealed partial class PageLayout
{
    /// <summary>
    /// Añade a un párrafo sus espacios. Los que van en líneas se miden con la letra más alta de su primera línea (el de antes)
    /// o de la última (el de después), que ya viene reducida si el texto se ajusta a su forma.
    /// </summary>
    private static void SpaceOut(List<Chunk> chunks, int first, ParagraphStyle style)
    {
        if (chunks.Count == first)
        {
            return;
        }

        var after = style.SpaceAfterShare is { } below ? below * chunks[^1].Letters : Units.FromPoints(style.SpaceAfter);
        var before = style.SpaceBeforeShare is { } above ? above * chunks[first].Letters : Units.FromPoints(style.SpaceBefore);
        if (after > 0)
        {
            chunks.Add(Chunk.Gap(after));
        }

        if (before > 0)
        {
            chunks.Insert(first, Chunk.Gap(before));
        }
    }

    /// <summary>El texto de la forma pide que se dejen también el espacio de encima del primer párrafo y el de debajo del último.</summary>
    private bool _outerSpacing;

    /// <summary>Los trozos de un párrafo sin los espacios que PowerPoint no deja: encima del primero ni debajo del último.</summary>
    private IEnumerable<Chunk> SpacedOnSlide(IReadOnlyList<Chunk> chunks, bool first, bool last)
    {
        var skip = first && !_outerSpacing && chunks[0].IsGap ? 1 : 0;
        var drop = last && !_outerSpacing && chunks[^1].IsGap ? 1 : 0;
        return chunks.Skip(skip).Take(chunks.Count - skip - drop);
    }

    /// <summary>Las formas de un SmartArt compuesto, con su texto al tamaño que les toca (<see cref="Shape.Fit"/>).</summary>
    private ImmutableArray<Shape> Fitted(ImmutableArray<Shape> shapes, int inline)
    {
        foreach (var group in shapes.Select(s => s.Fit?.Group).OfType<string>().Distinct().ToList())
        {
            // Tamaños enteros, como Office: el mayor con el que caben todas, buscado por mitades.
            var members = shapes.Where(s => s.Fit?.Group == group).ToList();
            var (fits, over) = (1, (int)members.Min(s => s.Fit!.Largest) + 1);
            while (over - fits > 1)
            {
                var size = (fits + over) / 2;
                (fits, over) = members.TrueForAll(s => FitsAt(s, size, inline)) ? (size, over) : (fits, size);
            }

            shapes = [.. shapes.Select(s => s.Fit?.Group == group ? AtSize(s, fits) with { Fit = null } : s)];
        }

        return shapes;
    }

    /// <summary>La forma con ese tamaño en el texto que no trae el suyo, y los márgenes que le tocan.</summary>
    private static Shape AtSize(Shape shape, int size)
    {
        var margin = Length.FromPoints(shape.Fit!.Inset + (shape.Fit.Margin * shape.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<TextRun>().Select(r => r.Format.Size ?? size).DefaultIfEmpty(size).Max()));
        return shape.RestyleText(f => f.Size is null ? f with { Size = size } : f) with { PaddingLeft = margin, PaddingTop = margin, PaddingRight = margin, PaddingBottom = margin };
    }

    /// <summary>¿Cabe el texto a ese tamaño, sin partir ninguna palabra?</summary>
    private bool FitsAt(Shape shape, int size, int inline)
    {
        var sized = AtSize(shape, size);
        var inset = shape.Geometry == ShapeGeometry.Ellipse ? 0.2929 : 0;
        var margin = Units.Dip(sized.PaddingLeft) * 2;
        var (width, height) = ((Units.Dip(shape.Width) * (1 - inset)) - margin, (Units.Dip(shape.Height) * (1 - inset)) - margin);
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        var words = sized.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<TextRun>().SelectMany(r => r.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => (Block)(p with { Inlines = [r with { Text = w }] })))).ToImmutableArray();
        var longest = Compose(words, 100_000, [inline, 0]).Items.OfType<TextPrimitive>().Select(t => t.Line.Width).DefaultIfEmpty(0).Max();
        return longest <= width && Compose(sized.Blocks, width, [inline, 0]).Height <= height;
    }

    /// <summary>
    /// El texto de una forma de una diapositiva, en sus columnas y centrado a lo ancho si lo pide: entonces
    /// <paramref name="width"/> pasa a ser el de su línea más larga y <paramref name="shift"/>, lo que se aparta.
    /// </summary>
    private (ImmutableArray<Primitive> Items, double Height) ComposeSlideText(Shape shape, ref double width, ref double shift, double room, ReadOnlySpan<int> path)
    {
        _outerSpacing = shape.KeepsOuterSpacing;
        try
        {
            if (shape.Columns > 1)
            {
                return InColumns(shape, width, room, path);
            }

            var composed = Compose(shape.Blocks, width, path);
            if (!shape.CentersText)
            {
                return composed;
            }

            var longest = composed.Items.OfType<TextPrimitive>().Select(t => t.Origin.X + t.Line.Width).DefaultIfEmpty(width).Max() + 0.5;
            if (shape.Blocks.Any(b => b is not Paragraph p || (p.Alignment ?? StyleOf(p).Alignment) != ParagraphAlignment.Left))
            {
                // Lo que no va a la izquierda se alinea dentro del bloque, no de la forma: hay que saber lo que ocupa cada línea.
                longest = composed.Items.OfType<TextPrimitive>().Select(t => t.Origin.X + t.Line.WidthIncludingTrailingWhitespace).DefaultIfEmpty(width).Max() + 0.5;
            }

            if (longest < width)
            {
                shift += (width - longest) / 2;
                width = longest;
                composed = Compose(shape.Blocks, width, path);
            }

            return composed;
        }
        finally
        {
            _outerSpacing = false;
        }
    }

    /// <summary>
    /// El texto repartido en columnas: cada una se llena hasta el alto de la forma y, si no cabe en ellas, hasta el menor alto
    /// con el que sí.
    /// </summary>
    private (ImmutableArray<Primitive> Items, double Height) InColumns(Shape shape, double width, double room, ReadOnlySpan<int> path)
    {
        var gap = Units.Dip(shape.ColumnGap);
        var column = Math.Max((width - (gap * (shape.Columns - 1))) / shape.Columns, 1);
        var lines = Lines(shape.Blocks, column, path);
        var limit = room;
        List<List<(Chunk Chunk, int[] Path)>> columns;
        while (true)
        {
            (columns, var next) = Fill(lines, limit);
            if (columns.Count <= shape.Columns || next <= limit)
            {
                break;
            }

            limit = next;
        }

        var items = ImmutableArray.CreateBuilder<Primitive>();
        var height = 0d;
        for (var c = 0; c < columns.Count; c++)
        {
            var (own, tall) = Stack(columns[c], column);
            var at = new Vector(c * (column + gap), 0);
            items.AddRange(own.Select(i => i.Offset(at)));
            height = Math.Max(height, tall);
        }

        return (items.ToImmutable(), height);

        // Las columnas de este alto y el siguiente alto con el que alguna gana una línea.
        static (List<List<(Chunk Chunk, int[] Path)>> Columns, double Next) Fill(List<(Chunk Chunk, int[] Path)> lines, double limit)
        {
            var columns = new List<List<(Chunk Chunk, int[] Path)>> { new() };
            var (y, next) = (0d, double.PositiveInfinity);
            foreach (var line in lines)
            {
                if (columns[^1].Count == 0 && line.Chunk.IsGap && columns.Count > 1)
                {
                    continue; // El espacio entre párrafos no pasa a la columna siguiente.
                }

                var reach = y + line.Chunk.Height + line.Chunk.Foot;
                if (!line.Chunk.IsGap && reach > limit + 0.01 && columns[^1].Count > 0)
                {
                    next = Math.Min(next, reach);
                    columns.Add([]);
                    y = 0;
                }

                columns[^1].Add(line);
                y += line.Chunk.Height;
            }

            return (columns, next);
        }
    }

    /// <content>Las líneas de PowerPoint: su alto, su línea base y su viñeta.</content>
    private sealed partial class TextBuilder
    {
        /// <summary>Alto de una línea sencilla de PowerPoint respecto al tamaño de su letra, sea cual sea la fuente.</summary>
        private const double SlideHeight = 1.2;

        /// <summary>Parte de una línea agrandada, reducida o de alto exacto que queda sobre su línea base.</summary>
        private const double SlideAscent = 0.75;

        /// <summary>Tamaño de la marca de párrafo: el de un párrafo vacío y el de la línea vacía que deja un salto al final.</summary>
        public double? MarkSize { get; init; }

        /// <summary>
        /// Una línea sencilla mide 1,2 veces su letra más alta y la línea base la parte como la ascendente y la descendente de la
        /// fuente. Con más interlineado o con un alto exacto, la línea base queda a tres cuartos de su alto; con menos, lo que
        /// falta se quita de encima, sin pasar de esos tres cuartos. La última línea de un texto solo baja lo que su letra.
        /// </summary>
        private Chunk SlideLine(TextLine line, int start, ImmutableArray<Primitive>.Builder items)
        {
            var (ascent, tallest) = (0.0, 0.0);
            var (over, under) = (0.0, 0.0);
            foreach (var run in line.TextRuns)
            {
                switch (run)
                {
                    case ShapedTextRun shaped:
                        var size = shaped.Properties is ScaledRunProperties { FullSize: var full } ? full : shaped.ShapedBuffer.FontRenderingEmSize;
                        ascent = Math.Max(ascent, FontAscent.Of(shaped.ShapedBuffer.GlyphTypeface).Share * SlideHeight * size);
                        tallest = Math.Max(tallest, size);
                        break;
                    case ObjectRun { Size.Height: > 0, IsTab: false } item:
                        over = Math.Max(over, item.Baseline);
                        under = Math.Max(under, item.Size.Height - item.Baseline);
                        break;
                }
            }

            if (tallest == 0 && over == 0)
            {
                // Una línea vacía mide lo que su salto o, si es la última, lo que la marca del párrafo.
                var empty = start < _text.Length ? PropertiesAt(start) : null;
                tallest = empty is ScaledRunProperties { FullSize: var full } ? full : empty?.FontRenderingEmSize ?? MarkSize ?? _size;
                ascent = FontAscent.Of((empty?.Typeface ?? Typeface(_family, style.Bold, style.Italic)).GlyphTypeface).Share * SlideHeight * tallest;
            }

            var letters = tallest * SlideHeight;
            var descent = Math.Max(letters - ascent, under);
            ascent = Math.Max(ascent, over);
            var natural = ascent + descent;
            var (height, baseline) = (natural, ascent);
            if (style.ExactLineHeight is { } exact)
            {
                height = Units.FromPoints(exact);
                baseline = height * SlideAscent;
            }
            else if (style.LineSpacing != 1 && tallest > 0)
            {
                height = Math.Max(natural + (letters * (Math.Max(style.LineSpacing, 0.06) - 1)), 0.1);
                baseline = style.LineSpacing > 1 ? Math.Max(height * SlideAscent, over) : Math.Max(ascent - (natural - height), height * SlideAscent);
            }

            // Los espacios del final de una línea a la derecha quedan fuera de su caja.
            var move = new Vector(alignment == ParagraphAlignment.Right ? line.WidthIncludingTrailingWhitespace - line.Width : 0, baseline - line.Baseline);
            return new Chunk(height, move != default ? [.. items.Select(i => i.Offset(move))] : items.ToImmutable(), [])
            {
                Foot = baseline + descent - height,
                Letters = letters > 0 ? letters : natural,
            };
        }

        /// <summary>El texto va justo detrás del número si este no cabe en la sangría, y no en la tabulación siguiente.</summary>
        private bool _tight;

        /// <summary>
        /// Número o viñeta de una diapositiva: sigue el tamaño, el color, la fuente y el grosor de la primera letra
        /// (<paramref name="first"/>), salvo lo que diga él.
        /// </summary>
        public void SetSlideLabel(string text, ListLevel level, RunFormat first)
        {
            var family = (level.Font ?? first.Font) is { } font ? Family(font, substitutes) : _family;
            var typeface = Typeface(family, style.Bold || first.Bold || level.Bold, style.Italic || first.Italic);
            var size = level.Size is { } own ? Units.FromPoints(Scaled(own, Scale))
                : (first.Size is { } letters ? Units.FromPoints(Scaled(letters, Scale)) : _size) * level.Scale;
            _label = (new TextLayout(text, typeface, size, Units.Brush(level.Color) ?? Units.Brush(first.Color) ?? _foreground), level.Suffix, level.Alignment);
            _tight = true;
        }

        /// <summary>
        /// El número empieza en la menor de las dos sangrías, la del párrafo y la de su primera línea, y el texto en la mayor o
        /// detrás del número si llega más lejos.
        /// </summary>
        private double SlideLabelAdvance(TextLayout label)
        {
            var start = _left + _first;
            var space = _label is { Suffix: ListSuffix.Space } ? _size * 0.25 : 0;
            return Math.Max(Math.Max(_left, start), LabelLeft(Math.Min(_left, start)) + label.WidthIncludingTrailingWhitespace + space) - start;
        }
    }
}
