using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Por dónde avanza un degradado.</summary>
public enum GradientPath
{
    /// <summary>En línea recta, en la dirección de su ángulo.</summary>
    Straight,

    /// <summary>En círculos desde el centro de su caja hasta la esquina.</summary>
    Circle,

    /// <summary>En rectángulos desde su foco hasta los lados de la caja.</summary>
    Rectangle,

    /// <summary>Con el contorno de la forma, desde su foco.</summary>
    Shape,
}

/// <summary>
/// Trama de dos colores: ocho filas de ocho puntos, la primera en el byte más alto y el punto de la izquierda en su bit más
/// alto. Un 1 es <paramref name="Foreground"/> y un 0, <paramref name="Background"/>.
/// </summary>
public sealed record ShapePattern(ulong Dots, string Foreground, string Background);

/// <summary>
/// Cómo se repite la imagen de un relleno en mosaico: escala, desplazamiento, volteo de una de cada dos y esquina o lado
/// de la forma desde el que empieza (0 = izquierda o arriba, 0,5 = centro, 1 = derecha o abajo).
/// </summary>
public sealed record PictureTile(double ScaleX = 1, double ScaleY = 1, Length OffsetX = default, Length OffsetY = default, bool MirrorX = false, bool MirrorY = false, double AnchorX = 0, double AnchorY = 0);

/// <summary>Trazo de un contorno: el largo de cada raya y de cada hueco es un múltiplo del grosor.</summary>
public enum LineDash
{
    Solid,
    Dot,
    Dash,
    LongDash,
    DashDot,
    LongDashDot,
    LongDashDotDot,
    ShortDash,
    ShortDot,
    ShortDashDot,
    ShortDashDotDot,
}

/// <summary>Figura de la punta de una línea.</summary>
public enum LineEndKind
{
    Triangle,
    Stealth,
    Diamond,
    Oval,
    Arrow,
}

/// <summary>Punta de una línea: su figura y su ancho y su largo (1 pequeño, 2 mediano, 3 grande).</summary>
public sealed record LineEnd(LineEndKind Kind = LineEndKind.Triangle, int Width = 2, int Length = 2);

/// <summary>
/// Sombra de una forma: su color, su opacidad (0 a 1), el desenfoque y la distancia en puntos y hacia dónde cae (grados en
/// el sentido del reloj desde la derecha).
/// </summary>
public sealed record ShapeShadow(string Color, double Opacity, double Blur, double Distance, double Direction)
{
    /// <summary>Tamaño de la sombra respecto a la forma; un alto negativo la vuelca.</summary>
    public double ScaleX { get; init; } = 1;

    public double ScaleY { get; init; } = 1;

    /// <summary>Inclinación de la sombra, en grados.</summary>
    public double SkewX { get; init; }

    public double SkewY { get; init; }

    /// <summary>Punto de la caja que no se mueve al escalarla o inclinarla (0,5 y 1 = abajo, en medio).</summary>
    public double AnchorX { get; init; } = 0.5;

    public double AnchorY { get; init; } = 1;

    /// <summary>La sombra gira con la forma, en vez de caer siempre hacia el mismo lado.</summary>
    public bool Turns { get; init; } = true;
}

/// <summary>
/// Reflejo de una forma: de <paramref name="StartOpacity"/> en <paramref name="Start"/> a <paramref name="EndOpacity"/> en
/// <paramref name="End"/> (fracciones de su alto, desde el borde que toca), a <paramref name="Distance"/> puntos.
/// </summary>
public sealed record ShapeReflection(double StartOpacity, double EndOpacity, double Start, double End, double Distance, double Blur)
{
    public double Direction { get; init; } = 90;

    public double ScaleY { get; init; } = -1;
}

/// <summary>Halo de un color alrededor de una forma; su radio, en puntos.</summary>
public sealed record ShapeGlow(string Color, double Opacity, double Radius);

/// <summary>Perfil del borde de un bisel.</summary>
public enum BevelProfile
{
    Circle,
    Relaxed,
    Slope,
    Cross,
    Angle,
    Soft,
    Convex,
    Cool,
    Divot,
    Riblet,
    Hard,
    Deco,
}

/// <summary>
/// Borde en relieve de una forma, en puntos: lo que entra en ella y lo que se levanta. <paramref name="Light"/> es de dónde
/// viene la luz, en grados en el sentido del reloj desde arriba.
/// </summary>
public sealed record ShapeBevel(double Width, double Height, BevelProfile Profile, double Light = 0)
{
    /// <summary>Cuánto brilla: 0 es mate; 1, plástico.</summary>
    public double Gloss { get; init; } = 0.5;
}

/// <summary>Efectos de una forma o una imagen; los que no tiene son <c>null</c> o cero.</summary>
public sealed record ShapeEffects
{
    public ShapeShadow? Shadow { get; init; }

    public ShapeShadow? InnerShadow { get; init; }

    public ShapeReflection? Reflection { get; init; }

    public ShapeGlow? Glow { get; init; }

    /// <summary>Ancho, en puntos, en el que se desvanece el borde.</summary>
    public double SoftEdge { get; init; }

    public ShapeBevel? Bevel { get; init; }
}

/// <summary>Correcciones de color de una imagen, en el orden en que se aplican. Los porcentajes van de -1 a 1.</summary>
public sealed record PictureLook
{
    public double Brightness { get; init; }

    public double Contrast { get; init; }

    public bool Grayscale { get; init; }

    /// <summary>Umbral (0 a 1) si se ve solo en blanco y negro.</summary>
    public double? Threshold { get; init; }

    /// <summary>Colores que sustituyen al negro y al blanco de la imagen en grises.</summary>
    public (string Dark, string Light)? Duotone { get; init; }

    /// <summary>Color de la imagen que se ve transparente.</summary>
    public string? Transparent { get; init; }

    public double Opacity { get; init; } = 1;
}

/// <summary>Lo que rodea al texto de una forma, en fracciones de su caja: el rectángulo donde va su texto.</summary>
public readonly record struct InnerBox(double Left, double Top, double Right, double Bottom);
