using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TeXSync.Model;
using TeXSync.Rendering;

namespace TeXSync.Tests;

/// <summary>La primera página de un documento dibujada, para mirar el color de sus puntos.</summary>
internal static class PageImages
{
    public static RenderTargetBitmap Draw(Document document)
    {
        var page = PageLayout.Paginate(document)[0];
        var bitmap = new RenderTargetBitmap(new PixelSize((int)page.Size.Width, (int)page.Size.Height), new Vector(96, 96));
        using var context = bitmap.CreateDrawingContext();
        context.FillRectangle(Brushes.White, new Rect(page.Size));
        foreach (var item in page.Items)
        {
            item.Draw(context);
        }

        return bitmap;
    }

    /// <summary>Un mapa de bits pequeño de un solo color.</summary>
    public static RenderTargetBitmap Solid(string rgb)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize(4, 4), new Vector(96, 96));
        using var context = bitmap.CreateDrawingContext();
        context.FillRectangle(new SolidColorBrush(Color.Parse("#" + rgb)), new Rect(0, 0, 4, 4));
        return bitmap;
    }

    /// <summary>El color de un punto, en pulgadas.</summary>
    public static (int Red, int Green, int Blue) Pixel(Bitmap bitmap, double x, double y)
    {
        var pixel = new byte[4];
        var handle = GCHandle.Alloc(pixel, GCHandleType.Pinned);
        bitmap.CopyPixels(new PixelRect((int)(x * 96), (int)(y * 96), 1, 1), handle.AddrOfPinnedObject(), 4, 4);
        handle.Free();
        return bitmap.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? (pixel[0], pixel[1], pixel[2]) : (pixel[2], pixel[1], pixel[0]);
    }
}
