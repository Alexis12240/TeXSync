using Avalonia.Media.Imaging;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Las imágenes del documento como mapas de bits, sea cual sea su formato.</summary>
public static class Pictures
{
    /// <summary>Lado mayor con que se dibuja un metarchivo: nítido al ampliar e imprimir, sin gastar memoria de más.</summary>
    internal const int Side = 2000;

    /// <summary>Convierte una imagen a PNG para los formatos que no admiten el suyo; <c>null</c> si no se puede leer (SVG, dañada).</summary>
    public static byte[]? ToPng(Resource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        using var bitmap = Decode(resource.Bytes.ToArray());
        if (bitmap is null)
        {
            return null;
        }

        using var output = new MemoryStream();
        bitmap.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }

    /// <summary>Un WMF con la cabecera «colocable», que dice su tamaño.</summary>
    internal static bool IsPlaceable(ReadOnlySpan<byte> bytes) => bytes.StartsWith((ReadOnlySpan<byte>)[0xD7, 0xCD, 0xC6, 0x9A]);

    internal static bool IsMetafile(ReadOnlySpan<byte> bytes) =>
        IsPlaceable(bytes)
        || (bytes.Length > 18 && bytes[0] is 1 or 2 && bytes[1..5].SequenceEqual((ReadOnlySpan<byte>)[0, 9, 0, 0]) && bytes[5] is 1 or 3)
        || (bytes.Length > 88 && bytes.StartsWith((ReadOnlySpan<byte>)[1, 0, 0, 0]) && bytes[40..44].SequenceEqual(" EMF"u8));

    /// <summary>
    /// La imagen, o <c>null</c> si no se sabe leer. Skia lee las fotos corrientes; en Windows, GDI+ los metarchivos y el
    /// TIFF; en los demás sistemas, los metarchivos los dibuja <see cref="MetafilePlayer"/>.
    /// </summary>
    internal static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            if (IsMetafile(bytes))
            {
                return GdiPicture.Draw(bytes) ?? MetafilePlayer.Draw(bytes);
            }

            return new Bitmap(new MemoryStream(bytes, writable: false));
        }
#pragma warning disable CA1031 // Una imagen ilegible o dañada se muestra como un marco vacío.
        catch (Exception)
#pragma warning restore CA1031
        {
            return GdiPicture.Draw(bytes);
        }
    }
}
