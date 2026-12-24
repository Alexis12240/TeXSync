using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Formats.Latex;

/// <summary>Tamaño de una figura EPS: el de su caja, en los comentarios del principio o, si dicen <c>(atend)</c>, del final.</summary>
internal static partial class EpsSize
{
    private const int Window = 64 * 1024;

    public static bool IsEps(ReadOnlySpan<byte> bytes) => bytes.StartsWith("%!PS"u8) || bytes.StartsWith((ReadOnlySpan<byte>)[0xC5, 0xD0, 0xD3, 0xC6]);

    /// <summary>Ancho y alto en puntos (1/72 de pulgada), o <c>null</c> si no tiene caja.</summary>
    public static (double Width, double Height)? Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xC5, 0xD0, 0xD3, 0xC6]) && bytes.Length > 12)
        {
            // EPS de DOS: una cabecera binaria dice dónde va el PostScript.
            var start = BitConverter.ToInt32(bytes[4..]);
            var length = BitConverter.ToInt32(bytes[8..]);
            if (start < 0 || length < 0 || (long)start + length > bytes.Length)
            {
                return null;
            }

            bytes = bytes.Slice(start, length);
        }

        var head = Encoding.Latin1.GetString(bytes[..Math.Min(bytes.Length, Window)]);
        var tail = Encoding.Latin1.GetString(bytes[Math.Max(0, bytes.Length - Window)..]);
        return Box(head, "HiRes") ?? Box(head, string.Empty) ?? Box(tail, "HiRes") ?? Box(tail, string.Empty);
    }

    private static (double, double)? Box(string text, string kind)
    {
        foreach (Match match in BoundingBox().Matches(text))
        {
            if (match.Groups[1].Value != kind)
            {
                continue;
            }

            var sides = match.Groups[2].Value.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (sides.Length == 4 && sides.All(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
            {
                var n = sides.Select(s => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
                var (width, height) = (Math.Abs(n[2] - n[0]), Math.Abs(n[3] - n[1]));
                if (width > 0 && height > 0)
                {
                    return (width, height);
                }
            }
        }

        return null;
    }

    [GeneratedRegex(@"^%%(HiRes|)BoundingBox:[ \t]*([^\r\n]*)", RegexOptions.Multiline)]
    private static partial Regex BoundingBox();
}
