using System.IO.Compression;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering.PostScript;

/// <summary>Los filtros de PostScript que decodifican datos: los que usan las imágenes de las figuras.</summary>
internal static class PsFilters
{
    public static PsFile Open(string name, PsFile source) => name switch
    {
        "ASCIIHexDecode" => new AsciiHexFilter(source),
        "ASCII85Decode" => new Ascii85Filter(source),
        "RunLengthDecode" => new RunLengthFilter(source),
        "FlateDecode" => new StreamFilter(new ZLibStream(new PsStream(source), CompressionMode.Decompress)),
        "LZWDecode" => new LzwFilter(source),
        "DCTDecode" => new DctFilter(source),
        "NullEncode" or "SubFileDecode" => source,
        _ => throw new PsError("undefined"),
    };
}

internal sealed class AsciiHexFilter(PsFile source) : PsFile
{
    private bool _done;

    public override int Read()
    {
        var high = -1;
        while (!_done)
        {
            var b = source.Read();
            if (b is -1 or '>')
            {
                _done = true;
                return high >= 0 ? high * 16 : -1;
            }

            var digit = PsSource.Hex(b);
            if (digit < 0)
            {
                continue;
            }

            if (high < 0)
            {
                high = digit;
            }
            else
            {
                return high * 16 + digit;
            }
        }

        return -1;
    }
}

internal sealed class Ascii85Filter(PsFile source) : PsFile
{
    private readonly Queue<byte> _ready = new();
    private bool _done;

    public override int Read()
    {
        if (_ready.Count == 0 && !_done)
        {
            Fill();
        }

        return _ready.Count > 0 ? _ready.Dequeue() : -1;
    }

    private void Fill()
    {
        Span<int> group = stackalloc int[5];
        var count = 0;
        while (count < 5)
        {
            var b = source.Read();
            if (b is -1 or '~')
            {
                if (b == '~')
                {
                    source.Read(); // El '>' final.
                }

                _done = true;
                break;
            }

            if (b == 'z' && count == 0)
            {
                for (var i = 0; i < 4; i++)
                {
                    _ready.Enqueue(0);
                }

                return;
            }

            if (b is >= '!' and <= 'u')
            {
                group[count++] = b - '!';
            }
        }

        if (count == 0)
        {
            return;
        }

        for (var i = count; i < 5; i++)
        {
            group[i] = 84;
        }

        long value = 0;
        foreach (var digit in group)
        {
            value = value * 85 + digit;
        }

        for (var i = 0; i < count - 1; i++)
        {
            _ready.Enqueue((byte)(value >> (24 - 8 * i)));
        }
    }
}

internal sealed class RunLengthFilter(PsFile source) : PsFile
{
    private int _repeat;
    private int _literal;
    private int _value;
    private bool _done;

    public override int Read()
    {
        while (!_done)
        {
            if (_repeat > 0)
            {
                _repeat--;
                return _value;
            }

            if (_literal > 0)
            {
                _literal--;
                return source.Read();
            }

            var length = source.Read();
            if (length is -1 or 128)
            {
                _done = true;
            }
            else if (length < 128)
            {
                _literal = length + 1;
            }
            else
            {
                _value = source.Read();
                _repeat = 257 - length;
            }
        }

        return -1;
    }
}

internal sealed class LzwFilter(PsFile source) : PsFile
{
    private readonly List<byte[]> _table = [];
    private readonly Queue<byte> _ready = new();
    private byte[]? _previous;
    private int _bits;
    private int _buffer;
    private int _width = 9;
    private bool _done;

    public override int Read()
    {
        if (_ready.Count == 0 && !_done)
        {
            Step();
        }

        return _ready.Count > 0 ? _ready.Dequeue() : -1;
    }

    private void Reset()
    {
        _table.Clear();
        for (var i = 0; i < 256; i++)
        {
            _table.Add([(byte)i]);
        }

        _table.Add([]);
        _table.Add([]);
        _width = 9;
        _previous = null;
    }

    private void Step()
    {
        if (_table.Count == 0)
        {
            Reset();
        }

        while (_bits < _width)
        {
            var b = source.Read();
            if (b < 0)
            {
                _done = true;
                return;
            }

            _buffer = (_buffer << 8) | b;
            _bits += 8;
        }

        var code = (_buffer >> (_bits - _width)) & ((1 << _width) - 1);
        _bits -= _width;
        if (code == 256)
        {
            Reset();
            return;
        }

        if (code == 257)
        {
            _done = true;
            return;
        }

        byte[] entry;
        if (code < _table.Count)
        {
            entry = _table[code];
            if (_previous is not null)
            {
                _table.Add([.. _previous, entry[0]]);
            }
        }
        else if (_previous is not null)
        {
            entry = [.. _previous, _previous[0]];
            _table.Add(entry);
        }
        else
        {
            _done = true;
            return;
        }

        foreach (var b in entry)
        {
            _ready.Enqueue(b);
        }

        _previous = entry;
        _width = _table.Count + 1 >= 2048 ? 12 : _table.Count + 1 >= 1024 ? 11 : _table.Count + 1 >= 512 ? 10 : 9;
        if (_table.Count >= 4096)
        {
            _done = true;
        }
    }
}

/// <summary>Un JPEG: se lee hasta su marca final y Skia lo convierte en muestras RGB o grises, como las da PostScript.</summary>
internal sealed class DctFilter(PsFile source) : PsFile
{
    private byte[]? _samples;
    private int _at;

    /// <summary>Se lee al usarlo, no al crearlo: entre medias el programa sigue hasta donde empiezan los datos.</summary>
    public override int Read()
    {
        _samples ??= Decode(Jpeg(), out _);
        return _at < _samples.Length ? _samples[_at++] : -1;
    }

    private byte[] Jpeg()
    {
        var jpeg = new List<byte>();
        var previous = -1;
        while (source.Read() is var b && b >= 0)
        {
            jpeg.Add((byte)b);
            if (previous == 0xFF && b == 0xD9)
            {
                break;
            }

            previous = b;
            if (jpeg.Count > 128_000_000)
            {
                throw new PsError("limitcheck");
            }
        }

        return [.. jpeg];
    }

    private static byte[] Decode(byte[] jpeg, out int components)
    {
        components = Gray(jpeg) ? 1 : 3;
        try
        {
            using var bitmap = new Bitmap(new MemoryStream(jpeg));
            var size = bitmap.PixelSize;
            var pixels = new byte[size.Width * size.Height * 4];
            unsafe
            {
                fixed (byte* first = pixels)
                {
                    bitmap.CopyPixels(new PixelRect(size), (nint)first, pixels.Length, size.Width * 4);
                }
            }

            var rgba = bitmap.Format == PixelFormats.Rgba8888;
            var samples = new byte[size.Width * size.Height * components];
            for (int i = 0, o = 0; i < pixels.Length; i += 4)
            {
                var (r, g, b) = rgba ? (pixels[i], pixels[i + 1], pixels[i + 2]) : (pixels[i + 2], pixels[i + 1], pixels[i]);
                if (components == 1)
                {
                    samples[o++] = r;
                }
                else
                {
                    samples[o++] = r;
                    samples[o++] = g;
                    samples[o++] = b;
                }
            }

            return samples;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
        {
            throw new PsError("ioerror", exception);
        }
    }

    /// <summary>Si el JPEG tiene un solo componente: su cabecera de cuadro (SOF) lo dice.</summary>
    private static bool Gray(byte[] jpeg)
    {
        for (var at = 2; at + 9 < jpeg.Length && jpeg[at] == 0xFF;)
        {
            var marker = jpeg[at + 1];
            var length = (jpeg[at + 2] << 8) | jpeg[at + 3];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return jpeg[at + 9] == 1;
            }

            at += 2 + length;
        }

        return false;
    }
}

internal sealed class StreamFilter(Stream stream) : PsFile
{
    public override int Read()
    {
        try
        {
            return stream.ReadByte();
        }
        catch (InvalidDataException)
        {
            return -1;
        }
    }

    public override void Close() => stream.Dispose();
}

/// <summary>Un archivo de PostScript visto como flujo de .NET, para descomprimirlo.</summary>
internal sealed class PsStream(PsFile file) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => file.Read(buffer.AsSpan(offset, count));

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
