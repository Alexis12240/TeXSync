using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;

namespace TeXSync.Rendering;

/// <summary>Cada paso de un filtro (<c>feGaussianBlur</c>, <c>feOffset</c>...) a partir de sus atributos.</summary>
internal sealed partial class SvgPicture
{
    /// <summary>Trabajo de filtros que se hace como mucho en un dibujo (puntos por el coste de cada paso).</summary>
    private const long MaxFilterWork = 150_000_000;

    private long _filterWork;

    /// <summary>Lo que recibe un paso: la imagen de su atributo <c>in</c> o <c>in2</c> y la zona que ocupa.</summary>
    private delegate (FilterImage Image, PixelRect Area) FilterInput(XElement owner, string attribute);

    /// <summary>El resultado de un paso y la zona que ocupa si el paso no dice la suya.</summary>
    private (FilterImage Image, PixelRect Area) Step(XElement step, FilterSpace space, bool linear, FilterInput input, Rect region, PixelRect area)
    {
        double Number(string name, double missing) => SvgText.Number((string?)step.Attribute(name), missing);
        (double X, double Y) Pair(string name, double missing) => SvgText.Numbers((string?)step.Attribute(name)) switch
        {
            [var x] => (x, x),
            [var x, var y, ..] => (x, y),
            _ => (missing, missing),
        };
        var first = input(step, "in");
        var source = first.Image.In(linear);
        var blank = source.Blank(linear);
        bool Afford(double cost)
        {
            _filterWork += (long)(cost * area.Width * area.Height);
            return _filterWork <= MaxFilterWork;
        }

        if (!Afford(1))
        {
            return (blank, area);
        }

        switch (step.Name.LocalName)
        {
            case "feFlood":
                var flood = FilterColor(step, "flood-color", "flood-opacity", linear);
                return (SvgFilter.Flood(blank, flood[0], flood[1], flood[2], flood[3]), area);

            case "feOffset":
                var offset = space.Offset(Number("dx", 0), Number("dy", 0));
                return (SvgFilter.Offset(first.Image, (int)Math.Round(offset.X), (int)Math.Round(offset.Y)), first.Area);

            case "feGaussianBlur":
                var deviation = Pair("stdDeviation", 0);
                return (deviation.X < 0 || deviation.Y < 0 || !Afford(12) ? blank
                    : SvgFilter.Blur(source, space.Width(deviation.X) * space.ScaleX, space.Height(deviation.Y) * space.ScaleY), first.Area);

            case "feDropShadow":
                var shadowDeviation = Pair("stdDeviation", 2);
                var shadowOffset = space.Offset(Number("dx", 2), Number("dy", 2));
                var color = FilterColor(step, "flood-color", "flood-opacity", linear);
                if (!Afford(16))
                {
                    return (blank, first.Area);
                }

                var shadow = SvgFilter.Offset(
                    SvgFilter.Blur(SvgFilter.Alpha(source), Math.Max(0, space.Width(shadowDeviation.X) * space.ScaleX), Math.Max(0, space.Height(shadowDeviation.Y) * space.ScaleY)),
                    (int)Math.Round(shadowOffset.X), (int)Math.Round(shadowOffset.Y));
                shadow = SvgFilter.Composite(SvgFilter.Flood(blank, color[0], color[1], color[2], color[3]), shadow, "in");
                return (SvgFilter.Composite(source, shadow, "over"), area);

            case "feMerge":
                var merged = blank;
                PixelRect? mergedArea = null;
                foreach (var node in step.Elements().Where(e => e.Name.LocalName == "feMergeNode"))
                {
                    var layer = input(node, "in");
                    merged = SvgFilter.Composite(layer.Image.In(linear), merged, "over");
                    mergedArea = mergedArea?.Union(layer.Area) ?? layer.Area;
                }

                return (merged, mergedArea ?? area);

            case "feComposite" or "feBlend":
                var second = input(step, "in2");
                var both = first.Area.Union(second.Area);
                return step.Name.LocalName == "feBlend"
                    ? (SvgFilter.Blend(source, second.Image.In(linear), (string?)step.Attribute("mode") ?? "normal"), both)
                    : (SvgFilter.Composite(source, second.Image.In(linear), (string?)step.Attribute("operator") ?? "over",
                        (float)Number("k1", 0), (float)Number("k2", 0), (float)Number("k3", 0), (float)Number("k4", 0)), both);

            case "feColorMatrix":
                return (SvgFilter.ColorMatrix(source, ColorMatrix(step)), first.Area);

            case "feComponentTransfer":
                var functions = new Func<float, float>?[4];
                foreach (var function in step.Elements())
                {
                    if (function.Name.LocalName is "feFuncR" or "feFuncG" or "feFuncB" or "feFuncA")
                    {
                        functions["RGBA".IndexOf(function.Name.LocalName[^1], StringComparison.Ordinal)] = Transfer(function);
                    }
                }

                return (SvgFilter.Transfer(source, functions), first.Area);

            case "feMorphology":
                var radius = Pair("radius", 0);
                var (rx, ry) = ((int)Math.Round(space.Width(radius.X) * space.ScaleX), (int)Math.Round(space.Height(radius.Y) * space.ScaleY));
                return radius.X < 0 || radius.Y < 0 ? (blank, first.Area)
                    : (rx <= 0 && ry <= 0) || !Afford(16) ? (source, first.Area)
                    : (SvgFilter.Morphology(source, Math.Max(rx, 0), Math.Max(ry, 0), (string?)step.Attribute("operator") == "dilate"), first.Area);

            case "feConvolveMatrix":
                return (Convolve(step, source, Afford, ((int)Math.Max(1, Math.Round(space.ScaleX)), (int)Math.Max(1, Math.Round(space.ScaleY)))), first.Area);

            case "feTile":
                return (SvgFilter.Tile(first.Image, first.Area), area);

            case "feDisplacementMap":
                var map = input(step, "in2");
                static int Channel(string? name) => name switch { "R" => 0, "G" => 1, "B" => 2, _ => 3 };
                var scale = Number("scale", 0);
                return (SvgFilter.Displace(first.Image, map.Image.In(linear), space.Width(scale) * space.ScaleX, space.Height(scale) * space.ScaleY,
                    Channel((string?)step.Attribute("xChannelSelector")), Channel((string?)step.Attribute("yChannelSelector"))), first.Area);

            case "feTurbulence":
                var octaves = Math.Clamp((int)Number("numOctaves", 1), 0, 10);
                return !Afford(1 + (octaves * 4)) ? (blank, area) : (Turbulence(step, space, blank, region, area, octaves), area);

            case "feImage":
                return (FilterPicture(step, space, blank, region), area);

            case "feDiffuseLighting" or "feSpecularLighting":
                var specular = step.Name.LocalName == "feSpecularLighting";
                if (Light(step, space) is not { } light || !Afford(8))
                {
                    return (blank, area);
                }

                var tint = FilterColor(step, "lighting-color", null, linear);
                var exponent = specular ? Math.Clamp(Number("specularExponent", 1), 1, 128) : 1;
                // El relieve se mide por unidad del dibujo, como lo ven los navegadores, no por punto de esta imagen.
                return (SvgFilter.Lighting(source, light, tint, Number("surfaceScale", 1) * (space.ScaleX + space.ScaleY) / 2, Number(specular ? "specularConstant" : "diffuseConstant", 1), exponent, specular), first.Area);

            default:
                return (blank, area);
        }
    }

    /// <summary>Un color de un paso (<c>flood-color</c>, <c>lighting-color</c>), sin multiplicar, en el espacio del filtro.</summary>
    private float[] FilterColor(XElement step, string colorName, string? opacityName, bool linear)
    {
        var text = Own(step, colorName) ?? (colorName == "lighting-color" ? "white" : "black");
        var color = text.Equals("currentColor", StringComparison.OrdinalIgnoreCase) ? StyleOf(step).Color : SvgText.Color(text) ?? Colors.Black;
        var opacityText = opacityName is null ? null : Own(step, opacityName);
        var opacity = opacityText is null ? 1 : Math.Clamp(SvgText.Number(opacityText, 1) / (opacityText.EndsWith('%') ? 100 : 1), 0, 1);
        float Channel(byte value) => linear ? SvgFilter.ToLinear(value / 255f) : value / 255f;
        return [Channel(color.R), Channel(color.G), Channel(color.B), (float)(color.A / 255.0 * opacity)];
    }

    private static float[] ColorMatrix(XElement step)
    {
        var values = SvgText.Numbers((string?)step.Attribute("values"));
        float[] identity = [1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0];
        switch ((string?)step.Attribute("type") ?? "matrix")
        {
            case "saturate":
                var s = values.Count > 0 ? (float)values[0] : 1;
                return [0.213f + (0.787f * s), 0.715f - (0.715f * s), 0.072f - (0.072f * s), 0, 0,
                    0.213f - (0.213f * s), 0.715f + (0.285f * s), 0.072f - (0.072f * s), 0, 0,
                    0.213f - (0.213f * s), 0.715f - (0.715f * s), 0.072f + (0.928f * s), 0, 0, 0, 0, 0, 1, 0];
            case "hueRotate":
                var angle = (values.Count > 0 ? values[0] : 0) * Math.PI / 180;
                var (cos, sin) = ((float)Math.Cos(angle), (float)Math.Sin(angle));
                return [0.213f + (cos * 0.787f) - (sin * 0.213f), 0.715f - (cos * 0.715f) - (sin * 0.715f), 0.072f - (cos * 0.072f) + (sin * 0.928f), 0, 0,
                    0.213f - (cos * 0.213f) + (sin * 0.143f), 0.715f + (cos * 0.285f) + (sin * 0.140f), 0.072f - (cos * 0.072f) - (sin * 0.283f), 0, 0,
                    0.213f - (cos * 0.213f) - (sin * 0.787f), 0.715f - (cos * 0.715f) + (sin * 0.715f), 0.072f + (cos * 0.928f) + (sin * 0.072f), 0, 0, 0, 0, 0, 1, 0];
            case "luminanceToAlpha":
                return [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.2125f, 0.7154f, 0.0721f, 0, 0];
            default:
                return values.Count == 20 ? [.. values.Select(v => (float)v)] : identity;
        }
    }

    private static Func<float, float>? Transfer(XElement function)
    {
        double Number(string name, double missing) => SvgText.Number((string?)function.Attribute(name), missing);
        var table = SvgText.Numbers((string?)function.Attribute("tableValues")).Select(v => (float)v).ToArray();
        switch ((string?)function.Attribute("type"))
        {
            case "table" when table.Length > 0:
                return c =>
                {
                    var n = table.Length - 1;
                    var k = Math.Min((int)(Math.Clamp(c, 0, 1) * n), n);
                    return k == n ? table[n] : table[k] + ((c - ((float)k / n)) * n * (table[k + 1] - table[k]));
                };
            case "discrete" when table.Length > 0:
                return c => table[Math.Min((int)(Math.Clamp(c, 0, 1) * table.Length), table.Length - 1)];
            case "linear":
                var (slope, intercept) = ((float)Number("slope", 1), (float)Number("intercept", 0));
                return c => (slope * c) + intercept;
            case "gamma":
                var (amplitude, exponent, offset) = (Number("amplitude", 1), Number("exponent", 1), Number("offset", 0));
                return c => (float)((amplitude * Math.Pow(c, exponent)) + offset);
            default:
                return null;
        }
    }

    /// <param name="unit">Puntos de la imagen por unidad del dibujo: la distancia entre las casillas de la matriz.</param>
    private static FilterImage Convolve(XElement step, FilterImage source, Func<double, bool> afford, (int X, int Y) unit)
    {
        var order = SvgText.Numbers((string?)step.Attribute("order")) switch
        {
            [var x] => ((int)x, (int)x),
            [var x, var y, ..] => ((int)x, (int)y),
            _ => (3, 3),
        };
        var kernel = SvgText.Numbers((string?)step.Attribute("kernelMatrix")).Select(v => (float)v).ToArray();
        var (ox, oy) = order;
        if (ox < 1 || oy < 1 || ox * oy > 400 || kernel.Length != ox * oy || !afford(ox * oy))
        {
            return source.Blank();
        }

        var divisor = (float)SvgText.Number((string?)step.Attribute("divisor"), 0);
        divisor = divisor == 0 ? kernel.Sum() is var sum && sum != 0 ? sum : 1 : divisor;
        var targetX = (int)SvgText.Number((string?)step.Attribute("targetX"), ox / 2);
        var targetY = (int)SvgText.Number((string?)step.Attribute("targetY"), oy / 2);
        if (targetX < 0 || targetX >= ox || targetY < 0 || targetY >= oy)
        {
            return source.Blank();
        }

        return SvgFilter.Convolve(source, ox, oy, kernel, divisor, (float)SvgText.Number((string?)step.Attribute("bias"), 0), targetX, targetY,
            (string?)step.Attribute("edgeMode") ?? "duplicate", (string?)step.Attribute("preserveAlpha") == "true", unit.X, unit.Y);
    }

    private static FilterImage Turbulence(XElement step, FilterSpace space, FilterImage blank, Rect region, PixelRect area, int octaves)
    {
        var frequency = SvgText.Numbers((string?)step.Attribute("baseFrequency")) switch
        {
            [var x] => (x, x),
            [var x, var y, ..] => (x, y),
            _ => (0.0, 0.0),
        };
        if (frequency.Item1 < 0 || frequency.Item2 < 0 || !space.Pixels.TryInvert(out var toUser))
        {
            return blank;
        }

        var noise = new SvgFilter.Turbulence(SvgText.Number((string?)step.Attribute("seed"), 0));
        var fractal = (string?)step.Attribute("type") == "fractalNoise";
        Rect? tile = (string?)step.Attribute("stitchTiles") == "stitch" ? region : null;
        var data = blank.Data;
        SvgFilter.Lines(area.Height, area.Width * octaves * 4, row =>
        {
            Span<double> value = stackalloc double[4];
            var y = area.Y + row;
            for (var x = area.X; x < area.Right; x++)
            {
                var point = new Point(x, y).Transform(toUser);
                var at = ((y * blank.Width) + x) * 4;
                noise.Value(point.X, point.Y, frequency.Item1, frequency.Item2, octaves, fractal, tile, value);
                for (var c = 0; c < 3; c++)
                {
                    data[at + c] = (float)(value[c] * value[3]);
                }

                data[at + 3] = (float)value[3];
            }
        });

        return blank;
    }

    /// <summary><c>feImage</c>: un elemento del archivo, dibujado donde está, o una imagen incrustada en la zona del paso.</summary>
    private FilterImage FilterPicture(XElement step, FilterSpace space, FilterImage blank, Rect region)
    {
        var link = Link(step);
        var size = new PixelSize(blank.Width, blank.Height);
        if (Target(link) is { } target)
        {
            return IsDrawn(target)
                ? Render(size, space.Pixels, () => Element(target, target.Parent is { } parent ? StyleOf(parent) : new SvgStyle())).In(blank.Linear)
                : blank;
        }

        if (Embedded(link) is not var (picture, _))
        {
            return blank;
        }

        double Value(string name, double missing, Func<double, double> map) =>
            (string?)step.Attribute(name) is { } text ? map(SvgText.Length(text, 16, space.Bounding ? 1 : _viewport.Width) ?? 0) : missing;
        var box = new Rect(Value("x", region.X, space.X), Value("y", region.Y, space.Y), Value("width", region.Width, space.Width), Value("height", region.Height, space.Height));
        var all = new Rect(picture.Size);
        return Render(size, space.Pixels, () => _context.DrawImage(picture, all, all.TransformToAABB(Fit(all, box, (string?)step.Attribute("preserveAspectRatio"))))).In(blank.Linear);
    }

    /// <summary>La luz de un paso de iluminación, en puntos de la imagen.</summary>
    private static SvgFilter.Light? Light(XElement step, FilterSpace space)
    {
        var source = step.Elements().FirstOrDefault(e => e.Name.LocalName is "feDistantLight" or "fePointLight" or "feSpotLight");
        double Number(string name, double missing) => SvgText.Number((string?)source!.Attribute(name), missing);
        var depth = (space.ScaleX + space.ScaleY) / 2;
        double[] At(string x, string y, string z)
        {
            var point = space.Point(Number(x, 0), Number(y, 0));
            return [point.X, point.Y, Number(z, 0) * depth];
        }

        switch (source?.Name.LocalName)
        {
            case "feDistantLight":
                var (azimuth, elevation) = (Number("azimuth", 0) * Math.PI / 180, Number("elevation", 0) * Math.PI / 180);
                return new([Math.Cos(azimuth) * Math.Cos(elevation), Math.Sin(azimuth) * Math.Cos(elevation), Math.Sin(elevation)], null);
            case "fePointLight":
                return new(null, At("x", "y", "z"));
            case "feSpotLight":
                double? cone = source.Attribute("limitingConeAngle") is null ? null : Number("limitingConeAngle", 90);
                return new(null, At("x", "y", "z"), At("pointsAtX", "pointsAtY", "pointsAtZ"), Number("specularExponent", 1), cone);
            default:
                return null;
        }
    }
}
