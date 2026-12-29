using System.Text;
using System.Xml.Linq;

namespace TeXSync.Formats.Pptx;

/// <summary>
/// Cambios sobre el texto de una parte: cada uno sustituye un rango (vacío para insertar). Lo que ninguno toca sale tal
/// cual estaba.
/// </summary>
internal sealed class TextEdits(string xml)
{
    private readonly List<(int Start, int End, string Text)> _edits = [];

    public void Replace(int start, int end, string text)
    {
        if (!xml.AsSpan(start, end - start).SequenceEqual(text))
        {
            _edits.Add((start, end, text));
        }
    }

    public void Replace(XElement element, string text)
    {
        var span = XmlSpans.Of(element);
        Replace(span.Start, span.End, text);
    }

    /// <summary>Retira los cambios de dentro de un elemento, que se va a escribir entero, y devuelve el último; <c>null</c> si no los hay.</summary>
    public string? Take(XElement element)
    {
        var span = XmlSpans.Of(element);
        var inside = _edits.FindLast(e => e.Start >= span.Start && e.End <= span.End).Text;
        _edits.RemoveAll(e => e.Start >= span.Start && e.End <= span.End);
        return inside;
    }

    /// <summary>El texto de un rango con sus cambios.</summary>
    public string Apply(int start, int end)
    {
        if (_edits.Count == 0)
        {
            return xml[start..end];
        }

        var output = new StringBuilder(end - start + 256);
        foreach (var (from, to, text) in _edits.OrderBy(e => e.Start).ThenBy(e => e.End))
        {
            output.Append(xml, start, from - start).Append(text);
            start = to;
        }

        return output.Append(xml, start, end - start).ToString();
    }
}

/// <summary>Escribe elementos modificados como texto que encaja en el sitio del original.</summary>
internal static class Fragments
{
    /// <summary>Los prefijos que usa el XML nuevo.</summary>
    private static readonly (string Prefix, string Uri)[] Prefixes = [("a", OfficeNames.Drawing), ("p", PptxNames.Main), ("r", OfficeNames.Relationships)];

    /// <summary>Raíz con los prefijos de siempre: el ámbito de una diapositiva nueva.</summary>
    public static XElement NewScope { get; } = new(XName.Get("sld", PptxNames.Main), Prefixes.Select(p => new XAttribute(XNamespace.Xmlns + p.Prefix, p.Uri)));

    /// <summary>
    /// El texto de un elemento suelto dentro de <paramref name="scope"/>: usa sus prefijos y no repite las declaraciones que
    /// ya están en ámbito.
    /// </summary>
    public static string Write(XElement element, XElement scope)
    {
        var added = new List<XAttribute>();
        foreach (var declaration in scope.AncestorsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration))
        {
            if (element.Attribute(declaration.Name) is null)
            {
                var copy = new XAttribute(declaration);
                element.Add(copy);
                added.Add(copy);
            }
        }

        var text = element.ToString(SaveOptions.DisableFormatting);
        var close = text.IndexOf('>', StringComparison.Ordinal);
        var tag = text[..close];
        foreach (var attribute in added)
        {
            tag = tag.Replace(" " + attribute, string.Empty, StringComparison.Ordinal);
            attribute.Remove();
        }

        return tag + text[close..];
    }

    /// <summary>XML nuevo con los prefijos <c>a</c>, <c>p</c> y <c>r</c>, con las declaraciones que el ámbito no tenga.</summary>
    public static string Declare(string fragment, XElement scope)
    {
        var name = fragment.AsSpan().IndexOfAny(" />");
        var missing = string.Concat(Prefixes.Where(p => scope.GetNamespaceOfPrefix(p.Prefix)?.NamespaceName != p.Uri).Select(p => $" xmlns:{p.Prefix}=\"{p.Uri}\""));
        return missing.Length == 0 ? fragment : fragment.Insert(name, missing);
    }

    /// <summary>Una copia para cambiarla, con los prefijos de su sitio.</summary>
    public static XElement Copy(XElement element) => new(element);
}
