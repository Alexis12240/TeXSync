using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Espacios de nombres en ámbito en un punto del XML original. Un fragmento suelto (una tabla, un dibujo)
/// usa prefijos declarados en sus antepasados; con esto se puede interpretar o editar sin el documento entero.
/// </summary>
internal sealed partial class Namespaces
{
    private static readonly System.Buffers.SearchValues<char> NameEnd = System.Buffers.SearchValues.Create(" \t\r\n/>");

    private readonly KeyValuePair<string, string>[] _pairs;

    private Namespaces(KeyValuePair<string, string>[] pairs) => _pairs = pairs;

    /// <summary>Sin espacios de nombres heredados: para un fragmento que declara los suyos.</summary>
    public static Namespaces None { get; } = new([]);

    /// <summary>Captura los espacios de nombres en ámbito del nodo actual del lector.</summary>
    public static Namespaces Capture(XmlReader reader) =>
        new([.. ((IXmlNamespaceResolver)reader).GetNamespacesInScope(XmlNamespaceScope.ExcludeXml)]);

    /// <summary>
    /// Devuelve el fragmento con las declaraciones xmlns que le faltan añadidas a su etiqueta raíz,
    /// para que un analizador (el SDK de OpenXML o <see cref="System.Xml.Linq.XElement"/>) lo lea suelto.
    /// </summary>
    public string Inject(ReadOnlySpan<char> fragment)
    {
        var nameEnd = fragment.IndexOfAny(NameEnd);
        var tagEnd = fragment.IndexOf('>');
        var openTag = fragment[..(tagEnd + 1)];
        var declarations = new StringBuilder();
        foreach (var (prefix, uri) in _pairs)
        {
            var attribute = prefix.Length == 0 ? "xmlns" : "xmlns:" + prefix;
            if (!openTag.Contains(attribute + "=", StringComparison.Ordinal))
            {
                declarations.Append(' ').Append(attribute).Append("=\"").Append(Escape.Attribute(uri)).Append('"');
            }
        }

        return string.Concat(fragment[..nameEnd], declarations.ToString(), fragment[nameEnd..]);
    }

    /// <summary>Contexto para leer el fragmento con un <see cref="XmlReader"/> sin alterar sus posiciones.</summary>
    public XmlParserContext Context()
    {
        var table = new NameTable();
        var manager = new XmlNamespaceManager(table);
        foreach (var (prefix, uri) in _pairs)
        {
            manager.AddNamespace(prefix, uri);
        }

        return new XmlParserContext(table, manager, null, XmlSpace.None);
    }

    /// <summary>
    /// Declara también en la raíz los prefijos que solo se declaran más adentro, como los de las ecuaciones que escribe el SDK
    /// de Open XML. Al editar, un fragmento copiado puede acabar en un elemento que no los declara, y sin esto el archivo no se
    /// podría volver a leer. Lo demás queda igual.
    /// </summary>
    public static string Hoist(string xml)
    {
        var inner = InnerDeclarations(xml);
        return inner.Length == 0 || RootTag().Match(xml) is not { Success: true } root
            ? xml
            : xml.Insert(root.Index + root.Length - (root.Value.EndsWith("/>", StringComparison.Ordinal) ? 2 : 1), inner);
    }

    /// <summary>Las declaraciones de los prefijos que la raíz no declara y algún elemento de dentro sí.</summary>
    public static string InnerDeclarations(string xml)
    {
        if (RootTag().Match(xml) is not { Success: true } root)
        {
            return string.Empty;
        }

        var inner = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var match = Declaration().Match(xml, root.Index + root.Length); match.Success; match = match.NextMatch())
        {
            inner.TryAdd(match.Groups[1].Value, match.Value);
        }

        foreach (Match declared in Declaration().Matches(root.Value))
        {
            inner.Remove(declared.Groups[1].Value);
        }

        return string.Concat(inner.Values);
    }

    /// <summary>
    /// El texto de una parte que no se puede leer porque usa prefijos sin declarar, con ellos declarados en la raíz: con los que
    /// declara en otro sitio o los habituales de Office. <c>null</c> si su defecto es otro.
    /// </summary>
    public static string? Recover(string xml)
    {
        var missing = new HashSet<string>(StringComparer.Ordinal);
        var scopes = new Stack<HashSet<string>>();
        scopes.Push(["xml", "xmlns"]);
        try
        {
#pragma warning disable CA3075 // Sin DTD ni recursos externos: XmlTextReader es el único que lee sin comprobar los prefijos.
            using var reader = new XmlTextReader(new StringReader(xml)) { Namespaces = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
#pragma warning restore CA3075
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.EndElement)
                {
                    scopes.Pop();
                }

                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                var (isEmpty, names, scope) = (reader.IsEmptyElement, new List<string> { reader.Name }, scopes.Peek());
                while (reader.MoveToNextAttribute())
                {
                    if (reader.Name.StartsWith("xmlns:", StringComparison.Ordinal))
                    {
                        scope = ReferenceEquals(scope, scopes.Peek()) ? [.. scope] : scope;
                        scope.Add(reader.Name[6..]);
                    }
                    else
                    {
                        names.Add(reader.Name);
                    }
                }

                missing.UnionWith(names.Where(n => n.Contains(':', StringComparison.Ordinal)).Select(n => n[..n.IndexOf(':', StringComparison.Ordinal)]).Where(p => !scope.Contains(p)));
                if (!isEmpty)
                {
                    scopes.Push(scope);
                }
            }
        }
        catch (XmlException)
        {
            return null;
        }

        if (missing.Count == 0 || RootTag().Match(xml) is not { Success: true } root)
        {
            return null;
        }

        var declared = Declaration().Matches(xml).GroupBy(m => m.Groups[1].Value).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);
        var added = missing.Select(p => declared.GetValueOrDefault(p) ?? (Usual.TryGetValue(p, out var uri) ? $" xmlns:{p}=\"{uri}\"" : null)).ToList();
        return added.Contains(null) ? null : xml.Insert(root.Index + root.Length - 1, string.Concat(added));
    }

    /// <summary>Los prefijos con los que Office escribe sus espacios de nombres.</summary>
    private static readonly Dictionary<string, string> Usual = new(StringComparer.Ordinal)
    {
        ["r"] = OfficeNames.Relationships,
        ["m"] = "http://schemas.openxmlformats.org/officeDocument/2006/math",
        ["a"] = OfficeNames.Drawing,
        ["pic"] = "http://schemas.openxmlformats.org/drawingml/2006/picture",
        ["wp"] = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing",
        ["mc"] = "http://schemas.openxmlformats.org/markup-compatibility/2006",
        ["v"] = "urn:schemas-microsoft-com:vml",
        ["o"] = "urn:schemas-microsoft-com:office:office",
        ["w10"] = "urn:schemas-microsoft-com:office:word",
        ["w14"] = "http://schemas.microsoft.com/office/word/2010/wordml",
        ["w15"] = "http://schemas.microsoft.com/office/word/2012/wordml",
        ["w16cid"] = "http://schemas.microsoft.com/office/word/2016/wordml/cid",
        ["w16se"] = "http://schemas.microsoft.com/office/word/2015/wordml/symex",
        ["wp14"] = "http://schemas.microsoft.com/office/word/2010/wordprocessingDrawing",
        ["wps"] = "http://schemas.microsoft.com/office/word/2010/wordprocessingShape",
        ["wpg"] = "http://schemas.microsoft.com/office/word/2010/wordprocessingGroup",
        ["wpc"] = "http://schemas.microsoft.com/office/word/2010/wordprocessingCanvas",
        ["a14"] = "http://schemas.microsoft.com/office/drawing/2010/main",
        ["p14"] = "http://schemas.microsoft.com/office/powerpoint/2010/main",
    };

    [GeneratedRegex("<[\\w.:-]+(?:\\s+[\\w.:-]+\\s*=\\s*(?:\"[^\"]*\"|'[^']*'))*\\s*/?>", RegexOptions.CultureInvariant)]
    private static partial Regex RootTag();

    [GeneratedRegex("\\sxmlns:([\\w.-]+)\\s*=\\s*(?:\"[^\"<]+\"|'[^'<]+')", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();
}
