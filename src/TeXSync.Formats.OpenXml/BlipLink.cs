using System.Xml.Linq;

namespace TeXSync.Formats.OpenXml;

/// <summary>Las relaciones de un <c>a:blip</c>: la de la imagen y, si es copia de un SVG, la de su dibujo (<c>asvg:svgBlip</c>).</summary>
internal readonly record struct BlipLink(string Id, string? Vector = null)
{
    /// <summary>Identificador con que Word reconoce la extensión del SVG.</summary>
    private const string ExtensionUri = "{96DAC541-7B7A-43D3-8B79-37D633B846F1}";

    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = OfficeNames.Relationships;
    private static readonly XNamespace Svg = "http://schemas.microsoft.com/office/drawing/2016/SVG/main";

    /// <summary>Relación del dibujo en SVG de un <c>a:blip</c>, si lo lleva.</summary>
    public static string? VectorId(XElement? blip) => (string?)blip?.Descendants(Svg + "svgBlip").FirstOrDefault()?.Attribute(R + "embed");

    /// <summary>Un <c>a:blip</c> nuevo con sus propios espacios de nombres.</summary>
    public string ToXml()
    {
        var blip = new XElement(A + "blip", new XAttribute(XNamespace.Xmlns + "a", A.NamespaceName), new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName));
        Set(blip);
        return blip.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Apunta un <c>a:blip</c> a estas relaciones; quita el SVG que tuviera si esta imagen no lo lleva.</summary>
    public void Set(XElement blip)
    {
        blip.SetAttributeValue(R + "embed", Id);
        var drawing = blip.Descendants(Svg + "svgBlip").FirstOrDefault();
        if (drawing is not null && Vector is not null)
        {
            drawing.SetAttributeValue(R + "embed", Vector);
            return;
        }

        if (drawing?.Parent is { } extension)
        {
            var list = extension.Parent;
            extension.Remove();
            if (list is { HasElements: false })
            {
                list.Remove();
            }
        }

        if (Vector is not null)
        {
            var extensions = blip.Element(A + "extLst");
            if (extensions is null)
            {
                blip.Add(extensions = new XElement(A + "extLst"));
            }

            extensions.Add(new XElement(A + "ext", new XAttribute("uri", ExtensionUri),
                new XElement(Svg + "svgBlip", new XAttribute(XNamespace.Xmlns + "asvg", Svg.NamespaceName), new XAttribute(R + "embed", Vector))));
        }
    }
}
