using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Las imágenes del documento como mapas de bits, sea cual sea su formato.</summary>
public static class Pictures
{
    /// <summary>Cada página de un PDF, en un PDF suyo; vacío si no se puede abrir.</summary>
    public static ImmutableArray<byte[]?> PagesOf(byte[] pdf)
    {
        using var file = PdfFile.Open(pdf, out _);
        return file is null ? [] : [.. Enumerable.Range(1, file.PageCount).Select(page => file.Extract(page))];
    }

    /// <summary>Lado mayor con que se dibuja un metarchivo o un SVG: nítido al ampliar e imprimir, sin gastar memoria de más.</summary>
    internal const int Side = 2000;

    /// <summary>Texto suavizado en grises: el de subpíxeles, propio de pantallas, deja bordes oscuros sobre un fondo transparente.</summary>
    internal static readonly TextOptions SmoothText = new() { TextRenderingMode = TextRenderingMode.Antialias };

    /// <summary>Convierte una imagen a PNG para los formatos que no admiten el suyo; <c>null</c> si no se puede leer (dañada).</summary>
    public static byte[]? ToPng(Resource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        using var bitmap = Decode(resource.Bytes.ToArray(), resource.Page);
        if (bitmap is null)
        {
            return null;
        }

        using var output = new MemoryStream();
        bitmap.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }

    /// <summary>Un gráfico como PNG a 300 puntos por pulgada, para los formatos que no tienen gráficos.</summary>
    public static byte[]? Draw(Chart chart, Length width, Length height)
    {
        ArgumentNullException.ThrowIfNull(chart);
        const double Scale = 300 / 96d;
        var box = new Rect(0, 0, Units.Dip(width), Units.Dip(height));
        if (box.Width < 1 || box.Height < 1)
        {
            return null;
        }

        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Min(Math.Ceiling(box.Width * Scale), 8000), (int)Math.Min(Math.Ceiling(box.Height * Scale), 8000)));
        using (var context = bitmap.CreateDrawingContext())
        using (context.PushTextOptions(SmoothText))
        using (context.PushTransform(Matrix.CreateScale(Scale, Scale)))
        {
            new ChartPrimitive(chart, box).Draw(context);
        }

        using var output = new MemoryStream();
        bitmap.Save(output, PngBitmapEncoderOptions.Default);
        return output.ToArray();
    }

    /// <summary>
    /// Un SVG o un PDF, como su copia en PNG con el dibujo al lado: así lo ven también los programas que no lo entienden. Las
    /// demás imágenes, y un dibujo que no se sabe leer, quedan como están.
    /// </summary>
    internal static Resource WithPixels(Resource resource) =>
        IsDrawing(resource) && ToPng(resource) is { } png
            ? new Resource("image/png", resource.Drawing?.Embed(png) ?? png) { Drawing = resource.Drawing }.WithVector(resource) : resource;

    private static bool IsDrawing(Resource resource) => resource.ContentType is "image/svg+xml" or "application/pdf" or "application/postscript";

    /// <summary>
    /// Un documento con sus SVG y PDF en esa forma, para guardarlo en Word, que no entiende el PDF, y con las letras de LaTeX que
    /// usa, que Word no tiene.
    /// </summary>
    public static Document WithPixels(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var resources = WithPixels(document.Resources, ResourceSet.Empty);
        return LatinModern.Embed(ReferenceEquals(resources, document.Resources) ? document : document with { Resources = resources });
    }

    /// <summary>Un trozo para pegar con sus SVG y PDF en esa forma, salvo los que <paramref name="target"/> ya tiene.</summary>
    internal static Clipping WithPixels(Clipping clipping, ResourceSet target)
    {
        var resources = WithPixels(clipping.Resources, target);
        return ReferenceEquals(resources, clipping.Resources) ? clipping : clipping with { Resources = resources };
    }

    private static ResourceSet WithPixels(ResourceSet resources, ResourceSet known)
    {
        var all = resources.Ids.ToImmutableDictionary(id => id, id => resources.Find(id)!);
        var paired = all.Values.Select(r => r.Vector).ToHashSet(); // Los que ya tienen su copia.
        var alone = all.Where(r => IsDrawing(r.Value) && !paired.Contains(r.Value) && !ReferenceEquals(known.Find(r.Key), r.Value)).ToList();
        return alone.Count == 0 ? resources : new ResourceSet(all.SetItems(alone.Select(r => KeyValuePair.Create(r.Key, WithPixels(r.Value)))));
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
    /// el TIFF; <see cref="SvgPicture"/>, el SVG, y <see cref="PdfPicture"/>, una página de un PDF (la primera si no se dice otra), y <see cref="EpsPicture"/>, un EPS. Los metarchivos los dibuja GDI+ en Windows y <see cref="MetafilePlayer"/> en los
    /// demás sistemas. Siempre va a 96 puntos por pulgada: el tamaño que le corresponde lo da <see cref="NaturalSize"/>.
    /// </summary>
    internal static Bitmap? Decode(byte[] bytes, int page = 1)
    {
        try
        {
            if (IsMetafile(bytes))
            {
                return GdiPicture.Draw(bytes) ?? MetafilePlayer.Draw(bytes);
            }

            if (PdfFile.IsPdf(bytes))
            {
                return PdfPicture.Draw(bytes, page);
            }

            if (EpsPicture.IsEps(bytes))
            {
                return EpsPicture.Draw(bytes);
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
