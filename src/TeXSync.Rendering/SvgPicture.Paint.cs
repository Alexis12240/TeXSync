using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering;

/// <summary>Con qué se pinta: rellenos, trazos, degradados, tramas, marcas, recortes, máscaras y texto.</summary>
internal sealed partial class SvgPicture
{
    private static readonly RelativePoint Origin = new(0, 0, RelativeUnit.Absolute);

    private void Paint(Geometry geometry, SvgStyle style)
    {
        if (!style.Visible)
        {
            return;
        }

        var box = geometry.Bounds;
        var fill = Brush(style.Fill, style.FillOpacity, box, style);
        var pen = Pen(style, box);
        if (style.StrokeFirst && pen is not null)
        {
            _context.DrawGeometry(null, pen, geometry);
            pen = null;
        }

        if (fill is not null || pen is not null)
        {
            _context.DrawGeometry(fill, pen, geometry);
        }
    }

    private Pen? Pen(SvgStyle style, Rect box)
    {
        if (style.StrokeWidth <= 0 || Brush(style.Stroke, style.StrokeOpacity, box, style) is not { } brush)
        {
            return null;
        }

        // Los guiones de Avalonia van en grosores de la pluma.
        var dashes = style.Dashes.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries)
            .Select(d => SvgText.Length(d, style.FontSize, Math.Sqrt(((_viewport.Width * _viewport.Width) + (_viewport.Height * _viewport.Height)) / 2)) ?? 0).ToList();
        dashes = dashes.Count % 2 == 1 ? [.. dashes, .. dashes] : dashes;
        var dashed = dashes.Count > 0 && dashes.All(d => d >= 0) && dashes.Sum() > 0;
        return new Pen(brush, style.StrokeWidth, dashed ? new DashStyle(dashes.Select(d => d / style.StrokeWidth), style.DashOffset / style.StrokeWidth) : null, style.Cap, style.Join, style.Miter);
    }

    /// <summary>El pincel de un <c>fill</c> o <c>stroke</c>; <c>null</c> si no pinta.</summary>
    /// <param name="box">Caja de lo que se pinta, para los degradados y tramas que se miden con ella.</param>
    private IBrush? Brush(string value, double opacity, Rect box, SvgStyle style)
    {
        if (value.StartsWith("url(", StringComparison.Ordinal))
        {
            var target = Target(value);
            if (target is not null)
            {
                return target.Name.LocalName switch
                {
                    "linearGradient" or "radialGradient" => Gradient(target, opacity, box, style),
                    "pattern" => Pattern(target, opacity, box),
                    _ => null,
                };
            }

            value = value[(value.IndexOf(')', StringComparison.Ordinal) + 1)..].Trim();
        }

        var color = value switch
        {
            "" or "none" => null,
            "currentColor" or "currentcolor" => style.Color,
            "context-fill" or "context-stroke" => style.Color,
            _ => SvgText.Color(value),
        };
        return color is { A: > 0 } paint ? new SolidColorBrush(paint, opacity) : null;
    }

    /// <summary>Un degradado o trama y los que le prestan lo que no dice (<c>href</c>), sin repetir.</summary>
    private List<XElement> Chain(XElement element)
    {
        List<XElement> chain = [element];
        while (Target(Link(chain[^1])) is { } next && !chain.Contains(next))
        {
            chain.Add(next);
        }

        return chain;
    }

    private static string? Inherited(List<XElement> chain, string name) => chain.Select(e => (string?)e.Attribute(name)).FirstOrDefault(v => v is not null);

    private IBrush? Gradient(XElement element, double opacity, Rect box, SvgStyle style)
    {
        var chain = Chain(element);
        var user = Inherited(chain, "gradientUnits") == "userSpaceOnUse";
        if (!user && (box.Width <= 0 || box.Height <= 0))
        {
            return null;
        }

        var stops = new GradientStops();
        var last = 0.0;
        foreach (var stop in chain.Select(e => e.Elements().Where(s => s.Name.LocalName == "stop").ToList()).FirstOrDefault(s => s.Count > 0) ?? [])
        {
            static double Part(string? text, double missing) => text is null ? missing : Math.Clamp(SvgText.Number(text, missing) / (text.EndsWith('%') ? 100 : 1), 0, 1);
            last = Math.Max(last, Part(Own(stop, "offset"), 0));
            var name = Own(stop, "stop-color") ?? "black";
            var color = (name == "currentColor" ? style.Color : SvgText.Color(name)) ?? Colors.Black;
            stops.Add(new Avalonia.Media.GradientStop(Color.FromArgb((byte)Math.Round(color.A * Part(Own(stop, "stop-opacity"), 1)), color.R, color.G, color.B), last));
        }

        if (stops.Count < 2)
        {
            return stops.Count == 0 ? null : new SolidColorBrush(stops[0].Color, opacity);
        }

        var (w, h) = user ? (_viewport.Width, _viewport.Height) : (1, 1);
        double At(string name, double whole, double missing) => SvgText.Length(Inherited(chain, name), style.FontSize, whole) ?? missing;

        // Las coordenadas son las del degradado; su transformación las lleva a la figura.
        var matrix = SvgText.Transform(Inherited(chain, "gradientTransform"));
        matrix = user ? matrix : matrix * Matrix.CreateScale(box.Width, box.Height) * Matrix.CreateTranslation(box.X, box.Y);
        var spread = Inherited(chain, "spreadMethod") switch { "reflect" => GradientSpreadMethod.Reflect, "repeat" => GradientSpreadMethod.Repeat, _ => GradientSpreadMethod.Pad };
        GradientBrush brush;
        if (element.Name.LocalName == "linearGradient")
        {
            var (start, end) = (new Point(At("x1", w, 0), At("y1", h, 0)), new Point(At("x2", w, w), At("y2", h, 0)));
            if (start == end)
            {
                return new SolidColorBrush(stops[^1].Color, opacity);
            }

            brush = new LinearGradientBrush { StartPoint = new RelativePoint(start, RelativeUnit.Absolute), EndPoint = new RelativePoint(end, RelativeUnit.Absolute) };
        }
        else
        {
            var radius = At("r", Math.Sqrt(((w * w) + (h * h)) / 2), Math.Sqrt(((w * w) + (h * h)) / 2) / 2);
            if (radius <= 0)
            {
                return new SolidColorBrush(stops[^1].Color, opacity);
            }

            var center = new Point(At("cx", w, w / 2), At("cy", h, h / 2));
            var focus = new Point(At("fx", w, center.X), At("fy", h, center.Y));
            var away = focus - center;
            var distance = Math.Sqrt((away.X * away.X) + (away.Y * away.Y));
            focus = distance > radius * 0.99 ? center + (away * (radius * 0.99 / distance)) : focus; // Fuera del círculo se lleva a su borde.
            brush = new RadialGradientBrush
            {
                Center = new RelativePoint(center, RelativeUnit.Absolute),
                GradientOrigin = new RelativePoint(focus, RelativeUnit.Absolute),
                RadiusX = new RelativeScalar(radius, RelativeUnit.Absolute),
                RadiusY = new RelativeScalar(radius, RelativeUnit.Absolute),
            };
        }

        (brush.GradientStops, brush.SpreadMethod, brush.Opacity) = (stops, spread, opacity);
        (brush.TransformOrigin, brush.Transform) = (Origin, new MatrixTransform(matrix));
        return brush;
    }

    /// <summary>Una trama: su baldosa dibujada una vez a la resolución de la imagen, y repetida.</summary>
    private ImageBrush? Pattern(XElement element, double opacity, Rect box)
    {
        var chain = Chain(element);
        var user = Inherited(chain, "patternUnits") == "userSpaceOnUse";
        double At(string name, double whole) => SvgText.Length(Inherited(chain, name), 16, whole) ?? 0;
        var (w, h) = user ? (_viewport.Width, _viewport.Height) : (1, 1);
        var tile = new Rect(At("x", w), At("y", h), Math.Max(At("width", w), 0), Math.Max(At("height", h), 0));
        tile = user ? tile : new Rect(box.X + (tile.X * box.Width), box.Y + (tile.Y * box.Height), tile.Width * box.Width, tile.Height * box.Height);
        var content = chain.FirstOrDefault(e => e.Elements().Any(IsDrawn));
        if (tile.Width <= 0 || tile.Height <= 0 || content is null || !_active.Add(element))
        {
            return null;
        }

        var place = SvgText.Transform(Inherited(chain, "patternTransform"));
        var total = place * _matrix;
        var scale = new Vector(Math.Sqrt((total.M11 * total.M11) + (total.M12 * total.M12)), Math.Sqrt((total.M21 * total.M21) + (total.M22 * total.M22)));
        var pixels = new PixelSize((int)Math.Clamp(Math.Ceiling(tile.Width * scale.X), 1, Pictures.Side), (int)Math.Clamp(Math.Ceiling(tile.Height * scale.Y), 1, Pictures.Side));
        _tiles += (long)pixels.Width * pixels.Height;
        if (_tiles > MaxTiles)
        {
            _active.Remove(element);
            return null;
        }

        var bitmap = new RenderTargetBitmap(pixels);
        _owned.Add(bitmap);
        var view = chain.Select(ViewBox).FirstOrDefault(v => v is not null);
        var inside = view is { } v ? Fit(v, new Rect(tile.Size), Inherited(chain, "preserveAspectRatio"))
            : Inherited(chain, "patternContentUnits") == "objectBoundingBox" ? Matrix.CreateScale(box.Width, box.Height) * Matrix.CreateTranslation(box.X - tile.X, box.Y - tile.Y)
            : Matrix.CreateTranslation(-tile.X, -tile.Y);
        Onto(bitmap, inside * Matrix.CreateScale(pixels.Width / tile.Width, pixels.Height / tile.Height), () => Children(content, StyleOf(content)));
        _active.Remove(element);
        return new ImageBrush(bitmap)
        {
            Stretch = Stretch.Fill,
            TileMode = TileMode.Tile,
            DestinationRect = new RelativeRect(new Rect(tile.Size), RelativeUnit.Absolute),
            Opacity = opacity,
            TransformOrigin = Origin,
            Transform = new MatrixTransform(Matrix.CreateTranslation(tile.X, tile.Y) * place),
        };
    }

    /// <summary>El aspecto de una definición, que hereda de donde está escrita y no de donde se usa.</summary>
    private SvgStyle StyleOf(XElement element) =>
        element.AncestorsAndSelf().Reverse().Aggregate(new SvgStyle(), (style, e) => _cascade.Compute(style, e, _viewport));

    private void Markers(XElement element, SvgStyle style, List<SvgPath.Vertex> vertices)
    {
        if (!style.Visible || element.Name.LocalName is "rect" or "circle" or "ellipse" || vertices.Count == 0)
        {
            return;
        }

        var ends = new[] { Target(style.MarkerStart), Target(style.MarkerMid), Target(style.MarkerEnd) };
        for (var i = 0; i < vertices.Count; i++)
        {
            if (i == 0 && ends[0] is { } first)
            {
                Marker(first, style, vertices[i], start: true);
            }

            if (i > 0 && i < vertices.Count - 1 && ends[1] is { } middle)
            {
                Marker(middle, style, vertices[i], start: false);
            }

            if (i == vertices.Count - 1 && ends[2] is { } last)
            {
                Marker(last, style, vertices[i], start: false);
            }
        }
    }

    private void Marker(XElement marker, SvgStyle line, SvgPath.Vertex vertex, bool start)
    {
        if (marker.Name.LocalName != "marker" || !_active.Add(marker))
        {
            return;
        }

        double At(string name, double missing) => SvgText.Length((string?)marker.Attribute(name), line.FontSize, 0) ?? missing;
        var orient = (string?)marker.Attribute("orient") ?? "0";
        static Vector Unit(Vector v) => v == default ? v : v / v.Length;
        var direction = Unit(vertex.In) + Unit(vertex.Out);
        var angle = orient.StartsWith("auto", StringComparison.Ordinal)
            ? Math.Atan2(direction.Y, direction.X) + (start && orient == "auto-start-reverse" ? Math.PI : 0)
            : SvgText.Number(orient, 0) * Math.PI / 180;
        var scale = (string?)marker.Attribute("markerUnits") == "userSpaceOnUse" ? 1 : line.StrokeWidth;
        var box = new Rect(0, 0, At("markerWidth", 3), At("markerHeight", 3));
        if (box.Width > 0 && box.Height > 0 && scale > 0)
        {
            var view = ViewBox(marker);
            var inside = view is { } v ? Fit(v, box, (string?)marker.Attribute("preserveAspectRatio")) : Matrix.Identity;
            var anchor = new Point(At("refX", 0), At("refY", 0)).Transform(inside);
            var place = Matrix.CreateTranslation(-anchor.X, -anchor.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateRotation(angle) * Matrix.CreateTranslation(vertex.Point.X, vertex.Point.Y);
            var style = StyleOf(marker);
            Within(place, () => Clipped(Own(marker, "overflow") is "visible" or "auto" ? null : new RectangleGeometry(box), () => Within(inside, () => Children(marker, style))));
        }

        _active.Remove(marker);
    }

    // ---- Recortes y máscaras

    /// <summary>El recorte de un elemento en sus coordenadas; <c>null</c> si no tiene.</summary>
    private Geometry? Clip(XElement element, SvgStyle style)
    {
        if (Target(Own(element, "clip-path")) is not { Name.LocalName: "clipPath" } clip || TooDeep || !_active.Add(clip))
        {
            return null;
        }

        _depth++;

        Geometry? result = null;
        foreach (var child in clip.Elements().Where(e => IsDrawn(e) && Own(e, "display") != "none"))
        {
            if (Outline(child, StyleOf(child)) is { } part)
            {
                result = result is null ? part : new CombinedGeometry(GeometryCombineMode.Union, result, part);
            }
        }

        var matrix = SvgText.Transform(Own(clip, "transform"));
        if ((string?)clip.Attribute("clipPathUnits") == "objectBoundingBox")
        {
            var box = Extent(element, style) ?? default;
            matrix *= Matrix.CreateScale(box.Width, box.Height) * Matrix.CreateTranslation(box.X, box.Y);
        }

        result = result is null ? new RectangleGeometry(default) : Moved(result, matrix);
        result = Clip(clip, style) is { } own ? new CombinedGeometry(GeometryCombineMode.Intersect, result, own) : result;
        _active.Remove(clip);
        _depth--;
        return result;
    }

    /// <summary>El contorno de un hijo de un recorte, con su transformación y su propio recorte.</summary>
    private Geometry? Outline(XElement element, SvgStyle style)
    {
        var geometry = element.Name.LocalName switch
        {
            "text" => TextOutline(element, style),
            "use" when Target(Link(element)) is { } target && target.Name.LocalName != "use" && Outline(target, _cascade.Compute(style, target, _viewport)) is { } used =>
                Moved(used, Matrix.CreateTranslation(Measure(element, "x", style, _viewport.Width), Measure(element, "y", style, _viewport.Height))),
            _ => Shape(element, style, clip: true).Geometry,
        };
        if (geometry is not null && Clip(element, style) is { } clip)
        {
            geometry = new CombinedGeometry(GeometryCombineMode.Intersect, geometry, clip);
        }

        return geometry is null ? null : Moved(geometry, SvgText.Transform(Own(element, "transform")));
    }

    private static Geometry Moved(Geometry geometry, Matrix matrix)
    {
        if (matrix.IsIdentity)
        {
            return geometry;
        }

        if (geometry.Transform is null)
        {
            geometry.Transform = new MatrixTransform(matrix);
            return geometry;
        }

        return new GeometryGroup { FillRule = FillRule.NonZero, Transform = new MatrixTransform(matrix), Children = [geometry] };
    }

    /// <summary>
    /// Una máscara como imagen del lienzo entero, opaca donde es blanca; <c>null</c> si se contiene a sí misma. Se hace
    /// una vez por coordenadas: la reutilizan las figuras que la comparten.
    /// </summary>
    private Bitmap? Mask(XElement mask, XElement element, SvgStyle style)
    {
        var units = Matrix.Identity;
        if ((string?)mask.Attribute("maskContentUnits") == "objectBoundingBox")
        {
            var box = Extent(element, style) ?? default;
            units = Matrix.CreateScale(box.Width, box.Height) * Matrix.CreateTranslation(box.X, box.Y);
        }

        var key = (mask, _matrix, units);
        if (_masks.TryGetValue(key, out var made))
        {
            return made;
        }

        if (!_active.Add(mask))
        {
            return null;
        }

        using var canvas = Canvas(() => Within(units, () => Children(mask, StyleOf(mask))));
        _active.Remove(mask);
        var stride = _pixels.Width * 4;
        var pixels = new byte[stride * _pixels.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            canvas.CopyPixels(new PixelRect(_pixels), handle.AddrOfPinnedObject(), pixels.Length, stride);
            var byAlpha = Own(mask, "mask-type") == "alpha";
            var (blue, red) = canvas.Format == PixelFormat.Rgba8888 ? (16, 0) : (0, 16);
            var words = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            for (var i = 0; i < words.Length; i++)
            {
                // Cada píxel pasa a gris con su luminancia (o su opacidad), en sus cuatro canales.
                var pixel = words[i];
                var alpha = pixel >> 24;
                var light = byAlpha ? alpha
                    : Math.Min(((((pixel >> red) & 0xFF) * 54) + (((pixel >> 8) & 0xFF) * 183) + (((pixel >> blue) & 0xFF) * 19) + 128) >> 8, alpha);
                words[i] = light * 0x01010101u;
            }

            var bitmap = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(), _pixels, new Vector(96, 96), stride);
            _owned.Add(bitmap);
            _masks[key] = bitmap;
            return bitmap;
        }
        finally
        {
            handle.Free();
        }
    }

    // ---- Texto

    /// <summary>Un trozo de texto con un solo aspecto y, si la tiene, su posición propia; en un <c>textPath</c>, el trazo que sigue.</summary>
    private sealed record Piece(string Text, SvgStyle Style, double? X, double? Y, double Dx, double Dy, double Rise, TextLine? Line = null);

    /// <summary>El trazo de un <c>textPath</c> (ya con la transformación de su figura), su largo y dónde empieza el texto.</summary>
    private sealed record TextLine(Geometry Geometry, Matrix Transform, double Length, double Start)
    {
        public (Point At, double Angle)? Locate(double distance)
        {
            if (distance < 0 || distance > Length || !Geometry.TryGetPointAndTangentAtDistance(distance, out var point, out var tangent))
            {
                return null;
            }

            var direction = Transform.Transform(tangent) - Transform.Transform(default);
            return (Transform.Transform(point), Math.Atan2(direction.Y, direction.X));
        }
    }

    /// <summary>Dónde va un trozo: su esquina en <c>At</c>, dentro del marco <c>Frame</c> (girado si sigue un trazo).</summary>
    private readonly record struct Glyph(Piece Piece, FormattedText Layout, Point At, Matrix Frame);

    private void Text(XElement element, SvgStyle style)
    {
        foreach (var placed in Arrange(element, style))
        {
            if (!placed.Piece.Style.Visible)
            {
                continue;
            }

            if (placed.Frame.IsIdentity)
            {
                Draw(placed);
            }
            else
            {
                Within(placed.Frame, () => Draw(placed));
            }
        }
    }

    private void Draw(Glyph placed)
    {
        var (piece, layout, at) = (placed.Piece, placed.Layout, placed.At);
        // Solo el texto con borde va como contorno: los emoji y algunas fuentes de reserva no lo tienen.
        var space = new Rect(at, new Size(layout.Width, layout.Height));
        if (Pen(piece.Style, space) is not null && layout.BuildGeometry(at) is { } outline && outline.Bounds is { Width: > 0, Height: > 0 })
        {
            Paint(outline, piece.Style);
        }
        else if (Brush(piece.Style.Fill, piece.Style.FillOpacity, space, piece.Style) is { } brush)
        {
            layout.SetForegroundBrush(brush);
            _context.DrawText(layout, at);
        }

        var thick = piece.Style.FontSize / 16;
        var below = at.Y + layout.Baseline;
        foreach (var y in new[] { piece.Style.Underline ? below + (thick * 2) : (double?)null, piece.Style.StrikeThrough ? below - (piece.Style.FontSize * 0.3) : null })
        {
            if (y is { } line && layout.WidthIncludingTrailingWhitespace > 0)
            {
                Paint(new RectangleGeometry(new Rect(at.X, line, layout.WidthIncludingTrailingWhitespace, thick)), piece.Style);
            }
        }
    }

    private GeometryGroup? TextOutline(XElement element, SvgStyle style)
    {
        var group = new GeometryGroup { FillRule = FillRule.NonZero };
        foreach (var placed in Arrange(element, style))
        {
            if (placed.Layout.BuildGeometry(placed.At) is { } outline)
            {
                if (!placed.Frame.IsIdentity)
                {
                    outline.Transform = new MatrixTransform(placed.Frame);
                }

                group.Children.Add(outline);
            }
        }

        return group.Children.Count == 0 ? null : group;
    }

    /// <summary>Coloca los trozos de un <c>&lt;text&gt;</c>: cada posición propia empieza un tramo, que se alinea entero.</summary>
    private List<Glyph> Arrange(XElement element, SvgStyle style)
    {
        var pieces = new List<Piece>();
        Collect(element, style, 0, pieces, null);
        var result = new List<Glyph>();
        var (x, y) = (0.0, 0.0);
        for (var i = 0; i < pieces.Count;)
        {
            // Un tramo acaba donde empieza una posición propia o donde se entra o se sale de un trazo.
            var line = pieces[i].Line;
            var last = i + 1;
            while (last < pieces.Count && pieces[last].Line == line && (line is not null || (pieces[last].X is null && pieces[last].Y is null)))
            {
                last++;
            }

            var layouts = pieces[i..last].ConvertAll(Layout);
            var width = layouts.Zip(pieces[i..last], (l, p) => l.WidthIncludingTrailingWhitespace + p.Dx + p.Style.LetterSpacing).Sum();
            var shift = pieces[i].Style.Anchor switch { "middle" => width / 2, "end" => width, _ => 0 };
            if (line is not null)
            {
                (x, y) = Along(line, pieces, layouts, i, line.Start - shift, result) ?? (x, y);
                i = last;
                continue;
            }

            (x, y) = (pieces[i].X ?? x, pieces[i].Y ?? y);
            x -= shift;
            for (var j = i; j < last; j++)
            {
                var (piece, layout) = (pieces[j], layouts[j - i]);
                (x, y) = (x + piece.Dx, y + piece.Dy);
                result.Add(new Glyph(piece, layout, new Point(x, y + Drop(piece, layout) - piece.Rise - layout.Baseline), Matrix.Identity));
                x += layout.WidthIncludingTrailingWhitespace + piece.Style.LetterSpacing;
            }

            i = last;
        }

        return result;
    }

    /// <summary>
    /// Pone las letras de un tramo sobre su trazo: el centro de cada una va en su punto del trazo, girada como él.
    /// Las que caen fuera no se dibujan. Devuelve dónde sigue el texto: al final del trazo.
    /// </summary>
    private static (double X, double Y)? Along(TextLine line, List<Piece> pieces, List<FormattedText> layouts, int first, double distance, List<Glyph> result)
    {
        var across = 0.0;
        for (var j = 0; j < layouts.Count; j++)
        {
            var (piece, layout) = (pieces[first + j], layouts[j]);
            (distance, across) = (distance + piece.Dx, across + piece.Dy);
            var advance = layout.WidthIncludingTrailingWhitespace;
            if (line.Locate(distance + (advance / 2)) is var (at, angle))
            {
                var frame = Matrix.CreateRotation(angle) * Matrix.CreateTranslation(at.X, at.Y);
                result.Add(new Glyph(piece, layout, new Point(-advance / 2, across + Drop(piece, layout) - piece.Rise - layout.Baseline), frame));
            }

            distance += advance + piece.Style.LetterSpacing;
        }

        // Lo que sigue al trazo empieza donde él acaba, como en los navegadores.
        return line.Locate(line.Length) is var (end, _) ? (end.X, end.Y) : null;
    }

    private static double Drop(Piece piece, FormattedText layout)
    {
        var size = piece.Style.FontSize;
        return piece.Style.Baseline switch
        {
            "middle" => size * 0.26,
            "central" => size * 0.35,
            "hanging" => size * 0.73,
            "text-before-edge" or "before-edge" or "text-top" or "top" => layout.Baseline,
            "text-after-edge" or "after-edge" or "ideographic" or "text-bottom" or "bottom" => -size * 0.21,
            _ => 0,
        };
    }

    /// <summary>
    /// El trazo de un <c>textPath</c>: la figura a la que apunta o su propio atributo <c>path</c>. Si no tiene ninguno,
    /// su texto no se dibuja, como en los navegadores.
    /// </summary>
    private TextLine? Line(XElement textPath, SvgStyle style)
    {
        var (geometry, transform, target) = ((Geometry?)null, Matrix.Identity, (XElement?)null);
        if ((string?)textPath.Attribute("path") is { Length: > 0 } data)
        {
            geometry = SvgPath.Parse(data, false).Geometry;
        }
        else if (Target(Link(textPath)) is { } shape && shape != textPath)
        {
            (geometry, transform, target) = (Shape(shape, _cascade.Compute(style, shape, _viewport)).Geometry, SvgText.Transform(Own(shape, "transform")), shape);
        }

        if (geometry is null || geometry.ContourLength is not (> 0 and var length) || double.IsInfinity(length))
        {
            return null;
        }

        // startOffset cuenta en las unidades de pathLength si la figura lo da; un porcentaje, sobre el largo real.
        var offset = (string?)textPath.Attribute("startOffset");
        var start = SvgText.Length(offset, style.FontSize, length) ?? 0;
        if (offset?.TrimEnd().EndsWith('%') != true && SvgText.Length((string?)target?.Attribute("pathLength"), style.FontSize, 0) is > 0 and var declared)
        {
            start *= length / declared;
        }

        return new TextLine(geometry, transform, length, start);
    }

    private void Collect(XElement element, SvgStyle style, double rise, List<Piece> pieces, TextLine? line)
    {
        if (TooDeep)
        {
            return;
        }

        _depth++;
        List<double> Positions(string name, double whole) =>
            [.. ((string?)element.Attribute(name) ?? string.Empty).Split([' ', ',', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(v => SvgText.Length(v, style.FontSize, whole) ?? 0)];
        var (xs, ys, dxs, dys) = (Positions("x", _viewport.Width), Positions("y", _viewport.Height), Positions("dx", _viewport.Width), Positions("dy", _viewport.Height));
        rise += Own(element, "baseline-shift") switch
        {
            null or "baseline" => 0,
            "super" => style.FontSize * 0.4,
            "sub" => -style.FontSize * 0.2,
            var value => SvgText.Length(value, style.FontSize, style.FontSize) ?? 0,
        };

        // Letra a letra solo si cada una lleva su posición o hay espacio añadido entre ellas.
        var single = line is not null || xs.Count > 1 || ys.Count > 1 || dxs.Count > 1 || dys.Count > 1 || style.LetterSpacing != 0;
        var index = 0;
        foreach (var node in element.Nodes())
        {
            if (node is XText raw)
            {
                var text = style.KeepSpaces ? raw.Value.ReplaceLineEndings(" ").Replace('\t', ' ') : Collapse(raw.Value, pieces);
                foreach (var part in single ? Letters(text) : text.Length > 0 ? [text] : [])
                {
                    static double? At(List<double> values, int index) => index < values.Count ? values[index] : null;
                    pieces.Add(new Piece(part, style, At(xs, index), At(ys, index), At(dxs, index) ?? 0, At(dys, index) ?? 0, rise, line));
                    index++;
                }
            }
            else if (node is XElement { Name.LocalName: "tspan" or "a" or "textPath" } inner && Own(inner, "display") != "none" && pieces.Count < MaxElements)
            {
                var before = pieces.Count;
                var inside = _cascade.Compute(style, inner, _viewport);
                if (inner.Name.LocalName == "textPath")
                {
                    if (line is not null || Line(inner, inside) is not { } path)
                    {
                        continue;
                    }

                    Collect(inner, inside, rise, pieces, path);
                    continue;
                }

                Collect(inner, inside, rise, pieces, line);
                if (index == 0 && pieces.Count > before)
                {
                    // La posición del padre vale para su primera letra, aunque esté en un hijo.
                    pieces[before] = pieces[before] with
                    {
                        X = pieces[before].X ?? (xs.Count > 0 ? xs[0] : null),
                        Y = pieces[before].Y ?? (ys.Count > 0 ? ys[0] : null),
                    };
                    index++;
                }
            }
        }

        _depth--;
        if (element.Name.LocalName == "text" && !style.KeepSpaces && pieces.Count > 0)
        {
            pieces[^1] = pieces[^1] with { Text = pieces[^1].Text.TrimEnd(' ') };
        }
    }

    private static IEnumerable<string> Letters(string text)
    {
        for (var letters = StringInfo.GetTextElementEnumerator(text); letters.MoveNext();)
        {
            yield return letters.GetTextElement();
        }
    }

    /// <summary>Junta los espacios y saltos de línea seguidos, también con los del trozo anterior, y quita los del principio.</summary>
    private static string Collapse(string text, List<Piece> before)
    {
        var result = new StringBuilder(text.Length);
        var space = before.Count == 0 || before[^1].Text.EndsWith(' ');
        foreach (var c in text)
        {
            var blank = c is ' ' or '\t' or '\n' or '\r';
            if (!blank || !space)
            {
                result.Append(blank ? ' ' : c);
            }

            space = blank;
        }

        return result.ToString();
    }

    private static FormattedText Layout(Piece piece)
    {
        var style = piece.Style;
        var families = style.Family.Split(',').Select(f => f.Trim().Trim('"', '\'').Replace("#", string.Empty, StringComparison.Ordinal)).Where(f => f.Length > 0).Select(f => f.ToLowerInvariant() switch
        {
            "sans-serif" or "system-ui" or "ui-sans-serif" or "-apple-system" => "Arial",
            "serif" or "ui-serif" => "Times New Roman",
            "monospace" or "ui-monospace" => "Courier New",
            _ => f,
        });
        var names = string.Join(", ", families);
        return new FormattedText(piece.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(names.Length == 0 ? FontFamily.Default : OfficeFonts.Family(names.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)), style.Slant, style.Weight), Math.Clamp(style.FontSize, 0.01, 10_000), Brushes.Black);
    }
}
