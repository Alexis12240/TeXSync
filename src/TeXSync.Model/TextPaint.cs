namespace TeXSync.Model;

/// <summary>
/// Aspecto de las letras de un WordArt con todo su detalle: paradas del degradado, grosor y trazo del contorno, y medidas de
/// los efectos. Los atributos sencillos de <see cref="RunFormat"/> (contorno, degradado, efectos e iluminado) dicen qué hay;
/// esto, cómo es, mientras no se cambien.
/// </summary>
public sealed class TextPaint : IEquatable<TextPaint>
{
    private readonly ulong _key;

    /// <param name="look">Solo cuentan su relleno, su línea y sus efectos.</param>
    /// <param name="filled">El relleno es el suyo; si no, el color del texto.</param>
    /// <param name="color">Color con el que se leyó el texto.</param>
    public TextPaint(Shape look, bool filled, string? color)
    {
        ArgumentNullException.ThrowIfNull(look);
        (Look, Filled, Color) = (look, filled, color);
        var hash = new Fnv64().Add("tp").Add(filled).Add(color).Add(look.Fill).Add(look.Line).Add(BitConverter.DoubleToUInt64Bits(look.FillOpacity)).Add(BitConverter.DoubleToUInt64Bits(look.LineOpacity))
            .Add(BitConverter.DoubleToUInt64Bits(look.LineWidth)).Add((ulong)look.Dash).Add(look.Pattern?.ToString()).Add(look.Effects?.ToString()).Add(look.FillPicture);
        foreach (var gradient in new[] { look.Gradient, look.LineGradient })
        {
            hash = hash.Add("g").Add((ulong)(gradient?.Path ?? 0)).Add(BitConverter.DoubleToUInt64Bits(gradient?.Angle ?? 0));
            foreach (var stop in gradient?.Stops ?? [])
            {
                hash = hash.Add(stop.ToString());
            }
        }

        _key = hash.Value;
    }

    /// <summary>Huella de todo lo que se ve.</summary>
    internal ulong Key => _key;

    public Shape Look { get; }

    public bool Filled { get; }

    public string? Color { get; }

    /// <summary>Las letras se ven con la forma dada, y no con un color liso.</summary>
    public static Shape? Of(RunFormat format, string? color)
    {
        var paint = format.Paint;
        if (paint is null && format.Outline is null && format.Effects == TextEffects.None && format.Glow is null && format.Gradient is null)
        {
            return null;
        }

        // Lo que se cambió después de leerlo es como lo pone Word desde su galería.
        var look = paint?.Look;
        var shape = new Shape(default, default, []) { Fill = color ?? "000000", Line = null };
        if (paint is { Filled: true } && paint.Color == format.Color && format.Gradient == EndOf(paint.Look))
        {
            shape = shape with { Fill = look!.Fill, FillOpacity = look.FillOpacity, Gradient = look.Gradient, Pattern = look.Pattern, FillPicture = look.FillPicture, FillTiled = look.FillTiled, Tile = look.Tile, FillCrop = look.FillCrop, FillInsets = look.FillInsets };
        }
        else if (format.Gradient is { } end)
        {
            shape = shape with { Gradient = new ShapeGradient([new(0, color ?? "000000"), new(1, end)], 90) };
        }

        if (format.Outline is { } outline)
        {
            shape = look is not null && LineOf(look) == outline
                ? shape with { Line = look.Line, LineGradient = look.LineGradient, LineOpacity = look.LineOpacity, LineWidth = look.LineWidth, Dash = look.Dash, RoundJoin = look.RoundJoin }
                : shape with { Line = outline, LineWidth = 0.75 };
        }

        var was = look?.Effects;
        var effects = new ShapeEffects
        {
            Shadow = !format.Effects.HasFlag(TextEffects.Shadow) ? null : was is { Shadow: not null } or { InnerShadow: not null } ? was.Shadow : new ShapeShadow("000000", 0.4, 3, 3, 45),
            InnerShadow = format.Effects.HasFlag(TextEffects.Shadow) ? was?.InnerShadow : null,
            Reflection = !format.Effects.HasFlag(TextEffects.Reflection) ? null : was?.Reflection ?? new ShapeReflection(0.55, 0.003, 0, 0.455, 0, 0.5),
            Bevel = !format.Effects.HasFlag(TextEffects.Bevel) ? null : was?.Bevel ?? new ShapeBevel(3, 3, BevelProfile.Circle),
            Glow = format.Glow is not { } glow ? null : was?.Glow is { } halo && halo.Color == glow ? halo : new ShapeGlow(glow, 0.4, 5),
        };
        return effects == new ShapeEffects() ? shape : shape with { Effects = effects };
    }

    /// <summary>El formato con este aspecto y los atributos sencillos que lo resumen.</summary>
    public RunFormat On(RunFormat format) => format with
    {
        Paint = this,
        Outline = LineOf(Look),
        Gradient = Filled ? EndOf(Look) : null,
        Glow = Look.Effects?.Glow?.Color,
        Effects = (Look.Effects is { Shadow: not null } or { InnerShadow: not null } ? TextEffects.Shadow : 0) | (Look.Effects?.Reflection is null ? 0 : TextEffects.Reflection) | (Look.Effects?.Bevel is null ? 0 : TextEffects.Bevel),
    };

    private static string? LineOf(Shape look) => look.Line ?? look.LineGradient?.Stops[0].Color;

    private static string? EndOf(Shape look) => look.Gradient?.Stops[^1].Color;

    public bool Equals(TextPaint? other) => other is not null && other._key == _key;

    public override bool Equals(object? obj) => Equals(obj as TextPaint);

    public override int GetHashCode() => _key.GetHashCode();
}
