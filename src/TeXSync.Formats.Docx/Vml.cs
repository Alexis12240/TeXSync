using System.Globalization;
using System.Text;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Copia VML de una forma (<c>w:pict</c> dentro del <c>mc:Fallback</c>), la que leen Word 2007 y los lectores que
/// no conocen <c>wps</c> ni <c>wpg</c>. Sale de la forma del modelo (contorno, colores, posición, ajuste) y de su
/// dibujo final en DrawingML, del que copia el texto de los cuadros y las imágenes de los grupos.
/// </summary>
internal static class Vml
{
    private const string Main = WordNames.Main;
    private const string V = "urn:schemas-microsoft-com:vml";
    private const string O = "urn:schemas-microsoft-com:office:office";
    private const string W10 = "urn:schemas-microsoft-com:office:word";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private static readonly XNamespace Wps = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape";
    private static readonly XNamespace Wpg = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup";
    private static readonly XNamespace Pic = Drawings.PictureNamespace;
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace W = Main;

    /// <summary>
    /// <c>w:pict</c> de <paramref name="shape"/>, cuyo dibujo DrawingML es <paramref name="graphic"/> (el
    /// <c>wps:wsp</c>, <c>wpg:wgp</c> o <c>pic:pic</c> de su <c>a:graphicData</c>). Declara sus espacios de nombres.
    /// </summary>
    public static string Pict(Shape shape, XElement graphic)
    {
        var style = new StringBuilder();
        var wrap = string.Empty;
        if (shape.Floating is { } floating)
        {
            style.Append("position:absolute;")
                .Append(CultureInfo.InvariantCulture, $"margin-left:{Points(floating.OffsetX ?? default)};margin-top:{Points(floating.OffsetY ?? default)};")
                .Append(CultureInfo.InvariantCulture, $"width:{Points(shape.Width)};height:{Points(shape.Height)};")
                .Append(CultureInfo.InvariantCulture, $"z-index:{(floating.Wrap == TextWrap.BehindText ? -floating.Order : floating.Order)};");
            if (floating.OffsetX is null)
            {
                style.Append(CultureInfo.InvariantCulture, $"mso-position-horizontal:{Align(floating.AlignX, horizontal: true)};");
            }

            style.Append(CultureInfo.InvariantCulture, $"mso-position-horizontal-relative:{Frame(floating.HorizontalFrame, horizontal: true)};");
            if (floating.OffsetY is null)
            {
                style.Append(CultureInfo.InvariantCulture, $"mso-position-vertical:{Align(floating.AlignY, horizontal: false)};");
            }

            style.Append(CultureInfo.InvariantCulture, $"mso-position-vertical-relative:{Frame(floating.VerticalFrame, horizontal: false)};");
            wrap = floating.Wrap switch
            {
                TextWrap.Square => "<w10:wrap type=\"square\"/>",
                TextWrap.Tight => "<w10:wrap type=\"tight\"/>",
                TextWrap.Through => "<w10:wrap type=\"through\"/>",
                TextWrap.TopAndBottom => "<w10:wrap type=\"topAndBottom\"/>",
                _ => string.Empty,
            };
        }
        else
        {
            style.Append(CultureInfo.InvariantCulture, $"width:{Points(shape.Width)};height:{Points(shape.Height)};");
        }

        style.Append(Flip(shape));
        var xml = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"<w:pict xmlns:w=\"{Main}\" xmlns:v=\"{V}\" xmlns:o=\"{O}\" xmlns:w10=\"{W10}\" xmlns:r=\"{R}\">");
        Element(xml, shape, graphic, style.ToString(), wrap);
        return xml.Append("</w:pict>").ToString();
    }

    /// <summary>Una forma, imagen o grupo con su <paramref name="style"/> de posición y tamaño.</summary>
    private static void Element(StringBuilder xml, Shape shape, XElement graphic, string style, string extra)
    {
        if (!shape.Children.IsEmpty)
        {
            // Las formas del grupo se colocan en su sistema de coordenadas, aquí en EMU.
            xml.Append(CultureInfo.InvariantCulture, $"<v:group style=\"{style}\" coordorigin=\"0,0\" coordsize=\"{Math.Max(shape.Width.Emu, 1)},{Math.Max(shape.Height.Emu, 1)}\">");
            foreach (var (child, element) in shape.Children.Zip(Parts(graphic)))
            {
                var position = $"position:absolute;left:{child.X.Emu};top:{child.Y.Emu};width:{child.Width.Emu};height:{child.Height.Emu};{Flip(child)}";
                Element(xml, child, element, position, string.Empty);
            }

            xml.Append(extra).Append("</v:group>");
            return;
        }

        if (shape.Picture is not null)
        {
            var embed = (string?)graphic.Element(Pic + "blipFill")?.Element(A + "blip")?.Attribute(XName.Get("embed", R));
            xml.Append(CultureInfo.InvariantCulture, $"<v:shape style=\"{style}\" stroked=\"f\" filled=\"f\">");
            if (embed is not null)
            {
                xml.Append(CultureInfo.InvariantCulture, $"<v:imagedata r:id=\"{Escape.Attribute(embed)}\" o:title=\"\"/>");
            }

            xml.Append(extra).Append("</v:shape>");
            return;
        }

        var (tag, geometry) = shape.Outline() is { IsEmpty: false } outline ? ("v:shape", $" coordsize=\"21600,21600\" path=\"{Path(outline)}\"") : shape.Geometry switch
        {
            ShapeGeometry.Rectangle => ("v:rect", string.Empty),
            ShapeGeometry.RoundedRectangle => ("v:roundrect", " arcsize=\"10923f\""),
            ShapeGeometry.Ellipse => ("v:oval", string.Empty),
            _ => ("v:shape", $" coordsize=\"21600,21600\" path=\"{Path(shape.Geometry)}\""),
        };
        var anchor = shape.TextAnchor switch
        {
            ShapeTextAnchor.Center => "v-text-anchor:middle;",
            ShapeTextAnchor.Bottom => "v-text-anchor:bottom;",
            _ => string.Empty,
        };
        xml.Append(CultureInfo.InvariantCulture, $"<{tag} style=\"{style}{anchor}\"{geometry}")
            .Append(shape.Fill is { } fill && (shape.Geometry != ShapeGeometry.Line || !shape.Paths.IsEmpty) ? $" fillcolor=\"#{fill}\"" : " filled=\"f\"")
            .Append(shape.Line is { } line
                ? string.Create(CultureInfo.InvariantCulture, $" strokecolor=\"#{line}\" strokeweight=\"{shape.LineWidth:0.##}pt\"")
                : " stroked=\"f\"")
            .Append('>');
        if (shape.HeadArrow || shape.TailArrow)
        {
            xml.Append("<v:stroke")
                .Append(shape.HeadArrow ? " startarrow=\"block\"" : string.Empty)
                .Append(shape.TailArrow ? " endarrow=\"block\"" : string.Empty)
                .Append("/>");
        }

        if (graphic.Element(Wps + "txbx")?.Element(W + "txbxContent") is { } original)
        {
            // Los efectos de texto de Word 2010 (w14) no van en la copia para Word 2007, como hace Word.
            var content = new XElement(original);
            foreach (var declared in original.Ancestors().SelectMany(e => e.Attributes()).Where(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns"))
            {
                // Con los prefijos del documento: sin ellos se escribiría con otros inventados (p4, p5...).
                if (content.Attribute(declared.Name) is null && content.DescendantsAndSelf().Any(e => e.Name.NamespaceName == declared.Value || e.Attributes().Any(a => a.Name.NamespaceName == declared.Value)))
                {
                    content.Add(new XAttribute(declared));
                }
            }

            content.Descendants().Where(e => e.Name.NamespaceName == CommentThreads.W14).Remove();
            xml.Append(CultureInfo.InvariantCulture,
                    $"<v:textbox inset=\"{Points(shape.PaddingLeft)},{Points(shape.PaddingTop)},{Points(shape.PaddingRight)},{Points(shape.PaddingBottom)}\">")
                .Append(content.ToString(SaveOptions.DisableFormatting))
                .Append("</v:textbox>");
        }

        xml.Append(extra).Append(CultureInfo.InvariantCulture, $"</{tag}>");
    }

    /// <summary>
    /// Elementos de un grupo DrawingML que son formas del modelo, en su orden: los mismos que lee
    /// <see cref="Shapes"/> (formas, imágenes y grupos que no están vacíos).
    /// </summary>
    private static IEnumerable<XElement> Parts(XElement group) =>
        group.Elements().Where(e => e.Name == Wps + "wsp" || e.Name == Pic + "pic" || (e.Name == Wpg + "grpSp" && Parts(e).Any()));

    /// <summary>Volteos y giro.</summary>
    private static string Flip(Shape shape) => (shape.FlipHorizontal, shape.FlipVertical) switch
    {
        (true, true) => "flip:x y;",
        (true, false) => "flip:x;",
        (false, true) => "flip:y;",
        _ => string.Empty,
    } + (shape.Rotation == 0 ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"rotation:{shape.Rotation:0.####};"));

    /// <summary>Contorno libre en el sistema de coordenadas de 21600 × 21600 de VML.</summary>
    private static string Path(IEnumerable<ShapePath> paths)
    {
        var path = new StringBuilder();
        static string At(double x, double y) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(x * 21600)},{Math.Round(y * 21600)}");
        foreach (var part in paths)
        {
            foreach (var step in part.Steps)
            {
                path.Append(step.Command switch
                {
                    PathCommand.Move => "m" + At(step.X, step.Y),
                    PathCommand.Line => "l" + At(step.X, step.Y),
                    PathCommand.Curve => $"c{At(step.X1, step.Y1)},{At(step.X2, step.Y2)},{At(step.X, step.Y)}",
                    _ => "x",
                });
            }

            path.Append(part.Filled ? string.Empty : "nf").Append(part.Stroked ? string.Empty : "ns").Append('e');
        }

        return path.ToString();
    }

    /// <summary>Contorno en el sistema de coordenadas de 21600 × 21600 de VML.</summary>
    private static string Path(ShapeGeometry geometry) => geometry switch
    {
        ShapeGeometry.Triangle => "m10800,l21600,21600,,21600xe",
        ShapeGeometry.RightTriangle => "m,l,21600r21600,xe",
        ShapeGeometry.Diamond => "m10800,l21600,10800,10800,21600,,10800xe",
        ShapeGeometry.RightArrow => "m,5400l10800,5400,10800,,21600,10800,10800,21600,10800,16200,,16200xe",
        ShapeGeometry.LeftArrow => "m21600,5400l10800,5400,10800,,,10800,10800,21600,10800,16200,21600,16200xe",
        ShapeGeometry.UpArrow => "m5400,21600l5400,10800,,10800,10800,,21600,10800,16200,10800,16200,21600xe",
        ShapeGeometry.DownArrow => "m5400,l5400,10800,,10800,10800,21600,21600,10800,16200,10800,16200,xe",
        ShapeGeometry.Line => "m,l21600,21600e",
        _ => "m,l21600,,21600,21600,,21600xe",
    };

    private static string Frame(AnchorFrame frame, bool horizontal) => frame switch
    {
        AnchorFrame.Page => "page",
        AnchorFrame.Margin => "margin",
        AnchorFrame.Column or AnchorFrame.Paragraph => "text",
        AnchorFrame.Character => "char",
        AnchorFrame.Line => "line",
        _ => horizontal ? "margin" : "text",
    };

    private static string Align(PositionAlignment alignment, bool horizontal) => alignment switch
    {
        PositionAlignment.Center => "center",
        PositionAlignment.End => horizontal ? "right" : "bottom",
        PositionAlignment.Inside => "inside",
        PositionAlignment.Outside => "outside",
        _ => horizontal ? "left" : "top",
    };

    private static string Points(Length length) => string.Create(CultureInfo.InvariantCulture, $"{length.Points:0.##}pt");
}
