using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Formas de dibujo de Word (<c>wps:wsp</c>) y grupos de formas (<c>wpg:wgp</c>): su contorno, colores (directos,
/// del tema o del estilo de la forma), texto y posición, y las imágenes (<c>pic:pic</c>) y grupos anidados de un grupo.
/// Cada forma y cada grupo guarda su elemento original (<see cref="ShapeSource"/>) para reescribirlo al editar su
/// texto, agruparlo o desagruparlo.
/// </summary>
internal static partial class Shapes
{
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private static readonly XNamespace Wpg = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
    private static readonly XNamespace Pic = Drawings.PictureNamespace;
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace W = WordNames.Main;

    /// <summary>Grosor de contorno de cada estilo de línea del tema de Office (<c>a:lnRef idx</c> 1, 2 y 3), en EMU.</summary>
    private static readonly long[] ThemeLineWidths = [6350, 12700, 19050];

    /// <summary>Los colores del tema de Office de Word, el que usa en un documento sin tema propio.</summary>
    public static ImmutableDictionary<string, string> OfficeTheme { get; } = new Dictionary<string, string>
    {
        ["dk1"] = "000000", ["lt1"] = "FFFFFF", ["dk2"] = "0E2841", ["lt2"] = "E8E8E8",
        ["accent1"] = "156082", ["accent2"] = "E97132", ["accent3"] = "196B24", ["accent4"] = "0F9ED5",
        ["accent5"] = "A02B93", ["accent6"] = "4EA72E", ["hlink"] = "467886", ["folHlink"] = "96607D",
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>Colores del tema (<c>a:clrScheme</c>): <c>dk1</c>, <c>lt1</c>, <c>accent1</c>... en RGB; sin tema, los de <see cref="OfficeTheme"/>.</summary>
    public static ImmutableDictionary<string, string> ThemeColors(ZipArchive zip, PackageIndex index)
    {
        var colors = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        if (index.PartOfType("/theme") is not { } part || PackageIndex.Entry(zip, part) is not { } entry)
        {
            return OfficeTheme;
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
    /// <param name="text">
    /// Lee los párrafos de un <c>w:txbxContent</c> a partir de su XML, con la instantánea con la que se
    /// reescriben al guardar.
    /// </param>
    /// <param name="picture">Recurso al que apunta una relación (<c>r:embed</c> de una imagen).</param>
    /// <summary>
    /// Las formas del dibujo que Word guarda de un SmartArt (<c>dsp:drawing</c>), en su sitio dentro del marco del
    /// diagrama y con su texto, para mostrarlo; vacío si no se entiende. El diagrama mismo queda en el archivo. Con sus
    /// datos (<paramref name="data"/>), el texto de las formas que sale de ellos se puede cambiar; el de las demás no.
    /// </summary>
    public static (ImmutableArray<Shape> Shapes, ImmutableArray<DiagramNode> Outline) Diagram(byte[] part, IReadOnlyDictionary<string, string> theme, byte[]? data = null)
    {
        XNamespace dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
        XElement root;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(part), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            root = XElement.Load(reader);
        }
        catch (XmlException)
        {
            return ([], []);
        }

        XElement? model = null;
        try
        {
            if (data is not null)
            {
                using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                model = XElement.Load(reader);
            }
        }
        catch (XmlException)
        {
            model = null;
        }

        var links = Diagrams.Links(root, model);
        // De qué elemento es cada forma: en una lista de un nivel con sus formas por orden, o en un esquema.
        var tree = Diagrams.Tree(root, model);
        var items = Diagrams.Items(root, model) ?? tree?.Shapes.Select(s => s.Item).ToList();
        var read = new Reader(theme, _ => ([], null), (_, _) => null);
        var shapes = ImmutableArray.CreateBuilder<Shape>();
        foreach (var (sp, index) in Diagrams.Shapes(root).Select((sp, index) => (sp, index)))
        {
            var transform = sp.Element(dsp + "spPr")?.Element(A + "xfrm");
            var width = Emu(transform?.Element(A + "ext"), "cx") ?? default;
            var height = Emu(transform?.Element(A + "ext"), "cy") ?? default;

            // Se lee como un wps:wsp: las mismas propiedades con otro espacio de nombres; el texto va en a:p.
            var body = sp.Element(dsp + "txBody");
            var wsp = new XElement(Wps + "wsp",
                sp.Element(dsp + "spPr") is { } properties ? new XElement(Wps + "spPr", properties.Attributes(), properties.Elements()) : null,
                sp.Element(dsp + "style") is { } style ? new XElement(Wps + "style", style.Attributes(), style.Elements()) : null,
                body?.Element(A + "bodyPr") is { } bodyPr ? new XElement(Wps + "bodyPr", bodyPr.Attributes(), bodyPr.Elements()) : null);
            var shape = read.Shape(wsp, width, height);
            var blocks = (body?.Elements(A + "p") ?? []).Select(p => (Block)new Paragraph(null, [.. p.Elements(A + "r").Select(r =>
                new TextRun(r.Element(A + "t")?.Value ?? string.Empty, new RunFormat(
                    Bold: (string?)r.Element(A + "rPr")?.Attribute("b") is "1" or "true",
                    Italic: (string?)r.Element(A + "rPr")?.Attribute("i") is "1" or "true",
                    Size: Measures.Integer((string?)r.Element(A + "rPr")?.Attribute("sz")) is { } size ? size / 100.0 : null)))])
            {
                Alignment = (string?)p.Element(A + "pPr")?.Attribute("algn") switch
                {
                    "ctr" => ParagraphAlignment.Center,
                    "r" => ParagraphAlignment.Right,
                    _ => null,
                },
            }).Where(p => p.PlainText.Length > 0).ToImmutableArray();
            shapes.Add(shape with
            {
                Source = null,
                Blocks = blocks,
                X = Emu(transform?.Element(A + "off"), "x") ?? default,
                Y = Emu(transform?.Element(A + "off"), "y") ?? default,
                TextAnchor = blocks.IsEmpty ? shape.TextAnchor : ShapeTextAnchor.Center,
                TextLocked = links[index] is null,
                DiagramItem = items?[index],
                DiagramConnector = items is not null && tree is { } outline && outline.Shapes[index].Connector,
            });
        }

        return (shapes.ToImmutable(), items is null || tree is null ? [] : [.. tree.Value.Nodes.Select((node, i) => new DiagramNode(node.Level, i) { Side = node.Side })]);
    }

    public static Shape? Read(
        string xml,
        IReadOnlyDictionary<string, string> theme,
        Func<string, (ImmutableArray<Block> Blocks, DocxSource? Story)> text,
        Func<string, string?, string?> picture)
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
        var reader = new Reader(theme, text, picture);
        var shape = data switch
        {
            { } wsp when wsp.Name == Wps + "wsp" => reader.Shape(wsp, cx, cy),
            { } group when group.Name == Wpg + "wgp" => reader.Group(group, cx, cy),
            _ => null,
        };
        return shape is null ? null : shape with { Floating = floating };
    }

    /// <summary>El curvado del texto como <c>a:prstTxWarp</c> con el prefijo dado (vacío sin curvado).</summary>
    private static string WarpElement(TextWarp warp, string prefix) => warp switch
    {
        TextWarp.None => string.Empty,
        _ => $"<{prefix}prstTxWarp prst=\"{WarpName(warp)}\"><{prefix}avLst/></{prefix}prstTxWarp>",
    };

    private static string WarpName(TextWarp warp) => warp switch
    {
        TextWarp.ArchUp => "textArchUp",
        TextWarp.ArchDown => "textArchDown",
        TextWarp.Wave => "textWave1",
        TextWarp.SlantUp => "textSlantUp",
        TextWarp.SlantDown => "textSlantDown",
        _ => "textNoShape",
    };

    /// <summary>
    /// Cambia el curvado del texto de la primera forma de un dibujo: quita su <c>a:prstTxWarp</c> y, si hay curvado,
    /// pone el nuevo al principio de su <c>wps:bodyPr</c>. El resto del dibujo queda igual.
    /// </summary>
    public static string SetWarp(string xml, TextWarp warp)
    {
        var body = BodyProperties().Match(xml);
        if (!body.Success)
        {
            return xml;
        }

        var element = warp == TextWarp.None ? string.Empty
            : $"<a:prstTxWarp xmlns:a=\"{A.NamespaceName}\" prst=\"{WarpName(warp)}\"><a:avLst/></a:prstTxWarp>";
        if (body.Groups["empty"].Success)
        {
            var open = body.Value[..^2].TrimEnd();
            return string.Concat(xml.AsSpan(0, body.Index), $"{open}>{element}</{body.Groups["name"].Value}>", xml.AsSpan(body.Index + body.Length));
        }

        var after = body.Index + body.Length;
        var rest = xml[after..];
        var old = WarpPresent().Match(rest);
        if (old.Success && old.Index == 0)
        {
            rest = rest[old.Length..];
        }

        return string.Concat(xml.AsSpan(0, after), element, rest);
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"<(?<name>[\w.-]+:bodyPr)\b[^>]*?(?<empty>/)?>")]
    private static partial System.Text.RegularExpressions.Regex BodyProperties();

    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*<([\w.-]+:)?prstTxWarp\b[^>]*?(/>|>.*?</([\w.-]+:)?prstTxWarp>)", System.Text.RegularExpressions.RegexOptions.Singleline)]
    private static partial System.Text.RegularExpressions.Regex WarpPresent();

    /// <summary>
    /// Sustituye el contenido de los cuadros de texto (<c>w:txbxContent</c>) de las formas indicadas, por su orden
    /// entre las formas e imágenes (<c>wps:wsp</c>, <c>pic:pic</c>) del dibujo sin contar las que van dentro de otro
    /// cuadro de texto: el de <see cref="Shape.Leaves"/>. El resto del texto queda igual.
    /// </summary>
    public static string ReplaceText(string xml, Namespaces scope, IReadOnlyDictionary<int, string> texts)
    {
        if (texts.Count == 0)
        {
            return xml;
        }

        var lineStarts = Drawings.LineStarts(xml);
        var edits = new List<(int Start, int End, string Text)>();
        using (var reader = XmlReader.Create(new StringReader(xml), Drawings.Settings, scope.Context()))
        {
            var info = (IXmlLineInfo)reader;
            var leaf = -1;
            int? inside = null;
            var contentStart = 0;
            while (reader.Read())
            {
                if (inside is { } depth)
                {
                    if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                    {
                        if (texts.TryGetValue(leaf, out var content))
                        {
                            edits.Add((contentStart, Drawings.Index(lineStarts, info) - 2, content));
                        }

                        inside = null;
                    }

                    continue;
                }

                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if ((reader.NamespaceURI == Wps.NamespaceName && reader.LocalName == "wsp") || (reader.NamespaceURI == Pic.NamespaceName && reader.LocalName == "pic"))
                {
                    leaf++;
                }
                else if (reader.NamespaceURI == W.NamespaceName && reader.LocalName == "txbxContent")
                {
                    var start = Drawings.Index(lineStarts, info) - 1;
                    var tagEnd = xml.IndexOf('>', start);
                    if (!reader.IsEmptyElement)
                    {
                        (contentStart, inside) = (tagEnd + 1, reader.Depth);
                    }
                    else if (texts.TryGetValue(leaf, out var content))
                    {
                        edits.Add((start, tagEnd + 1, $"<{reader.Name}>{content}</{reader.Name}>"));
                    }
                }
            }
        }

        var result = new StringBuilder(xml.Length + 256);
        var position = 0;
        foreach (var (start, end, text) in edits.OrderBy(e => e.Start))
        {
            result.Append(xml, position, start - position).Append(text);
            position = end;
        }

        return result.Append(xml, position, xml.Length - position).ToString();
    }

    /// <summary>
    /// Gráfico de una forma o un grupo creado al agrupar o desagrupar, con su <c>a:graphicData/@uri</c>. Lo que
    /// viene de un archivo se escribe con su elemento original, colocado en su sitio; un grupo nuevo, con un
    /// <c>wpg:wgp</c> que reúne los de sus formas, y una imagen nueva, con su <c>pic:pic</c>.
    /// </summary>
    /// <param name="text">Contenido nuevo del cuadro de texto de una forma, o <c>null</c> si no cambió.</param>
    /// <param name="relationship">Relación con la que el documento apunta a un recurso de imagen.</param>
    /// <param name="home">
    /// La forma se leyó de la parte que se escribe: sus relaciones valen. Si no (se pegó desde otro archivo o desde un
    /// encabezado), las imágenes se vuelven a enlazar y las demás relaciones (rellenos de imagen, vínculos) se quitan.
    /// </param>
    public static (string Uri, string Xml) Graphic(Shape shape, Func<Shape, string?> text, Func<string, BlipLink> relationship, Func<ShapeSource, bool> home) =>
        !shape.Children.IsEmpty ? (Wpg.NamespaceName, Group(shape, default, default, Wpg + "wgp", text, relationship, home))
        : shape.Picture is not null ? (Pic.NamespaceName, Leaf(shape, default, default, null, relationship, home))
        : (Wps.NamespaceName, Leaf(shape, default, default, text(shape), relationship, home));

    /// <summary>Un grupo (<paramref name="name"/>: <c>wpg:wgp</c> o, dentro de otro, <c>wpg:grpSp</c>) con su caja en (x, y).</summary>
    private static string Group(Shape shape, Length x, Length y, XName name, Func<Shape, string?> text, Func<string, BlipLink> relationship, Func<ShapeSource, bool> home)
    {
        if (shape.Source is ShapeSource source)
        {
            // Sus formas conservan su sitio en el sistema de coordenadas del grupo (a:chOff, a:chExt).
            var element = XElement.Parse(source.Xml);
            element.Name = name;
            Place(Transform(element, Wpg + "grpSpPr", Wpg + "cNvGrpSpPr"), shape, x, y);
            var leaves = shape.Leaves();
            Rebind(element, leaves, relationship, home(source));
            var texts = new Dictionary<int, string>();
            for (var i = 0; i < leaves.Length; i++)
            {
                if (leaves[i].Picture is null && text(leaves[i]) is { } content)
                {
                    texts[i] = content;
                }
            }

            return ReplaceText(element.ToString(SaveOptions.DisableFormatting), Namespaces.None, texts);
        }

        var (ox, oy) = (x.Emu.ToString(CultureInfo.InvariantCulture), y.Emu.ToString(CultureInfo.InvariantCulture));
        var (cx, cy) = (shape.Width.Emu.ToString(CultureInfo.InvariantCulture), shape.Height.Emu.ToString(CultureInfo.InvariantCulture));
        var prefix = name.LocalName;
        var xml = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<wpg:{prefix} xmlns:wpg=\"{Wpg.NamespaceName}\" xmlns:a=\"{A.NamespaceName}\"><wpg:cNvGrpSpPr/><wpg:grpSpPr><a:xfrm>")
            .Append(CultureInfo.InvariantCulture, $"<a:off x=\"{ox}\" y=\"{oy}\"/><a:ext cx=\"{cx}\" cy=\"{cy}\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"{cx}\" cy=\"{cy}\"/>")
            .Append("</a:xfrm></wpg:grpSpPr>");
        foreach (var child in shape.Children)
        {
            xml.Append(child.Children.IsEmpty
                ? Leaf(child, child.X, child.Y, child.Picture is null ? text(child) : null, relationship, home)
                : Group(child, child.X, child.Y, Wpg + "grpSp", text, relationship, home));
        }

        return xml.Append(CultureInfo.InvariantCulture, $"</wpg:{prefix}>").ToString();
    }

    /// <summary>
    /// El <c>wps:wsp</c> o <c>pic:pic</c> original de una forma o imagen con su caja en (<paramref name="x"/>,
    /// <paramref name="y"/>); una imagen que no viene de un archivo, uno nuevo.
    /// </summary>
    private static string Leaf(Shape shape, Length x, Length y, string? text, Func<string, BlipLink> relationship, Func<ShapeSource, bool> home)
    {
        if (shape.Source is not ShapeSource source)
        {
            return shape.Picture is { Length: > 0 } picture
                ? Drawings.PictureElement(Path.GetFileName(picture), relationship(picture), shape.Crop, x, y, shape.Width, shape.Height, shape.Rotation)
                : NewShape(shape, x, y, text, relationship);
        }

        var element = XElement.Parse(source.Xml);
        var ns = element.Name.Namespace;
        Place(Transform(element, ns + "spPr", ns == Pic ? Pic + "nvPicPr" : null), shape, x, y);
        Rebind(element, [shape], relationship, home(source));
        var xml = element.ToString(SaveOptions.DisableFormatting);
        return text is null ? xml : ReplaceText(xml, Namespaces.None, new Dictionary<int, string> { [0] = text });
    }

    /// <summary>
    /// Una forma que no viene de un archivo de Word (pegada desde RTF, por ejemplo): su <c>wps:wsp</c> hecho del modelo,
    /// con su contorno, relleno, línea, flechas, márgenes y alineación del texto, y su cuadro de texto si tiene.
    /// </summary>
    private static string NewShape(Shape shape, Length x, Length y, string? text, Func<string, BlipLink> relationship)
    {
        static string Emu(Length length) => length.Emu.ToString(CultureInfo.InvariantCulture);
        var line = shape.Geometry == ShapeGeometry.Line && shape.Paths.IsEmpty;
        var preset = shape.Geometry switch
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
        var boxed = !shape.Blocks.IsEmpty || text is not null;
        var turn = shape.Rotation == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" rot=\"{(long)Math.Round(shape.Rotation * 60_000)}\"");
        var flip = turn + (shape.FlipHorizontal ? " flipH=\"1\"" : string.Empty) + (shape.FlipVertical ? " flipV=\"1\"" : string.Empty);
        var xml = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<wps:wsp xmlns:wps=\"{Wps.NamespaceName}\" xmlns:a=\"{A.NamespaceName}\"><wps:cNvSpPr{(boxed && !line ? " txBox=\"1\"" : string.Empty)}/>")
            .Append(CultureInfo.InvariantCulture, $"<wps:spPr><a:xfrm{flip}><a:off x=\"{Emu(x)}\" y=\"{Emu(y)}\"/><a:ext cx=\"{Emu(shape.Width)}\" cy=\"{Emu(shape.Height)}\"/></a:xfrm>")
            .Append(shape.Paths.IsEmpty ? $"<a:prstGeom prst=\"{preset}\"><a:avLst/></a:prstGeom>" : CustomGeometry(shape.Paths))
            .Append(line ? "<a:noFill/>" : NewFill(shape, relationship));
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

        xml.Append("</wps:spPr>");
        if (boxed && !line)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<wps:txbx><w:txbxContent xmlns:w=\"{W.NamespaceName}\"></w:txbxContent></wps:txbx>");
        }

        var anchor = shape.TextAnchor switch
        {
            ShapeTextAnchor.Center => "ctr",
            ShapeTextAnchor.Bottom => "b",
            _ => "t",
        };
        xml.Append(CultureInfo.InvariantCulture, $"<wps:bodyPr rot=\"0\" vert=\"horz\" wrap=\"square\" lIns=\"{Emu(shape.PaddingLeft)}\" tIns=\"{Emu(shape.PaddingTop)}\" rIns=\"{Emu(shape.PaddingRight)}\" bIns=\"{Emu(shape.PaddingBottom)}\" anchor=\"{anchor}\" anchorCtr=\"0\">{WarpElement(shape.Warp, "a:")}<a:noAutofit/></wps:bodyPr></wps:wsp>");
        var result = xml.ToString();
        return boxed && !line && text is not null ? ReplaceText(result, Namespaces.None, new Dictionary<int, string> { [0] = text }) : result;
    }

    /// <summary>Relleno nuevo: imagen, degradado, color o ninguno.</summary>
    private static string NewFill(Shape shape, Func<string, BlipLink> relationship)
    {
        if (shape.FillPicture is { Length: > 0 } picture)
        {
            var mode = shape.FillTiled ? "<a:tile tx=\"0\" ty=\"0\" sx=\"100000\" sy=\"100000\" flip=\"none\" algn=\"tl\"/>" : "<a:stretch><a:fillRect/></a:stretch>";
            return $"<a:blipFill xmlns:r=\"{WordNames.Relationships}\">{relationship(picture).ToXml()}{mode}</a:blipFill>";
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
                    : string.Create(CultureInfo.InvariantCulture, $"<a:lin ang=\"{(long)Math.Round(Degrees(gradient.Angle) * 60_000)}\" scaled=\"0\"/>"))
                .Append("</a:gradFill>").ToString();
        }

        return shape.Fill is { Length: 6 } fill ? $"<a:solidFill><a:srgbClr val=\"{fill}\"/></a:solidFill>" : "<a:noFill/>";
    }

    /// <summary>Un ángulo en [0, 360).</summary>
    private static double Degrees(double angle) => ((angle % 360) + 360) % 360;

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

    /// <summary>
    /// Ajusta las relaciones de una forma, una imagen o un grupo (<paramref name="leaves"/>: sus formas sueltas, en
    /// orden) a la parte donde se escribe: cada imagen apunta a su recurso y, si viene de otra parte, se quitan las
    /// demás relaciones, que allí no existen. El contenido de los cuadros de texto se reescribe aparte.
    /// </summary>
    private static void Rebind(XElement element, ImmutableArray<Shape> leaves, Func<string, BlipLink> relationship, bool home)
    {
        XNamespace r = WordNames.Relationships;
        var outside = element.DescendantsAndSelf().Where(e => !e.Ancestors(W + "txbxContent").Any() && e.Name != W + "txbxContent").ToList();
        if (!home)
        {
            foreach (var attribute in outside.SelectMany(e => e.Attributes()).Where(a => a.Name.Namespace == r).ToList())
            {
                attribute.Remove();
            }
        }

        var parts = outside.Where(e => e.Name == Wps + "wsp" || e.Name == Pic + "pic").ToList();
        for (var i = 0; i < parts.Count && i < leaves.Length; i++)
        {
            if (parts[i].Name == Pic + "pic" && leaves[i].Picture is { Length: > 0 } picture
                && parts[i].Element(Pic + "blipFill")?.Element(A + "blip") is { } blip)
            {
                relationship(picture).Set(blip);
            }
            else if (!home && parts[i].Element(Wps + "spPr")?.Element(A + "blipFill")?.Element(A + "blip") is { } filling)
            {
                if (leaves[i].FillPicture is { Length: > 0 } fill)
                {
                    relationship(fill).Set(filling);
                }
                else
                {
                    filling.Parent!.ReplaceWith(new XElement(A + "noFill"));
                }
            }
        }
    }

    /// <summary>El <c>a:xfrm</c> de las propiedades <paramref name="properties"/> de una forma o grupo; lo crea si falta.</summary>
    private static XElement Transform(XElement element, XName properties, XName? after)
    {
        var props = element.Element(properties);
        if (props is null)
        {
            props = new XElement(properties);
            var previous = (after is null ? null : element.Element(after))
                ?? element.Element(Wps + "cNvSpPr") ?? element.Element(Wps + "cNvCnPr") ?? element.Element(Wpg + "cNvGrpSpPr");
            if (previous is null)
            {
                element.AddFirst(props);
            }
            else
            {
                previous.AddAfterSelf(props);
            }
        }

        var transform = props.Element(A + "xfrm");
        if (transform is null)
        {
            transform = new XElement(A + "xfrm");
            props.AddFirst(transform);
        }

        return transform;
    }

    /// <summary>Pone la caja de <paramref name="shape"/> en (x, y) en su <c>a:xfrm</c>; un grupo conserva su <c>a:chOff</c> y <c>a:chExt</c>.</summary>
    private static void Place(XElement transform, Shape shape, Length x, Length y)
    {
        transform.SetAttributeValue("rot", shape.Rotation == 0 ? null : ((long)Math.Round(shape.Rotation * 60_000)).ToString(CultureInfo.InvariantCulture));
        transform.Elements(A + "off").Remove();
        transform.Elements(A + "ext").Remove();
        transform.AddFirst(
            new XElement(A + "off", new XAttribute("x", x.Emu), new XAttribute("y", y.Emu)),
            new XElement(A + "ext", new XAttribute("cx", shape.Width.Emu), new XAttribute("cy", shape.Height.Emu)));
        if (!shape.Children.IsEmpty && transform.Element(A + "chOff") is null)
        {
            transform.Add(
                new XElement(A + "chOff", new XAttribute("x", 0), new XAttribute("y", 0)),
                new XElement(A + "chExt", new XAttribute("cx", shape.Width.Emu), new XAttribute("cy", shape.Height.Emu)));
        }
    }

    private static Length? Emu(XElement? element, string attribute) =>
        Measures.Integer((string?)element?.Attribute(attribute)) is { } value ? new Length(value) : null;

    private sealed class Reader(
        IReadOnlyDictionary<string, string> theme,
        Func<string, (ImmutableArray<Block> Blocks, DocxSource? Story)> text,
        Func<string, string?, string?> picture)
    {
        private static ShapeSource Source(XElement element, DocxSource? story, ulong text) =>
            new(element.ToString(SaveOptions.DisableFormatting), story, text);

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

            var (blocks, story) = content is null ? ([], null) : text(content.ToString(SaveOptions.DisableFormatting));
            var paths = ShapeGeometries.Custom(properties?.Element(A + "custGeom"), width, height);
            var outline = geometry == ShapeGeometry.Line && paths.IsEmpty;
            var gradient = outline ? null : Gradient(properties?.Element(A + "gradFill"));
            var filling = outline ? null : properties?.Element(A + "blipFill");
            var fillPicture = (string?)filling?.Element(A + "blip")?.Attribute(XName.Get("embed", WordNames.Relationships)) is { } embed ? picture(embed, BlipLink.VectorId(filling?.Element(A + "blip"))) : null;
            var shape = new Shape(width, height, blocks)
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

            return shape with { Source = Source(wsp, story, shape.TextFingerprint) };
        }

        /// <summary>
        /// Un grupo: cada forma, imagen o grupo de dentro se coloca y se escala del sistema de coordenadas del grupo
        /// (<c>a:chOff</c>, <c>a:chExt</c>) a la caja que ocupa el grupo, de <paramref name="width"/> por
        /// <paramref name="height"/>. Lo demás (un gráfico, un lienzo) se conserva sin mostrarse.
        /// </summary>
        public Shape Group(XElement group, Length width, Length height)
        {
            var transform = group.Element(Wpg + "grpSpPr")?.Element(A + "xfrm");
            var childOffset = transform?.Element(A + "chOff");
            var childExtent = transform?.Element(A + "chExt");
            var (ox, oy) = (Emu(childOffset, "x")?.Emu ?? 0, Emu(childOffset, "y")?.Emu ?? 0);
            var sx = Emu(childExtent, "cx") is { Emu: > 0 } ex ? width.Emu / (double)ex.Emu : 1;
            var sy = Emu(childExtent, "cy") is { Emu: > 0 } ey ? height.Emu / (double)ey.Emu : 1;

            var children = ImmutableArray.CreateBuilder<Shape>();
            foreach (var child in group.Elements())
            {
                var properties = child.Name == Wps + "wsp" ? Wps + "spPr"
                    : child.Name == Pic + "pic" ? Pic + "spPr"
                    : child.Name == Wpg + "grpSp" ? Wpg + "grpSpPr"
                    : null;
                if (properties is null)
                {
                    continue;
                }

                var own = child.Element(properties)?.Element(A + "xfrm");
                var off = own?.Element(A + "off");
                var ext = own?.Element(A + "ext");
                var (x, y) = (((Emu(off, "x")?.Emu ?? 0) - ox) * sx, ((Emu(off, "y")?.Emu ?? 0) - oy) * sy);
                var (w, h) = (Round((Emu(ext, "cx")?.Emu ?? 0) * sx), Round((Emu(ext, "cy")?.Emu ?? 0) * sy));
                Shape? part = child.Name == Wps + "wsp" ? Shape(child, w, h)
                    : child.Name == Pic + "pic" ? Picture(child, w, h)
                    : Group(child, w, h) is { Children.IsEmpty: false } nested ? nested : null;
                if (part is not null)
                {
                    children.Add(part with { X = Round(x), Y = Round(y) });
                }
            }

            var shape = new Shape(width, height, []) { Children = children.ToImmutable(), Line = null, Fill = null, Rotation = Turn(transform) };
            return shape with { Source = Source(group, null, shape.TextFingerprint) };
        }

        /// <summary>Una imagen de un grupo, con su recorte.</summary>
        private Shape Picture(XElement pic, Length width, Length height)
        {
            var fill = pic.Element(Pic + "blipFill");
            var embed = (string?)fill?.Element(A + "blip")?.Attribute(XName.Get("embed", "http://schemas.openxmlformats.org/officeDocument/2006/relationships"));
            var crop = fill?.Element(A + "srcRect") is { } rect
                ? new ImageCrop(Fraction(rect, "l"), Fraction(rect, "t"), Fraction(rect, "r"), Fraction(rect, "b"))
                : default;
            return new Shape(width, height, [])
            {
                Picture = (embed is null ? null : picture(embed, BlipLink.VectorId(fill?.Element(A + "blip")))) ?? string.Empty,
                Crop = crop == default ? null : crop,
                Rotation = Turn(pic.Element(Pic + "spPr")?.Element(A + "xfrm")),
                Line = null,
                Fill = null,
                Source = Source(pic, null, 0),
            };

            static double Fraction(XElement rect, string side) => (Measures.Integer((string?)rect.Attribute(side)) ?? 0) / 100_000d;
        }

        /// <summary>Giro de un <c>a:xfrm</c>, en grados.</summary>
        private static double Turn(XElement? transform) => Degrees((Measures.Integer((string?)transform?.Attribute("rot")) ?? 0) / 60_000.0);

        /// <summary>Un <c>a:gradFill</c>: sus colores en orden y su dirección, o del centro hacia fuera (<c>a:path</c>).</summary>
        private ShapeGradient? Gradient(XElement? fill)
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

        private static Length Round(double emu) => new((long)Math.Round(emu));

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
