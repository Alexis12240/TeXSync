using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Estilos de párrafo creados o modificados en el documento: se escriben en <c>styles.xml</c> solo las propiedades que
/// cambiaron, y solo en el estilo que las cambió (las que un estilo hereda del suyo siguen heredándose).
/// </summary>
internal sealed partial class DocxWriter
{
    /// <summary>Verdadero si hay un estilo nuevo o uno con algo editable distinto.</summary>
    private static bool StylesChanged(StyleSheet before, StyleSheet after) =>
        !ReferenceEquals(before.Paragraphs, after.Paragraphs)
        && after.Paragraphs.Any(p => !before.Paragraphs.TryGetValue(p.Key, out var old) || ParagraphStyle.Differences(old, p.Value) != StyleProperties.None || old.Name != p.Value.Name);

    /// <summary><c>styles.xml</c> con los estilos nuevos añadidos y las propiedades cambiadas de los demás.</summary>
    private static string WriteStyles(string xml, StyleSheet before, StyleSheet after)
    {
        var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        var root = document.Root!;
        static string? Id(XElement style) => (string?)style.Attribute(Ns + "styleId") ?? (string?)style.Element(Ns + "name")?.Attribute(Ns + "val");
        var elements = root.Elements(Ns + "style").Where(e => Id(e) is not null)
            .GroupBy(e => Id(e)!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var (id, style) in after.Paragraphs.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (before.Paragraphs.TryGetValue(id, out var old) && elements.TryGetValue(id, out var element))
            {
                // Solo lo que cambió en este estilo y no viene de cambiar el suyo.
                var parentBefore = old.BasedOn is { } a ? before.Paragraphs.GetValueOrDefault(a) : null;
                var parentAfter = style.BasedOn is { } b ? after.Paragraphs.GetValueOrDefault(b) : null;
                var own = ParagraphStyle.Differences(old, style);
                if (parentBefore is not null && parentAfter is not null)
                {
                    own &= old.Own | ParagraphStyle.Differences(parentBefore, old) | ParagraphStyle.Differences(parentAfter, style);
                }

                if (old.Name != style.Name && style.Name is { } name)
                {
                    Set<W.Style>(element, "name", Val("name", name));
                }

                Apply(element, style, own, StyleReader.Justified(after));
            }
            else if (!before.Paragraphs.ContainsKey(id))
            {
                var parent = style.BasedOn is { } basedOn ? after.Paragraphs.GetValueOrDefault(basedOn) : null;
                var created = new XElement(
                    Ns + "style",
                    new XAttribute(Ns + "type", "paragraph"),
                    new XAttribute(Ns + "customStyle", "1"),
                    new XAttribute(Ns + "styleId", id),
                    Val("name", style.Name ?? id));
                if (parent is not null)
                {
                    created.Add(Val("basedOn", style.BasedOn!));
                }

                created.Add(Val("uiPriority", style.Priority.ToString(CultureInfo.InvariantCulture)));
                if (style.Quick)
                {
                    created.Add(new XElement(Ns + "qFormat"));
                }

                Apply(created, style, parent is null ? StyleProperties.All : ParagraphStyle.Differences(parent, style), StyleReader.Justified(after));
                root.Add(created);
            }
        }

        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Escribe en el <c>w:style</c> las propiedades dadas con su valor en <paramref name="style"/>.</summary>
    private static void Apply(XElement element, ParagraphStyle style, StyleProperties properties, string justified)
    {
        if (properties == StyleProperties.None)
        {
            return;
        }

        XElement Child(string name)
        {
            if (element.Element(Ns + name) is { } existing)
            {
                return existing;
            }

            var created = new XElement(Ns + name);
            Set<W.Style>(element, name, created);
            return created;
        }

        string Twips(double points) => Measures.ToTwips(Length.FromPoints(points));
        XElement OnOff(string name, bool on) => on ? new XElement(Ns + name) : Val(name, "0");

        const StyleProperties RunProperties = StyleProperties.Font | StyleProperties.Size | StyleProperties.Bold | StyleProperties.Italic | StyleProperties.Color;
        var paragraph = (properties & ~RunProperties) != 0 ? Child("pPr") : null;
        var run = (properties & RunProperties) != 0 ? Child("rPr") : null;
        foreach (var property in Enum.GetValues<StyleProperties>().Where(p => p is not StyleProperties.None and not StyleProperties.All && (properties & p) != 0))
        {
            switch (property)
            {
                case StyleProperties.Font:
                    Set<W.StyleRunProperties>(run!, "rFonts", style.FontFamily is { } font
                        ? new XElement(Ns + "rFonts", new XAttribute(Ns + "ascii", font), new XAttribute(Ns + "hAnsi", font), new XAttribute(Ns + "eastAsia", font), new XAttribute(Ns + "cs", font))
                        : null);
                    break;
                case StyleProperties.Size:
                    var halfPoints = Math.Round(style.FontSize * 2).ToString(CultureInfo.InvariantCulture);
                    Set<W.StyleRunProperties>(run!, "sz", Val("sz", halfPoints));
                    Set<W.StyleRunProperties>(run!, "szCs", Val("szCs", halfPoints));
                    break;
                case StyleProperties.Bold:
                    Set<W.StyleRunProperties>(run!, "b", OnOff("b", style.Bold));
                    Set<W.StyleRunProperties>(run!, "bCs", OnOff("bCs", style.Bold));
                    break;
                case StyleProperties.Italic:
                    Set<W.StyleRunProperties>(run!, "i", OnOff("i", style.Italic));
                    Set<W.StyleRunProperties>(run!, "iCs", OnOff("iCs", style.Italic));
                    break;
                case StyleProperties.Color:
                    Set<W.StyleRunProperties>(run!, "color", Val("color", style.Color ?? "auto"));
                    break;
                case StyleProperties.Alignment:
                    Set<W.StyleParagraphProperties>(paragraph!, "jc", Val("jc", style.Alignment switch
                    {
                        ParagraphAlignment.Center => "center",
                        ParagraphAlignment.Right => "right",
                        ParagraphAlignment.Justify => justified,
                        _ => "left",
                    }));
                    break;
                case StyleProperties.SpaceBefore or StyleProperties.SpaceAfter or StyleProperties.LineSpacing:
                    var spacing = paragraph!.Element(Ns + "spacing") ?? new XElement(Ns + "spacing");
                    if (property == StyleProperties.SpaceBefore)
                    {
                        Attribute(spacing, "before", Twips(style.SpaceBefore), "beforeLines", "beforeAutospacing");
                    }
                    else if (property == StyleProperties.SpaceAfter)
                    {
                        Attribute(spacing, "after", Twips(style.SpaceAfter), "afterLines", "afterAutospacing");
                    }
                    else
                    {
                        var exact = style.ExactLineHeight is { } height;
                        Attribute(spacing, "line", exact ? Twips(style.ExactLineHeight!.Value) : Math.Round(style.LineSpacing * 240).ToString(CultureInfo.InvariantCulture));
                        Attribute(spacing, "lineRule", exact ? "exact" : "auto");
                    }

                    Set<W.StyleParagraphProperties>(paragraph, "spacing", new XElement(spacing));
                    break;
                default:
                    var ind = paragraph!.Element(Ns + "ind") ?? new XElement(Ns + "ind");
                    if (property == StyleProperties.LeftIndent)
                    {
                        Attribute(ind, "left", Twips(style.LeftIndent), "start", "leftChars", "startChars");
                    }
                    else if (property == StyleProperties.RightIndent)
                    {
                        Attribute(ind, "right", Twips(style.RightIndent), "end", "rightChars", "endChars");
                    }
                    else
                    {
                        var first = style.FirstLineIndent;
                        Attribute(ind, "firstLine", first >= 0 ? Twips(first) : null, "firstLineChars");
                        Attribute(ind, "hanging", first < 0 ? Twips(-first) : null, "hangingChars");
                    }

                    Set<W.StyleParagraphProperties>(paragraph, "ind", new XElement(ind));
                    break;
            }
        }
    }
}
