using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// DrawingML nuevo a partir de una forma del modelo, común a Word y PowerPoint: sitio, giro, contorno, relleno, línea y
/// flechas. Usa el prefijo <c>a:</c>, que declara quien lo envuelve.
/// </summary>
internal static partial class DrawingWriter
{
    /// <summary>Una línea o un conector recto: no tiene relleno ni texto.</summary>
    public static bool IsLine(Shape shape) => shape.Geometry == ShapeGeometry.Line && shape.Paths.IsEmpty;

    /// <summary>El contenido de unas propiedades de forma (<c>spPr</c>) con la caja en (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static string Properties(Shape shape, Length x, Length y, Func<string, BlipLink> relationship)
    {
        var xml = new StringBuilder(Transform(shape, x, y))
            .Append(Outline(shape))
            .Append(IsLine(shape) ? "<a:noFill/>" : Fill(shape, relationship))
            .Append(Line(shape))
            .Append(Effects(shape.Effects));
        return xml.ToString();
    }

    /// <summary>El <c>a:xfrm</c> de una forma o imagen: su caja, su giro y sus volteos.</summary>
    public static string Transform(Shape shape, Length x, Length y)
    {
        var turn = shape.Rotation == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" rot=\"{(long)Math.Round(shape.Rotation * 60_000)}\"");
        var flip = turn + (shape.FlipHorizontal ? " flipH=\"1\"" : string.Empty) + (shape.FlipVertical ? " flipV=\"1\"" : string.Empty);
        return string.Create(CultureInfo.InvariantCulture, $"<a:xfrm{flip}><a:off x=\"{x.Emu}\" y=\"{y.Emu}\"/><a:ext cx=\"{shape.Width.Emu}\" cy=\"{shape.Height.Emu}\"/></a:xfrm>");
    }

    /// <summary>Valor de <c>a:bodyPr/@anchor</c>.</summary>
    public static string Anchor(ShapeTextAnchor anchor) => anchor switch
    {
        ShapeTextAnchor.Center => "ctr",
        ShapeTextAnchor.Bottom => "b",
        _ => "t",
    };

    /// <summary>Valor de <c>a:bodyPr/@vert</c>: hacia dónde corre el texto.</summary>
    public static string Direction(Shape shape) => shape.TextAngle switch
    {
        90 => "vert",
        270 => "vert270",
        _ => "horz",
    };

    private static string Preset(ShapeGeometry geometry) => geometry switch
    {
        ShapeGeometry.RoundedRectangle => "roundRect",
        ShapeGeometry.Ellipse => "ellipse",
        ShapeGeometry.Triangle => "triangle",
        ShapeGeometry.RightTriangle => "rtTriangle",
        ShapeGeometry.Diamond => "diamond",
        ShapeGeometry.RightArrow => "rightArrow",
        ShapeGeometry.LeftArrow => "leftArrow",
        ShapeGeometry.UpArrow => "upArrow",
        ShapeGeometry.DownArrow => "downArrow",
        ShapeGeometry.Line => "line",
        ShapeGeometry.Pentagon => "pentagon",
        ShapeGeometry.Hexagon => "hexagon",
        ShapeGeometry.Octagon => "octagon",
        ShapeGeometry.Parallelogram => "parallelogram",
        ShapeGeometry.FlowchartData => "flowChartInputOutput",
        ShapeGeometry.Trapezoid => "trapezoid",
        ShapeGeometry.Plus => "plus",
        ShapeGeometry.Star4 => "star4",
        ShapeGeometry.Star5 => "star5",
        ShapeGeometry.Star6 => "star6",
        ShapeGeometry.Heart => "heart",
        ShapeGeometry.RectangularCallout => "wedgeRectCallout",
        ShapeGeometry.RoundedCallout => "wedgeRoundRectCallout",
        ShapeGeometry.OvalCallout => "wedgeEllipseCallout",
        ShapeGeometry.FlowchartTerminator => "flowChartTerminator",
        ShapeGeometry.FlowchartDocument => "flowChartDocument",
        ShapeGeometry.FlowchartPredefinedProcess => "flowChartPredefinedProcess",
        ShapeGeometry.FlowchartManualInput => "flowChartManualInput",
        _ => "rect",
    };

    /// <summary>Contorno libre como <c>a:custGeom</c>, en un sistema de coordenadas de 100000 × 100000.</summary>
    private static string CustomGeometry(ImmutableArray<ShapePath> paths, InnerBox? text)
    {
        var xml = new StringBuilder("<a:custGeom><a:avLst/>").Append(TextGuides(text)).Append("<a:pathLst>");
        void Point(double x, double y) => xml.Append(CultureInfo.InvariantCulture, $"<a:pt x=\"{(long)Math.Round(x * 100_000)}\" y=\"{(long)Math.Round(y * 100_000)}\"/>");
        foreach (var path in paths)
        {
            xml.Append("<a:path w=\"100000\" h=\"100000\"").Append(path.Filled ? ToneName(path.Tone) : " fill=\"none\"").Append(path.Stroked ? ">" : " stroke=\"0\">");
            foreach (var step in path.Steps)
            {
                switch (step.Command)
                {
                    case PathCommand.Move:
                        xml.Append("<a:moveTo>");
                        Point(step.X, step.Y);
                        xml.Append("</a:moveTo>");
                        break;
                    case PathCommand.Line:
                        xml.Append("<a:lnTo>");
                        Point(step.X, step.Y);
                        xml.Append("</a:lnTo>");
                        break;
                    case PathCommand.Curve:
                        xml.Append("<a:cubicBezTo>");
                        Point(step.X1, step.Y1);
                        Point(step.X2, step.Y2);
                        Point(step.X, step.Y);
                        xml.Append("</a:cubicBezTo>");
                        break;
                    default:
                        xml.Append("<a:close/>");
                        break;
                }
            }

            xml.Append("</a:path>");
        }

        return xml.Append("</a:pathLst></a:custGeom>").ToString();
    }
}
