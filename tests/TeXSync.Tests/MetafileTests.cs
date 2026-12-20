using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>El intérprete propio de EMF y WMF, el que se usa fuera de Windows; en Windows se comprueba que GDI+ ve lo mismo.</summary>
public sealed class MetafileTests
{
    /// <summary>EMF de 200 × 200 puntos con los registros dados: cada uno, su número y sus enteros.</summary>
    private static byte[] Emf(params (int Type, int[] Values)[] records)
    {
        var body = records.Append((Type: 14, Values: [0, 16, 20])).SelectMany(r => (int[])[r.Type, 8 + (r.Values.Length * 4), .. r.Values]).ToArray();
        int[] header =
        [
            1, 88, 0, 0, 199, 199, 0, 0, 5000, 5000, 0x464D4520, 0x10000, 88 + (body.Length * 4), records.Length + 2, 4, 0, 0, 0,
            1000, 1000, 250, 250,
        ];
        return [.. header.Concat(body).SelectMany(BitConverter.GetBytes)];
    }

    private static int Float(double value) => BitConverter.SingleToInt32Bits((float)value);

    private static int Pair(int x, int y) => (x & 0xFFFF) | (y << 16);

    private static byte[] Sample()
    {
        const int Red = 0x0000FF;
        return Emf(
            (39, [1, 0, Red, 0]), (37, [1]), (37, [unchecked((int)0x80000008)]), // Brocha roja y sin pluma.
            (43, [10, 10, 50, 50]),
            (35, [Float(1), 0, 0, Float(1), Float(100), 0]), (43, [10, 10, 50, 50]), (35, [Float(1), 0, 0, Float(1), 0, 0]),
            (33, []), (30, [10, 60, 30, 100]), (43, [10, 60, 50, 100]), (34, [-1]),
            (47, [110, 60, 150, 100, 150, 80, 130, 60]), // Sector: el cuarto de arriba a la derecha.
            (90 + 1, [0, 0, 0, 0, 2, 8, 4, 4, Pair(10, 110), Pair(50, 110), Pair(50, 150), Pair(10, 150), Pair(20, 120), Pair(40, 120), Pair(40, 140), Pair(20, 140)]),
            (59, []), (27, [60, 110]), (54, [100, 110]), (88, [0, 0, 0, 0, 3, Pair(100, 130), Pair(100, 150), Pair(60, 150)]), (61, []), (60, []), (62, [0, 0, 0, 0]),
            (81, [0, 0, 0, 0, 60, 60, 0, 0, 2, 2, 80, 40, 120, 16, 0, 0x00CC0020, 40, 40, 40, 2, 2, 1 | (24 << 16), 0, 16, 0, 0, 0, 0,
                unchecked((int)0xFF0000FF), 0x000000, 0x0000FF00, 0x0000FFFF]),
            (82, [2, -30, 0, 0, 0, 700, 0, 0, .. MemoryMarshal.Cast<byte, int>(Encoding.Unicode.GetBytes("Arial".PadRight(32, '\0'))).ToArray()]), (37, [2]), (18, [1]), (24, [0xFF0000]),
            (84, [0, 0, 0, 0, 1, Float(1), Float(1), 110, 110, 2, 76, 0, 0, 0, 0, 0, 80, 'H' | ('H' << 16), 40, 40]));
    }

    private static Color[] At(Bitmap bitmap, params (int X, int Y)[] points)
    {
        var pixels = new byte[4];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return
            [
                .. points.Select(p =>
                {
                    bitmap.CopyPixels(new PixelRect(p.X * bitmap.PixelSize.Width / 200, p.Y * bitmap.PixelSize.Height / 200, 1, 1), handle.AddrOfPinnedObject(), 4, 4);
                    return pixels[3] == 0 ? Colors.Transparent : Color.FromArgb(pixels[3], pixels[2], pixels[1], pixels[0]);
                }),
            ];
        }
        finally
        {
            handle.Free();
        }
    }

    private static void Check(Func<byte[], Bitmap?> draw)
    {
        using var bitmap = draw(Sample())!;
        var (red, none) = (Color.FromRgb(255, 0, 0), Colors.Transparent);
        Assert.Equal([red, red, none], At(bitmap, (30, 30), (130, 30), (80, 30))); // Rectángulo y el mismo, trasladado.
        Assert.Equal([red, none], At(bitmap, (20, 80), (40, 80))); // Recorte, que se quita al restaurar.
        Assert.Equal([red, none, none], At(bitmap, (138, 72), (120, 72), (138, 90))); // Sector.
        Assert.Equal([red, none], At(bitmap, (15, 130), (30, 130))); // Polígono con hueco.
        Assert.Equal([red, none], At(bitmap, (75, 120), (98, 148))); // Trazado con curva.

        // Imagen de 2 × 2 con las filas de abajo arriba: azul y rojo abajo, verde y amarillo arriba.
        // Los colores se suavizan al ampliarla: basta con cuál domina.
        Assert.Equal([(false, true, false), (false, false, true)], At(bitmap, (65, 65), (65, 95)).Select(c => (c.R > 127, c.G > 127, c.B > 127)));

        // Texto: cada letra donde dice su avance, en azul.
        var letters = Enumerable.Range(0, 80).SelectMany(x => At(bitmap, (110 + x, 127))).Select(c => c == Color.FromRgb(0, 0, 255)).ToList();
        Assert.Contains(true, letters[..30]);
        Assert.DoesNotContain(true, letters[30..40]);
        Assert.Contains(true, letters[40..70]);
    }

    [Fact]
    public void Emf_records_are_drawn_like_gdi()
    {
        Headless.Run(() =>
        {
            Check(MetafilePlayer.Draw);
            if (OperatingSystem.IsWindows())
            {
                Check(GdiPicture.Draw);
            }
        });
    }

    [Fact]
    public void Wmf_without_its_placeable_header_takes_its_size_from_the_window()
    {
        // Ventana de 200 × 100, brocha azul, rectángulo en la mitad izquierda.
        short[][] records = [[0x020B, 0, 0], [0x020C, 100, 200], [0x02FC, 0, 0, 0xFF, 0], [0x012D, 0], [0x041B, 100, 100, 0, 0], [0]];
        short[] words = [1, 9, 0x300, 60, 0, 1, 9, 0, 0, .. records.SelectMany(r => (short[])[(short)(r.Length + 2), 0, .. r])];
        Headless.Run(() =>
        {
            var bytes = words.SelectMany(BitConverter.GetBytes).ToArray();
            Assert.True(Pictures.IsMetafile(bytes));
            using var bitmap = MetafilePlayer.Draw(bytes)!;
            Assert.Equal(new PixelSize(2000, 1000), bitmap.PixelSize);
            Assert.Equal([Color.FromRgb(0, 0, 255), Colors.Transparent], At(bitmap, (50, 100), (150, 100)));
        });
    }

    [Fact]
    public void Tiff_pictures_are_read_on_windows()
    {
        // Un punto verde sin comprimir: cabecera, píxel (en el 8), tres veces 8 bits (en el 12) y las etiquetas.
        (short Tag, short Type, int Count, int Value)[] tags =
            [(256, 3, 1, 1), (257, 3, 1, 1), (258, 3, 3, 12), (259, 3, 1, 1), (262, 3, 1, 2), (273, 4, 1, 8), (277, 3, 1, 3), (278, 3, 1, 1), (279, 4, 1, 3)];
        byte[] tiff =
        [
            .. "II"u8, 42, 0, 18, 0, 0, 0, 0, 255, 0, 0, 8, 0, 8, 0, 8, 0, (byte)tags.Length, 0,
            .. tags.SelectMany(t => (byte[])[.. BitConverter.GetBytes(t.Tag), .. BitConverter.GetBytes(t.Type), .. BitConverter.GetBytes(t.Count), .. BitConverter.GetBytes(t.Value)]),
            0, 0, 0, 0,
        ];
        Headless.Run(() =>
        {
            using var bitmap = Pictures.Decode(tiff);
            Assert.Equal(OperatingSystem.IsWindows() ? new PixelSize(1, 1) : null, bitmap?.PixelSize);
            Assert.Equal(OperatingSystem.IsWindows() ? [Color.FromRgb(0, 255, 0)] : null, bitmap is null ? null : At(bitmap, (0, 0)));
        });
    }

    [Fact]
    public void Damaged_metafiles_never_break_the_document()
    {
        var sample = Sample();
        var random = new Random(7);
        Headless.Run(() =>
        {
            for (var round = 0; round < 300; round++)
            {
                var bytes = (byte[])sample.Clone();
                for (var i = 0; i < 12; i++)
                {
                    bytes[random.Next(88, bytes.Length)] = (byte)random.Next(256);
                }

                Array.Resize(ref bytes, random.Next(100, bytes.Length));
                try
                {
                    MetafilePlayer.Draw(bytes)?.Dispose();
                }
                catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
                {
                    Assert.Fail($"Vuelta {round}: {e}");
                }
            }
        });
    }
}
