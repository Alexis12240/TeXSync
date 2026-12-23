using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// DrawingML nuevo a partir de una forma del modelo, común a Word y PowerPoint: sitio, giro, contorno, relleno, línea y
/// flechas. Usa el prefijo <c>a:</c>, que declara quien lo envuelve.
/// </summary>
internal static class DrawingWriter
{
    /// <summary>Una línea o un conector recto: no tiene relleno ni texto.</summary>
    public static bool IsLine(Shape shape) => shape.Geometry == ShapeGeometry.Line && shape.Paths.IsEmpty;

    /// <summary>El contenido de unas propiedades de forma (<c>spPr</c>) con la caja en (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static string Properties(Shape shape, Length x, Length y, Func<string, BlipLink> relationship)
    {
        var xml = new StringBuilder(Transform(shape, x, y))
            .Append(shape.Paths.IsEmpty ? $"<a:prstGeom prst=\"{Preset(shape.Geometry)}\"><a:avLst/></a:prstGeom>" : CustomGeometry(shape.Paths))
            .Append(IsLine(shape) ? "<a:noFill/>" : Fill(shape, relationship));
        if (shape.Line is { Length: 6 } color)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:ln w=\"{(long)Math.Round(shape.LineWidth * 12700)}\"><a:solidFill><a:srgbClr val=\"{color}\"/></a:solidFill>")
                .Append(shape.HeadArrow ? "<a:headEnd type=\"triangle\"/>" : string.Empty)
                .Append(shape.TailArrow ? "<a:tailEnd type=\"triangle\"/>" : string.Empty)
                .Append("</a:ln>");
        }
        else
        {
            xml.Append("<a:ln><a:noFill/></a:ln>");
        }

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

    /// <summary>Relleno nuevo: imagen, degradado, color o ninguno.</summary>
    public static string Fill(Shape shape, Func<string, BlipLink> relationship)
    {
        if (shape.FillPicture is { Length: > 0 } picture)
        {
            var mode = shape.FillTiled ? "<a:tile tx=\"0\" ty=\"0\" sx=\"100000\" sy=\"100000\" flip=\"none\" algn=\"tl\"/>" : "<a:stretch><a:fillRect/></a:stretch>";
            return $"<a:blipFill xmlns:r=\"{OfficeNames.Relationships}\">{relationship(picture).ToXml()}{mode}</a:blipFill>";
        }

        if (shape.Gradient is { Stops.Length: >= 2 } gradient)
        {
            var xml = new StringBuilder("<a:gradFill rotWithShape=\"1\"><a:gsLst>");
            foreach (var stop in gradient.Stops)
            {
                xml.Append(CultureInfo.InvariantCulture, $"<a:gs pos=\"{(long)Math.Round(Math.Clamp(stop.Offset, 0, 1) * 100_000)}\"><a:srgbClr val=\"{stop.Color}\"/></a:gs>");
            }

            return xml.Append("</a:gsLst>")
                .Append(gradient.Radial
                    ? "<a:path path=\"circle\"><a:fillToRect l=\"50000\" t=\"50000\" r=\"50000\" b=\"50000\"/></a:path>"
                    : string.Create(CultureInfo.InvariantCulture, $"<a:lin ang=\"{(long)Math.Round(DrawingReader.Degrees(gradient.Angle) * 60_000)}\" scaled=\"0\"/>"))
                .Append("</a:gradFill>").ToString();
        }

        return shape.Fill is { Length: 6 } fill ? $"<a:solidFill><a:srgbClr val=\"{fill}\"/></a:solidFill>" : "<a:noFill/>";
    }

    /// <summary>Contorno libre como <c>a:custGeom</c>, en un sistema de coordenadas de 100000 × 100000.</summary>
    private static string CustomGeometry(ImmutableArray<ShapePath> paths)
    {
        var xml = new StringBuilder("<a:custGeom><a:avLst/><a:gdLst/><a:ahLst/><a:cxnLst/><a:rect l=\"0\" t=\"0\" r=\"r\" b=\"b\"/><a:pathLst>");
        void Point(double x, double y) => xml.Append(CultureInfo.InvariantCulture, $"<a:pt x=\"{(long)Math.Round(x * 100_000)}\" y=\"{(long)Math.Round(y * 100_000)}\"/>");
        foreach (var path in paths)
        {
            xml.Append("<a:path w=\"100000\" h=\"100000\"").Append(path.Filled ? string.Empty : " fill=\"none\"").Append(path.Stroked ? ">" : " stroke=\"0\">");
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
