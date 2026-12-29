using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace TeXSync.App;

/// <summary>
/// Una foto de algo que se ve, con los píxeles de la pantalla. Avalonia mide la imagen en puntos pero la recorta en píxeles: puesta
/// sin más, con Windows al 125 o al 150 % se ve solo una parte y ampliada.
/// </summary>
internal sealed class Snapshot : IImage, IDisposable
{
    private readonly RenderTargetBitmap _picture;

    private readonly double _scale;

    /// <param name="scale">Los píxeles de cada punto en su ventana.</param>
    public Snapshot(Control control, double scale)
    {
        _scale = scale;
        Size = control.Bounds.Size;
        _picture = new RenderTargetBitmap(PixelSize.FromSize(Size, scale), new Vector(96 * scale, 96 * scale));
        _picture.Render(control);
    }

    public Size Size { get; }

    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect) => ((IImage)_picture).Draw(context, sourceRect * _scale, destRect);

    public void Dispose() => _picture.Dispose();
}
