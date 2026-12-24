using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Correcciones de color de las imágenes de Office: brillo, contraste, grises, blanco y negro, duotono y opacidad.</summary>
internal static class PictureColors
{
    /// <summary>Puntos por lado a partir de los que la imagen se corrige reducida.</summary>
    private const double Largest = 3000;

    public static Bitmap Correct(Bitmap bitmap, PictureLook look)
    {
        var scale = Math.Min(1, Largest / Math.Max(bitmap.PixelSize.Width, bitmap.PixelSize.Height));
        var size = new PixelSize(Math.Max((int)(bitmap.PixelSize.Width * scale), 1), Math.Max((int)(bitmap.PixelSize.Height * scale), 1));
        using var target = new RenderTargetBitmap(size);
        using (var context = target.CreateDrawingContext())
        {
            context.DrawImage(bitmap, new Rect(bitmap.Size), new Rect(0, 0, size.Width, size.Height));
        }

        var image = FilterImage.From(target);
        var data = image.Data;
        var transparent = look.Transparent is { } key ? Parts(key) : null;
        var duotone = look.Duotone is { } pair ? (Dark: Parts(pair.Dark), Light: Parts(pair.Light)) : default;
        SvgFilter.Points(image, i =>
        {
            var alpha = data[i + 3];
            if (alpha <= 0)
            {
                return;
            }

            Span<float> color = [data[i] / alpha, data[i + 1] / alpha, data[i + 2] / alpha];
            if (transparent is not null && Math.Abs(color[0] - transparent[0]) + Math.Abs(color[1] - transparent[1]) + Math.Abs(color[2] - transparent[2]) < 0.02f)
            {
                alpha = 0;
            }

            for (var c = 0; c < 3; c++)
            {
                color[c] = Light(color[c], (float)look.Brightness, (float)look.Contrast);
            }

            var gray = (0.2126f * color[0]) + (0.7152f * color[1]) + (0.0722f * color[2]);
            if (look.Grayscale)
            {
                color.Fill(gray);
            }

            if (look.Threshold is { } threshold)
            {
                color.Fill(gray >= threshold ? 1 : 0);
            }

            if (duotone.Dark is not null)
            {
                for (var c = 0; c < 3; c++)
                {
                    color[c] = duotone.Dark[c] + ((duotone.Light[c] - duotone.Dark[c]) * gray);
                }
            }

            alpha *= (float)look.Opacity;
            data[i + 3] = alpha;
            for (var c = 0; c < 3; c++)
            {
                data[i + c] = color[c] * alpha;
            }
        });

        return image.ToBitmap();
    }

    private static float[] Parts(string rgb) => Units.Brush(rgb) is ISolidColorBrush { Color: var c } ? [c.R / 255f, c.G / 255f, c.B / 255f] : [0, 0, 0];

    /// <summary>
    /// Brillo y contraste de <c>a:lum</c>: el contraste gira la recta alrededor del gris medio y el brillo la sube o la baja,
    /// la mitad antes del giro y la mitad después; lo que se sale, se recorta.
    /// </summary>
    private static float Light(float value, float brightness, float contrast)
    {
        var slope = contrast >= 0 ? 1 / Math.Max(1 - contrast, 0.001f) : 1 + contrast;
        return Math.Clamp(((value + (brightness / 2) - 0.5f) * slope) + 0.5f + (brightness / 2), 0, 1);
    }
}
