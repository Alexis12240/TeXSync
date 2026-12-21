using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering;

/// <summary>
/// Filtros: los de <c>&lt;filter&gt;</c> y las funciones de CSS (<c>blur()</c>, <c>drop-shadow()</c>...). Lo que dibuja el
/// elemento se pasa a una imagen, se le aplican los pasos con <see cref="SvgFilter"/> y el resultado se pinta encima.
/// </summary>
internal sealed partial class SvgPicture
{
    /// <summary>Pasos de un filtro que se aplican como mucho.</summary>
    private const int MaxPrimitives = 100;

    /// <summary>Puntos de la imagen con que trabaja un filtro; si su zona es mayor, se trabaja a menos resolución.</summary>
    private const long MaxFilterPixels = 1_500_000;

    private static readonly string[] Channels = ["R", "G", "B", "A"];

    private static readonly Regex FilterFunction = new(@"([a-zA-Z-]+)\(((?:[^()]|\([^()]*\))*)\)", RegexOptions.CultureInvariant);

    /// <summary>Un filtro de la lista: un <c>&lt;filter&gt;</c> del archivo, o uno hecho de una función de CSS con su margen.</summary>
    private sealed record FilterStage(XElement Filter, List<XElement> Chain, double? Margin);

    /// <summary>Del espacio del usuario a los puntos de la imagen del filtro, con las unidades de sus pasos.</summary>
    private sealed record FilterSpace(Matrix Pixels, Rect Box, bool Bounding)
    {
        public double ScaleX { get; } = Math.Sqrt((Pixels.M11 * Pixels.M11) + (Pixels.M12 * Pixels.M12));

        public double ScaleY { get; } = Math.Sqrt((Pixels.M21 * Pixels.M21) + (Pixels.M22 * Pixels.M22));

        public double X(double value) => Bounding ? Box.X + (value * Box.Width) : value;

        public double Y(double value) => Bounding ? Box.Y + (value * Box.Height) : value;

        public double Width(double value) => Bounding ? value * Box.Width : value;

        public double Height(double value) => Bounding ? value * Box.Height : value;

        public Point Point(double x, double y) => new Point(X(x), Y(y)).Transform(Pixels);

        /// <summary>Un desplazamiento, en puntos de la imagen.</summary>
        public Vector Offset(double dx, double dy) =>
            new(((Width(dx) * Pixels.M11) + (Height(dy) * Pixels.M21)), ((Width(dx) * Pixels.M12) + (Height(dy) * Pixels.M22)));
    }

    /// <summary>El dibujo del elemento con su filtro, o tal cual si no tiene o el filtro no vale.</summary>
    private Action Filtered(XElement element, SvgStyle style, Action draw)
    {
        if (Own(element, "filter") is not { } value || value == "none" || Stages(value, style) is not { } stages)
        {
            return draw;
        }

        return () =>
        {
            if (++_layers > MaxLayers)
            {
                draw();
                return;
            }

            Filter(element, style, stages, draw);
        };
    }

    /// <summary>Los filtros de la propiedad <c>filter</c>; <c>null</c> si alguno no vale (entonces no se aplica ninguno).</summary>
    private List<FilterStage>? Stages(string value, SvgStyle style)
    {
        var stages = new List<FilterStage>();
        var at = 0;
        foreach (Match match in FilterFunction.Matches(value))
        {
            if (!string.IsNullOrWhiteSpace(value[at..match.Index]))
            {
                return null;
            }

            at = match.Index + match.Length;
            var name = match.Groups[1].Value.ToLowerInvariant();
            var arguments = match.Groups[2].Value.Trim();
            if (name == "url")
            {
                if (Target(match.Value) is not { Name.LocalName: "filter" } filter)
                {
                    return null;
                }

                stages.Add(new FilterStage(filter, Chain(filter), null));
            }
            else if (CssFilter(name, arguments, style) is { } stage)
            {
                stages.Add(stage);
            }
            else
            {
                return null;
            }
        }

        return string.IsNullOrWhiteSpace(value[at..]) && stages.Count > 0 ? stages : null;
    }

    /// <summary>Una función de filtro de CSS como su <c>&lt;filter&gt;</c> equivalente, en sRGB como en los navegadores.</summary>
    private static FilterStage? CssFilter(string name, string arguments, SvgStyle style)
    {
        var parts = Words(arguments);
        double Amount(double missing) =>
            parts.Count == 0 ? missing : Math.Max(0, SvgText.Number(parts[0], missing) / (parts[0].EndsWith('%') ? 100 : 1));
        static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
        static XElement Function(string channel, params object[] attributes) => new("feFunc" + channel, attributes);
        XElement Transfer(Func<string, XElement?> function) =>
            new("feComponentTransfer", Channels.Select(function).OfType<XElement>());

        var margin = 0.0;
        XElement primitive;
        switch (name)
        {
            case "blur":
                var radius = parts.Count == 0 ? 0 : Math.Max(0, SvgText.Length(parts[0], style.FontSize, 0) ?? 0);
                margin = radius * 3;
                primitive = new XElement("feGaussianBlur", new XAttribute("stdDeviation", Text(radius)));
                break;
            case "drop-shadow":
                var lengths = parts.Where(p => p.Length > 0 && (char.IsAsciiDigit(p[0]) || p[0] is '-' or '+' or '.')).Select(p => SvgText.Length(p, style.FontSize, 0) ?? 0).ToList();
                var color = string.Join(' ', parts.Where(p => p.Length > 0 && !(char.IsAsciiDigit(p[0]) || p[0] is '-' or '+' or '.')));
                if (lengths.Count is < 2 or > 3)
                {
                    return null;
                }

                var blur = lengths.Count > 2 ? Math.Max(0, lengths[2]) : 0;
                margin = (blur * 1.5) + Math.Abs(lengths[0]) + Math.Abs(lengths[1]);
                var paint = color.Length == 0 || color == "currentcolor" ? style.Color : SvgText.Color(color) ?? style.Color;
                primitive = new XElement("feDropShadow", new XAttribute("dx", Text(lengths[0])), new XAttribute("dy", Text(lengths[1])), new XAttribute("stdDeviation", Text(blur / 2)),
                    new XAttribute("flood-color", $"rgba({paint.R},{paint.G},{paint.B},{Text(paint.A / 255.0)})"));
                break;
            case "grayscale" or "sepia":
                var g = 1 - Math.Min(Amount(1), 1);
                double[] m = name == "grayscale"
                    ? [0.2126 + (0.7874 * g), 0.7152 - (0.7152 * g), 0.0722 - (0.0722 * g), 0, 0, 0.2126 - (0.2126 * g), 0.7152 + (0.2848 * g), 0.0722 - (0.0722 * g), 0, 0,
                        0.2126 - (0.2126 * g), 0.7152 - (0.7152 * g), 0.0722 + (0.9278 * g), 0, 0, 0, 0, 0, 1, 0]
                    : [0.393 + (0.607 * g), 0.769 - (0.769 * g), 0.189 - (0.189 * g), 0, 0, 0.349 - (0.349 * g), 0.686 + (0.314 * g), 0.168 - (0.168 * g), 0, 0,
                        0.272 - (0.272 * g), 0.534 - (0.534 * g), 0.131 + (0.869 * g), 0, 0, 0, 0, 0, 1, 0];
                primitive = new XElement("feColorMatrix", new XAttribute("type", "matrix"), new XAttribute("values", string.Join(' ', m.Select(Text))));
                break;
            case "saturate":
                primitive = new XElement("feColorMatrix", new XAttribute("type", "saturate"), new XAttribute("values", Text(Amount(1))));
                break;
            case "hue-rotate":
                primitive = new XElement("feColorMatrix", new XAttribute("type", "hueRotate"), new XAttribute("values", Text(parts.Count == 0 ? 0 : Angle(parts[0]))));
                break;
            case "invert":
                var a = Math.Min(Amount(1), 1);
                primitive = Transfer(c => c == "A" ? null : Function(c, new XAttribute("type", "table"), new XAttribute("tableValues", $"{Text(a)} {Text(1 - a)}")));
                break;
            case "opacity":
                var o = Math.Min(Amount(1), 1);
                primitive = Transfer(c => c == "A" ? Function(c, new XAttribute("type", "table"), new XAttribute("tableValues", $"0 {Text(o)}")) : null);
                break;
            case "brightness" or "contrast":
                var b = Amount(1);
                var intercept = name == "contrast" ? 0.5 - (0.5 * b) : 0;
                primitive = Transfer(c => c == "A" ? null : Function(c, new XAttribute("type", "linear"), new XAttribute("slope", Text(b)), new XAttribute("intercept", Text(intercept))));
                break;
            default:
                return null;
        }

        var filter = new XElement("filter", new XAttribute("color-interpolation-filters", "sRGB"), primitive);
        return new FilterStage(filter, [filter], margin);
    }

    /// <summary>Las palabras de los argumentos de una función, sin partir lo que va entre paréntesis.</summary>
    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var (start, depth) = (0, 0);
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : ' ';
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (depth == 0 && (char.IsWhiteSpace(c) || c == ','))
            {
                if (i > start)
                {
                    words.Add(text[start..i].ToLowerInvariant());
                }

                start = i + 1;
            }
        }

        return words;
    }

    private static double Angle(string text)
    {
        var value = SvgText.Number(text, 0);
        return text.EndsWith("grad", StringComparison.Ordinal) ? value * 0.9
            : text.EndsWith("rad", StringComparison.Ordinal) ? value * 180 / Math.PI
            : text.EndsWith("turn", StringComparison.Ordinal) ? value * 360
            : value;
    }

    private void Filter(XElement element, SvgStyle style, List<FilterStage> stages, Action draw)
    {
        var box = Extent(element, style);
        var regions = new List<Rect>();
        foreach (var stage in stages)
        {
            if (FilterRegion(stage, box) is not { } region)
            {
                return; // Sin caja no hay zona: el elemento no se ve.
            }

            regions.Add(region);
        }

        // La imagen de trabajo cubre todas las zonas, dentro del lienzo.
        var frame = regions.Select(r => r.TransformToAABB(_matrix)).Aggregate((a, b) => a.Union(b)).Intersect(new Rect(_surface.ToSize(1)));
        var (left, top) = ((int)Math.Floor(frame.X), (int)Math.Floor(frame.Y));
        var (width, height) = ((int)Math.Ceiling(frame.Right) - left, (int)Math.Ceiling(frame.Bottom) - top);
        if (width <= 0 || height <= 0 || frame.Width <= 0 || frame.Height <= 0)
        {
            return;
        }

        var k = Math.Min(1, Math.Sqrt(MaxFilterPixels / ((double)width * height)));
        var size = new PixelSize(Math.Max((int)Math.Ceiling(width * k), 1), Math.Max((int)Math.Ceiling(height * k), 1));

        // Pasar a imagen y volver también cuesta; pasado el límite, lo que queda se dibuja sin filtro.
        _filterWork += 8L * size.Width * size.Height;
        if (_filterWork > MaxFilterWork)
        {
            draw();
            return;
        }
        var pixels = _matrix * Matrix.CreateTranslation(-left, -top) * Matrix.CreateScale(k, k);
        var image = Render(size, pixels, draw);
        for (var i = 0; i < stages.Count && image is not null; i++)
        {
            image = Apply(stages[i], regions[i], box ?? default, pixels, image);
        }

        if (image is null || !_matrix.TryInvert(out var inverse))
        {
            return;
        }

        using var bitmap = ToBitmap(image.In(false));
        using (_context.PushTransform(inverse))
        {
            _context.DrawImage(bitmap, new Rect(0, 0, size.Width, size.Height), new Rect(left, top, size.Width / k, size.Height / k));
        }
    }

    /// <summary>La zona de un filtro en el espacio del usuario; <c>null</c> si se mide con una caja que no hay.</summary>
    private Rect? FilterRegion(FilterStage stage, Rect? box)
    {
        if (stage.Margin is { } margin)
        {
            return box?.Inflate(margin + 1) ?? new Rect(-1e6, -1e6, 2e6, 2e6);
        }

        var chain = stage.Chain;
        double At(string name, string missing, double whole) => SvgText.Length(Inherited(chain, name) ?? missing, 16, whole) ?? 0;
        if (Inherited(chain, "filterUnits") == "userSpaceOnUse")
        {
            var (w, h) = (_viewport.Width, _viewport.Height);
            return new Rect(At("x", "-10%", w), At("y", "-10%", h), At("width", "120%", w), At("height", "120%", h));
        }

        if (box is not { Width: > 0, Height: > 0 } b)
        {
            return null;
        }

        return new Rect(b.X + (At("x", "-10%", 1) * b.Width), b.Y + (At("y", "-10%", 1) * b.Height), At("width", "120%", 1) * b.Width, At("height", "120%", 1) * b.Height);
    }

    /// <summary>Lo que dibuja <paramref name="draw"/> como imagen de filtro.</summary>
    private FilterImage Render(PixelSize size, Matrix matrix, Action draw)
    {
        using var bitmap = new RenderTargetBitmap(size);
        Onto(bitmap, matrix, draw);
        var stride = size.Width * 4;
        var bytes = new byte[stride * size.Height];
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), bytes.Length, stride);
        }
        finally
        {
            handle.Free();
        }

        var (blue, red) = bitmap.Format == PixelFormat.Rgba8888 ? (2, 0) : (0, 2);
        var image = new FilterImage(size.Width, size.Height, false);
        SvgFilter.Points(image, i =>
            (image.Data[i], image.Data[i + 1], image.Data[i + 2], image.Data[i + 3]) = (bytes[i + red] / 255f, bytes[i + 1] / 255f, bytes[i + blue] / 255f, bytes[i + 3] / 255f));

        return image;
    }

    private static Bitmap ToBitmap(FilterImage image)
    {
        var bytes = new byte[image.Data.Length];
        SvgFilter.Points(image, i =>
        {
            var alpha = Math.Clamp(image.Data[i + 3], 0, 1);
            bytes[i + 3] = (byte)Math.Round(alpha * 255);
            for (var c = 0; c < 3; c++)
            {
                bytes[i + 2 - c] = (byte)Math.Round(Math.Clamp(image.Data[i + c], 0, alpha) * 255);
            }
        });

        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(), new PixelSize(image.Width, image.Height), new Vector(96, 96), image.Width * 4);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>Aplica los pasos de un filtro a <paramref name="source"/>; el resultado solo ocupa la zona del filtro.</summary>
    private FilterImage Apply(FilterStage stage, Rect region, Rect box, Matrix pixels, FilterImage source)
    {
        var space = new FilterSpace(pixels, box, Inherited(stage.Chain, "primitiveUnits") == "objectBoundingBox");
        var area = PixelBox(region.TransformToAABB(pixels), source);
        var steps = (stage.Chain.FirstOrDefault(f => f.Elements().Any(IsPrimitive)) ?? stage.Filter).Elements().Where(IsPrimitive).Take(MaxPrimitives).ToList();
        var results = new Dictionary<string, (FilterImage Image, PixelRect Area)>(StringComparer.Ordinal);
        (FilterImage Image, PixelRect Area)? last = null;
        if (!_active.Add(stage.Filter))
        {
            return source.Blank();
        }

        foreach (var step in steps)
        {
            var linear = Own(step, "color-interpolation-filters") is not { } own || own is "auto" or "inherit"
                ? step.Ancestors().Select(a => Own(a, "color-interpolation-filters")).FirstOrDefault(v => v is "sRGB" or "linearRGB") != "sRGB"
                : own != "sRGB";
            (FilterImage Image, PixelRect Area) Input(XElement owner, string name) => (string?)owner.Attribute(name) switch
            {
                "SourceGraphic" => (source, area),
                "SourceAlpha" => (SvgFilter.Alpha(source), area),
                "BackgroundImage" or "BackgroundAlpha" or "FillPaint" or "StrokePaint" => (source.Blank(), area),
                { } result when results.TryGetValue(result, out var found) => found,
                _ => last ?? (source, area),
            };

            var (image, defaultArea) = Step(step, space, linear, Input, region, area);
            var stepArea = Subregion(step, space, region, defaultArea).Intersect(area);
            image.Keep(stepArea);
            last = (image, stepArea);
            if ((string?)step.Attribute("result") is { Length: > 0 } name)
            {
                results[name] = last.Value;
            }
        }

        _active.Remove(stage.Filter);
        return last?.Image ?? source.Blank();
    }

    private static bool IsPrimitive(XElement element) => element.Name.LocalName.StartsWith("fe", StringComparison.Ordinal);

    /// <summary>Los puntos que toca un recuadro, como mucho los de <paramref name="image"/>.</summary>
    private static PixelRect PixelBox(Rect rect, FilterImage image) => Pixels(rect.Intersect(new Rect(-1, -1, image.Width + 2, image.Height + 2))).Intersect(image.Bounds);

    private static PixelRect Pixels(Rect rect)
    {
        var (left, top) = ((int)Math.Floor(rect.X + 0.001), (int)Math.Floor(rect.Y + 0.001));
        return new PixelRect(left, top, Math.Max((int)Math.Ceiling(rect.Right - 0.001) - left, 0), Math.Max((int)Math.Ceiling(rect.Bottom - 0.001) - top, 0));
    }

    /// <summary>La zona de un paso: la suya si la dice, o la de lo que recibe.</summary>
    private PixelRect Subregion(XElement step, FilterSpace space, Rect region, PixelRect fallback)
    {
        string? Get(string name) => (string?)step.Attribute(name);
        if (Get("x") is null && Get("y") is null && Get("width") is null && Get("height") is null)
        {
            return fallback;
        }

        double Value(string name, double missing, double whole, Func<double, double> map) =>
            Get(name) is { } text ? map(SvgText.Length(text, 16, space.Bounding ? 1 : whole) ?? 0) : missing;
        var x = Value("x", region.X, _viewport.Width, space.X);
        var y = Value("y", region.Y, _viewport.Height, space.Y);
        var w = Value("width", region.Width, _viewport.Width, space.Width);
        var h = Value("height", region.Height, _viewport.Height, space.Height);
        return w <= 0 || h <= 0 ? default : Pixels(new Rect(x, y, w, h).TransformToAABB(space.Pixels));
    }
}
