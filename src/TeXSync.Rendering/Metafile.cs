using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TeXSync.Rendering;

/// <summary>
/// Convierte un metarchivo de Windows (EMF, EMF+ o WMF) en un mapa de bits con GDI+, el mismo motor con el que los
/// dibujan los programas de Windows. Skia no los entiende, y en los demás sistemas se ve un marco en su lugar.
/// </summary>
internal static partial class Metafile
{
    /// <summary>Lado mayor del mapa de bits: nítido al ampliar e imprimir, sin gastar memoria de más.</summary>
    private const int Side = 2000;

    private const int Argb32Premultiplied = 0x000E200B;

    /// <summary>GDI+ se inicia una vez y dura lo que el proceso.</summary>
    private static readonly Lazy<bool> Started = new(() =>
    {
        var input = new StartupInput { Version = 1 };
        return GdiplusStartup(out _, in input, 0) == 0;
    });

    public static bool Is(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0xD7, 0xCD, 0xC6, 0x9A])
        || (bytes.Length > 44 && bytes.StartsWith((ReadOnlySpan<byte>)[1, 0, 0, 0]) && bytes[40..44].SequenceEqual(" EMF"u8));

    /// <summary>El dibujo con fondo transparente, o <c>null</c> si está dañado o no se puede dibujar aquí.</summary>
    public static Bitmap? Draw(byte[] bytes) => OperatingSystem.IsWindows() && Started.Value ? DrawWithGdi(bytes) : null;

    [SupportedOSPlatform("windows")]
    private static Bitmap? DrawWithGdi(byte[] bytes)
    {
        var stream = SHCreateMemStream(bytes, bytes.Length);
        if (stream == 0)
        {
            return null;
        }

        nint image = 0, target = 0, graphics = 0, pixels = 0;
        try
        {
            if (GdipLoadImageFromStream(stream, out image) != 0
                || GdipGetImageWidth(image, out var w) != 0 || GdipGetImageHeight(image, out var h) != 0 || w == 0 || h == 0)
            {
                return null;
            }

            var scale = (double)Side / Math.Max(w, h);
            var (width, height) = (Math.Max((int)Math.Round(w * scale), 1), Math.Max((int)Math.Round(h * scale), 1));
            var stride = width * 4;
            unsafe
            {
                pixels = (nint)NativeMemory.AllocZeroed((nuint)(stride * height));
            }

            return GdipCreateBitmapFromScan0(width, height, stride, Argb32Premultiplied, pixels, out target) == 0
                && GdipGetImageGraphicsContext(target, out graphics) == 0
                && GdipDrawImageRectI(graphics, image, 0, 0, width, height) == 0
                && GdipFlush(graphics, 1) == 0
                ? new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels, new PixelSize(width, height), new Vector(96, 96), stride)
                : null;
        }
        finally
        {
            if (graphics != 0)
            {
                _ = GdipDeleteGraphics(graphics);
            }

            if (target != 0)
            {
                _ = GdipDisposeImage(target);
            }

            if (image != 0)
            {
                _ = GdipDisposeImage(image);
            }

            unsafe
            {
                NativeMemory.Free((void*)pixels);
            }

            Marshal.Release(stream);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInput
    {
        public uint Version;
        public nint DebugCallback;
        public int SuppressBackgroundThread;
        public int SuppressExternalCodecs;
    }

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdiplusStartup(out nint token, in StartupInput input, nint output);

    [LibraryImport("shlwapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint SHCreateMemStream(byte[] bytes, int length);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipLoadImageFromStream(nint stream, out nint image);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipGetImageWidth(nint image, out uint width);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipGetImageHeight(nint image, out uint height);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipCreateBitmapFromScan0(int width, int height, int stride, int format, nint pixels, out nint bitmap);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipGetImageGraphicsContext(nint image, out nint graphics);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipDrawImageRectI(nint graphics, nint image, int x, int y, int width, int height);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipFlush(nint graphics, int intention);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipDeleteGraphics(nint graphics);

    [LibraryImport("gdiplus.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GdipDisposeImage(nint image);
}
