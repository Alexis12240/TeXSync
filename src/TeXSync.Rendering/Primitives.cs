using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using TeXSync.Model;
using Image = TeXSync.Model.Image;

namespace TeXSync.Rendering;

/// <summary>
/// Lo que se dibuja en una página, en DIP (1/96 in) desde su esquina superior izquierda. <see cref="Path"/> son
/// los pasos de <see cref="BlockPath"/> del párrafo o la tabla del que sale; una vez colocado en la página es
/// la ruta completa.
/// </summary>
internal abstract record Primitive
{
    public ImmutableArray<int> Path { get; init; } = [];

    public abstract Rect Bounds { get; }

    public abstract Primitive Offset(Vector by);

    public abstract void Draw(DrawingContext context);

    /// <summary>Colocación si es un objeto flotante: decide si va detrás o delante del texto y en qué orden.</summary>
    public virtual FloatingPlacement? Floating => null;

    /// <summary>Desplaza el elemento y antepone pasos a su ruta (al colocarlo dentro de su contenedor).</summary>
    public virtual Primitive Place(Vector by, ReadOnlySpan<int> prefix) => Offset(by) with { Path = [.. prefix, .. Path] };
}

/// <summary>
/// Una línea de texto ya maquetada. <see cref="Origin"/> es la esquina superior izquierda de la caja de la línea,
/// ya movida por la sangría (la alineación va dentro de la línea). <see cref="Indent"/> es lo que la sangría,
/// el número de lista o un objeto flotante la apartan del borde de la columna, y <see cref="BoxWidth"/> el
/// ancho de la columna o la celda: esa franja decide a qué línea se va con las flechas o con un clic.
/// </summary>
/// <remarks>
/// La línea se maqueta sobre el texto del párrafo con un carácter de relleno por cada imagen en línea, que en
/// el modelo no ocupa ninguno. <see cref="TextStart"/> es la posición de ese texto donde empieza su maquetación
/// y <see cref="Objects"/> las posiciones de los rellenos, ordenadas: con ellas se traducen las posiciones de
/// la línea a desplazamientos del párrafo y al revés.
/// </remarks>
internal sealed record TextPrimitive(TextLine Line, Point Origin, int TextStart, double BoxWidth, ImmutableArray<(int Position, int Length)> Objects) : Primitive
{
    /// <summary>Distancia del borde de la columna al comienzo de la caja de la línea.</summary>
    public double Indent { get; init; }

    /// <summary>Caracteres del final de la línea maquetada que no son del documento (el corte de una palabra dividida).</summary>
    public int Extra { get; init; }

    /// <summary>Los vínculos de la línea, en posiciones del texto maquetado, y a dónde llevan.</summary>
    public ImmutableArray<(int From, int To, string Target)> Links { get; init; } = [];

    /// <summary>En la primera línea de un título, su nivel y su texto: los marcadores del PDF exportado.</summary>
    public (int Level, string Title)? Heading { get; init; }

    /// <summary>Los marcadores de la línea, en posiciones del texto maquetado.</summary>
    public ImmutableArray<(int At, string Name)> Anchors { get; init; } = [];

    /// <summary>Lo que ocupa cada vínculo de la línea en la página (para el PDF exportado).</summary>
    public IEnumerable<(Rect Box, string Target)> LinkBoxes() =>
        Links.SelectMany(l => Line.GetTextBounds(l.From - TextStart, l.To - l.From)
            .Where(b => b.Rectangle.Width > 0)
            .Select(b => (new Rect(Origin.X + b.Rectangle.X, Origin.Y, b.Rectangle.Width, Line.Height), l.Target)));

    /// <summary>Dónde está cada marcador de la línea en la página: arriba de la línea, en su posición.</summary>
    public IEnumerable<(Point At, string Name)> AnchorPoints() =>
        Anchors.Select(a => (new Point(Origin.X + Line.GetDistanceFromCharacterHit(new CharacterHit(a.At - TextStart)), Origin.Y), a.Name));

    /// <summary>Franja de la línea a todo el ancho de su columna (con la sangría incluida).</summary>
    public Rect Box => new(Origin.X - Indent, Origin.Y, BoxWidth, Line.Height);

    public override Rect Bounds => new(Origin.X + Line.Start, Origin.Y, Line.WidthIncludingTrailingWhitespace, Line.Height);

    /// <summary>Primer desplazamiento del párrafo que cubre la línea.</summary>
    public int First => ToOffset(TextStart + Line.FirstTextSourceIndex);

    /// <summary>Desplazamiento tras el último carácter visible (sin el salto de línea final).</summary>
    public int Last => ToOffset(TextStart + Line.FirstTextSourceIndex + Line.Length - Line.NewLineLength - Extra);

    public override Primitive Offset(Vector by) => this with { Origin = Origin + by };

    public override void Draw(DrawingContext context)
    {
        // Los efectos de los WordArt, con la geometría de las mismas letras: debajo de la línea, salvo el bisel, que va encima.
        var special = Effects();
        foreach (var (run, properties, letters, at) in special.Where(e => e.Properties.Look.Effects is { Bevel: null }))
        {
            Layered(context, run, properties, letters, at, below: true);
        }

        Line.Draw(context, Origin);
        LetterMetrics.DrawScaled(context, Line, Origin);
        foreach (var (run, properties, letters, at) in special)
        {
            if (properties.Look.Effects is { Bevel: not null })
            {
                Layered(context, run, properties, letters, at, below: false);
            }
            else if (ShapeBrushes.Pen(properties.Look) is { } pen)
            {
                using (context.PushTransform(at))
                {
                    context.DrawGeometry(null, pen, letters);
                }
            }
        }
    }

    /// <param name="below">Solo lo que va debajo de las letras: ellas las dibuja la línea.</param>
    private static void Layered(DrawingContext context, ShapedTextRun run, EffectRunProperties properties, Geometry letters, Matrix at, bool below)
    {
        var pen = ShapeBrushes.Pen(properties.Look);
        void Letters(DrawingContext target)
        {
            if (below && target == context)
            {
                return;
            }

            using (target.PushTransform(at))
            {
                target.DrawGeometry(properties.ForegroundBrush, pen, letters);
            }
        }

        // La caja de los efectos llega de lo más alto de la fuente a la línea base, que es de donde sale el reflejo.
        var ink = letters.Bounds.TransformToAABB(at);
        var (above, under, _) = FontAscent.Of(run.GlyphRun.GlyphTypeface);
        var size = run.GlyphRun.FontRenderingEmSize;
        var baseline = at.M32 + run.GlyphRun.BaselineOrigin.Y;
        properties.Layers(run, under * size).Draw(context, new Rect(ink.X, baseline - (above * size), ink.Width, above * size), 0, pen?.Thickness ?? 0, Letters, _ => { }, _ => { });
    }

    /// <summary>
    /// Las letras de los tramos con efectos y dónde van: la geometría de los glifos va desde su origen de arriba, así que
    /// se bajan hasta la línea base de la línea.
    /// </summary>
    private List<(ShapedTextRun Run, EffectRunProperties Properties, Geometry Letters, Matrix At)> Effects()
    {
        var effects = new List<(ShapedTextRun, EffectRunProperties, Geometry, Matrix)>();
        var x = Origin.X + Line.Start;
        foreach (var run in Line.TextRuns)
        {
            if (run is ShapedTextRun { Properties: EffectRunProperties properties } shaped && shaped.GlyphRun.BuildGeometry() is { Bounds.Width: > 0 } letters)
            {
                effects.Add((shaped, properties, letters, Matrix.CreateTranslation(x, Origin.Y + Line.Baseline - shaped.GlyphRun.BaselineOrigin.Y)));
            }

            x += run is DrawableTextRun drawable ? drawable.Size.Width : 0;
        }

        return effects;
    }

    /// <summary>Las letras de la línea, una a una, para curvarlas.</summary>
    public List<WarpedText.Letters> Letters()
    {
        var letters = new List<WarpedText.Letters>();
        var x = Origin.X + Line.Start;
        foreach (var run in Line.TextRuns)
        {
            if (run is ShapedTextRun { GlyphRun: var glyphs, Properties: var properties })
            {
                var (fill, pen) = properties is EffectRunProperties { Look: var look }
                    ? (ShapeBrushes.Fill(look, _ => null), ShapeBrushes.Pen(look))
                    : (properties.ForegroundBrush, null);
                var at = x;
                foreach (var glyph in glyphs.GlyphInfos)
                {
                    var one = new GlyphRun(glyphs.GlyphTypeface, glyphs.FontRenderingEmSize, glyphs.Characters, [glyph], biDiLevel: glyphs.BiDiLevel);
                    if (one.BuildGeometry() is { Bounds.Width: > 0 } outline)
                    {
                        letters.Add(new WarpedText.Letters(outline, Matrix.CreateTranslation(at, Origin.Y + Line.Baseline - one.BaselineOrigin.Y), fill, pen));
                    }

                    at += glyph.GlyphAdvance;
                }
            }

            x += run is DrawableTextRun drawable ? drawable.Size.Width : 0;
        }

        return letters;
    }

    /// <summary>Desplazamiento del párrafo más cercano a una coordenada horizontal de la página.</summary>
    public int OffsetAt(double x)
    {
        var hit = Line.GetCharacterHitFromDistance(x - Origin.X);
        return Math.Clamp(ToOffset(TextStart + hit.FirstCharacterIndex + hit.TrailingLength), First, Last);
    }

    /// <summary>Coordenada horizontal de la página de un desplazamiento del párrafo.</summary>
    public double XOf(int offset) => Origin.X + Line.GetDistanceFromCharacterHit(new CharacterHit(ToSource(offset) - TextStart));

    /// <summary>Rectángulos que ocupa el texto entre dos desplazamientos del párrafo, dentro de esta línea.</summary>
    public IEnumerable<Rect> BoundsOf(int from, int to)
    {
        var lineStart = TextStart + Line.FirstTextSourceIndex;
        var (start, end) = (Math.Max(ToSource(from), lineStart), Math.Min(to == int.MaxValue ? to : ToSource(to), lineStart + Line.Length - Extra));
        if (end <= start)
        {
            // Línea vacía seleccionada entera: una marca estrecha para que se vea.
            return from <= First && to > Last ? [new Rect(Origin.X + Line.Start, Origin.Y, 4, Line.Height)] : [];
        }

        return Line.GetTextBounds(start - TextStart, end - start)
            .Select(b => new Rect(Origin.X + b.Rectangle.X, Origin.Y, b.Rectangle.Width, Line.Height));
    }

    /// <summary>
    /// Desplazamiento del párrafo de una posición del texto maquetado: cada relleno anterior vale los caracteres
    /// que su objeto ocupa en el modelo (ninguno una imagen, su texto un cuadro de texto).
    /// </summary>
    private int ToOffset(int source)
    {
        var offset = source;
        foreach (var (position, length) in Objects)
        {
            if (position >= source)
            {
                break;
            }

            offset += length - 1;
        }

        return offset;
    }

    /// <summary>
    /// Posición en el texto maquetado de un desplazamiento del párrafo: antes de las imágenes que haya en él y
    /// tras un cuadro de texto si cae dentro de su texto.
    /// </summary>
    private int ToSource(int offset)
    {
        var shift = 0;
        foreach (var (position, length) in Objects)
        {
            var start = position - shift;
            if (offset <= start)
            {
                break;
            }

            if (offset < start + length)
            {
                return position + 1;
            }

            shift += 1 - length;
        }

        return offset + shift;
    }
}

/// <summary>
/// Figura de un objeto de dibujo del documento, imagen o forma, colocada en la página: se selecciona, se mueve
/// y se redimensiona. Solo cuentan las de primer nivel de la página, no las formas de dentro de un grupo.
/// </summary>
internal interface IDrawn
{
    Rect Box { get; }

    /// <summary>Pasos de <see cref="BlockPath"/> del párrafo que lo contiene.</summary>
    ImmutableArray<int> Path { get; }

    /// <summary>Posición del objeto entre los elementos de su párrafo.</summary>
    int Inline { get; }

    /// <summary>Origen del marco desde el que se mide su posición, si flota.</summary>
    Point Frame { get; }

    FloatingPlacement? Floating { get; }
}

/// <summary>
/// Forma de dibujo ya maquetada (cuadro de texto, forma o grupo): su contorno relleno, lo de dentro (texto y
/// formas de un grupo) recortado a su caja y su borde. El editor no ve sus líneas, que no son párrafos del
/// documento con su ruta completa (entrando en la forma), así que se editan como los demás; la forma entera se
/// mueve, se redimensiona y cambia de ajuste y orden.
/// </summary>
internal sealed partial record ShapePrimitive(ImmutableArray<Primitive> Items, Rect Box) : Primitive, IDrawn
{
    public ShapeGeometry Geometry { get; init; }

    /// <summary>Curvas que siguen las letras del texto, o entre las que se estiran; vacío si va recto.</summary>
    public ImmutableArray<ShapePath> WarpCurves { get; init; } = [];

    /// <summary>Dónde empieza el texto en una curva más larga: 0 al principio, 0,5 centrado, 1 al final.</summary>
    public double Flow { get; init; }

    /// <summary>Contorno libre, en fracciones de la caja; vacío si es el de <see cref="Geometry"/>.</summary>
    public ImmutableArray<ShapePath> Paths { get; init; } = [];

    /// <summary>Giro alrededor del centro de la caja, en grados en el sentido del reloj.</summary>
    public double Angle { get; init; }

    public IBrush? Fill { get; init; }

    public IPen? Outline { get; init; }

    public bool HeadArrow { get; init; }

    public bool TailArrow { get; init; }

    public bool FlipHorizontal { get; init; }

    public bool FlipVertical { get; init; }

    /// <summary>El texto que no cabe sale de la caja, como en PowerPoint; en Word se corta.</summary>
    public bool Overflows { get; init; }

    /// <summary>Colocación si flota sobre la página.</summary>
    public FloatingPlacement? Placement { get; init; }

    /// <summary>Posición del objeto entre los elementos de su párrafo.</summary>
    public int Inline { get; init; }

    /// <summary>Origen del marco desde el que se mide su posición, si flota.</summary>
    public Point Frame { get; init; }

    public override FloatingPlacement? Floating => Placement;

    /// <summary>Lo que ocupa en la página, con su giro: lo que el texto rodea.</summary>
    public override Rect Bounds => Angle == 0 ? Box : Box.TransformToAABB(Turn(Angle));

    private Matrix Turn(double angle)
    {
        var center = Box.Center;
        return Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(center.X, center.Y);
    }

    /// <summary>Un punto de la página en las coordenadas de la forma sin girar.</summary>
    public Point Unturned(Point point) => Angle == 0 ? point : point.Transform(Turn(-Angle));

    /// <summary>
    /// La forma y las de su grupo sin girar: así se ve mientras se escribe en su texto, como en Word, y así el
    /// cursor y la selección caen sobre las letras.
    /// </summary>
    public ShapePrimitive Upright() => this with { Angle = 0, Items = [.. Items.Select(i => i is ShapePrimitive shape ? shape.Upright() : i)] };

    /// <summary>Un punto de la página en las coordenadas del texto que hay debajo, deshaciendo el giro de la forma y los de su grupo.</summary>
    public Point ToText(Point point)
    {
        var local = Unturned(point);
        return Items.OfType<ShapePrimitive>().LastOrDefault(s => s.Box.Contains(s.Unturned(local)) && s.Lines().Any())?.ToText(local) ?? local;
    }

    public override Primitive Offset(Vector by) => this with { Items = [.. Items.Select(i => i.Offset(by))], Box = Box.Translate(by), Frame = Frame + by };

    /// <summary>Lo de dentro (el texto, las formas del grupo) también recibe los pasos de su contenedor.</summary>
    public override Primitive Place(Vector by, ReadOnlySpan<int> prefix)
    {
        var items = ImmutableArray.CreateBuilder<Primitive>(Items.Length);
        foreach (var item in Items)
        {
            items.Add(item.Place(by, prefix));
        }

        return this with { Items = items.MoveToImmutable(), Box = Box.Translate(by), Frame = Frame + by, Path = [.. prefix, .. Path] };
    }

    /// <summary>Líneas de texto de la forma y de las de su grupo, para editarlas.</summary>
    public IEnumerable<TextPrimitive> Lines() =>
        Items.SelectMany(i => i switch
        {
            TextPrimitive line => [line],
            ShapePrimitive shape => shape.Lines(),
            _ => Enumerable.Empty<TextPrimitive>(),
        });

    public override void Draw(DrawingContext context)
    {
        using (context.PushTransform(Angle == 0 ? Matrix.Identity : Turn(Angle)))
        {
            DrawUpright(context);
        }
    }

    /// <summary>El texto y las formas de dentro, recortados a la caja si el documento es de Word.</summary>
    private void DrawItems(DrawingContext context)
    {
        if (WarpCurves.IsEmpty)
        {
            // El texto no sale de la caja, salvo el iluminado, la sombra y el reflejo de las letras, como en Word.
            var effects = Items.OfType<TextPrimitive>().Any(l => l.Line.TextRuns.Any(r => r is ShapedTextRun { Properties: EffectRunProperties { Look.Effects: not null } }));
            using (context.PushClip(Overflows ? Box.Inflate(100_000) : effects ? Box.Inflate(new Thickness(Box.Height / 4, Box.Height / 4, Box.Height / 4, Box.Height)) : Box))
            {
                foreach (var item in Items.Where(i => i is not ImagePrimitive))
                {
                    item.Draw(context);
                }
            }
        }
        else
        {
            foreach (var item in Items.Where(i => i is not (TextPrimitive or ImagePrimitive)))
            {
                item.Draw(context);
            }

            DrawWarped(context, [.. Items.OfType<TextPrimitive>()]);
        }
    }

    private StreamGeometry Trace(ShapePath path)
    {
        var geometry = new StreamGeometry();
        using var figure = geometry.Open();
        var open = false;
        var start = new PathStep(PathCommand.Move);
        foreach (var step in path.Steps)
        {
            if (step.Command == PathCommand.Close)
            {
                if (open)
                {
                    figure.EndFigure(isClosed: true);
                    open = false;
                }

                continue;
            }

            if (step.Command == PathCommand.Move)
            {
                if (open)
                {
                    figure.EndFigure(isClosed: false);
                    open = false;
                }

                start = step;
                continue;
            }

            if (!open)
            {
                figure.BeginFigure(At(start.X, start.Y), path.Filled);
                open = true;
            }

            if (step.Command == PathCommand.Curve)
            {
                figure.CubicBezierTo(At(step.X1, step.Y1), At(step.X2, step.Y2), At(step.X, step.Y));
            }
            else
            {
                figure.LineTo(At(step.X, step.Y));
            }
        }

        if (open)
        {
            figure.EndFigure(isClosed: false);
        }

        return geometry;
    }

    /// <summary>
    /// El texto curvado, con los efectos de sus letras. Debajo va el mismo texto sin curvar, tan transparente que no se ve,
    /// para que en el PDF se pueda buscar y copiar.
    /// </summary>
    private void DrawWarped(DrawingContext context, List<TextPrimitive> lines)
    {
        void Warped(DrawingContext target) => WarpedText.Draw(target, Box, WarpCurves, [.. lines.Select(l => (l.Origin.Y + l.Line.Baseline, l.Letters()))], Flow);
        var text = lines.Select(l => l.Bounds).Where(b => b.Width > 0).ToList();
        if (text.Count == 0)
        {
            return;
        }

        var ink = text.Aggregate((a, b) => a.Union(b));
        using (context.PushOpacity(1 / 255.0))
        using (context.PushTransform(Matrix.CreateTranslation(-ink.X, -ink.Y) * Matrix.CreateScale(Box.Width / ink.Width, Box.Height / Math.Max(ink.Height, 1)) * Matrix.CreateTranslation(Box.X, Box.Y)))
        {
            lines.ForEach(l => l.Line.Draw(context, l.Origin));
        }

        var run = lines.SelectMany(l => l.Line.TextRuns).OfType<ShapedTextRun>().FirstOrDefault(r => r.Properties is EffectRunProperties { Look.Effects: not null });
        if (run?.Properties is EffectRunProperties properties)
        {
            properties.Layers(run).Draw(context, Box, Angle, 0, Warped, _ => { }, _ => { });
            return;
        }

        Warped(context);
    }

    /// <summary>Punto de la caja a partir de fracciones de su ancho y alto, con los volteos aplicados.</summary>
    private Point At(double fx, double fy) =>
        new(Box.X + (Box.Width * (FlipHorizontal ? 1 - fx : fx)), Box.Y + (Box.Height * (FlipVertical ? 1 - fy : fy)));

    private Geometry Contour()
    {
        switch (Geometry)
        {
            case ShapeGeometry.Ellipse:
                return new EllipseGeometry(Box);
            case ShapeGeometry.RoundedRectangle:
                var radius = Math.Min(Box.Width, Box.Height) * Corner;
                return new RectangleGeometry(Box, radius, radius);
            case ShapeGeometry.Rectangle:
                return new RectangleGeometry(Box);
        }

        var points = ShapeOutlines.Corners(Geometry, Box.Width, Box.Height);
        var geometry = new StreamGeometry();
        using (var figure = geometry.Open())
        {
            figure.BeginFigure(At(points[0].X, points[0].Y), isFilled: true);
            foreach (var (x, y) in points.Skip(1))
            {
                figure.LineTo(At(x, y));
            }

            figure.EndFigure(isClosed: true);
        }

        return geometry;
    }
}

/// <summary>
/// Caja de una celda de tabla, sin dibujo: su ruta es la de la celda (<c>[..., tabla, fila, celda]</c>). Sirve para
/// resaltar las celdas seleccionadas.
/// </summary>
internal sealed record CellPrimitive(Rect Box) : Primitive
{
    /// <summary>Lo que su fila añade a la altura que pide: los márgenes de sus celdas y su borde.</summary>
    public double Air { get; init; }

    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
    }
}

/// <summary>Fondo de color (sombreado de una celda).</summary>
internal sealed record FillPrimitive(Rect Box, IBrush Brush) : Primitive
{
    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context) => context.FillRectangle(Brush, Box);
}

/// <summary>
/// Ecuación dibujada por <see cref="Formula"/>. <see cref="Box"/> es el hueco que ocupa en la línea; la fórmula
/// empieza en <see cref="Indent"/> dentro de él (las de bloque van centradas en todo el ancho). <see cref="Inline"/>
/// es su posición entre los elementos del párrafo, para editarla con doble clic.
/// </summary>
internal sealed record EquationPrimitive(Formula Formula, Rect Box, double FontSize, double Indent, double Top, int Inline) : Primitive
{
    /// <summary>Números al margen derecho, con la altura de su centro desde el borde superior de la fórmula.</summary>
    public ImmutableArray<(TextLayout Layout, double Center)> Numbers { get; init; } = [];

    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
        Formula.Draw(context, new Point(Box.X + Indent, Box.Y + Top), FontSize);
        foreach (var (layout, center) in Numbers)
        {
            layout.Draw(context, new Point(Box.Right - layout.WidthIncludingTrailingWhitespace, Box.Y + Top + center - (layout.Height / 2)));
        }
    }
}

/// <summary>Llamada a una nota dentro del texto: su número en superíndice.</summary>
internal sealed record NoteCallPrimitive(Rect Box, TextLayout Layout, Note Note) : Primitive
{
    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context) => Layout.Draw(context, Box.TopLeft);
}

/// <summary>
/// Texto de las notas de una página, bajo su raya de separación. Como el de una forma, el editor no ve sus líneas: no son
/// párrafos del cuerpo.
/// </summary>
/// <param name="Separated">Empieza con la raya.</param>
internal sealed record NotesPrimitive(ImmutableArray<Primitive> Items, Rect Box, bool Separated) : Primitive
{
    public override Rect Bounds => Box;

    /// <summary>De qué nota es cada tramo de <see cref="Items"/>: la nota, su primer elemento y cuántos son.</summary>
    public ImmutableArray<(Note Note, int Start, int Count)> Owners { get; init; } = [];

    /// <summary>Elementos del texto de una nota (por identidad) en esta página.</summary>
    public IEnumerable<Primitive> ItemsOf(Note note) =>
        Owners.Where(o => ReferenceEquals(o.Note, note)).SelectMany(o => Items.Skip(o.Start).Take(o.Count));

    public override Primitive Offset(Vector by) => this with { Items = [.. Items.Select(i => i.Offset(by))], Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
        if (Separated)
        {
            context.FillRectangle(Brushes.Black, new Rect(Box.X, Box.Y + 5, Math.Min(Box.Width, 2 * Units.DipPerInch), 0.7));
        }

        foreach (var item in Items)
        {
            item.Draw(context);
        }
    }
}

/// <summary>
/// Relleno del hueco de una tabulación (puntos, guiones o subrayado), con la letra del texto. <see cref="Box"/>
/// va del final del texto anterior al comienzo del siguiente y su borde inferior es la línea base.
/// </summary>
internal sealed record LeaderPrimitive(Rect Box, char Fill, Typeface Typeface, double FontSize, IBrush Brush) : Primitive
{
    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
        // Se deja un poco de aire a cada lado, como Word, y se recorta lo que sobra del último carácter.
        var air = FontSize * 0.15;
        var inner = new Rect(Box.X + air, Box.Y, Math.Max(Box.Width - (2 * air), 0), Box.Height + FontSize);
        var one = new TextLayout(Fill.ToString(), Typeface, FontSize, Brush).WidthIncludingTrailingWhitespace;
        if (inner.Width <= 0 || one <= 0)
        {
            return;
        }

        var count = (int)Math.Floor(inner.Width / one);
        using var layout = new TextLayout(new string(Fill, count), Typeface, FontSize, Brush);
        using (context.PushClip(inner))
        {
            layout.Draw(context, new Point(inner.Right - layout.WidthIncludingTrailingWhitespace, Box.Bottom - layout.Baseline));
        }
    }
}

/// <summary>Número o viñeta de un párrafo de lista, delante de su primera línea. No es texto editable.</summary>
internal sealed record LabelPrimitive(Rect Box, TextLayout Layout) : Primitive
{
    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context) => Layout.Draw(context, Box.TopLeft);
}

/// <summary>Final de una línea de varios trazos.</summary>
/// <param name="Turn">En una esquina, 1 si los trazos de fuera son los primeros y -1 si son los últimos; 0 si no es una esquina.</param>
/// <param name="Inside">Acaba en otro borde que la corta: no lo cruza.</param>
internal readonly record struct StripeEnd(int Turn, bool Inside);

/// <summary>Borde de tabla o celda.</summary>
internal sealed record LinePrimitive(Point From, Point To, Border Border) : Primitive
{
    /// <summary>Cómo empiezan sus trazos si tiene varios.</summary>
    public StripeEnd Start { get; init; }

    /// <summary>Cómo acaban.</summary>
    public StripeEnd End { get; init; }

    public override Rect Bounds => new Rect(From, To).Inflate(Units.FromPoints(Border.Thickness) / 2);

    public override Primitive Offset(Vector by) => this with { From = From + by, To = To + by };

    public override void Draw(DrawingContext context)
    {
        var width = Math.Max(Units.FromPoints(Border.WidthPoints), 0.75);
        var brush = Units.Brush(Border.Color) ?? Brushes.Black;
        var dash = Border.Style switch
        {
            BorderStyle.Dotted => DashStyle.Dot,
            BorderStyle.Dashed => DashStyle.Dash,
            BorderStyle.DotDash => new DashStyle([3, 1, 1, 1], 0),
            BorderStyle.DotDotDash => new DashStyle([3, 1, 1, 1, 1, 1], 0),
            _ => null,
        };
        var stripes = Border.Stripes;
        if (stripes.Length > 1)
        {
            var across = Math.Abs(To.Y - From.Y) < Math.Abs(To.X - From.X) ? new Vector(0, 1) : new Vector(1, 0);
            var at = -Units.FromPoints(Border.Thickness) / 2;
            for (var i = 0; i < stripes.Length; i++)
            {
                var size = Units.FromPoints(stripes[i]);
                if (i % 2 == 0)
                {
                    var pen = new Pen(brush, Math.Max(size, 0.75));
                    var middle = at + (size / 2);
                    var along = new Vector(across.Y, across.X);
                    context.DrawLine(pen, From + (across * middle) + (along * Shift(Start)), To + (across * middle) - (along * Shift(End)));

                    // El trazo llega hasta el borde exterior del que encuentra en la esquina.
                    double Shift(StripeEnd end) => end.Inside ? Units.FromPoints(Border.Thickness) / 2 : end.Turn == 0 ? 0 : (end.Turn * middle) - (size / 2);
                }

                at += size;
            }

            return;
        }

        context.DrawLine(new Pen(brush, width, dash), From, To);
    }
}

/// <summary>
/// Imagen en su tamaño y posición. <see cref="Bitmap"/> es <c>null</c> si Avalonia no sabe decodificarla
/// (SVG, dañada): se dibuja un marco en su lugar. <see cref="Inline"/> es su índice dentro del párrafo
/// y, si es flotante, <see cref="Frame"/> es el origen del marco desde el que se mide su posición.
/// </summary>
internal sealed record ImagePrimitive(Lazy<Bitmap?>? Picture, Rect Box, Image Source, int Inline, Point Frame = default) : Primitive, IDrawn
{
    /// <summary>Se lee la primera vez que se dibuja: al abrir un documento largo no se leen las de las páginas que no se ven.</summary>
    public Bitmap? Bitmap => Picture?.Value;

    private static readonly ImmutablePen Placeholder = new Pen(Brushes.Gray, 1, DashStyle.Dash).ToImmutable();

    public override FloatingPlacement? Floating => Source.Floating;

    public override Rect Bounds => Box;

    /// <summary>La forma que la dibuja si lleva giro, contorno, línea, efectos o correcciones de color.</summary>
    public ShapePrimitive? Framed { get; init; }

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by), Frame = Frame + by, Framed = (ShapePrimitive?)Framed?.Offset(by) };

    public override void Draw(DrawingContext context)
    {
        if (Framed is not null)
        {
            Framed.Draw(context);
            return;
        }

        if (Source.Border is { IsVisible: true } border)
        {
            var width = Units.FromPoints(border.Thickness);
            context.DrawRectangle(null, new Pen(Units.Brush(border.Color) ?? Brushes.Black, width), Box.Inflate(width / 2));
        }

        if (Bitmap is null)
        {
            context.DrawRectangle(Brushes.WhiteSmoke, Placeholder, Box);
            return;
        }

        if (Source.Crop is not { } crop)
        {
            DarkPaper.DrawPhoto(context, Bitmap, new Rect(Bitmap.Size), Box);
            return;
        }

        // El recorte elige la parte de la imagen original; un recorte negativo deja ese lado en blanco.
        var (w, h) = (Bitmap.Size.Width, Bitmap.Size.Height);
        var visible = new Rect(w * crop.Left, h * crop.Top, w * (1 - crop.Left - crop.Right), h * (1 - crop.Top - crop.Bottom));
        if (visible.Width <= 0 || visible.Height <= 0)
        {
            return;
        }

        var source = visible.Intersect(new Rect(Bitmap.Size));
        if (source.Width <= 0 || source.Height <= 0)
        {
            return;
        }

        var (sx, sy) = (Box.Width / visible.Width, Box.Height / visible.Height);
        var target = new Rect(
            Box.X + ((source.X - visible.X) * sx),
            Box.Y + ((source.Y - visible.Y) * sy),
            source.Width * sx,
            source.Height * sy);
        DarkPaper.DrawPhoto(context, Bitmap, source, target);
    }
}

/// <summary>
/// Copia que solo se ve de lo maquetado en otro sitio: las filas de encabezado de una tabla repetidas arriba de cada
/// página. No es texto ni celda, así que el cursor y los clics van siempre a las originales.
/// </summary>
internal sealed record RepeatedPrimitive(ImmutableArray<Primitive> Items) : Primitive
{
    public override Rect Bounds => Items.Select(i => i.Bounds).DefaultIfEmpty().Aggregate((a, b) => a.Union(b));

    public override Primitive Offset(Vector by) => this with { Items = [.. Items.Select(i => i.Offset(by))] };

    public override void Draw(DrawingContext context)
    {
        foreach (var item in Items)
        {
            item.Draw(context);
        }
    }
}

/// <summary>Propiedades de un tramo de texto que puede ir reducido por ser subíndice o superíndice.</summary>
internal class ScaledRunProperties(
    Typeface typeface, double size, TextDecorationCollection? decorations, IBrush? foreground, IBrush? background, BaselineAlignment baseline, double fullSize, FontFeatureCollection features)
    : GenericTextRunProperties(typeface, size, decorations, foreground, background, baseline, fontFeatures: features)
{
    /// <summary>Tamaño de la letra sin reducir: el que cuenta para el alto de la línea.</summary>
    public double FullSize { get; } = fullSize;

    /// <summary>Espaciado, ancho y altura de sus letras.</summary>
    public LetterMetrics Letters { get; init; } = LetterMetrics.None;

    /// <summary>Lo que sube de la línea base sin contar el superíndice, que no hace más alta la línea.</summary>
    public double Lift { get; init; }

    /// <summary>Fuente de símbolos que pide el texto: se dibuja con otra que los tenga, pero la línea mide lo que esta.</summary>
    public string? Symbols { get; init; }

    /// <summary>Con qué se pintan las letras que cambian de ancho, que se dibujan aparte de su línea.</summary>
    public IBrush? Ink { get; init; }

    /// <summary>Con las letras aparte, la línea no tiene color y sus rayas llevan el suyo. Se hacen al dibujar, en su hilo.</summary>
    public override TextDecorationCollection? TextDecorations =>
        base.TextDecorations is { } decorations && Letters.Scale != 1 && Ink is { } ink ? TextRules.Inked(decorations, ink) : base.TextDecorations;
}

/// <summary>
/// Propiedades de un tramo de texto con contorno o efectos en las letras (WordArt), que son los de una forma.
/// </summary>
internal sealed class EffectRunProperties(
    Typeface typeface, double size, TextDecorationCollection? decorations, IBrush? foreground, IBrush? background, BaselineAlignment baseline,
    Shape look, double fullSize, FontFeatureCollection features)
    : ScaledRunProperties(typeface, size, decorations, foreground, background, baseline, fullSize, features)
{
    private readonly Dictionary<ShapedTextRun, EffectLayers> _layers = [];

    public Shape Look { get; } = look;

    /// <summary>Los efectos de un tramo, que se calculan una vez.</summary>
    /// <param name="hanging">Lo que sus letras bajan de la caja.</param>
    public EffectLayers Layers(ShapedTextRun run, double hanging = 0) =>
        _layers.TryGetValue(run, out var layers) ? layers : _layers[run] = new EffectLayers(Look.Effects ?? new ShapeEffects(), hanging);
}
