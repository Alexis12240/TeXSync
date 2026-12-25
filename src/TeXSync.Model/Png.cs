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

        void Chunk(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
        {
            var chunk = new byte[data.Length + 12];
            BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
            name.CopyTo(chunk.AsSpan(4));
            data.CopyTo(chunk.AsSpan(8));
            BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(data.Length + 8), Crc(chunk.AsSpan(4, data.Length + 4)));
            png.Write(chunk);
        }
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
    internal static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc = (crc >> 8) ^ Table[(byte)(crc ^ b)];
        }

        return ~crc;
    }
}
