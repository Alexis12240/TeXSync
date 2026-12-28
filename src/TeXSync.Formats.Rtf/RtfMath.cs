using System.Text;
using System.Xml.Linq;

namespace TeXSync.Formats.Rtf;

/// <summary>
/// Las ecuaciones en RTF: cada elemento de OMML es un destino con su nombre y una <c>m</c> delante (<c>m:sSup</c> es
/// <c>\msSup</c>), y el estilo de las letras, un número en <c>\mr</c>. Las escribe como Word.
/// </summary>
internal static class RtfMath
{
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";

    private static readonly string[] Scripts = ["roman", "script", "fraktur", "double-struck", "sans-serif", "monospace"];

    private static readonly string[] Styles = ["p", "b", "i", "bi"];

    /// <summary>Propiedades cuyo valor es un número: en ellas un 1 no es un sí.</summary>
    private static readonly HashSet<string> Counts = ["count", "rSp", "rSpRule", "cSp", "cGp", "cGpRule", "argSz", "brk"];

    /// <param name="look">Fuente, tamaño y color de las letras, en palabras de RTF.</param>
    public static string Write(string omml, string look, Func<string, string> escape)
    {
        var rtf = new StringBuilder(@"{\mmath");
        Write(rtf, XElement.Parse(omml, LoadOptions.PreserveWhitespace), look, escape);
        return rtf.Append('}').ToString();
    }

    private static void Write(StringBuilder rtf, XElement element, string look, Func<string, string> escape)
    {
        if (element.Name.Namespace != M)
        {
            return;
        }

        var name = element.Name.LocalName;
        if (name == "r")
        {
            var properties = element.Element(M + "rPr");
            string? Property(string property) => properties?.Element(M + property)?.Attribute(M + "val")?.Value;
            var style = Math.Max(Array.IndexOf(Styles, Property("sty") ?? "i"), 0);
            var normal = properties?.Element(M + "nor") is not null;
            rtf.Append('{').Append(look).Append(!normal && style is 1 or 3 ? @"\b" : string.Empty).Append(!normal && style >= 2 ? @"\i" : string.Empty).Append(@" {\mr");
            rtf.Append(normal ? @"\mnor" : $@"\mscr{Math.Max(Array.IndexOf(Scripts, Property("scr") ?? "roman"), 0)}\msty{style}");
            rtf.Append(properties?.Element(M + "aln") is not null ? @"\maln" : string.Empty);
            rtf.Append(' ').Append(escape(string.Concat(element.Elements(M + "t").Select(t => t.Value)))).Append("}}");
            return;
        }

        rtf.Append(name is "oMath" or "oMathPara" ? @"{\*\m" : @"{\m").Append(name);
        if (element.Attribute(M + "val")?.Value is { } value)
        {
            rtf.Append(' ').Append(escape(Counts.Contains(name) ? value : value is "1" or "true" ? "on" : value is "0" or "false" ? "off" : value));
        }

        foreach (var child in element.Elements())
        {
            Write(rtf, child, look, escape);
        }

        rtf.Append('}');
    }
}
