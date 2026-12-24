using System.Collections.Immutable;
using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Contornos libres de DrawingML (<c>a:custGeom</c>): sus trazados en fracciones de la caja de la forma, con los arcos y
/// las curvas cuadráticas pasados a cúbicas. Sus puntos pueden ser números o guías con fórmulas (<c>a:gd</c>).
/// </summary>
internal static class ShapeGeometries
{
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>Los trazados del contorno, o ninguno si no hay o alguno no se entiende (se queda como rectángulo).</summary>
    public static ImmutableArray<ShapePath> Custom(XElement? geometry, Length width, Length height)
    {
        if (geometry?.Element(A + "pathLst") is not { } list)
        {
            return [];
        }

        var (w, h) = ((double)width.Emu, (double)height.Emu);
        var guides = Guides(geometry, w, h);
        var paths = ImmutableArray.CreateBuilder<ShapePath>();
        foreach (var path in list.Elements(A + "path"))
        {
            // Sin tamaño propio, sus coordenadas son las de la forma.
            var scaleX = Number(path.Attribute("w")) is > 0 and var pw ? pw : Math.Max(w, 1);
            var scaleY = Number(path.Attribute("h")) is > 0 and var ph ? ph : Math.Max(h, 1);
            if (Steps(path, guides, scaleX, scaleY) is not { } steps)
            {
                return [];
            }

            if (steps.Length > 1)
            {
                paths.Add(new ShapePath(steps, (string?)path.Attribute("fill") != "none", (string?)path.Attribute("stroke") is not ("0" or "false"))
                {
                    Tone = (string?)path.Attribute("fill") switch { "darken" => -0.4, "darkenLess" => -0.2, "lightenLess" => 0.2, "lighten" => 0.4, _ => 0 },
                });
            }
        }

        return paths.ToImmutable();
    }

    /// <summary>Rectángulo del texto de un contorno (<c>a:rect</c>) en fracciones de su caja; <c>null</c> si es la caja entera o no se entiende.</summary>
    public static InnerBox? Text(XElement? geometry, Length width, Length height)
    {
        if (geometry?.Element(A + "rect") is not { } rect || width.Emu <= 0 || height.Emu <= 0)
        {
            return null;
        }

        var (w, h) = ((double)width.Emu, (double)height.Emu);
        var guides = Guides(geometry, w, h);
        if (Value(rect.Attribute("l"), guides) is not { } l || Value(rect.Attribute("t"), guides) is not { } t
            || Value(rect.Attribute("r"), guides) is not { } r || Value(rect.Attribute("b"), guides) is not { } b || r <= l || b <= t)
        {
            return null;
        }

        var box = new InnerBox(l / w, t / h, r / w, b / h);
        return box == new InnerBox(0, 0, 1, 1) ? null : box;
    }

    private static double? Number(XAttribute? attribute) =>
        double.TryParse((string?)attribute, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static ImmutableArray<PathStep>? Steps(XElement path, Dictionary<string, double> guides, double scaleX, double scaleY)
    {
        var steps = ImmutableArray.CreateBuilder<PathStep>();
        var (x, y) = (0d, 0d); // Punto actual, en las coordenadas del trazado.
        foreach (var command in path.Elements())
        {
            var points = new List<(double X, double Y)>();
            foreach (var point in command.Elements(A + "pt"))
            {
                if (Value(point.Attribute("x"), guides) is not { } px || Value(point.Attribute("y"), guides) is not { } py)
                {
                    return null;
                }

                points.Add((px, py));
            }

            void Curve(double x1, double y1, double x2, double y2, double tx, double ty)
            {
                steps.Add(new PathStep(PathCommand.Curve, tx / scaleX, ty / scaleY, x1 / scaleX, y1 / scaleY, x2 / scaleX, y2 / scaleY));
                (x, y) = (tx, ty);
            }

            switch (command.Name.LocalName)
            {
                case "moveTo" or "lnTo" when points.Count == 1:
                    (x, y) = points[0];
                    steps.Add(new PathStep(command.Name.LocalName == "moveTo" ? PathCommand.Move : PathCommand.Line, x / scaleX, y / scaleY));
                    break;
                case "cubicBezTo" when points.Count == 3:
                    Curve(points[0].X, points[0].Y, points[1].X, points[1].Y, points[2].X, points[2].Y);
                    break;
                case "quadBezTo" when points.Count == 2:
                    var ((qx, qy), (ex, ey)) = (points[0], points[1]);
                    Curve(x + ((qx - x) * 2 / 3), y + ((qy - y) * 2 / 3), ex + ((qx - ex) * 2 / 3), ey + ((qy - ey) * 2 / 3), ex, ey);
                    break;
                case "arcTo":
                    if (Value(command.Attribute("wR"), guides) is not { } rx || Value(command.Attribute("hR"), guides) is not { } ry
                        || Value(command.Attribute("stAng"), guides) is not { } start || Value(command.Attribute("swAng"), guides) is not { } sweep)
                    {
                        return null;
                    }

                    Arc(x, y, rx, ry, start / 60_000 * Math.PI / 180, sweep / 60_000 * Math.PI / 180, Curve);
                    break;
                case "close":
                    steps.Add(new PathStep(PathCommand.Close));
                    break;
                default:
                    return null;
            }
        }

        return steps.ToImmutable();
    }

    /// <summary>
    /// Arco de elipse desde (x, y), que está en el ángulo visual <paramref name="start"/>, como curvas de 90° o menos.
    /// </summary>
    private static void Arc(double x, double y, double rx, double ry, double start, double sweep, Action<double, double, double, double, double, double> curve)
    {
        if (rx <= 0 || ry <= 0 || sweep == 0)
        {
            return;
        }

        // Los ángulos de DrawingML son los que se ven; la curva necesita los del parámetro de la elipse.
        static double Parameter(double angle, double rx, double ry)
        {
            var turns = Math.Round(angle / (2 * Math.PI)) * 2 * Math.PI;
            return Math.Atan2(rx * Math.Sin(angle), ry * Math.Cos(angle)) + turns;
        }

        var from = Parameter(start, rx, ry);
        var to = Parameter(start + sweep, rx, ry);
        if (Math.Abs(sweep) >= (2 * Math.PI) - 1e-6)
        {
            to = from + (Math.Sign(sweep) * 2 * Math.PI);
        }
        else if (sweep > 0 && to < from)
        {
            to += 2 * Math.PI;
        }
        else if (sweep < 0 && to > from)
        {
            to -= 2 * Math.PI;
        }

        var (cx, cy) = (x - (rx * Math.Cos(from)), y - (ry * Math.Sin(from)));
        var count = Math.Max((int)Math.Ceiling(Math.Abs(to - from) / (Math.PI / 2) - 1e-9), 1);
        var step = (to - from) / count;
        var k = 4.0 / 3 * Math.Tan(step / 4);
        for (var i = 0; i < count; i++)
        {
            var (a, b) = (from + (i * step), from + ((i + 1) * step));
            curve(
                cx + (rx * (Math.Cos(a) - (k * Math.Sin(a)))), cy + (ry * (Math.Sin(a) + (k * Math.Cos(a)))),
                cx + (rx * (Math.Cos(b) + (k * Math.Sin(b)))), cy + (ry * (Math.Sin(b) - (k * Math.Cos(b)))),
                cx + (rx * Math.Cos(b)), cy + (ry * Math.Sin(b)));
        }
    }

    private static double? Value(XAttribute? attribute, Dictionary<string, double> guides) =>
        Number(attribute) ?? (guides.TryGetValue((string?)attribute ?? string.Empty, out var value) ? value : null);

    /// <summary>Guías con nombre: las predefinidas y las que calculan <c>a:avLst</c> y <c>a:gdLst</c>, en orden.</summary>
    private static Dictionary<string, double> Guides(XElement geometry, double w, double h)
    {
        const double Turn = 21_600_000;
        var guides = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["l"] = 0, ["t"] = 0, ["r"] = w, ["b"] = h, ["w"] = w, ["h"] = h, ["hc"] = w / 2, ["vc"] = h / 2,
            ["ss"] = Math.Min(w, h), ["ls"] = Math.Max(w, h),
            ["cd2"] = Turn / 2, ["cd4"] = Turn / 4, ["cd8"] = Turn / 8, ["3cd4"] = Turn * 3 / 4, ["3cd8"] = Turn * 3 / 8, ["5cd8"] = Turn * 5 / 8, ["7cd8"] = Turn * 7 / 8,
        };
        foreach (var part in (int[])[2, 3, 4, 5, 6, 8, 10, 12, 16, 32])
        {
            guides[$"wd{part}"] = w / part;
            guides[$"hd{part}"] = h / part;
            guides[$"ssd{part}"] = Math.Min(w, h) / part;
        }

        foreach (var guide in (geometry.Element(A + "avLst")?.Elements(A + "gd") ?? []).Concat(geometry.Element(A + "gdLst")?.Elements(A + "gd") ?? []))
        {
            var formula = ((string?)guide.Attribute("fmla") ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            double Argument(int index) => index >= formula.Length ? 0
                : double.TryParse(formula[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number
                : guides.GetValueOrDefault(formula[index]);
            var (a, b, c) = (Argument(1), Argument(2), Argument(3));
            static double Angle(double value) => value / 60_000 * Math.PI / 180;
            double? value = formula.FirstOrDefault() switch
            {
                "val" => a,
                "*/" => c == 0 ? 0 : a * b / c,
                "+-" => a + b - c,
                "+/" => c == 0 ? 0 : (a + b) / c,
                "?:" => a > 0 ? b : c,
                "abs" => Math.Abs(a),
                "max" => Math.Max(a, b),
                "min" => Math.Min(a, b),
                "pin" => b < a ? a : b > c ? c : b,
                "sqrt" => Math.Sqrt(Math.Max(a, 0)),
                "mod" => Math.Sqrt((a * a) + (b * b) + (c * c)),
                "sin" => a * Math.Sin(Angle(b)),
                "cos" => a * Math.Cos(Angle(b)),
                "tan" => a * Math.Tan(Angle(b)),
                "at2" => Math.Atan2(b, a) * 180 / Math.PI * 60_000,
                "cat2" => a * Math.Cos(Math.Atan2(c, b)),
                "sat2" => a * Math.Sin(Math.Atan2(c, b)),
                _ => null,
            };
            if (value is { } known && (string?)guide.Attribute("name") is { } name)
            {
                guides[name] = known;
            }
        }

        return guides;
    }
}
