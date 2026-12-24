using System.Collections.Immutable;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Los gráficos que Office añadió en 2016 (<c>cx:chartSpace</c>): cascada, embudo, rectángulos, proyección solar, cajas,
/// histograma y Pareto. Solo se leen: su parte se guarda siempre como estaba.
/// </summary>
internal static class ExtendedCharts
{
    /// <summary>El <c>a:graphicData/@uri</c> de uno de estos gráficos.</summary>
    public const string Uri = "http://schemas.microsoft.com/office/drawing/2014/chartex";

    /// <summary>Relación de un documento con uno de estos gráficos.</summary>
    public const string Relationship = "http://schemas.microsoft.com/office/2014/relationships/chartEx";

    private static readonly XNamespace X = Uri;
    private static readonly XNamespace A = OfficeNames.Drawing;

    private static readonly Shape Empty = new(default, default, []) { Fill = null, Line = null };

    /// <summary>El gráfico de una parte; <c>null</c> si es de una clase que no se dibuja (un mapa) o no se entiende.</summary>
    public static Chart? Read(byte[] part, IReadOnlyDictionary<string, string> theme, DrawingStyles? styles, bool slide)
    {
        XElement space;
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(part), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            space = XElement.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }

        var chart = space.Name == X + "chartSpace" ? space.Element(X + "chart") : null;
        var series = chart?.Descendants(X + "series").Where(s => !Yes(s, "hidden", false)).ToList();
        if (chart is null || series is not [var first, ..])
        {
            return null;
        }

        var looks = new ChartLooks(space, theme, styles, slide);
        var data = space.Element(X + "chartData")?.Elements(X + "data").ToDictionary(d => (string?)d.Attribute("id") ?? string.Empty) ?? [];
        XElement? DataOf(XElement one) => data.GetValueOrDefault((string?)one.Element(X + "dataId")?.Attribute("val") ?? "0");
        var categories = Categories(DataOf(first));
        ChartVariant? variant = (string?)first.Attribute("layoutId") switch
        {
            "waterfall" => ChartVariant.Waterfall,
            "funnel" => ChartVariant.Funnel,
            "treemap" => ChartVariant.Treemap,
            "sunburst" => ChartVariant.Sunburst,
            "boxWhisker" => ChartVariant.BoxWhisker,
            "clusteredColumn" when series.Exists(s => (string?)s.Attribute("layoutId") == "paretoLine") => ChartVariant.Pareto,
            "clusteredColumn" => ChartVariant.Histogram,
            _ => null,
        };
        if (variant is not { } kind)
        {
            return null;
        }

        var legend = chart.Element(X + "legend");
        var axes = chart.Descendants(X + "axis").ToList();
        var letter = looks.Rich(space.Element(X + "txPr"), new ChartText(9, styles?.Minor, Gray(theme)));
        ChartAxis Axis(XElement? axis) => ReadAxis(axis, looks, letter);
        var layout = first.Element(X + "layoutPr");
        var look = new ChartLook
        {
            Kind = kind switch { ChartVariant.Funnel => ChartKind.Bar, ChartVariant.Treemap or ChartVariant.Sunburst => ChartKind.Pie, _ => ChartKind.Column },
            Variant = kind,
            Background = looks.Paint(space.Element(X + "spPr"), slide ? null : Empty with { Fill = Theme(theme, "lt1", "FFFFFF"), Line = Grid(theme), LineWidth = 0.75 }),
            Plot = looks.Paint(chart.Element(X + "plotArea")?.Element(X + "plotAreaRegion")?.Element(X + "plotSurface")?.Element(X + "spPr"), null),
            TitleText = looks.Rich(chart.Element(X + "title")?.Element(X + "tx")?.Element(X + "rich") ?? chart.Element(X + "title")?.Element(X + "txPr"), letter with { Size = slide ? 18.6 : 14 }),
            Legend = (string?)legend?.Attribute("pos") switch { "l" => ChartSide.Left, "b" => ChartSide.Bottom, "r" => ChartSide.Right, _ => ChartSide.Top },
            LegendText = looks.Rich(legend?.Element(X + "txPr"), letter),
            Categories = Axis(axes.Find(a => a.Element(X + "catScaling") is not null)) with { Ticks = ChartTicks.None },
            Values = Axis(axes.Find(a => a.Element(X + "valScaling") is not null)),
            Palette = [.. Enumerable.Range(1, 6).Select(i => Theme(theme, "accent" + i, "4472C4"))],
            Gap = double.TryParse((string?)axes.Select(a => a.Element(X + "catScaling")).FirstOrDefault(s => s is not null)?.Attribute("gapWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out var gap) ? gap : 0.5,
            Subtotals = [.. layout?.Element(X + "subtotals")?.Elements(X + "idx").Select(i => (int?)i.Attribute("val") ?? -1) ?? []],
            HighLow = kind == ChartVariant.Waterfall && Yes(layout?.Element(X + "visibility"), "connectorLines", true) ? Empty with { Line = Theme(theme, "tx1", "000000"), LineOpacity = 0.5, LineWidth = 0.75 } : null,
            Overlap = kind == ChartVariant.BoxWhisker ? -0.1 : 0,
            Banners = (string?)layout?.Element(X + "parentLabelLayout")?.Attribute("val") == "banner",
        };
        var shown = series.Where(s => (string?)s.Attribute("layoutId") != "paretoLine").ToList();
        var built = shown.Select((s, i) => new ChartSeries(NameOf(s) ?? $"Serie {i + 1}", Numbers(DataOf(s)))).ToImmutableArray();
        look = look with { Series = [.. shown.Select((s, i) => ReadSeries(s, looks, letter, kind, look.Palette[i % 6], DataOf(s)))] };
        switch (kind)
        {
            case ChartVariant.Treemap or ChartVariant.Sunburst:
                look = look with { Branches = Branches(DataOf(first), built[0].Values) };
                break;
            case ChartVariant.Histogram when layout?.Element(X + "aggregation") is null:
                (categories, var counts) = Bins(built[0].Values, layout?.Element(X + "binning"));
                built = [built[0] with { Values = counts }];
                break;
            case ChartVariant.Histogram or ChartVariant.Pareto:
                (categories, var totals) = Totals(categories, built[0].Values, sorted: kind == ChartVariant.Pareto);
                built = [built[0] with { Values = totals }];
                if (kind == ChartVariant.Pareto)
                {
                    var sum = Math.Max(totals.Sum(v => v ?? 0), 1e-9);
                    var running = 0.0;
                    built = built.Add(new ChartSeries("Pareto", [.. totals.Select(v => (double?)((running += v ?? 0) / sum))]));
                    var line = series.Find(s => (string?)s.Attribute("layoutId") == "paretoLine");
                    look = look with
                    {
                        Series = look.Series.Add(new ChartSeriesLook { Kind = ChartKind.Line, Secondary = true, Paint = looks.Paint(line?.Element(X + "spPr"), Empty with { Line = look.Palette[1], LineWidth = 2.25, RoundJoin = true })!, Format = "0%" }),
                        SecondValues = Axis(axes.FindLast(a => a.Element(X + "valScaling") is not null)) with { Grid = null, Min = 0, Max = 1, Format = "0%" },
                    };
                }

                break;
            default:
                break;
        }

        return new Chart(look.Kind, categories, built)
        {
            Look = look,
            Title = chart.Element(X + "title") is { } title ? TitleOf(title) ?? (built.Length == 1 ? built[0].Name : "Título del gráfico") : null,
            Legend = legend is not null,
        };
    }

    private static string Theme(IReadOnlyDictionary<string, string> theme, string name, string missing) => theme.GetValueOrDefault(name) ?? missing;

    /// <summary>La letra de estos gráficos: el color del texto aclarado a su 65 %.</summary>
    private static string? Gray(IReadOnlyDictionary<string, string> theme) => Tone(theme, 65, 35);

    /// <summary>Sus líneas: el color del texto al 15 %.</summary>
    private static string? Grid(IReadOnlyDictionary<string, string> theme) => Tone(theme, 15, 85);

    private static string? Tone(IReadOnlyDictionary<string, string> theme, int keep, int add) => DrawingColor.Read(
        new XElement(
            A + "srgbClr",
            new XAttribute("val", Theme(theme, "tx1", Theme(theme, "dk1", "000000"))),
            new XElement(A + "lumMod", new XAttribute("val", keep * 1000)),
            new XElement(A + "lumOff", new XAttribute("val", add * 1000))),
        _ => null)?.Rgb;

    private static bool Yes(XElement? element, string attribute, bool missing) => (string?)element?.Attribute(attribute) is { } value ? value is "1" or "true" : missing;

    private static string? NameOf(XElement series) => series.Element(X + "tx")?.Descendants(X + "v").FirstOrDefault()?.Value;

    private static string? TitleOf(XElement title)
    {
        var text = title.Element(X + "tx")?.Element(X + "rich") is { } rich
            ? string.Join('\n', rich.Elements(A + "p").Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value))))
            : title.Element(X + "tx")?.Descendants(X + "v").FirstOrDefault()?.Value;
        return string.IsNullOrEmpty(text) ? null : text;
    }

    /// <summary>Los valores de un nivel, por su índice.</summary>
    private static string[] Level(XElement level)
    {
        var points = level.Elements(X + "pt").ToList();
        var values = new string[Math.Max((int?)level.Attribute("ptCount") ?? 0, points.Select(p => ((int?)p.Attribute("idx") ?? 0) + 1).DefaultIfEmpty(0).Max())];
        Array.Fill(values, string.Empty);
        foreach (var point in points)
        {
            if ((int?)point.Attribute("idx") is >= 0 and var index)
            {
                values[index] = point.Value;
            }
        }

        return values;
    }

    private static ImmutableArray<string> Categories(XElement? data) =>
        data?.Elements().Where(d => (string?)d.Attribute("type") == "cat").Elements(X + "lvl").FirstOrDefault() is { } level ? [.. Level(level)] : [];

    private static ImmutableArray<double?> Numbers(XElement? data) => data?.Element(X + "numDim")?.Element(X + "lvl") is { } level
        ? [.. Level(level).Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : (double?)null)]
        : [];

    private static ChartAxis ReadAxis(XElement? axis, ChartLooks looks, ChartText letter)
    {
        if (axis is null)
        {
            return new ChartAxis { Deleted = true, Text = letter };
        }

        var scaling = axis.Element(X + "valScaling");
        double? Limit(string name) => double.TryParse((string?)scaling?.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
        var line = Empty with { Line = "D9D9D9", LineWidth = 0.75 };
        var format = axis.Element(X + "numFmt");
        return new ChartAxis
        {
            Deleted = Yes(axis, "hidden", false),
            Min = Limit("min"),
            Max = Limit("max"),
            Step = Limit("majorUnit"),
            Format = Yes(format, "sourceLinked", false) ? null : (string?)format?.Attribute("formatCode"),
            Labels = axis.Element(X + "tickLabels") is null ? ChartAxisLabels.None : ChartAxisLabels.Low,
            Ticks = (string?)axis.Element(X + "majorTickMarks")?.Attribute("type") switch { "in" => ChartTicks.In, "out" => ChartTicks.Out, "cross" => ChartTicks.Cross, _ => ChartTicks.None },
            Title = axis.Element(X + "title") is { } title ? TitleOf(title) : null,
            TitleText = looks.Rich(axis.Element(X + "title")?.Element(X + "tx")?.Element(X + "rich"), letter),
            Text = looks.Rich(axis.Element(X + "txPr"), letter),
            Line = looks.Paint(axis.Element(X + "spPr"), line),
            Grid = axis.Element(X + "majorGridlines") is { } grid ? looks.Paint(grid.Element(X + "spPr"), line) : null,
        };
    }

    private static ChartSeriesLook ReadSeries(XElement series, ChartLooks looks, ChartText letter, ChartVariant kind, string color, XElement? data)
    {
        var layout = series.Element(X + "layoutPr");
        var visible = layout?.Element(X + "visibility");
        var paint = looks.Paint(series.Element(X + "spPr"), Empty with { Fill = color, Line = kind is ChartVariant.Treemap or ChartVariant.Sunburst ? "FFFFFF" : null, LineWidth = 0.75 })!;
        var labels = series.Element(X + "dataLabels");
        var shown = labels?.Element(X + "visibility");
        var hierarchy = kind is ChartVariant.Treemap or ChartVariant.Sunburst;
        return new ChartSeriesLook
        {
            Paint = paint,
            Points = series.Elements(X + "dataPt").Where(p => p.Element(X + "spPr") is not null)
                .ToImmutableDictionary(p => (int?)p.Attribute("idx") ?? 0, p => looks.Paint(p.Element(X + "spPr"), paint)!),
            Format = (string?)data?.Element(X + "numDim")?.Element(X + "lvl")?.Attribute("formatCode"),
            Box = kind != ChartVariant.BoxWhisker ? null : new ChartBox(
                (string?)layout?.Element(X + "statistics")?.Attribute("quartileMethod") == "inclusive",
                Yes(visible, "meanLine", false),
                Yes(visible, "meanMarker", true),
                Yes(visible, "outliers", true),
                Yes(visible, "nonoutliers", false)),
            Labels = labels is null ? null : new ChartLabels
            {
                Value = Yes(shown, "value", !hierarchy),
                Category = Yes(shown, "categoryName", hierarchy),
                Series = Yes(shown, "seriesName", false),
                Place = (string?)labels.Attribute("pos") switch
                {
                    "ctr" => ChartLabelPlace.Center,
                    "inEnd" => ChartLabelPlace.InsideEnd,
                    "inBase" => ChartLabelPlace.InsideBase,
                    "outEnd" => ChartLabelPlace.OutsideEnd,
                    _ => ChartLabelPlace.Automatic,
                },
                Format = Yes(labels.Element(X + "numFmt"), "sourceLinked", false) ? null : (string?)labels.Element(X + "numFmt")?.Attribute("formatCode"),
                Separator = labels.Element(X + "separator")?.Value ?? ", ",
                Text = looks.Rich(labels.Element(X + "txPr"), kind is ChartVariant.Sunburst or ChartVariant.Funnel ? letter with { Color = "FFFFFF" } : letter),
            },
        };
    }

    /// <summary>El árbol de unos datos jerárquicos: el nivel de fuera es el último y las ramas van de mayor a menor.</summary>
    private static ImmutableArray<ChartBranch> Branches(XElement? data, ImmutableArray<double?> values)
    {
        var levels = data?.Element(X + "strDim")?.Elements(X + "lvl").Select(Level).Reverse().ToList() ?? [];
        ImmutableArray<ChartBranch> Split(List<int> rows, int level, int color)
        {
            if (level >= levels.Count)
            {
                return [];
            }

            var named = rows.Where(r => r < levels[level].Length && levels[level][r].Length > 0).GroupBy(r => levels[level][r]).ToList();
            return [.. named.Select((g, i) =>
            {
                var tone = level == 0 ? i : color;
                return new ChartBranch(g.Key, g.Sum(r => Math.Max(values.ElementAtOrDefault(r) ?? 0, 0)), tone, Split([.. g], level + 1, tone));
            }).OrderByDescending(b => b.Value)];
        }

        return Split([.. Enumerable.Range(0, values.Length)], 0, 0);
    }

    /// <summary>
    /// Los intervalos de un histograma con cuántos datos caen en cada uno. Sin ancho ni número, el ancho es el de la regla de
    /// Scott, como en Office.
    /// </summary>
    private static (ImmutableArray<string> Names, ImmutableArray<double?> Counts) Bins(ImmutableArray<double?> values, XElement? binning)
    {
        var numbers = values.OfType<double>().Order().ToList();
        if (numbers.Count == 0)
        {
            return ([], []);
        }

        double? Setting(string name) => double.TryParse((string?)(binning?.Element(X + name)?.Attribute("val") ?? binning?.Attribute(name)), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;
        double? Edge(string name) => double.TryParse((string?)binning?.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
        var (under, over) = (Edge("underflow"), Edge("overflow"));
        var (low, high) = (under ?? numbers[0], over ?? numbers[^1]);
        var mean = numbers.Average();
        var deviation = Math.Sqrt(numbers.Sum(v => (v - mean) * (v - mean)) / Math.Max(numbers.Count - 1, 1));
        var width = Setting("binSize") ?? (Setting("binCount") is { } wanted ? (high - low) / wanted : Significant(3.5 * deviation / Math.Cbrt(numbers.Count)));
        var count = width > 0 ? (int)Math.Clamp(Math.Ceiling(((high - low) / width) - 1e-9), 1, 500) : 1;
        width = width > 0 ? width : 1;

        // Por la derecha cerrados, salvo que se diga lo contrario; el primero incluye su principio.
        var leftClosed = (string?)binning?.Attribute("intervalClosed") == "l";
        var names = ImmutableArray.CreateBuilder<string>();
        var counts = ImmutableArray.CreateBuilder<double?>();
        string Show(double value) => Math.Round(value, 6).ToString("0.######", CultureInfo.CurrentCulture);
        if (under is { } floor)
        {
            names.Add((leftClosed ? "<" : "≤ ") + Show(floor));
            counts.Add(numbers.Count(v => leftClosed ? v < floor : v <= floor));
        }

        for (var i = 0; i < count; i++)
        {
            var (from, to) = (low + (i * width), low + ((i + 1) * width));
            var (first, last) = (i == 0 && under is null, i == count - 1 && over is null);
            names.Add((leftClosed || first ? "[" : "(") + Show(from) + ", " + Show(to) + (leftClosed && !last ? ")" : "]"));
            counts.Add(numbers.Count(v => leftClosed ? v >= from && (v < to || (last && v <= to)) : (v > from || (first && v >= from)) && v <= to));
        }

        if (over is { } roof)
        {
            names.Add((leftClosed ? "≥ " : "> ") + Show(roof));
            counts.Add(numbers.Count(v => leftClosed ? v >= roof : v > roof));
        }

        return (names.ToImmutable(), counts.ToImmutable());
    }

    /// <summary>El número con dos cifras significativas.</summary>
    private static double Significant(double value)
    {
        if (value <= 0)
        {
            return 0;
        }

        var unit = Math.Pow(10, Math.Floor(Math.Log10(value)) - 1);
        return Math.Round(value / unit) * unit;
    }

    private static (ImmutableArray<string> Names, ImmutableArray<double?> Totals) Totals(ImmutableArray<string> categories, ImmutableArray<double?> values, bool sorted)
    {
        var groups = categories.Select((c, i) => (Name: c, Value: values.ElementAtOrDefault(i) ?? 0)).GroupBy(c => c.Name).Select(g => (Name: g.Key, Value: g.Sum(v => v.Value))).ToList();
        groups = sorted ? [.. groups.OrderByDescending(g => g.Value)] : groups;
        return ([.. groups.Select(g => g.Name)], [.. groups.Select(g => (double?)g.Value)]);
    }
}
