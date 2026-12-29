using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace TeXSync.App;

/// <summary>
/// Una foto de algo que se ve, con los píxeles de la pantalla. La escala de Windows se la da quien dibuja, y no la densidad de la imagen:
/// con una distinta de 96, Avalonia agranda dos veces lo que va dentro de algo con sombra, y al ponerla recorta en píxeles lo que mide en puntos.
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
        _picture = new RenderTargetBitmap(PixelSize.FromSize(Size, scale));
        var whole = new RelativeRect(new Rect(Size), RelativeUnit.Absolute);
        using var context = _picture.CreateDrawingContext();
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            context.FillRectangle(new VisualBrush(control) { Stretch = Stretch.None, TileMode = TileMode.None, SourceRect = whole, DestinationRect = whole }, new Rect(Size));
        }
    }

    public Size Size { get; }

    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect) => ((IImage)_picture).Draw(context, sourceRect * _scale, destRect);

    public void Dispose() => _picture.Dispose();
}
