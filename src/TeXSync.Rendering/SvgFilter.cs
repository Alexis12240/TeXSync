using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering;

/// <summary>
/// Imagen intermedia de un filtro de SVG: por punto, rojo, verde, azul y opacidad de 0 a 1, con el color ya multiplicado
/// por la opacidad, en sRGB o en RGB lineal.
/// </summary>
internal sealed class FilterImage(int width, int height, bool linear)
{
    public int Width { get; } = width;

    public int Height { get; } = height;

    public bool Linear { get; } = linear;

    public float[] Data { get; } = new float[width * height * 4];

    public PixelRect Bounds => new(0, 0, Width, Height);

    /// <summary>Una imagen transparente del mismo tamaño.</summary>
    public FilterImage Blank(bool? linear = null) => new(Width, Height, linear ?? Linear);

    public FilterImage Copy()
    {
        var copy = Blank();
        Data.CopyTo(copy.Data, 0);
        return copy;
    }

    /// <summary>La misma imagen en el espacio de color pedido.</summary>
    public FilterImage In(bool linear)
    {
        if (linear == Linear)
        {
            return this;
        }

        var result = Blank(linear);
        var (from, to) = (Data, result.Data);
        SvgFilter.Points(this, i =>
        {
            var alpha = from[i + 3];
            to[i + 3] = alpha;
            if (alpha <= 0)
            {
                return;
            }

            for (var c = 0; c < 3; c++)
            {
                var value = from[i + c] / alpha;
                to[i + c] = (linear ? SvgFilter.ToLinear(value) : SvgFilter.ToSrgb(value)) * alpha;
            }
        });

        return result;
    }

    /// <summary>Los puntos de un mapa de bits recién dibujado.</summary>
    public static FilterImage From(RenderTargetBitmap bitmap)
    {
        var size = bitmap.PixelSize;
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

    public Bitmap ToBitmap()
    {
        var bytes = new byte[Data.Length];
        SvgFilter.Points(this, i =>
        {
            var alpha = Math.Clamp(Data[i + 3], 0, 1);
            bytes[i + 3] = (byte)Math.Round(alpha * 255);
            for (var c = 0; c < 3; c++)
            {
                bytes[i + 2 - c] = (byte)Math.Round(Math.Clamp(Data[i + c], 0, alpha) * 255);
            }
        });

        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(), new PixelSize(Width, Height), new Vector(96, 96), Width * 4);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>Deja transparente lo que queda fuera de <paramref name="keep"/>.</summary>
    public void Keep(PixelRect keep)
    {
        keep = keep.Intersect(Bounds);
        for (var y = 0; y < Height; y++)
        {
            var row = y * Width * 4;
            if (y < keep.Y || y >= keep.Bottom || keep.Width <= 0)
            {
                Array.Clear(Data, row, Width * 4);
                continue;
            }

            Array.Clear(Data, row, keep.X * 4);
            Array.Clear(Data, row + (keep.Right * 4), (Width - keep.Right) * 4);
        }
    }
}

/// <summary>
/// Los pasos de los filtros de SVG (Filter Effects): desenfoque, desplazamiento, color, composición, mezcla, morfología,
/// convolución, ruido, iluminación... Cada uno devuelve una imagen nueva y no toca las que recibe.
/// </summary>
internal static class SvgFilter
{
    private const int Steps = 4096;
    private static readonly float[] LinearTable = Table(v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4));
    private static readonly float[] SrgbTable = Table(v => v <= 0.0031308 ? v * 12.92 : (1.055 * Math.Pow(v, 1 / 2.4)) - 0.055);

    /// <summary>Hace <paramref name="line"/> para cada línea, repartidas entre los núcleos si son muchas.</summary>
    public static void Lines(int count, int length, Action<int> line)
    {
        if ((long)count * length < 50_000)
        {
            for (var i = 0; i < count; i++)
            {
                line(i);
            }
        }
        else
        {
            Parallel.For(0, count, line);
        }
    }

    /// <summary>Hace <paramref name="point"/> para cada punto (el índice de su rojo) de una imagen, por filas.</summary>
    public static void Points(FilterImage image, Action<int> point) => Lines(image.Height, image.Width, y =>
    {
        var end = (y + 1) * image.Width * 4;
        for (var i = y * image.Width * 4; i < end; i += 4)
        {
            point(i);
        }
    });

    private static float[] Table(Func<double, double> curve) => [.. Enumerable.Range(0, Steps + 1).Select(i => (float)curve(i / (double)Steps))];

    private static float Look(float[] table, float value)
    {
        var at = Math.Clamp(value, 0, 1) * Steps;
        var low = (int)at;
        return low >= Steps ? table[Steps] : table[low] + ((at - low) * (table[low + 1] - table[low]));
    }

    public static float ToLinear(float value) => Look(LinearTable, value);

    public static float ToSrgb(float value) => Look(SrgbTable, value);

    // ---- Fuentes

    /// <summary>Solo la opacidad de la imagen, en negro.</summary>
    public static FilterImage Alpha(FilterImage image)
    {
        var result = image.Blank();
        for (var i = 3; i < image.Data.Length; i += 4)
        {
            result.Data[i] = image.Data[i];
        }

        return result;
    }

    /// <summary>Un color liso, sin multiplicar por su opacidad.</summary>
    public static FilterImage Flood(FilterImage like, float red, float green, float blue, float alpha)
    {
        var result = like.Blank();
        for (var i = 0; i < result.Data.Length; i += 4)
        {
            (result.Data[i], result.Data[i + 1], result.Data[i + 2], result.Data[i + 3]) = (red * alpha, green * alpha, blue * alpha, alpha);
        }

        return result;
    }

    // ---- Desenfoque

    /// <summary>Desenfoque gaussiano; las desviaciones van en puntos de la imagen.</summary>
    public static FilterImage Blur(FilterImage image, double deviationX, double deviationY)
    {
        var result = image.Copy();
        var scratch = new float[result.Data.Length];
        if (deviationX > 0)
        {
            Blur(result.Data, scratch, image.Height, image.Width, 4, image.Width * 4, deviationX);
        }

        if (deviationY > 0)
        {
            Blur(result.Data, scratch, image.Width, image.Height, image.Width * 4, 4, deviationY);
        }

        return result;
    }

    /// <summary>
    /// Desenfoca en una dirección, línea a línea: con tres cajas seguidas si la desviación es grande (como dice la
    /// norma), o con la campana exacta si es pequeña.
    /// </summary>
    private static void Blur(float[] data, float[] scratch, int lines, int length, int step, int lineStep, double deviation)
    {
        if (deviation < 2)
        {
            var radius = (int)Math.Ceiling(deviation * 3);
            var weights = Enumerable.Range(-radius, (radius * 2) + 1).Select(i => Math.Exp(-(i * i) / (2 * deviation * deviation))).ToArray();
            var total = weights.Sum();
            var kernel = weights.Select(w => (float)(w / total)).ToArray();
            Convolve(data, scratch, lines, length, step, lineStep, kernel, radius);
            Array.Copy(scratch, data, data.Length);
            return;
        }

        var d = Math.Min((int)Math.Floor((deviation * 3 * Math.Sqrt(2 * Math.PI) / 4) + 0.5), 10_000);
        if (d % 2 == 1)
        {
            for (var pass = 0; pass < 3; pass++)
            {
                Box(data, lines, length, step, lineStep, d / 2, d / 2);
            }
        }
        else
        {
            Box(data, lines, length, step, lineStep, d / 2, (d / 2) - 1);
            Box(data, lines, length, step, lineStep, (d / 2) - 1, d / 2);
            Box(data, lines, length, step, lineStep, d / 2, d / 2);
        }
    }

    private static void Convolve(float[] data, float[] result, int lines, int length, int step, int lineStep, float[] kernel, int radius) =>
        Lines(lines, length * kernel.Length, line =>
        {
            var start = line * lineStep;
            for (var at = 0; at < length; at++)
            {
                for (var c = 0; c < 4; c++)
                {
                    var sum = 0f;
                    for (var k = Math.Max(-radius, -at); k <= Math.Min(radius, length - 1 - at); k++)
                    {
                        sum += data[start + ((at + k) * step) + c] * kernel[k + radius];
                    }

                    result[start + (at * step) + c] = sum;
                }
            }
        });

    /// <summary>Media de una caja que va de <paramref name="before"/> puntos antes a <paramref name="after"/> después.</summary>
    private static void Box(float[] data, int lines, int length, int step, int lineStep, int before, int after)
    {
        var size = (float)(before + after + 1);
        Lines(lines, length, line =>
        {
            var sums = new double[length + 1];
            var start = line * lineStep;
            for (var c = 0; c < 4; c++)
            {
                for (var at = 0; at < length; at++)
                {
                    sums[at + 1] = sums[at] + data[start + (at * step) + c];
                }

                for (var at = 0; at < length; at++)
                {
                    var (low, high) = (Math.Max(at - before, 0), Math.Min(at + after, length - 1));
                    data[start + (at * step) + c] = high < low ? 0 : (float)((sums[high + 1] - sums[low]) / size);
                }
            }
        });
    }

    // ---- Posición

    public static FilterImage Offset(FilterImage image, int dx, int dy)
    {
        var result = image.Blank();
        for (var y = Math.Max(0, dy); y < Math.Min(image.Height, image.Height + dy); y++)
        {
            var (from, to) = (((y - dy) * image.Width) + Math.Max(0, -dx), (y * image.Width) + Math.Max(0, dx));
            var count = image.Width - Math.Abs(dx);
            if (count > 0)
            {
                Array.Copy(image.Data, from * 4, result.Data, to * 4, count * 4);
            }
        }

        return result;
    }

    /// <summary>Repite lo que hay en <paramref name="tile"/> por toda la imagen.</summary>
    public static FilterImage Tile(FilterImage image, PixelRect tile)
    {
        var result = image.Blank();
        tile = tile.Intersect(image.Bounds);
        if (tile.Width <= 0 || tile.Height <= 0)
        {
            return result;
        }

        for (var y = 0; y < image.Height; y++)
        {
            var fromY = tile.Y + Modulo(y - tile.Y, tile.Height);
            for (var x = 0; x < image.Width; x++)
            {
                var from = ((fromY * image.Width) + tile.X + Modulo(x - tile.X, tile.Width)) * 4;
                Array.Copy(image.Data, from, result.Data, ((y * image.Width) + x) * 4, 4);
            }
        }

        return result;
    }

    private static int Modulo(int value, int by) => ((value % by) + by) % by;

    /// <summary>Mueve cada punto según dos canales de <paramref name="map"/> (<c>feDisplacementMap</c>).</summary>
    public static FilterImage Displace(FilterImage image, FilterImage map, double scaleX, double scaleY, int channelX, int channelY)
    {
        var result = image.Blank();
        Lines(image.Height, image.Width, y =>
        {
            for (var x = 0; x < image.Width; x++)
            {
                var at = ((y * image.Width) + x) * 4;
                var alpha = map.Data[at + 3];
                float Channel(int c) => c == 3 ? alpha : alpha > 0 ? map.Data[at + c] / alpha : 0;
                var fromX = (int)Math.Floor(x + 0.5 + (scaleX * (Channel(channelX) - 0.5)));
                var fromY = (int)Math.Floor(y + 0.5 + (scaleY * (Channel(channelY) - 0.5)));
                if (fromX >= 0 && fromY >= 0 && fromX < image.Width && fromY < image.Height)
                {
                    Array.Copy(image.Data, ((fromY * image.Width) + fromX) * 4, result.Data, at, 4);
                }
            }
        });

        return result;
    }

    // ---- Color

    /// <summary>Una matriz de 4 × 5 sobre el color sin multiplicar por la opacidad.</summary>
    public static FilterImage ColorMatrix(FilterImage image, float[] m)
    {
        var result = image.Blank();
        var (from, to) = (image.Data, result.Data);
        Points(image, i =>
        {
            var a = from[i + 3];
            var (r, g, b) = a > 0 ? (from[i] / a, from[i + 1] / a, from[i + 2] / a) : (0f, 0f, 0f);
            var alpha = Math.Clamp((m[15] * r) + (m[16] * g) + (m[17] * b) + (m[18] * a) + m[19], 0, 1);
            for (var c = 0; c < 3; c++)
            {
                var row = c * 5;
                to[i + c] = Math.Clamp((m[row] * r) + (m[row + 1] * g) + (m[row + 2] * b) + (m[row + 3] * a) + m[row + 4], 0, 1) * alpha;
            }

            to[i + 3] = alpha;
        });

        return result;
    }

    /// <summary>Una función por canal (rojo, verde, azul, opacidad) sobre el color sin multiplicar.</summary>
    public static FilterImage Transfer(FilterImage image, Func<float, float>?[] functions)
    {
        var result = image.Blank();
        var (from, to) = (image.Data, result.Data);
        Points(image, i =>
        {
            var a = from[i + 3];
            var alpha = functions[3] is { } f ? Math.Clamp(f(a), 0, 1) : a;
            for (var c = 0; c < 3; c++)
            {
                var value = a > 0 ? from[i + c] / a : 0;
                to[i + c] = (functions[c] is { } g ? Math.Clamp(g(value), 0, 1) : value) * alpha;
            }

            to[i + 3] = alpha;
        });

        return result;
    }

    // ---- Composición

    /// <summary>Compone <paramref name="a"/> (<c>in</c>) con <paramref name="b"/> (<c>in2</c>) como dice <c>feComposite</c>.</summary>
    public static FilterImage Composite(FilterImage a, FilterImage b, string mode, float k1 = 0, float k2 = 0, float k3 = 0, float k4 = 0)
    {
        var result = a.Blank();
        var (x, y, to) = (a.Data, b.Data, result.Data);
        Points(a, i =>
        {
            var (alphaA, alphaB) = (x[i + 3], y[i + 3]);
            if (mode == "arithmetic")
            {
                var alpha = Math.Clamp((k1 * alphaA * alphaB) + (k2 * alphaA) + (k3 * alphaB) + k4, 0, 1);
                for (var c = 0; c < 3; c++)
                {
                    to[i + c] = Math.Clamp((k1 * x[i + c] * y[i + c]) + (k2 * x[i + c]) + (k3 * y[i + c]) + k4, 0, alpha);
                }

                to[i + 3] = alpha;
                return;
            }

            var (fa, fb) = mode switch
            {
                "in" => (alphaB, 0f),
                "out" => (1 - alphaB, 0f),
                "atop" => (alphaB, 1 - alphaA),
                "xor" => (1 - alphaB, 1 - alphaA),
                "lighter" => (1f, 1f),
                _ => (1f, 1 - alphaA),
            };
            for (var c = 0; c < 4; c++)
            {
                to[i + c] = Math.Min((x[i + c] * fa) + (y[i + c] * fb), 1);
            }
        });

        return result;
    }

    /// <summary>Mezcla <paramref name="top"/> (<c>in</c>) sobre <paramref name="bottom"/> (<c>in2</c>) con un modo de CSS.</summary>
    public static FilterImage Blend(FilterImage top, FilterImage bottom, string mode)
    {
        var result = top.Blank();
        var (s, d, to) = (top.Data, bottom.Data, result.Data);
        Points(top, i =>
        {
            Span<float> source = stackalloc float[3];
            Span<float> backdrop = stackalloc float[3];
            Span<float> mixed = stackalloc float[3];
            var (alphaS, alphaD) = (s[i + 3], d[i + 3]);
            for (var c = 0; c < 3; c++)
            {
                source[c] = alphaS > 0 ? s[i + c] / alphaS : 0;
                backdrop[c] = alphaD > 0 ? d[i + c] / alphaD : 0;
            }

            Mix(mode, backdrop, source, mixed);
            for (var c = 0; c < 3; c++)
            {
                to[i + c] = Math.Clamp(((1 - alphaD) * s[i + c]) + ((1 - alphaS) * d[i + c]) + (alphaS * alphaD * mixed[c]), 0, 1);
            }

            to[i + 3] = alphaS + alphaD - (alphaS * alphaD);
        });

        return result;
    }

    private static void Mix(string mode, ReadOnlySpan<float> b, ReadOnlySpan<float> s, Span<float> result)
    {
        switch (mode)
        {
            case "hue":
                SetLuminosity(Saturated(s, Saturation(b), result), Luminosity(b), result);
                return;
            case "saturation":
                SetLuminosity(Saturated(b, Saturation(s), result), Luminosity(b), result);
                return;
            case "color":
                s.CopyTo(result);
                SetLuminosity(result, Luminosity(b), result);
                return;
            case "luminosity":
                b.CopyTo(result);
                SetLuminosity(result, Luminosity(s), result);
                return;
        }

        for (var c = 0; c < 3; c++)
        {
            result[c] = Separable(mode, b[c], s[c]);
        }
    }

    private static float Separable(string mode, float b, float s) => mode switch
    {
        "multiply" => b * s,
        "screen" => b + s - (b * s),
        "overlay" => HardLight(s, b),
        "darken" => Math.Min(b, s),
        "lighten" => Math.Max(b, s),
        "color-dodge" => b == 0 ? 0 : s >= 1 ? 1 : Math.Min(1, b / (1 - s)),
        "color-burn" => b >= 1 ? 1 : s <= 0 ? 0 : 1 - Math.Min(1, (1 - b) / s),
        "hard-light" => HardLight(b, s),
        "soft-light" => s <= 0.5f
            ? b - ((1 - (2 * s)) * b * (1 - b))
            : b + (((2 * s) - 1) * ((b <= 0.25f ? ((((16 * b) - 12) * b) + 4) * b : MathF.Sqrt(b)) - b)),
        "difference" => Math.Abs(b - s),
        "exclusion" => b + s - (2 * b * s),
        _ => s,
    };

    private static float HardLight(float b, float s) => s <= 0.5f ? b * 2 * s : b + ((2 * s) - 1) - (b * ((2 * s) - 1));

    private static float Luminosity(ReadOnlySpan<float> c) => (0.3f * c[0]) + (0.59f * c[1]) + (0.11f * c[2]);

    private static float Saturation(ReadOnlySpan<float> c) => Math.Max(c[0], Math.Max(c[1], c[2])) - Math.Min(c[0], Math.Min(c[1], c[2]));

    private static void SetLuminosity(Span<float> color, float luminosity, Span<float> result)
    {
        var shift = luminosity - Luminosity(color);
        for (var c = 0; c < 3; c++)
        {
            result[c] = color[c] + shift;
        }

        var l = Luminosity(result);
        var (low, high) = (Math.Min(result[0], Math.Min(result[1], result[2])), Math.Max(result[0], Math.Max(result[1], result[2])));
        for (var c = 0; c < 3; c++)
        {
            if (low < 0)
            {
                result[c] = l + ((result[c] - l) * l / (l - low));
            }

            if (high > 1)
            {
                result[c] = l + ((result[c] - l) * (1 - l) / (high - l));
            }
        }
    }

    private static Span<float> Saturated(ReadOnlySpan<float> color, float saturation, Span<float> result)
    {
        var (low, high) = (Math.Min(color[0], Math.Min(color[1], color[2])), Math.Max(color[0], Math.Max(color[1], color[2])));
        for (var c = 0; c < 3; c++)
        {
            result[c] = high > low ? (color[c] - low) * saturation / (high - low) : 0;
        }

        return result;
    }

    // ---- Forma

    /// <summary>Ensancha (<paramref name="dilate"/>) o adelgaza lo dibujado: el máximo o el mínimo de un rectángulo.</summary>
    public static FilterImage Morphology(FilterImage image, int radiusX, int radiusY, bool dilate)
    {
        var middle = new float[image.Data.Length];
        var result = image.Blank();
        Extreme(image.Data, middle, image.Height, image.Width, 4, image.Width * 4, radiusX, dilate);
        Extreme(middle, result.Data, image.Width, image.Height, image.Width * 4, 4, radiusY, dilate);
        return result;
    }

    /// <summary>
    /// El máximo o el mínimo de cada ventana de <c>2 × radio + 1</c> puntos, con lo de fuera transparente, en tiempo
    /// constante por punto (van Herk y Gil-Werman).
    /// </summary>
    private static void Extreme(float[] from, float[] to, int lines, int length, int step, int lineStep, int radius, bool max)
    {
        var window = (2 * radius) + 1;
        var padded = (((length + (2 * radius)) / window) + 1) * window;
        Lines(lines, length, l =>
        {
            var (line, prefix, suffix) = (new float[padded], new float[padded], new float[padded]);
            var start = l * lineStep;
            for (var c = 0; c < 4; c++)
            {
                Array.Clear(line);
                for (var at = 0; at < length; at++)
                {
                    line[at + radius] = from[start + (at * step) + c];
                }

                for (var block = 0; block < padded; block += window)
                {
                    prefix[block] = line[block];
                    suffix[block + window - 1] = line[block + window - 1];
                    for (var k = 1; k < window; k++)
                    {
                        var (a, b) = (block + k, block + window - 1 - k);
                        prefix[a] = max ? Math.Max(prefix[a - 1], line[a]) : Math.Min(prefix[a - 1], line[a]);
                        suffix[b] = max ? Math.Max(suffix[b + 1], line[b]) : Math.Min(suffix[b + 1], line[b]);
                    }
                }

                for (var at = 0; at < length; at++)
                {
                    var (a, b) = (suffix[at], prefix[at + window - 1]);
                    to[start + (at * step) + c] = max ? Math.Max(a, b) : Math.Min(a, b);
                }
            }
        });
    }

    /// <summary>Convolución con una matriz (<c>feConvolveMatrix</c>).</summary>
    /// <param name="edge"><c>duplicate</c>, <c>wrap</c> o <c>none</c>.</param>
    public static FilterImage Convolve(FilterImage image, int orderX, int orderY, float[] kernel, float divisor, float bias, int targetX, int targetY, string edge, bool preserveAlpha, int unitX = 1, int unitY = 1)
    {
        var result = image.Blank();
        var (w, h, data) = (image.Width, image.Height, image.Data);
        Lines(h, w * orderX * orderY, y =>
        {
            Span<float> sum = stackalloc float[4];
            for (var x = 0; x < w; x++)
            {
                sum.Clear();
                for (var i = 0; i < orderY; i++)
                {
                    for (var j = 0; j < orderX; j++)
                    {
                        var (sx, sy) = (x + ((j - targetX) * unitX), y + ((i - targetY) * unitY));
                        if (sx < 0 || sy < 0 || sx >= w || sy >= h)
                        {
                            if (edge == "none")
                            {
                                continue;
                            }

                            (sx, sy) = edge == "wrap" ? (Modulo(sx, w), Modulo(sy, h)) : (Math.Clamp(sx, 0, w - 1), Math.Clamp(sy, 0, h - 1));
                        }

                        var weight = kernel[(orderX * orderY) - 1 - ((i * orderX) + j)];
                        var at = ((sy * w) + sx) * 4;
                        var alpha = data[at + 3];
                        for (var c = 0; c < 4; c++)
                        {
                            sum[c] += (preserveAlpha && c < 3 ? (alpha > 0 ? data[at + c] / alpha : 0) : data[at + c]) * weight;
                        }
                    }
                }

                var to = ((y * w) + x) * 4;
                var a = preserveAlpha ? data[to + 3] : Math.Clamp((sum[3] / divisor) + bias, 0, 1);
                for (var c = 0; c < 3; c++)
                {
                    result.Data[to + c] = preserveAlpha
                        ? Math.Clamp((sum[c] / divisor) + bias, 0, 1) * a
                        : Math.Clamp((sum[c] / divisor) + (bias * a), 0, a);
                }

                result.Data[to + 3] = a;
            }
        });

        return result;
    }

    // ---- Ruido

    /// <summary>El ruido de Perlin de <c>feTurbulence</c>, con el algoritmo de referencia de la norma.</summary>
    public sealed class Turbulence
    {
        private const int Size = 0x100;
        private const int Mask = 0xff;
        private const int PerlinN = 0x1000;
        private const long RandM = 2147483647;
        private const long RandA = 16807;
        private const long RandQ = 127773;
        private const long RandR = 2836;

        private readonly int[] _lattice = new int[Size + Size + 2];
        private readonly double[,,] _gradient = new double[4, Size + Size + 2, 2];

        public Turbulence(double seedValue)
        {
            var seed = (long)Math.Round(seedValue);
            if (seed <= 0)
            {
                seed = -(seed % (RandM - 1)) + 1;
            }

            if (seed > RandM - 1)
            {
                seed = RandM - 1;
            }

            int i;
            for (var k = 0; k < 4; k++)
            {
                for (i = 0; i < Size; i++)
                {
                    _lattice[i] = i;
                    for (var j = 0; j < 2; j++)
                    {
                        _gradient[k, i, j] = (double)(((seed = Random(seed)) % (Size + Size)) - Size) / Size;
                    }

                    var length = Math.Sqrt((_gradient[k, i, 0] * _gradient[k, i, 0]) + (_gradient[k, i, 1] * _gradient[k, i, 1]));
                    if (length > 0)
                    {
                        _gradient[k, i, 0] /= length;
                        _gradient[k, i, 1] /= length;
                    }
                }
            }

            for (i = Size - 1; i > 0; i--)
            {
                var k = _lattice[i];
                var j = (int)((seed = Random(seed)) % Size);
                _lattice[i] = _lattice[j];
                _lattice[j] = k;
            }

            for (i = 0; i < Size + 2; i++)
            {
                _lattice[Size + i] = _lattice[i];
                for (var k = 0; k < 4; k++)
                {
                    for (var j = 0; j < 2; j++)
                    {
                        _gradient[k, Size + i, j] = _gradient[k, i, j];
                    }
                }
            }
        }

        private static long Random(long seed)
        {
            seed = (RandA * (seed % RandQ)) - (RandR * (seed / RandQ));
            return seed <= 0 ? seed + RandM : seed;
        }

        private struct Stitch
        {
            public int Width;
            public int Height;
            public int WrapX;
            public int WrapY;
        }

        private static double Curve(double t) => t * t * (3 - (2 * t));

        private static double Lerp(double t, double a, double b) => a + (t * (b - a));

        /// <summary>El ruido de los cuatro canales en un punto: solo cambia el gradiente.</summary>
        private void Noise(double x, double y, Stitch? stitch, Span<double> result)
        {
            var t = x + PerlinN;
            var (bx0, rx0) = ((int)t, t - (long)t);
            var bx1 = bx0 + 1;
            var rx1 = rx0 - 1;
            t = y + PerlinN;
            var (by0, ry0) = ((int)t, t - (long)t);
            var by1 = by0 + 1;
            var ry1 = ry0 - 1;
            if (stitch is { } s)
            {
                bx0 = bx0 >= s.WrapX ? bx0 - s.Width : bx0;
                bx1 = bx1 >= s.WrapX ? bx1 - s.Width : bx1;
                by0 = by0 >= s.WrapY ? by0 - s.Height : by0;
                by1 = by1 >= s.WrapY ? by1 - s.Height : by1;
            }

            (bx0, bx1, by0, by1) = (bx0 & Mask, bx1 & Mask, by0 & Mask, by1 & Mask);
            var (i, j) = (_lattice[bx0], _lattice[bx1]);
            var (b00, b10, b01, b11) = (_lattice[i + by0], _lattice[j + by0], _lattice[i + by1], _lattice[j + by1]);
            var (sx, sy) = (Curve(rx0), Curve(ry0));
            for (var channel = 0; channel < 4; channel++)
            {
                var u = (rx0 * _gradient[channel, b00, 0]) + (ry0 * _gradient[channel, b00, 1]);
                var v = (rx1 * _gradient[channel, b10, 0]) + (ry0 * _gradient[channel, b10, 1]);
                var a = Lerp(sx, u, v);
                u = (rx0 * _gradient[channel, b01, 0]) + (ry1 * _gradient[channel, b01, 1]);
                v = (rx1 * _gradient[channel, b11, 0]) + (ry1 * _gradient[channel, b11, 1]);
                result[channel] = Lerp(sy, a, Lerp(sx, u, v));
            }
        }

        /// <summary>Los cuatro canales en un punto del espacio del usuario, de 0 a 1 sin multiplicar.</summary>
        /// <param name="tile">Con él, el ruido se repite sin costuras en esa caja (<c>stitchTiles</c>).</param>
        public void Value(double x, double y, double frequencyX, double frequencyY, int octaves, bool fractal, Rect? tile, Span<double> result)
        {
            Stitch? stitch = null;
            if (tile is { } box)
            {
                static double Adjust(double frequency, double size)
                {
                    if (frequency == 0 || size <= 0)
                    {
                        return frequency;
                    }

                    var (low, high) = (Math.Floor(size * frequency) / size, Math.Ceiling(size * frequency) / size);
                    return low > 0 && frequency / low < high / frequency ? low : high;
                }

                (frequencyX, frequencyY) = (Adjust(frequencyX, box.Width), Adjust(frequencyY, box.Height));
                var width = (int)((box.Width * frequencyX) + 0.5);
                var height = (int)((box.Height * frequencyY) + 0.5);
                stitch = new Stitch
                {
                    Width = width,
                    Height = height,
                    WrapX = (int)((box.X * frequencyX) + PerlinN + width),
                    WrapY = (int)((box.Y * frequencyY) + PerlinN + height),
                };
            }

            Span<double> noise = stackalloc double[4];
            result.Clear();
            var ratio = 1.0;
            (x, y) = (x * frequencyX, y * frequencyY);
            for (var octave = 0; octave < octaves; octave++)
            {
                Noise(x, y, stitch, noise);
                for (var c = 0; c < 4; c++)
                {
                    result[c] += (fractal ? noise[c] : Math.Abs(noise[c])) / ratio;
                }

                (x, y, ratio) = (x * 2, y * 2, ratio * 2);
                if (stitch is { } s)
                {
                    stitch = new Stitch { Width = s.Width * 2, Height = s.Height * 2, WrapX = (2 * s.WrapX) - PerlinN, WrapY = (2 * s.WrapY) - PerlinN };
                }
            }

            for (var c = 0; c < 4; c++)
            {
                result[c] = Math.Clamp(fractal ? (result[c] + 1) / 2 : result[c], 0, 1);
            }
        }
    }

    // ---- Luz

    /// <summary>Una luz: lejana (dirección), en un punto o un foco.</summary>
    /// <param name="Direction">Hacia la luz, si es lejana.</param>
    /// <param name="Position">Dónde está, si no es lejana (en puntos de la imagen; z en las mismas medidas).</param>
    /// <param name="Target">Adónde apunta el foco.</param>
    public sealed record Light(double[]? Direction, double[]? Position, double[]? Target = null, double Exponent = 1, double? Cone = null);

    /// <summary>
    /// <c>feDiffuseLighting</c> o, con <paramref name="specular"/>, <c>feSpecularLighting</c>: la opacidad como relieve
    /// alumbrado por <paramref name="light"/>.
    /// </summary>
    public static FilterImage Lighting(FilterImage image, Light light, float[] color, double surfaceScale, double constant, double exponent, bool specular)
    {
        var result = image.Blank();
        var (w, h, data) = (image.Width, image.Height, image.Data);
        float A(int x, int y) => data[((Math.Clamp(y, 0, h - 1) * w) + Math.Clamp(x, 0, w - 1)) * 4 + 3];
        var target = light.Target is { } t && light.Position is { } p ? Normal(t[0] - p[0], t[1] - p[1], t[2] - p[2]) : null;
        var cone = light.Cone is { } angle ? Math.Cos(Math.Abs(angle) * Math.PI / 180) : -2;
        Lines(h, w * 8, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var nx = -surfaceScale / 4 * (A(x + 1, y - 1) + (2 * A(x + 1, y)) + A(x + 1, y + 1) - A(x - 1, y - 1) - (2 * A(x - 1, y)) - A(x - 1, y + 1));
                var ny = -surfaceScale / 4 * (A(x - 1, y + 1) + (2 * A(x, y + 1)) + A(x + 1, y + 1) - A(x - 1, y - 1) - (2 * A(x, y - 1)) - A(x + 1, y - 1));
                var normal = Normal(nx, ny, 1);
                var l = light.Direction ?? Normal(light.Position![0] - x, light.Position[1] - y, light.Position[2] - (surfaceScale * A(x, y)));
                var strength = 1.0;
                if (target is not null)
                {
                    var minus = -((l[0] * target[0]) + (l[1] * target[1]) + (l[2] * target[2]));
                    // El borde del cono se suaviza un poco, como en los navegadores.
                    strength = minus <= 0 || minus < cone ? 0 : Math.Pow(minus, light.Exponent) * Math.Min(1, (minus - cone) / 0.016);
                }

                double amount;
                if (specular)
                {
                    var half = Normal(l[0], l[1], l[2] + 1);
                    amount = constant * Math.Pow(Math.Max(0, (normal[0] * half[0]) + (normal[1] * half[1]) + (normal[2] * half[2])), exponent);
                }
                else
                {
                    amount = constant * Math.Max(0, (normal[0] * l[0]) + (normal[1] * l[1]) + (normal[2] * l[2]));
                }

                var at = ((y * w) + x) * 4;
                var top = 0f;
                for (var c = 0; c < 3; c++)
                {
                    result.Data[at + c] = (float)Math.Clamp(amount * strength * color[c], 0, 1);
                    top = Math.Max(top, result.Data[at + c]);
                }

                result.Data[at + 3] = specular ? top : 1;
            }
        });

        return result;
    }

    private static double[] Normal(double x, double y, double z)
    {
        var length = Math.Sqrt((x * x) + (y * y) + (z * z));
        return length > 0 ? [x / length, y / length, z / length] : [0, 0, 0];
    }
}
