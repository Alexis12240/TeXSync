using System.Net;
using System.Text;
using System.Xml.Linq;

namespace TeXSync.Formats.Html;

/// <summary>
/// Las ecuaciones en el HTML de Word: los elementos de OMML dentro de <c>&lt;!--[if gte msEquation 12]&gt;</c>, y detrás, en
/// <c>&lt;![if !msEquation]&gt;</c>, lo que ven los demás programas (Word pone ahí una imagen). Se distingue del OMML de un
/// archivo en que el texto va directamente en <c>m:r</c>, sin <c>m:t</c>, y la cursiva y la negrita, en <c>&lt;i&gt;</c> y
/// <c>&lt;b&gt;</c> de fuera.
/// </summary>
internal static class OfficeMathHtml
{
    /// <summary>El espacio de nombres con el que Word declara <c>m:</c> en HTML, distinto del de sus archivos.</summary>
    public const string Namespace = "http://schemas.microsoft.com/office/2004/12/omml";

    public const string Start = "<!--[if gte msEquation 12]>";
    public const string End = "<![endif]-->";
    public const string OthersStart = "<![if !msEquation]>";
    public const string OthersEnd = "<![endif]>";

    private static readonly XNamespace M = "http://schemas.openxmlformats.org/officeDocument/2006/math";

    /// <summary>Propiedades cuyo valor es un número: en ellas un 1 no es un sí.</summary>
    private static readonly HashSet<string> Counts = ["count", "rSp", "rSpRule", "cSp", "cGp", "cGpRule", "argSz", "brk"];

    /// <summary>Escribe el OMML de una ecuación como lo pone Word en el HTML.</summary>
    /// <param name="css">Tamaño y color del texto, sin la fuente.</param>
    public static string Write(string omml, string css)
    {
        var html = new StringBuilder(Start);
        Write(html, XElement.Parse(omml, LoadOptions.PreserveWhitespace), $"<span style='font-family:\"Cambria Math\",serif;{css}'>");
        return html.Append(End).ToString();
    }

    private static void Write(StringBuilder html, XElement element, string span)
    {
        if (element.Name.Namespace != M)
        {
            return;
        }

        var name = element.Name.LocalName;
        if (name == "r")
        {
            WriteRun(html, element, span);
            return;
        }

        if (element.Attribute(M + "val")?.Value is { } value)
        {
            html.Append("<m:").Append(name).Append(" m:val=\"").Append(WebUtility.HtmlEncode(Value(name, value))).Append("\"/>");
            return;
        }

        html.Append("<m:").Append(name).Append('>');
        foreach (var child in element.Elements())
        {
            Write(html, child, span);
        }

        html.Append("</m:").Append(name).Append('>');
    }

    private static void WriteRun(StringBuilder html, XElement run, string span)
    {
        var properties = run.Element(M + "rPr");
        var normal = properties?.Element(M + "nor") is not null;
        var style = properties?.Element(M + "sty")?.Attribute(M + "val")?.Value ?? "i";
        var (bold, italic) = (!normal && style is "b" or "bi", !normal && style is "i" or "bi");
        html.Append(bold ? "<b>" : string.Empty).Append(italic ? "<i>" : string.Empty).Append(span).Append("<m:r>");
        if (properties is not null)
        {
            Write(html, properties, span);
        }

        html.Append(WebUtility.HtmlEncode(string.Concat(run.Elements(M + "t").Select(t => t.Value)))).Append("</m:r></span>").Append(italic ? "</i>" : string.Empty).Append(bold ? "</b>" : string.Empty);
    }

    private static string Value(string name, string value) => Counts.Contains(name) ? value : value switch
    {
        "1" or "true" => "on",
        "0" or "false" => "off",
        _ => value,
    };

    /// <summary>
    /// El OMML de archivo de la ecuación que hay en <paramref name="html"/>, el contenido del comentario condicional; <c>null</c> si no
    /// hay ninguna. Solo cuentan las etiquetas <c>m:</c>: las de formato de Word se cruzan con ellas y no dicen nada más.
    /// </summary>
    public static string? Read(string html)
    {
        XElement? root = null;
        var open = new Stack<XElement>();
        var at = 0;
        while (at < html.Length)
        {
            var tag = html.IndexOf('<', at);
            var text = html[at..(tag < 0 ? html.Length : tag)];
            if (text.Length > 0 && open.TryPeek(out var run) && run.Name == M + "r")
            {
                AddText(run, WebUtility.HtmlDecode(text));
            }

            if (tag < 0)
            {
                break;
            }

            var end = HtmlReader.TagEnd(html, tag);
            at = end + 1;
            var body = html[(tag + 1)..end];
            if (body.StartsWith("/m:", StringComparison.OrdinalIgnoreCase))
            {
                var closed = body[3..].Trim();
                if (open.TryPeek(out var top) && top.Name.LocalName == closed)
                {
                    open.Pop();
                }

                if (open.Count == 0 && root is not null)
                {
                    break;
                }
            }
            else if (body.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
            {
                var isEmpty = body.EndsWith('/');
                body = body.TrimEnd('/');
                var name = body[2..].Split([' ', '\t', '\r', '\n'], 2)[0];
                var element = new XElement(M + name);
                foreach (var (key, value) in HtmlReader.Attributes(body[(2 + name.Length)..]))
                {
                    if (key == "m:val")
                    {
                        element.SetAttributeValue(M + "val", value);
                    }
                }

                if (open.TryPeek(out var parent))
                {
                    parent.Add(element);
                }
                else if (name is "oMath" or "oMathPara")
                {
                    root = element;
                }
                else
                {
                    continue;
                }

                if (!isEmpty)
                {
                    open.Push(element);
                }
            }
        }

        return root is null ? null : root.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>El texto de un <c>m:r</c>, que Word parte en renglones por donde había un espacio.</summary>
    private static void AddText(XElement run, string text)
    {
        var clean = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (c is not (' ' or '\t' or '\r' or '\n'))
            {
                clean.Append(c);
            }
            else if (clean.Length == 0 || clean[^1] != ' ')
            {
                clean.Append(' ');
            }
        }

        if (run.Element(M + "t") is { } before)
        {
            before.Value += clean;
        }
        else
        {
            run.Add(new XElement(M + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), clean.ToString()));
        }
    }
}
