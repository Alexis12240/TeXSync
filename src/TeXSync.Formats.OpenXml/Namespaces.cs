using System.Text;
using System.Xml;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Espacios de nombres en ámbito en un punto del XML original. Un fragmento suelto (una tabla, un dibujo)
/// usa prefijos declarados en sus antepasados; con esto se puede interpretar o editar sin el documento entero.
/// </summary>
internal sealed class Namespaces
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
}
