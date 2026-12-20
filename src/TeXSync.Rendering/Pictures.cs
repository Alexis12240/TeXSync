using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Las imágenes del documento como mapas de bits, sea cual sea su formato.</summary>
public static class Pictures
{
    /// <summary>Lado mayor con que se dibuja un metarchivo o un SVG: nítido al ampliar e imprimir, sin gastar memoria de más.</summary>
    internal const int Side = 2000;

    /// <summary>Texto suavizado en grises: el de subpíxeles, propio de pantallas, deja bordes oscuros sobre un fondo transparente.</summary>
    internal static readonly TextOptions SmoothText = new() { TextRenderingMode = TextRenderingMode.Antialias };

    /// <summary>Convierte una imagen a PNG para los formatos que no admiten el suyo; <c>null</c> si no se puede leer (dañada).</summary>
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

    /// <summary>
    /// Un SVG, como su copia en PNG con el dibujo al lado: así lo ven también los programas que no lo entienden. Las demás
    /// imágenes, y un SVG que no se sabe dibujar, quedan como están.
    /// </summary>
    internal static Resource WithPixels(Resource resource) =>
        resource.ContentType == "image/svg+xml" && ToPng(resource) is { } png ? new Resource("image/png", png).WithVector(resource) : resource;

    /// <summary>Un trozo para pegar con sus SVG en esa forma.</summary>
    internal static Clipping WithPixels(Clipping clipping)
    {
        var all = clipping.Resources.Ids.ToImmutableDictionary(id => id, id => clipping.Resources.Find(id)!);
        var paired = all.Values.Select(r => r.Vector).ToHashSet(); // Los que ya tienen su copia.
        var alone = all.Where(r => r.Value.ContentType == "image/svg+xml" && !paired.Contains(r.Value)).ToList();
        return alone.Count == 0 ? clipping
            : clipping with { Resources = new ResourceSet(all.SetItems(alone.Select(r => KeyValuePair.Create(r.Key, WithPixels(r.Value))))) };
    }

    /// <summary>El tamaño al que se ve la imagen si nadie dice otro, en píxeles a 96 por pulgada.</summary>
    internal static Size NaturalSize(byte[] bytes, Bitmap picture) =>
        TiffReader.IsTiff(bytes) ? TiffReader.SizeOf(bytes, picture) : SvgPicture.IsSvg(bytes) && SvgPicture.SizeOf(bytes) is { } size ? size : picture.Size;

    /// <summary>Un WMF con la cabecera «colocable», que dice su tamaño.</summary>
    internal static bool IsPlaceable(ReadOnlySpan<byte> bytes) => bytes.StartsWith((ReadOnlySpan<byte>)[0xD7, 0xCD, 0xC6, 0x9A]);

    internal static bool IsMetafile(ReadOnlySpan<byte> bytes) =>
        IsPlaceable(bytes)
        || (bytes.Length > 18 && bytes[0] is 1 or 2 && bytes[1..5].SequenceEqual((ReadOnlySpan<byte>)[0, 9, 0, 0]) && bytes[5] is 1 or 3)
        || (bytes.Length > 88 && bytes.StartsWith((ReadOnlySpan<byte>)[1, 0, 0, 0]) && bytes[40..44].SequenceEqual(" EMF"u8));

    /// <summary>
    /// La imagen, o <c>null</c> si no se sabe leer. Skia lee las fotos corrientes; <see cref="TiffReader"/>,
    /// el TIFF, y <see cref="SvgPicture"/>, el SVG. Los metarchivos los dibuja GDI+ en Windows y <see cref="MetafilePlayer"/> en los
    /// demás sistemas. Siempre va a 96 puntos por pulgada: el tamaño que le corresponde lo da <see cref="NaturalSize"/>.
    /// </summary>
    internal static Bitmap? Decode(byte[] bytes)
    {
        try
        {
            if (IsMetafile(bytes))
            {
                return GdiPicture.Draw(bytes) ?? MetafilePlayer.Draw(bytes);
            }

            if (TiffReader.IsTiff(bytes))
            {
                return TiffReader.Read(bytes) ?? GdiPicture.Draw(bytes);
            }

            if (SvgPicture.IsSvg(bytes))
            {
                return SvgPicture.Draw(bytes);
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
