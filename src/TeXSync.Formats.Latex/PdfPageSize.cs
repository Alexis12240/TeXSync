using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace TeXSync.Formats.Latex;

/// <summary>
/// Tamaño de una página de un PDF (la primera, o la de <c>page=</c>), que es el que da LaTeX a la figura. Solo sigue el árbol de páginas hasta ella:
/// no interpreta su contenido, que lo dibuja <c>TeXSync.Rendering</c>.
/// </summary>
internal sealed partial class PdfPageSize
{
    private const int MaxInflated = 32_000_000;

    private readonly string _pdf;
    private readonly Dictionary<int, string> _objects = [];
    private int _inflated;

    private PdfPageSize(byte[] bytes)
    {
        _pdf = Encoding.Latin1.GetString(bytes); // Un carácter por byte.
        for (var at = 0; ObjectStart().Match(_pdf, at) is { Success: true } start;)
        {
            var from = start.Index + start.Length;
            var end = _pdf.IndexOf("endobj", from, StringComparison.Ordinal);
            end = end < 0 ? _pdf.Length : end;
            var stream = StreamStart().Match(_pdf, from, end - from) is { Success: true } data ? data.Index + data.Length : -1;
            var close = stream < 0 ? end : stream;
            var body = _pdf[from..close];
            _objects[int.Parse(start.Groups[1].ValueSpan, CultureInfo.InvariantCulture)] = body; // Vale el último: el PDF se edita añadiendo al final.
            at = close;
            if (stream >= 0)
            {
                // Lo que hay dentro no son objetos, aunque lo parezca.
                var finish = _pdf.IndexOf("endstream", stream, StringComparison.Ordinal);
                at = finish < 0 ? _pdf.Length : finish;
                if (ObjectStream().IsMatch(body))
                {
                    Unpack(body, bytes, stream, at);
                }
            }
        }
    }

    public static bool IsPdf(ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, 1024)].IndexOf("%PDF-"u8) >= 0;

    /// <summary>Ancho y alto en puntos de PDF (1/72 de pulgada), con el giro de la página; <c>null</c> si no se entiende.</summary>
    /// <param name="number">Página, desde 1.</param>
    public static (double Width, double Height)? Read(ReadOnlySpan<byte> bytes, int number = 1)
    {
        try
        {
            return new PdfPageSize(bytes.ToArray()).PageAt(Math.Max(number, 1) - 1);
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidDataException or IOException)
        {
            return null; // Dañado: la figura se conserva sin verse.
        }
    }

    private (double Width, double Height)? PageAt(int index)
    {
        // El catálogo puede estar repetido si el archivo se editó: vale el último.
        var catalog = Root().Matches(_pdf).Select(m => Object(m.Groups[1].Value)).LastOrDefault(o => o is not null) ?? _objects.Values.LastOrDefault(o => Catalog().IsMatch(o));
        var page = catalog is null ? null : Reference(catalog, "Pages");
        string? crop = null, media = null, rotate = null;
        for (var depth = 0; page is not null && depth < 64; depth++)
        {
            // La caja y el giro se heredan del grupo de páginas.
            crop = Box(page, "CropBox") ?? crop;
            media = Box(page, "MediaBox") ?? media;
            rotate = Rotation().Match(page) is { Success: true } turn ? turn.Groups[1].Value : rotate;
            if (Kids().Match(page) is not { Success: true } kids)
            {
                break;
            }

            // Se baja por el hijo que contiene la página buscada, saltando los grupos enteros por su /Count.
            string? next = null;
            foreach (Match kid in KidReference().Matches(kids.Groups[1].Value))
            {
                var child = Object(kid.Groups[1].Value);
                var count = child is not null && Kids().IsMatch(child) && Count().Match(child) is { Success: true } total
                    ? int.Parse(total.Groups[1].ValueSpan, CultureInfo.InvariantCulture)
                    : 1;
                if (index < count)
                {
                    next = child;
                    break;
                }

                index -= count;
            }

            page = next;
        }

        if (page is null || media is null)
        {
            return null;
        }

        var (left, bottom, right, top) = Sides(media);
        if (crop is not null && Sides(crop) is var (l, b, r, t))
        {
            (left, bottom, right, top) = (Math.Max(left, l), Math.Max(bottom, b), Math.Min(right, r), Math.Min(top, t));
        }

        var (width, height) = (right - left, top - bottom);
        return width <= 0 || height <= 0 ? null
            : rotate is not null && int.Parse(rotate, CultureInfo.InvariantCulture) % 180 != 0 ? (height, width) : (width, height);
    }

    private string? Object(string number) => _objects.GetValueOrDefault(int.Parse(number, CultureInfo.InvariantCulture));

    private string? Reference(string dictionary, string key) =>
        Regex.Match(dictionary, $@"/{key}\s+(\d+)\s+\d+\s+R", RegexOptions.CultureInvariant) is { Success: true } match ? Object(match.Groups[1].Value) : null;

    private string? Box(string dictionary, string key) =>
        Regex.Match(dictionary, $@"/{key}\s*(\[[^\]]*\])", RegexOptions.CultureInvariant) is { Success: true } direct ? direct.Groups[1].Value : Reference(dictionary, key);

    private static (double Left, double Bottom, double Right, double Top) Sides(string box)
    {
        var sides = Number().Matches(box).Select(m => double.Parse(m.ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
        return sides.Length != 4 ? throw new FormatException()
            : (Math.Min(sides[0], sides[2]), Math.Min(sides[1], sides[3]), Math.Max(sides[0], sides[2]), Math.Max(sides[1], sides[3]));
    }

    /// <summary>Desde PDF 1.5 los objetos pueden ir comprimidos juntos: primero sus números y posiciones y luego ellos.</summary>
    private void Unpack(string dictionary, byte[] bytes, int start, int end)
    {
        if (First().Match(dictionary) is not { Success: true } first || !dictionary.Contains("/FlateDecode", StringComparison.Ordinal))
        {
            return;
        }

        start += start < end && bytes[start] == '\r' ? 1 : 0;
        start += start < end && bytes[start] == '\n' ? 1 : 0;
        using var inflated = new ZLibStream(new MemoryStream(bytes, start, Math.Max(end - start, 0)), CompressionMode.Decompress);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        for (int read; (read = inflated.Read(chunk)) > 0;)
        {
            if ((_inflated += read) > MaxInflated)
            {
                throw new InvalidDataException(); // Un archivo hecho para agotar la memoria.
            }

            buffer.Write(chunk, 0, read);
        }

        var text = Encoding.Latin1.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        var origin = int.Parse(first.Groups[1].ValueSpan, CultureInfo.InvariantCulture);
        if (origin > text.Length)
        {
            return;
        }

        var index = Number().Matches(text[..origin]).Select(m => int.Parse(m.ValueSpan, CultureInfo.InvariantCulture)).ToArray();
        for (var i = 0; i + 1 < index.Length; i += 2)
        {
            var (from, to) = (origin + index[i + 1], i + 3 < index.Length ? origin + index[i + 3] : text.Length);
            if (from >= origin && from <= to && to <= text.Length)
            {
                _objects[index[i]] = text[from..to];
            }
        }
    }

    [GeneratedRegex(@"(?<!\d)(\d{1,9})\s+\d{1,5}\s+obj\b")]
    private static partial Regex ObjectStart();

    /// <summary>La palabra suelta tras el diccionario: también sale en nombres, como el de la fuente Bitstream Vera.</summary>
    [GeneratedRegex(@">>\s*stream(?=[\r\n])")]
    private static partial Regex StreamStart();

    [GeneratedRegex(@"/Type\s*/ObjStm\b")]
    private static partial Regex ObjectStream();

    [GeneratedRegex(@"/First\s+(\d{1,9})")]
    private static partial Regex First();

    [GeneratedRegex(@"/Root\s+(\d{1,9})\s+\d+\s+R")]
    private static partial Regex Root();

    [GeneratedRegex(@"/Type\s*/Catalog\b")]
    private static partial Regex Catalog();

    [GeneratedRegex(@"/Kids\s*\[([^\]]*)\]")]
    private static partial Regex Kids();

    [GeneratedRegex(@"(\d{1,9})\s+\d+\s+R")]
    private static partial Regex KidReference();

    [GeneratedRegex(@"/Count\s+(\d{1,9})")]
    private static partial Regex Count();

    [GeneratedRegex(@"/Rotate\s+(-?\d{1,5})")]
    private static partial Regex Rotation();

    [GeneratedRegex(@"[-+]?(?:\d+\.?\d*|\.\d+)")]
    private static partial Regex Number();
}
