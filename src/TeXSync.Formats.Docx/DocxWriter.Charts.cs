using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Gráficos y SmartArt al guardar: un gráfico nuevo es un dibujo con su parte y su hoja de datos nuevas; uno del
/// archivo con los datos editados conserva su dibujo y se reescriben su parte (los datos, las series y el título) y su
/// hoja de datos. Un SmartArt con el texto cambiado conserva su dibujo y se cambia el texto en sus datos y en su dibujo.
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

    /// <summary>
    /// Un SmartArt nuevo: las partes de la lista de bloques de Word (datos, diseño, estilo, colores y dibujo) con sus
    /// elementos y su sitio. Falso si el diagrama no es una lista de bloques (uno pegado de otra clase): va como formas.
    /// </summary>
    private bool WriteNewDiagram(Shape shape)
    {
        if (!shape.CanChangeDiagramItems || shape.Diagram.Any(s => s.DiagramItem is null || s.TextLocked)
            || shape.Diagram.Select(s => s.DiagramItem).Distinct().Count() != shape.Diagram.Length
            || Diagrams.Resize(Template("data"), Template("drawing"), shape.Diagram) is not var (data, picture))
        {
            return false;
        }

        _nextDrawingId ??= DocPrIds().DefaultIfEmpty(0).Max();
        var id = ++_nextDrawingId;
        const string Types = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
        const string Contents = "application/vnd.openxmlformats-officedocument.drawingml.";
        var (drawingId, _) = _media.AddPart("http://schemas.microsoft.com/office/2007/relationships/diagramDrawing", "diagrams/drawing.xml", "application/vnd.ms-office.drawingml.diagramDrawing+xml", picture, []);
        var model = System.Text.Encoding.UTF8.GetBytes(DataModelExtension().Replace(System.Text.Encoding.UTF8.GetString(data), $"$1{drawingId}$2", 1));
        var (dm, _) = _media.AddPart(Types + "diagramData", "diagrams/data.xml", Contents + "diagramData+xml", model, []);
        var (lo, _) = _media.AddPart(Types + "diagramLayout", "diagrams/layout.xml", Contents + "diagramLayout+xml", Template("layout"), []);
        var (qs, _) = _media.AddPart(Types + "diagramQuickStyle", "diagrams/quickStyle.xml", Contents + "diagramStyle+xml", Template("quickStyle"), []);
        var (cs, _) = _media.AddPart(Types + "diagramColors", "diagrams/colors.xml", Contents + "diagramColors+xml", Template("colors"), []);
        var graphic = $"<dgm:relIds xmlns:dgm=\"{DiagramUri}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" r:dm=\"{dm}\" r:lo=\"{lo}\" r:qs=\"{qs}\" r:cs=\"{cs}\"/>";
        var drawing = Drawings.CreateShape(Drawings.Extent.Of(shape), DiagramUri, graphic, id.Value, "Diagrama " + id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _out.Write($"<{Tag("r")}><{Tag("drawing")}>{drawing}</{Tag("drawing")}></{Tag("r")}>");
        return true;
    }

    private const string DiagramUri = "http://schemas.openxmlformats.org/drawingml/2006/diagram";

    /// <summary>Una parte de la lista de bloques de Word, de los recursos del ensamblado.</summary>
    private static byte[] Template(string name)
    {
        using var stream = typeof(DocxWriter).Assembly.GetManifestResourceStream($"SmartArt.{name}.xml")!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>Anota los datos editados de un gráfico del archivo para reescribir su parte al copiar el paquete.</summary>
    private void NoteChart(string drawing, Shape before, Shape after)
    {
        if (after.Chart is { } chart && before.Chart?.Fingerprint != chart.Fingerprint && ChartReference().Match(drawing) is { Success: true } match)
        {
            _shared.Charts[(_source.DocumentPartName, System.Net.WebUtility.HtmlDecode(match.Groups[1].Value))] = chart;
        }
    }

    /// <summary>Anota los textos cambiados de un SmartArt del archivo: la forma, su párrafo y el texto nuevo.</summary>
    private void NoteDiagram(string drawing, Shape before, Shape after)
    {
        if (before.Diagram.IsEmpty || DiagramReference().Match(drawing) is not { Success: true } match)
        {
            return;
        }

        var key = (_source.DocumentPartName, System.Net.WebUtility.HtmlDecode(match.Groups[1].Value));
        if (after.DiagramText.Length != before.DiagramText.Length || after.Diagram.Length != before.Diagram.Length)
        {
            if (before.CanChangeDiagramItems && after.CanChangeDiagramItems)
            {
                _shared.Diagrams[key] = ([], after.Diagram);
            }

            return;
        }

        var changes = new List<(int Shape, int Paragraph, string Text)>();
        for (var k = 0; k < after.Diagram.Length; k++)
        {
            var old = before.Diagram[k].Blocks.OfType<Paragraph>().ToList();
            var now = after.Diagram[k].Blocks.OfType<Paragraph>().ToList();
            for (var p = 0; p < Math.Min(old.Count, now.Count); p++)
            {
                if (old[p].PlainText != now[p].PlainText)
                {
                    changes.Add((k, p, now[p].PlainText));
                }
            }
        }

        if (changes.Count > 0)
        {
            _shared.Diagrams[key] = (changes, null);
        }
    }

    [GeneratedRegex("<(?:[\\w.-]+:)?relIds\\b[^>]*?\\b(?:[\\w.-]+:)?dm=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex DiagramReference();

    [GeneratedRegex("<(?:[\\w.-]+:)?dataModelExt\\b[^>]*?\\brelId=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex DiagramDrawingReference();

    [GeneratedRegex("(<(?:[\\w.-]+:)?dataModelExt\\b[^>]*?\\brelId=\")[^\"]+(\")", RegexOptions.CultureInvariant)]
    private static partial Regex DataModelExtension();

    [GeneratedRegex("<(?:[\\w.-]+:)?chart\\b[^>]*?\\b(?:[\\w.-]+:)?id=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ChartReference();

    [GeneratedRegex("<(?:[\\w.-]+:)?externalData\\b[^>]*?\\b(?:[\\w.-]+:)?id=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex WorkbookReference();

    /// <summary>
    /// Las partes de los gráficos editados y sus hojas de datos, rehechas, y las de los SmartArt con el texto cambiado,
    /// por su nombre en el paquete. Una hoja de datos vinculada a un archivo de fuera no se toca.
    /// </summary>
    private static Dictionary<string, byte[]> EditedDrawings(ZipArchive input, Shared shared)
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

        foreach (var ((owner, id), (changes, items)) in shared.Diagrams)
        {
            if (Target(input, owner, id) is not { } data || PackageIndex.Entry(input, data) is not { } entry)
            {
                continue;
            }

            var model = PackageIndex.ReadBytes(input, entry);
            if (DiagramDrawingReference().Match(System.Text.Encoding.UTF8.GetString(model)) is { Success: true } reference
                && Target(input, owner, System.Net.WebUtility.HtmlDecode(reference.Groups[1].Value)) is { } drawing && PackageIndex.Entry(input, drawing) is { } picture
                && (items is null ? Diagrams.Rewrite(model, PackageIndex.ReadBytes(input, picture), changes) : Diagrams.Resize(model, PackageIndex.ReadBytes(input, picture), items)) is var (newData, newDrawing))
            {
                parts[data] = newData;
                parts[drawing] = newDrawing;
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
