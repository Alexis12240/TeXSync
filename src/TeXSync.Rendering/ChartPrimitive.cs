using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Un gráfico dibujado en su caja con los datos que guarda y el aspecto que dice su archivo (<see cref="ChartPainter"/>).</summary>
internal sealed record ChartPrimitive(Chart Chart, Rect Box) : Primitive
{
    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
        if (Box.Width < 8 || Box.Height < 8)
        {
            return;
        }

        // El gráfico se compone en puntos, como en Office.
        var unit = Units.FromPoints(1);
        using (context.PushClip(Box))
        using (context.PushTransform(Matrix.CreateScale(unit, unit) * Matrix.CreateTranslation(Box.X, Box.Y)))
        {
            new ChartPainter(context, Chart, Box.Width / unit, Box.Height / unit).Draw();
        }
    }
}

/// <summary>
/// Un dibujo hecho de otros elementos (las formas de un SmartArt) que se ve entero y no se edita por dentro: su texto
/// no cuenta como líneas de un párrafo.
/// </summary>
internal sealed record PicturePrimitive(ImmutableArray<Primitive> Items, Rect Box) : Primitive
{
    public override Rect Bounds => Box;

    /// <summary>Colocación si flota sobre la página.</summary>
    public FloatingPlacement? Placement { get; init; }

    public override FloatingPlacement? Floating => Placement;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by), Items = [.. Items.Select(i => i.Offset(by))] };

    public override void Draw(DrawingContext context)
    {
        foreach (var item in Items)
        {
            item.Draw(context);
        }
    }
}
