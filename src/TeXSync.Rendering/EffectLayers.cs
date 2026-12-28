using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Sombra, reflejo, iluminado, bordes suaves y bisel de una forma. Se calculan sobre un dibujo de la forma la primera vez que
/// se pinta y se guardan como imágenes, que no dependen de dónde esté en la página.
/// </summary>
/// <param name="hanging">Lo que las letras bajan de la caja, que en ellas acaba en la línea base; 0 en las formas.</param>
internal sealed class EffectLayers(ShapeEffects effects, double hanging = 0)
{
    /// <summary>Puntos por DIP con los que se calculan, si la forma no es muy grande.</summary>
    private const double Detail = 2;

    /// <summary>Puntos de imagen a partir de los que se baja el detalle.</summary>
    private const double Largest = 1_500_000;

    private readonly List<(Bitmap Image, Rect Area)> _below = [];
    private (Bitmap Image, Rect Area)? _body;
    private (Bitmap Image, Rect Area)? _above;
    private (Size Size, double Angle)? _drawn;

    /// <summary>Pinta la forma con sus efectos.</summary>
    /// <param name="line">Grosor de su línea, que sale de la caja.</param>
    /// <param name="body">Pinta el relleno y la línea.</param>
    /// <param name="mirrored">Pinta lo de dentro, que también se refleja; <c>null</c> si la forma es solo su texto.</param>
    /// <param name="content">Pinta lo de dentro.</param>
    public void Draw(DrawingContext context, Rect box, double angle, double line, Action<DrawingContext> body, Action<DrawingContext>? mirrored, Action<DrawingContext> content)
    {
        if (box.Width <= 0 || box.Height <= 0)
        {
            body(context);
            content(context);
            return;
        }

        if (_drawn != (box.Size, angle))
        {
            _drawn = (box.Size, angle);
            Compute(box, angle, line, mirrored is null ? content : body, mirrored);
        }

        var origin = box.TopLeft - default(Point);
        void Show((Bitmap Image, Rect Area) layer) => context.DrawImage(layer.Image, new Rect(layer.Image.Size), layer.Area.Translate(origin));
        _below.ForEach(Show);
        if (_body is { } soft)
        {
            Show(soft);
        }
        else
        {
            body(context);
        }

        if (_above is { } above)
        {
            Show(above);
        }

        content(context);
    }

    private void Compute(Rect box, double angle, double line, Action<DrawingContext> shape, Action<DrawingContext>? inside)
    {
        _below.Clear();
        (_body, _above) = (null, null);
        var reach = Units.FromPoints(Math.Max(effects.Glow?.Radius ?? 0, Math.Max(effects.Shadow?.Blur ?? 0, effects.Reflection?.Blur ?? 0))) + line + hanging + 2;
        var area = new Rect(box.Size).Inflate(reach);
        var scale = Math.Min(Detail, Math.Sqrt(Largest / (area.Width * area.Height)));
        RenderTargetBitmap Paint(params Action<DrawingContext>?[] parts)
        {
            var target = new RenderTargetBitmap(new PixelSize(Math.Max((int)Math.Ceiling(area.Width * scale), 1), Math.Max((int)Math.Ceiling(area.Height * scale), 1)));
            using (var context = target.CreateDrawingContext())
            using (context.PushTextOptions(Pictures.SmoothText))
            using (context.PushTransform(Matrix.CreateTranslation(-box.X - area.X, -box.Y - area.Y) * Matrix.CreateScale(scale, scale)))
            {
                foreach (var part in parts)
                {
                    part?.Invoke(context);
                }
            }

            return target;
        }

        double Pixels(double points) => Units.FromPoints(points) * scale;
        using var painted = Paint(shape);

        // La imagen mide un número entero de puntos: su área se ajusta para no estirarla.
        Rect Of(Rect wanted) => new(wanted.X, wanted.Y, painted.PixelSize.Width / scale, painted.PixelSize.Height / scale);
        if (effects is { Shadow: { } only, SoftEdge: <= 0, Reflection: null, Glow: null, InnerShadow: null, Bevel: null })
        {
            _below.Add(Shadowed(painted, only, box.Size, area, scale, angle)); // La sombra sola, lo más corriente: no hace falta pasar por los puntos uno a uno.
            return;
        }

        var drawn = FilterImage.From(painted);
        if (effects.SoftEdge > 0)
        {
            var edge = Pixels(effects.SoftEdge);
            var shrunk = Threshold(Distances(drawn, inside: true), drawn, edge * 0.72);
            var fade = SvgFilter.Blur(shrunk, edge / 3, edge / 3);
            drawn = SvgFilter.Composite(drawn, fade, "in");
            _body = (drawn.ToBitmap(), Of(area));
        }

        if (effects.Reflection is { } reflection)
        {
            var whole = drawn;
            if (inside is not null && effects.SoftEdge <= 0)
            {
                using var filled = Paint(shape, inside);
                whole = FilterImage.From(filled);
            }

            _below.Add((Reflected(whole, reflection, box.Size, area, scale), ReflectedArea(reflection, box.Size, area, angle)));
        }

        if (effects.Shadow is { } shadow)
        {
            _below.Add(Shadowed(_body?.Image ?? painted, shadow, box.Size, area, scale, angle));
        }

        if (effects.Glow is { } glow)
        {
            var radius = Pixels(glow.Radius);
            var wide = Threshold(Distances(drawn, inside: false), drawn, -radius / 2);
            _below.Add((Tinted(SvgFilter.Blur(wide, radius / 6, radius / 6), glow.Color, glow.Opacity).ToBitmap(), Of(area)));
        }

        if (effects.InnerShadow is null && effects.Bevel is null)
        {
            return;
        }

        var over = drawn.Blank();
        if (effects.Bevel is { } bevel)
        {
            over = Lit(drawn, bevel, Pixels(bevel.Width));
        }

        if (effects.InnerShadow is { } inner)
        {
            var (dx, dy) = Fall(inner, angle);

            // Lo que la forma, corrida al revés de hacia donde cae la sombra, deja sin cubrir de sí misma.
            var moved = SvgFilter.Offset(SvgFilter.Blur(drawn, Pixels(inner.Blur) / 3, Pixels(inner.Blur) / 3), (int)Math.Round(-dx * scale), (int)Math.Round(-dy * scale));
            var cast = drawn.Blank();
            SvgFilter.Points(moved, i => cast.Data[i + 3] = 1 - moved.Data[i + 3]);
            over = SvgFilter.Composite(Tinted(SvgFilter.Composite(cast, drawn, "in"), inner.Color, inner.Opacity), over, "over");
        }

        _above = (over.ToBitmap(), Of(area));
    }

    /// <summary>Lo que se aparta una sombra, en DIP y en las coordenadas de la forma sin girar.</summary>
    private static (double X, double Y) Fall(ShapeShadow shadow, double angle)
    {
        var direction = (shadow.Direction - (shadow.Turns ? 0 : angle)) * Math.PI / 180;
        var distance = Units.FromPoints(shadow.Distance);
        return (distance * Math.Cos(direction), distance * Math.Sin(direction));
    }

    private static (Bitmap Image, Rect Area) Shadowed(Bitmap drawn, ShapeShadow shadow, Size size, Rect area, double scale, double angle)
    {
        var sigma = Units.FromPoints(shadow.Blur) * scale / 3;
        var (width, height) = (drawn.PixelSize.Width / scale, drawn.PixelSize.Height / scale);
        var (dx, dy) = Fall(shadow, angle);
        if (shadow is { ScaleX: 1, ScaleY: 1, SkewX: 0, SkewY: 0 })
        {
            return (Blurred(drawn, sigma, shadow), new Rect(area.X + dx, area.Y + dy, width, height));
        }

        // Deformada alrededor de su ancla y desenfocada después, para que el borde quede igual de blando por todos lados.
        var anchor = new Point(size.Width * shadow.AnchorX, size.Height * shadow.AnchorY);
        var shape = Matrix.CreateTranslation(-anchor.X, -anchor.Y)
            * new Matrix(shadow.ScaleX, Math.Tan(shadow.SkewY * Math.PI / 180) * shadow.ScaleX, Math.Tan(shadow.SkewX * Math.PI / 180) * shadow.ScaleY, shadow.ScaleY, 0, 0)
            * Matrix.CreateTranslation(anchor.X + dx, anchor.Y + dy);
        var target = new Rect(size).TransformToAABB(shape).Inflate(Units.FromPoints(shadow.Blur) + 2);
        using var flat = Blurred(drawn, 0, shadow);
        using var surface = new RenderTargetBitmap(new PixelSize(Math.Max((int)Math.Ceiling(target.Width * scale), 1), Math.Max((int)Math.Ceiling(target.Height * scale), 1)));
        using (var context = surface.CreateDrawingContext())
        using (context.PushTransform(shape * Matrix.CreateTranslation(-target.X, -target.Y) * Matrix.CreateScale(scale, scale)))
        {
            context.DrawImage(flat, new Rect(flat.Size), new Rect(area.X, area.Y, width, height));
        }

        return (Blurred(surface, sigma, null), new Rect(target.X, target.Y, surface.PixelSize.Width / scale, surface.PixelSize.Height / scale));
    }

    /// <summary>Un dibujo desenfocado con <paramref name="sigma"/> puntos de desviación y, si se da una sombra, solo su silueta y con el color de ella.</summary>
    private static Bitmap Blurred(Bitmap image, double sigma, ShapeShadow? shadow)
    {
        var size = image.PixelSize;
        using var source = new SKBitmap(new SKImageInfo(size.Width, size.Height, image.Format == PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888, SKAlphaType.Premul));
        image.CopyPixels(new PixelRect(size), source.GetPixels(), source.ByteCount, source.RowBytes);
        using var result = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        result.Erase(SKColors.Transparent);
        using (var canvas = new SKCanvas(result))
        using (var blur = sigma > 0 ? SKImageFilter.CreateBlur((float)sigma, (float)sigma) : null)
        using (var tint = shadow is null ? null : SKColorFilter.CreateBlendMode(Ink(shadow), SKBlendMode.SrcIn))
        using (var paint = new SKPaint { ImageFilter = blur, ColorFilter = tint, BlendMode = SKBlendMode.Src })
        {
            canvas.DrawBitmap(source, 0, 0, paint);
        }

        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, result.GetPixels(), size, new Vector(96, 96), result.RowBytes);

        static SKColor Ink(ShapeShadow shadow)
        {
            var color = Units.Brush(shadow.Color) is ISolidColorBrush { Color: var c } ? c : Colors.Black;
            return new SKColor(color.R, color.G, color.B, (byte)Math.Round(Math.Clamp(shadow.Opacity, 0, 1) * 255));
        }
    }

    /// <summary>La forma volcada hacia abajo, que se desvanece al alejarse de ella.</summary>
    private static Bitmap Reflected(FilterImage drawn, ShapeReflection reflection, Size size, Rect area, double scale)
    {
        var result = drawn.Blank();
        var tall = Math.Max(size.Height * scale, 1);
        var bottom = (size.Height - area.Y) * scale;
        SvgFilter.Lines(drawn.Height, drawn.Width, y =>
        {
            // La fila y de la forma, contada desde su borde de abajo.
            var from = (bottom - y - 0.5) / tall;
            var t = Math.Clamp((from - reflection.Start) / Math.Max(reflection.End - reflection.Start, 1e-6), 0, 1);
            var alpha = (float)(from > reflection.End ? 0 : reflection.StartOpacity + ((reflection.EndOpacity - reflection.StartOpacity) * t));
            var (source, target) = (y * drawn.Width * 4, (drawn.Height - 1 - y) * drawn.Width * 4);
            for (var i = 0; i < drawn.Width * 4; i++)
            {
                result.Data[target + i] = drawn.Data[source + i] * alpha;
            }
        });

        var sigma = Units.FromPoints(reflection.Blur) * scale / 3;
        return SvgFilter.Blur(result, sigma, sigma).ToBitmap();
    }

    private static Rect ReflectedArea(ShapeReflection reflection, Size size, Rect area, double angle)
    {
        var direction = (reflection.Direction - angle) * Math.PI / 180;
        var distance = Units.FromPoints(reflection.Distance);
        var tall = area.Height * Math.Abs(reflection.ScaleY);
        var top = size.Height - ((area.Bottom - size.Height) * Math.Abs(reflection.ScaleY));
        return new Rect(area.X + (distance * Math.Cos(direction)), top + (distance * Math.Sin(direction)), area.Width, tall);
    }

    /// <summary>La silueta de una imagen de un solo color.</summary>
    private static FilterImage Tinted(FilterImage image, string rgb, double opacity)
    {
        var color = Units.Brush(rgb) is ISolidColorBrush { Color: var c } ? c : Colors.Black;
        var result = image.Blank();
        SvgFilter.Points(image, i =>
        {
            var alpha = image.Data[i + 3] * (float)opacity;
            (result.Data[i], result.Data[i + 1], result.Data[i + 2], result.Data[i + 3]) = (color.R / 255f * alpha, color.G / 255f * alpha, color.B / 255f * alpha, alpha);
        });
        return result;
    }

    /// <summary>La silueta de los puntos que distan del borde más de <paramref name="limit"/> (hacia fuera, si es negativo).</summary>
    private static FilterImage Threshold(float[] distances, FilterImage like, double limit)
    {
        var result = like.Blank();
        SvgFilter.Points(like, i =>
        {
            var distance = distances[i / 4];
            result.Data[i + 3] = (float)Math.Clamp(limit >= 0 ? distance - limit + 0.5 : -limit - distance + 0.5, 0, 1);
        });
        return result;
    }

    /// <summary>
    /// Distancia de cada punto de dentro al borde de la silueta o, con <paramref name="inside"/> falso, de cada punto de
    /// fuera a ella (transformada de distancia de Felzenszwalb y Huttenlocher, por columnas y luego por filas).
    /// </summary>
    private static float[] Distances(FilterImage image, bool inside)
    {
        var (width, height) = (image.Width, image.Height);
        var field = new float[width * height];
        for (var i = 0; i < field.Length; i++)
        {
            var solid = image.Data[(i * 4) + 3] >= 0.5f;
            field[i] = solid == inside ? 1e12f : 0;
        }

        SvgFilter.Lines(width, height, x => Parabolas(field, x, width, height, inside));
        SvgFilter.Lines(height, width, y => Parabolas(field, y * width, 1, width, inside));
        for (var i = 0; i < field.Length; i++)
        {
            field[i] = MathF.Sqrt(field[i]);
        }

        return field;
    }

    private static void Parabolas(float[] field, int start, int step, int count, bool bounded)
    {
        // Lo de fuera de la imagen también es borde para los puntos de dentro.
        var values = new double[count];
        for (var i = 0; i < count; i++)
        {
            values[i] = field[start + (i * step)];
            if (bounded)
            {
                var side = Math.Min(i + 1d, count - i);
                values[i] = Math.Min(values[i], side * side);
            }
        }

        var centers = new int[count];
        var limits = new double[count + 1];
        var last = 0;
        (limits[0], limits[1]) = (double.NegativeInfinity, double.PositiveInfinity);
        double Cross(int a, int b) => (values[a] + ((double)a * a) - values[b] - ((double)b * b)) / (2.0 * (a - b));
        for (var i = 1; i < count; i++)
        {
            var at = Cross(i, centers[last]);
            while (at <= limits[last])
            {
                last--;
                at = Cross(i, centers[last]);
            }

            centers[++last] = i;
            (limits[last], limits[last + 1]) = (at, double.PositiveInfinity);
        }

        for (int i = 0, k = 0; i < count; i++)
        {
            while (limits[k + 1] < i)
            {
                k++;
            }

            var away = i - centers[k];
            field[start + (i * step)] = (float)(((double)away * away) + values[centers[k]]);
        }
    }

    // ---- Bisel

    /// <summary>
    /// Las luces y sombras de un bisel sobre la forma. La claridad de cada punto sale de lo inclinado que esté el borde ahí y
    /// de hacia dónde mira, con los valores medidos en Office con su luz de tres puntos.
    /// </summary>
    private static FilterImage Lit(FilterImage drawn, ShapeBevel bevel, double width)
    {
        var distances = Distances(drawn, inside: true);
        var result = drawn.Blank();
        var light = bevel.Light * Math.PI / 180;
        var (cos, sin) = (Math.Cos(light), Math.Sin(light));
        SvgFilter.Lines(drawn.Height, drawn.Width, y =>
        {
            for (var x = 0; x < drawn.Width; x++)
            {
                var at = (y * drawn.Width) + x;
                var alpha = drawn.Data[(at * 4) + 3];
                if (alpha <= 0)
                {
                    continue;
                }

                // El claro que gana la cara de delante.
                var tone = 0.04;
                var t = distances[at] / Math.Max(width, 1e-6);
                if (t < 1)
                {
                    float At(int dx, int dy) => distances[(Math.Clamp(y + dy, 0, drawn.Height - 1) * drawn.Width) + Math.Clamp(x + dx, 0, drawn.Width - 1)];
                    // Hacia fuera de la forma y girado a la luz: arriba es de donde viene.
                    var (gx, gy) = (At(-2, 0) - At(2, 0), At(0, -2) - At(0, 2));
                    var length = Math.Max(Math.Sqrt((gx * gx) + (gy * gy)), 1e-6);
                    var (ox, oy) = (((gx * cos) + (gy * sin)) / length, ((gy * cos) - (gx * sin)) / length);
                    var slope = Slope(bevel.Profile, t);
                    if (slope < 0)
                    {
                        (ox, oy, slope) = (-ox, -oy, -slope);
                    }

                    var bump = Math.Sin(Math.PI * slope);
                    var vertical = oy < 0 ? (0.35 + (0.25 * bevel.Gloss * 2)) * bump * bump : -0.4 * slope;
                    var sideways = (ox < 0 ? -0.3 : -0.6) * slope;
                    tone += (vertical * oy * oy) + (sideways * ox * ox);
                }

                // Lo claro suma luz; lo oscuro la quita.
                var veil = (float)Math.Clamp(tone > 0 ? tone * 0.45 : -tone, 0, 1) * alpha;
                var level = tone > 0 ? veil : 0;
                (result.Data[at * 4], result.Data[(at * 4) + 1], result.Data[(at * 4) + 2], result.Data[(at * 4) + 3]) = (level, level, level, veil);
            }
        });

        return result;
    }

    /// <summary>Inclinación del perfil a una fracción <paramref name="t"/> de su ancho desde el borde: positiva si sube hacia dentro.</summary>
    private static double Slope(BevelProfile profile, double t) => profile switch
    {
        BevelProfile.Angle => 0.85,
        BevelProfile.Slope => (1 - t) * (1 - t),
        BevelProfile.Convex => t < 0.8 ? 0.3 + (0.8 * t) : 0,
        BevelProfile.Cool => t < 0.5 ? 1 - (t / 0.5) : 0,
        BevelProfile.Relaxed => t < 0.35 ? 0.9 - t : t < 0.85 ? -0.7 : 0,
        BevelProfile.Soft => -Math.Min(1, 1.2 * (1 - t)),
        BevelProfile.Cross => t is > 0.25 and < 0.5 ? -0.5 : 0,
        BevelProfile.Divot => t < 0.3 ? 0.8 : t < 0.6 ? -0.8 : 0,
        BevelProfile.Riblet => t < 0.25 ? 0.8 : t is > 0.5 and < 0.75 ? -0.5 : 0,
        BevelProfile.Hard => t < 0.3 ? 0.9 : 0,
        BevelProfile.Deco => t < 0.3 ? 0.8 : t is > 0.5 and < 0.8 ? 0.6 : 0,
        _ => 1 - t,
    };
}
