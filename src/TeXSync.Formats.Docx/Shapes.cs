using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Formas de dibujo de Word (<c>wps:wsp</c>) y grupos de formas (<c>wpg:wgp</c>): su contorno, colores (directos,
/// del tema o del estilo de la forma), texto y posición, para mostrarlas. Se conservan sin editar.
/// </summary>
internal static class Shapes
{
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private static readonly XNamespace Wpg = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace W = WordNames.Main;

    /// <summary>Grosor de contorno de cada estilo de línea del tema de Office (<c>a:lnRef idx</c> 1, 2 y 3), en EMU.</summary>
    private static readonly long[] ThemeLineWidths = [6350, 12700, 19050];

    /// <summary>Colores del tema (<c>a:clrScheme</c>): <c>dk1</c>, <c>lt1</c>, <c>accent1</c>... en RGB.</summary>
    public static ImmutableDictionary<string, string> ThemeColors(ZipArchive zip, PackageIndex index)
    {
        var colors = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        if (index.PartOfType("/theme") is not { } part || PackageIndex.Entry(zip, part) is not { } entry)
        {
            return colors.ToImmutable();
        }

        try
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var scheme = XElement.Load(reader).Descendants(A + "clrScheme").FirstOrDefault();
            foreach (var color in scheme?.Elements() ?? [])
            {
                var value = color.Elements().FirstOrDefault() switch
                {
                    { } e when e.Name == A + "srgbClr" => (string?)e.Attribute("val"),
                    { } e when e.Name == A + "sysClr" => (string?)e.Attribute("lastClr"),
                    _ => null,
                };
                if (value is { Length: 6 })
                {
                    colors[color.Name.LocalName] = value.ToUpperInvariant();
                }
            }
        }
        catch (XmlException)
        {
        }

        return colors.ToImmutable();
    }

    /// <summary>
    /// Lee la forma de un <c>w:drawing</c> o de la primera opción de un <c>mc:AlternateContent</c>. Devuelve
    /// <c>null</c> si es otra cosa (imagen, lienzo, gráfico) o no se sabe colocar.
    /// </summary>
    /// <param name="text">Lee los párrafos de un <c>w:txbxContent</c> a partir de su XML.</param>
    public static Shape? Read(string xml, IReadOnlyDictionary<string, string> theme, Func<string, ImmutableArray<Block>> text)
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

        var container = root.DescendantsAndSelf()
            .FirstOrDefault(e => (e.Name == Wp + "inline" || e.Name == Wp + "anchor") && !e.Ancestors(Mc + "Fallback").Any());
        if (container?.Element(Wp + "extent") is not { } extent || Emu(extent, "cx") is not { } cx || Emu(extent, "cy") is not { } cy)
        {
            return null;
        }

        FloatingPlacement? floating = null;
        if (container.Name == Wp + "anchor")
        {
            // Una posición en porcentaje (wp14) trae su alternativa en EMU: se usa esa.
            foreach (var choice in container.Elements(Mc + "AlternateContent").ToList())
            {
                choice.ReplaceWith(choice.Element(Mc + "Fallback")?.Elements() ?? []);
            }

            try
            {
                floating = Drawings.Placement(new DW.Anchor(container.ToString(SaveOptions.DisableFormatting)));
            }
            catch (Exception exception) when (exception is XmlException or InvalidOperationException or FormatException)
            {
                return null;
            }

            if (floating is null)
            {
                return null;
            }
        }

        var data = container.Element(A + "graphic")?.Element(A + "graphicData")?.Elements().FirstOrDefault();
        var reader = new Reader(theme, text);
        var shape = data switch
        {
            { } wsp when wsp.Name == Wps + "wsp" => reader.Shape(wsp, cx, cy),
            { } group when group.Name == Wpg + "wgp" => reader.Group(group, cx, cy),
            _ => null,
        };
        return shape is null ? null : shape with { Floating = floating };
    }

    private static Length? Emu(XElement? element, string attribute) =>
        Measures.Integer((string?)element?.Attribute(attribute)) is { } value ? new Length(value) : null;

    private sealed class Reader(IReadOnlyDictionary<string, string> theme, Func<string, ImmutableArray<Block>> text)
    {
        /// <summary>Una forma con su caja de <paramref name="width"/> por <paramref name="height"/>.</summary>
        public Shape Shape(XElement wsp, Length width, Length height)
        {
            var properties = wsp.Element(Wps + "spPr");
            var style = wsp.Element(Wps + "style");
            var transform = properties?.Element(A + "xfrm");
            var geometry = Geometry((string?)properties?.Element(A + "prstGeom")?.Attribute("prst"));
            var line = properties?.Element(A + "ln");
            var body = wsp.Element(Wps + "bodyPr");
            var content = wsp.Element(Wps + "txbx")?.Element(W + "txbxContent");
            var lineReference = style?.Element(A + "lnRef");
            var lineIndex = Measures.Integer((string?)lineReference?.Attribute("idx")) ?? 0;

            return new Shape(width, height, content is null ? [] : text(content.ToString(SaveOptions.DisableFormatting)))
            {
                Geometry = geometry,
                Fill = geometry == ShapeGeometry.Line ? null : Fill(properties, style),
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
                PaddingLeft = Emu(body, "lIns") ?? Length.FromInches(0.1),
                PaddingTop = Emu(body, "tIns") ?? Length.FromInches(0.05),
                PaddingRight = Emu(body, "rIns") ?? Length.FromInches(0.1),
                PaddingBottom = Emu(body, "bIns") ?? Length.FromInches(0.05),
            };
        }

        /// <summary>
        /// Un grupo: cada forma de dentro se coloca y se escala del sistema de coordenadas del grupo
        /// (<c>a:chOff</c>, <c>a:chExt</c>) a la caja que ocupa el grupo.
        /// </summary>
        public Shape Group(XElement group, Length width, Length height)
        {
            var transform = group.Element(Wpg + "grpSpPr")?.Element(A + "xfrm");
            var childOffset = transform?.Element(A + "chOff");
            var childExtent = transform?.Element(A + "chExt");
            var (ox, oy) = (Emu(childOffset, "x")?.Emu ?? 0, Emu(childOffset, "y")?.Emu ?? 0);
            var sx = Emu(childExtent, "cx") is { Emu: > 0 } ex ? (double)width.Emu / ex.Emu : 1;
            var sy = Emu(childExtent, "cy") is { Emu: > 0 } ey ? (double)height.Emu / ey.Emu : 1;

            var children = ImmutableArray.CreateBuilder<Shape>();
            foreach (var child in group.Elements())
            {
                var own = (child.Name == Wps + "wsp" ? child.Element(Wps + "spPr") : child.Element(Wpg + "grpSpPr"))?.Element(A + "xfrm");
                if (own is null || (child.Name != Wps + "wsp" && child.Name != Wpg + "grpSp"))
                {
                    continue;
                }

                var off = own.Element(A + "off");
                var ext = own.Element(A + "ext");
                var w = new Length((long)Math.Round((Emu(ext, "cx")?.Emu ?? 0) * sx));
                var h = new Length((long)Math.Round((Emu(ext, "cy")?.Emu ?? 0) * sy));
                var shape = child.Name == Wps + "wsp" ? Shape(child, w, h) : Group(child, w, h);
                children.Add(shape with
                {
                    X = new Length((long)Math.Round(((Emu(off, "x")?.Emu ?? 0) - ox) * sx)),
                    Y = new Length((long)Math.Round(((Emu(off, "y")?.Emu ?? 0) - oy) * sy)),
                });
            }

            return new Shape(width, height, []) { Children = children.ToImmutable(), Line = null, Fill = null };
        }

        private static ShapeGeometry Geometry(string? preset) => preset switch
        {
            "roundRect" or "snipRoundRect" or "round2SameRect" => ShapeGeometry.RoundedRectangle,
            "ellipse" or "flowChartConnector" => ShapeGeometry.Ellipse,
            "triangle" or "flowChartExtract" => ShapeGeometry.Triangle,
            "rtTriangle" => ShapeGeometry.RightTriangle,
            "diamond" or "flowChartDecision" => ShapeGeometry.Diamond,
            "rightArrow" => ShapeGeometry.RightArrow,
            "leftArrow" => ShapeGeometry.LeftArrow,
            "upArrow" => ShapeGeometry.UpArrow,
            "downArrow" => ShapeGeometry.DownArrow,
            not null when preset == "line" || preset.Contains("Connector", StringComparison.Ordinal) => ShapeGeometry.Line,
            _ => ShapeGeometry.Rectangle,
        };

        /// <summary>Relleno: el de la forma o, si no dice nada, el de su estilo.</summary>
        private string? Fill(XElement? properties, XElement? style)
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
        private string? Color(XElement? element)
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
                "schemeClr" => theme.GetValueOrDefault(value switch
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
                        (r, g, b) = (r * amount, g * amount, b * amount);
                        break;
                    case "tint":
                        (r, g, b) = (1 - ((1 - r) * amount), 1 - ((1 - g) * amount), 1 - ((1 - b) * amount));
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
}
