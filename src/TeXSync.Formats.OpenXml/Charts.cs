using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Gráficos de Word (<c>c:chartSpace</c>): de su parte se leen la clase, el título, las categorías y las series con
/// los valores que guarda el archivo, para dibujarlo. Sin editar, la parte y su hoja de datos quedan como estaban; con
/// los datos editados se cambian en ella solo los datos, las series y el título, y su hoja de datos se rehace.
/// </summary>
internal static class Charts
{
    /// <summary>El <c>a:graphicData/@uri</c> de un gráfico.</summary>
    public const string Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private static readonly XNamespace C = Uri;
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>Relación de un documento con su gráfico.</summary>
    public const string Relationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart";

    public const string ContentType = "application/vnd.openxmlformats-officedocument.drawingml.chart+xml";

    /// <summary>Relación de un gráfico con su hoja de datos incrustada.</summary>
    public const string WorkbookRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/package";

    public const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>La hoja de la hoja de datos: la columna A tiene las categorías y cada serie va en la suya, desde la B.</summary>
    private const string Sheet = "Hoja1";

    /// <param name="styles">Estilos del tema; <c>null</c> si no importa cómo se ve.</param>
    /// <param name="slide">Es de una presentación.</param>
    public static Chart? Read(byte[] part, IReadOnlyDictionary<string, string> theme, DrawingStyles? styles = null, bool slide = false)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(part), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var space = XElement.Load(reader);
            var chart = space.Element(C + "chart");
            if (chart?.Element(C + "plotArea") is not { } plot)
            {
                return null;
            }

            var groups = plot.Elements().Where(e => KindOf(e) is not null).ToList();
            var (kind, group) = plot.Elements().Select(e => (Kind: KindOf(e), Element: e)).FirstOrDefault(e => e.Kind is not null);
            if (kind is not { } found || group is null)
            {
                return null;
            }

            if (found == ChartKind.Column && (string?)group.Element(C + "barDir")?.Attribute("val") == "bar")
            {
                found = ChartKind.Bar;
            }

            // Un gráfico combinado lleva un grupo de series por clase.
            var series = groups.SelectMany(g => g.Elements(C + "ser")).ToList();
            var categories = series.Select(s => Points(s.Element(C + "cat") ?? s.Element(C + "xVal"))).FirstOrDefault(c => c.Length > 0, []);
            var built = series.Select((s, i) =>
            {
                var values = Points(s.Element(C + "val") ?? s.Element(C + "yVal"));
                var numbers = values.Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : (double?)null).ToImmutableArray();
                return new ChartSeries(Name(s.Element(C + "tx")) ?? $"Serie {i + 1}", numbers) { Color = Color(s.Element(C + "spPr"), theme) };
            }).ToImmutableArray();
            if (categories.Length == 0)
            {
                categories = [.. Enumerable.Range(1, built.Select(s => s.Values.Length).DefaultIfEmpty(0).Max()).Select(i => i.ToString(CultureInfo.InvariantCulture))];
            }

            var grouping = (string?)group.Element(C + "grouping")?.Attribute("val");
            var title = chart.Element(C + "title") is { } heading
                ? string.Join('\n', heading.Descendants(A + "p").Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value)))) is { Length: > 0 } text ? text : built.Length == 1 ? built[0].Name : "Título del gráfico"
                : built.Length == 1 && (string?)chart.Element(C + "autoTitleDeleted")?.Attribute("val") is "0" or "false" ? built[0].Name : null;
            if ((string?)chart.Element(C + "autoTitleDeleted")?.Attribute("val") is "1" or "true" && chart.Element(C + "title") is null)
            {
                title = null;
            }

            var vary = (string?)group.Element(C + "varyColors")?.Attribute("val") is "1" or "true" && (built.Length == 1 || found is ChartKind.Pie or ChartKind.Doughnut);
            return new Chart(found, categories, built)
            {
                Look = new ChartLooks(space, theme, styles, slide).Read(space, groups, vary) with { Kind = found },
                Title = title,
                Stacked = grouping is "stacked" or "percentStacked",
                PercentStacked = grouping == "percentStacked",
                Legend = chart.Element(C + "legend") is not null,
                VaryColors = vary && found is ChartKind.Pie or ChartKind.Doughnut,
            };
        }
        catch (XmlException)
        {
            return null;
        }
    }

    public static ChartKind? KindOf(XElement element) => element.Name.LocalName switch
    {
        "barChart" or "bar3DChart" => ChartKind.Column,
        "lineChart" or "line3DChart" or "stockChart" or "radarChart" => ChartKind.Line,
        "areaChart" or "area3DChart" => ChartKind.Area,
        "pieChart" or "pie3DChart" or "ofPieChart" => ChartKind.Pie,
        "doughnutChart" => ChartKind.Doughnut,
        "scatterChart" or "bubbleChart" => ChartKind.Scatter,
        _ => null,
    };

    /// <summary>Los valores guardados de una referencia o un literal, por su índice.</summary>
    public static ImmutableArray<string> Points(XElement? data)
    {
        if (data is null)
        {
            return [];
        }

        var cache = data.Descendants().FirstOrDefault(e => e.Name.LocalName is "strCache" or "numCache" or "strLit" or "numLit" or "multiLvlStrCache");
        if (cache is null)
        {
            return [];
        }

        // En varios niveles, el primero (el más interno) da el nombre de cada categoría.
        var points = (cache.Name.LocalName == "multiLvlStrCache" ? cache.Element(C + "lvl") ?? cache : cache).Elements(C + "pt");
        var count = (int?)cache.Element(C + "ptCount")?.Attribute("val") ?? 0;
        var values = new string[Math.Max(count, points.Select(p => ((int?)p.Attribute("idx") ?? 0) + 1).DefaultIfEmpty(0).Max())];
        foreach (var point in points)
        {
            if ((int?)point.Attribute("idx") is { } index && index >= 0 && index < values.Length)
            {
                values[index] = point.Element(C + "v")?.Value ?? string.Empty;
            }
        }

        return [.. values.Select(v => v ?? string.Empty)];
    }

    private static string? Name(XElement? text) =>
        text is null ? null : text.Element(C + "v")?.Value ?? (Points(text) is [var first, ..] && first.Length > 0 ? first : null);

    private static string? Color(XElement? properties, IReadOnlyDictionary<string, string> theme)
    {
        var fill = properties?.Element(A + "solidFill")?.Elements().FirstOrDefault() ?? properties?.Element(A + "ln")?.Element(A + "solidFill")?.Elements().FirstOrDefault();
        var value = (string?)fill?.Attribute("val");
        return fill?.Name.LocalName switch
        {
            "srgbClr" when value is { Length: 6 } => value.ToUpperInvariant(),
            "schemeClr" when value is not null => theme.GetValueOrDefault(value),
            _ => null,
        };
    }

    /// <summary>El <c>c:chart</c> de un <c>a:graphicData</c>, con la relación hacia la parte del gráfico.</summary>
    public static string Graphic(string relationshipId) =>
        $"<c:chart xmlns:c=\"{Uri}\" xmlns:r=\"{R.NamespaceName}\" r:id=\"{Escape.Attribute(relationshipId)}\"/>";

    /// <summary>
    /// La parte de un gráfico nuevo (o rehecho porque cambió de clase), con los datos en caché y las referencias a su
    /// hoja de datos, la de <paramref name="workbookId"/>.
    /// </summary>
    public static byte[] Write(Chart chart, string? workbookId)
    {
        var plot = new XElement(C + "plotArea", new XElement(C + "layout"), Group(chart, chart.Series.Select((s, i) => Series(chart, i))));
        plot.Add(Axes(chart));
        var space = new XElement(
            C + "chartSpace",
            new XAttribute(XNamespace.Xmlns + "c", C),
            new XAttribute(XNamespace.Xmlns + "a", A),
            new XAttribute(XNamespace.Xmlns + "r", R),
            Val("date1904", "0"),
            Val("roundedCorners", "0"),
            new XElement(
                C + "chart",
                chart.Title is { } title ? Title(title) : null,
                Val("autoTitleDeleted", chart.Title is null ? "1" : "0"),
                plot,
                chart.Legend ? new XElement(C + "legend", Val("legendPos", "b"), Val("overlay", "0")) : null,
                Val("plotVisOnly", "1"),
                Val("dispBlanksAs", "gap")),
            workbookId is null ? null : new XElement(C + "externalData", new XAttribute(R + "id", workbookId), Val("autoUpdate", "0")));
        return Bytes(new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), space));
    }

    /// <summary>
    /// La parte de un gráfico del archivo con los datos de <paramref name="chart"/>: en cada serie se rehacen su nombre,
    /// sus categorías y sus valores, con referencias a la hoja de datos rehecha; las series que faltan copian el formato
    /// de la última y las que sobran se quitan. Si cambió de clase o no se entiende, se rehace entera.
    /// </summary>
    public static byte[] Rewrite(byte[] part, Chart chart)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(part), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return Write(chart, null);
        }

        var space = document.Root!;
        var workbook = (string?)space.Element(C + "externalData")?.Attribute(R + "id");
        var old = Read(part, new Dictionary<string, string>());
        var group = space.Element(C + "chart")?.Element(C + "plotArea")?.Elements().FirstOrDefault(e => KindOf(e) is not null);
        if (old is null || group is null || old.Kind != chart.Kind || old.Stacked != chart.Stacked || old.PercentStacked != chart.PercentStacked
            || group.Elements(C + "ser").LastOrDefault() is not { } last)
        {
            return Write(chart, workbook);
        }

        var existing = group.Parent!.Elements().Where(e => KindOf(e) is not null).Elements(C + "ser").ToList();
        var next = existing.Select(s => (int?)s.Element(C + "idx")?.Attribute("val") ?? 0).Max() + 1;
        for (var i = 0; i < chart.Series.Length; i++)
        {
            XElement series;
            if (i < existing.Count)
            {
                series = existing[i];
            }
            else
            {
                // Una serie nueva toma el formato de la última (grosor, línea sin relleno de los XY...), sin sus colores,
                // que Word le asigna por su índice; con otro índice.
                series = new XElement(last);
                foreach (var shape in series.Elements(C + "spPr").Concat(series.Elements(C + "marker").Elements(C + "spPr")).ToList())
                {
                    shape.Elements().Concat(shape.Elements(A + "ln").Elements())
                        .Where(e => e.Name == A + "solidFill" || e.Name == A + "gradFill" || e.Name == A + "pattFill")
                        .Remove();
                    if (!shape.HasElements)
                    {
                        shape.Remove();
                    }
                }

                series.Elements(C + "dPt").Remove();
                series.Element(C + "idx")?.SetAttributeValue("val", next.ToString(CultureInfo.InvariantCulture));
                series.Element(C + "order")?.SetAttributeValue("val", next.ToString(CultureInfo.InvariantCulture));
                next++;
                group.Elements(C + "ser").Last().AddAfterSelf(series);
            }

            Fill(series, chart, i);
        }

        foreach (var extra in existing.Skip(chart.Series.Length))
        {
            extra.Remove();
        }

        if (chart.Title != old.Title)
        {
            Retitle(space.Element(C + "chart")!, chart.Title);
        }

        return Bytes(document);
    }

    /// <summary>
    /// Las partes que cambian al editar el gráfico de <paramref name="part"/>: la suya y su hoja de datos. El resto de su
    /// aspecto se conserva.
    /// </summary>
    public static IEnumerable<(string Part, byte[] Content)> Edit(ZipArchive zip, string part, Chart chart)
    {
        if (PackageIndex.Entry(zip, part) is not { } entry)
        {
            yield break;
        }

        var rewritten = Rewrite(PackageIndex.ReadBytes(zip, entry), chart);
        yield return (part, rewritten);
        using var reader = XmlReader.Create(new MemoryStream(rewritten), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        if ((string?)XElement.Load(reader).Element(C + "externalData")?.Attribute(XName.Get("id", OfficeNames.Relationships)) is { } id
            && PackageIndex.ForPart(zip, part).Target(id) is { } sheet && sheet.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) && PackageIndex.Entry(zip, sheet) is not null)
        {
            yield return (sheet, Workbook(chart));
        }
    }

    /// <summary>La hoja de datos incrustada de un gráfico: las categorías en la columna A y una columna por serie.</summary>
    public static byte[] Workbook(Chart chart)
    {
        XNamespace x = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XElement Cell(int column, int row, string? text, double? number) => text is not null
            ? new XElement(x + "c", new XAttribute("r", Reference(column, row)), new XAttribute("t", "inlineStr"), new XElement(x + "is", new XElement(x + "t", text)))
            : new XElement(x + "c", new XAttribute("r", Reference(column, row)), new XElement(x + "v", number!.Value.ToString("R", CultureInfo.InvariantCulture)));

        var rows = new List<XElement>
        {
            new(x + "row", new XAttribute("r", 1), chart.Series.Select((s, i) => Cell(i + 1, 1, s.Name, null))),
        };
        for (var k = 0; k < chart.Categories.Length; k++)
        {
            var row = new XElement(x + "row", new XAttribute("r", k + 2), Cell(0, k + 2, chart.Categories[k], null));
            for (var i = 0; i < chart.Series.Length; i++)
            {
                if (k < chart.Series[i].Values.Length && chart.Series[i].Values[k] is { } value)
                {
                    row.Add(Cell(i + 1, k + 2, null, value));
                }
            }

            rows.Add(row);
        }

        const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        const string Office = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var parts = new (string Name, XElement Root)[]
        {
            ("[Content_Types].xml", XElement.Parse(
                "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>")),
            ("_rels/.rels", XElement.Parse($"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{Office}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>")),
            ("xl/workbook.xml", XElement.Parse($"<workbook xmlns=\"{x.NamespaceName}\" xmlns:r=\"{Office}\"><sheets><sheet name=\"{Sheet}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>")),
            ("xl/_rels/workbook.xml.rels", XElement.Parse($"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"{Office}/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>")),
            ("xl/worksheets/sheet1.xml", new XElement(x + "worksheet", new XElement(x + "sheetData", rows))),
        };

        using var output = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, root) in parts)
            {
                using var stream = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal).Open();
                stream.Write(Bytes(new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), root)));
            }
        }

        return output.ToArray();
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

    private static XElement Val(string name, string value) => new(C + name, new XAttribute("val", value));

    /// <summary>Una celda de la hoja de datos, como <c>B2</c>.</summary>
    private static string Reference(int column, int row) => Column(column) + row.ToString(CultureInfo.InvariantCulture);

    private static string Column(int column)
    {
        var name = string.Empty;
        for (column++; column > 0; column = (column - 1) / 26)
        {
            name = (char)('A' + ((column - 1) % 26)) + name;
        }

        return name;
    }

    /// <summary>Un rango absoluto de una columna de la hoja de datos, como <c>Hoja1!$B$2:$B$5</c>.</summary>
    private static string Range(int column, int first, int last) =>
        $"{Sheet}!${Column(column)}${first.ToString(CultureInfo.InvariantCulture)}" + (last > first ? $":${Column(column)}${last.ToString(CultureInfo.InvariantCulture)}" : string.Empty);

    private static XElement Title(string title) => new(
        C + "title",
        new XElement(C + "tx", new XElement(C + "rich", new XElement(A + "bodyPr"), new XElement(A + "lstStyle"), new XElement(A + "p", new XElement(A + "pPr", new XElement(A + "defRPr")), new XElement(A + "r", new XElement(A + "t", title))))),
        Val("overlay", "0"));

    /// <summary>Cambia el título: el texto del que había, con su formato, o uno nuevo; sin título, se marca como borrado.</summary>
    private static void Retitle(XElement chart, string? title)
    {
        var deleted = chart.Element(C + "autoTitleDeleted");
        if (title is null)
        {
            chart.Element(C + "title")?.Remove();
            if (deleted is null)
            {
                chart.AddFirst(Val("autoTitleDeleted", "1"));
            }
            else
            {
                deleted.SetAttributeValue("val", "1");
            }

            return;
        }

        deleted?.SetAttributeValue("val", "0");
        if (chart.Element(C + "title")?.Element(C + "tx")?.Element(C + "rich")?.Element(A + "p") is { } paragraph)
        {
            var runs = paragraph.Elements(A + "r").ToList();
            var first = runs.FirstOrDefault() ?? new XElement(A + "r", new XElement(A + "t"));
            foreach (var run in runs.Skip(1))
            {
                run.Remove();
            }

            first.SetElementValue(A + "t", title);
            if (first.Parent is null)
            {
                paragraph.Add(first);
            }

            paragraph.ElementsAfterSelf(A + "p").Remove();
            return;
        }

        chart.Element(C + "title")?.Remove();
        chart.AddFirst(Title(title));
    }

    /// <summary>El nombre, las categorías y los valores de la serie <paramref name="index"/>, con sus referencias.</summary>
    private static void Fill(XElement series, Chart chart, int index)
    {
        var data = chart.Series[index];
        var count = chart.Categories.Length;
        Put(series, "tx", Name(index, data.Name), after: "order");
        var scatter = chart.Kind == ChartKind.Scatter;
        Put(series, scatter ? "xVal" : "cat", Categories(chart), before: scatter ? "yVal" : "val");
        Put(series, scatter ? "yVal" : "val", Values(index, data, count), before: "smooth");
        foreach (var point in series.Elements(C + "dPt").Where(p => ((int?)p.Element(C + "idx")?.Attribute("val") ?? 0) >= count).ToList())
        {
            point.Remove();
        }
    }

    /// <summary>Pone el hijo <paramref name="name"/> de una serie con <paramref name="content"/>, en su sitio si no estaba.</summary>
    private static void Put(XElement series, string name, XElement content, string? after = null, string? before = null)
    {
        var element = new XElement(C + name, content);
        if (series.Element(C + name) is { } old)
        {
            old.ReplaceWith(element);
        }
        else if (before is not null && series.Element(C + before) is { } next)
        {
            next.AddBeforeSelf(element);
        }
        else if (after is not null && series.Element(C + after) is { } previous)
        {
            previous.AddAfterSelf(element);
        }
        else if (series.Element(C + "extLst") is { } extensions)
        {
            extensions.AddBeforeSelf(element);
        }
        else
        {
            series.Add(element);
        }
    }

    private static XElement Name(int index, string name) =>
        new(C + "strRef", new XElement(C + "f", Range(index + 1, 1, 1)), new XElement(C + "strCache", Val("ptCount", "1"), Point(0, name)));

    private static XElement Point(int index, string value) => new(C + "pt", new XAttribute("idx", index), new XElement(C + "v", value));

    /// <summary>Las categorías: números si es de puntos X-Y y todas lo son; si no, textos.</summary>
    private static XElement Categories(Chart chart)
    {
        var count = chart.Categories.Length;
        var range = new XElement(C + "f", Range(0, 2, count + 1));
        var numbers = chart.Kind == ChartKind.Scatter && chart.Categories.All(c => Chart.Number(c) is not null);
        return numbers
            ? new XElement(C + "numRef", range, new XElement(C + "numCache", new XElement(C + "formatCode", "General"), Val("ptCount", count.ToString(CultureInfo.InvariantCulture)),
                chart.Categories.Select((c, k) => Point(k, Chart.Number(c)!.Value.ToString("R", CultureInfo.InvariantCulture)))))
            : new XElement(C + "strRef", range, new XElement(C + "strCache", Val("ptCount", count.ToString(CultureInfo.InvariantCulture)), chart.Categories.Select((c, k) => Point(k, c))));
    }

    private static XElement Values(int index, ChartSeries series, int count) => new(
        C + "numRef",
        new XElement(C + "f", Range(index + 1, 2, count + 1)),
        new XElement(
            C + "numCache",
            new XElement(C + "formatCode", "General"),
            Val("ptCount", count.ToString(CultureInfo.InvariantCulture)),
            series.Values.Take(count).Select((v, k) => v is { } value ? Point(k, value.ToString("R", CultureInfo.InvariantCulture)) : null)));

    /// <summary>Una serie de un gráfico nuevo, en el orden del esquema de su clase.</summary>
    private static XElement Series(Chart chart, int index)
    {
        var data = chart.Series[index];
        var count = chart.Categories.Length;
        var fill = data.Color is { } color ? new XElement(A + "solidFill", new XElement(A + "srgbClr", new XAttribute("val", color))) : null;
        var kind = chart.Kind;
        XElement? properties = kind switch
        {
            ChartKind.Line => new XElement(C + "spPr", new XElement(A + "ln", new XAttribute("w", "28575"), new XAttribute("cap", "rnd"), fill, new XElement(A + "round"))),
            ChartKind.Scatter => new XElement(C + "spPr", new XElement(A + "ln", new XAttribute("w", "19050"), new XElement(A + "noFill"))),
            _ when fill is not null && !chart.VaryColors => new XElement(C + "spPr", fill),
            _ => null,
        };
        var series = new XElement(
            C + "ser",
            Val("idx", index.ToString(CultureInfo.InvariantCulture)),
            Val("order", index.ToString(CultureInfo.InvariantCulture)),
            new XElement(C + "tx", Name(index, data.Name)),
            properties);
        switch (kind)
        {
            case ChartKind.Column or ChartKind.Bar:
                series.Add(Val("invertIfNegative", "0"));
                break;
            case ChartKind.Line:
                series.Add(new XElement(C + "marker", Val("symbol", "none")));
                break;
            case ChartKind.Scatter:
                series.Add(new XElement(C + "marker", Val("symbol", "circle"), Val("size", "5"), fill is null ? null : new XElement(C + "spPr", new XElement(fill))));
                break;
        }

        var scatter = kind == ChartKind.Scatter;
        series.Add(new XElement(C + (scatter ? "xVal" : "cat"), Categories(chart)), new XElement(C + (scatter ? "yVal" : "val"), Values(index, data, count)));
        if (kind is ChartKind.Line or ChartKind.Scatter)
        {
            series.Add(Val("smooth", "0"));
        }

        return series;
    }

    /// <summary>El grupo de series de su clase (<c>c:barChart</c>, <c>c:lineChart</c>...), con sus opciones y sus ejes.</summary>
    private static XElement Group(Chart chart, IEnumerable<XElement> series)
    {
        var grouping = chart.PercentStacked ? "percentStacked" : chart.Stacked ? "stacked" : chart.Kind is ChartKind.Column or ChartKind.Bar ? "clustered" : "standard";
        var axes = new[] { new XElement(C + "axId", new XAttribute("val", AxisX)), new XElement(C + "axId", new XAttribute("val", AxisY)) };
        var vary = Val("varyColors", chart.VaryColors ? "1" : "0");
        return chart.Kind switch
        {
            ChartKind.Column or ChartKind.Bar => new XElement(
                C + "barChart", Val("barDir", chart.Kind == ChartKind.Bar ? "bar" : "col"), Val("grouping", grouping), vary, series,
                Val("gapWidth", "219"), chart.Stacked ? Val("overlap", "100") : Val("overlap", "-27"), axes),
            ChartKind.Line => new XElement(C + "lineChart", Val("grouping", grouping), vary, series, Val("marker", "1"), axes),
            ChartKind.Area => new XElement(C + "areaChart", Val("grouping", grouping), vary, series, axes),
            ChartKind.Pie => new XElement(C + "pieChart", vary, series, Val("firstSliceAng", "0")),
            ChartKind.Doughnut => new XElement(C + "doughnutChart", vary, series, Val("firstSliceAng", "0"), Val("holeSize", "75")),
            _ => new XElement(C + "scatterChart", Val("scatterStyle", "lineMarker"), vary, series, axes),
        };
    }

    private const string AxisX = "500000001";
    private const string AxisY = "500000002";

    /// <summary>Los ejes de un gráfico nuevo: el de categorías (o el X) y el de valores; ninguno en un circular o un anillo.</summary>
    private static IEnumerable<XElement> Axes(Chart chart)
    {
        if (chart.Kind is ChartKind.Pie or ChartKind.Doughnut)
        {
            yield break;
        }

        var horizontal = chart.Kind == ChartKind.Bar;
        XElement Axis(string name, string id, string cross, string position, bool grid, params XElement[] tail) => new(
            C + name,
            new XElement(C + "axId", new XAttribute("val", id)),
            new XElement(C + "scaling", Val("orientation", "minMax")),
            Val("delete", "0"),
            Val("axPos", position),
            grid ? new XElement(C + "majorGridlines") : null,
            new XElement(C + "numFmt", new XAttribute("formatCode", "General"), new XAttribute("sourceLinked", "1")),
            Val("majorTickMark", "none"),
            Val("minorTickMark", "none"),
            Val("tickLblPos", "nextTo"),
            new XElement(C + "crossAx", new XAttribute("val", cross)),
            Val("crosses", "autoZero"),
            tail);

        if (chart.Kind == ChartKind.Scatter)
        {
            yield return Axis("valAx", AxisX, AxisY, "b", false, Val("crossBetween", "midCat"));
            yield return Axis("valAx", AxisY, AxisX, "l", true, Val("crossBetween", "midCat"));
            yield break;
        }

        yield return Axis("catAx", AxisX, AxisY, horizontal ? "l" : "b", false, Val("auto", "1"), Val("lblAlgn", "ctr"), Val("lblOffset", "100"), Val("noMultiLvlLbl", "0"));
        yield return Axis("valAx", AxisY, AxisX, horizontal ? "b" : "l", true, Val("crossBetween", "between"));
    }
}
