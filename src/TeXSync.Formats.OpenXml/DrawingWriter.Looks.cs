using System.Globalization;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>El aspecto de una forma en DrawingML: su contorno con sus ajustes, rellenos, líneas y efectos.</summary>
internal static partial class DrawingWriter
{
    private static string Thousandths(double fraction) => ((long)Math.Round(fraction * 100_000)).ToString(CultureInfo.InvariantCulture);

    private static string Angle(double degrees) => ((long)Math.Round(DrawingReader.Degrees(degrees) * 60_000)).ToString(CultureInfo.InvariantCulture);

    private static string Emu(double points) => ((long)Math.Round(points * 12_700)).ToString(CultureInfo.InvariantCulture);

    private static string Color(string rgb, double opacity = 1) =>
        opacity >= 1 ? $"<a:srgbClr val=\"{rgb}\"/>" : $"<a:srgbClr val=\"{rgb}\"><a:alpha val=\"{Thousandths(opacity)}\"/></a:srgbClr>";

    /// <summary>Contorno de una forma: el predefinido, con el radio de sus esquinas si no es el normal, o sus trazados.</summary>
    public static string Outline(Shape shape)
    {
        if (!shape.Paths.IsEmpty)
        {
            return CustomGeometry(shape.Paths, shape.TextBox);
        }

        var radius = shape.Geometry == ShapeGeometry.RoundedRectangle && Math.Abs(shape.Corner - Shape.DefaultCorner) > 1e-6
            ? $"<a:gd name=\"adj\" fmla=\"val {Thousandths(shape.Corner)}\"/>" : string.Empty;
        return $"<a:prstGeom prst=\"{Preset(shape.Geometry)}\"><a:avLst>{radius}</a:avLst></a:prstGeom>";
    }

    /// <summary>Guías y rectángulo del texto de un contorno libre.</summary>
    private static string TextGuides(InnerBox? text)
    {
        if (text is not { } box)
        {
            return "<a:gdLst/><a:ahLst/><a:cxnLst/><a:rect l=\"0\" t=\"0\" r=\"r\" b=\"b\"/>";
        }

        static string Guide(string name, string side, double at) => $"<a:gd name=\"{name}\" fmla=\"*/ {side} {Thousandths(at)} 100000\"/>";
        return $"<a:gdLst>{Guide("il", "w", box.Left)}{Guide("it", "h", box.Top)}{Guide("ir", "w", box.Right)}{Guide("ib", "h", box.Bottom)}</a:gdLst><a:ahLst/><a:cxnLst/><a:rect l=\"il\" t=\"it\" r=\"ir\" b=\"ib\"/>";
    }

    private static string ToneName(double tone) => tone switch
    {
        <= -0.3 => " fill=\"darken\"",
        < 0 => " fill=\"darkenLess\"",
        >= 0.3 => " fill=\"lighten\"",
        > 0 => " fill=\"lightenLess\"",
        _ => string.Empty,
    };

    /// <summary>Relleno nuevo: imagen, degradado, trama, color o ninguno.</summary>
    public static string Fill(Shape shape, Func<string, BlipLink> relationship)
    {
        if (shape.FillPicture is { Length: > 0 } picture)
        {
            return $"<a:blipFill xmlns:r=\"{OfficeNames.Relationships}\">{Blip(relationship(picture), shape.PictureLook)}{Sides("srcRect", shape.FillCrop)}{Mode(shape)}</a:blipFill>";
        }

        if (shape.Pattern is { } pattern)
        {
            return $"<a:pattFill prst=\"{DrawingReader.PatternName(pattern.Dots)}\"><a:fgClr>{Color(pattern.Foreground)}</a:fgClr><a:bgClr>{Color(pattern.Background)}</a:bgClr></a:pattFill>";
        }

        if (shape.Gradient is { Stops.Length: >= 2 } gradient)
        {
            return Gradient(gradient);
        }

        return shape.Fill is { Length: 6 } fill ? $"<a:solidFill>{Color(fill, shape.FillOpacity)}</a:solidFill>" : "<a:noFill/>";
    }

    private static string Mode(Shape shape)
    {
        if (!shape.FillTiled)
        {
            return $"<a:stretch>{(shape.FillInsets is null ? "<a:fillRect/>" : Sides("fillRect", shape.FillInsets))}</a:stretch>";
        }

        var tile = shape.Tile ?? new PictureTile();
        var flip = (tile.MirrorX, tile.MirrorY) switch { (true, true) => "xy", (true, false) => "x", (false, true) => "y", _ => "none" };
        return string.Create(CultureInfo.InvariantCulture, $"<a:tile tx=\"{tile.OffsetX.Emu}\" ty=\"{tile.OffsetY.Emu}\" sx=\"{Thousandths(tile.ScaleX)}\" sy=\"{Thousandths(tile.ScaleY)}\" flip=\"{flip}\" algn=\"{AnchorName(tile.AnchorX, tile.AnchorY)}\"/>");
    }

    private static string AnchorName(double x, double y)
    {
        var name = (y < 0.25 ? "t" : y > 0.75 ? "b" : string.Empty) + (x < 0.25 ? "l" : x > 0.75 ? "r" : string.Empty);
        return name.Length == 0 ? "ctr" : name;
    }

    /// <summary>Un rectángulo dado por lo que entra desde cada lado; vacío si no entra nada.</summary>
    private static string Sides(string name, ImageCrop? crop) => crop is { } c
        ? $"<a:{name} l=\"{Thousandths(c.Left)}\" t=\"{Thousandths(c.Top)}\" r=\"{Thousandths(c.Right)}\" b=\"{Thousandths(c.Bottom)}\"/>" : string.Empty;

    private static string Gradient(ShapeGradient gradient)
    {
        var xml = new StringBuilder($"<a:gradFill rotWithShape=\"{(gradient.Turns ? 1 : 0)}\"><a:gsLst>");
        foreach (var stop in gradient.Stops)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:gs pos=\"{Thousandths(Math.Clamp(stop.Offset, 0, 1))}\">{Color(stop.Color, stop.Opacity)}</a:gs>");
        }

        xml.Append("</a:gsLst>");
        if (gradient.Path == GradientPath.Straight)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:lin ang=\"{Angle(gradient.Angle)}\" scaled=\"{(gradient.Scaled ? 1 : 0)}\"/>");
        }
        else
        {
            var name = gradient.Path switch { GradientPath.Rectangle => "rect", GradientPath.Shape => "shape", _ => "circle" };
            xml.Append(CultureInfo.InvariantCulture, $"<a:path path=\"{name}\">{Sides("fillToRect", new ImageCrop(gradient.FocusX, gradient.FocusY, 1 - gradient.FocusX, 1 - gradient.FocusY))}</a:path>");
        }

        return xml.Append(gradient.Tile is { } tile ? Sides("tileRect", new ImageCrop(tile.Left, tile.Top, 1 - tile.Right, 1 - tile.Bottom)) : string.Empty).Append("</a:gradFill>").ToString();
    }

    /// <summary>El <c>a:blip</c> con las correcciones de color de la imagen.</summary>
    public static string Blip(BlipLink link, PictureLook? look)
    {
        var blip = link.ToXml();
        if (look is null)
        {
            return blip;
        }

        var xml = new StringBuilder();
        if (look.Transparent is { } key)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:clrChange><a:clrFrom>{Color(key)}</a:clrFrom><a:clrTo>{Color(key, 0)}</a:clrTo></a:clrChange>");
        }

        if (look.Duotone is { } pair)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:duotone>{Color(pair.Dark)}{Color(pair.Light)}</a:duotone>");
        }

        if (look.Brightness != 0 || look.Contrast != 0)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:lum bright=\"{Thousandths(look.Brightness)}\" contrast=\"{Thousandths(look.Contrast)}\"/>");
        }

        xml.Append(look.Grayscale ? "<a:grayscl/>" : string.Empty)
            .Append(look.Threshold is { } threshold ? $"<a:biLevel thresh=\"{Thousandths(threshold)}\"/>" : string.Empty)
            .Append(look.Opacity < 1 ? $"<a:alphaModFix amt=\"{Thousandths(look.Opacity)}\"/>" : string.Empty);

        // Las correcciones van las primeras dentro del blip, antes de sus extensiones.
        if (blip.EndsWith("/>", StringComparison.Ordinal) && blip.IndexOf('>', StringComparison.Ordinal) == blip.Length - 1)
        {
            return $"{blip[..^2]}>{xml}</a:blip>";
        }

        return blip.Insert(blip.IndexOf('>', StringComparison.Ordinal) + 1, xml.ToString());
    }

    /// <summary>Los elementos de un trozo de DrawingML escrito aquí.</summary>
    public static List<XElement> Parse(string xml)
    {
        var root = XElement.Parse($"<x xmlns:a=\"{OfficeNames.Drawing}\">{xml}</x>");
        var parts = root.Elements().ToList();
        parts.ForEach(p => p.Remove());
        return parts;
    }

    /// <summary>El curvado del texto de una forma con sus ajustes; vacío si va recto.</summary>
    public static string Warp(Shape shape)
    {
        if (shape.Warp == TextWarp.None)
        {
            return string.Empty;
        }

        var guides = shape.WarpAdjusts.Select((value, i) => $"<a:gd name=\"adj{(shape.WarpAdjusts.Length > 1 ? (i + 1).ToString(CultureInfo.InvariantCulture) : string.Empty)}\" fmla=\"val {value}\"/>");
        return $"<a:prstTxWarp prst=\"text{(shape.Warp == TextWarp.Wave ? "Wave1" : shape.Warp.ToString())}\"><a:avLst>{string.Concat(guides)}</a:avLst></a:prstTxWarp>";
    }

    /// <summary>La línea: su color o degradado, sus rayas, sus uniones y sus puntas.</summary>
    public static string Line(Shape shape)
    {
        if (shape.Line is not { Length: 6 } color)
        {
            return "<a:ln><a:noFill/></a:ln>";
        }

        var compound = shape.LineBands.Length switch
        {
            0 => string.Empty,
            5 => " cmpd=\"tri\"",
            _ when Math.Abs(shape.LineBands[0] - shape.LineBands[^1]) < 0.01 => " cmpd=\"dbl\"",
            _ => shape.LineBands[0] > shape.LineBands[^1] ? " cmpd=\"thickThin\"" : " cmpd=\"thinThick\"",
        };
        var dash = shape.Dash switch
        {
            LineDash.Dot => "dot",
            LineDash.Dash => "dash",
            LineDash.LongDash => "lgDash",
            LineDash.DashDot => "dashDot",
            LineDash.LongDashDot => "lgDashDot",
            LineDash.LongDashDotDot => "lgDashDotDot",
            LineDash.ShortDash => "sysDash",
            LineDash.ShortDot => "sysDot",
            LineDash.ShortDashDot => "sysDashDot",
            LineDash.ShortDashDotDot => "sysDashDotDot",
            _ => null,
        };
        return new StringBuilder($"<a:ln w=\"{Emu(shape.LineWidth)}\"{compound}>")
            .Append(shape.LineGradient is { Stops.Length: >= 2 } gradient ? Gradient(gradient) : $"<a:solidFill>{Color(color, shape.LineOpacity)}</a:solidFill>")
            .Append(dash is null ? string.Empty : $"<a:prstDash val=\"{dash}\"/>")
            .Append(shape.RoundJoin ? string.Empty : "<a:miter lim=\"800000\"/>")
            .Append(shape.HeadArrow ? End("headEnd", shape.HeadEnd) : string.Empty)
            .Append(shape.TailArrow ? End("tailEnd", shape.TailEnd) : string.Empty)
            .Append("</a:ln>").ToString();
    }

    private static string End(string name, LineEnd? end)
    {
        end ??= new LineEnd();
        static string Size(string attribute, int size) => size switch { 1 => $" {attribute}=\"sm\"", 3 => $" {attribute}=\"lg\"", _ => string.Empty };
        var kind = end.Kind switch { LineEndKind.Stealth => "stealth", LineEndKind.Diamond => "diamond", LineEndKind.Oval => "oval", LineEndKind.Arrow => "arrow", _ => "triangle" };
        return $"<a:{name} type=\"{kind}\"{Size("w", end.Width)}{Size("len", end.Length)}/>";
    }

    /// <summary>Efectos y bisel de una forma o una imagen; vacío si no tiene.</summary>
    public static string Effects(ShapeEffects? effects)
    {
        if (effects is null)
        {
            return string.Empty;
        }

        var xml = new StringBuilder();
        if (effects.Glow is { } glow)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:glow rad=\"{Emu(glow.Radius)}\">{Color(glow.Color, glow.Opacity)}</a:glow>");
        }

        if (effects.InnerShadow is { } inner)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:innerShdw blurRad=\"{Emu(inner.Blur)}\" dist=\"{Emu(inner.Distance)}\" dir=\"{Angle(inner.Direction)}\">{Color(inner.Color, inner.Opacity)}</a:innerShdw>");
        }

        if (effects.Shadow is { } shadow)
        {
            static string Skew(double degrees) => ((long)Math.Round(degrees * 60_000)).ToString(CultureInfo.InvariantCulture);
            var scale = shadow is { ScaleX: 1, ScaleY: 1 } ? string.Empty : $" sx=\"{Thousandths(shadow.ScaleX)}\" sy=\"{Thousandths(shadow.ScaleY)}\"";
            var skew = shadow is { SkewX: 0, SkewY: 0 } ? string.Empty : $" kx=\"{Skew(shadow.SkewX)}\" ky=\"{Skew(shadow.SkewY)}\"";
            xml.Append(CultureInfo.InvariantCulture, $"<a:outerShdw blurRad=\"{Emu(shadow.Blur)}\" dist=\"{Emu(shadow.Distance)}\" dir=\"{Angle(shadow.Direction)}\"{scale}{skew} algn=\"{AnchorName(shadow.AnchorX, shadow.AnchorY)}\" rotWithShape=\"{(shadow.Turns ? 1 : 0)}\">{Color(shadow.Color, shadow.Opacity)}</a:outerShdw>");
        }

        if (effects.Reflection is { } mirror)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<a:reflection blurRad=\"{Emu(mirror.Blur)}\" stA=\"{Thousandths(mirror.StartOpacity)}\" stPos=\"{Thousandths(mirror.Start)}\" endA=\"{Thousandths(mirror.EndOpacity)}\" endPos=\"{Thousandths(mirror.End)}\" dist=\"{Emu(mirror.Distance)}\" dir=\"{Angle(mirror.Direction)}\" sy=\"{Thousandths(mirror.ScaleY)}\" algn=\"bl\" rotWithShape=\"0\"/>");
        }

        xml.Append(effects.SoftEdge > 0 ? $"<a:softEdge rad=\"{Emu(effects.SoftEdge)}\"/>" : string.Empty);
        var list = xml.Length == 0 ? string.Empty : $"<a:effectLst>{xml}</a:effectLst>";
        if (effects.Bevel is not { } bevel)
        {
            return list;
        }

        var material = bevel.Gloss switch { <= 0 => " prstMaterial=\"matte\"", >= 1 => " prstMaterial=\"plastic\"", _ => string.Empty };
        var light = bevel.Light == 0 ? "<a:lightRig rig=\"threePt\" dir=\"t\"/>" : $"<a:lightRig rig=\"threePt\" dir=\"t\"><a:rot lat=\"0\" lon=\"0\" rev=\"{Angle(bevel.Light)}\"/></a:lightRig>";
        return $"{list}<a:scene3d><a:camera prst=\"orthographicFront\"/>{light}</a:scene3d><a:sp3d{material}><a:bevelT w=\"{Emu(bevel.Width)}\" h=\"{Emu(bevel.Height)}\" prst=\"{DrawingReader.ProfileName(bevel.Profile)}\"/></a:sp3d>";
    }
}
