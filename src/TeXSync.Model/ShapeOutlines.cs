using System.Collections.Immutable;

namespace TeXSync.Model;

/// <summary>
/// Contornos de las formas predefinidas que no son un rectángulo, una elipse, un triángulo, un rombo, una flecha o una
/// línea, como trazados en fracciones de su caja: el dibujo y los formatos que no tienen esa forma (VML, RTF) los usan tal
/// cual. Las proporciones siguen los valores de Word por defecto (un cuarto del lado corto, etc.).
/// </summary>
public static class ShapeOutlines
{
    /// <summary>Los trazados con que se dibuja la forma: su contorno libre, el de su forma predefinida o vacío si es de las sencillas.</summary>
    public static ImmutableArray<ShapePath> Outline(this Shape shape)
    {
        ArgumentNullException.ThrowIfNull(shape);
        return !shape.Paths.IsEmpty ? shape.Paths : Preset(shape.Geometry, shape.Width.Emu, shape.Height.Emu);
    }

    /// <summary>
    /// Esquinas de un triángulo, un rombo o una flecha, en fracciones de su caja; vacío si es otra forma. En las flechas
    /// el cuerpo ocupa la mitad del alto y la punta tanto como la mitad del lado corto.
    /// </summary>
    public static ImmutableArray<(double X, double Y)> Corners(ShapeGeometry geometry, double width, double height)
    {
        var head = Math.Min(width, height) / 2;
        var (hx, hy) = (head / Math.Max(width, 1), head / Math.Max(height, 1));
        return geometry switch
        {
            ShapeGeometry.Triangle => [(0.5, 0), (1, 1), (0, 1)],
            ShapeGeometry.RightTriangle => [(0, 0), (1, 1), (0, 1)],
            ShapeGeometry.Diamond => [(0.5, 0), (1, 0.5), (0.5, 1), (0, 0.5)],
            ShapeGeometry.RightArrow => [(0, 0.25), (1 - hx, 0.25), (1 - hx, 0), (1, 0.5), (1 - hx, 1), (1 - hx, 0.75), (0, 0.75)],
            ShapeGeometry.LeftArrow => [(1, 0.25), (hx, 0.25), (hx, 0), (0, 0.5), (hx, 1), (hx, 0.75), (1, 0.75)],
            ShapeGeometry.DownArrow => [(0.25, 0), (0.25, 1 - hy), (0, 1 - hy), (0.5, 1), (1, 1 - hy), (0.75, 1 - hy), (0.75, 0)],
            ShapeGeometry.UpArrow => [(0.25, 1), (0.25, hy), (0, hy), (0.5, 0), (1, hy), (0.75, hy), (0.75, 1)],
            _ => [],
        };
    }

    /// <summary>Contorno de una forma predefinida en una caja de <paramref name="width"/> × <paramref name="height"/>; vacío si es de las sencillas.</summary>
    public static ImmutableArray<ShapePath> Preset(ShapeGeometry geometry, double width, double height)
    {
        (width, height) = (Math.Max(width, 1), Math.Max(height, 1));
        var shortest = Math.Min(width, height);
        double X(double fraction) => fraction * shortest / width;
        double Y(double fraction) => fraction * shortest / height;
        return geometry switch
        {
            ShapeGeometry.Pentagon => Polygon((0.5, 0), (1, 0.382), (0.809, 1), (0.191, 1), (0, 0.382)),
            ShapeGeometry.Hexagon => Polygon((X(0.25), 0), (1 - X(0.25), 0), (1, 0.5), (1 - X(0.25), 1), (X(0.25), 1), (0, 0.5)),
            ShapeGeometry.Octagon => Polygon(
                (X(0.2929), 0), (1 - X(0.2929), 0), (1, Y(0.2929)), (1, 1 - Y(0.2929)), (1 - X(0.2929), 1), (X(0.2929), 1), (0, 1 - Y(0.2929)), (0, Y(0.2929))),
            ShapeGeometry.FlowchartData => Polygon((0.2, 0), (1, 0), (0.8, 1), (0, 1)),
            ShapeGeometry.Parallelogram => Polygon((X(0.25), 0), (1, 0), (1 - X(0.25), 1), (0, 1)),
            ShapeGeometry.Trapezoid => Polygon((X(0.25), 0), (1 - X(0.25), 0), (1, 1), (0, 1)),
            ShapeGeometry.Plus => Polygon(
                (X(0.25), 0), (1 - X(0.25), 0), (1 - X(0.25), Y(0.25)), (1, Y(0.25)), (1, 1 - Y(0.25)), (1 - X(0.25), 1 - Y(0.25)),
                (1 - X(0.25), 1), (X(0.25), 1), (X(0.25), 1 - Y(0.25)), (0, 1 - Y(0.25)), (0, Y(0.25)), (X(0.25), Y(0.25))),
            ShapeGeometry.Star4 => Star(4, 0.25, 1, 1),
            ShapeGeometry.Star5 => Star(5, 0.38196, 1.05146, 1.10557),
            ShapeGeometry.Star6 => Star(6, 0.57736, 1.1547, 1),
            ShapeGeometry.Heart => [Path(
                new PathStep(PathCommand.Move, 0.5, 0.25),
                new PathStep(PathCommand.Curve, 0.5, 1, 0.70833, -1 / 3.0, 1.52083, 0.25),
                new PathStep(PathCommand.Curve, 0.5, 0.25, -0.52083, 0.25, 0.29167, -1 / 3.0),
                new PathStep(PathCommand.Close))],
            ShapeGeometry.RectangularCallout => Polygon((0, 0), (1, 0), (1, 1), (0.41667, 1), (0.29167, 1.125), (0.167, 1), (0, 1)),
            ShapeGeometry.RoundedCallout => RoundedCallout(X(1 / 6.0), Y(1 / 6.0)),
            ShapeGeometry.OvalCallout => OvalCallout(),
            ShapeGeometry.FlowchartTerminator => Terminator(),
            ShapeGeometry.FlowchartDocument => [Path(
                new PathStep(PathCommand.Move, 0, 0),
                new PathStep(PathCommand.Line, 1, 0),
                new PathStep(PathCommand.Line, 1, 0.80194),
                new PathStep(PathCommand.Curve, 0, 0.93389, 0.5, 0.80194, 0.5, 1.1075),
                new PathStep(PathCommand.Close))],
            ShapeGeometry.FlowchartPredefinedProcess =>
            [
                .. Polygon((0, 0), (1, 0), (1, 1), (0, 1)),
                Path(new PathStep(PathCommand.Move, 0.125, 0), new PathStep(PathCommand.Line, 0.125, 1)) with { Filled = false },
                Path(new PathStep(PathCommand.Move, 0.875, 0), new PathStep(PathCommand.Line, 0.875, 1)) with { Filled = false },
            ],
            ShapeGeometry.FlowchartManualInput => Polygon((0, 0.2), (1, 0), (1, 1), (0, 1)),
            _ => [],
        };
    }

    private static ShapePath Path(params PathStep[] steps) => new([.. steps]);

    private static ImmutableArray<ShapePath> Polygon(params (double X, double Y)[] points) =>
        [Path([new PathStep(PathCommand.Move, points[0].X, points[0].Y), .. points.Skip(1).Select(p => new PathStep(PathCommand.Line, p.X, p.Y)), new PathStep(PathCommand.Close)])];

    /// <summary>Estrella de <paramref name="points"/> puntas con la primera arriba; los entrantes, a <paramref name="inner"/> del radio. Se ensancha y se alarga hasta llenar su caja.</summary>
    private static ImmutableArray<ShapePath> Star(int points, double inner, double wide, double tall)
    {
        var corners = new (double X, double Y)[points * 2];
        for (var i = 0; i < corners.Length; i++)
        {
            var angle = (-Math.PI / 2) + (i * Math.PI / points);
            var radius = i % 2 == 0 ? 0.5 : 0.5 * inner;
            corners[i] = (0.5 + (radius * wide * Math.Cos(angle)), (0.5 + (radius * Math.Sin(angle))) * tall);
        }

        return Polygon(corners);
    }

    /// <summary>Un cuarto de elipse de (x0, y0) a (x1, y1) con las tangentes en los ejes, como curva de Bézier.</summary>
    private static PathStep Quarter(double x0, double y0, double x1, double y1, bool horizontalFirst)
    {
        const double K = 0.5523;
        return horizontalFirst
            ? new PathStep(PathCommand.Curve, x1, y1, x0 + ((x1 - x0) * K), y0, x1, y1 - ((y1 - y0) * K))
            : new PathStep(PathCommand.Curve, x1, y1, x0, y0 + ((y1 - y0) * K), x1 - ((x1 - x0) * K), y1);
    }

    /// <summary>Rectángulo de lados cortos redondeados del todo, como el terminador de los diagramas de flujo.</summary>
    private static ImmutableArray<ShapePath> Terminator()
    {
        const double rx = 0.16088;
        const double ry = 0.5;
        return [Path(
            new PathStep(PathCommand.Move, rx, 0),
            new PathStep(PathCommand.Line, 1 - rx, 0),
            Quarter(1 - rx, 0, 1, ry, horizontalFirst: true),
            new PathStep(PathCommand.Line, 1, 1 - ry),
            Quarter(1, 1 - ry, 1 - rx, 1, horizontalFirst: false),
            new PathStep(PathCommand.Line, rx, 1),
            Quarter(rx, 1, 0, 1 - ry, horizontalFirst: true),
            new PathStep(PathCommand.Line, 0, ry),
            Quarter(0, ry, rx, 0, horizontalFirst: false),
            new PathStep(PathCommand.Close))];
    }

    /// <summary>Llamada rectangular de esquinas redondeadas, con la punta abajo a la izquierda.</summary>
    private static ImmutableArray<ShapePath> RoundedCallout(double rx, double ry) =>
        [Path(
            new PathStep(PathCommand.Move, rx, 0),
            new PathStep(PathCommand.Line, 1 - rx, 0),
            Quarter(1 - rx, 0, 1, ry, horizontalFirst: true),
            new PathStep(PathCommand.Line, 1, 1 - ry),
            Quarter(1, 1 - ry, 1 - rx, 1, horizontalFirst: false),
            new PathStep(PathCommand.Line, 0.41667, 1),
            new PathStep(PathCommand.Line, 0.292, 1.125),
            new PathStep(PathCommand.Line, 0.167, 1),
            new PathStep(PathCommand.Line, rx, 1),
            Quarter(rx, 1, 0, 1 - ry, horizontalFirst: true),
            new PathStep(PathCommand.Line, 0, ry),
            Quarter(0, ry, rx, 0, horizontalFirst: false),
            new PathStep(PathCommand.Close))];

    /// <summary>Llamada ovalada: la elipse se abre abajo a la izquierda para la punta.</summary>
    private static ImmutableArray<ShapePath> OvalCallout()
    {
        // Puntos de la elipse donde nace la punta, a 110° y 130° (desde la derecha, en el sentido del reloj).
        static (double X, double Y) On(double degrees) => (0.5 + (0.5 * Math.Cos(degrees * Math.PI / 180)), 0.5 + (0.5 * Math.Sin(degrees * Math.PI / 180)));
        var steps = new List<PathStep>();
        var (sx, sy) = On(130);
        steps.Add(new PathStep(PathCommand.Move, sx, sy));

        // De 130° a 470° (110° de la vuelta siguiente) en arcos de 20°, aproximados con curvas.
        for (var a = 130.0; a < 470 - 0.01; a += 20)
        {
            var (x0, y0) = On(a);
            var (x3, y3) = On(a + 20);
            var k = 4.0 / 3 * Math.Tan(20 * Math.PI / 180 / 4);
            var (t0x, t0y) = (-Math.Sin(a * Math.PI / 180) * 0.5, Math.Cos(a * Math.PI / 180) * 0.5);
            var (t3x, t3y) = (-Math.Sin((a + 20) * Math.PI / 180) * 0.5, Math.Cos((a + 20) * Math.PI / 180) * 0.5);
            steps.Add(new PathStep(PathCommand.Curve, x3, y3, x0 + (k * t0x), y0 + (k * t0y), x3 - (k * t3x), y3 - (k * t3y)));
        }

        steps.Add(new PathStep(PathCommand.Line, 0.292, 1.125));
        steps.Add(new PathStep(PathCommand.Close));
        return [new ShapePath([.. steps])];
    }

    /// <summary>Las curvas de los curvados que se eligen en el menú, con sus ajustes de siempre; ninguna en los demás.</summary>
    public static ImmutableArray<ShapePath> Curves(TextWarp warp)
    {
        const double Round = 0.27614; // Lo que se aleja el punto de control de un cuarto de elipse, en fracciones de la caja.
        static ShapePath Line(double left, double right) => new([new(PathCommand.Move, 0, left), new(PathCommand.Line, 1, right)]);
        static ShapePath Wave(double y) => new([new(PathCommand.Move, 0, y), new(PathCommand.Curve, 1, y, 1 / 3.0, y - (5 / 12.0), 2 / 3.0, y + (5 / 12.0))]);
        static ShapePath Arch(double top) => new(
        [
            new(PathCommand.Move, 0, 0.5),
            new(PathCommand.Curve, 0.5, top, 0, 0.5 + ((top - 0.5) * 2 * Round), 0.5 - Round, top),
            new(PathCommand.Curve, 1, 0.5, 0.5 + Round, top, 1, 0.5 + ((top - 0.5) * 2 * Round)),
        ]);
        return warp switch
        {
            TextWarp.ArchUp => [Arch(0)],
            TextWarp.ArchDown => [Arch(1)],
            TextWarp.Wave => [Wave(0.125), Wave(0.875)],
            TextWarp.SlantUp => [Line(0.55556, 0), Line(1, 0.44444)],
            TextWarp.SlantDown => [Line(0, 0.55556), Line(0.44444, 1)],
            _ => [],
        };
    }
}
