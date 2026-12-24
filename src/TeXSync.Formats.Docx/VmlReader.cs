using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Cómo se ve lo que Word guarda en VML, su formato antiguo de dibujo, y aquí se conserva sin editar: la imagen de un objeto
/// incrustado (<c>w:object</c>), la línea horizontal (<c>o:hr</c>), las líneas, formas y cuadros de texto, solos o en grupo, y
/// los rótulos de WordArt. Una forma con un contorno que no se conoce no se dibuja.
/// </summary>
internal static class VmlReader
{
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace O = "urn:schemas-microsoft-com:office:office";
    private static readonly XNamespace W10 = "urn:schemas-microsoft-com:office:word";
    private static readonly XNamespace W = WordNames.Main;
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>Dónde va una forma y cuánto mide, en puntos.</summary>
    private readonly record struct Box(double X, double Y, double Width, double Height);

    /// <summary>
    /// La forma que se dibuja, de ancho cero si ocupa todo el del texto y con su colocación si flota; <c>null</c> si es otra cosa.
    /// </summary>
    /// <param name="text">Lee los párrafos de un <c>w:txbxContent</c> a partir de su XML.</param>
    public static Shape? Read(string xml, PackageIndex package, Func<string, ImmutableArray<Block>> text)
    {
        XElement root;
        try
        {
            root = XElement.Parse(xml);
        }
        catch (XmlException)
        {
            return null;
        }

        if (root.Elements().FirstOrDefault(e => e.Name.Namespace == V && e.Name != V + "shapetype" && e.Attribute("style") is not null) is not { } element)
        {
            return null;
        }

        var style = StyleOf(element);
        if ((string?)element.Attribute(O + "hr") is "t" or "true")
        {
            return Points(style, "height") is > 0 and < 5000 and var thick
                ? new Shape(Length.Zero, Length.FromPoints(thick), []) { Line = null, Fill = Color((string?)element.Attribute("fillcolor")) ?? "A0A0A0" } : null;
        }

        var isLine = element.Name == V + "line";
        var (x, y) = (Points(style, "margin-left") ?? Points(style, "left") ?? 0, Points(style, "margin-top") ?? Points(style, "top") ?? 0);
        var box = isLine ? Ends(element) : new Box(x, y, Points(style, "width") ?? 0, Points(style, "height") ?? 0);
        if (box is not { Width: >= 0 and < 5000, Height: >= 0 and < 5000 } || (!isLine && (box.Width == 0 || box.Height == 0)) || Draw(element, box, package, text) is not { } shape)
        {
            return null;
        }

        return style.GetValueOrDefault("position") == "absolute" || isLine ? shape with { X = default, Y = default, Floating = Placement(element, style, box) } : shape with { X = default, Y = default };
    }

    // ---------------------------------------------------------------- Formas

    private static Shape? Draw(XElement element, Box box, PackageIndex package, Func<string, ImmutableArray<Block>> text)
    {
        var style = StyleOf(element);
        var flip = style.GetValueOrDefault("flip") ?? string.Empty;
        var shape = new Shape(Length.FromPoints(box.Width), Length.FromPoints(box.Height), [])
        {
            X = Length.FromPoints(box.X), Y = Length.FromPoints(box.Y), Line = null, Fill = null, Rotation = Angle(style.GetValueOrDefault("rotation")),
            FlipHorizontal = flip.Contains('x', StringComparison.Ordinal), FlipVertical = flip.Contains('y', StringComparison.Ordinal),
        };
        if (element.Name == V + "group")
        {
            var (ox, oy) = Pair((string?)element.Attribute("coordorigin"), 0);
            var (width, height) = Pair((string?)element.Attribute("coordsize"), 1000);
            var (sx, sy) = (box.Width / Math.Max(width, 1), box.Height / Math.Max(height, 1));
            var children = element.Elements().Where(e => e.Name.Namespace == V && e.Name != V + "shapetype").Select(child =>
            {
                var own = StyleOf(child);
                var at = child.Name == V + "line" ? Ends(child) : new Box(Points(own, "left") ?? 0, Points(own, "top") ?? 0, Points(own, "width") ?? 0, Points(own, "height") ?? 0);
                return Draw(child, new Box((at.X - ox) * sx, (at.Y - oy) * sy, at.Width * sx, at.Height * sy), package, text);
            }).OfType<Shape>().ToImmutableArray();
            return children.IsEmpty ? null : shape with { Children = children };
        }

        var kind = Kind(element);
        if (element.Element(V + "imagedata") is { } image)
        {
            return (string?)image.Attribute(R + "id") is { } id && package.Picture(id, null) is { } picture ? shape with { Picture = picture } : null;
        }

        if (kind == 75 || Geometry(element, kind) is not { } geometry)
        {
            return null; // El fondo de un lienzo, o un contorno propio.
        }

        shape = Paint(shape with { Geometry = geometry }, element);
        if (element.Name == V + "line")
        {
            var ((fromX, fromY), (toX, toY)) = (Pair((string?)element.Attribute("from"), 0), Pair((string?)element.Attribute("to"), 0));
            shape = shape with { FlipHorizontal = toX < fromX, FlipVertical = toY < fromY };
        }

        if (geometry == ShapeGeometry.Line)
        {
            return shape with { Fill = null, Gradient = null };
        }

        if (element.Element(V + "textpath") is { } path && (string?)path.Attribute("string") is { Length: > 0 } said)
        {
            static ShapePath Edge(double y) => new([new(PathCommand.Move, 0, y), new(PathCommand.Line, 1, y)]);

            // Un rótulo: el relleno, la línea y la sombra son de las letras, que se estiran a su caja.
            var letters = StyleOf(path);
            var format = new RunFormat(
                Bold: letters.GetValueOrDefault("font-weight") == "bold", Italic: letters.GetValueOrDefault("font-style") == "italic",
                Font: letters.GetValueOrDefault("font-family")?.Trim('"', '\''), Size: Points(letters, "font-size") is > 1 and var size ? size : 36, Color: shape.Fill);
            return new Shape(shape.Width, shape.Height, [new Paragraph(null, [new TextRun(said, new TextPaint(shape, filled: shape.Fill is not null, shape.Fill).On(format))]) { Alignment = ParagraphAlignment.Left }])
            {
                X = shape.X, Y = shape.Y, Rotation = shape.Rotation, Line = null, Fill = null, Warp = TextWarp.Plain, WarpCurves = [Edge(0), Edge(1)],
                PaddingLeft = default, PaddingTop = default, PaddingRight = default, PaddingBottom = default,
            };
        }

        if (element.Element(V + "textbox") is not { } inside || inside.Element(W + "txbxContent") is not { } content)
        {
            return shape;
        }

        var inset = ((string?)inside.Attribute("inset") ?? string.Empty).Split(',');
        Length Side(int i, double none) => Length.FromPoints(i < inset.Length && Measure(inset[i]) is { } own ? own : none);
        var flow = StyleOf(inside);
        return shape with
        {
            Blocks = text(content.ToString(SaveOptions.DisableFormatting)),
            PaddingLeft = Side(0, 7.2), PaddingTop = Side(1, 3.6), PaddingRight = Side(2, 7.2), PaddingBottom = Side(3, 3.6),
            TextAnchor = style.GetValueOrDefault("v-text-anchor") switch { "middle" => ShapeTextAnchor.Center, "bottom" => ShapeTextAnchor.Bottom, _ => ShapeTextAnchor.Top },
            TextAngle = flow.GetValueOrDefault("layout-flow")?.StartsWith("vertical", StringComparison.Ordinal) != true ? 0 : flow.GetValueOrDefault("mso-layout-flow-alt") == "bottom-to-top" ? 270 : 90,
        };
    }

    /// <summary>El número de su clase de forma: el de su <c>v:shapetype</c>, que Word escribe en su nombre.</summary>
    private static int Kind(XElement element) =>
        (string?)element.Attribute("type") is { } type && type.LastIndexOf("_t", StringComparison.Ordinal) is >= 0 and var at && int.TryParse(type.AsSpan(at + 2), NumberStyles.None, CultureInfo.InvariantCulture, out var kind) ? kind : 0;

    private static ShapeGeometry? Geometry(XElement element, int kind) => element.Name.LocalName switch
    {
        "rect" => ShapeGeometry.Rectangle,
        "roundrect" => ShapeGeometry.RoundedRectangle,
        "oval" => ShapeGeometry.Ellipse,
        "line" => ShapeGeometry.Line,
        "shape" when element.Element(V + "textpath") is not null => ShapeGeometry.Rectangle,
        "shape" => kind switch
        {
            1 or 202 => ShapeGeometry.Rectangle,
            2 => ShapeGeometry.RoundedRectangle,
            3 => ShapeGeometry.Ellipse,
            4 => ShapeGeometry.Diamond,
            5 => ShapeGeometry.Triangle,
            6 => ShapeGeometry.RightTriangle,
            20 or 32 => ShapeGeometry.Line,
            _ => null,
        },
        _ => null,
    };

    /// <summary>Relleno, línea y sombra. Si no se dicen, son blanco, negra de tres cuartos de punto y ninguna.</summary>
    private static Shape Paint(Shape shape, XElement element)
    {
        var (fill, stroke, shadow) = (element.Element(V + "fill"), element.Element(V + "stroke"), element.Element(V + "shadow"));
        if (IsOn(element.Attribute("filled") ?? fill?.Attribute("on")))
        {
            var color = Color((string?)element.Attribute("fillcolor") ?? (string?)fill?.Attribute("color")) ?? "FFFFFF";
            shape = shape with { Fill = color, FillOpacity = Fraction((string?)element.Attribute("opacity") ?? (string?)fill?.Attribute("opacity")) ?? 1, Gradient = Gradient(fill, color) };
        }

        if (IsOn(element.Attribute("stroked") ?? stroke?.Attribute("on")))
        {
            shape = shape with
            {
                Line = Color((string?)element.Attribute("strokecolor") ?? (string?)stroke?.Attribute("color")) ?? "000000",
                LineWidth = Measure((string?)element.Attribute("strokeweight") ?? (string?)stroke?.Attribute("weight")) ?? 0.75,
                Dash = (string?)stroke?.Attribute("dashstyle") switch { "dash" or "longDash" => LineDash.Dash, "1 1" or "dot" => LineDash.Dot, _ => LineDash.Solid },
                HeadArrow = (string?)stroke?.Attribute("startarrow") is { } start && start != "none",
                TailArrow = (string?)stroke?.Attribute("endarrow") is { } end && end != "none",
            };
        }

        // La sombra en perspectiva va con una matriz: se ve sin ella.
        if (shadow is not null && (string?)shadow.Attribute("on") is "t" or "true" && (string?)shadow.Attribute("type") is null or "single")
        {
            var offset = ((string?)shadow.Attribute("offset") ?? "2pt,2pt").Split(',');
            var (dx, dy) = (Measure(offset[0]) ?? (offset[0].Length > 0 ? 0 : 2), offset.Length > 1 ? Measure(offset[1]) ?? 2 : 2);
            shape = shape with
            {
                Effects = new ShapeEffects
                {
                    Shadow = new ShapeShadow(Color((string?)shadow.Attribute("color")) ?? "808080", Fraction((string?)shadow.Attribute("opacity")) ?? 1, 0, Math.Sqrt((dx * dx) + (dy * dy)), Math.Atan2(dy, dx) * 180 / Math.PI),
                },
            };
        }

        return shape;
    }

    /// <summary>Un degradado recto: VML lo cuenta de abajo arriba y gira contra el reloj.</summary>
    private static ShapeGradient? Gradient(XElement? fill, string color)
    {
        if ((string?)fill?.Attribute("type") != "gradient")
        {
            return null;
        }

        var stops = ((string?)fill.Attribute("colors") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim().Split(' ', 2)).Where(s => s.Length == 2 && Fraction(s[0]) is not null && Color(s[1]) is not null)
            .Select(s => new GradientStop(Fraction(s[0])!.Value, Color(s[1])!)).ToImmutableArray();
        var last = Color((string?)fill.Attribute("color2")) ?? "FFFFFF";
        return new ShapeGradient(stops.Length > 1 ? stops : [new GradientStop(0, color), new GradientStop(1, last)], (270 + Angle((string?)fill.Attribute("angle")) + ((string?)fill.Attribute("focus") == "100%" ? 180 : 0)) % 360);
    }

    // ---------------------------------------------------------------- Colocación

    private static FloatingPlacement Placement(XElement element, Dictionary<string, string> style, Box box)
    {
        static PositionAlignment Side(string? value) => value switch
        {
            "left" or "top" => PositionAlignment.Start,
            "center" => PositionAlignment.Center,
            "right" or "bottom" => PositionAlignment.End,
            "inside" => PositionAlignment.Inside,
            "outside" => PositionAlignment.Outside,
            _ => PositionAlignment.None,
        };
        var (across, down) = (Side(style.GetValueOrDefault("mso-position-horizontal")), Side(style.GetValueOrDefault("mso-position-vertical")));
        _ = long.TryParse(style.GetValueOrDefault("z-index"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var order);
        return new FloatingPlacement(
            style.GetValueOrDefault("mso-position-horizontal-relative") switch
            {
                "page" => AnchorFrame.Page, "margin" => AnchorFrame.Margin, "char" => AnchorFrame.Character,
                "left-margin-area" => AnchorFrame.LeftMargin, "right-margin-area" => AnchorFrame.RightMargin, _ => AnchorFrame.Column,
            },
            across == PositionAlignment.None ? Length.FromPoints(box.X) : null,
            across,
            style.GetValueOrDefault("mso-position-vertical-relative") switch
            {
                "page" => AnchorFrame.Page, "margin" => AnchorFrame.Margin, "line" => AnchorFrame.Line,
                "top-margin-area" => AnchorFrame.TopMargin, "bottom-margin-area" => AnchorFrame.BottomMargin, _ => AnchorFrame.Paragraph,
            },
            down == PositionAlignment.None ? Length.FromPoints(box.Y) : null,
            down,
            (string?)element.Element(W10 + "wrap")?.Attribute("type") switch
            {
                "square" => TextWrap.Square, "tight" => TextWrap.Tight, "through" => TextWrap.Through, "topAndBottom" => TextWrap.TopAndBottom,
                _ => order < 0 ? TextWrap.BehindText : TextWrap.InFrontOfText,
            })
        {
            Order = Math.Abs(order),
        };
    }

    /// <summary>La caja de una línea, que va de <c>from</c> a <c>to</c>.</summary>
    private static Box Ends(XElement line)
    {
        var ((x1, y1), (x2, y2)) = (Pair((string?)line.Attribute("from"), 0), Pair((string?)line.Attribute("to"), 0));
        return new Box(Math.Min(x1, x2), Math.Min(y1, y2), Math.Abs(x2 - x1), Math.Abs(y2 - y1));
    }

    // ---------------------------------------------------------------- Valores

    private static Dictionary<string, string> StyleOf(XElement element) => ((string?)element.Attribute("style") ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Split(':', 2, StringSplitOptions.TrimEntries)).Where(p => p.Length == 2).DistinctBy(p => p[0]).ToDictionary(p => p[0], p => p[1], StringComparer.OrdinalIgnoreCase);

    private static double? Points(Dictionary<string, string> style, string name) => Measure(style.GetValueOrDefault(name));

    /// <summary>Una medida en puntos; sin unidad vale lo que dice, que en un grupo son las suyas.</summary>
    private static double? Measure(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        var digits = text.TrimEnd([.. "abcdefghijklmnopqrstuvwxyz"]);
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number * (text[digits.Length..] switch { "in" => 72, "cm" => 72 / 2.54, "mm" => 72 / 25.4, "px" => 0.75, "emu" => 1 / 12700d, _ => 1 })
            : null;
    }

    private static (double X, double Y) Pair(string? value, double none) => (value ?? string.Empty).Split(',') is [var x, var y] ? (Measure(x) ?? none, Measure(y) ?? none) : (none, none);

    /// <summary>Una fracción: «0.5», «50%» o en 65536 partes, «32768f».</summary>
    private static double? Fraction(string? value) => value is not { Length: > 0 } ? null
        : double.TryParse(value.TrimEnd('f', '%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number / (value[^1] switch { 'f' => 65536, '%' => 100, _ => 1 }) : null;

    /// <summary>Un ángulo en grados, o en 65536 partes de grado si acaba en «f» o «fd».</summary>
    private static double Angle(string? value) => value is { Length: > 0 } && double.TryParse(value.TrimEnd('f', 'd'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
        ? number / (value[^1] is 'f' or 'd' ? 65536 : 1) : 0;

    private static bool IsOn(XAttribute? value) => value is null || (string)value is not ("f" or "false" or "0");

    /// <summary>Un color: «#rgb», «#rrggbb» o su nombre, sin el del tema que lo sigue entre corchetes.</summary>
    private static string? Color(string? value)
    {
        var name = value?.Split(' ')[0].ToLowerInvariant();
        return name switch
        {
            ['#', var r, var g, var b] => string.Concat(r, r, g).ToUpperInvariant() + string.Concat(g, b, b).ToUpperInvariant(),
            ['#', ..] when name.Length == 7 => name[1..].ToUpperInvariant(),
            "black" or "windowtext" => "000000",
            "white" or "window" => "FFFFFF",
            "red" => "FF0000",
            "lime" => "00FF00",
            "blue" => "0000FF",
            "yellow" => "FFFF00",
            "aqua" => "00FFFF",
            "fuchsia" => "FF00FF",
            "silver" => "C0C0C0",
            "gray" => "808080",
            "maroon" => "800000",
            "green" => "008000",
            "navy" => "000080",
            "olive" => "808000",
            "purple" => "800080",
            "teal" => "008080",
            _ => null,
        };
    }
}
