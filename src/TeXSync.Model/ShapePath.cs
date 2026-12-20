using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>Paso de un contorno libre.</summary>
public enum PathCommand
{
    Move,
    Line,

    /// <summary>Curva de Bézier cúbica con sus dos puntos de control.</summary>
    Curve,
    Close,
}

/// <summary>
/// Un paso de un contorno libre: adónde va (<paramref name="X"/>, <paramref name="Y"/>) y, en una curva, sus puntos de
/// control, en fracciones del ancho y el alto de la caja de la forma (0 a 1; puede salirse).
/// </summary>
public readonly record struct PathStep(PathCommand Command, double X = 0, double Y = 0, double X1 = 0, double Y1 = 0, double X2 = 0, double Y2 = 0);

/// <summary>Trazado de un contorno libre (<c>a:path</c>): se rellena, se traza su línea o las dos cosas.</summary>
public sealed record ShapePath(ImmutableArray<PathStep> Steps, bool Filled = true, bool Stroked = true);

/// <summary>Color de un degradado en un punto de su recorrido (0 = principio, 1 = final).</summary>
public readonly record struct GradientStop(double Offset, string Color);

/// <summary>
/// Relleno degradado: recto, en la dirección <paramref name="Angle"/> (grados en el sentido del reloj; 0 = de izquierda a
/// derecha, 90 = de arriba abajo), o <paramref name="Radial"/>, del centro hacia fuera.
/// </summary>
public sealed record ShapeGradient(ImmutableArray<GradientStop> Stops, double Angle = 0, bool Radial = false);
