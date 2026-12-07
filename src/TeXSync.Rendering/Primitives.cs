using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Lo que se dibuja en una página, en DIP (1/96 in) desde su esquina superior izquierda.</summary>
internal abstract record Primitive
{
    public abstract Rect Bounds { get; }

    public abstract Primitive Offset(Vector by);

    public abstract void Draw(DrawingContext context);
}

/// <summary>Una línea de texto ya maquetada; <see cref="Origin"/> es su esquina superior izquierda.</summary>
internal sealed record TextPrimitive(TextLine Line, Point Origin) : Primitive
{
    public override Rect Bounds => new(Origin.X, Origin.Y, Line.WidthIncludingTrailingWhitespace, Line.Height);

    public override Primitive Offset(Vector by) => this with { Origin = Origin + by };

    public override void Draw(DrawingContext context) => Line.Draw(context, Origin);
}

/// <summary>Borde de tabla o celda.</summary>
internal sealed record LinePrimitive(Point From, Point To, Border Border) : Primitive
{
    public override Rect Bounds => new Rect(From, To).Inflate(Units.FromPoints(Border.WidthPoints) / 2);

    public override Primitive Offset(Vector by) => this with { From = From + by, To = To + by };

    public override void Draw(DrawingContext context)
    {
        var width = Math.Max(Units.FromPoints(Border.WidthPoints), 0.75);
        var brush = Units.Brush(Border.Color) ?? Brushes.Black;
        var dash = Border.Style switch
        {
            BorderStyle.Dotted => DashStyle.Dot,
            BorderStyle.Dashed => DashStyle.Dash,
            _ => null,
        };
        if (Border.Style == BorderStyle.DoubleLine)
        {
            // Dos trazos finos separados por un hueco del mismo grosor.
            var thin = new Pen(brush, width / 3);
            var horizontal = Math.Abs(To.Y - From.Y) < Math.Abs(To.X - From.X);
            var shift = horizontal ? new Vector(0, width / 3) : new Vector(width / 3, 0);
            context.DrawLine(thin, From - shift, To - shift);
            context.DrawLine(thin, From + shift, To + shift);
            return;
        }

        context.DrawLine(new Pen(brush, Border.Style == BorderStyle.Thick ? width * 2 : width, dash), From, To);
    }
}

/// <summary>
/// Imagen en su tamaño y posición. <see cref="Bitmap"/> es <c>null</c> si Avalonia no sabe decodificarla
/// (EMF, WMF, SVG...): se dibuja un marco en su lugar.
/// </summary>
internal sealed record ImagePrimitive(Bitmap? Bitmap, Rect Box) : Primitive
{
    private static readonly Pen Placeholder = new(Brushes.Gray, 1, DashStyle.Dash);

    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
        if (Bitmap is null)
        {
            context.DrawRectangle(Brushes.WhiteSmoke, Placeholder, Box);
            return;
        }

        context.DrawImage(Bitmap, new Rect(Bitmap.Size), Box);
    }
}
