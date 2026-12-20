using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>
/// El lector propio de TIFF. Las muestras de <c>tests/tiff</c> (hechas con libtiff o a mano) son la misma imagen guardada de
/// distintas maneras, y al lado está en PNG lo que se tiene que ver.
/// </summary>
public sealed class TiffTests
{
    internal static string Folder
    {
        get
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (!Directory.Exists(Path.Combine(folder.FullName, "tests", "tiff")))
            {
                folder = folder.Parent!;
            }

            return Path.Combine(folder.FullName, "tests", "tiff");
        }
    }

    /// <summary>Los píxeles en BGRA premultiplicado, dibujados sobre un lienzo para que no dependan de cómo se leyó.</summary>
    private static byte[] Pixels(Bitmap bitmap)
    {
        using var canvas = new RenderTargetBitmap(bitmap.PixelSize, new Vector(96, 96));
        using (var context = canvas.CreateDrawingContext())
        {
            context.DrawImage(bitmap, new Rect(bitmap.Size), new Rect(canvas.Size));
        }

        var pixels = new byte[canvas.PixelSize.Width * canvas.PixelSize.Height * 4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            canvas.CopyPixels(new PixelRect(canvas.PixelSize), handle.AddrOfPinnedObject(), pixels.Length, canvas.PixelSize.Width * 4);
        }
        finally
        {
            handle.Free();
        }

        return pixels;
    }

    [Theory]
    [InlineData("raw", "color")]
    [InlineData("lzw", "color")]
    [InlineData("lzwpred", "color")]
    [InlineData("deflate", "color")]
    [InlineData("packbits", "color")]
    [InlineData("jpeg", "color", 40)]
    [InlineData("pal", "color")]
    [InlineData("cmyk", "color")]
    [InlineData("gray", "gray")]
    [InlineData("rgba", "rgba")]
    [InlineData("tiled", "color")]
    [InlineData("planar_be", "color")]
    [InlineData("rgb16_be", "color")]
    [InlineData("orient6", "color")]
    [InlineData("ycc", "color")]
    [InlineData("tiff_ccitt", "bilevel")]
    [InlineData("group3", "bilevel")]
    [InlineData("g3_2d", "bilevel")]
    [InlineData("g3_fill", "bilevel")]
    [InlineData("group4", "bilevel")]
    public void Tiff_looks_the_same_however_it_was_saved(string file, string expected, int tolerance = 2)
    {
        Headless.Run(() =>
        {
            using var picture = TiffReader.Read(File.ReadAllBytes(Path.Combine(Folder, file + ".tif")));
            using var reference = new Bitmap(Path.Combine(Folder, expected + ".png"));
            Assert.Equal(reference.PixelSize, picture?.PixelSize);
            var worst = Pixels(reference).Zip(Pixels(picture!), (a, b) => Math.Abs(a - b)).Max();
            Assert.True(worst <= tolerance, $"Diferencia de {worst}.");
        });
    }

    [Fact]
    public void Tiff_keeps_its_printed_size()
    {
        Headless.Run(() =>
        {
            var bytes = File.ReadAllBytes(Path.Combine(Folder, "dpi.tif"));
            using var picture = Pictures.Decode(bytes)!;
            Assert.Equal(48 * 96 / 300.0, Pictures.NaturalSize(bytes, picture).Width, 0.1);
        });
    }

    [Fact]
    public void Damaged_tiffs_never_break_the_document()
    {
        var random = new Random(11);
        Headless.Run(() =>
        {
            foreach (var file in Directory.GetFiles(Folder, "*.tif"))
            {
                var sample = File.ReadAllBytes(file);
                for (var round = 0; round < 40; round++)
                {
                    var bytes = (byte[])sample.Clone();
                    for (var i = 0; i < 6; i++)
                    {
                        bytes[random.Next(4, bytes.Length)] = (byte)random.Next(256);
                    }

                    Array.Resize(ref bytes, random.Next(8, bytes.Length + 1));
                    Pictures.Decode(bytes)?.Dispose();
                }
            }
        });
    }
}
