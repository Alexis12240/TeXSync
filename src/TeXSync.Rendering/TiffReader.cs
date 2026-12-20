using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering;

/// <summary>
/// Lee TIFF y BigTIFF en cualquier sistema: en blanco y negro, grises, paleta, RGB, CMYK e YCbCr, por tiras o teselas,
/// juntos o por planos, sin comprimir o con LZW, Deflate, PackBits, JPEG o las compresiones de fax. De un archivo con
/// varias páginas muestra la primera, como Word.
/// </summary>
internal sealed class TiffReader
{
    /// <summary>Puntos como mucho: más que una página A3 a 600 ppp. Un tamaño mayor es casi siempre un archivo dañado.</summary>
    private const long Limit = 100_000_000;

    private readonly byte[] _data;

    /// <summary>Números con el byte alto delante («MM»).</summary>
    private readonly bool _big;
    private readonly Dictionary<int, (int Type, long Count, long Offset)> _tags = [];

    private TiffReader(byte[] data)
    {
        _data = data;
        _big = data[0] == 'M';
        var wide = Number(2, 2) == 43;
        var at = wide ? Number(8, 8) : Number(4, 4);
        var count = Number(at, wide ? 8 : 2);
        at += wide ? 8 : 2;
        for (var i = 0L; i < Math.Min(count, 4096); i++, at += wide ? 20 : 12)
        {
            var (type, values, place) = ((int)Number(at + 2, 2), Number(at + 4, wide ? 8 : 4), at + (wide ? 12 : 8));
            if (values > 0 && values <= data.Length)
            {
                // Un valor que cabe va en la propia etiqueta.
                _tags.TryAdd((int)Number(at, 2), (type, values, Size(type) * values <= (wide ? 8 : 4) ? place : Number(place, wide ? 8 : 4)));
            }
        }
    }

    public static bool IsTiff(ReadOnlySpan<byte> bytes) =>
        bytes.Length > 8 && ((bytes[0] == 'I' && bytes[1] == 'I' && bytes[2] is 42 or 43 && bytes[3] == 0)
            || (bytes[0] == 'M' && bytes[1] == 'M' && bytes[2] == 0 && bytes[3] is 42 or 43));

    /// <summary>La imagen, o <c>null</c> si usa una variante que no se entiende.</summary>
    public static Bitmap? Read(byte[] bytes)
    {
        var tiff = new TiffReader(bytes);
        var (width, height) = (tiff.Value(256, 0), tiff.Value(257, 0));
        return width is <= 0 or > Limit || height is <= 0 or > Limit || width * height > Limit ? null : tiff.Read((int)width, (int)height);
    }

    /// <summary>El tamaño al que se imprime, en píxeles a 96 por pulgada.</summary>
    public static Size SizeOf(byte[] bytes, Bitmap picture)
    {
        var tiff = new TiffReader(bytes);
        var sideways = tiff.Value(274, 1) is >= 5 and <= 8;
        return new Size(picture.PixelSize.Width * 96 / tiff.Resolution(sideways ? 283 : 282), picture.PixelSize.Height * 96 / tiff.Resolution(sideways ? 282 : 283));
    }

    private Bitmap? Read(int width, int height)
    {
        var compression = (int)Value(259, 1);
        var samples = (int)Value(277, 1);
        var bits = (int)Value(258, 1);
        var color = (int)Value(262, samples >= 3 ? 2 : 1);
        var real = Value(339, 1) == 3;
        var predictor = Value(317, 1);
        var planes = Value(284, 1) == 2 ? samples : 1;
        if (compression == 6)
        {
            return OldJpeg();
        }

        if (samples is < 1 or > 16 || (long)width * height * samples > Limit * 4 || color is not (0 or 1 or 2 or 3 or 5 or 6) || samples < Channels(color)
            || bits is not (1 or 2 or 4 or 8 or 16 or 32) || Values(258).Any(b => b != bits) || (real && bits != 32)
            || predictor is not (1 or 2) || (predictor == 2 && bits is not (8 or 16))
            || (compression is 2 or 3 or 4 && bits * samples != 1) || (compression == 7 && (bits != 8 || (planes > 1 && color != 2))))
        {
            return null;
        }

        var tiled = _tags.ContainsKey(324);
        var (chunkWidth, chunkHeight) = tiled ? (Value(322, 0), Value(323, 0)) : (width, Math.Min(Value(278, height), height));
        if (chunkWidth is <= 0 or > int.MaxValue / 8 || chunkHeight is <= 0 or > int.MaxValue / 8 || chunkWidth * chunkHeight * samples > Limit * 4)
        {
            return null;
        }

        var (offsets, lengths) = (Values(tiled ? 324 : 273), Values(tiled ? 325 : 279));
        var each = samples / planes;
        var (across, down) = ((int)((width + chunkWidth - 1) / chunkWidth), (int)((height + chunkHeight - 1) / chunkHeight));
        var (subX, subY) = color == 6 && compression != 7 && planes == 1 && bits == 8
            ? ((int)Math.Clamp(Value(530, 2), 1, 4), (int)Math.Clamp(Value(530, 2, 1), 1, 4)) : (1, 1);
        var pixels = new byte[(long)width * height * samples];
        var found = false;
        for (var i = 0; i < offsets.Length && i < (long)across * down * planes; i++)
        {
            var (plane, index) = Math.DivRem(i, across * down);
            var (left, top) = (index % across * (int)chunkWidth, index / across * (int)chunkHeight);
            var rows = tiled ? (int)chunkHeight : (int)Math.Min(chunkHeight, height - top);
            if (offsets[i] <= 0 || offsets[i] >= _data.Length)
            {
                continue;
            }

            var length = Math.Min(i < lengths.Length && lengths[i] > 0 ? lengths[i] : int.MaxValue, _data.Length - offsets[i]);
            var chunk = _data.AsSpan((int)offsets[i], (int)length).ToArray();
            var values = compression == 7 ? Jpeg(chunk, color, each, (int)chunkWidth, rows)
                : subX * subY > 1 ? Subsampled(chunk, compression, (int)chunkWidth, rows, subX, subY)
                : Samples(chunk, compression, (int)chunkWidth, rows, bits, each, predictor == 2, color == 3, real);
            if (values is null)
            {
                return null;
            }

            found = true;
            for (var y = 0; y < rows && top + y < height; y++)
            {
                for (var x = 0; x < chunkWidth && left + x < width; x++)
                {
                    var (from, to) = ((int)((y * chunkWidth) + x) * each, (((((top + y) * width) + left + x) * samples) + plane));
                    for (var s = 0; s < each; s++)
                    {
                        pixels[to + s] = values[from + s];
                    }
                }
            }
        }

        // El lector de JPEG ya da los colores en RGB.
        return found ? ToBitmap(pixels, width, height, samples, color == 6 && compression == 7 ? 2 : color, bits) : null;
    }

    private static int Channels(int color) => color switch { 2 or 6 => 3, 5 => 4, _ => 1 };

    // ---- Etiquetas

    private static int Size(int type) => type switch { 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 or 16 or 17 or 18 => 8, _ => 1 };

    private long Number(long at, int size)
    {
        if (at < 0 || at > _data.Length - size)
        {
            return 0;
        }

        var span = _data.AsSpan((int)at, size);
        return size switch
        {
            1 => span[0],
            2 => _big ? BinaryPrimitives.ReadUInt16BigEndian(span) : BinaryPrimitives.ReadUInt16LittleEndian(span),
            4 => _big ? BinaryPrimitives.ReadUInt32BigEndian(span) : BinaryPrimitives.ReadUInt32LittleEndian(span),
            _ => _big ? BinaryPrimitives.ReadInt64BigEndian(span) : BinaryPrimitives.ReadInt64LittleEndian(span),
        };
    }

    private long Value(int tag, long missing, int index = 0) =>
        _tags.TryGetValue(tag, out var entry) && index < entry.Count ? Number(entry.Offset + ((long)index * Size(entry.Type)), Size(entry.Type)) : missing;

    private long[] Values(int tag) =>
        _tags.TryGetValue(tag, out var entry) ? [.. Enumerable.Range(0, (int)entry.Count).Select(i => Value(tag, 0, i))] : [];

    /// <summary>Puntos por pulgada de una etiqueta de resolución (una fracción), o 96 si no lo dice.</summary>
    private double Resolution(int tag)
    {
        if (!_tags.TryGetValue(tag, out var entry) || Value(296, 2) is not (2 or 3) || Number(entry.Offset + 4, 4) is not (> 0 and var below))
        {
            return 96;
        }

        var value = Number(entry.Offset, 4) / (double)below * (Value(296, 2) == 3 ? 2.54 : 1);
        return value is >= 10 and <= 10_000 ? value : 96;
    }

    // ---- Compresiones

    /// <summary>Los datos de un trozo sin comprimir, con ceros en lo que falte; <c>null</c> si no se entiende su compresión.</summary>
    private byte[]? Unpack(byte[] chunk, int compression, int size, int width, int rows)
    {
        if (Value(266, 1) == 2)
        {
            // El primer punto va en el bit más bajo.
            for (var i = 0; i < chunk.Length; i++)
            {
                chunk[i] = (byte)(((chunk[i] * 0x0202020202UL) & 0x010884422010UL) % 1023);
            }
        }

        var result = new byte[size];
        switch (compression)
        {
            case 1:
                chunk.AsSpan(0, Math.Min(size, chunk.Length)).CopyTo(result);
                return result;
            case 2 or 3 or 4:
                return FaxDecoder.Decode(chunk, width, rows, compression, compression == 3 && (Value(292, 0) & 1) != 0);
            case 5 when chunk.Length < 2 || chunk[0] != 0 || (chunk[1] & 1) == 0: // La otra es la variante antigua, con los bits al revés.
                Lzw(chunk, result);
                return result;
            case 8 or 32946:
                Inflate(chunk, result);
                return result;
            case 32773:
                PackBits(chunk, result);
                return result;
            default:
                return null;
        }
    }

    private static void Inflate(byte[] chunk, byte[] result)
    {
        using var stream = new ZLibStream(new MemoryStream(chunk), CompressionMode.Decompress);
        try
        {
            stream.ReadAtLeast(result, result.Length, throwOnEndOfStream: false);
        }
        catch (InvalidDataException)
        {
            // Dañado: vale lo leído hasta aquí.
        }
    }

    private static void PackBits(byte[] chunk, byte[] result)
    {
        for (int i = 0, at = 0; i < chunk.Length && at < result.Length;)
        {
            var header = (sbyte)chunk[i++];
            if (header >= 0)
            {
                var count = Math.Min(header + 1, Math.Min(chunk.Length - i, result.Length - at));
                chunk.AsSpan(i, count).CopyTo(result.AsSpan(at));
                (i, at) = (i + count, at + count);
            }
            else if (header != -128 && i < chunk.Length)
            {
                var count = Math.Min(1 - header, result.Length - at);
                result.AsSpan(at, count).Fill(chunk[i++]);
                at += count;
            }
        }
    }

    private static void Lzw(byte[] chunk, byte[] result)
    {
        const int Clear = 256, End = 257;

        // Cada código es un trozo ya escrito del resultado: dónde empieza y cuánto mide.
        var (starts, lengths) = (new int[4096], new int[4096]);
        var (next, width, at) = (End + 1, 9, 0);
        for (var position = 0L; position + width <= chunk.Length * 8L && at < result.Length;)
        {
            var index = (int)(position >> 3);
            var bits = (chunk[index] << 16) | ((index + 1 < chunk.Length ? chunk[index + 1] : 0) << 8) | (index + 2 < chunk.Length ? chunk[index + 2] : 0);
            var code = (bits >> (24 - (int)(position & 7) - width)) & ((1 << width) - 1);
            position += width;
            if (code == Clear)
            {
                (next, width) = (End + 1, 9);
                continue;
            }

            if (code == End || code >= next)
            {
                break;
            }

            var (start, length) = (at, 1);
            if (code < Clear)
            {
                result[at++] = (byte)code;
            }
            else
            {
                length = lengths[code];
                for (var i = 0; i < length && at < result.Length; i++)
                {
                    result[at++] = result[starts[code] + i];
                }
            }

            // Este código abre una entrada: lo que acaba de escribir y el byte que vendrá detrás.
            if (next < starts.Length)
            {
                (starts[next], lengths[next]) = (start, length + 1);
                next++;
            }

            width = next switch { >= 2048 => 12, >= 1024 => 11, >= 512 => 10, _ => 9 };
        }
    }

    /// <summary>Un trozo en JPEG como muestras de 8 bits; sus tablas pueden ir aparte, comunes a todos.</summary>
    private byte[] Jpeg(byte[] chunk, int color, int each, int width, int rows)
    {
        var tables = _tags.TryGetValue(347, out var entry) && entry.Count > 4 && entry.Offset + entry.Count <= _data.Length
            ? _data.AsSpan((int)entry.Offset + 2, (int)entry.Count - 4) : [];

        // La marca de Adobe dice si los colores van como RGB (0) o YCbCr (1): sin ella, el lector lo adivina.
        ReadOnlySpan<byte> adobe = each == 3 ? [0xFF, 0xEE, 0, 14, .. "Adobe"u8, 0, 100, 0, 0, 0, 0, (byte)(color == 6 ? 1 : 0)] : [];
        using var bitmap = new Bitmap(new MemoryStream([0xFF, 0xD8, .. adobe, .. tables, .. chunk.AsSpan(Math.Min(2, chunk.Length))]));
        var size = bitmap.PixelSize;
        var decoded = new byte[size.Width * size.Height * 4];
        var handle = GCHandle.Alloc(decoded, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), handle.AddrOfPinnedObject(), decoded.Length, size.Width * 4);
        }
        finally
        {
            handle.Free();
        }

        var red = bitmap.Format == PixelFormat.Rgba8888 ? 0 : 2;
        var result = new byte[width * rows * each];
        for (var y = 0; y < Math.Min(rows, size.Height); y++)
        {
            for (var x = 0; x < Math.Min(width, size.Width); x++)
            {
                var (from, to) = (((y * size.Width) + x) * 4, ((y * width) + x) * each);
                for (var c = 0; c < Math.Min(each, 3); c++)
                {
                    result[to + c] = decoded[from + Math.Abs(red - c)];
                }
            }
        }

        return result;
    }

    /// <summary>La compresión JPEG antigua, cuando el archivo lleva dentro un JPEG entero.</summary>
    private Bitmap? OldJpeg()
    {
        var (start, length) = (Value(513, 0), Value(514, 0));
        return start <= 0 || length <= 4 || start > _data.Length - length ? null : new Bitmap(new MemoryStream(_data, (int)start, (int)length, writable: false));
    }

    // ---- Muestras y colores

    /// <summary>Las muestras de un trozo en 8 bits cada una; las de una paleta, sin escalar.</summary>
    private byte[]? Samples(byte[] chunk, int compression, int width, int rows, int bits, int each, bool differences, bool indexes, bool real)
    {
        var perRow = width * each;
        var stride = (int)((((long)perRow * bits) + 7) / 8);
        if ((long)stride * rows > int.MaxValue || Unpack(chunk, compression, stride * rows, width, rows) is not { } raw)
        {
            return null;
        }

        var result = new byte[perRow * rows];
        Span<ushort> before = stackalloc ushort[each];
        for (var y = 0; y < rows; y++)
        {
            var row = raw.AsSpan(y * stride, stride);
            var output = result.AsSpan(y * perRow, perRow);
            switch (bits)
            {
                case 8:
                    row.CopyTo(output);
                    for (var x = each; differences && x < perRow; x++)
                    {
                        output[x] += output[x - each];
                    }

                    break;
                case 16:
                    before.Clear();
                    for (var x = 0; x < perRow; x++)
                    {
                        var value = _big ? BinaryPrimitives.ReadUInt16BigEndian(row[(x * 2)..]) : BinaryPrimitives.ReadUInt16LittleEndian(row[(x * 2)..]);
                        value += differences ? before[x % each] : (ushort)0;
                        before[x % each] = value;
                        output[x] = (byte)(value >> 8);
                    }

                    break;
                case 32:
                    for (var x = 0; x < perRow; x++)
                    {
                        var value = _big ? BinaryPrimitives.ReadUInt32BigEndian(row[(x * 4)..]) : BinaryPrimitives.ReadUInt32LittleEndian(row[(x * 4)..]);
                        var part = real ? BitConverter.UInt32BitsToSingle(value) * 255 : value >> 24;
                        output[x] = part >= 255 ? (byte)255 : part > 0 ? (byte)part : (byte)0;
                    }

                    break;
                default:
                    var mask = (1 << bits) - 1;
                    var scale = indexes ? 1 : 255 / mask;
                    for (var x = 0; x < perRow; x++)
                    {
                        var bit = x * bits;
                        output[x] = (byte)(((row[bit >> 3] >> (8 - bits - (bit & 7))) & mask) * scale);
                    }

                    break;
            }
        }

        return result;
    }

    /// <summary>YCbCr con un color para varios puntos: cada grupo lleva sus luces y luego sus dos colores.</summary>
    private byte[]? Subsampled(byte[] chunk, int compression, int width, int rows, int subX, int subY)
    {
        var unit = (subX * subY) + 2;
        var stride = (width + subX - 1) / subX * unit;
        if (Unpack(chunk, compression, stride * ((rows + subY - 1) / subY), width, rows) is not { } raw)
        {
            return null;
        }

        var result = new byte[width * rows * 3];
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (group, to) = ((y / subY * stride) + (x / subX * unit), ((y * width) + x) * 3);
                result[to] = raw[group + (y % subY * subX) + (x % subX)];
                result[to + 1] = raw[group + unit - 2];
                result[to + 2] = raw[group + unit - 1];
            }
        }

        return result;
    }

    private Bitmap ToBitmap(byte[] pixels, int width, int height, int samples, int color, int bits)
    {
        var palette = color == 3 ? Values(320) : [];
        var shift = palette.Any(v => v > 255) ? 8 : 0; // Las paletas van en 16 bits, pero algunos programas las dejan en 8.
        var colors = 1 << Math.Min(bits, 8);
        var channels = Channels(color);
        var alpha = samples > channels ? (int)Value(338, 0) : 0; // 1, ya multiplicada en el color; 2, aparte.
        var orientation = Value(274, 1);
        var (outWidth, outHeight) = orientation is >= 5 and <= 8 ? (height, width) : (width, height);
        var result = new byte[width * height * 4];
        byte Painted(int plane, int index) => (plane * colors) + index < palette.Length ? (byte)(palette[(plane * colors) + index] >> shift) : (byte)0;
        static byte Byte(double value) => (byte)Math.Clamp(Math.Round(value), 0, 255);
        for (int y = 0, from = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++, from += samples)
            {
                var a = pixels[from];
                var (b, c, black) = (channels > 1 ? pixels[from + 1] : 0, channels > 1 ? pixels[from + 2] : 0, channels > 3 ? pixels[from + 3] : 0);
                var (red, green, blue) = color switch
                {
                    0 => ((byte)(255 - a), (byte)(255 - a), (byte)(255 - a)),
                    2 => (a, (byte)b, (byte)c),
                    3 => (Painted(0, a), Painted(1, a), Painted(2, a)),
                    5 => ((byte)((255 - a) * (255 - black) / 255), (byte)((255 - b) * (255 - black) / 255), (byte)((255 - c) * (255 - black) / 255)),
                    6 => (Byte(a + (1.402 * (c - 128))), Byte(a - (0.344136 * (b - 128)) - (0.714136 * (c - 128))), Byte(a + (1.772 * (b - 128)))),
                    _ => (a, a, a),
                };
                var (toX, toY) = orientation switch
                {
                    2 => (width - 1 - x, y),
                    3 => (width - 1 - x, height - 1 - y),
                    4 => (x, height - 1 - y),
                    5 => (y, x),
                    6 => (height - 1 - y, x),
                    7 => (height - 1 - y, width - 1 - x),
                    8 => (y, width - 1 - x),
                    _ => (x, y),
                };
                var to = ((toY * outWidth) + toX) * 4;
                var opacity = alpha is 1 or 2 ? pixels[from + channels] : (byte)255;
                var part = alpha == 2 ? opacity : 255;
                result[to] = (byte)Math.Min(((blue * part) + 127) / 255, opacity);
                result[to + 1] = (byte)Math.Min(((green * part) + 127) / 255, opacity);
                result[to + 2] = (byte)Math.Min(((red * part) + 127) / 255, opacity);
                result[to + 3] = opacity;
            }
        }

        var handle = GCHandle.Alloc(result, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(), new PixelSize(outWidth, outHeight), new Vector(96, 96), outWidth * 4);
        }
        finally
        {
            handle.Free();
        }
    }
}
