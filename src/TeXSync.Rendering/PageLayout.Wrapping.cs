using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>El texto alrededor de lo que flota: imágenes, formas, tablas y párrafos con marco.</summary>
internal sealed partial class PageLayout
{
    /// <summary>Distancia al texto de un objeto que no dice otra: 0,125 in a los lados, como Word.</summary>
    private static readonly WrapMargins DefaultDistance = new(Length.FromInches(0.125), Length.Zero, Length.FromInches(0.125), Length.Zero);

    /// <summary>Ancho mínimo para escribir al lado de un objeto, medido en Word: un cuarto de pulgada.</summary>
    private const double MinimumWrapWidth = 0.25 * Units.DipPerInch;

    /// <summary>Algo que flota y aparta el texto de la página.</summary>
    /// <param name="Area">Lo que ocupa con la distancia que guarda a cada lado.</param>
    /// <param name="At">Dónde se dibuja.</param>
    /// <param name="Source">Bloque y elemento que lo anclan; el elemento es -1 en una tabla o un marco.</param>
    private sealed record Obstacle(Rect Area, Point At, TextWrap Wrap, WrapSide Side, (int Block, int Inline) Source)
    {
        /// <summary>Contorno del ajuste estrecho, en la página; vacío si es el rectángulo.</summary>
        public ImmutableArray<Point> Outline { get; init; } = [];

        /// <summary>Distancia del contorno al texto.</summary>
        public Thickness Distance { get; init; }

        /// <summary>Lo que quita a una línea que va de <paramref name="top"/> a <paramref name="bottom"/>.</summary>
        public (double Left, double Right)? Cut(double top, double bottom)
        {
            if (Area.Top >= bottom - 0.01 || Area.Bottom <= top + 0.01)
            {
                return null;
            }

            if (Outline.IsEmpty)
            {
                return (Area.Left, Area.Right);
            }

            var (left, right) = (double.PositiveInfinity, double.NegativeInfinity);
            for (var i = 0; i < Outline.Length; i++)
            {
                var (a, b) = (Outline[i], Outline[(i + 1) % Outline.Length]);
                var (from, to) = (Math.Max(Math.Min(a.Y, b.Y), top), Math.Min(Math.Max(a.Y, b.Y), bottom));
                if (from > to)
                {
                    continue;
                }

                foreach (var y in (ReadOnlySpan<double>)[from, to])
                {
                    var (first, last) = a.Y == b.Y ? (Math.Min(a.X, b.X), Math.Max(a.X, b.X)) : (a.X + ((b.X - a.X) * (y - a.Y) / (b.Y - a.Y))) is var x ? (x, x) : default;
                    (left, right) = (Math.Min(left, first), Math.Max(right, last));
                }
            }

            return left > right ? null : (left - Distance.Left, right + Distance.Right);
        }
    }

    /// <summary>
    /// Lo que queda libre a la altura de una línea: los huecos donde se escribe, de izquierda a derecha, y cuánto hay que bajar
    /// si no hay ninguno o no cabe en ellos ni una palabra.
    /// </summary>
    internal readonly record struct Band(ImmutableArray<(double Left, double Width)> Free, double Down);

    /// <summary>
    /// Lo que flota y aparta texto que está antes que su ancla en la misma página: se sabe tras maquetarla, así que se repite la
    /// maquetación con ello en su sitio desde el principio.
    /// </summary>
    private Dictionary<(int Block, int Inline), (int Page, Obstacle Obstacle)> _early = [];

    /// <summary>Todo lo que apartó texto en la última maquetación, y si había líneas antes a su altura.</summary>
    private readonly Dictionary<(int Block, int Inline), (int Page, Obstacle Obstacle, bool Late)> _floats = [];

    private ImmutableArray<LaidOutPage> Run()
    {
        for (var pass = 0; ; pass++)
        {
            _floats.Clear();
            var pages = Flow();
            var early = _floats.Where(f => f.Value.Late || (_early.TryGetValue(f.Key, out var was) && was.Page == f.Value.Page))
                .ToDictionary(f => f.Key, f => (f.Value.Page, f.Value.Obstacle));
            if (pass == 3 || (early.Count == _early.Count && early.All(f => _early.TryGetValue(f.Key, out var was) && was.Page == f.Value.Page)))
            {
                // Con objetos que apartan texto anterior a su ancla unas páginas dependen de otras: entonces no hay nada que aprovechar.
                _cache.Last = _trace ?? _cache.Last;
                return pages;
            }

            _early = early;
        }
    }

    /// <summary>Verdadero si el texto rodea el objeto o salta por encima y por debajo de él.</summary>
    private static bool Wraps(TextWrap wrap) => wrap is TextWrap.Square or TextWrap.Tight or TextWrap.Through or TextWrap.TopAndBottom;

    /// <summary>El hueco que aparta un objeto dibujado en <paramref name="box"/>.</summary>
    private static Obstacle ObstacleOf(FloatingPlacement placement, Rect box, (int Block, int Inline) source)
    {
        var d = placement.Distance ?? DefaultDistance;
        var distance = new Thickness(Units.Dip(d.Left), Units.Dip(d.Top), Units.Dip(d.Right), Units.Dip(d.Bottom));
        if (placement.Wrap is not (TextWrap.Tight or TextWrap.Through) || placement.Outline.IsDefaultOrEmpty)
        {
            return new Obstacle(box.Inflate(distance), box.Position, placement.Wrap, placement.Side, source);
        }

        ImmutableArray<Point> outline = [.. placement.Outline.Select(p => new Point(box.X + (p.X * box.Width), box.Y + (p.Y * box.Height)))];
        var (top, bottom) = (outline.Min(p => p.Y), outline.Max(p => p.Y));
        return new Obstacle(new Rect(box.X, top, box.Width, bottom - top), box.Position, placement.Wrap, placement.Side, source) { Outline = outline, Distance = distance };
    }

    /// <summary>Hasta dónde baja lo que aparta el texto de un párrafo que empieza en <paramref name="top"/> y se mueve con él.</summary>
    private static double Reach(Paragraph paragraph, Rect page, Rect content, double top) =>
        paragraph.Inlines.Select((inline, i) => (Inline: inline, Index: i))
            .Where(i => PlacementOf(i.Inline) is { VerticalFrame: AnchorFrame.Column or AnchorFrame.Paragraph or AnchorFrame.Line or AnchorFrame.Character or AnchorFrame.Other } f && Wraps(f.Wrap))
            .Select(i => BoxOf(new Floating(i.Inline, i.Index, []), page, content, content, top, top).Bottom)
            .DefaultIfEmpty(0).Max();

    /// <summary>
    /// Maqueta un párrafo cuyo texto empieza en <paramref name="top"/> rodeando los objetos de la página y los suyos. No se guarda
    /// en la caché: depende de su posición.
    /// </summary>
    /// <param name="anchor">Borde de arriba del párrafo, con su espacio anterior: desde él se miden los objetos.</param>
    private List<Chunk> LayoutAround(Paragraph paragraph, Rect page, Rect content, Rect column, double anchor, double top, List<Obstacle> obstacles, int block)
    {
        var around = new List<Obstacle>(obstacles);
        var chunks = new List<Chunk>();
        List<(int Inline, FloatingPlacement Placement)> later = [];
        for (var i = 0; i < paragraph.Inlines.Length; i++)
        {
            if (PlacementOf(paragraph.Inlines[i]) is not { } f || !Wraps(f.Wrap) || around.Exists(o => o.Source == (block, i)))
            {
                continue;
            }

            if (f.VerticalFrame == AnchorFrame.Line || f.HorizontalFrame == AnchorFrame.Character)
            {
                later.Add((i, f)); // Depende de en qué línea cae: antes hay que saber cuál es.
                continue;
            }

            around.Add(ObstacleOf(f, BoxOf(new Floating(paragraph.Inlines[i], i, []), page, content, column, anchor, top), (block, i)));
        }

        void Lay()
        {
            chunks.Clear();
            LayoutParagraph(paragraph, column.Width, chunks, (y, height) => FreeBand(around, column, top + y, height));
        }

        Lay();
        foreach (var (i, f) in later)
        {
            var y = top;
            foreach (var chunk in chunks.Where(c => !c.IsGap))
            {
                if (chunk.Floating.FirstOrDefault(o => o.Inline == i) is { } floating)
                {
                    around.Add(ObstacleOf(f, BoxOf(floating, page, content, column, anchor, y), (block, i)));
                    Lay();
                    break;
                }

                y += chunk.Height;
            }
        }

        return chunks;
    }

    /// <summary>Un bloque de una celda, que empieza a <paramref name="top"/> de su borde, con lo que flota en ella: aparta su texto y nada más.</summary>
    private IReadOnlyList<Chunk> LayoutInside(ImmutableArray<Block> blocks, int index, double width, double top, List<Obstacle> obstacles)
    {
        if (blocks[index] is not Paragraph paragraph || (obstacles.Count == 0 && !paragraph.Inlines.Any(i => PlacementOf(i) is { } f && Wraps(f.Wrap))))
        {
            return LayoutBlock(blocks[index], width);
        }

        var cell = new Rect(0, 0, width, top);
        var before = SpaceBefore(blocks, index);
        var chunks = LayoutAround(paragraph, cell, cell, cell, top, top + before, obstacles, index);
        var y = top + before;
        foreach (var chunk in chunks.Where(c => !c.IsGap))
        {
            obstacles.AddRange(chunk.Floating.Where(f => Wraps(f.Placement.Wrap))
                .Select(f => ObstacleOf(f.Placement, BoxOf(f, cell, cell, cell, top, y), (index, f.Inline))));
            y += chunk.Height;
        }

        return chunks;
    }

    /// <summary>Los huecos libres de la columna para una línea en <c>[top, top + height]</c>.</summary>
    private static Band FreeBand(List<Obstacle> obstacles, Rect column, double top, double height)
    {
        List<(double Left, double Right)> free = [(column.Left, column.Right)];
        var (down, below, cut) = (0d, double.PositiveInfinity, false);
        foreach (var obstacle in obstacles)
        {
            if (obstacle.Cut(top, top + height) is not var (left, right) || right <= column.Left + 0.01 || left >= column.Right - 0.01)
            {
                continue;
            }

            below = Math.Min(below, obstacle.Area.Bottom - top);
            if (obstacle.Wrap == TextWrap.TopAndBottom)
            {
                down = Math.Max(down, obstacle.Area.Bottom - top);
                continue;
            }

            var side = obstacle.Side == WrapSide.Largest ? left - column.Left > column.Right - right ? WrapSide.Left : WrapSide.Right : obstacle.Side;
            (left, right) = (side == WrapSide.Right ? column.Left : left, side == WrapSide.Left ? column.Right : right);
            cut = true;
            free = [.. free.SelectMany<(double Left, double Right), (double Left, double Right)>(f =>
                right <= f.Left || left >= f.Right ? [f] : [(f.Left, left), (right, f.Right)])
                .Where(f => f.Right - f.Left > 0.01)];
        }

        return down > 0 ? new Band([], down)
            : new Band([.. free.Where(f => !cut || f.Right - f.Left >= MinimumWrapWidth).Select(f => (f.Left - column.Left, f.Right - f.Left))], cut ? Math.Max(below, 0.1) : double.PositiveInfinity);
    }

    /// <summary>
    /// Cuánto se aparta a la derecha una tabla que va al lado de lo que flota y cuánto baja si no cabe. Hasta Word 2010 no baja:
    /// se sale por la derecha.
    /// </summary>
    private (double Right, double Down) Beside(Table table, List<Obstacle> obstacles, Rect column, double top, double height)
    {
        var (widths, beyond) = GridOf(table, column.Width);
        var total = widths.Sum();
        var start = table.Alignment switch
        {
            ParagraphAlignment.Center => (column.Width - total) / 2,
            ParagraphAlignment.Right => column.Width - total,
            _ => Units.Dip(table.Indent) - beyond.Left,
        };
        for (var down = 0d; ;)
        {
            var band = FreeBand(obstacles, column, top + down, height);
            if (double.IsPositiveInfinity(band.Down))
            {
                return (0, down);
            }

            foreach (var (left, width) in band.Free)
            {
                if (start >= left - beyond.Left - 0.5 && start + total <= left + width + beyond.Right + 0.5)
                {
                    return (0, down);
                }

                if (total - beyond.Left - beyond.Right <= width + 0.5 || _document.Styles.TablesHangOutside)
                {
                    return (left - beyond.Left - start, down);
                }
            }

            down += band.Down;
        }
    }

    /// <summary>Una tabla que flota o los párrafos seguidos de un mismo marco: no ocupan sitio en el texto.</summary>
    /// <param name="Blocks">Bloques que lo forman.</param>
    /// <param name="Lines">Sus trozos, con la ruta de su bloque.</param>
    /// <param name="Size">Lo que mide.</param>
    /// <param name="Hang">Lo que lo dibujado se sale por la izquierda de su sitio, y lo que se deja fuera del margen si va a la derecha.</param>
    private sealed record Aside(int Blocks, List<(Chunk Chunk, int[] Path)> Lines, Size Size, FloatingPlacement Placement, (double Left, double Right) Hang)
    {
        /// <summary>Lo que los bordes sobresalen de su sitio.</summary>
        public Thickness Border { get; init; }
    }

    private Aside? AsideAt(int index, double width) => _document.Blocks[index] switch
    {
        Table { Floating: { } floating } table => TableAside(table, floating, index, width),
        Paragraph { Frame: { } frame } => FrameAside(_document.Blocks, index, frame, width),
        _ => null,
    };

    private Aside TableAside(Table table, FloatingPlacement floating, int index, double width)
    {
        var (widths, beyond) = GridOf(table, width);
        var chunks = LayoutBlock(table, width);
        return new Aside(1, [.. chunks.Select(c => (c, new[] { index }))], new Size(widths.Sum(), chunks.Sum(c => c.Height)), floating, (beyond.Left, beyond.Right));
    }

    private Aside FrameAside(ImmutableArray<Block> blocks, int index, ParagraphFrame frame, double width)
    {
        var count = 1;
        while (index + count < blocks.Length && blocks[index + count] is Paragraph { Frame: { } next } && next == frame)
        {
            count++;
        }

        static double Used(IEnumerable<Chunk> chunks) => chunks.SelectMany(c => c.Items).OfType<TextPrimitive>().Select(t => t.Line.WidthIncludingTrailingWhitespace).DefaultIfEmpty(0).Max();
        var inside = frame.Width is { } own ? Units.Dip(own)
            : Math.Min(Enumerable.Range(index, count).Max(b => Used(LayoutBlock((Paragraph)blocks[b] with { Alignment = ParagraphAlignment.Left }, width))) + 0.5, width);
        var lines = new List<(Chunk Chunk, int[] Path)>();
        for (var b = index; b < index + count; b++)
        {
            lines.AddRange(Spaced(blocks, b, LayoutBlock(blocks[b], Math.Max(inside, 1))).Select(c => (c, new[] { b })));
        }

        var height = lines.Sum(l => l.Chunk.Height);
        height = frame.Height is { } least ? frame.ExactHeight ? Units.Dip(least) : Math.Max(height, Units.Dip(least)) : height;

        // Los bordes van por fuera del marco y también apartan el texto.
        var drawn = lines.SelectMany(l => l.Chunk.Items).Where(i => i is LinePrimitive or FillPrimitive).Select(i => i.Bounds).ToList();
        var border = drawn.Count == 0 ? default : new Thickness(Math.Max(-drawn.Min(d => d.Left), 0), 0, Math.Max(drawn.Max(d => d.Right) - inside, 0), 0);
        static AnchorFrame From(FrameAnchor anchor, AnchorFrame text) => anchor switch { FrameAnchor.Page => AnchorFrame.Page, FrameAnchor.Margin => AnchorFrame.Margin, _ => text };
        var placement = new FloatingPlacement(
            From(frame.Horizontal, AnchorFrame.Column), frame.Alignment == PositionAlignment.None ? frame.X : null, frame.Alignment,
            From(frame.Vertical, AnchorFrame.Paragraph), frame.VerticalAlignment == PositionAlignment.None ? frame.Y : null, frame.VerticalAlignment,
            frame.Beside ? TextWrap.Square : TextWrap.TopAndBottom) { Distance = new WrapMargins(frame.HorizontalSpace, frame.VerticalSpace, frame.HorizontalSpace, frame.VerticalSpace) };
        return new Aside(count, lines, new Size(inside, height), placement, default) { Border = border };
    }

    /// <summary>Dónde se dibuja una tabla que flota o un marco.</summary>
    private static Point PlaceOf(Aside aside, Rect page, Rect content, Rect column, double top)
    {
        var at = Place(aside.Placement, aside.Size, page, content, column, top, top);
        return aside.Placement.OffsetX is null
            ? at.WithX(at.X + aside.Placement.AlignX switch { PositionAlignment.Center => aside.Hang.Left, PositionAlignment.End or PositionAlignment.Outside => aside.Hang.Left + aside.Hang.Right, _ => 0 })
            : at;
    }

    /// <summary>El hueco que aparta un trozo de <paramref name="aside"/> dibujado en <paramref name="at"/>.</summary>
    private static Obstacle ObstacleOf(Aside aside, Point at, double height, int block)
    {
        var box = new Rect(at.X - aside.Hang.Left, at.Y, aside.Size.Width, height).Inflate(aside.Border);
        return ObstacleOf(aside.Placement, box, (block, -1)) with { At = at };
    }

    /// <summary>Esquina de un objeto de un tamaño dado en su marco de referencia, por desplazamiento o alineación.</summary>
    /// <param name="column">Columna del texto; el margen de la página es <paramref name="content"/>.</param>
    /// <param name="paragraph">Borde de arriba del párrafo al que está anclado.</param>
    /// <param name="line">Borde de arriba de la línea en la que está su ancla.</param>
    private static Point Place(FloatingPlacement f, Size size, Rect page, Rect content, Rect column, double paragraph, double line)
    {
        var (origin, room) = FrameOf(f, page, content, column, paragraph, line);
        return new Point(
            f.OffsetX is { } x ? origin.X + Units.Dip(x) : Align(f.AlignX, origin.X, room.Width, size.Width),
            f.OffsetY is { } y ? origin.Y + Units.Dip(y) : Align(f.AlignY, origin.Y, room.Height, size.Height));
    }

    /// <summary>El marco desde el que se mide un objeto: su esquina y su tamaño.</summary>
    private static (Point Origin, Size Room) FrameOf(FloatingPlacement f, Rect page, Rect content, Rect column, double paragraph, double line)
    {
        var (left, width) = f.HorizontalFrame switch
        {
            AnchorFrame.Page => (page.X, page.Width),
            AnchorFrame.Margin => (content.X, content.Width),
            AnchorFrame.LeftMargin => (page.X, content.X - page.X),
            AnchorFrame.RightMargin => (content.Right, page.Right - content.Right),
            _ => (column.X, column.Width),
        };
        var (top, height) = f.VerticalFrame switch
        {
            AnchorFrame.Page => (page.Y, page.Height),
            AnchorFrame.Margin => (content.Y, content.Height),
            AnchorFrame.TopMargin => (page.Y, content.Y - page.Y),
            AnchorFrame.BottomMargin => (content.Bottom, page.Bottom - content.Bottom),
            AnchorFrame.Line => (line, 0d),
            _ => (paragraph, 0d),
        };
        return (new Point(left, top), new Size(width, height));
    }

    /// <summary>Lo que ocupa un objeto flotante en la página.</summary>
    private static Rect BoxOf(Floating floating, Rect page, Rect content, Rect column, double paragraph, double line)
    {
        var size = floating.Source switch
        {
            Image image => new Size(Units.Dip(image.Width), Units.Dip(image.Height)),
            PreservedInline { Shape: { } shape } => new Size(Units.Dip(shape.Width), Units.Dip(shape.Height)),
            PreservedInline { View: { } view } => new Size(Units.Dip(view.Width), Units.Dip(view.Height)),
            _ => default,
        };
        var f = floating.Placement;
        return new Rect(Place(f, size, page, content, f.HorizontalFrame == AnchorFrame.Character ? column.Translate(new Vector(floating.X, 0)) : column, paragraph, line), size);
    }

    /// <summary>Anchos de las columnas de una tabla y lo que se sale del margen por cada lado: hasta Word 2010, el aire de su primera celda.</summary>
    private (double[] Widths, Thickness Beyond) GridOf(Table table, double width)
    {
        var margins = table.Margins.Or(_document.Styles.StyleOf(table)?.Margins ?? default);
        var hangs = _document.Styles.TablesHangOutside && !_placed && _nesting == 0 && (table.Alignment != ParagraphAlignment.Center || table.Floating is not null) && table.Rows is [{ Cells: [_, ..] }, ..];
        var beyond = !hangs ? default : PaddingOf(table.Rows[0].Cells[0], margins) + new Thickness(table.CellSpacing is { } apart ? 2 * Units.Dip(apart) : 0, 0);
        return (ColumnsOf(table, width + beyond.Left + beyond.Right), beyond);
    }

    /// <summary>Aspecto del número de una lista: el de la marca de su párrafo, menos el subrayado, con lo que cambie su nivel.</summary>
    private static RunFormat LabelLook(ListLevel level, RunFormat mark) => mark with
    {
        Size = level.Look.Size ?? mark.Size,
        Color = level.Look.Color ?? mark.Color,
        Italic = level.Look.Italic || (mark.Italic && !level.Look.Off.HasFlag(RunToggles.Italic)),
        Bold = level.Bold || (mark.Bold && !level.Look.Off.HasFlag(RunToggles.Bold)),
        Underline = level.Look.Underline,
        AllCaps = level.Look.AllCaps || mark.AllCaps,
        Hidden = level.Look.Hidden,
        Off = level.Look.Off | (mark.Off & ~(level.Look.Italic ? RunToggles.Italic : 0) & ~(level.Bold ? RunToggles.Bold : 0)),
        Highlight = null,
    };

    private sealed partial class TextBuilder
    {
        /// <summary>Avalonia parte una palabra entre estos dos signos («a/b», «fin.(4)») y Word no.</summary>
        private static bool IsFalseBreak(char before, char after) => !char.IsWhiteSpace(after)
            && (before == '/' || (before is '.' or ',' or ':' or ';' or '!' or '?' or ')' or ']' or '}' or '%' && after is not '-' && after < '\u2000'));

        /// <summary>El texto tiene algún corte de esos, aparte de las barras.</summary>
        private static bool HasFalseBreak(string text)
        {
            for (var i = 1; i < text.Length; i++)
            {
                if (text[i] is '(' or '[' or '{' && IsFalseBreak(text[i - 1], text[i]))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>El texto tiene un guion delante de una cifra: Word corta ahí la línea y Avalonia no.</summary>
        private static bool HasDashedNumber(string text)
        {
            for (var i = text.IndexOf('-', StringComparison.Ordinal); i >= 0; i = text.IndexOf('-', i + 1))
            {
                if (i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>La línea con lo que cabe de la palabra siguiente hasta un guion que va delante de una cifra.</summary>
        private TextLine? Dashed(string text, int start, int next, double width, double left)
        {
            var dash = next;
            while (dash < text.Length && !char.IsWhiteSpace(text[dash]) && !(text[dash] == '-' && dash + 1 < text.Length && char.IsAsciiDigit(text[dash + 1])))
            {
                dash++;
            }

            if (next == start || dash >= text.Length || text[dash] != '-' || Layout(text[..(dash + 1)], start, width, left, ragged: true).TextLines is not [var line])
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
        /// Lo que miden los espacios de no separación con los que acaba una línea: en Word cuentan para centrarla o llevarla a la
        /// derecha, y Avalonia los deja fuera como a los demás.
        /// </summary>
        private static double FixedTail(TextLine line)
        {
            var (width, spaces) = (0d, true);
            foreach (var run in line.TextRuns.Reverse())
            {
                if (run is not ShapedTextRun shaped)
                {
                    break;
                }

                var text = run.Text.Span;
                for (var i = text.Length - 1; i >= 0; i--)
                {
                    if (text[i] is ' ' or '\n' && spaces)
                    {
                        continue;
                    }

                    if (text[i] != '\u00a0')
                    {
                        return width;
                    }

                    spaces = false;
                    var cluster = shaped.ShapedBuffer[0].GlyphCluster + i;
                    width += shaped.ShapedBuffer.FirstOrDefault(g => g.GlyphCluster == cluster).GlyphAdvance;
                }
            }

            return width;
        }

        /// <summary>Lo que flota, con el carácter del texto en el que está su ancla.</summary>
        private readonly List<(int Position, Floating Floating)> _floating = [];

        public void AppendFloating(Floating floating) => _floating.Add((_text.Length, floating));

        /// <summary>Lo que se ancla en una línea, con la distancia de su ancla al borde de la columna.</summary>
        private ImmutableArray<Floating> FloatingIn(TextLine line, int offset, double left, int start, int end) => _floating.Count == 0 ? []
            : [.. _floating.Where(f => f.Position >= start && (f.Position < end || (f.Position == end && end >= _text.Length)))
                .Select(f => f.Floating with { X = left + line.GetDistanceFromCharacterHit(new CharacterHit(f.Position - offset)) })];

        /// <summary>
        /// Maqueta línea a línea en los huecos que deja lo que flota: cada línea se reparte entre los que haya a su altura, de
        /// izquierda a derecha, y baja si en ninguno cabe una palabra.
        /// </summary>
        private void FlushAround(List<Chunk> chunks, string text, ImmutableArray<(int Position, int Length)> objects, Func<double, Band> free)
        {
            var (offset, first, hyphenated, sure) = (0, true, 0, false);
            var estimate = double.IsNaN(LineHeight()) ? Spread(Mark.Above + Mark.Below, Mark.Above + Mark.Below).Height : LineHeight();
            for (var guard = 0; guard < 100_000; guard++)
            {
                var band = free(estimate);
                var (from, begin) = (offset, chunks.Count);

                // Lo que flota no llega a esta línea: se corta donde en el original, como si no estuviera.
                var mark = first ? LabelAdvance(_left + _first) : 0;
                var own = _left + (first ? _first : 0) + mark;
                if (Breaks.Count > 0 && band.Free.Any(f => f.Left < own - mark + 0.5 && f.Left + f.Width > Math.Min(_left + _body, width) - 0.5) && AsWritten(text, offset, Math.Max(_left + _body - own, 1), own) is { } written)
                {
                    AddLine(chunks, written.Line, offset, own, objects, first ? own - mark : null, written.Length, written.Hyphen);
                    chunks[^1] = chunks[^1] with { IsAsWritten = true, Room = written.Room };
                    offset += written.Length;
                    first = false;
                    if (offset >= text.Length)
                    {
                        return;
                    }

                    continue;
                }

                var used = false;
                foreach (var (edge, room) in band.Free)
                {
                    // La sangría de la primera línea se cuenta desde lo que flota, si la empuja; la francesa, solo hasta Word 2010.
                    var pushed = edge > _left + 0.5 && !double.IsPositiveInfinity(band.Down);
                    var indent = !first || used ? 0 : _first;
                    var start = !pushed ? Math.Max(_left + indent, edge) : edge + Math.Max(indent, CountsSpaces ? -indent : 0);
                    var advance = !first || used ? 0 : LabelAdvance(pushed && !CountsSpaces ? start : _left + _first);
                    var left = start + advance;
                    var width = (double.IsPositiveInfinity(band.Down) ? _left + _body : Math.Min(_left + _body, edge + room)) - left;
                    if (width < Math.Min(MinimumWrapWidth, _body) - 0.01 && !double.IsPositiveInfinity(band.Down))
                    {
                        continue;
                    }

                    width = Math.Max(width, 1);
                    var lines = Layout(text, offset, width, left).TextLines;
                    var line = Refit(text, offset, lines[0], width, left) ?? lines[0];
                    var length = Tail(text, offset + line.Length) - offset;
                    if (!double.IsPositiveInfinity(band.Down) && offset + length < text.Length && length > 0
                        && !char.IsWhiteSpace(text[offset + length - 1]) && text.AsSpan(offset, length).IndexOfAny(' ', '-', '\t') < 0)
                    {
                        continue; // No cabe ni la primera palabra.
                    }

                    Primitive? hyphen = null;
                    if (lines.Count > 1 && line == lines[0] && Hyphenation is { } hyphenation
                        && (hyphenation.ConsecutiveLimit == 0 || hyphenated < hyphenation.ConsecutiveLimit)
                        && Divide(text, offset, line, width, left, hyphenation) is { } divided)
                    {
                        (line, length, hyphen) = divided;
                    }

                    hyphenated = hyphen is null ? 0 : hyphenated + 1;
                    AddLine(chunks, line, offset, left, objects, first && !used ? start : null, length, hyphen, hyphen is null ? width : null);
                    if (used)
                    {
                        var piece = chunks[^1];
                        chunks.RemoveAt(chunks.Count - 1);
                        chunks[^1] = Beside(chunks[^1], piece);
                    }

                    used = true;
                    offset += length;
                    if (offset >= text.Length || length == 0 || text[offset - 1] == '\n')
                    {
                        break;
                    }
                }

                if (!used)
                {
                    chunks.Add(new Chunk(band.Down, [], [])); // Baja la línea por debajo del objeto.
                    continue;
                }

                var height = chunks[^1].Height;
                if (!sure && height > estimate + 0.5 && !free(height).Free.AsSpan().SequenceEqual(band.Free.AsSpan()))
                {
                    // Es más alta de lo previsto y a esa altura queda otro hueco: se vuelve a repartir.
                    chunks.RemoveRange(begin, chunks.Count - begin);
                    (offset, estimate, sure) = (from, height, true);
                    continue;
                }

                (first, sure, estimate) = (false, false, height);
                if (offset >= text.Length || offset == from)
                {
                    return;
                }
            }
        }

        /// <summary>Final de la línea que acaba en <paramref name="end"/>: si solo quedan espacios, no abren otra.</summary>
        private static int Tail(string text, int end) => text.AsSpan(end).Trim(' ').IsEmpty ? text.Length : end;

        /// <summary>Une dos trozos de la misma línea por su línea base.</summary>
        private static Chunk Beside(Chunk chunk, Chunk piece)
        {
            static double? Baseline(Chunk chunk) => chunk.Items.OfType<TextPrimitive>().FirstOrDefault() is { } text ? text.Origin.Y + text.Line.Baseline : null;
            var shift = (Baseline(chunk) ?? 0) - (Baseline(piece) ?? Baseline(chunk) ?? 0);
            var (mine, other) = (new Vector(0, Math.Max(-shift, 0)), new Vector(0, Math.Max(shift, 0)));
            return piece with
            {
                Height = Math.Max(chunk.Height + mine.Y, piece.Height + other.Y),
                Hang = Math.Min(chunk.Hang, piece.Hang),
                Items = [.. chunk.Items.Select(i => i.Offset(mine)), .. piece.Items.Select(i => i.Offset(other))],
                Floating = chunk.Floating.AddRange(piece.Floating),
            };
        }
    }
}
