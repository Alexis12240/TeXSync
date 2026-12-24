using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace TeXSync.Rendering;

/// <summary>
/// La hoja oscura: se dibuja como siempre y, al ponerla en pantalla, lo claro pasa a oscuro y al revés, con cada color en su
/// tono. El documento no se entera, así que imprimir y exportar salen igual. Las fotos no cambian: en la hoja se deja su hueco
/// y se ponen debajo cuando ya está oscura.
/// </summary>
internal sealed class DarkPaper
{
    private static readonly double[] Ink = [0xE9 / 255d, 0xEB / 255d, 0xF2 / 255d];

    /// <summary>Las fotos ya convertidas para Skia, mientras viva su original.</summary>
    private static readonly ConditionalWeakTable<Bitmap, SKImage> Photos = [];

    private readonly SKColorFilter _filter;
    private readonly SKColor _paper;

    /// <summary>La hoja que se está dibujando; <c>null</c> si es blanca. Solo se dibuja en el hilo de la interfaz.</summary>
    [ThreadStatic]
    private static Layer? _current;

    public DarkPaper(Color paper)
    {
        double[] ground = [paper.R / 255d, paper.G / 255d, paper.B / 255d];
        double[] light = [0.213, 0.715, 0.072];
        var matrix = new float[20];

        // Cada canal pasa a ser c + 1 - 2 L, que cambia la luz L y conserva el tono, y luego se lleva entre la hoja y la tinta.
        for (var row = 0; row < 3; row++)
        {
            var reach = Ink[row] - ground[row];
            for (var column = 0; column < 3; column++)
            {
                matrix[(row * 5) + column] = (float)(reach * ((row == column ? 1 : 0) - (2 * light[column])));
            }

            matrix[(row * 5) + 4] = (float)Ink[row];
        }

        matrix[18] = 1;
        _paper = paper.ToSKColor();
        _filter = SKColorFilter.CreateColorMatrix(matrix);
    }

    /// <summary>Lo que se dibuje hasta soltarlo sale en la hoja oscura.</summary>
    public IDisposable Page(DrawingContext context, Rect area) => _current = new Layer(context, area, _filter, _paper);

    /// <summary>Dibuja una foto. En una hoja oscura conserva sus colores.</summary>
    public static void DrawPhoto(DrawingContext context, Bitmap bitmap, Rect source, Rect target)
    {
        if (_current is { } layer)
        {
            // El recorte viene en puntos; en Skia va en píxeles.
            var (x, y) = (bitmap.PixelSize.Width / bitmap.Size.Width, bitmap.PixelSize.Height / bitmap.Size.Height);
            layer.Leave(context, Photos.GetValue(bitmap, Copy), new SKRect((float)(source.Left * x), (float)(source.Top * y), (float)(source.Right * x), (float)(source.Bottom * y)), target);
        }
        else
        {
            // Reducida sin promediar, una imagen pierde sus líneas finas: los ejes de una gráfica, las flechas de un diagrama.
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.MediumQuality }))
            {
                context.DrawImage(bitmap, source, target);
            }
        }
    }

    private static SKImage Copy(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var alpha = bitmap.AlphaFormat switch { AlphaFormat.Opaque => SKAlphaType.Opaque, AlphaFormat.Unpremul => SKAlphaType.Unpremul, _ => SKAlphaType.Premul };
        using var pixels = new SKBitmap(new SKImageInfo(size.Width, size.Height, bitmap.Format == PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888, alpha));
        bitmap.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        return SKImage.FromBitmap(pixels);
    }

    private sealed class Layer : IDisposable
    {
        private readonly DrawingContext _context;
        private readonly Rect _area;
        private readonly SKColor _paper;

        /// <summary>Las fotos que esperan a que la hoja esté oscura. Solo lo usa quien pinta la pantalla.</summary>
        private readonly List<(SKImage Image, SKRect Source, SKRect Target, SKMatrix Matrix)> _photos = [];

        public Layer(DrawingContext context, Rect area, SKColorFilter filter, SKColor paper)
        {
            (_context, _area, _paper) = (context, area, paper);
            context.Custom(new Operation(area, canvas =>
            {
                _photos.Clear();
                using var paint = new SKPaint();
                paint.ColorFilter = filter;
                canvas.SaveLayer(area.ToSKRect(), null);
                canvas.SaveLayer(area.ToSKRect(), paint);
            }));
        }

        public void Leave(DrawingContext context, SKImage image, SKRect source, Rect target) =>
            context.Custom(new Operation(target, canvas =>
            {
                using var hole = new SKPaint();
                hole.BlendMode = SKBlendMode.Clear;
                canvas.DrawRect(target.ToSKRect(), hole);
                _photos.Add((image, source, target.ToSKRect(), canvas.TotalMatrix));
            }));

        public void Dispose()
        {
            _current = null;
            _context.Custom(new Operation(_area, canvas =>
            {
                canvas.Restore();
                using var paint = new SKPaint();
                paint.BlendMode = SKBlendMode.DstOver;

                // De la de arriba a la de abajo: cada una va debajo de lo que ya hay.
                foreach (var (image, source, target, matrix) in Enumerable.Reverse(_photos))
                {
                    canvas.Save();
                    canvas.SetMatrix(matrix);
                    canvas.DrawImage(image, source, target, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
                    canvas.Restore();
                }

                // Lo transparente de una foto deja ver la hoja.
                paint.Color = _paper;
                canvas.DrawRect(_area.ToSKRect(), paint);
                canvas.Restore();
            }));
        }
    }

    private sealed class Operation(Rect area, Action<SKCanvas> draw) : ICustomDrawOperation
    {
        public Rect Bounds => area;

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is { } skia)
            {
                using var lease = skia.Lease();
                draw(lease.SkCanvas);
            }
        }

        public void Dispose()
        {
        }
    }
}
