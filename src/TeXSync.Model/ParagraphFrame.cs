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
public sealed record ParagraphFrame(Length? Width, FrameAnchor Horizontal, PositionAlignment Alignment, Length X, FrameAnchor Vertical, Length Y);
