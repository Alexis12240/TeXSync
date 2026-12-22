using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering;

/// <summary>
/// Dibuja una página de un PDF (las figuras de LaTeX) con PDFium, el motor de PDF de Chrome (ADR-0028). Su biblioteca
/// nativa solo se carga al ver el primer PDF.
/// </summary>
internal static partial class PdfPicture
{
    private const int Bgra = 4;

    /// <summary>PDFium no admite dos hilos a la vez.</summary>
    internal static readonly Lock Gate = new();

    private static bool _started;

    public static bool IsPdf(ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, 1024)].IndexOf("%PDF-"u8) >= 0;

    /// <summary>La página <paramref name="number"/> (desde 1) con fondo transparente, como la pone LaTeX, o <c>null</c> si está dañada, cifrada o no existe.</summary>
    public static unsafe Bitmap? Draw(byte[] bytes, int number = 1)
    {
        lock (Gate)
        {
            if (!_started)
            {
                FPDF_InitLibrary();
                _started = true;
            }

            fixed (byte* data = bytes)
            {
                nint document = 0, page = 0, target = 0;
                try
                {
                    document = FPDF_LoadMemDocument64(data, (nuint)bytes.Length, 0);
                    page = document == 0 ? 0 : FPDF_LoadPage(document, Math.Max(number, 1) - 1);
                    if (page == 0)
                    {
                        return null;
                    }

                    var (w, h) = (FPDF_GetPageWidthF(page), FPDF_GetPageHeightF(page));
                    if (!(w > 0 && h > 0))
                    {
                        return null;
                    }

                    var scale = Pictures.Side / Math.Max(w, h);
                    var size = new PixelSize(Math.Max((int)Math.Round(w * scale), 1), Math.Max((int)Math.Round(h * scale), 1));
                    var pixels = new byte[size.Width * size.Height * 4];
                    fixed (byte* first = pixels)
                    {
                        target = FPDFBitmap_CreateEx(size.Width, size.Height, Bgra, first, size.Width * 4);
                        if (target == 0)
                        {
                            return null;
                        }

                        FPDF_RenderPageBitmap(target, page, 0, 0, size.Width, size.Height, 0, 0);
                        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Unpremul, (nint)first, size, new Vector(96, 96), size.Width * 4);
                    }
                }
                finally
                {
                    if (target != 0)
                    {
                        FPDFBitmap_Destroy(target);
                    }

                    if (page != 0)
                    {
                        FPDF_ClosePage(page);
                    }

                    if (document != 0)
                    {
                        FPDF_CloseDocument(document);
                    }
                }
            }
        }
    }

    [LibraryImport("pdfium")]
    private static partial void FPDF_InitLibrary();

    [LibraryImport("pdfium")]
    private static unsafe partial nint FPDF_LoadMemDocument64(byte* data, nuint size, nint password);

    [LibraryImport("pdfium")]
    private static partial void FPDF_CloseDocument(nint document);

    [LibraryImport("pdfium")]
    private static partial nint FPDF_LoadPage(nint document, int index);

    [LibraryImport("pdfium")]
    private static partial void FPDF_ClosePage(nint page);

    [LibraryImport("pdfium")]
    private static partial float FPDF_GetPageWidthF(nint page);

    [LibraryImport("pdfium")]
    private static partial float FPDF_GetPageHeightF(nint page);

    [LibraryImport("pdfium")]
    private static unsafe partial nint FPDFBitmap_CreateEx(int width, int height, int format, byte* first, int stride);

    [LibraryImport("pdfium")]
    private static partial void FPDFBitmap_Destroy(nint bitmap);

    [LibraryImport("pdfium")]
    private static partial void FPDF_RenderPageBitmap(nint bitmap, nint page, int x, int y, int width, int height, int rotate, int flags);
}
