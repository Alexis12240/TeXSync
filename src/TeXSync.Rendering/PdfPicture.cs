using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>Dibuja una página de un PDF: las figuras de LaTeX y las de un PDF abierto (ADR-0028).</summary>
internal static class PdfPicture
{
    /// <summary>La página <paramref name="number"/> (desde 1) o <c>null</c> si está dañada, cifrada o no existe.</summary>
    /// <param name="onPaper">Sobre blanco, como una hoja suelta; si no, con fondo transparente, como la pone LaTeX.</param>
    public static Bitmap? Draw(byte[] bytes, int number = 1, bool onPaper = false)
    {
        using var file = PdfFile.Open(bytes, out _);
        return file is null ? null : Draw(file, number, Pictures.Side, onPaper);
    }

    /// <param name="side">Lado mayor, en píxeles.</param>
    public static unsafe Bitmap? Draw(PdfFile file, int number, double side, bool onPaper)
    {
        using var page = file.Page(Math.Max(number, 1));
        if (page is not { Width: > 0, Height: > 0 })
        {
            return null;
        }

        var scale = side / Math.Max(page.Width, page.Height);
        var size = new PixelSize(Math.Max((int)Math.Round(page.Width * scale), 1), Math.Max((int)Math.Round(page.Height * scale), 1));
        var pixels = new byte[size.Width * size.Height * 4];
        if (onPaper)
        {
            Array.Fill(pixels, byte.MaxValue);
        }

        fixed (byte* first = pixels)
        {
            return page.Draw(first, size.Width, size.Height)
                ? new Bitmap(PixelFormat.Bgra8888, onPaper ? AlphaFormat.Opaque : AlphaFormat.Unpremul, (nint)first, size, new Vector(96, 96), size.Width * 4)
                : null;
        }
    }
}
