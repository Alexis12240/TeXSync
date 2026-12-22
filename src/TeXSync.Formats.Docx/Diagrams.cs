using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Texto de los SmartArt. Word guarda el diagrama en sus datos (<c>dgm:dataModel</c>: un punto por elemento, con su
/// texto) y lo dibuja en otra parte (<c>dsp:drawing</c>): cada forma dice qué punto de presentación es y las conexiones
/// <c>presOf</c> de los datos dicen de qué elementos sale su texto, en su orden. Cambiar un texto es cambiarlo en los dos.
/// </summary>
internal static class Diagrams
{
    private static readonly XNamespace Dgm = "http://schemas.openxmlformats.org/drawingml/2006/diagram";
    private static readonly XNamespace Dsp = "http://schemas.microsoft.com/office/drawing/2008/diagram";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>Las formas del dibujo que se leen como formas del modelo: las que tienen tamaño, en su orden.</summary>
    public static IEnumerable<XElement> Shapes(XElement drawing) =>
        drawing.Descendants(Dsp + "sp").Where(sp => sp.Element(Dsp + "spPr")?.Element(A + "xfrm")?.Element(A + "ext") is { } ext && ext.Attribute("cx") is not null && ext.Attribute("cy") is not null);

    /// <summary>Los párrafos con texto de un cuerpo de texto (los que se leen).</summary>
    public static IEnumerable<XElement> Paragraphs(XElement? body) =>
        (body?.Elements(A + "p") ?? []).Where(p => string.Concat(p.Elements(A + "r").Select(r => r.Element(A + "t")?.Value)).Length > 0);

    /// <summary>
    /// De dónde sale cada párrafo con texto de cada forma de <see cref="Shapes"/>: el punto de los datos y el número de
    /// su párrafo con texto. <c>null</c> en una forma cuyo texto no cuadra con el de sus elementos.
    /// </summary>
    public static List<List<(XElement Point, int Paragraph)>?> Links(XElement drawing, XElement? data)
    {
        var points = data?.Element(Dgm + "ptLst")?.Elements(Dgm + "pt").Where(p => p.Attribute("modelId") is not null)
            .GroupBy(p => (string)p.Attribute("modelId")!).ToDictionary(g => g.Key, g => g.First()) ?? [];
        var sources = data?.Element(Dgm + "cxnLst")?.Elements(Dgm + "cxn").Where(c => (string?)c.Attribute("type") == "presOf")
            .GroupBy(c => (string?)c.Attribute("destId") ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => int.TryParse((string?)c.Attribute("srcOrd"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)
                .Select(c => points.GetValueOrDefault((string?)c.Attribute("srcId") ?? string.Empty)).ToList()) ?? [];
        var links = new List<List<(XElement, int)>?>();
        foreach (var sp in Shapes(drawing))
        {
            var count = Paragraphs(sp.Element(Dsp + "txBody")).Count();
            var from = sources.GetValueOrDefault((string?)sp.Attribute("modelId") ?? string.Empty) ?? [];
            var link = new List<(XElement, int)>();
            foreach (var point in from)
            {
                if (point is null)
                {
                    link = null;
                    break;
                }

                link.AddRange(Paragraphs(point.Element(Dgm + "t")).Select((_, k) => (point, k)));
            }

            links.Add(link is not null && link.Count == count ? link : null);
        }

        return links;
    }

    /// <summary>
    /// Los datos y el dibujo de un SmartArt con los textos cambiados: cada cambio dice la forma (de <see cref="Shapes"/>),
    /// su párrafo con texto y el texto nuevo. <c>null</c> si las partes no se entienden; los cambios que no cuadran se omiten.
    /// </summary>
    public static (byte[] Data, byte[] Drawing)? Rewrite(byte[] data, byte[] drawing, IReadOnlyList<(int Shape, int Paragraph, string Text)> changes)
    {
        if (Load(data) is not { } model || Load(drawing) is not { } picture)
        {
            return null;
        }

        var shapes = Shapes(picture.Root!).ToList();
        var links = Links(picture.Root!, model.Root);
        foreach (var (shape, paragraph, text) in changes)
        {
            if (shape < shapes.Count && links[shape] is { } link && paragraph < link.Count)
            {
                var (point, index) = link[paragraph];
                SetText(Paragraphs(point.Element(Dgm + "t")).ElementAt(index), text);
                SetText(Paragraphs(shapes[shape].Element(Dsp + "txBody")).ElementAt(paragraph), text);
            }
        }

        return (Bytes(model), Bytes(picture));
    }

    /// <summary>El texto de un párrafo: en su primer tramo, con su formato; los demás tramos, saltos y campos se quitan.</summary>
    private static void SetText(XElement paragraph, string text)
    {
        var first = paragraph.Elements(A + "r").FirstOrDefault();
        paragraph.Elements().Where(e => e.Name == A + "r" || e.Name == A + "br" || e.Name == A + "fld").Where(e => e != first).ToList().ForEach(e => e.Remove());
        if (first is null)
        {
            first = new XElement(A + "r", new XElement(A + "t"));
            if (paragraph.Element(A + "endParaRPr") is { } end)
            {
                end.AddBeforeSelf(first);
            }
            else
            {
                paragraph.Add(first);
            }
        }

        first.SetElementValue(A + "t", text);
    }

    private static XDocument? Load(byte[] part)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(part), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static byte[] Bytes(XDocument document)
    {
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new System.Text.UTF8Encoding(false) }))
        {
            document.Save(writer);
        }

        return output.ToArray();
    }
}
