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

    /// <summary>Los colores del tema de Office de Word, el que usa en un documento sin tema propio.</summary>
    public static ImmutableDictionary<string, string> OfficeTheme { get; } = new Dictionary<string, string>
    {
        ["dk1"] = "000000", ["lt1"] = "FFFFFF", ["dk2"] = "0E2841", ["lt2"] = "E8E8E8",
        ["accent1"] = "156082", ["accent2"] = "E97132", ["accent3"] = "196B24", ["accent4"] = "0F9ED5",
        ["accent5"] = "A02B93", ["accent6"] = "4EA72E", ["hlink"] = "467886", ["folHlink"] = "96607D",
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>Colores y estilos del tema (<c>a:clrScheme</c>): <c>dk1</c>, <c>lt1</c>, <c>accent1</c>... en RGB; sin tema, los de <see cref="OfficeTheme"/>.</summary>
    public static (ImmutableDictionary<string, string> Colors, DrawingStyles Styles) ReadTheme(ZipArchive zip, PackageIndex index)
    {
        if (index.PartOfType("/theme") is not { } part || PackageIndex.Entry(zip, part) is not { } entry)
        {
            return (OfficeTheme, new DrawingStyles(null));
        }

        try
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var theme = XElement.Load(reader);
            return (ThemeColors.Read(theme), new DrawingStyles(theme));
        }
        catch (XmlException)
        {
        }

        return (OfficeTheme, new DrawingStyles(null));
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
    public static (ImmutableArray<Shape> Shapes, ImmutableArray<DiagramNode> Outline) Diagram(byte[] part, IReadOnlyDictionary<string, string> theme, byte[]? data = null, DrawingStyles? styles = null)
    {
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
        ImmutableArray<Shape> shapes = [.. DiagramDrawing.Read(root, theme, styles).Select((shape, index) => shape with
        {
            TextLocked = links[index] is null,
            DiagramItem = items?[index],
            DiagramConnector = items is not null && tree is { } outline && outline.Shapes[index].Connector,
        })];
        return (shapes, items is null || tree is null ? [] : [.. tree.Value.Nodes.Select((node, i) => new DiagramNode(node.Level, i) { Side = node.Side })]);
    }

    /// <summary>Las formas de un SmartArt de la parte <paramref name="index"/> por la relación de sus datos; vacío si no lo hay.</summary>
    public static (ImmutableArray<Shape> Shapes, ImmutableArray<DiagramNode> Outline) Diagram(PackageIndex index, string dataRelationshipId) =>
        index.DiagramParts(dataRelationshipId) is var (data, drawing) ? Diagram(drawing, index.Theme, data, index.Styles) : ([], []);

    public static Shape? Read(
        string xml,
        IReadOnlyDictionary<string, string> theme,
        Func<string, (ImmutableArray<Block> Blocks, DocxSource? Story)> text,
        Func<string, string?, string?> picture,
        DrawingStyles? styles = null)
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
        if (container?.Element(Wp + "extent") is not { } extent || DrawingReader.Emu(extent, "cx") is not { } cx || DrawingReader.Emu(extent, "cy") is not { } cy)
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
        var reader = Reader(theme, text, picture, styles);
        var shape = data switch
        {
            { } wsp when wsp.Name == Wps + "wsp" => reader.Shape(wsp, cx, cy),
            { } group when group.Name == Wpg + "wgp" => reader.Group(group, cx, cy),
            _ => null,
        };
        return shape is null ? null : shape with { Floating = floating };
    }

    /// <summary>
    /// Cambia el curvado del texto de la primera forma de un dibujo: quita su <c>a:prstTxWarp</c> y, si hay curvado,
    /// pone el nuevo al principio de su <c>wps:bodyPr</c>. El resto del dibujo queda igual.
    /// </summary>
    public static string SetWarp(string xml, Shape shape)
    {
        var body = BodyProperties().Match(xml);
        if (!body.Success)
        {
            return xml;
        }

        var element = DrawingWriter.Warp(shape).Replace("<a:prstTxWarp ", $"<a:prstTxWarp xmlns:a=\"{A.NamespaceName}\" ", StringComparison.Ordinal);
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
    /// Reescribe el relleno y el contorno de las formas de un dibujo que los cambiaron desde que se importaron
    /// (<paramref name="leaves"/>: las de <see cref="Shape.Leaves"/>, en su orden). El resto del dibujo queda igual.
    /// </summary>
    public static string Repaint(string xml, Namespaces scope, ImmutableArray<Shape> leaves)
    {
        bool Refilled(int leaf) => leaf < leaves.Length && leaves[leaf] is { Picture: null, Source: ShapeSource source } shape && source.Fill != ShapePaint.FillFingerprint(shape);
        bool Relined(int leaf) => leaf < leaves.Length && leaves[leaf] is { Picture: null, Source: ShapeSource source } shape && source.Line != ShapePaint.LineFingerprint(shape);
        if (!Enumerable.Range(0, leaves.Length).Any(i => Refilled(i) || Relined(i)))
        {
            return xml;
        }

        var lineStarts = Drawings.LineStarts(xml);
        var edits = new List<(int Start, int End, string Text)>();
        using (var reader = XmlReader.Create(new StringReader(xml), Drawings.Settings, scope.Context()))
        {
            var info = (IXmlLineInfo)reader;
            int Here() => Drawings.Index(lineStarts, info) - 1;
            var leaf = -1;
            var story = -1;
            while (reader.Read())
            {
                // Las formas de dentro de un cuadro de texto son de sus párrafos.
                if (story >= 0)
                {
                    story = reader.NodeType == XmlNodeType.EndElement && reader.Depth == story ? -1 : story;
                    continue;
                }

                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (reader.NamespaceURI == W.NamespaceName && reader.LocalName == "txbxContent" && !reader.IsEmptyElement)
                {
                    story = reader.Depth;
                }
                else if ((reader.NamespaceURI == Wps.NamespaceName && reader.LocalName == "wsp") || (reader.NamespaceURI == Pic.NamespaceName && reader.LocalName == "pic"))
                {
                    leaf++;
                }
                else if (reader.NamespaceURI == Wps.NamespaceName && reader.LocalName == "spPr" && (Refilled(leaf) || Relined(leaf)))
                {
                    var (start, name, empty) = (Here(), reader.Name, reader.IsEmptyElement);
                    XElement properties;
                    using (var inner = reader.ReadSubtree())
                    {
                        properties = XElement.Load(inner);
                    }

                    var end = empty ? xml.IndexOf('>', start) + 1 : xml.IndexOf('>', Here()) + 1;
                    if (Refilled(leaf))
                    {
                        properties.Elements().Where(e => e.Name.Namespace == A && e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal)).Remove();
                        Insert(properties, DrawingWriter.Parse(DrawingWriter.Fill(leaves[leaf], _ => throw new InvalidOperationException("Un relleno nuevo no es una imagen.")))[0], "xfrm", "custGeom", "prstGeom");
                    }

                    if (Relined(leaf))
                    {
                        Outline(properties, leaves[leaf]);
                    }

                    edits.Add((start, end, properties.ToString(SaveOptions.DisableFormatting)));
                }
            }
        }

        foreach (var (start, end, text) in Enumerable.Reverse(edits))
        {
            xml = string.Concat(xml.AsSpan(0, start), text, xml.AsSpan(end));
        }

        return xml;
    }

    /// <summary>
    /// Reescribe el recorte y el marco (línea y sombra) de una imagen que los cambió, y el sitio que le hace su renglón. Lo demás
    /// del dibujo queda igual.
    /// </summary>
    public static string Reframe(string xml, Namespaces scope, Image before, Image after)
    {
        var (was, now) = (before.AsShape(), after.AsShape());
        var recropped = before.Crop != after.Crop;
        var relined = ShapePaint.LineFingerprint(was) != ShapePaint.LineFingerprint(now);
        var reshaded = was.Effects?.Shadow is null != now.Effects?.Shadow is null;
        if (!recropped && !relined && !reshaded)
        {
            return xml;
        }

        var lineStarts = Drawings.LineStarts(xml);
        var edits = new List<(int Start, int End, string Text)>();
        using (var reader = XmlReader.Create(new StringReader(xml), Drawings.Settings, scope.Context()))
        {
            var info = (IXmlLineInfo)reader;
            int Here() => Drawings.Index(lineStarts, info) - 1;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (reader.LocalName == "effectExtent" && reader.IsEmptyElement && (relined || reshaded) && after.Floating is null)
                {
                    edits.Add((Here(), xml.IndexOf('>', Here()) + 1, Drawings.EffectExtent(reader.Prefix.Length == 0 ? string.Empty : reader.Prefix + ":", after.Room)));
                }
                else if (reader.NamespaceURI == Pic.NamespaceName && ((reader.LocalName == "blipFill" && recropped) || (reader.LocalName == "spPr" && (relined || reshaded))))
                {
                    var (start, empty) = (Here(), reader.IsEmptyElement);
                    XElement part;
                    using (var inner = reader.ReadSubtree())
                    {
                        part = XElement.Load(inner);
                    }

                    var end = empty ? xml.IndexOf('>', start) + 1 : xml.IndexOf('>', Here()) + 1;
                    if (part.Name.LocalName == "blipFill")
                    {
                        part.Elements(A + "srcRect").Remove();
                        if (DrawingWriter.Parse(Drawings.CropElement(after.Crop)) is [var crop])
                        {
                            Insert(part, crop, "blip");
                        }
                    }
                    else
                    {
                        if (relined)
                        {
                            Outline(part, now);
                        }

                        if (reshaded)
                        {
                            part.Elements().Where(e => e.Name == A + "effectLst" || e.Name == A + "effectDag").Remove();
                            foreach (var effect in DrawingWriter.Parse(DrawingWriter.Effects(now.Effects is { } effects ? effects with { Bevel = null } : null)))
                            {
                                Insert(part, effect, "xfrm", "custGeom", "prstGeom", "noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill", "ln");
                            }
                        }
                    }

                    edits.Add((start, end, part.ToString(SaveOptions.DisableFormatting)));
                }
            }
        }

        foreach (var (start, end, text) in Enumerable.Reverse(edits))
        {
            xml = string.Concat(xml.AsSpan(0, start), text, xml.AsSpan(end));
        }

        return xml;
    }

    /// <summary>El color, el grosor y las rayas de una línea; sus uniones, sus remates y sus puntas se quedan.</summary>
    private static void Outline(XElement properties, Shape shape)
    {
        var line = properties.Element(A + "ln");
        if (line is null)
        {
            line = new XElement(A + "ln");
            Insert(properties, line, "xfrm", "custGeom", "prstGeom", "noFill", "solidFill", "gradFill", "blipFill", "pattFill", "grpFill");
        }

        var wanted = DrawingWriter.Parse(DrawingWriter.Line(shape))[0];
        line.SetAttributeValue("w", (string?)wanted.Attribute("w") ?? (string?)line.Attribute("w"));
        line.Elements().Where(e => e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal)).Remove();
        line.AddFirst(wanted.Elements().First(e => e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal)));
        if (shape.Line is null || (line.Element(A + "custDash") is not null && shape.Dash == LineDash.Solid))
        {
            return;
        }

        // Unas rayas continuas se dicen: si no, mandarían las del estilo del tema.
        line.Elements().Where(e => e.Name.LocalName is "prstDash" or "custDash").Remove();
        Insert(line, wanted.Element(A + "prstDash") ?? new XElement(A + "prstDash", new XAttribute("val", "solid")), "noFill", "solidFill", "gradFill", "pattFill");
    }

    /// <summary>Pone un elemento detrás del último de los que van antes que él.</summary>
    private static void Insert(XElement parent, XElement child, params string[] before)
    {
        if (parent.Elements().LastOrDefault(e => before.Contains(e.Name.LocalName)) is { } previous)
        {
            previous.AddAfterSelf(child);
        }
        else
        {
            parent.AddFirst(child);
        }
    }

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

            return ReplaceText(Repaint(element.ToString(SaveOptions.DisableFormatting), Namespaces.None, leaves), Namespaces.None, texts);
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
        var xml = Repaint(element.ToString(SaveOptions.DisableFormatting), Namespaces.None, [shape]);
        return text is null ? xml : ReplaceText(xml, Namespaces.None, new Dictionary<int, string> { [0] = text });
    }

    /// <summary>
    /// Una forma que no viene de un archivo de Word (pegada desde RTF, por ejemplo): su <c>wps:wsp</c> hecho del modelo,
    /// con su contorno, relleno, línea, flechas, márgenes y alineación del texto, y su cuadro de texto si tiene.
    /// </summary>
    private static string NewShape(Shape shape, Length x, Length y, string? text, Func<string, BlipLink> relationship)
    {
        static string Emu(Length length) => length.Emu.ToString(CultureInfo.InvariantCulture);
        var line = DrawingWriter.IsLine(shape);
        var boxed = !shape.Blocks.IsEmpty || text is not null;
        var xml = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<wps:wsp xmlns:wps=\"{Wps.NamespaceName}\" xmlns:a=\"{A.NamespaceName}\"><wps:cNvSpPr{(boxed && !line ? " txBox=\"1\"" : string.Empty)}/>")
            .Append("<wps:spPr>").Append(DrawingWriter.Properties(shape, x, y, relationship));
        xml.Append("</wps:spPr>");
        if (boxed && !line)
        {
            xml.Append(CultureInfo.InvariantCulture, $"<wps:txbx><w:txbxContent xmlns:w=\"{W.NamespaceName}\"></w:txbxContent></wps:txbx>");
        }

        xml.Append(CultureInfo.InvariantCulture, $"<wps:bodyPr rot=\"0\" vert=\"{DrawingWriter.Direction(shape)}\" wrap=\"square\" lIns=\"{Emu(shape.PaddingLeft)}\" tIns=\"{Emu(shape.PaddingTop)}\" rIns=\"{Emu(shape.PaddingRight)}\" bIns=\"{Emu(shape.PaddingBottom)}\" anchor=\"{DrawingWriter.Anchor(shape.TextAnchor)}\" anchorCtr=\"0\">{DrawingWriter.Warp(shape)}<a:noAutofit/></wps:bodyPr></wps:wsp>");
        var result = xml.ToString();
        return boxed && !line && text is not null ? ReplaceText(result, Namespaces.None, new Dictionary<int, string> { [0] = text }) : result;
    }

    /// <summary>
    /// Ajusta las relaciones de una forma, una imagen o un grupo (<paramref name="leaves"/>: sus formas sueltas, en
    /// orden) a la parte donde se escribe: cada imagen apunta a su recurso y, si viene de otra parte, se quitan las
    /// demás relaciones, que allí no existen. El contenido de los cuadros de texto se reescribe aparte.
    /// </summary>
    private static void Rebind(XElement element, ImmutableArray<Shape> leaves, Func<string, BlipLink> relationship, bool home)
    {
        XNamespace r = OfficeNames.Relationships;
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

    /// <summary>Lee formas de Word: su texto es el del cuadro (<c>w:txbxContent</c>) y guardan su elemento original.</summary>
    private static DrawingReader Reader(
        IReadOnlyDictionary<string, string> theme,
        Func<string, (ImmutableArray<Block> Blocks, DocxSource? Story)> text,
        Func<string, string?, string?> picture,
        DrawingStyles? styles) =>
        new(theme, picture, (element, shape) =>
        {
            var content = element.Element(Wps + "txbx")?.Element(W + "txbxContent");
            var (blocks, story) = content is null ? ([], null) : text(content.ToString(SaveOptions.DisableFormatting));
            var read = shape with { Blocks = blocks };
            return read with { Source = new ShapeSource(element.ToString(SaveOptions.DisableFormatting), story, shape.Picture is null ? read.TextFingerprint : 0, ShapePaint.FillFingerprint(read), ShapePaint.LineFingerprint(read)) };
        }, styles: styles);
}
