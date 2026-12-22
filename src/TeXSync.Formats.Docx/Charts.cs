using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.Docx;

/// <summary>
/// Gráficos de Word (<c>c:chartSpace</c>): de su parte se leen la clase, el título, las categorías y las series con
/// los valores que guarda el archivo, para dibujarlo. Al guardar, la parte y su hoja de datos quedan como estaban.
/// </summary>
internal static class Charts
{
    /// <summary>El <c>a:graphicData/@uri</c> de un gráfico.</summary>
    public const string Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private static readonly XNamespace C = Uri;
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public static Chart? Read(byte[] part, IReadOnlyDictionary<string, string> theme)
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

            var (kind, group) = plot.Elements().Select(e => (Kind: KindOf(e), Element: e)).FirstOrDefault(e => e.Kind is not null);
            if (kind is not { } found || group is null)
            {
                return null;
            }

            if (found == ChartKind.Column && (string?)group.Element(C + "barDir")?.Attribute("val") == "bar")
            {
                found = ChartKind.Bar;
            }

            var series = group.Elements(C + "ser").ToList();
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
                ? string.Concat(heading.Descendants(A + "t").Select(t => t.Value)) is { Length: > 0 } text ? text : built.Length == 1 ? built[0].Name : null
                : null;
            if ((string?)chart.Element(C + "autoTitleDeleted")?.Attribute("val") is "1" or "true" && chart.Element(C + "title") is null)
            {
                title = null;
            }

            return new Chart(found, categories, built)
            {
                Title = title,
                Stacked = grouping is "stacked" or "percentStacked",
                PercentStacked = grouping == "percentStacked",
                Legend = chart.Element(C + "legend") is not null,
                VaryColors = (string?)group.Element(C + "varyColors")?.Attribute("val") is "1" or "true" && found is ChartKind.Pie or ChartKind.Doughnut,
            };
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static ChartKind? KindOf(XElement element) => element.Name.LocalName switch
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
    private static ImmutableArray<string> Points(XElement? data)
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
}
