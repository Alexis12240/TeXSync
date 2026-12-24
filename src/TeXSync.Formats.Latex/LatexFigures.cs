using System.Buffers.Binary;

namespace TeXSync.Formats.Latex;

/// <summary>Busca en el disco las imágenes de <c>\includegraphics</c> y lee su tamaño.</summary>
internal static class LatexFigures
{
    /// <summary>Las que LaTeX incluye y TeXSync puede mostrar, en el orden en que LaTeX prueba las extensiones.</summary>
    private static readonly (string Extension, string ContentType)[] Formats = [(".pdf", "application/pdf"), (".png", "image/png"), (".jpg", "image/jpeg"), (".jpeg", "image/jpeg"), (".eps", "application/postscript"), (".ps", "application/postscript")];

    /// <summary>La imagen <paramref name="path"/> entre las que aún no están en el disco.</summary>
    public static (string ContentType, ReadOnlyMemory<byte> Bytes)? FindLoose(Dictionary<string, ReadOnlyMemory<byte>> loose, string path) =>
        loose.TryGetValue(path, out var bytes) && Formats.FirstOrDefault(f => path.EndsWith(f.Extension, StringComparison.OrdinalIgnoreCase)) is { ContentType: { } type } ? (type, bytes) : null;

    /// <summary>Las extensiones que se prueban con una imagen citada sin la suya.</summary>
    public static IEnumerable<string> Extensions => Formats.Select(f => f.Extension);

    /// <summary>La imagen <paramref name="path"/>, con o sin extensión, en la carpeta del archivo o las de <c>\graphicspath</c>.</summary>
    public static (string ContentType, ReadOnlyMemory<byte> Bytes)? Find(string? directory, IEnumerable<string> folders, string path)
    {
        try
        {
            return Locate(directory, folders, path) is var (contentType, file) ? (contentType, File.ReadAllBytes(file)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>¿Está la imagen? Una de otro equipo, que no se mira, cuenta como que sí.</summary>
    public static bool Exists(string directory, IEnumerable<string> folders, string path) => IsNetwork(path) || Locate(directory, folders, path) is not null;

    private static (string ContentType, string File)? Locate(string? directory, IEnumerable<string> folders, string path)
    {
        // Una ruta de red haría que abrir un .tex ajeno se conectase a otro equipo.
        if (directory is null || path.Length == 0 || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || IsNetwork(path))
        {
            return null;
        }

        foreach (var folder in folders.Prepend(string.Empty).Where(f => !IsNetwork(f)))
        {
            foreach (var (extension, contentType) in Formats)
            {
                var name = path.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? path : path + extension;
                try
                {
                    var file = Path.Combine(directory, folder, name);
                    if (File.Exists(file))
                    {
                        return (contentType, file);
                    }
                }
                catch (Exception exception) when (exception is ArgumentException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    public static string Extension(string contentType) => Formats.FirstOrDefault(f => f.ContentType == contentType, Formats[1]).Extension;

    private static bool IsNetwork(string path) => path.StartsWith("//", StringComparison.Ordinal) || path.StartsWith('\\');

    /// <summary>Tamaño en píxeles y puntos por pulgada de un PNG o JPEG (72 si no los dice, como LaTeX), de una página de un PDF (la primera si no se dice otra) o de la caja de un EPS.</summary>
    public static (double Width, double Height, double Dpi)? PixelSize(ReadOnlySpan<byte> b, int page = 1)
    {
        if (b.Length > 24 && b[0] == 0x89 && b[1] == 'P')
        {
            var dpi = 72d;
            for (var at = 8; at + 21 < b.Length;)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(b[at..]);
                var type = b.Slice(at + 4, 4);
                if (type.SequenceEqual("IDAT"u8) || length < 0 || length > b.Length)
                {
                    break;
                }

                if (type.SequenceEqual("pHYs"u8) && b[at + 16] == 1)
                {
                    dpi = Math.Round(BinaryPrimitives.ReadInt32BigEndian(b[(at + 8)..]) * 0.0254);
                }

                at += length + 12;
            }

            return Valid(BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..]), dpi);
        }

        if (b.Length > 20 && b[0] == 0xFF && b[1] == 0xD8)
        {
            var dpi = 72d;
            for (var at = 2; at + 9 < b.Length && b[at] == 0xFF;)
            {
                var marker = b[at + 1];
                if (marker == 0xE0 && at + 14 < b.Length && b[(at + 4)..].StartsWith("JFIF"u8) && b[at + 11] is 1 or 2)
                {
                    dpi = BinaryPrimitives.ReadUInt16BigEndian(b[(at + 12)..]) * (b[at + 11] == 2 ? 2.54 : 1);
                }

                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                {
                    return Valid(BinaryPrimitives.ReadUInt16BigEndian(b[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(at + 5)..]), dpi);
                }

                at += 2 + BinaryPrimitives.ReadUInt16BigEndian(b[(at + 2)..]);
            }
        }

        if (EpsSize.IsEps(b))
        {
            return EpsSize.Read(b) is var (boxWidth, boxHeight) ? Valid(boxWidth, boxHeight, 72) : null;
        }

        return PdfPageSize.IsPdf(b) && PdfPageSize.Read(b, page) is var (width, height) ? Valid(width, height, 72) : null;
    }

    private static (double, double, double)? Valid(double width, double height, double dpi) =>
        width > 0 && height > 0 ? (width, height, dpi >= 1 ? dpi : 72) : null;
}
