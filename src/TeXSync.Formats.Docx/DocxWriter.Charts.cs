using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Gráficos al guardar: uno nuevo es un dibujo con su parte y su hoja de datos nuevas; uno del archivo con los datos
/// editados conserva su dibujo y se reescriben su parte (los datos, las series y el título) y su hoja de datos.
/// </summary>
internal sealed partial class DocxWriter
{
    /// <summary>Un gráfico nuevo, en línea o flotante, con su parte y su hoja de datos.</summary>
    private void WriteNewChart(Shape shape, Chart chart)
    {
        _nextDrawingId ??= DocPrIds().DefaultIfEmpty(0).Max();
        var id = ++_nextDrawingId;
        var (relationship, _) = _media.AddPart(Charts.Relationship, "charts/chart.xml", Charts.ContentType, Charts.Write(chart, "rId1"),
            [(Charts.WorkbookRelationship, "embeddings/Microsoft_Excel_Worksheet.xlsx", Charts.WorkbookContentType, Charts.Workbook(chart))]);
        var drawing = Drawings.CreateShape(Drawings.Extent.Of(shape), Charts.Uri, Charts.Graphic(relationship), id.Value, "Gráfico " + id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _out.Write($"<{Tag("r")}><{Tag("drawing")}>{drawing}</{Tag("drawing")}></{Tag("r")}>");
    }

    /// <summary>Anota los datos editados de un gráfico del archivo para reescribir su parte al copiar el paquete.</summary>
    private void NoteChart(string drawing, Shape before, Shape after)
    {
        if (after.Chart is { } chart && before.Chart?.Fingerprint != chart.Fingerprint && ChartReference().Match(drawing) is { Success: true } match)
        {
            _shared.Charts[(_source.DocumentPartName, System.Net.WebUtility.HtmlDecode(match.Groups[1].Value))] = chart;
        }
    }

    [GeneratedRegex("<(?:[\\w.-]+:)?chart\\b[^>]*?\\b(?:[\\w.-]+:)?id=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ChartReference();

    [GeneratedRegex("<(?:[\\w.-]+:)?externalData\\b[^>]*?\\b(?:[\\w.-]+:)?id=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex WorkbookReference();

    /// <summary>
    /// Las partes de los gráficos editados y sus hojas de datos, rehechas, por su nombre en el paquete. Una hoja de datos
    /// vinculada a un archivo de fuera no se toca.
    /// </summary>
    private static Dictionary<string, byte[]> EditedCharts(ZipArchive input, Shared shared)
    {
        var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var ((owner, id), chart) in shared.Charts)
        {
            if (Target(input, owner, id) is not { } part || PackageIndex.Entry(input, part) is not { } entry)
            {
                continue;
            }

            var rewritten = Charts.Rewrite(PackageIndex.ReadBytes(input, entry), chart);
            parts[part] = rewritten;
            if (WorkbookReference().Match(System.Text.Encoding.UTF8.GetString(rewritten)) is { Success: true } workbook
                && Target(input, part, System.Net.WebUtility.HtmlDecode(workbook.Groups[1].Value)) is { } sheet
                && sheet.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) && PackageIndex.Entry(input, sheet) is not null)
            {
                parts[sheet] = Charts.Workbook(chart);
            }
        }

        return parts;
    }

    /// <summary>La parte del paquete a la que lleva la relación <paramref name="id"/> de <paramref name="owner"/>; <c>null</c> si es externa o no está.</summary>
    private static string? Target(ZipArchive input, string owner, string id)
    {
        var folder = Path.GetDirectoryName(owner)?.Replace('\\', '/') is { Length: > 0 } inner ? inner + "/" : string.Empty;
        if (PackageIndex.Entry(input, $"{folder}_rels/{Path.GetFileName(owner)}.rels") is not { } entry)
        {
            return null;
        }

        using var reader = XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship" && reader.GetAttribute("Id") == id)
            {
                if (reader.GetAttribute("TargetMode") == "External" || reader.GetAttribute("Target") is not { } target)
                {
                    return null;
                }

                var resolved = new Uri(new Uri("http://package/" + folder), target.Replace('\\', '/'));
                return Uri.UnescapeDataString(resolved.AbsolutePath.TrimStart('/'));
            }
        }

        return null;
    }
}
