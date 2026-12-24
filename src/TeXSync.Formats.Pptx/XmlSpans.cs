using System.Xml;
using System.Xml.Linq;

namespace TeXSync.Formats.Pptx;

/// <summary>Dónde está un elemento en el texto de su parte: su apertura, su contenido y su cierre.</summary>
/// <param name="Start">Principio de la etiqueta de apertura.</param>
/// <param name="OpenEnd">Final de la etiqueta de apertura.</param>
/// <param name="CloseStart">Principio de la de cierre; en un elemento vacío, su final.</param>
/// <param name="End">Final del elemento.</param>
internal sealed record Span(int Start, int OpenEnd, int CloseStart, int End)
{
    /// <summary>Elemento de una sola etiqueta (<c>&lt;a:p/&gt;</c>).</summary>
    public bool IsEmpty => OpenEnd == End;
}

/// <summary>
/// Lee una parte pequeña (una diapositiva) como árbol en el que cada elemento sabe qué rango del texto original ocupa.
/// Así se consulta con sus espacios de nombres resueltos y, al guardar, lo no editado se copia tal cual.
/// </summary>
internal static class XmlSpans
{
    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <summary>El elemento raíz sin rangos, para lo que solo se consulta (patrones, maquetas, tema).</summary>
    public static XElement Load(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), Settings);
        return XElement.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public static XElement LoadWithSpans(string xml)
    {
        var root = Load(xml);
        var spans = Scan(xml);
        var i = 0;
        foreach (var element in root.DescendantsAndSelf())
        {
            element.AddAnnotation(spans[i++]);
        }

        return root;
    }

    /// <summary>Rango de un elemento leído con <see cref="LoadWithSpans"/>.</summary>
    public static Span Of(XElement element) => element.Annotation<Span>() ?? throw new InvalidOperationException("El elemento no viene del archivo.");

    /// <summary>Los rangos de los elementos, en el orden del documento. El texto ya se leyó una vez: está bien formado.</summary>
    private static List<Span> Scan(string xml)
    {
        var spans = new List<Span>();
        var open = new Stack<int>();
        for (var i = xml.IndexOf('<'); i >= 0; i = xml.IndexOf('<', i))
        {
            var rest = xml.AsSpan(i);
            if (rest.StartsWith("<!--"))
            {
                i = xml.IndexOf("-->", i + 4, StringComparison.Ordinal) + 3;
            }
            else if (rest.StartsWith("<![CDATA["))
            {
                i = xml.IndexOf("]]>", i, StringComparison.Ordinal) + 3;
            }
            else if (rest.StartsWith("<?"))
            {
                i = xml.IndexOf("?>", i, StringComparison.Ordinal) + 2;
            }
            else if (rest.StartsWith("</"))
            {
                var end = xml.IndexOf('>', i) + 1;
                var at = open.Pop();
                spans[at] = spans[at] with { CloseStart = i, End = end };
                i = end;
            }
            else
            {
                var end = TagEnd(xml, i);
                if (xml[end - 2] == '/')
                {
                    spans.Add(new Span(i, end, end, end));
                }
                else
                {
                    open.Push(spans.Count);
                    spans.Add(new Span(i, end, end, end));
                }

                i = end;
            }
        }

        return spans;
    }

    /// <summary>Final de la etiqueta que empieza en <paramref name="start"/>; un <c>&gt;</c> entre comillas no la cierra.</summary>
    private static int TagEnd(string xml, int start)
    {
        var quote = '\0';
        for (var i = start; ; i++)
        {
            var c = xml[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i + 1;
            }
        }
    }
}
