namespace TeXSync.Model;

/// <summary>Desde dónde se mide la posición de un marco.</summary>
public enum FrameAnchor
{
    /// <summary>El texto que lo rodea.</summary>
    Text,
    Margin,
    Page,
}

/// <summary>Marco de un párrafo (<c>w:framePr</c>): su ancho y dónde va.</summary>
/// <param name="Width">Ancho; <c>null</c> si es el de su texto.</param>
/// <param name="Horizontal">Desde dónde se mide <paramref name="X"/>.</param>
/// <param name="Alignment">Lado al que se pega; <see cref="PositionAlignment.None"/> si manda <paramref name="X"/>.</param>
/// <param name="X">Distancia al borde izquierdo.</param>
/// <param name="Vertical">Desde dónde se mide <paramref name="Y"/>.</param>
/// <param name="Y">Distancia al borde de arriba.</param>
public sealed record ParagraphFrame(Length? Width, FrameAnchor Horizontal, PositionAlignment Alignment, Length X, FrameAnchor Vertical, Length Y)
{
    /// <summary>Lado al que se pega en vertical; <see cref="PositionAlignment.None"/> si manda <see cref="Y"/>.</summary>
    public PositionAlignment VerticalAlignment { get; init; }

    /// <summary>Alto mínimo o, con <see cref="ExactHeight"/>, exacto; <c>null</c> si es el de su texto.</summary>
    public Length? Height { get; init; }

    public bool ExactHeight { get; init; }

    /// <summary>Distancia al texto a los lados.</summary>
    public Length HorizontalSpace { get; init; }

    /// <summary>Distancia al texto por arriba y por abajo.</summary>
    public Length VerticalSpace { get; init; }

    /// <summary>El texto sigue a su lado; si no, solo encima y debajo.</summary>
    public bool Beside { get; init; } = true;
}
