using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Las formas predefinidas de DrawingML como contornos libres: cada <c>a:prstGeom</c> da el <c>a:custGeom</c> equivalente, con
/// sus ajustes, que lee <see cref="ShapeGeometries"/>. Sus definiciones están en <c>PresetShapes.txt</c>.
/// </summary>
internal static partial class PresetShapes
{
    private static readonly XNamespace A = OfficeNames.Drawing;

    private static readonly Lazy<Dictionary<string, string>> Lines = new(Load);

    private static readonly ConcurrentDictionary<string, XElement> Read = new(StringComparer.Ordinal);

    /// <summary>Las formas que se conocen.</summary>
    public static IEnumerable<string> Names => Lines.Value.Keys;

    /// <summary>El contorno de una forma predefinida con los ajustes de su <c>a:avLst</c>; <c>null</c> si no se conoce.</summary>
    public static XElement? Custom(XElement? preset)
    {
        if ((string?)preset?.Attribute("prst") is not { } name || !Lines.Value.TryGetValue(name, out var line))
        {
            return null;
        }

        var geometry = new XElement(Read.GetOrAdd(name, _ => Parse(line)));
        var own = geometry.Element(A + "avLst")!;
        foreach (var guide in preset.Element(A + "avLst")?.Elements(A + "gd") ?? [])
        {
            var key = (string?)guide.Attribute("name");
            var known = own.Elements().FirstOrDefault(g => (string?)g.Attribute("name") == key)
                ?? (key == "adj" || key == "adj1" ? own.Elements().FirstOrDefault(g => (string?)g.Attribute("name") is "adj" or "adj1") : null);
            known?.SetAttributeValue("fmla", (string?)guide.Attribute("fmla"));
        }

        return geometry;
    }

    /// <summary>La forma se ve como la de siempre: no lleva ajustes, o son los de Office.</summary>
    public static bool IsPlain(XElement preset)
    {
        var known = Custom(new XElement(A + "prstGeom", new XAttribute("prst", (string?)preset.Attribute("prst") ?? string.Empty)))?.Element(A + "avLst");
        return (preset.Element(A + "avLst")?.Elements(A + "gd") ?? []).All(g =>
            known?.Elements().Any(k => (string?)k.Attribute("name") == (string?)g.Attribute("name") && (string?)k.Attribute("fmla") == (string?)g.Attribute("fmla")) == true);
    }

    private static Dictionary<string, string> Load()
    {
        using var stream = typeof(PresetShapes).Assembly.GetManifestResourceStream("PresetShapes.txt")!;
        using var reader = new StreamReader(stream);
        var pieces = new Dictionary<string, string>(StringComparer.Ordinal);
        var shapes = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var at = line.IndexOf(' ', StringComparison.Ordinal);
            var rest = Piece().Replace(line[(at + 1)..], m => pieces.GetValueOrDefault(m.Groups[1].Value, m.Value));
            if (line[0] == '$')
            {
                pieces[line[1..at]] = rest;
            }
            else
            {
                shapes[line[..at]] = rest;
            }
        }

        return shapes;
    }

    private static XElement Parse(string line)
    {
        var parts = line.Split(';').Skip(1).Select(p => p.Trim()).ToArray();
        IEnumerable<XElement> Guides(string text, string prefix) => text.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(g =>
        {
            var equals = g.IndexOf('=', StringComparison.Ordinal);
            return new XElement(A + "gd", new XAttribute("name", g[..equals]), new XAttribute("fmla", prefix + g[(equals + 1)..]));
        });
        var geometry = new XElement(A + "custGeom", new XElement(A + "avLst", Guides(parts[0], "val ")), new XElement(A + "gdLst", Guides(parts[1], string.Empty)));
        if (parts[2].Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 4 } box)
        {
            geometry.Add(new XElement(A + "rect", new XAttribute("l", box[0]), new XAttribute("t", box[1]), new XAttribute("r", box[2]), new XAttribute("b", box[3])));
        }

        geometry.Add(new XElement(A + "pathLst", parts[3].Split('|').Select(Path)));
        return geometry;
    }

    private static XElement Path(string text)
    {
        var path = new XElement(A + "path");
        text = text.Trim();
        if (text[0] == '{')
        {
            var end = text.IndexOf('}', StringComparison.Ordinal);
            path.Add(text[1..end].Split(' ').Select(a => a.Split('=')).Select(a => new XAttribute(a[0], a[1])));
            text = text[(end + 1)..];
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < words.Length;)
        {
            var command = words[i++];
            XElement Points(string name, int count)
            {
                var element = new XElement(A + name);
                for (var k = 0; k < count; k++, i += 2)
                {
                    element.Add(new XElement(A + "pt", new XAttribute("x", words[i]), new XAttribute("y", words[i + 1])));
                }

                return element;
            }

            switch (command)
            {
                case "M":
                    path.Add(Points("moveTo", 1));
                    break;
                case "L":
                    path.Add(Points("lnTo", 1));
                    break;
                case "C":
                    path.Add(Points("cubicBezTo", 3));
                    break;
                case "Q":
                    path.Add(Points("quadBezTo", 2));
                    break;
                case "A":
                    path.Add(new XElement(A + "arcTo", new XAttribute("wR", words[i]), new XAttribute("hR", words[i + 1]), new XAttribute("stAng", words[i + 2]), new XAttribute("swAng", words[i + 3])));
                    i += 4;
                    break;
                default:
                    path.Add(new XElement(A + "close"));
                    break;
            }
        }

        return path;
    }

    [GeneratedRegex(@"\$(\w+)")]
    private static partial Regex Piece();
}
