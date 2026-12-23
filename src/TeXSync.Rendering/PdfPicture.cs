using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Dibuja una página de un PDF: las figuras de LaTeX y las de un PDF abierto (ADR-0028).</summary>
internal static class PdfPicture
{
    /// <summary>La página <paramref name="number"/> (desde 1) con fondo transparente, como la pone LaTeX, o <c>null</c> si está dañada, cifrada o no existe.</summary>
    public static unsafe Bitmap? Draw(byte[] bytes, int number = 1)
    {
        using var file = PdfFile.Open(bytes, out _);
        using var page = file?.Page(Math.Max(number, 1));
        if (page is not { Width: > 0, Height: > 0 })
        {
            return null;
        }

        var scale = Pictures.Side / Math.Max(page.Width, page.Height);
        var size = new PixelSize(Math.Max((int)Math.Round(page.Width * scale), 1), Math.Max((int)Math.Round(page.Height * scale), 1));
        var pixels = new byte[size.Width * size.Height * 4];
        fixed (byte* first = pixels)
        {
            return page.Draw(first, size.Width, size.Height)
                ? new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, (nint)first, size, new Vector(96, 96), size.Width * 4)
                : null;
        }
    }
}
