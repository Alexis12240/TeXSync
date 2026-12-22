using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering.PostScript;

/// <summary>Las imágenes de muestras: <c>image</c>, <c>imagemask</c> y <c>colorimage</c>.</summary>
internal sealed partial class PsMachine
{
    private const long MaxPixels = 64_000_000;

    private readonly List<IDisposable> _owned = [];

    /// <summary>Las imágenes de una cadena fija, como los caracteres de las fuentes de mapa de bits de dvips, se hacen una vez.</summary>
    private readonly Dictionary<(byte[], int, int, int, int, bool, bool, Avalonia.Media.Color), WriteableBitmap> _made = [];

    /// <summary>De dónde salen las muestras: un procedimiento que devuelve cadenas, una cadena que se repite o un archivo.</summary>
    private sealed class Samples(PsMachine machine, object source)
    {
        private byte[] _chunk = [];
        private int _at;
        private bool _ended;

        public int Read()
        {
            if (_ended)
            {
                return -1;
            }

            if (source is PsFile file)
            {
                var b = file.Read();
                _ended = b < 0;
                return b;
            }

            if (_at >= _chunk.Length)
            {
                switch (source)
                {
                    case PsString text:
                        _chunk = text.Span.ToArray();
                        break;
                    case PsArray { Executable: true } procedure:
                        machine.Exec(procedure);
                        _chunk = machine.Pop() is PsString next ? next.Span.ToArray() : [];
                        break;
                    default:
                        _chunk = [];
                        break;
                }

                _at = 0;
                if (_chunk.Length == 0)
                {
                    _ended = true;
                    return -1;
                }
            }

            return _chunk[_at++];
        }
    }

    private sealed record ImageSpec(int Width, int Height, int Bits, Matrix Matrix, object[] Sources, int Components, double[] Decode, bool Mask, bool Polarity);

    private void DrawImage(ImageSpec spec)
    {
        if (spec.Width <= 0 || spec.Height <= 0 || (long)spec.Width * spec.Height > MaxPixels || spec.Bits is not (1 or 2 or 4 or 8 or 12 or 16))
        {
            throw new PsError("rangecheck");
        }

        var place = Inverse(spec.Matrix) * _g.Ctm;
        var all = new Rect(0, 0, spec.Width, spec.Height);
        (byte[], int, int, int, int, bool, bool, Avalonia.Media.Color)? key = spec.Sources is [PsString fixedText] && _g.Indexed is null
            ? (fixedText.Buffer, fixedText.Start, fixedText.Length, spec.Width, spec.Height, spec.Mask, spec.Polarity, _g.Color)
            : null;
        if (key is { } known && _made.TryGetValue(known, out var made))
        {
            Place(made, place, all);
            return;
        }

        var readers = spec.Sources.Select(s => new Samples(this, s)).ToArray();
        var separate = readers.Length > 1;
        var pixels = new byte[spec.Width * spec.Height * 4];
        var values = new double[spec.Components];
        var max = (1 << spec.Bits) - 1;
        var indexed = _g.Indexed;
        var color = _g.Color;

        // Cada fila empieza en un byte nuevo.
        var bitReaders = readers.Select(r => new BitReader(r, spec.Bits)).ToArray();
        for (var y = 0; y < spec.Height; y++)
        {
            foreach (var bits in bitReaders)
            {
                bits.NewRow();
            }

            for (var x = 0; x < spec.Width; x++)
            {
                for (var c = 0; c < spec.Components; c++)
                {
                    var raw = bitReaders[separate ? c : 0].Next();
                    if (raw < 0)
                    {
                        raw = 0;
                    }

                    var low = spec.Decode.Length > 2 * c + 1 ? spec.Decode[2 * c] : 0;
                    var high = spec.Decode.Length > 2 * c + 1 ? spec.Decode[2 * c + 1] : indexed is not null ? max : 1;
                    values[c] = low + raw * (high - low) / max;
                }

                var o = (y * spec.Width + x) * 4;
                if (spec.Mask)
                {
                    var paint = values[0] >= 0.5 == spec.Polarity;
                    (pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]) = (color.B, color.G, color.R, paint ? (byte)255 : (byte)0);
                    continue;
                }

                var (r, g, b) = Rgb(values, spec.Components, indexed);
                (pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]) = (b, g, r, 255);
            }
        }

        var bitmap = new WriteableBitmap(new PixelSize(spec.Width, spec.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using (var locked = bitmap.Lock())
        {
            System.Runtime.InteropServices.Marshal.Copy(pixels, 0, locked.Address, pixels.Length);
        }

        _owned.Add(bitmap);
        if (key is { } fresh && _made.Count < 4096)
        {
            _made[fresh] = bitmap;
        }

        Place(bitmap, place, all);
    }

    /// <summary>Una imagen que se amplía se ve con sus muestras como cuadros, como en PostScript; al reducirla se suaviza.</summary>
    private void Place(Bitmap bitmap, Matrix place, Rect all)
    {
        var enlarged = Math.Abs(place.M11 * place.M22 - place.M12 * place.M21) > 1;
        Paint(c =>
        {
            using (c.PushTransform(place))
            using (c.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = enlarged ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality }))
            {
                c.DrawImage(bitmap, all, all);
            }
        });
    }

    private (byte R, byte G, byte B) Rgb(double[] v, int components, PsArray? indexed)
    {
        static byte B(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
        if (indexed is not null && indexed.Length > 3 && indexed[3] is PsString table)
        {
            var baseComponents = Components(indexed[1]);
            var start = (int)v[0] * baseComponents;
            if (start + baseComponents > table.Length)
            {
                return (0, 0, 0);
            }

            var entry = table.Span.Slice(start, baseComponents).ToArray().Select(b => b / 255.0).ToArray();
            return Rgb(entry, baseComponents, null);
        }

        if (_g.Space == "Separation")
        {
            var gray = B(1 - v[0]);
            return (gray, gray, gray);
        }

        return components switch
        {
            1 => (B(v[0]), B(v[0]), B(v[0])),
            3 => (B(v[0]), B(v[1]), B(v[2])),
            4 => (B(1 - Math.Min(1, v[0] + v[3])), B(1 - Math.Min(1, v[1] + v[3])), B(1 - Math.Min(1, v[2] + v[3]))),
            _ => (B(v[0]), B(v[0]), B(v[0])),
        };
    }

    private sealed class BitReader(Samples source, int bits)
    {
        private int _buffer;
        private int _count;

        public void NewRow() => _count = 0;

        public int Next()
        {
            if (bits == 16)
            {
                var high = source.Read();
                var low = source.Read();
                return high < 0 ? -1 : (high << 8) | Math.Max(low, 0);
            }

            while (_count < bits)
            {
                var b = source.Read();
                if (b < 0)
                {
                    return -1;
                }

                _buffer = (_buffer << 8) | b;
                _count += 8;
            }

            _count -= bits;
            return (_buffer >> _count) & ((1 << bits) - 1);
        }
    }

    private ImageSpec FromDictionary(PsDict d, bool mask)
    {
        var width = d.Find("Width") is { } w ? (int)ToReal(w) : throw new PsError("undefined");
        var height = d.Find("Height") is { } h ? (int)ToReal(h) : throw new PsError("undefined");
        var bits = mask ? 1 : d.Find("BitsPerComponent") is { } b ? (int)ToReal(b) : 8;
        var matrix = d.Find("ImageMatrix") is PsArray m ? ToMatrix(m) : Matrix.Identity;
        var decode = d.Find("Decode") is PsArray de ? de.All().Select(ToReal).ToArray() : [];
        var components = mask ? 1 : _g.Components;
        var source = d.Find("DataSource") ?? throw new PsError("undefined");
        var sources = d.Find("MultipleDataSources") is true && source is PsArray many ? many.All().ToArray() : [source];
        // En una máscara pinta la muestra que se decodifica como 0.
        return new ImageSpec(width, height, bits, matrix, sources, components, decode, mask, Polarity: false);
    }

    private void ImageOperators()
    {
        Define("image", m =>
        {
            if (m.Peek() is PsDict d)
            {
                m.Pop();
                m.DrawImage(m.FromDictionary(d, mask: false));
                return;
            }

            var source = m.Pop();
            var matrix = ToMatrix(m.Pop<PsArray>());
            var bits = m.Int();
            var height = m.Int();
            var width = m.Int();
            m.GSave();
            m.SetColorSpace(new PsName("DeviceGray", false));
            try
            {
                m.DrawImage(new ImageSpec(width, height, bits, matrix, [source], 1, [], false, false));
            }
            finally
            {
                m.GRestore();
            }
        });
        Define("imagemask", m =>
        {
            if (m.Peek() is PsDict d)
            {
                m.Pop();
                m.DrawImage(m.FromDictionary(d, mask: true));
                return;
            }

            var source = m.Pop();
            var matrix = ToMatrix(m.Pop<PsArray>());
            var polarity = m.Bool();
            var height = m.Int();
            var width = m.Int();
            m.DrawImage(new ImageSpec(width, height, 1, matrix, [source], 1, [], true, polarity));
        });
        Define("colorimage", m =>
        {
            var components = m.Int();
            var multiple = m.Bool();
            var sources = new object[multiple ? components : 1];
            for (var i = sources.Length - 1; i >= 0; i--)
            {
                sources[i] = m.Pop();
            }

            var matrix = ToMatrix(m.Pop<PsArray>());
            var bits = m.Int();
            var height = m.Int();
            var width = m.Int();
            m.GSave();
            m.SetColorSpace(new PsName(components switch
            {
                3 => "DeviceRGB",
                4 => "DeviceCMYK",
                _ => "DeviceGray",
            }, false));
            try
            {
                m.DrawImage(new ImageSpec(width, height, bits, matrix, sources, components, [], false, false));
            }
            finally
            {
                m.GRestore();
            }
        });
    }
}
