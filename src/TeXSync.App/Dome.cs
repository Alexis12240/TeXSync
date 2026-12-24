using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace TeXSync.App;

/// <summary>
/// La curva azul de la pantalla de inicio: la parte de abajo de una elipse enorme, algo ondulada, con el degradado del icono
/// y dos luces dentro, que se deshace en el fondo. Se calcula a un quinto de su tamaño y se estira: así sale suave y cuesta
/// poco. Se mece despacio si así se configura.
/// </summary>
internal sealed class Dome : Control
{
    /// <summary>Centro y alto de la elipse, y su ancho como parte de la ventana.</summary>
    private const double CenterY = -228, Radius = 562, Spread = 0.8;

    /// <summary>Hasta dónde se ondula el borde.</summary>
    private const double Wave = 0.062;

    /// <summary>Píxeles de pantalla por cada uno calculado.</summary>
    private const double Coarse = 5.5;

    private WriteableBitmap? _picture;
    private bool _dark;

    private readonly DispatcherTimer _clock = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(66) };
    private AppAccent? _accent;
    private double _phase;
    private double _painted;

    public Dome()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        _clock.Tick += (_, _) =>
        {
            if (IsEffectivelyVisible)
            {
                _phase += 0.012;
                InvalidateVisual();
            }
        };
    }

    /// <summary>La curva se mece despacio. Si Windows tiene las animaciones apagadas se queda quieta.</summary>
    public bool Moves
    {
        get;
        set
        {
            field = value;
            Run();
        }
    }

    private void Run() => _clock.IsEnabled = Moves && Motion.Enabled && this.IsAttachedToVisualTree();

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Run();
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width < 1 || Bounds.Height < 1)
        {
            return;
        }

        var (width, height) = ((int)Math.Ceiling(Bounds.Width / Coarse), (int)Math.Ceiling(Math.Min(Bounds.Height, CenterY + (Radius * 1.1)) / Coarse));
        var dark = ActualThemeVariant == ThemeVariant.Dark;
        if (_picture is null || _picture.PixelSize != new PixelSize(width, height) || _dark != dark || _accent != AppTheme.Accent || _painted != _phase)
        {
            _picture?.Dispose();
            _dark = dark;
            _accent = AppTheme.Accent;
            _painted = _phase;
            _picture = Paint(width, height, dark, _phase);
        }

        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            context.DrawImage(_picture, new Rect(0, 0, width * Coarse, height * Coarse));
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _clock.Stop();
        _picture?.Dispose();
        _picture = null;
    }

    private static WriteableBitmap Paint(int width, int height, bool dark, double phase)
    {
        var (colors, glow) = Colors(dark);
        var pixels = new int[width * height];
        double full = width * Coarse, across = Spread * full;
        var lights = new[]
        {
            (X: full * 0.62, Y: CenterY + (Radius * 0.7), Rx: full * 0.3, Strength: 0.62),
            (X: full * 0.4, Y: CenterY + (Radius * 0.76), Rx: full * 0.26, Strength: 0.6),
        };
        for (var x = 0; x < width; x++)
        {
            var px = (x + 0.5) * Coarse;
            var u = (px - (full / 2)) / across;
            var bend = Wave * ((0.55 * Math.Sin((5.2 * u) + phase)) + (0.38 * Math.Sin((9.1 * u) + 1.7 - (0.7 * phase))) + (0.34 * Math.Sin((2.4 * u) + 0.6)) - 0.24);
            var soft = 1 + (0.088 * Math.Sin((6.6 * u) + 0.9 + phase)); // El borde no se deshace igual de rápido en todas partes.
            for (var y = 0; y < height; y++)
            {
                var py = (y + 0.5) * Coarse;
                var v = (py - CenterY) / Radius;
                var r = Math.Sqrt((u * u) + (v * v)) / (1 + bend);
                var edge = Math.Clamp((r - 0.5) / 0.35, 0, 1);
                r = 1 - ((1 - r) * (1 + ((soft - 1) * edge * edge * (3 - (2 * edge)))));
                if (r >= 1)
                {
                    continue;
                }

                var (red, green, blue, alpha) = colors[(int)(Math.Max(r, 0) * (colors.Length - 1))];
                if (r < 0.93)
                {
                    var inside = r < 0.8 ? 1 : (0.93 - r) / 0.13;
                    foreach (var light in lights)
                    {
                        var (dx, dy) = ((px - light.X) / light.Rx, (py - light.Y) / (light.Rx * 0.62));
                        var near = 1 - (dx * dx) - (dy * dy);
                        if (near > 0)
                        {
                            var amount = near * near * light.Strength * inside;
                            red += (glow.R - red) * amount;
                            green += (glow.G - green) * amount;
                            blue += (glow.B - blue) * amount;
                        }
                    }
                }

                // Un poco de grano, para que el degradado no se vea a franjas.
                var grain = (((x * 7) + (y * 13)) % 5 / 5d) - 0.4;
                uint Channel(double value) => (uint)Math.Clamp((value + grain) * alpha, 0, 255 * alpha);
                pixels[(y * width) + x] = (int)(((uint)(alpha * 255) << 24) | (Channel(red) << 16) | (Channel(green) << 8) | Channel(blue));
            }
        }

        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var buffer = bitmap.Lock();
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(pixels, y * width, buffer.Address + (y * buffer.RowBytes), width);
        }

        return bitmap;
    }

    /// <summary>El color según lo lejos que se está del centro, de 0 a 1 en el borde, y el de las luces.</summary>
    private static ((double R, double G, double B, double A)[] Colors, Color Glow) Colors(bool dark)
    {
        var night = AppTheme.Accent.Stops[0];
        var navy = AppTheme.Accent.Stops[1];
        var blue = AppTheme.Accent.Stops[2];
        var sky = AppTheme.Accent.Stops[3];
        var rim = dark ? Mix(blue, sky, 0.22) : sky;
        var stops = new (double At, Color Color, double Alpha)[] { (0, night, 1), (0.5, night, 1), (0.69, navy, 1), (0.83, blue, 1), (0.905, rim, 1), (0.95, sky, 0.36), (1, sky, 0) };
        var colors = new (double, double, double, double)[512];
        for (var i = 0; i < colors.Length; i++)
        {
            var r = i / (colors.Length - 1d);
            var next = Math.Max(1, Array.FindIndex(stops, s => s.At >= r));
            var (from, to) = (stops[next - 1], stops[next]);
            var t = (r - from.At) / (to.At - from.At);
            t = (t * t * (3 - (2 * t)) * 0.5) + (t * 0.5);
            colors[i] = (Between(from.Color.R, to.Color.R, t), Between(from.Color.G, to.Color.G, t), Between(from.Color.B, to.Color.B, t), Between(from.Alpha, to.Alpha, t));
        }

        return (colors, dark ? Mix(blue, sky, 0.6) : sky);

        static double Between(double from, double to, double t) => from + ((to - from) * t);
        static Color Mix(Color from, Color to, double t) => Color.FromRgb((byte)Between(from.R, to.R, t), (byte)Between(from.G, to.G, t), (byte)Between(from.B, to.B, t));
    }
}
