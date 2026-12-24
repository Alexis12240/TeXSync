using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Cómo se ve lo que Word guarda en VML y aquí se conserva sin editar: la imagen de un objeto incrustado
/// (<c>w:object</c>) y la línea horizontal (<c>o:hr</c>). Solo lo que va en línea con el texto.
/// </summary>
internal static class VmlReader
{
    private static readonly XNamespace V = "urn:schemas-microsoft-com:vml";
    private static readonly XNamespace O = "urn:schemas-microsoft-com:office:office";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>La forma que se dibuja, de ancho cero si ocupa todo el del texto; <c>null</c> si es otra cosa.</summary>
    public static Shape? Read(string xml, PackageIndex package)
    {
        try
        {
            var root = XElement.Parse(xml);
            var shape = root.Descendants().FirstOrDefault(e => e.Name.Namespace == V && e.Attribute("style") is not null);
            if (shape is null || Style((string)shape.Attribute("style")!) is not { } style || style.GetValueOrDefault("position") == "absolute" || Size(style, "height") is not { } height)
            {
                return null;
            }

            if ((string?)shape.Attribute(O + "hr") is "t" or "true")
            {
                var color = (string?)shape.Attribute("fillcolor") ?? "#a0a0a0";
                return new Shape(Length.Zero, height, []) { Line = null, Fill = color.Length >= 7 && color[0] == '#' ? color[1..7].ToUpperInvariant() : "A0A0A0" };
            }

            return Size(style, "width") is { } width && (string?)shape.Element(V + "imagedata")?.Attribute(R + "id") is { } id && package.Picture(id, null) is { } picture
                ? new Shape(width, height, []) { Line = null, Fill = null, Picture = picture }
                : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static Dictionary<string, string> Style(string css) => css.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(p => p.Split(':', 2, StringSplitOptions.TrimEntries)).Where(p => p.Length == 2).DistinctBy(p => p[0]).ToDictionary(p => p[0], p => p[1], StringComparer.OrdinalIgnoreCase);

    private static Length? Size(Dictionary<string, string> style, string name)
    {
        var text = style.GetValueOrDefault(name) ?? string.Empty;
        var digits = text.TrimEnd([.. "abcdefghijklmnopqrstuvwxyz"]);
        return double.TryParse(digits, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is > 0 and < 5000
            ? Length.FromPoints(value * (text[digits.Length..] switch { "in" => 72, "cm" => 72 / 2.54, "mm" => 72 / 25.4, "px" => 0.75, _ => 1 }))
            : null;
    }
}
