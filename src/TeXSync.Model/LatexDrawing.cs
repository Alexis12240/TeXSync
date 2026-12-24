using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace TeXSync.Model;

/// <summary>
/// El código de LaTeX del que sale una imagen (un diagrama de TikZ, una gráfica de pgfplots...). Viaja dentro del propio PNG,
/// así que Word y PowerPoint lo conservan sin saberlo y al volver a LaTeX se escribe el código y no la imagen.
/// </summary>
/// <param name="Code">Lo que se escribe en el documento.</param>
/// <param name="Preamble">Lo que necesita del preámbulo, una orden por elemento: paquetes, bibliotecas, estilos, colores y macros.</param>
/// <param name="Width">Ancho con el que sale, en puntos.</param>
/// <param name="Height">Alto con el que sale, en puntos.</param>
public sealed record LatexDrawing(string Code, string[] Preamble, double Width, double Height)
{
    private const string Keyword = "TeXSync-LaTeX";
    private const char Separator = '\u001E';

    /// <summary>El PNG con el código dentro, en un bloque de texto (<c>iTXt</c>) que los programas que no lo conocen dejan igual.</summary>
    public byte[] Embed(byte[] png)
    {
        ArgumentNullException.ThrowIfNull(png);
        if (!IsPng(png))
        {
            return png;
        }

        var text = string.Join(Separator, [Width.ToString("0.##", CultureInfo.InvariantCulture), Height.ToString("0.##", CultureInfo.InvariantCulture), Code, .. Preamble]);
        byte[] data = [.. Encoding.ASCII.GetBytes(Keyword), 0, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(text)];
        var chunk = new byte[data.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        "iTXt"u8.CopyTo(chunk.AsSpan(4));
        data.CopyTo(chunk, 8);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Crc(chunk.AsSpan(4, data.Length + 4)));
        return [.. png.AsSpan(0, HeaderEnd), .. chunk, .. png.AsSpan(HeaderEnd)];
    }

    /// <summary>El código que lleva dentro un PNG; <c>null</c> si no lleva ninguno.</summary>
    public static LatexDrawing? Read(ReadOnlySpan<byte> png)
    {
        if (!IsPng(png))
        {
            return null;
        }

        for (var at = 8; at + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png[at..]);
            if (length < 0 || length > png.Length - at - 12 || png.Slice(at + 4, 4).SequenceEqual("IEND"u8))
            {
                break;
            }

            var data = png.Slice(at + 8, length);
            if (png.Slice(at + 4, 4).SequenceEqual("iTXt"u8) && length > Keyword.Length + 5 && data.StartsWith(Encoding.ASCII.GetBytes(Keyword + "\0")))
            {
                var parts = Encoding.UTF8.GetString(data[(Keyword.Length + 5)..]).Split(Separator);
                return parts.Length >= 3 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var width) && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
                    ? new LatexDrawing(parts[2], parts[3..], width, height) : null;
            }

            at += length + 12;
        }

        return null;
    }

    /// <summary>Tras la firma y el bloque <c>IHDR</c>.</summary>
    private const int HeaderEnd = 33;

    private static bool IsPng(ReadOnlySpan<byte> bytes) => bytes.Length > HeaderEnd && bytes.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);

    /// <summary>La suma de comprobación de los bloques de un PNG.</summary>
    private static uint Crc(ReadOnlySpan<byte> bytes)
    {
        var crc = uint.MaxValue;
        foreach (var b in bytes)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc >> 1) ^ ((crc & 1) * 0xEDB88320);
            }
        }

        return ~crc;
    }
}
