using System.Buffers.Binary;
using System.IO.Compression;

namespace TeXSync.Model;

/// <summary>Escribe imágenes PNG.</summary>
public static class Png
{
    /// <summary>Un PNG con esos píxeles.</summary>
    /// <param name="rgba">Rojo, verde, azul y opacidad de cada uno, por filas.</param>
    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba)
    {
        // Sin transparencia basta con tres bytes por píxel.
        var size = 3;
        for (var i = 3; i < rgba.Length; i += 4)
        {
            if (rgba[i] < byte.MaxValue)
            {
                size = 4;
                break;
            }
        }

        // Cada fila empieza por su filtro: el 1 guarda la diferencia con el píxel de la izquierda.
        var lines = new byte[height * (1 + (width * size))];
        for (var (y, at) = (0, 0); y < height; y++)
        {
            lines[at++] = 1;
            for (var x = 0; x < width; x++)
            {
                var from = ((y * width) + x) * 4;
                for (var c = 0; c < size; c++)
                {
                    lines[at++] = (byte)(rgba[from + c] - (x > 0 ? rgba[from + c - 4] : 0));
                }
            }
        }

        using var packed = new MemoryStream();
        using (var zip = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            zip.Write(lines);
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, (byte)(size == 4 ? 6 : 2));
        using var png = new MemoryStream();
        png.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        Chunk("IHDR"u8, header);
        Chunk("IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        Chunk("IEND"u8, []);
        return png.ToArray();

        void Chunk(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data) => png.Write(Block(name, data));
    }

    /// <summary>Tras la firma y el bloque <c>IHDR</c>.</summary>
    private const int HeaderEnd = 33;

    private static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.Length > HeaderEnd && bytes.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);

    /// <summary>Un PNG con un bloque más, detrás de su cabecera; lo que no es un PNG queda igual.</summary>
    internal static byte[] With(byte[] png, ReadOnlySpan<byte> name, ReadOnlySpan<byte> data) =>
        IsPng(png) ? [.. png.AsSpan(0, HeaderEnd), .. Block(name, data), .. png.AsSpan(HeaderEnd)] : png;

    /// <summary>Los datos del primer bloque con ese nombre que empiezan así; vacío si no hay ninguno.</summary>
    internal static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> png, ReadOnlySpan<byte> name, ReadOnlySpan<byte> start)
    {
        for (var at = 8; IsPng(png) && at + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[at..]);
            var own = png.Slice(at + 4, 4);
            if (length < 0 || length > png.Length - at - 12 || own.SequenceEqual("IEND"u8))
            {
                break;
            }

            var data = png.Slice(at + 8, length);
            if (own.SequenceEqual(name) && data.StartsWith(start))
            {
                return data;
            }

            at += length + 12;
        }

        return [];
    }

    private static byte[] Block(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
    {
        var block = new byte[data.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(block, data.Length);
        name.CopyTo(block.AsSpan(4));
        data.CopyTo(block.AsSpan(8));
        BinaryPrimitives.WriteUInt32BigEndian(block.AsSpan(data.Length + 8), Crc(block.AsSpan(4, data.Length + 4)));
        return block;
    }

    private static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(n =>
    {
        var crc = (uint)n;
        for (var i = 0; i < 8; i++)
        {
            crc = (crc >> 1) ^ ((crc & 1) * 0xEDB88320);
        }

        return crc;
    })];

    /// <summary>La suma de comprobación de los bloques de un PNG.</summary>
    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc = (crc >> 8) ^ Table[(byte)(crc ^ b)];
        }

        return ~crc;
    }
}
