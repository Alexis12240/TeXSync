using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Drawing.Wordprocessing;
using TeXSync.Formats.OpenXml;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Los gráficos de 2016 en Word: un <c>mc:AlternateContent</c> con el gráfico en la primera opción y su imagen en la de
/// reserva, que ven los programas que no lo conocen.
/// </summary>
internal static class ExtendedChartDrawings
{
    private static readonly XNamespace W = WordNames.Main;
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace A = OfficeNames.Drawing;
    private static readonly XNamespace R = OfficeNames.Relationships;

    /// <summary>
    /// Devuelve a un gráfico de 2016 cambiado de sitio o de tamaño su imagen de reserva, con el mismo cambio: al reescribir
    /// un dibujo se quita, porque la de una forma se vuelve a hacer. Lo demás queda como está.
    /// </summary>
    /// <param name="change">El cambio, sobre un <c>w:drawing</c>.</param>
    public static string KeepReserve(string original, string changed, Func<string, string> change)
    {
        const string Name = "Fallback>";
        if (!original.Contains(ExtendedCharts.Uri, StringComparison.Ordinal))
        {
            return changed;
        }

        var end = original.LastIndexOf(Name, StringComparison.Ordinal);
        var close = end < 0 ? -1 : original.LastIndexOf("</", end, StringComparison.Ordinal);
        var start = close < 0 ? -1 : original.LastIndexOf(Name, close, StringComparison.Ordinal);
        if (start < 0)
        {
            return changed;
        }

        var open = original.LastIndexOf('<', start);
        var inner = original[(start + Name.Length)..close];
        var reserve = inner.AsSpan().TrimStart().StartsWith("<w:drawing", StringComparison.Ordinal) ? change(inner.Trim()) : inner;
        return changed.Insert(changed.LastIndexOf("</", StringComparison.Ordinal), original[open..(start + Name.Length)] + reserve + original[close..(end + Name.Length)]);
    }

    /// <summary>
    /// El gráfico como una forma que se dibuja entera; si es de una clase que no se dibuja, con su imagen de reserva.
    /// <c>null</c> si el fragmento es otra cosa.
    /// </summary>
    public static Shape? Read(string xml, PackageIndex package)
    {
        if (!xml.Contains(ExtendedCharts.Uri, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var root = XElement.Parse(xml);
            var drawing = root.Element(Mc + "Choice")?.Element(W + "drawing");
            var container = drawing?.Element(Wp + "inline") ?? drawing?.Element(Wp + "anchor");
            var data = container?.Element(A + "graphic")?.Element(A + "graphicData");
            if ((string?)data?.Attribute("uri") != ExtendedCharts.Uri || container!.Element(Wp + "extent") is not { } extent
                || Measures.Integer((string?)extent.Attribute("cx")) is not { } width || Measures.Integer((string?)extent.Attribute("cy")) is not { } height)
            {
                return null;
            }

            var shape = new Shape(new Length(width), new Length(height), []) { Line = null, Fill = null };
            if (data!.Elements().FirstOrDefault()?.Attribute(R + "id")?.Value is { } id && package.Chart(id) is { } chart)
            {
                shape = shape with { Chart = chart };
            }
            else if (root.Element(Mc + "Fallback")?.Descendants(A + "blip").FirstOrDefault()?.Attribute(R + "embed")?.Value is { } embed && package.Picture(embed, null) is { } picture)
            {
                shape = shape with { Picture = picture };
            }
            else
            {
                return null;
            }

            if (container.Name.LocalName == "inline")
            {
                return shape;
            }

            return Drawings.Placement(new Anchor(container.ToString())) is { } floating ? shape with { Floating = floating } : null;
        }
        catch (Exception exception) when (exception is XmlException or InvalidOperationException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
