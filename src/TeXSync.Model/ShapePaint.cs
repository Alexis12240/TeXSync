using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Relleno y contorno de una forma: cambiarlos y saber si cambiaron.</summary>
public static class ShapePaint
{
    /// <summary>La forma se puede rellenar: ni es una línea ni una imagen, un gráfico o un diagrama.</summary>
    public static bool CanFill(Shape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        return shape.Leaves().Any(Filled);
    }

    /// <summary>
    /// La forma (o cada una de su grupo) rellena de <paramref name="color"/>, que se aclara hacia arriba con
    /// <paramref name="fade"/>; <c>null</c> la deja sin relleno.
    /// </summary>
    public static Shape Fill(Shape shape, string? color, bool fade = false) => Each(shape, Filled, s => s with
    {
        Fill = color,
        FillOpacity = 1,
        Gradient = color is not null && fade ? Fade(color) : null,
        Pattern = null,
        FillPicture = null,
        FillTiled = false,
        Tile = null,
        FillInsets = null,
        FillCrop = null,
        PictureLook = null,
    });

    /// <summary>El contorno de la forma (o de cada una de su grupo) de este color; <c>null</c> lo quita.</summary>
    public static Shape Line(Shape shape, string? color) => Each(shape, Lined, s => s with { Line = color, LineGradient = null, LineOpacity = 1 });

    /// <summary>El grosor del contorno, en puntos; si no tenía, le pone uno.</summary>
    public static Shape LineWidth(Shape shape, double points) => Each(shape, Lined, s => Outlined(s) with { LineWidth = points });

    /// <summary>Las rayas del contorno; si no tenía, le pone uno.</summary>
    public static Shape Dash(Shape shape, LineDash dash) => Each(shape, Lined, s => Outlined(s) with { Dash = dash });

    /// <summary>El degradado de arriba abajo que acaba en <paramref name="color"/>.</summary>
    public static ShapeGradient Fade(string color)
    {
        ArgumentNullException.ThrowIfNull(color);
        var light = string.Concat(Enumerable.Range(0, 3).Select(i => (255 - ((255 - Convert.ToInt32(color.Substring(i * 2, 2), 16)) * 2 / 5)).ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
        return new ShapeGradient([new GradientStop(0, light, 1), new GradientStop(1, color, 1)], 90);
    }

    /// <summary>Huella del relleno de una forma suelta. De una imagen solo cuenta que la hay: al pegarla cambia de nombre.</summary>
    public static ulong FillFingerprint(Shape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        var hash = new Fnv64().Add(shape.Fill).Add(Bits(shape.FillOpacity)).Add(shape.FillPicture is not null);
        hash = shape.Pattern is { } pattern ? hash.Add(pattern.Dots).Add(pattern.Foreground).Add(pattern.Background) : hash;
        return Add(hash, shape.Gradient).Value;
    }

    /// <summary>Huella del contorno de una forma suelta.</summary>
    public static ulong LineFingerprint(Shape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        return Add(new Fnv64().Add(shape.Line).Add(Bits(shape.LineOpacity)).Add(Bits(shape.LineWidth)).Add((ulong)shape.Dash), shape.LineGradient).Value;
    }

    /// <summary>Huella del relleno y el contorno de la forma y de las de su grupo.</summary>
    internal static ulong Fingerprint(Shape shape) =>
        shape.Leaves().Aggregate(new Fnv64(), (hash, leaf) => hash.Add(FillFingerprint(leaf)).Add(LineFingerprint(leaf))).Value;

    private static Fnv64 Add(Fnv64 hash, ShapeGradient? gradient) => gradient is null ? hash
        : gradient.Stops.Aggregate(hash.Add("gradient").Add(Bits(gradient.Angle)), (h, stop) => h.Add(stop.Color).Add(Bits(stop.Offset)).Add(Bits(stop.Opacity)));

    private static ulong Bits(double value) => BitConverter.DoubleToUInt64Bits(value);

    private static bool Lined(Shape shape) => shape.Picture is null && !shape.IsDrawnWhole;

    private static bool Filled(Shape shape) => Lined(shape) && !(shape.Geometry == ShapeGeometry.Line && shape.Paths.IsEmpty);

    private static Shape Outlined(Shape shape) => shape.Line is null ? shape with { Line = Editing.ShapeLine, LineOpacity = 1 } : shape;

    private static Shape Each(Shape shape, Func<Shape, bool> takes, Func<Shape, Shape> change)
    {
        ArgumentNullException.ThrowIfNull(shape);
        return shape.Children.IsEmpty ? takes(shape) ? change(shape) : shape : shape with { Children = [.. shape.Children.Select(c => Each(c, takes, change))] };
    }
}
