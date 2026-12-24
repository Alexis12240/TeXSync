using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media.Imaging;
using TeXSync.Rendering.PostScript;

namespace TeXSync.Rendering;

/// <summary>
/// Dibuja una figura EPS con el intérprete propio de PostScript (ADR-0032), sin Ghostscript. Si el programa no se entiende y
/// el archivo trae una vista previa (TIFF o WMF, en los EPS de DOS), se ve esa.
/// </summary>
internal static partial class EpsPicture
{
    private static ReadOnlySpan<byte> DosMagic => [0xC5, 0xD0, 0xD3, 0xC6];

    public static bool IsEps(ReadOnlySpan<byte> bytes) => bytes.StartsWith("%!PS"u8) || bytes.StartsWith(DosMagic);

    /// <summary>La figura recortada a su caja, con fondo transparente, o <c>null</c> si no se sabe dibujar.</summary>
    public static Bitmap? Draw(byte[] bytes)
    {
        var (start, end, preview) = (0, bytes.Length, (byte[]?)null);
        if (bytes.AsSpan().StartsWith(DosMagic) && bytes.Length >= 30)
        {
            // EPS de DOS: una cabecera dice dónde están el PostScript y la vista previa.
            start = BitConverter.ToInt32(bytes, 4);
            var length = BitConverter.ToInt32(bytes, 8);
            var (wmf, wmfLength, tiff, tiffLength) = (BitConverter.ToInt32(bytes, 12), BitConverter.ToInt32(bytes, 16), BitConverter.ToInt32(bytes, 20), BitConverter.ToInt32(bytes, 24));
            if (start < 0 || length < 0 || (long)start + length > bytes.Length)
            {
                return null;
            }

            end = start + length;
            preview = Slice(bytes, tiff, tiffLength) ?? Slice(bytes, wmf, wmfLength);
        }

        if (Box(bytes, start, end) is { } box)
        {
            var scale = Pictures.Side / Math.Max(box.Width, box.Height);
            var pixels = new PixelSize(Math.Max((int)Math.Round(box.Width * scale), 1), Math.Max((int)Math.Round(box.Height * scale), 1));
            if (PsMachine.Draw(bytes, start, end, box, pixels) is { } drawn)
            {
                return drawn;
            }
        }

        return preview is null ? null : Pictures.Decode(preview);
    }

    private static byte[]? Slice(byte[] bytes, int start, int length) =>
        start > 0 && length > 0 && (long)start + length <= bytes.Length ? bytes.AsSpan(start, length).ToArray() : null;

    /// <summary>La caja de la figura en puntos: <c>%%HiResBoundingBox</c> o <c>%%BoundingBox</c>, al principio o al final.</summary>
    internal static Rect? Box(byte[] bytes, int start, int end)
    {
        const int window = 64 * 1024;
        var head = Encoding.Latin1.GetString(bytes, start, Math.Min(end - start, window));
        var tailStart = Math.Max(start, end - window);
        var tail = Encoding.Latin1.GetString(bytes, tailStart, end - tailStart);
        return Find(head, "HiRes") ?? Find(head, string.Empty) ?? Find(tail, "HiRes") ?? Find(tail, string.Empty);
    }

    private static Rect? Find(string text, string kind)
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
                var box = new Rect(new Point(n[0], n[1]), new Point(n[2], n[3])).Normalize();
                if (box.Width > 0 && box.Height > 0)
                {
                    return box;
                }
            }
        }

        return null;
    }

    [GeneratedRegex(@"^%%(HiRes|)BoundingBox:[ \t]*([^\r\n]*)", RegexOptions.Multiline)]
    private static partial Regex BoundingBox();
}
