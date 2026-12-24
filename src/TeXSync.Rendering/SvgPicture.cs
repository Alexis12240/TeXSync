using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace TeXSync.Rendering;

/// <summary>
/// Dibuja SVG sin motor web: figuras, trazados, texto, estilos, degradados, tramas, recortes, máscaras, marcas, símbolos
/// e imágenes incrustadas, filtros (sombras, desenfoques, color, relieve...), sobre un mapa de bits transparente. No
/// ejecuta guiones ni animaciones y no trae nada de fuera del archivo.
/// </summary>
internal sealed partial class SvgPicture
{
    /// <summary>Elementos que se dibujan como mucho: un archivo pequeño puede repetirse a sí mismo sin fin.</summary>
    private const int MaxElements = 200_000;

    private const int MaxDepth = 200;

    /// <summary>Máscaras y mezclas que se aplican como mucho: cada una ocupa otra imagen entera.</summary>
    private const int MaxLayers = 150;

    private const long MaxTiles = 100_000_000;

    private static readonly XmlReaderSettings Settings = new()
    {
        // Illustrator declara entidades propias; el archivo externo del DTD nunca se busca.
        DtdProcessing = DtdProcessing.Parse,
        XmlResolver = null,
        MaxCharactersFromEntities = 1_000_000,
    };

    private readonly SvgCascade _cascade;
    private readonly Dictionary<string, XElement> _ids = new(StringComparer.Ordinal);
    private readonly List<IDisposable> _owned = [];

    /// <summary>Lo que se está dibujando ahora, para cortar las referencias circulares.</summary>
    private readonly HashSet<XElement> _active = [];

    /// <summary>Las máscaras ya hechas, por máscara y coordenadas: muchas figuras suelen compartir una.</summary>
    private readonly Dictionary<(XElement Mask, Matrix Matrix, Matrix Units), Bitmap?> _masks = [];
    private readonly PixelSize _pixels;

    /// <summary>Tamaño del mapa de bits en que se dibuja ahora.</summary>
    private PixelSize _surface;

    private DrawingContext _context = null!;

    /// <summary>Del sistema de coordenadas actual al del lienzo.</summary>
    private Matrix _matrix = Matrix.Identity;

    /// <summary>Tamaño de la ventana actual: a lo que se refieren los porcentajes.</summary>
    private Size _viewport;
    private int _drawn;
    private int _depth;
    private int _layers;

    /// <summary>Puntos de las baldosas que se guardan hasta acabar el dibujo.</summary>
    private long _tiles;

    private SvgPicture(XElement root, PixelSize pixels)
    {
        _cascade = new SvgCascade(root);
        _pixels = pixels;
        foreach (var element in root.DescendantsAndSelf())
        {
            if ((string?)element.Attribute("id") is { } id)
            {
                _ids.TryAdd(id, element);
            }
        }
    }

    public static bool IsSvg(ReadOnlySpan<byte> bytes)
    {
        // Texto que empieza por «<», quizá tras una marca de orden o espacios.
        var start = bytes.IndexOf((byte)'<');
        if (start is < 0 or > 64 || bytes[..start].ContainsAnyInRange((byte)'!', (byte)'~'))
        {
            return false;
        }

        try
        {
            using var reader = XmlReader.Create(new MemoryStream(bytes.ToArray(), writable: false), Settings);
            return reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "svg";
        }
        catch (XmlException)
        {
            return false;
        }
    }

    /// <summary>Su tamaño natural, en píxeles a 96 por pulgada; <c>null</c> si no tiene.</summary>
    public static Size? SizeOf(byte[] bytes)
    {
        using var reader = XmlReader.Create(new MemoryStream(bytes, writable: false), Settings);
        reader.MoveToContent();
        var root = new XElement("svg");
        while (reader.MoveToNextAttribute())
        {
            root.SetAttributeValue(reader.LocalName, reader.Value);
        }

        return NaturalSize(root);
    }

    /// <summary>El dibujo con fondo transparente, o <c>null</c> si no tiene tamaño.</summary>
    public static Bitmap? Draw(byte[] bytes)
    {
        using var reader = XmlReader.Create(new MemoryStream(bytes, writable: false), Settings);
        var root = XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root!;
        if (NaturalSize(root) is not { Width: > 0, Height: > 0 } size)
        {
            return null;
        }

        var scale = Pictures.Side / Math.Max(size.Width, size.Height);
        var pixels = new PixelSize(Math.Max((int)Math.Round(size.Width * scale), 1), Math.Max((int)Math.Round(size.Height * scale), 1));
        var picture = new SvgPicture(root, pixels);
        try
        {
            return picture.Canvas(() =>
                picture.Within(Matrix.CreateScale(pixels.Width / size.Width, pixels.Height / size.Height), () => picture.Viewport(root, new SvgStyle(), new Rect(size))));
        }
        finally
        {
            picture._owned.ForEach(o => o.Dispose());
        }
    }

    private bool TooDeep => _depth >= MaxDepth || !RuntimeHelpers.TryEnsureSufficientExecutionStack();

    private static Size? NaturalSize(XElement root)
    {
        static double? Side(XElement root, string name) =>
            (string?)root.Attribute(name) is { } text && !text.TrimEnd().EndsWith('%') ? SvgText.Length(text, 16, 0) : null;
        var (width, height) = (Side(root, "width"), Side(root, "height"));
        Rect? box = null;
        if (root.Attribute("viewBox") is not null)
        {
            box = ViewBox(root);
            if (box is null)
            {
                return null;
            }
        }

        return new Size(
            width ?? (box is { } b ? (height is { } h ? h * b.Width / b.Height : b.Width) : 300),
            height ?? (box is { } c ? (width is { } w ? w * c.Height / c.Width : c.Height) : 150));
    }

    private static Rect? ViewBox(XElement element) =>
        SvgText.Numbers((string?)element.Attribute("viewBox")) is [var x, var y, > 0 and var w, > 0 and var h] ? new Rect(x, y, w, h) : null;

    /// <summary>Un mapa de bits como el de la imagen entera con lo que dibuje <paramref name="draw"/> en las coordenadas actuales.</summary>
    private RenderTargetBitmap Canvas(Action draw)
    {
        var bitmap = new RenderTargetBitmap(_pixels);
        Onto(bitmap, _matrix, draw);
        return bitmap;
    }

    private void Onto(RenderTargetBitmap bitmap, Matrix matrix, Action draw)
    {
        var (context, before, surface) = (_context, _matrix, _surface);
        _surface = bitmap.PixelSize;
        using (_context = bitmap.CreateDrawingContext())
        using (_context.PushTextOptions(Pictures.SmoothText))
        {
            _matrix = Matrix.Identity;
            Within(matrix, draw);
        }

        (_context, _matrix, _surface) = (context, before, surface);
    }

    private void Within(Matrix matrix, Action draw)
    {
        var before = _matrix;
        _matrix = matrix * _matrix;
        using (_context.PushTransform(matrix))
        {
            draw();
        }

        _matrix = before;
    }

    // ---- Elementos

    private string? Own(XElement element, string property) => _cascade.Own(element, property);

    private double Measure(XElement element, string property, SvgStyle style, double whole, double missing = 0) =>
        SvgText.Length(Own(element, property), style.FontSize, whole) ?? missing;

    /// <summary>El elemento al que apunta <c>#id</c> o <c>url(#id)</c>.</summary>
    private XElement? Target(string? reference)
    {
        if (reference is null || reference.IndexOf('#', StringComparison.Ordinal) is not (>= 0 and var hash))
        {
            return null;
        }

        var end = reference.IndexOf(')', hash);
        return _ids.GetValueOrDefault(reference[(hash + 1)..(end < 0 ? reference.Length : end)].Trim('"', '\'', ' '));
    }

    private static string? Link(XElement element) =>
        (string?)element.Attribute("href") ?? (string?)element.Attribute(XName.Get("href", "http://www.w3.org/1999/xlink"));

    private static bool IsDrawn(XElement element) =>
        element.Name.NamespaceName is "" or "http://www.w3.org/2000/svg"
        && element.Name.LocalName is "g" or "a" or "svg" or "switch" or "use" or "image" or "text" or "path" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon";

    private void Children(XElement element, SvgStyle style)
    {
        foreach (var child in element.Elements())
        {
            Element(child, style);
        }
    }

    private void Element(XElement element, SvgStyle parent)
    {
        if (!IsDrawn(element) || TooDeep || ++_drawn > MaxElements || Own(element, "display") == "none" || !_active.Add(element))
        {
            return;
        }

        _depth++;
        var style = _cascade.Compute(parent, element, _viewport);
        Within(SvgText.Transform(Own(element, "transform")), () => Effects(element, style, () => Content(element, style)));
        _depth--;
        _active.Remove(element);
    }

    /// <summary>Aplica el filtro, la transparencia, el recorte y la máscara del elemento a todo lo que dibuja.</summary>
    private void Effects(XElement element, SvgStyle style, Action draw)
    {
        var opacity = Own(element, "opacity") is { } text ? Math.Clamp(SvgText.Number(text, 1) / (text.EndsWith('%') ? 100 : 1), 0, 1) : 1;
        if (opacity == 0)
        {
            return;
        }

        draw = Filtered(element, style, draw);
        var image = Target(Own(element, "mask")) is { Name.LocalName: "mask" } mask && ++_layers <= MaxLayers ? Mask(mask, element, style) : null;
        if (image is not null)
        {
            // La máscara es del lienzo entero: se aplica en sus coordenadas.
            var inside = draw;
            var matrix = _matrix;
            draw = () =>
            {
                if (!matrix.TryInvert(out var inverse))
                {
                    return;
                }

                var all = new Rect(image.Size);
                using (_context.PushTransform(inverse))
                using (_context.PushOpacityMask(new ImageBrush(image) { Stretch = Stretch.Fill, DestinationRect = new RelativeRect(all, RelativeUnit.Absolute) }, all))
                using (_context.PushTransform(matrix))
                {
                    inside();
                }
            };
        }

        var painted = draw;
        draw = () => Clipped(Clip(element, style), () =>
        {
            if (opacity == 1)
            {
                painted();
                return;
            }

            // Como una máscara lisa, para que lo que se solapa dentro no se transparente entre sí.
            var all = _matrix.TryInvert(out var inverse) ? new Rect(_pixels.ToSize(1)).TransformToAABB(inverse) : default;
            using (_context.PushOpacityMask(new SolidColorBrush(Colors.White, opacity), all))
            {
                painted();
            }
        });

        if (Blending(Own(element, "mix-blend-mode")) is { } mode && ++_layers <= MaxLayers)
        {
            // Solo las imágenes se mezclan: lo que dibuja el elemento se hace antes una.
            var inside = draw;
            var matrix = _matrix;
            draw = () =>
            {
                if (!matrix.TryInvert(out var inverse))
                {
                    return;
                }

                using var layer = Canvas(inside);
                using (_context.PushTransform(inverse))
                using (_context.PushRenderOptions(new RenderOptions { BitmapBlendingMode = mode }))
                {
                    _context.DrawImage(layer, new Rect(layer.Size));
                }
            };
        }

        draw();
    }

    private static BitmapBlendingMode? Blending(string? mode) => mode switch
    {
        "multiply" => BitmapBlendingMode.Multiply,
        "screen" => BitmapBlendingMode.Screen,
        "overlay" => BitmapBlendingMode.Overlay,
        "darken" => BitmapBlendingMode.Darken,
        "lighten" => BitmapBlendingMode.Lighten,
        "color-dodge" => BitmapBlendingMode.ColorDodge,
        "color-burn" => BitmapBlendingMode.ColorBurn,
        "hard-light" => BitmapBlendingMode.HardLight,
        "soft-light" => BitmapBlendingMode.SoftLight,
        "difference" => BitmapBlendingMode.Difference,
        "exclusion" => BitmapBlendingMode.Exclusion,
        "hue" => BitmapBlendingMode.Hue,
        "saturation" => BitmapBlendingMode.Saturation,
        "color" => BitmapBlendingMode.Color,
        "luminosity" => BitmapBlendingMode.Luminosity,
        _ => null,
    };

    private void Clipped(Geometry? clip, Action draw)
    {
        if (clip is null)
        {
            draw();
        }
        else if (clip.Bounds is { Width: > 0, Height: > 0 })
        {
            using (_context.PushGeometryClip(clip))
            {
                draw();
            }
        }
    }

    private void Content(XElement element, SvgStyle style)
    {
        switch (element.Name.LocalName)
        {
            case "g" or "a":
                Children(element, style);
                break;
            case "switch":
                if (element.Elements().FirstOrDefault(e => IsDrawn(e) && e.Attribute("requiredExtensions") is null && e.Attribute("systemLanguage") is null) is { } chosen)
                {
                    Element(chosen, style);
                }

                break;
            case "svg":
                Viewport(element, style, Box(element, style, _viewport.Width, _viewport.Height));
                break;
            case "use":
                Use(element, style);
                break;
            case "image":
                Image(element, style);
                break;
            case "text":
                Text(element, style);
                break;
            default:
                if (Shape(element, style) is ({ } geometry, var vertices))
                {
                    Paint(geometry, style);
                    Markers(element, style, vertices);
                }

                break;
        }
    }

    private Rect Box(XElement element, SvgStyle style, double width, double height) => new(
        Measure(element, "x", style, _viewport.Width), Measure(element, "y", style, _viewport.Height),
        Math.Max(Measure(element, "width", style, _viewport.Width, width), 0), Math.Max(Measure(element, "height", style, _viewport.Height, height), 0));

    /// <summary>Un <c>&lt;svg&gt;</c> o <c>&lt;symbol&gt;</c> en su caja, con sus propias coordenadas.</summary>
    private void Viewport(XElement element, SvgStyle style, Rect box)
    {
        if (element.Parent is null)
        {
            style = _cascade.Compute(style, element, box.Size);
        }

        if (box.Width <= 0 || box.Height <= 0)
        {
            return;
        }

        var view = ViewBox(element);
        var before = _viewport;
        _viewport = view?.Size ?? box.Size;
        var matrix = view is { } v ? Fit(v, box, (string?)element.Attribute("preserveAspectRatio")) : Matrix.CreateTranslation(box.X, box.Y);
        Clipped(Own(element, "overflow") is "visible" or "auto" ? null : new RectangleGeometry(box), () => Within(matrix, () => Children(element, style)));
        _viewport = before;
    }

    /// <summary>La transformación que mete <paramref name="view"/> en <paramref name="box"/> según <c>preserveAspectRatio</c>.</summary>
    private static Matrix Fit(Rect view, Rect box, string? mode)
    {
        mode = mode?.Trim() ?? string.Empty;
        var (x, y) = (box.Width / view.Width, box.Height / view.Height);
        if (!mode.StartsWith("none", StringComparison.Ordinal))
        {
            x = y = mode.EndsWith("slice", StringComparison.Ordinal) ? Math.Max(x, y) : Math.Min(x, y);
        }

        static double Part(string mode, string axis) => mode.Contains(axis + "Min", StringComparison.Ordinal) ? 0 : mode.Contains(axis + "Max", StringComparison.Ordinal) ? 1 : 0.5;
        return Matrix.CreateTranslation(-view.X, -view.Y) * Matrix.CreateScale(x, y)
            * Matrix.CreateTranslation(box.X + ((box.Width - (view.Width * x)) * Part(mode, "x")), box.Y + ((box.Height - (view.Height * y)) * Part(mode, "Y")));
    }

    private void Use(XElement element, SvgStyle style)
    {
        if (Target(Link(element)) is not { } target)
        {
            return;
        }

        var box = Box(element, style, _viewport.Width, _viewport.Height);
        Within(Matrix.CreateTranslation(box.X, box.Y), () =>
        {
            if (target.Name.LocalName is not ("symbol" or "svg"))
            {
                Element(target, style);
            }
            else if (_active.Add(target))
            {
                var inner = _cascade.Compute(style, target, _viewport);
                var size = element.Attribute("width") is null && target.Name.LocalName == "svg" ? Box(target, inner, box.Width, box.Height).Size : box.Size;
                _depth++;
                Effects(target, inner, () => Viewport(target, inner, new Rect(size)));
                _depth--;
                _active.Remove(target);
            }
        });
    }

    private void Image(XElement element, SvgStyle style)
    {
        if (!style.Visible || Embedded(Link(element)) is not var (bitmap, natural))
        {
            return;
        }

        var box = Box(element, style, natural.Width, natural.Height);
        if (box.Width > 0 && box.Height > 0)
        {
            var all = new Rect(bitmap.Size);
            Clipped(new RectangleGeometry(box), () => _context.DrawImage(bitmap, all, all.TransformToAABB(Fit(all, box, (string?)element.Attribute("preserveAspectRatio")))));
        }
    }

    /// <summary>Una imagen incrustada (<c>data:</c>), con su tamaño natural; <c>null</c> si no lo es o no se lee.</summary>
    private (Bitmap Bitmap, Size Natural)? Embedded(string? link)
    {
        const string Marker = ";base64,";
        if (link is null || !link.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null; // Lo de fuera del archivo no se trae.
        }

        var comma = link.IndexOf(',', StringComparison.Ordinal);
        byte[] bytes;
        try
        {
            bytes = link.IndexOf(Marker, StringComparison.OrdinalIgnoreCase) is >= 0 and var at && at < comma
                ? Convert.FromBase64String(link[(comma + 1)..]) : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(link[(comma + 1)..]));
        }
        catch (FormatException)
        {
            return null;
        }

        if (Pictures.Decode(bytes) is not { } bitmap)
        {
            return null;
        }

        _owned.Add(bitmap);
        return (bitmap, Pictures.NaturalSize(bytes, bitmap));
    }

    /// <summary>El contorno de una figura; <c>null</c> si no tiene o no es una figura.</summary>
    private (Geometry? Geometry, List<SvgPath.Vertex> Vertices) Shape(XElement element, SvgStyle style, bool clip = false)
    {
        var evenOdd = clip ? style.ClipEvenOdd : style.EvenOdd;
        var (w, h) = (_viewport.Width, _viewport.Height);
        double X(string name, double missing = 0) => Measure(element, name, style, w, missing);
        double Y(string name, double missing = 0) => Measure(element, name, style, h, missing);
        switch (element.Name.LocalName)
        {
            case "path":
                var data = Own(element, "d") ?? string.Empty;
                return SvgPath.Parse(data.StartsWith("path(", StringComparison.Ordinal) ? data[5..].Trim('"', '\'', ')') : data, evenOdd);
            case "polyline" or "polygon":
                return SvgPath.Polygon(SvgText.Numbers((string?)element.Attribute("points")), element.Name.LocalName == "polygon", evenOdd);
            case "line":
                return SvgPath.Polygon([X("x1"), Y("y1"), X("x2"), Y("y2")], false, evenOdd);
            case "rect" when Box(element, style, 0, 0) is { Width: > 0, Height: > 0 } box:
                var (rx, ry) = (X("rx", double.NaN), Y("ry", double.NaN));
                (rx, ry) = (double.IsNaN(rx) ? (double.IsNaN(ry) ? 0 : ry) : rx, double.IsNaN(ry) ? (double.IsNaN(rx) ? 0 : rx) : ry);
                return (new RectangleGeometry(box, Math.Clamp(rx, 0, box.Width / 2), Math.Clamp(ry, 0, box.Height / 2)), []);
            case "circle" or "ellipse":
                var radius = Measure(element, "r", style, Math.Sqrt(((w * w) + (h * h)) / 2));
                var (across, down) = element.Name.LocalName == "circle" ? (radius, radius) : (X("rx", Y("ry")), Y("ry", X("rx")));
                return across > 0 && down > 0 ? (new EllipseGeometry(new Rect(X("cx") - across, Y("cy") - down, across * 2, down * 2)), []) : (null, []);
            default:
                return (null, []);
        }
    }

    /// <summary>La caja de lo que dibuja un elemento, sin el grosor de los trazos: la medida de <c>objectBoundingBox</c>.</summary>
    private Rect? Extent(XElement element, SvgStyle style)
    {
        if (TooDeep || ++_drawn > MaxElements)
        {
            return null;
        }

        _depth++;
        Rect? result = null;
        switch (element.Name.LocalName)
        {
            case "text":
                result = TextOutline(element, style)?.Bounds;
                break;
            case "image" or "svg":
                result = Box(element, style, _viewport.Width, _viewport.Height);
                break;
            case "use" when Target(Link(element)) is { } target:
                var at = Box(element, style, _viewport.Width, _viewport.Height);
                result = target.Name.LocalName is "symbol" or "svg" ? at : Placed(target, style)?.Translate(at.Position);
                break;
            case "g" or "a" or "switch":
                foreach (var child in element.Elements().Where(IsDrawn))
                {
                    result = Placed(child, style) is { } box ? result?.Union(box) ?? box : result;
                }

                break;
            default:
                result = Shape(element, style).Geometry?.Bounds;
                break;
        }

        _depth--;
        return result;
    }

    private Rect? Placed(XElement child, SvgStyle parent) =>
        Own(child, "display") == "none" ? null
            : Extent(child, _cascade.Compute(parent, child, _viewport))?.TransformToAABB(SvgText.Transform(Own(child, "transform")));
}
