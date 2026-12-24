using System.Collections.Immutable;
using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Lector de DrawingML común a Word y PowerPoint: contorno, relleno, línea, colores (directos, del tema o del estilo de
/// la forma), márgenes del texto, imágenes y grupos anidados. Los elementos de los dos formatos se llaman casi igual
/// (<c>wps:wsp</c> y <c>p:sp</c>, <c>wpg:grpSp</c> y <c>p:grpSp</c>), así que se leen por su nombre local.
/// </summary>
/// <param name="theme">Colores del tema en RGB. <c>tx1</c>, <c>bg1</c>... y <c>phClr</c> mandan si están; si no, son los de siempre.</param>
/// <param name="picture">Recurso al que apunta una relación (<c>r:embed</c> de una imagen).</param>
/// <param name="finish">Completa una forma leída con lo propio del formato: su texto y su elemento original.</param>
/// <param name="frame">Lee un <c>graphicFrame</c> dentro de un grupo; sin esto, no se muestra.</param>
internal sealed class DrawingReader(
    IReadOnlyDictionary<string, string> theme,
    Func<string, string?, string?> picture,
    Func<XElement, Shape, Shape> finish,
    Func<XElement, Length, Length, Shape?>? frame = null)
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    /// <summary>Grosor de contorno de cada estilo de línea del tema de Office (<c>a:lnRef idx</c> 1, 2 y 3), en EMU.</summary>
    private static readonly long[] ThemeLineWidths = [6350, 12700, 19050];

    /// <summary>Hijo por su nombre local, del espacio de nombres de su padre (o de DrawingML).</summary>
    public static XElement? Part(XElement? parent, string name, bool drawing = false) => parent?.Element((drawing ? A : parent.Name.Namespace) + name);

    /// <summary>Un ángulo en [0, 360).</summary>
    public static double Degrees(double angle) => ((angle % 360) + 360) % 360;

    public static Length? Emu(XElement? element, string attribute) =>
        Measures.Integer((string?)element?.Attribute(attribute)) is { } value ? new Length(value) : null;

    private static Length Round(double emu) => new((long)Math.Round(emu));

    /// <summary>Una forma con su caja de <paramref name="width"/> por <paramref name="height"/>.</summary>
    public Shape Shape(XElement element, Length width, Length height)
    {
        var properties = Part(element, "spPr");
        var style = Part(element, "style");
        var transform = properties?.Element(A + "xfrm");
        var geometry = Geometry((string?)properties?.Element(A + "prstGeom")?.Attribute("prst"));
        var line = properties?.Element(A + "ln");
        var body = Part(element, "bodyPr") ?? Part(Part(element, "txBody"), "bodyPr", drawing: true);
        var lineReference = style?.Element(A + "lnRef");
        var lineIndex = Measures.Integer((string?)lineReference?.Attribute("idx")) ?? 0;

        var paths = ShapeGeometries.Custom(properties?.Element(A + "custGeom"), width, height);
        var outline = geometry == ShapeGeometry.Line && paths.IsEmpty;
        var gradient = outline ? null : Gradient(properties?.Element(A + "gradFill"));
        var filling = outline ? null : properties?.Element(A + "blipFill");
        var fillPicture = (string?)filling?.Element(A + "blip")?.Attribute(XName.Get("embed", OfficeNames.Relationships)) is { } embed ? picture(embed, BlipLink.VectorId(filling?.Element(A + "blip"))) : null;
        var shape = new Shape(width, height, [])
        {
            Geometry = geometry,
            Paths = paths,
            Rotation = Turn(transform),
            Fill = outline || fillPicture is not null ? null : Fill(properties, style),
            Gradient = gradient,
            FillPicture = fillPicture,
            FillTiled = fillPicture is not null && filling?.Element(A + "tile") is not null,
            Line = LineColor(line, lineReference),
            LineWidth = (Measures.Integer((string?)line?.Attribute("w")) is { } w ? new Length(w)
                : lineIndex is >= 1 and <= 3 ? new Length(ThemeLineWidths[lineIndex - 1]) : Length.FromPoints(0.75)).Points,
            HeadArrow = Arrow(line?.Element(A + "headEnd")),
            TailArrow = Arrow(line?.Element(A + "tailEnd")),
            FlipHorizontal = On(transform?.Attribute("flipH")),
            FlipVertical = On(transform?.Attribute("flipV")),
            TextColor = Color(style?.Element(A + "fontRef")?.Elements().FirstOrDefault()),
            TextAnchor = (string?)body?.Attribute("anchor") switch
            {
                "ctr" => ShapeTextAnchor.Center,
                "b" => ShapeTextAnchor.Bottom,
                _ => ShapeTextAnchor.Top,
            },
            Warp = Warp((string?)body?.Element(A + "prstTxWarp")?.Attribute("prst")),
            PaddingLeft = Emu(body, "lIns") ?? Length.FromInches(0.1),
            PaddingTop = Emu(body, "tIns") ?? Length.FromInches(0.05),
            PaddingRight = Emu(body, "rIns") ?? Length.FromInches(0.1),
            PaddingBottom = Emu(body, "bIns") ?? Length.FromInches(0.05),
        };

        return finish(element, shape);
    }

    /// <summary>
    /// Un grupo: cada forma, imagen o grupo de dentro se coloca y se escala del sistema de coordenadas del grupo
    /// (<c>a:chOff</c>, <c>a:chExt</c>) a la caja que ocupa el grupo, de <paramref name="width"/> por
    /// <paramref name="height"/>. Lo demás (un gráfico, un lienzo) se conserva sin mostrarse.
    /// </summary>
    public Shape Group(XElement group, Length width, Length height)
    {
        var transform = Part(group, "grpSpPr")?.Element(A + "xfrm");
        var childOffset = transform?.Element(A + "chOff");
        var childExtent = transform?.Element(A + "chExt");
        var (ox, oy) = (Emu(childOffset, "x")?.Emu ?? 0, Emu(childOffset, "y")?.Emu ?? 0);
        var sx = Emu(childExtent, "cx") is { Emu: > 0 } ex ? width.Emu / (double)ex.Emu : 1;
        var sy = Emu(childExtent, "cy") is { Emu: > 0 } ey ? height.Emu / (double)ey.Emu : 1;

        var children = ImmutableArray.CreateBuilder<Shape>();
        foreach (var child in group.Elements())
        {
            var kind = child.Name.LocalName;
            if (kind is not ("wsp" or "sp" or "cxnSp" or "pic" or "grpSp" or "graphicFrame"))
            {
                continue;
            }

            var own = Part(child, kind == "grpSp" ? "grpSpPr" : "spPr")?.Element(A + "xfrm") ?? Part(child, "xfrm");
            var off = own?.Element(A + "off");
            var ext = own?.Element(A + "ext");
            var (x, y) = (((Emu(off, "x")?.Emu ?? 0) - ox) * sx, ((Emu(off, "y")?.Emu ?? 0) - oy) * sy);
            var (w, h) = (Round((Emu(ext, "cx")?.Emu ?? 0) * sx), Round((Emu(ext, "cy")?.Emu ?? 0) * sy));
            var part = kind switch
            {
                "pic" => Picture(child, w, h),
                "grpSp" => Group(child, w, h) is { Children.IsEmpty: false } nested ? nested : null,
                "graphicFrame" => frame?.Invoke(child, w, h),
                _ => Shape(child, w, h),
            };
            if (part is not null)
            {
                children.Add(part with { X = Round(x), Y = Round(y) });
            }
        }

        var shape = new Shape(width, height, []) { Children = children.ToImmutable(), Line = null, Fill = null, Rotation = Turn(transform) };
        return finish(group, shape);
    }

    /// <summary>Una imagen de un grupo, con su recorte.</summary>
    public Shape Picture(XElement pic, Length width, Length height)
    {
        var fill = Part(pic, "blipFill");
        var embed = (string?)fill?.Element(A + "blip")?.Attribute(XName.Get("embed", OfficeNames.Relationships));
        var crop = fill?.Element(A + "srcRect") is { } rect
            ? new ImageCrop(Fraction(rect, "l"), Fraction(rect, "t"), Fraction(rect, "r"), Fraction(rect, "b"))
            : default;
        return finish(pic, new Shape(width, height, [])
        {
            Picture = (embed is null ? null : picture(embed, BlipLink.VectorId(fill?.Element(A + "blip")))) ?? string.Empty,
            Crop = crop == default ? null : crop,
            Rotation = Turn(Part(pic, "spPr")?.Element(A + "xfrm")),
            Line = null,
            Fill = null,
        });

        static double Fraction(XElement rect, string side) => (Measures.Integer((string?)rect.Attribute(side)) ?? 0) / 100_000d;
    }

    /// <summary>Giro de un <c>a:xfrm</c>, en grados.</summary>
    private static double Turn(XElement? transform) => Degrees((Measures.Integer((string?)transform?.Attribute("rot")) ?? 0) / 60_000.0);

    /// <summary>Un <c>a:gradFill</c>: sus colores en orden y su dirección, o del centro hacia fuera (<c>a:path</c>).</summary>
    public ShapeGradient? Gradient(XElement? fill)
    {
        var stops = (fill?.Element(A + "gsLst")?.Elements(A + "gs") ?? [])
            .Select(gs => (Offset: (Measures.Integer((string?)gs.Attribute("pos")) ?? 0) / 100_000.0, Color: Color(gs.Elements().FirstOrDefault())))
            .Where(s => s.Color is not null)
            .OrderBy(s => s.Offset)
            .Select(s => new GradientStop(s.Offset, s.Color!))
            .ToImmutableArray();
        return stops.Length < 2 ? null
            : new ShapeGradient(stops, (Measures.Integer((string?)fill!.Element(A + "lin")?.Attribute("ang")) ?? 0) / 60_000.0, fill.Element(A + "path") is not null);
    }

    private static TextWarp Warp(string? preset) => preset switch
    {
        "textArchUp" or "textArchUpPour" or "textCircle" or "textCirclePour" => TextWarp.ArchUp,
        "textArchDown" or "textArchDownPour" => TextWarp.ArchDown,
        "textWave1" or "textWave2" or "textWave4" or "textDoubleWave1" => TextWarp.Wave,
        "textSlantUp" => TextWarp.SlantUp,
        "textSlantDown" => TextWarp.SlantDown,
        _ => TextWarp.None,
    };

    private static ShapeGeometry Geometry(string? preset) => preset switch
    {
        "roundRect" or "snipRoundRect" or "round2SameRect" or "flowChartAlternateProcess" => ShapeGeometry.RoundedRectangle,
        "ellipse" or "flowChartConnector" => ShapeGeometry.Ellipse,
        "triangle" or "flowChartExtract" => ShapeGeometry.Triangle,
        "rtTriangle" => ShapeGeometry.RightTriangle,
        "diamond" or "flowChartDecision" => ShapeGeometry.Diamond,
        "rightArrow" => ShapeGeometry.RightArrow,
        "leftArrow" => ShapeGeometry.LeftArrow,
        "upArrow" => ShapeGeometry.UpArrow,
        "downArrow" => ShapeGeometry.DownArrow,
        "pentagon" => ShapeGeometry.Pentagon,
        "hexagon" or "flowChartPreparation" => ShapeGeometry.Hexagon,
        "octagon" => ShapeGeometry.Octagon,
        "parallelogram" => ShapeGeometry.Parallelogram,
        "flowChartInputOutput" => ShapeGeometry.FlowchartData,
        "trapezoid" => ShapeGeometry.Trapezoid,
        "plus" or "mathPlus" => ShapeGeometry.Plus,
        "star4" => ShapeGeometry.Star4,
        "star5" => ShapeGeometry.Star5,
        "star6" => ShapeGeometry.Star6,
        "heart" => ShapeGeometry.Heart,
        "wedgeRectCallout" => ShapeGeometry.RectangularCallout,
        "wedgeRoundRectCallout" => ShapeGeometry.RoundedCallout,
        "wedgeEllipseCallout" => ShapeGeometry.OvalCallout,
        "flowChartTerminator" => ShapeGeometry.FlowchartTerminator,
        "flowChartDocument" => ShapeGeometry.FlowchartDocument,
        "flowChartPredefinedProcess" => ShapeGeometry.FlowchartPredefinedProcess,
        "flowChartManualInput" => ShapeGeometry.FlowchartManualInput,
        not null when preset == "line" || preset.Contains("Connector", StringComparison.Ordinal) => ShapeGeometry.Line,
        _ => ShapeGeometry.Rectangle,
    };

    /// <summary>Relleno: el de la forma o, si no dice nada, el de su estilo.</summary>
    public string? Fill(XElement? properties, XElement? style)
    {
        if (properties?.Element(A + "noFill") is not null)
        {
            return null;
        }

        if (properties?.Element(A + "solidFill") is { } solid)
        {
            return Color(solid.Elements().FirstOrDefault());
        }

        if (properties?.Element(A + "gradFill")?.Descendants(A + "gs").FirstOrDefault() is { } stop)
        {
            return Color(stop.Elements().FirstOrDefault());
        }

        var reference = style?.Element(A + "fillRef");
        return Measures.Integer((string?)reference?.Attribute("idx")) is > 0 ? Color(reference!.Elements().FirstOrDefault()) : null;
    }

    /// <summary>Color del contorno: el de la forma o, si no dice nada, el de su estilo.</summary>
    private string? LineColor(XElement? line, XElement? reference)
    {
        if (line?.Element(A + "noFill") is not null)
        {
            return null;
        }

        if (line?.Element(A + "solidFill") is { } solid)
        {
            return Color(solid.Elements().FirstOrDefault());
        }

        return Measures.Integer((string?)reference?.Attribute("idx")) is > 0 ? Color(reference!.Elements().FirstOrDefault()) : null;
    }

    private static bool Arrow(XElement? end) => (string?)end?.Attribute("type") is { } type && type != "none";

    private static bool On(XAttribute? attribute) => (string?)attribute is "1" or "true";

    /// <summary>
    /// Color de DrawingML en RGB: directo, del tema, del sistema, predefinido o en porcentajes, con sus
    /// modificadores de luminosidad, sombra y tinte.
    /// </summary>
    public string? Color(XElement? element)
    {
        if (element is null)
        {
            return null;
        }

        var value = (string?)element.Attribute("val");
        string? rgb = element.Name.LocalName switch
        {
            "srgbClr" => value,
            "sysClr" => (string?)element.Attribute("lastClr"),
            "schemeClr" => theme.GetValueOrDefault(value ?? string.Empty) ?? theme.GetValueOrDefault(value switch
            {
                "tx1" => "dk1",
                "bg1" => "lt1",
                "tx2" => "dk2",
                "bg2" => "lt2",
                _ => value ?? string.Empty,
            }) ?? value switch
            {
                "dk1" or "tx1" => "000000",
                "lt1" or "bg1" => "FFFFFF",
                _ => null,
            },
            "prstClr" => value switch
            {
                "black" => "000000",
                "white" => "FFFFFF",
                "red" => "FF0000",
                "green" => "008000",
                "blue" => "0000FF",
                "yellow" => "FFFF00",
                "gray" or "grey" => "808080",
                _ => null,
            },
            "scrgbClr" => Percentages(element),
            _ => null,
        };

        if (rgb is not { Length: 6 } || !int.TryParse(rgb, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed))
        {
            return null;
        }

        var (r, g, b) = (((packed >> 16) & 0xFF) / 255.0, ((packed >> 8) & 0xFF) / 255.0, (packed & 0xFF) / 255.0);
        foreach (var modifier in element.Elements())
        {
            var amount = (Measures.Integer((string?)modifier.Attribute("val")) ?? 100_000) / 100_000.0;
            switch (modifier.Name.LocalName)
            {
                case "shade":
                    (r, g, b) = (LinearColor.Shade(r, amount), LinearColor.Shade(g, amount), LinearColor.Shade(b, amount));
                    break;
                case "tint":
                    (r, g, b) = (LinearColor.Tint(r, amount), LinearColor.Tint(g, amount), LinearColor.Tint(b, amount));
                    break;
                case "alpha" when amount <= 0:
                    return null; // Transparente del todo.
                case "satMod":
                    var (hue, saturation, light) = Hsl(r, g, b);
                    (r, g, b) = Rgb(hue, Math.Clamp(saturation * amount, 0, 1), light);
                    break;
                case "satOff":
                    var (tone, strength, glow) = Hsl(r, g, b);
                    (r, g, b) = Rgb(tone, Math.Clamp(strength + amount, 0, 1), glow);
                    break;
                case "hueOff":
                    // En sesentamilésimas de grado.
                    var (from, chroma, level) = Hsl(r, g, b);
                    var turned = from + (amount * 100_000 / 60_000 / 360);
                    (r, g, b) = Rgb(turned - Math.Floor(turned), chroma, level);
                    break;
                case "lumMod" or "lumOff":
                    var (h, s, l) = Hsl(r, g, b);
                    l = modifier.Name.LocalName == "lumMod" ? l * amount : l + amount;
                    (r, g, b) = Rgb(h, s, Math.Clamp(l, 0, 1));
                    break;
            }
        }

        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return $"{Byte(r):X2}{Byte(g):X2}{Byte(b):X2}";
    }

    private static string Percentages(XElement element)
    {
        static int Part(XElement e, string name) => (int)Math.Round(Math.Clamp((Measures.Integer((string?)e.Attribute(name)) ?? 0) / 100_000.0, 0, 1) * 255);
        return $"{Part(element, "r"):X2}{Part(element, "g"):X2}{Part(element, "b"):X2}";
    }

    /// <summary>El color a esa parte del camino entre dos, por tono, saturación y luz, como los que recorre un SmartArt.</summary>
    public static string Between(string from, string to, double share)
    {
        var (a, b) = (Of(from), Of(to));
        var (red, green, blue) = Rgb(a.H + ((b.H - a.H) * share), a.S + ((b.S - a.S) * share), a.L + ((b.L - a.L) * share));
        return $"{Byte(red):X2}{Byte(green):X2}{Byte(blue):X2}";

        static (double H, double S, double L) Of(string color) => Hsl(Part(color, 0), Part(color, 2), Part(color, 4));
        static double Part(string color, int at) => int.Parse(color.AsSpan(at, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
    }

    private static (double H, double S, double L) Hsl(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (max - min < 1e-9)
        {
            return (0, 0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? ((g - b) / d) + (g < b ? 6 : 0) : max == g ? ((b - r) / d) + 2 : ((r - g) / d) + 4;
        return (h / 6, s, l);
    }

    private static (double R, double G, double B) Rgb(double h, double s, double l)
    {
        if (s < 1e-9)
        {
            return (l, l, l);
        }

        var q = l < 0.5 ? l * (1 + s) : l + s - (l * s);
        var p = (2 * l) - q;
        static double Hue(double p, double q, double t)
        {
            t = t < 0 ? t + 1 : t > 1 ? t - 1 : t;
            return t < 1 / 6.0 ? p + ((q - p) * 6 * t) : t < 0.5 ? q : t < 2 / 3.0 ? p + ((q - p) * ((2 / 3.0) - t) * 6) : p;
        }

        return (Hue(p, q, h + (1 / 3.0)), Hue(p, q, h), Hue(p, q, h - (1 / 3.0)));
    }
}
