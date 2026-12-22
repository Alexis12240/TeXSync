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
        && after.Paragraphs.Any(p => !before.Paragraphs.TryGetValue(p.Key, out var old) || Changes(old, p.Value).Count > 0 || old.Name != p.Value.Name);

    /// <summary><c>styles.xml</c> con los estilos nuevos añadidos y las propiedades cambiadas de los demás.</summary>
    private static string WriteStyles(string xml, StyleSheet before, StyleSheet after)
    {
        var document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
        var root = document.Root!;
        var elements = root.Elements(Ns + "style").Where(e => (string?)e.Attribute(Ns + "styleId") is not null)
            .GroupBy(e => (string)e.Attribute(Ns + "styleId")!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        foreach (var (id, style) in after.Paragraphs.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (before.Paragraphs.TryGetValue(id, out var old) && elements.TryGetValue(id, out var element))
            {
                // Solo lo que cambió en este estilo y no viene de cambiar el suyo.
                var parentBefore = old.BasedOn is { } a ? before.Paragraphs.GetValueOrDefault(a) : null;
                var parentAfter = style.BasedOn is { } b ? after.Paragraphs.GetValueOrDefault(b) : null;
                var own = Changes(old, style)
                    .Where(p => parentBefore is null || parentAfter is null || Defines(element, p) || !(Same(p, parentBefore, old) && Same(p, parentAfter, style)))
                    .ToList();
                if (old.Name != style.Name && style.Name is { } name)
                {
                    Set<W.Style>(element, "name", Val("name", name));
                }

                Apply(element, style, own);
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

                Apply(created, style, parent is null ? Editable : Changes(parent, style));
                root.Add(created);
            }
        }

        return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Propiedades de estilo que se editan.</summary>
    private static readonly string[] Editable = ["font", "size", "bold", "italic", "color", "alignment", "before", "after", "line", "left", "right", "first"];

    private static List<string> Changes(ParagraphStyle a, ParagraphStyle b) => [.. Editable.Where(p => !Same(p, a, b))];

    private static bool Same(string property, ParagraphStyle a, ParagraphStyle b) => property switch
    {
        "font" => a.FontFamily == b.FontFamily,
        "size" => a.FontSize.Equals(b.FontSize),
        "bold" => a.Bold == b.Bold,
        "italic" => a.Italic == b.Italic,
        "color" => a.Color == b.Color,
        "alignment" => a.Alignment == b.Alignment,
        "before" => a.SpaceBefore.Equals(b.SpaceBefore),
        "after" => a.SpaceAfter.Equals(b.SpaceAfter),
        "line" => a.LineSpacing.Equals(b.LineSpacing) && a.ExactLineHeight == b.ExactLineHeight,
        "left" => a.LeftIndent.Equals(b.LeftIndent),
        "right" => a.RightIndent.Equals(b.RightIndent),
        _ => a.FirstLineIndent.Equals(b.FirstLineIndent),
    };

    /// <summary>Verdadero si el <c>w:style</c> da valor propio a la propiedad: entonces no la hereda y hay que escribirla.</summary>
    private static bool Defines(XElement element, string property)
    {
        var run = element.Element(Ns + "rPr");
        var paragraph = element.Element(Ns + "pPr");
        bool Has(XElement? parent, string name, params string[] attributes) =>
            parent?.Element(Ns + name) is { } child && (attributes.Length == 0 || attributes.Any(a => child.Attribute(Ns + a) is not null));
        return property switch
        {
            "font" => Has(run, "rFonts"),
            "size" => Has(run, "sz"),
            "bold" => Has(run, "b"),
            "italic" => Has(run, "i"),
            "color" => Has(run, "color"),
            "alignment" => Has(paragraph, "jc"),
            "before" => Has(paragraph, "spacing", "before", "beforeLines"),
            "after" => Has(paragraph, "spacing", "after", "afterLines"),
            "line" => Has(paragraph, "spacing", "line"),
            "left" => Has(paragraph, "ind", "left", "start"),
            "right" => Has(paragraph, "ind", "right", "end"),
            _ => Has(paragraph, "ind", "firstLine", "hanging"),
        };
    }

    /// <summary>Escribe en el <c>w:style</c> las propiedades dadas con su valor en <paramref name="style"/>.</summary>
    private static void Apply(XElement element, ParagraphStyle style, IReadOnlyCollection<string> properties)
    {
        if (properties.Count == 0)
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

        var paragraph = properties.Any(p => p is "alignment" or "before" or "after" or "line" or "left" or "right" or "first") ? Child("pPr") : null;
        var run = properties.Any(p => p is "font" or "size" or "bold" or "italic" or "color") ? Child("rPr") : null;
        foreach (var property in properties)
        {
            switch (property)
            {
                case "font":
                    Set<W.StyleRunProperties>(run!, "rFonts", style.FontFamily is { } font
                        ? new XElement(Ns + "rFonts", new XAttribute(Ns + "ascii", font), new XAttribute(Ns + "hAnsi", font), new XAttribute(Ns + "eastAsia", font), new XAttribute(Ns + "cs", font))
                        : null);
                    break;
                case "size":
                    var halfPoints = Math.Round(style.FontSize * 2).ToString(CultureInfo.InvariantCulture);
                    Set<W.StyleRunProperties>(run!, "sz", Val("sz", halfPoints));
                    Set<W.StyleRunProperties>(run!, "szCs", Val("szCs", halfPoints));
                    break;
                case "bold":
                    Set<W.StyleRunProperties>(run!, "b", OnOff("b", style.Bold));
                    Set<W.StyleRunProperties>(run!, "bCs", OnOff("bCs", style.Bold));
                    break;
                case "italic":
                    Set<W.StyleRunProperties>(run!, "i", OnOff("i", style.Italic));
                    Set<W.StyleRunProperties>(run!, "iCs", OnOff("iCs", style.Italic));
                    break;
                case "color":
                    Set<W.StyleRunProperties>(run!, "color", Val("color", style.Color ?? "auto"));
                    break;
                case "alignment":
                    Set<W.StyleParagraphProperties>(paragraph!, "jc", Val("jc", style.Alignment switch
                    {
                        ParagraphAlignment.Center => "center",
                        ParagraphAlignment.Right => "right",
                        ParagraphAlignment.Justify => "both",
                        _ => "left",
                    }));
                    break;
                case "before" or "after" or "line":
                    var spacing = paragraph!.Element(Ns + "spacing") ?? new XElement(Ns + "spacing");
                    if (property == "before")
                    {
                        Attribute(spacing, "before", Twips(style.SpaceBefore), "beforeLines", "beforeAutospacing");
                    }
                    else if (property == "after")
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
                    if (property == "left")
                    {
                        Attribute(ind, "left", Twips(style.LeftIndent), "start", "leftChars", "startChars");
                    }
                    else if (property == "right")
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
