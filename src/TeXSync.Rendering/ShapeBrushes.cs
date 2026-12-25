using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using TeXSync.Model;
using GradientStop = TeXSync.Model.GradientStop;

namespace TeXSync.Rendering;

/// <summary>
/// Pinceles y plumas de las formas: colores, degradados, tramas, imágenes y rayas, como los dibuja Office. Ninguno se puede
/// cambiar después: así los dibuja cualquier hilo, y no solo el que maquetó la página.
/// </summary>
internal static class ShapeBrushes
{
    /// <summary>Puntos por lado con los que se dibuja un degradado que avanza en rectángulos.</summary>
    private const int Steps = 256;

    /// <summary>Lado de una trama en la página: ocho puntos de 0,75 pt.</summary>
    private const double PatternSize = 8;

    /// <summary>El relleno de una forma, referido a su caja (<see cref="OnBox"/>); <c>null</c> si no tiene.</summary>
    /// <param name="picture">Imagen de un recurso del documento.</param>
    public static IBrush? Fill(Shape shape, Func<string, Bitmap?> picture)
    {
        var (width, height) = (Math.Max(Units.Dip(shape.Width), 1), Math.Max(Units.Dip(shape.Height), 1));
        if (shape.FillPicture is { } resource && picture(resource) is { } bitmap)
        {
            return Picture(shape, bitmap, width, height);
        }

        if (shape.Pattern is { } pattern)
        {
            return Pattern(pattern);
        }

        if (shape.Gradient is { } gradient)
        {
            return Gradient(gradient, width, height, shape.Geometry == ShapeGeometry.Ellipse && shape.Paths.IsEmpty, gradient.Turns ? 0 : shape.Rotation);
        }

        return Solid(shape.Fill, shape.FillOpacity);
    }

    /// <summary>La línea de una forma; <c>null</c> si no tiene.</summary>
    public static ImmutablePen? Pen(Shape shape)
    {
        var brush = shape.LineGradient is { } gradient
            ? Gradient(gradient, Math.Max(Units.Dip(shape.Width), 1), Math.Max(Units.Dip(shape.Height), 1), ellipse: false, 0)
            : Solid(shape.Line, shape.LineOpacity);
        return brush is null ? null : new ImmutablePen(brush, Math.Max(Units.FromPoints(shape.LineWidth), 0.5), Dashes(shape.Dash), PenLineCap.Flat, shape.RoundJoin ? PenLineJoin.Round : PenLineJoin.Miter);
    }

    private static ImmutableDashStyle? Dashes(LineDash dash)
    {
        double[]? lengths = dash switch
        {
            LineDash.Dot => [1, 3],
            LineDash.Dash => [4, 3],
            LineDash.LongDash => [8, 3],
            LineDash.DashDot => [4, 3, 1, 3],
            LineDash.LongDashDot => [8, 3, 1, 3],
            LineDash.LongDashDotDot => [8, 3, 1, 3, 1, 3],
            LineDash.ShortDash => [3, 1],
            LineDash.ShortDot => [1, 1],
            LineDash.ShortDashDot => [3, 1, 1, 1],
            LineDash.ShortDashDotDot => [3, 1, 1, 1, 1, 1],
            _ => null,
        };
        return lengths is null ? null : new ImmutableDashStyle(lengths, 0);
    }

    private static ImmutableSolidColorBrush? Solid(string? rgb, double opacity) =>
        Units.Brush(rgb) is ISolidColorBrush { Color: var color } ? new ImmutableSolidColorBrush(color, opacity) : null;

    private static Color ColorOf(string rgb) => (Units.Brush(rgb) as ISolidColorBrush)?.Color ?? Colors.Black;

    /// <summary>
    /// Un degradado. Con dos colores (o de uno a otro y vuelta) Office mezcla en luz lineal y suaviza los extremos; con más,
    /// mezcla cada tramo tal cual.
    /// </summary>
    public static IImmutableBrush Gradient(ShapeGradient gradient, double width, double height, bool ellipse, double turned)
    {
        var stops = Smooth(gradient.Stops);
        var tile = gradient.Tile ?? new InnerBox(0, 0, 1, 1);
        var box = new Rect(tile.Left * width, tile.Top * height, Math.Max((tile.Right - tile.Left) * width, 1), Math.Max((tile.Bottom - tile.Top) * height, 1));
        RelativePoint At(Point point) => new(point.X / width, point.Y / height, RelativeUnit.Relative);
        switch (gradient.Path)
        {
            case GradientPath.Circle:
                // El círculo llega a las esquinas de la caja.
                var radius = Math.Sqrt((box.Width * box.Width) + (box.Height * box.Height)) / 2;
                return Radial(box.Center, radius, radius);
            case GradientPath.Shape when ellipse:
                return Radial(box.Center, box.Width / 2, box.Height / 2);
            case GradientPath.Rectangle or GradientPath.Shape:
                return Rectangles(stops, gradient.FocusX, gradient.FocusY, new RelativeRect(box.X / width, box.Y / height, box.Width / width, box.Height / height, RelativeUnit.Relative));
        }

        var angle = (gradient.Angle - turned) * Math.PI / 180;
        var (dx, dy) = (Math.Cos(angle), Math.Sin(angle));
        if (gradient.Scaled)
        {
            // En el cuadrado que se estira a la caja: las líneas de un mismo color dejan de ser perpendiculares al ángulo.
            var span = Math.Abs(dx) + Math.Abs(dy);
            var (gx, gy) = (dx / span / box.Width, dy / span / box.Height);
            var square = (gx * gx) + (gy * gy);
            var reach = new Vector(gx, gy) / square / 2;
            return new ImmutableLinearGradientBrush(stops, startPoint: At(box.Center - reach), endPoint: At(box.Center + reach));
        }

        // La línea del degradado pasa por el centro y mide lo que la caja proyectada en su dirección.
        var half = new Vector(dx, dy) * ((Math.Abs(box.Width * dx) + Math.Abs(box.Height * dy)) / 2);
        return new ImmutableLinearGradientBrush(stops, startPoint: At(box.Center - half), endPoint: At(box.Center + half));

        ImmutableRadialGradientBrush Radial(Point center, double rx, double ry) => new(
            stops,
            center: At(center),
            gradientOrigin: At(center),
            radiusX: new RelativeScalar(rx / width, RelativeUnit.Relative),
            radiusY: new RelativeScalar(ry / height, RelativeUnit.Relative));
    }

    private static List<ImmutableGradientStop> Smooth(ImmutableArray<GradientStop> stops)
    {
        var eased = stops is [{ Offset: <= 0 }, { Offset: >= 1 }]
            || (stops is [{ Offset: <= 0 } first, _, { Offset: >= 1 } last] && first.Color == last.Color && first.Opacity == last.Opacity);
        var result = new List<ImmutableGradientStop>();
        for (var i = 0; i < stops.Length; i++)
        {
            var (from, to) = (stops[i], stops[Math.Min(i + 1, stops.Length - 1)]);
            var (a, b) = (ColorOf(from.Color), ColorOf(to.Color));
            var parts = eased && i < stops.Length - 1 ? 16 : 1;
            for (var part = 0; part < parts; part++)
            {
                var t = part / (double)parts;
                var weight = (1 - Math.Cos(Math.PI * t)) / 2;
                byte Mix(byte x, byte y) => (byte)Math.Round(255 * SvgFilter.ToSrgb((float)((SvgFilter.ToLinear(x / 255f) * (1 - weight)) + (SvgFilter.ToLinear(y / 255f) * weight))));
                var alpha = (byte)Math.Round(255 * Math.Clamp(from.Opacity + ((to.Opacity - from.Opacity) * (eased ? weight : t)), 0, 1));
                result.Add(new ImmutableGradientStop(from.Offset + ((to.Offset - from.Offset) * t), Color.FromArgb(alpha, Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B))));
            }
        }

        return result;
    }

    private static Color ColorAt(List<ImmutableGradientStop> stops, double offset)
    {
        var next = stops.FindIndex(s => s.Offset >= offset);
        if (next <= 0)
        {
            return stops[next < 0 ? ^1 : 0].Color;
        }

        var (from, to) = (stops[next - 1], stops[next]);
        var t = (offset - from.Offset) / Math.Max(to.Offset - from.Offset, 1e-9);
        byte Mix(byte x, byte y) => (byte)Math.Round(x + ((y - x) * t));
        return Color.FromArgb(Mix(from.Color.A, to.Color.A), Mix(from.Color.R, to.Color.R), Mix(from.Color.G, to.Color.G), Mix(from.Color.B, to.Color.B));
    }

    /// <summary>Degradado en rectángulos desde un foco hasta los lados de su caja.</summary>
    private static IImmutableBrush Rectangles(List<ImmutableGradientStop> stops, double focusX, double focusY, RelativeRect box)
    {
        static double Along(double at, double focus) => at < focus ? (focus - at) / Math.Max(focus, 1e-6) : (at - focus) / Math.Max(1 - focus, 1e-6);
        var bitmap = Paint(Steps, (x, y) => ColorAt(stops, Math.Max(Along((x + 0.5) / Steps, focusX), Along((y + 0.5) / Steps, focusY))));
        return new ImageBrush(bitmap) { Stretch = Stretch.Fill, DestinationRect = box }.ToImmutable();
    }

    private static IImmutableBrush Pattern(ShapePattern pattern)
    {
        // Cada punto va ampliado para que el visor no lo difumine al acercarse.
        const int Zoom = 8;
        var (front, back) = (ColorOf(pattern.Foreground), ColorOf(pattern.Background));
        var bitmap = Paint(8 * Zoom, (x, y) => (pattern.Dots >> (63 - (8 * (y / Zoom)) - (x / Zoom)) & 1) != 0 ? front : back);
        return new ImageBrush(bitmap) { Stretch = Stretch.Fill, TileMode = TileMode.Tile, DestinationRect = new RelativeRect(0, 0, PatternSize, PatternSize, RelativeUnit.Absolute) }.ToImmutable();
    }

    private static Bitmap Paint(int side, Func<int, int, Color> color)
    {
        var bytes = new byte[side * side * 4];
        for (var i = 0; i < side * side; i++)
        {
            var point = color(i % side, i / side);
            (bytes[i * 4], bytes[(i * 4) + 1], bytes[(i * 4) + 2], bytes[(i * 4) + 3]) = (point.B, point.G, point.R, point.A);
        }

        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, handle.AddrOfPinnedObject(), new PixelSize(side, side), new Vector(96, 96), side * 4);
        }
        finally
        {
            handle.Free();
        }
    }

    private static IImmutableBrush Picture(Shape shape, Bitmap bitmap, double width, double height)
    {
        var crop = shape.FillCrop ?? default;
        var source = new RelativeRect(crop.Left, crop.Top, Math.Max(1 - crop.Left - crop.Right, 1e-6), Math.Max(1 - crop.Top - crop.Bottom, 1e-6), RelativeUnit.Relative);
        if (!shape.FillTiled)
        {
            var insets = shape.FillInsets ?? default;
            return new ImageBrush(bitmap)
            {
                Stretch = Stretch.Fill,
                SourceRect = source,
                DestinationRect = new RelativeRect(insets.Left, insets.Top, Math.Max(1 - insets.Left - insets.Right, 1e-6), Math.Max(1 - insets.Top - insets.Bottom, 1e-6), RelativeUnit.Relative),
            }.ToImmutable();
        }

        var tile = shape.Tile ?? new PictureTile();
        var (w, h) = (Math.Max(bitmap.Size.Width * source.Rect.Width * tile.ScaleX, 1), Math.Max(bitmap.Size.Height * source.Rect.Height * tile.ScaleY, 1));
        var origin = new Point(((width - w) * tile.AnchorX) + Units.Dip(tile.OffsetX), ((height - h) * tile.AnchorY) + Units.Dip(tile.OffsetY));
        return new ImageBrush(bitmap)
        {
            Stretch = Stretch.Fill,
            SourceRect = source,
            TileMode = (tile.MirrorX, tile.MirrorY) switch { (true, true) => TileMode.FlipXY, (true, false) => TileMode.FlipX, (false, true) => TileMode.FlipY, _ => TileMode.Tile },
            DestinationRect = new RelativeRect(new Rect(origin, new Size(w, h)), RelativeUnit.Absolute),
        }.ToImmutable();
    }

    /// <summary>
    /// El relleno de unas letras. Un degradado de arriba abajo va de lo más alto a lo más bajo de su fuente, estén o no
    /// esas letras; los demás se refieren a lo que ocupan las que hay.
    /// </summary>
    public static IBrush OnFont(IBrush brush, Typeface typeface, double size)
    {
        if (brush is not ILinearGradientBrush linear || Math.Abs(linear.StartPoint.Point.X - linear.EndPoint.Point.X) > 0.001)
        {
            return brush;
        }

        var glyphs = typeface.GlyphTypeface;
        var (above, below, _) = FontAscent.Of(glyphs);
        var baseline = -glyphs.Metrics.Ascent * size / glyphs.Metrics.DesignEmHeight;
        return OnBox(brush, new Rect(0, baseline - (above * size), size, (above + below) * size), new Rect(0, 0, size, size));
    }

    /// <summary>
    /// El pincel en el sitio de la caja de la forma. Los pinceles se refieren a lo que mide el trazado que rellenan, que no
    /// siempre llega a los lados de su caja.
    /// </summary>
    public static IBrush OnBox(IBrush brush, Rect box, Rect bounds)
    {
        if (brush is ISolidColorBrush || (box == bounds && brush is not IImageBrush) || bounds.Width <= 0 || bounds.Height <= 0)
        {
            return brush;
        }

        RelativePoint Move(RelativePoint point) => new(box.X + (point.Point.X * box.Width), box.Y + (point.Point.Y * box.Height), RelativeUnit.Absolute);
        switch (brush)
        {
            case ILinearGradientBrush linear:
                return new ImmutableLinearGradientBrush([.. linear.GradientStops.Select(s => new ImmutableGradientStop(s.Offset, s.Color))], startPoint: Move(linear.StartPoint), endPoint: Move(linear.EndPoint));
            case IRadialGradientBrush radial:
                return new ImmutableRadialGradientBrush(
                    [.. radial.GradientStops.Select(s => new ImmutableGradientStop(s.Offset, s.Color))],
                    center: Move(radial.Center),
                    gradientOrigin: Move(radial.GradientOrigin),
                    radiusX: new RelativeScalar(radial.RadiusX.Scalar * box.Width, RelativeUnit.Absolute),
                    radiusY: new RelativeScalar(radial.RadiusY.Scalar * box.Height, RelativeUnit.Absolute));
            case IImageBrush { DestinationRect: var target } image:
                var rect = target.Unit == RelativeUnit.Relative
                    ? new Rect(box.X + (target.Rect.X * box.Width), box.Y + (target.Rect.Y * box.Height), target.Rect.Width * box.Width, target.Rect.Height * box.Height)
                    : target.Rect.Translate(box.TopLeft - default(Point));

                // En fracciones de lo que se rellena: con medidas absolutas, Avalonia recorta la imagen por donde no es. Y un
                // mosaico se corre con la transformación, porque el origen de la tesela lo aplica al revés.
                rect = new Rect((rect.X - bounds.X) / bounds.Width, (rect.Y - bounds.Y) / bounds.Height, rect.Width / bounds.Width, rect.Height / bounds.Height);
                var tiled = image.TileMode != TileMode.None;
                return new ImageBrush((IImageBrushSource?)image.Source)
                {
                    Stretch = image.Stretch,
                    SourceRect = image.SourceRect,
                    TileMode = image.TileMode,
                    DestinationRect = new RelativeRect(tiled ? new Rect(rect.Size) : rect, RelativeUnit.Relative),
                    Transform = tiled ? new ImmutableTransform(Matrix.CreateTranslation(rect.X * bounds.Width, rect.Y * bounds.Height)) : null,
                }.ToImmutable();
            default:
                return brush;
        }
    }
}
