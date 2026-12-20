using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.Rtf;

/// <summary>
/// Las propiedades de forma del RTF que no son un número suelto, en los dos sentidos: contornos libres
/// (<c>pVertices</c>, <c>pSegmentInfo</c>) y degradados (<c>fillType</c>, <c>fillAngle</c>, <c>fillFocus</c>).
/// </summary>
internal static class RtfShapes
{
    /// <summary>Color del RTF (rojo en el byte bajo) en RGB hexadecimal.</summary>
    public static string Color(long bgr) => $"{bgr & 0xFF:X2}{(bgr >> 8) & 0xFF:X2}{(bgr >> 16) & 0xFF:X2}";

    public static long Bgr(string color)
    {
        var value = Convert.FromHexString(color);
        return value[0] | (value[1] << 8) | (value[2] << 16);
    }

    /// <summary>Número con 16 bits de fracción.</summary>
    public static long Fixed(double value) => (long)Math.Round(value * 65536);

    private static long? Number(string? text) => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>Elementos de una lista (<c>tamaño;cuántos;uno;otro...</c>).</summary>
    private static string[] Items(string? list) => list?.Split(';', StringSplitOptions.TrimEntries) is { Length: > 2 } parts ? [.. parts.Skip(2).Where(p => p.Length > 0)] : [];

    private static List<(double X, double Y)> Pairs(string? list) =>
    [
        .. Items(list).Select(i => i.Trim('(', ')').Split(',')).Where(p => p.Length == 2)
            .Select(p => (X: (double)(Number(p[0]) ?? 0), Y: (double)(Number(p[1]) ?? 0))),
    ];

    /// <summary>
    /// Contorno libre. Cada segmento es una orden con su cuenta de puntos en los 13 bits bajos: 0 línea, 1 curva,
    /// 2 mover, 3 cerrar, 4 fin del trazado; las demás son marcas (0xAA sin relleno, 0xAB sin línea). Sin segmentos,
    /// <c>shapePath</c> dice si los puntos van en línea o en curva y si se cierra.
    /// </summary>
    public static ImmutableArray<ShapePath> Paths(Func<string, string?> property)
    {
        var points = Pairs(property("pVertices"));
        if (points.Count < 2)
        {
            return [];
        }

        double Side(string name, double fallback) => Number(property(name)) ?? fallback;
        var (left, top) = (Side("geoLeft", 0), Side("geoTop", 0));
        var (width, height) = (Math.Max(Side("geoRight", 21600) - left, 1), Math.Max(Side("geoBottom", 21600) - top, 1));
        var all = points.Select(p => (X: (p.X - left) / width, Y: (p.Y - top) / height)).ToList();

        var segments = Items(property("pSegmentInfo")).Select(s => (int)(Number(s) ?? 0)).ToList();
        if (segments.Count == 0)
        {
            var kind = Number(property("shapePath")) ?? 1;
            var rest = points.Count - 1;
            segments = [0x4000, kind is 2 or 3 ? 0x2000 | (rest / 3) : rest, .. kind is 1 or 3 ? (int[])[0x6001] : []];
        }

        var paths = ImmutableArray.CreateBuilder<ShapePath>();
        var steps = ImmutableArray.CreateBuilder<PathStep>();
        var (at, filled, stroked) = (0, true, true);
        void End()
        {
            if (steps.Count > 1)
            {
                paths.Add(new ShapePath(steps.ToImmutable(), filled, stroked));
            }

            steps.Clear();
            (filled, stroked) = (true, true);
        }

        foreach (var segment in segments)
        {
            var count = segment & 0x1FFF;
            switch (segment >> 13)
            {
                case 0:
                    for (var i = 0; i < Math.Max(count, 1) && at < all.Count; i++, at++)
                    {
                        steps.Add(new PathStep(PathCommand.Line, all[at].X, all[at].Y));
                    }

                    break;
                case 1:
                    for (var i = 0; i < Math.Max(count, 1) && at + 2 < all.Count; i++, at += 3)
                    {
                        steps.Add(new PathStep(PathCommand.Curve, all[at + 2].X, all[at + 2].Y, all[at].X, all[at].Y, all[at + 1].X, all[at + 1].Y));
                    }

                    break;
                case 2 when at < all.Count:
                    steps.Add(new PathStep(PathCommand.Move, all[at].X, all[at].Y));
                    at++;
                    break;
                case 3:
                    steps.Add(new PathStep(PathCommand.Close));
                    break;
                case 4:
                    End();
                    break;
                case 5 when segment >> 8 == 0xAA:
                    filled = false;
                    break;
                case 5 when segment >> 8 == 0xAB:
                    stroked = false;
                    break;
                case 5 when segment >> 8 is > 0xA0 and < 0xAA:
                    return []; // Arcos y otras órdenes que ningún programa actual escribe en un contorno libre.
            }
        }

        End();
        return paths.ToImmutable();
    }

    /// <summary>Escribe un contorno libre en una caja de 21600 × 21600.</summary>
    public static void WritePaths(ImmutableArray<ShapePath> paths, Action<string, object> property)
    {
        if (paths.IsEmpty)
        {
            return;
        }

        var points = new List<string>();
        var segments = new List<int>();
        void Add(double x, double y) => points.Add(string.Create(CultureInfo.InvariantCulture, $"({(long)Math.Round(x * 21600)},{(long)Math.Round(y * 21600)})"));
        foreach (var path in paths)
        {
            if (!path.Filled)
            {
                segments.Add(0xAA00);
            }

            if (!path.Stroked)
            {
                segments.Add(0xAB00);
            }

            foreach (var step in path.Steps)
            {
                if (step.Command == PathCommand.Curve)
                {
                    Add(step.X1, step.Y1);
                    Add(step.X2, step.Y2);
                }

                if (step.Command != PathCommand.Close)
                {
                    Add(step.X, step.Y);
                }

                segments.Add(step.Command switch
                {
                    PathCommand.Move => 0x4000,
                    PathCommand.Line => 0x0001,
                    PathCommand.Curve => 0x2001,
                    _ => 0x6001,
                });
            }

            segments.Add(0x8000);
        }

        property("geoLeft", 0);
        property("geoTop", 0);
        property("geoRight", 21600);
        property("geoBottom", 21600);
        property("shapePath", 4);
        property("pVertices", string.Create(CultureInfo.InvariantCulture, $"8;{points.Count};{string.Join(';', points)}"));
        property("pSegmentInfo", string.Create(CultureInfo.InvariantCulture, $"2;{segments.Count};{string.Join(';', segments)}"));
    }

    /// <summary>
    /// Degradado. En RTF el ángulo va al revés que el reloj y con 0° el color de fondo (<c>fillBackColor</c>) queda arriba;
    /// el foco dice en qué punto del recorrido está: 100 % le da la vuelta y 50 % lo pone en medio.
    /// </summary>
    public static ShapeGradient? Gradient(Func<string, string?> property)
    {
        var type = Number(property("fillType")) ?? 0;
        if (type is not (4 or 5 or 6 or 7))
        {
            return null;
        }

        var stops = Pairs(property("fillShadeColors")).Select(p => (Offset: Math.Clamp(p.Y / 65536, 0, 1), Color: Color((long)p.X))).OrderBy(s => s.Offset).ToList();
        if (stops.Count < 2)
        {
            stops = [(0, Color(Number(property("fillColor")) ?? 0xFFFFFF)), (1, Color(Number(property("fillBackColor")) ?? 0xFFFFFF))];
        }

        // El último color está en 1 - foco; con foco negativo, los colores van cambiados.
        var focus = Math.Clamp((Number(property("fillFocus")) ?? 0) / 100.0, -1, 1);
        if (focus < 0)
        {
            (stops, focus) = ([.. stops.Select(s => (1 - s.Offset, s.Color)).Reverse()], -focus);
        }

        var peak = 1 - focus;
        var along = new List<GradientStop>();
        if (peak > 0)
        {
            along.AddRange(stops.Select(s => new GradientStop(s.Offset * peak, s.Color)));
        }

        if (peak < 1)
        {
            along.AddRange(Enumerable.Reverse(stops).Skip(peak > 0 ? 1 : 0).Select(s => new GradientStop(1 - (s.Offset * (1 - peak)), s.Color)));
        }

        if (type is 5 or 6)
        {
            // Del borde al centro: aquí se cuenta desde el centro.
            return new ShapeGradient([.. Enumerable.Reverse(along).Select(s => new GradientStop(1 - s.Offset, s.Color))], 0, Radial: true);
        }

        var angle = (270 - ((Number(property("fillAngle")) ?? 0) / 65536.0)) % 360;
        if (focus == 1)
        {
            // Dado la vuelta del todo: el mismo degradado en la dirección contraria, con el primer color delante.
            (along, angle) = ([.. Enumerable.Reverse(along).Select(s => new GradientStop(1 - s.Offset, s.Color))], angle + 180);
        }

        return new ShapeGradient([.. along], ((angle % 360) + 360) % 360);
    }

    public static void WriteGradient(ShapeGradient gradient, Action<string, object> property)
    {
        property("fillType", gradient.Radial ? 5 : 7);
        property("fillColor", Bgr(gradient.Stops[0].Color));
        property("fillBackColor", Bgr(gradient.Stops[^1].Color));
        property("fillFocus", 100);
        if (gradient.Radial)
        {
            foreach (var side in (string[])["fillToLeft", "fillToTop", "fillToRight", "fillToBottom"])
            {
                property(side, 32768);
            }
        }
        else
        {
            property("fillAngle", Fixed((((90 - gradient.Angle) % 360) + 360) % 360));
        }

        if (gradient.Stops.Length > 2 || gradient.Stops[0].Offset > 0 || gradient.Stops[^1].Offset < 1)
        {
            var stops = new StringBuilder();
            foreach (var stop in gradient.Stops)
            {
                stops.Append(CultureInfo.InvariantCulture, $";({Bgr(stop.Color)},{Fixed(stop.Offset)})");
            }

            property("fillShadeColors", string.Create(CultureInfo.InvariantCulture, $"8;{gradient.Stops.Length}{stops}"));
        }
    }
}
