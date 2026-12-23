using System.Collections.Concurrent;
using System.Xml.Linq;
using DocumentFormat.OpenXml;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Orden de los hijos según el esquema, tomado del SDK de Open XML en lugar de tablas escritas a mano: sirve para
/// cualquier elemento que el SDK conozca (Word, y más adelante Excel y PowerPoint), con sus extensiones. Solo se le dan
/// elementos vacíos con el nombre de cada hijo; el documento sigue en <see cref="XElement"/> y se escribe igual (ADR-0020).
/// </summary>
internal static class SchemaOrder
{
    private static readonly ConcurrentDictionary<string, int[]> Cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Quita el hijo con el nombre de <paramref name="value"/> y, si hay valor, lo inserta en su sitio del esquema de
    /// <typeparamref name="T"/>, el tipo del SDK de <paramref name="parent"/>. Los hijos que el SDK no conoce no cuentan.
    /// </summary>
    public static void Set<T>(XElement parent, XName name, XElement? value)
        where T : OpenXmlCompositeElement, new()
    {
        parent.Element(name)?.Remove();
        if (value is null)
        {
            return;
        }

        var children = parent.Elements().ToList();
        var ranks = Ranks<T>([.. children.Select(c => c.Name), name]);
        var rank = ranks[^1];
        var next = rank < 0 ? null : children.Where((_, i) => ranks[i] > rank).FirstOrDefault();
        if (next is null)
        {
            parent.Add(value);
        }
        else
        {
            next.AddBeforeSelf(value);
        }
    }

    /// <summary>
    /// Posición de cada nombre en el orden del esquema de <typeparamref name="T"/> (los iguales conservan su orden
    /// relativo), o −1 para los que el SDK no admite como hijos.
    /// </summary>
    public static int[] Ranks<T>(IReadOnlyList<XName> names)
        where T : OpenXmlCompositeElement, new()
    {
        var key = typeof(T).FullName + "|" + string.Join("|", names);
        return Cache.GetOrAdd(key, _ => Compute<T>(names));
    }

    private static int[] Compute<T>(IReadOnlyList<XName> names)
        where T : OpenXmlCompositeElement, new()
    {
        // El SDK interpreta cada hijo vacío con su tipo; AddChild lo coloca después en el sitio que le da el esquema.
        var parsed = new T { InnerXml = string.Concat(names.Select(n => new XElement(n).ToString(SaveOptions.DisableFormatting))) };
        var children = parsed.ChildElements.ToList();
        var sorted = new T();
        var accepted = new bool[children.Count];
        for (var i = 0; i < children.Count; i++)
        {
            children[i].Remove();
            accepted[i] = sorted.AddChild(children[i], throwOnError: false);
        }

        var order = sorted.ChildElements.ToList();
        var ranks = new int[names.Count];
        for (var i = 0; i < ranks.Length; i++)
        {
            ranks[i] = i < children.Count && accepted[i] ? order.IndexOf(children[i]) : -1;
        }

        return ranks;
    }
}
