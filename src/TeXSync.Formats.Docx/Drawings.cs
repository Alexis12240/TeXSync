using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Xml;
using DocumentFormat.OpenXml;
using TeXSync.Model;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using Pic = DocumentFormat.OpenXml.Drawing.Pictures;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Imágenes en <c>w:drawing</c>. Se interpretan con las clases tipadas del SDK construidas solo con el fragmento
/// del dibujo; al guardar, se reescriben únicamente los valores de tamaño y posición sobre el texto original.
/// </summary>
internal static class Drawings
{
    private const string WordDrawing = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private const string DrawingMain = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string Picture = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const string MarkupCompatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    /// <summary>Tamaño y colocación de un dibujo (imagen, forma o grupo): lo único que se reescribe al guardar.</summary>
    internal readonly record struct Extent(Length Width, Length Height, FloatingPlacement? Floating)
    {
        /// <summary>Lo que sobresalen el marco y la sombra de una imagen en línea.</summary>
        public WrapMargins Room { get; init; }

        public static Extent Of(Image image) => new(image.Width, image.Height, image.Floating) { Room = image.Floating is null ? image.Room : default };

        public static Extent Of(Shape shape) => new(shape.Width, shape.Height, shape.Floating);
    }

    internal static readonly XmlReaderSettings Settings = new()
    {
        ConformanceLevel = ConformanceLevel.Fragment,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    /// <summary>
    /// Interpreta un <c>w:drawing</c> como imagen. Devuelve <c>null</c> si es otra cosa (gráfico, forma, lienzo,
    /// imagen vinculada...) o usa algo que el modelo no representa: entonces se conserva sin editar.
    /// </summary>
    public static Image? Read(ReadOnlySpan<char> fragment, Namespaces scope, PackageIndex package)
    {
        try
        {
            var drawing = new W.Drawing(scope.Inject(fragment));
            OpenXmlCompositeElement? container = (OpenXmlCompositeElement?)drawing.Inline ?? drawing.Anchor;
            if (container is null || (drawing.Inline is not null && drawing.Anchor is not null))
            {
                return null;
            }

            var extent = container.GetFirstChild<DW.Extent>();
            var data = container.GetFirstChild<A.Graphic>()?.GraphicData;
            if (extent?.Cx?.Value is not { } cx || extent.Cy?.Value is not { } cy || data is null
                || data.ChildElements.Count != 1 || data.FirstChild is not Pic.Picture picture
                || picture.BlipFill?.Blip?.Embed?.Value is not { } embed || package.Picture(embed, VectorId(picture.BlipFill.Blip)) is not { } resource)
            {
                return null;
            }

            FloatingPlacement? floating = null;
            if (drawing.Anchor is { } anchor)
            {
                floating = Placement(anchor);
                if (floating is null)
                {
                    return null;
                }
            }

            var frame = new DrawingReader(package.Theme, package.Picture, (_, shape) => shape, styles: package.Styles)
                .Picture(System.Xml.Linq.XElement.Parse(picture.OuterXml), new Length(cx), new Length(cy));
            return new Image(resource, new Length(cx), new Length(cy), floating, frame.Crop)
            {
                Frame = frame.IsPlainPicture ? null : frame,
                Room = drawing.Inline?.EffectExtent is { } effect
                    ? new WrapMargins(new Length(effect.LeftEdge?.Value ?? 0), new Length(effect.TopEdge?.Value ?? 0), new Length(effect.RightEdge?.Value ?? 0), new Length(effect.BottomEdge?.Value ?? 0))
                    : default,
            };
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Una imagen en línea con varias versiones (<c>mc:AlternateContent</c>, de Word para Mac) como una forma que solo se ve: la
    /// última, que es la que entienden todos. <c>null</c> si es otra cosa.
    /// </summary>
    public static Shape? ReadAlternate(ReadOnlySpan<char> fragment, Namespaces scope, PackageIndex package)
    {
        try
        {
            var drawing = new W.Drawing(scope.Inject(fragment));
            var extent = drawing.Inline?.GetFirstChild<DW.Extent>();
            return extent?.Cx?.Value is { } cx && extent.Cy?.Value is { } cy
                && drawing.Descendants<Pic.Picture>().Count() == 1
                && drawing.Descendants().LastOrDefault(e => e.LocalName == "blip")?.GetAttributes().FirstOrDefault(a => a.LocalName == "embed").Value is { } embed
                && package.Picture(embed, null) is { } resource
                ? new Shape(new Length(cx), new Length(cy), []) { Line = null, Fill = null, Picture = resource }
                : null;
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>El <c>a:graphicData/@uri</c> de un SmartArt.</summary>
    public const string DiagramUri = "http://schemas.openxmlformats.org/drawingml/2006/diagram";

    /// <summary>
    /// El gráfico o el SmartArt de un <c>w:drawing</c> como una forma que se dibuja entera (<see cref="Shape.Chart"/> o
    /// <see cref="Shape.Diagram"/>), con su tamaño y su colocación; <c>null</c> si es otra cosa o sus partes no se pueden leer.
    /// </summary>
    public static Shape? ReadWhole(ReadOnlySpan<char> fragment, Namespaces scope, PackageIndex package)
    {
        try
        {
            var drawing = new W.Drawing(scope.Inject(fragment));
            OpenXmlCompositeElement? container = (OpenXmlCompositeElement?)drawing.Inline ?? drawing.Anchor;
            var extent = container?.GetFirstChild<DW.Extent>();
            var data = container?.GetFirstChild<A.Graphic>()?.GraphicData;
            if (container is null || (drawing.Inline is not null && drawing.Anchor is not null) || extent?.Cx?.Value is not { } cx || extent.Cy?.Value is not { } cy
                || data?.ChildElements.Count != 1)
            {
                return null;
            }

            var attributes = data.FirstChild!.GetAttributes();
            var shape = new Shape(new Length(cx), new Length(cy), []) { Line = null, Fill = null };
            if (data.Uri?.Value == Charts.Uri && attributes.FirstOrDefault(a => a.LocalName == "id").Value is { } id && package.Chart(id) is { } chart)
            {
                shape = shape with { Chart = chart };
            }
            else if (data.Uri?.Value == DiagramUri && attributes.FirstOrDefault(a => a.LocalName == "dm").Value is { } model && Shapes.Diagram(package, model) is { Shapes.IsEmpty: false } parts)
            {
                shape = shape with { Diagram = parts.Shapes, DiagramOutline = parts.Outline };
            }
            else
            {
                return null;
            }

            FloatingPlacement? floating = null;
            if (drawing.Anchor is { } anchor && (floating = Placement(anchor)) is null)
            {
                return null;
            }

            return shape with { Floating = floating };
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static string? VectorId(A.Blip blip) =>
        blip.Descendants().FirstOrDefault(e => e.LocalName == "svgBlip")?.GetAttributes().FirstOrDefault(a => a.LocalName == "embed").Value;

    internal static FloatingPlacement? Placement(DW.Anchor anchor)
    {
        if (anchor.SimplePos?.Value == true || anchor.HorizontalPosition is not { } h || anchor.VerticalPosition is not { } v)
        {
            return null;
        }

        var offsetX = Measures.Integer(h.PositionOffset?.Text) is { } x ? new Length(x) : (Length?)null;
        var offsetY = Measures.Integer(v.PositionOffset?.Text) is { } y ? new Length(y) : (Length?)null;
        var alignX = Align(h.HorizontalAlignment?.Text);
        var alignY = Align(v.VerticalAlignment?.Text);
        if ((offsetX is null && alignX == PositionAlignment.None) || (offsetY is null && alignY == PositionAlignment.None))
        {
            return null;
        }

        TextWrap? wrap = anchor.ChildElements switch
        {
            var c when c.OfType<DW.WrapNone>().Any() => anchor.BehindDoc?.Value == true ? TextWrap.BehindText : TextWrap.InFrontOfText,
            var c when c.OfType<DW.WrapSquare>().Any() => TextWrap.Square,
            var c when c.OfType<DW.WrapTight>().Any() => TextWrap.Tight,
            var c when c.OfType<DW.WrapThrough>().Any() => TextWrap.Through,
            var c when c.OfType<DW.WrapTopBottom>().Any() => TextWrap.TopAndBottom,
            _ => null,
        };

        return wrap is { } mode
            ? new FloatingPlacement(Frame(h.RelativeFrom?.InnerText), offsetX, alignX, Frame(v.RelativeFrom?.InnerText), offsetY, alignY, mode)
            {
                Order = anchor.RelativeHeight?.Value ?? 0,
                Distance = Distance(anchor) is var distance && distance == Usual(mode) ? null : distance,
                Side = (anchor.GetFirstChild<DW.WrapSquare>()?.WrapText ?? anchor.GetFirstChild<DW.WrapTight>()?.WrapText ?? anchor.GetFirstChild<DW.WrapThrough>()?.WrapText)?.InnerText switch
                {
                    "left" => WrapSide.Left,
                    "right" => WrapSide.Right,
                    "largest" => WrapSide.Largest,
                    _ => WrapSide.Both,
                },
                Outline = Outline(anchor.GetFirstChild<DW.WrapTight>()?.WrapPolygon ?? anchor.GetFirstChild<DW.WrapThrough>()?.WrapPolygon),
            }
            : null;
    }

    /// <summary>La distancia al texto de lo que se inserta: 0,125 in a los lados por los que se escribe.</summary>
    private static WrapMargins Usual(TextWrap wrap)
    {
        var side = new Length(wrap is TextWrap.InFrontOfText or TextWrap.BehindText or TextWrap.TopAndBottom ? 0 : 114300);
        return new WrapMargins(side, Length.Zero, side, Length.Zero);
    }

    /// <summary>Distancia al texto (<c>distL</c>...) más lo que sobresalen los efectos (<c>wp:effectExtent</c>): Word aparta el texto las dos.</summary>
    private static WrapMargins Distance(DW.Anchor anchor)
    {
        var effect = anchor.EffectExtent;
        return new WrapMargins(
            new Length((anchor.DistanceFromLeft?.Value ?? 0) + (effect?.LeftEdge?.Value ?? 0)), new Length((anchor.DistanceFromTop?.Value ?? 0) + (effect?.TopEdge?.Value ?? 0)),
            new Length((anchor.DistanceFromRight?.Value ?? 0) + (effect?.RightEdge?.Value ?? 0)), new Length((anchor.DistanceFromBottom?.Value ?? 0) + (effect?.BottomEdge?.Value ?? 0)));
    }

    /// <summary>Contorno del ajuste estrecho (<c>wp:wrapPolygon</c>, en 21600 partes del dibujo); vacío si es un rectángulo.</summary>
    private static ImmutableArray<(double X, double Y)> Outline(DW.WrapPolygon? polygon)
    {
        if (polygon is null)
        {
            return [];
        }

        ImmutableArray<(double X, double Y)> points = [.. polygon.ChildElements.Select(p => p switch
        {
            DW.StartPoint start => (start.X?.Value ?? 0, start.Y?.Value ?? 0),
            DW.LineTo line => (line.X?.Value ?? 0, line.Y?.Value ?? 0),
            _ => (0L, 0L),
        }).Select(p => (p.Item1 / 21600d, p.Item2 / 21600d))];
        return points.All(p => p.X is 0 or 1 && p.Y is 0 or 1) ? [] : points;
    }

    internal static AnchorFrame Frame(string? value) => value switch
    {
        "page" => AnchorFrame.Page,
        "margin" => AnchorFrame.Margin,
        "leftMargin" or "insideMargin" => AnchorFrame.LeftMargin,
        "rightMargin" or "outsideMargin" => AnchorFrame.RightMargin,
        "topMargin" => AnchorFrame.TopMargin,
        "bottomMargin" => AnchorFrame.BottomMargin,
        "column" => AnchorFrame.Column,
        "paragraph" => AnchorFrame.Paragraph,
        "line" => AnchorFrame.Line,
        "character" => AnchorFrame.Character,
        _ => AnchorFrame.Other,
    };

    internal static PositionAlignment Align(string? value) => value?.Trim() switch
    {
        "left" or "top" => PositionAlignment.Start,
        "center" => PositionAlignment.Center,
        "right" or "bottom" => PositionAlignment.End,
        "inside" => PositionAlignment.Inside,
        "outside" => PositionAlignment.Outside,
        _ => PositionAlignment.None,
    };

    private static string AlignValue(PositionAlignment align, bool horizontal) => align switch
    {
        PositionAlignment.Start => horizontal ? "left" : "top",
        PositionAlignment.End => horizontal ? "right" : "bottom",
        PositionAlignment.Center => "center",
        PositionAlignment.Inside => "inside",
        PositionAlignment.Outside => "outside",
        _ => throw new NotSupportedException("Una imagen flotante necesita desplazamiento o alineación en cada eje."),
    };

    /// <summary>
    /// Reescribe tamaño, posición y orden de un dibujo (imagen, forma o grupo) sobre su texto original
    /// (<c>w:drawing</c> o <c>mc:AlternateContent</c>). Solo cambian los números de <c>wp:extent</c>, el
    /// <c>a:xfrm/a:ext</c> del objeto de primer nivel, <c>wp:posOffset</c>/<c>wp:align</c> y <c>relativeHeight</c>;
    /// el resto del texto queda idéntico. La alternativa VML de una forma (<c>mc:Fallback</c>, para Word 2007)
    /// se quita: repetiría la forma sin los cambios (quien escribe la forma la rehace con ellos). Si cambia el ajuste del
    /// texto, los marcos o si pasa a flotar o a ir en línea, se rehace el contenedor (<see cref="Rewrap"/>).
    /// </summary>
    public static string Patch(string fragment, Namespaces scope, Extent before, Extent after)
    {
        if (before.Floating is null != after.Floating is null
            || (before.Floating is { } b && after.Floating is { } a
                && (b.HorizontalFrame != a.HorizontalFrame || b.VerticalFrame != a.VerticalFrame || b.Wrap != a.Wrap
                    // Una posición en porcentaje (wp14) manda sobre la que se escribiría a su lado.
                    || ((b.OffsetX != a.OffsetX || b.OffsetY != a.OffsetY || b.AlignX != a.AlignX || b.AlignY != a.AlignY) && fragment.Contains("pctPos", StringComparison.Ordinal)))))
        {
            return Rewrap(fragment, scope, before, after);
        }

        var edits = new List<(int Start, int End, string Text)>();
        var lineStarts = LineStarts(fragment);
        using var reader = XmlReader.Create(new StringReader(fragment), Settings, scope.Context());
        var info = (IXmlLineInfo)reader;
        var path = new List<(string Ns, string Name)>();
        var sizeChanged = before.Width != after.Width || before.Height != after.Height;
        int? fallback = null;
        int? removedFrom = null;

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement)
            {
                path.RemoveAt(path.Count - 1);
                if (reader.Depth == fallback)
                {
                    if (removedFrom is { } from)
                    {
                        edits.Add((from, fragment.IndexOf('>', Index(lineStarts, info)) + 1, string.Empty));
                    }

                    (fallback, removedFrom) = (null, null);
                }

                continue;
            }

            if (reader.NodeType != XmlNodeType.Element || fallback is not null)
            {
                if (fallback is not null && reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement)
                {
                    path.Add((reader.NamespaceURI, reader.LocalName));
                }

                continue;
            }

            if (reader.NamespaceURI == MarkupCompatibility && reader.LocalName == "Fallback")
            {
                // La de dentro del contenedor no es la copia de la forma, sino de su posición o su tamaño: se queda.
                var at = Index(lineStarts, info) - 1;
                var isCopy = !path.Exists(p => p is (WordDrawing, "anchor" or "inline"));
                if (isCopy && reader.IsEmptyElement)
                {
                    edits.Add((at, fragment.IndexOf('>', at) + 1, string.Empty));
                }

                if (!reader.IsEmptyElement)
                {
                    (fallback, removedFrom) = (reader.Depth, isCopy ? at : null);
                    path.Add((reader.NamespaceURI, reader.LocalName));
                }

                continue;
            }

            var parent = path.Count > 0 ? path[^1] : default;
            var grandParent = path.Count > 1 ? path[^2] : default;
            var start = Index(lineStarts, info) - 1; // '<' que precede al nombre.
            var ns = reader.NamespaceURI;
            var name = reader.LocalName;

            if (sizeChanged && ((ns == WordDrawing && name == "extent" && parent.Ns == WordDrawing)
                || (ns == DrawingMain && name == "ext" && parent is (DrawingMain, "xfrm") && grandParent.Name is "spPr" or "grpSpPr"
                    && path.Count > 3 && path[^4] is (DrawingMain, "graphicData"))))
            {
                AttributeEdit(reader, fragment, lineStarts, info, "cx", after.Width.Emu, edits);
                AttributeEdit(reader, fragment, lineStarts, info, "cy", after.Height.Emu, edits);
            }
            else if (ns == WordDrawing && name == "anchor" && before.Floating is { } was && after.Floating is { } will && was.Order != will.Order)
            {
                AttributeEdit(reader, fragment, lineStarts, info, "relativeHeight", will.Order, edits);
            }
            else if (ns == WordDrawing && name is "posOffset" or "align" && parent is (WordDrawing, "positionH" or "positionV")
                && before.Floating is { } old && after.Floating is { } now)
            {
                var horizontal = parent.Name == "positionH";
                var (oldOffset, oldAlign) = horizontal ? (old.OffsetX, old.AlignX) : (old.OffsetY, old.AlignY);
                var (newOffset, newAlign) = horizontal ? (now.OffsetX, now.AlignX) : (now.OffsetY, now.AlignY);
                if (oldOffset != newOffset || (newOffset is null && oldAlign != newAlign))
                {
                    var end = ElementEnd(fragment, start);
                    var prefix = reader.Prefix.Length == 0 ? string.Empty : reader.Prefix + ":";
                    var replacement = newOffset is { } offset
                        ? $"<{prefix}posOffset>{offset.Emu.ToString(CultureInfo.InvariantCulture)}</{prefix}posOffset>"
                        : $"<{prefix}align>{AlignValue(newAlign, horizontal)}</{prefix}align>";
                    edits.Add((start, end, replacement));
                }
            }

            if (!reader.IsEmptyElement)
            {
                path.Add((ns, name));
            }
        }

        edits.Sort((x, y) => x.Start.CompareTo(y.Start));
        var result = new StringBuilder(fragment.Length + 16);
        var position = 0;
        foreach (var (start, end, text) in edits)
        {
            result.Append(fragment, position, start - position).Append(text);
            position = end;
        }

        return result.Append(fragment, position, fragment.Length - position).ToString();
    }

    /// <summary>
    /// Contenido de un <c>w:drawing</c> nuevo para una imagen insertada: <c>wp:inline</c> o, si flota,
    /// <c>wp:anchor</c> con su posición y ajuste. Declara sus propios espacios de nombres.
    /// </summary>
    public static string Create(Image image, BlipLink link, long id, string name)
    {
        var namespaces = $"xmlns:wp=\"{WordDrawing}\" xmlns:a=\"{DrawingMain}\" xmlns:pic=\"{Picture}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        var common =
            $"<wp:docPr id=\"{id}\" name=\"Imagen {id}\"/>" +
            "<wp:cNvGraphicFramePr><a:graphicFrameLocks noChangeAspect=\"1\"/></wp:cNvGraphicFramePr>" +
            $"<a:graphic><a:graphicData uri=\"{Picture}\">{PictureElement(name, link, image.Crop, default, default, image.Width, image.Height, frame: image.Frame)}</a:graphicData></a:graphic>";

        return Container(Extent.Of(image), "wp:", " " + namespaces, common, 251659264 + id);
    }

    /// <summary>Espacio de nombres de <c>pic:pic</c>, el <c>a:graphicData/@uri</c> de una imagen.</summary>
    public const string PictureNamespace = Picture;

    /// <summary>
    /// <c>pic:pic</c> de una imagen en (<paramref name="x"/>, <paramref name="y"/>) con su recorte (<c>a:srcRect</c>).
    /// Declara sus propios espacios de nombres.
    /// </summary>
    public static string PictureElement(string name, BlipLink link, ImageCrop? crop, Length x, Length y, Length width, Length height, double rotation = 0, Shape? frame = null)
    {
        var turn = rotation == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $" rot=\"{(long)Math.Round(rotation * 60_000)}\"");
        static string Emu(Length length) => length.Emu.ToString(CultureInfo.InvariantCulture);
        var source = CropElement(crop);
        return
            $"<pic:pic xmlns:pic=\"{Picture}\" xmlns:a=\"{DrawingMain}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            $"<pic:nvPicPr><pic:cNvPr id=\"0\" name=\"{Escape.Attribute(name)}\"/><pic:cNvPicPr/></pic:nvPicPr>" +
            $"<pic:blipFill>{DrawingWriter.Blip(link, frame?.PictureLook)}{source}<a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
            (frame is not null ? $"<pic:spPr>{DrawingWriter.Properties(frame with { Width = width, Height = height }, x, y, _ => link)}</pic:spPr>" :
            $"<pic:spPr><a:xfrm{turn}><a:off x=\"{Emu(x)}\" y=\"{Emu(y)}\"/><a:ext cx=\"{Emu(width)}\" cy=\"{Emu(height)}\"/></a:xfrm><a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr>") +
            "</pic:pic>";
    }

    /// <summary>El recorte de una imagen (<c>a:srcRect</c>), en cienmilésimas; vacío si se ve entera.</summary>
    public static string CropElement(ImageCrop? crop)
    {
        static long Part(double fraction) => (long)Math.Round(fraction * 100_000);
        return crop is { } c ? string.Create(CultureInfo.InvariantCulture, $"<a:srcRect l=\"{Part(c.Left)}\" t=\"{Part(c.Top)}\" r=\"{Part(c.Right)}\" b=\"{Part(c.Bottom)}\"/>") : string.Empty;
    }

    /// <summary>
    /// Contenido de un <c>w:drawing</c> nuevo para una forma o un grupo (al agrupar o desagrupar):
    /// <c>wp:inline</c> o <c>wp:anchor</c> con <paramref name="graphic"/> dentro de su <c>a:graphicData</c>.
    /// </summary>
    public static string CreateShape(Extent extent, string uri, string graphic, long id, string name)
    {
        var inner =
            $"<wp:docPr id=\"{id}\" name=\"{Escape.Attribute(name)}\"/><wp:cNvGraphicFramePr/>" +
            $"<a:graphic xmlns:a=\"{DrawingMain}\"><a:graphicData uri=\"{uri}\">{graphic}</a:graphicData></a:graphic>";
        return Container(extent, "wp:", $" xmlns:wp=\"{WordDrawing}\"", inner, 251659264 + id);
    }

    /// <summary>
    /// Rehace el contenedor de un dibujo que cambia de ajuste o pasa a flotar o a ir en línea: <c>wp:inline</c>
    /// o <c>wp:anchor</c> nuevo, con la identificación (<c>wp:docPr</c>), los bloqueos y el gráfico originales
    /// (recorte, efectos, texto alternativo, forma) dentro. Lo que rodea al contenedor queda igual.
    /// </summary>
    private static string Rewrap(string fragment, Namespaces scope, Extent before, Extent after)
    {
        var sized = Patch(fragment, scope, before with { Floating = null }, after with { Floating = null });
        var lineStarts = LineStarts(sized);
        string? prefix = null;
        int depth = 0, start = 0, end = 0;
        var inner = new StringBuilder();
        using (var reader = XmlReader.Create(new StringReader(sized), Settings, scope.Context()))
        {
            var info = (IXmlLineInfo)reader;
            reader.Read();
            while (!reader.EOF)
            {
                if (prefix is not null && reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth)
                {
                    end = sized.IndexOf('>', Index(lineStarts, info)) + 1;
                    break;
                }

                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }

                switch ((reader.NamespaceURI, reader.LocalName))
                {
                    case (WordDrawing, "inline" or "anchor") when prefix is null:
                        (prefix, depth, start) = (reader.Prefix, reader.Depth, Index(lineStarts, info) - 1);
                        reader.Read();
                        break;
                    case (WordDrawing, "docPr" or "cNvGraphicFramePr") or (DrawingMain, "graphic") when prefix is not null:
                        inner.Append(reader.ReadOuterXml());
                        break;
                    default:
                        if (prefix is null)
                        {
                            reader.Read();
                        }
                        else
                        {
                            reader.Skip();
                        }

                        break;
                }
            }
        }

        if (prefix is null || end == 0)
        {
            throw new InvalidOperationException("El dibujo no tiene contenedor wp:inline ni wp:anchor.");
        }

        var order = after.Floating?.Order is > 0 and var o ? o : before.Floating?.Order ?? 251659264;
        // El prefijo puede estar declarado en el propio contenedor que se sustituye: se vuelve a declarar.
        var declaration = prefix.Length == 0 ? $" xmlns=\"{WordDrawing}\"" : $" xmlns:{prefix}=\"{WordDrawing}\"";
        var container = Container(after, prefix.Length == 0 ? string.Empty : prefix + ":", declaration, inner.ToString(), order);
        return string.Concat(sized.AsSpan(0, start), container, sized.AsSpan(end));
    }

    /// <summary>
    /// <c>wp:inline</c> o, si el dibujo flota, <c>wp:anchor</c> con su posición, ajuste y orden, alrededor de
    /// <paramref name="inner"/> (<c>wp:docPr</c>, <c>wp:cNvGraphicFramePr</c> y <c>a:graphic</c>).
    /// </summary>
    /// <param name="p">Prefijo de los elementos de dibujo de Word, con los dos puntos.</param>
    /// <param name="namespaces">Declaraciones de espacios de nombres para el contenedor, si hacen falta.</param>
    private static string Container(Extent image, string p, string namespaces, string inner, long order)
    {
        var (cx, cy) = (image.Width.Emu.ToString(CultureInfo.InvariantCulture), image.Height.Emu.ToString(CultureInfo.InvariantCulture));
        if (image.Floating is not { } f)
        {
            return $"<{p}inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\"{namespaces}><{p}extent cx=\"{cx}\" cy=\"{cy}\"/>" +
                EffectExtent(p, image.Room) + $"{inner}</{p}inline>";
        }

        string Position(string axis, string frame, Length? offset, PositionAlignment align, bool horizontal) =>
            $"<{p}position{axis} relativeFrom=\"{frame}\">" +
            (offset is { } o ? $"<{p}posOffset>{o.Emu.ToString(CultureInfo.InvariantCulture)}</{p}posOffset>" : $"<{p}align>{AlignValue(align, horizontal)}</{p}align>") +
            $"</{p}position{axis}>";

        var polygon = $"<{p}wrapPolygon edited=\"0\"><{p}start x=\"0\" y=\"0\"/><{p}lineTo x=\"0\" y=\"21600\"/>" +
            $"<{p}lineTo x=\"21600\" y=\"21600\"/><{p}lineTo x=\"21600\" y=\"0\"/><{p}lineTo x=\"0\" y=\"0\"/></{p}wrapPolygon>";
        var wrap = f.Wrap switch
        {
            TextWrap.Square => $"<{p}wrapSquare wrapText=\"bothSides\"/>",
            TextWrap.Tight => $"<{p}wrapTight wrapText=\"bothSides\">{polygon}</{p}wrapTight>",
            TextWrap.Through => $"<{p}wrapThrough wrapText=\"bothSides\">{polygon}</{p}wrapThrough>",
            TextWrap.TopAndBottom => $"<{p}wrapTopAndBottom/>",
            _ => $"<{p}wrapNone/>",
        };
        var horizontalFrame = f.HorizontalFrame switch
        {
            AnchorFrame.Page => "page",
            AnchorFrame.Margin => "margin",
            AnchorFrame.Character => "character",
            AnchorFrame.LeftMargin => "leftMargin",
            AnchorFrame.RightMargin => "rightMargin",
            _ => "column",
        };
        var verticalFrame = f.VerticalFrame switch
        {
            AnchorFrame.Page => "page",
            AnchorFrame.Margin => "margin",
            AnchorFrame.Line => "line",
            AnchorFrame.TopMargin => "topMargin",
            AnchorFrame.BottomMargin => "bottomMargin",
            _ => "paragraph",
        };
        var behind = f.Wrap == TextWrap.BehindText ? "1" : "0";
        var d = f.Distance ?? Usual(f.Wrap);
        static string Emu(Length distance) => Math.Max(distance.Emu, 0).ToString(CultureInfo.InvariantCulture);
        var height = (f.Order > 0 ? f.Order : order).ToString(CultureInfo.InvariantCulture);
        return $"<{p}anchor distT=\"{Emu(d.Top)}\" distB=\"{Emu(d.Bottom)}\" distL=\"{Emu(d.Left)}\" distR=\"{Emu(d.Right)}\" simplePos=\"0\" relativeHeight=\"{height}\" " +
            $"behindDoc=\"{behind}\" locked=\"0\" layoutInCell=\"1\" allowOverlap=\"1\"{namespaces}><{p}simplePos x=\"0\" y=\"0\"/>" +
            Position("H", horizontalFrame, f.OffsetX, f.AlignX, horizontal: true) +
            Position("V", verticalFrame, f.OffsetY, f.AlignY, horizontal: false) +
            $"<{p}extent cx=\"{cx}\" cy=\"{cy}\"/><{p}effectExtent l=\"0\" t=\"0\" r=\"0\" b=\"0\"/>{wrap}{inner}</{p}anchor>";
    }

    /// <summary><c>wp:effectExtent</c>: lo que un dibujo sobresale de su caja por cada lado.</summary>
    public static string EffectExtent(string p, WrapMargins room) =>
        string.Create(CultureInfo.InvariantCulture, $"<{p}effectExtent l=\"{room.Left.Emu}\" t=\"{room.Top.Emu}\" r=\"{room.Right.Emu}\" b=\"{room.Bottom.Emu}\"/>");

    private static void AttributeEdit(XmlReader reader, string fragment, int[] lineStarts, IXmlLineInfo info, string name, long value, List<(int, int, string)> edits)
    {
        if (!reader.MoveToAttribute(name))
        {
            return;
        }

        var nameStart = Index(lineStarts, info);
        var quote = fragment.IndexOfAny(['"', '\''], nameStart);
        var valueEnd = fragment.IndexOf(fragment[quote], quote + 1);
        edits.Add((quote + 1, valueEnd, value.ToString(CultureInfo.InvariantCulture)));
        reader.MoveToElement();
    }

    /// <summary>Final (exclusivo) de un elemento sin hijos anidados del mismo nombre que empieza en <paramref name="start"/>.</summary>
    private static int ElementEnd(string fragment, int start)
    {
        var tagEnd = fragment.IndexOf('>', start);
        if (fragment[tagEnd - 1] == '/')
        {
            return tagEnd + 1;
        }

        var close = fragment.IndexOf("</", tagEnd, StringComparison.Ordinal);
        return fragment.IndexOf('>', close) + 1;
    }

    internal static int Index(int[] lineStarts, IXmlLineInfo info) => lineStarts[info.LineNumber - 1] + info.LinePosition - 1;

    internal static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                starts.Add(i + 1);
            }
            else if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        return [.. starts];
    }
}
