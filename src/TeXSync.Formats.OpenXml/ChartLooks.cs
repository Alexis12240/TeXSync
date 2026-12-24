using System.Collections.Immutable;
using System.Globalization;
using System.Xml.Linq;
using TeXSync.Model;

namespace TeXSync.Formats.OpenXml;

/// <summary>
/// Lee cómo se ve un gráfico (<see cref="ChartLook"/>): lo que dice su parte y, donde calla, lo que pone Office según su
/// estilo (<c>c:style</c>, del 1 al 48) y el tema del documento.
/// </summary>
internal sealed class ChartLooks
{
    private static readonly XNamespace C = Charts.Uri;
    private static readonly XNamespace A = OfficeNames.Drawing;

    /// <summary>Tintes del negro de las series en los estilos grises.</summary>
    private static readonly double[] Grays = [0.885, 0.55, 0.78, 0.925, 0.7, 0.3];

    private readonly DrawingReader _drawing;
    private readonly DrawingStyles? _styles;
    private readonly IReadOnlyDictionary<string, string> _theme;
    private readonly int _style;
    private readonly bool _slide;
    private readonly ChartText _text;

    /// <summary>Grosor de la línea fina del tema: el de ejes y bordes. Las líneas de las series miden tres o cinco.</summary>
    private readonly double _thin;

    /// <param name="slide">Es de una presentación, donde un gráfico sin aspecto propio no lleva fondo ni borde.</param>
    public ChartLooks(XElement space, IReadOnlyDictionary<string, string> theme, DrawingStyles? styles, bool slide)
    {
        (_theme, _styles, _slide) = (theme, styles, slide);
        _drawing = new DrawingReader(theme, (_, _) => null, (_, shape) => shape, styles: styles);
        _style = Math.Clamp((int)(Measures.Integer((string?)space.Descendants(C + "style").FirstOrDefault()?.Attribute("val")) ?? 2), 1, 48);
        _thin = (DrawingReader.Emu(styles?.Lines.FirstOrDefault(), "w") ?? new Length(9525)).Points;
        _text = Text(space.Element(C + "txPr"), new ChartText(10, styles?.Minor, _style > 40 ? Theme("lt1") : null));
    }

    /// <summary>Fila de la tabla de estilos: 0 lisos, 1 con borde blanco, 2 degradados, 3 con sombra, 4 sobre gris y 5 sobre negro.</summary>
    private int Row => (_style - 1) / 8;

    /// <summary>El gris de ejes, cuadrícula y bordes: el color del texto a tres cuartos.</summary>
    private string Soft => DrawingColor.Mix("FFFFFF", Theme("dk1"), 0.75);

    private string Theme(string name) => _theme.GetValueOrDefault(name) ?? (name is "lt1" or "bg1" ? "FFFFFF" : "000000");

    private static string? Value(XElement? parent, string name) => (string?)parent?.Element(C + name)?.Attribute("val");

    private static double? Number(XElement? parent, string name) =>
        double.TryParse(Value(parent, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    /// <summary>Un sí o no; presente sin valor es un sí.</summary>
    private static bool Flag(XElement? parent, string name, bool missing) =>
        parent?.Element(C + name) is { } element ? (string?)element.Attribute("val") is not ("0" or "false") : missing;

    public ChartLook Read(XElement space, IReadOnlyList<XElement> groups, bool vary)
    {
        var chart = space.Element(C + "chart")!;
        var plot = chart.Element(C + "plotArea")!;
        var main = groups[0];
        var series = groups.SelectMany(g => g.Elements(C + "ser")).ToList();
        var axes = plot.Elements().Where(e => e.Name.LocalName is "catAx" or "valAx" or "dateAx" or "serAx").ToList();
        XElement? Axis(XElement group, bool values)
        {
            // Un grupo que no dice sus ejes usa los primeros.
            var ids = group.Elements(C + "axId").Select(a => (string?)a.Attribute("val")).ToList();
            var own = ids.Count == 0 ? axes.Take(2).ToList() : ids.Select(id => axes.Find(e => Value(e, "axId") == id)).OfType<XElement>().ToList();
            return values ? own.LastOrDefault(a => a.Name.LocalName == "valAx") : own.FirstOrDefault(a => a.Name.LocalName is "catAx" or "dateAx") ?? own.FirstOrDefault(a => a.Name.LocalName == "valAx");
        }

        var category = Axis(main, values: false);
        var values = Axis(main, values: true);
        var secondary = groups.Skip(1).FirstOrDefault(g => Axis(g, values: true) is { } other && other != values);
        var title = chart.Element(C + "title");
        var legend = chart.Element(C + "legend");
        var points = series.Select(s => Charts.Points(s.Element(C + "val") ?? s.Element(C + "yVal")).Length).DefaultIfEmpty(0).Max();
        var count = vary ? points : series.Count;
        var bars = main.Element(C + "upDownBars");
        var background = Paint(space.Element(C + "spPr"), Row == 5 ? Filled("000000") : Row == 4 ? Lined("FFFFFF", Soft) : _slide ? null : Lined("FFFFFF", Soft));
        return new ChartLook
        {
            Variant = main.Name.LocalName switch
            {
                "radarChart" => Value(main, "radarStyle") == "filled" ? ChartVariant.FilledRadar : ChartVariant.Radar,
                "bubbleChart" => ChartVariant.Bubble,
                "stockChart" => ChartVariant.Stock,
                "pie3DChart" => ChartVariant.SolidPie,
                _ => ChartVariant.None,
            },
            Background = background,
            Plot = Paint(plot.Element(C + "spPr"), Row == 5 ? Filled("3F3F3F") : Row == 4 ? Filled("E7E7E7") : null),
            PlotPlace = Place(plot.Element(C + "layout")),
            TitleText = TitleLetters(title),
            TitlePlace = Place(title?.Element(C + "layout")),
            TitleOver = Flag(title, "overlay", false),
            Legend = Value(legend, "legendPos") switch { "l" => ChartSide.Left, "t" => ChartSide.Top, "b" => ChartSide.Bottom, "tr" => ChartSide.Corner, _ => ChartSide.Right },
            LegendText = Text(legend?.Element(C + "txPr"), _text),
            LegendPlace = Place(legend?.Element(C + "layout")),
            LegendOver = Flag(legend, "overlay", false),
            LegendHidden = [.. (legend?.Elements(C + "legendEntry") ?? []).Where(e => Flag(e, "delete", false)).Select(e => (int)(Number(e, "idx") ?? -1))],
            Categories = ReadAxis(category, category?.Name.LocalName == "valAx" || main.Name.LocalName is not ("areaChart" or "area3DChart"), values),
            Values = ReadAxis(values, true, category),
            SecondValues = secondary is null ? null : ReadAxis(Axis(secondary, values: true), true, null),
            Series = [.. groups.SelectMany(g => g.Elements(C + "ser").Select(s => ReadSeries(s, g, series.IndexOf(s), count, vary, points, g != main, secondary is not null && Axis(g, values: true) != values)))],
            Palette = [.. Enumerable.Range(1, 6).Select(i => Theme("accent" + i))],
            CategoryFormat = series.Select(s => (s.Element(C + "cat") ?? s.Element(C + "xVal"))?.Descendants(C + "formatCode").FirstOrDefault()?.Value).FirstOrDefault(f => f is not null),
            Gap = (Number(main, "gapWidth") ?? 150) / 100,
            Overlap = (Number(main, "overlap") ?? 0) / 100,
            Hole = (Number(main, "holeSize") ?? 50) / 100,
            Start = Number(main, "firstSliceAng") ?? (main.Name.LocalName == "pie3DChart" ? Number(chart.Element(C + "view3D"), "rotY") ?? 0 : 0),
            Tilt = Number(chart.Element(C + "view3D"), "rotX") ?? 30,
            HighLow = main.Element(C + "hiLowLines") is { } lines ? Paint(lines.Element(C + "spPr"), Stroke("000000", _thin)) : null,
            UpBars = bars is null ? null : Paint(bars.Element(C + "upBars")?.Element(C + "spPr"), Lined("FFFFFF", "000000")),
            DownBars = bars is null ? null : Paint(bars.Element(C + "downBars")?.Element(C + "spPr"), Lined("000000", "000000")),
        };
    }

    private static Shape Empty { get; } = new(default, default, []) { Fill = null, Line = null };

    private static Shape Filled(string color) => Empty with { Fill = color };

    private static Shape Stroke(string color, double width) => Empty with { Line = color, LineWidth = width };

    private Shape Lined(string fill, string line) => Empty with { Fill = fill, Line = line, LineWidth = _thin };

    /// <summary>El aspecto de unas propiedades; lo que no dicen, el de <paramref name="automatic"/>.</summary>
    public Shape? Paint(XElement? properties, Shape? automatic)
    {
        if (properties is null || !properties.HasElements)
        {
            return automatic;
        }

        var read = _drawing.Look(properties);
        var line = properties.Element(A + "ln");
        var paint = automatic ?? Empty;
        if (properties.Elements().Any(e => e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal)))
        {
            paint = read with { Line = paint.Line, LineWidth = paint.LineWidth };
        }

        if (line is not null)
        {
            var colored = line.Elements().Any(e => e.Name.LocalName.EndsWith("Fill", StringComparison.Ordinal));
            paint = paint with
            {
                Line = colored ? read.Line : paint.Line ?? "000000",
                LineOpacity = read.LineOpacity,
                LineGradient = read.LineGradient,
                LineWidth = line.Attribute("w") is null ? paint.LineWidth : read.LineWidth,
                Dash = read.Dash,
                RoundJoin = read.RoundJoin,
            };
        }

        return paint with { Effects = read.Effects };
    }

    /// <summary>La letra de unas propiedades de texto sobre la heredada.</summary>
    public ChartText Text(XElement? properties, ChartText inherited)
    {
        var paragraph = properties?.Element(A + "p") ?? properties?.Descendants(A + "p").FirstOrDefault();
        var text = Letters(paragraph?.Element(A + "pPr")?.Element(A + "defRPr"), inherited);
        var angle = Measures.Integer((string?)properties?.Element(A + "bodyPr")?.Attribute("rot"));
        var vertical = (string?)properties?.Element(A + "bodyPr")?.Attribute("vert");
        return text with { Angle = vertical switch { "vert" => 90, "vert270" => -90, _ => angle is null or <= -60_000_000 ? inherited.Angle : angle / 60_000.0 } };
    }

    /// <summary>La letra de un texto escrito a mano: la de sus propiedades y, encima, la de su primer trozo.</summary>
    public ChartText Rich(XElement? text, ChartText inherited) =>
        Letters(text?.Descendants(A + "r").FirstOrDefault()?.Element(A + "rPr"), Text(text, inherited));

    private ChartText Letters(XElement? run, ChartText inherited)
    {
        if (run is null)
        {
            return inherited;
        }

        var latin = (string?)run.Element(A + "latin")?.Attribute("typeface");
        return inherited with
        {
            Size = (Measures.Integer((string?)run.Attribute("sz")) ?? (long)(inherited.Size * 100)) / 100.0,
            Bold = run.Attribute("b") is { } bold ? (string)bold is "1" or "true" : inherited.Bold,
            Italic = run.Attribute("i") is { } italic ? (string)italic is "1" or "true" : inherited.Italic,
            Color = _drawing.Color(run.Element(A + "solidFill")?.Elements().FirstOrDefault()) ?? inherited.Color,
            Font = latin switch { null or "" => inherited.Font, "+mn-lt" => _styles?.Minor, "+mj-lt" => _styles?.Major, _ => latin },
        };
    }

    /// <summary>La letra de un título: el automático va en negrita y un quinto mayor que el resto; el escrito, a 18 puntos si no dice otra cosa.</summary>
    private ChartText TitleLetters(XElement? title)
    {
        if (title?.Element(C + "tx")?.Element(C + "rich") is { } rich)
        {
            return Rich(rich, _text with { Size = 18, Angle = null });
        }

        return Text(title?.Element(C + "txPr"), _text with { Size = Math.Round(_text.Size * 1.2, 1), Bold = true, Angle = null });
    }

    private static ChartPlace? Place(XElement? layout)
    {
        var manual = layout?.Element(C + "manualLayout");
        return Number(manual, "x") is { } x && Number(manual, "y") is { } y
            ? new ChartPlace(x, y, Number(manual, "w") ?? 0, Number(manual, "h") ?? 0) { Inner = Value(manual, "layoutTarget") == "inner" }
            : null;
    }

    private static ChartTicks Ticks(string? value, ChartTicks missing) => value switch { "none" => ChartTicks.None, "in" => ChartTicks.In, "out" => ChartTicks.Out, "cross" => ChartTicks.Cross, _ => missing };

    /// <param name="between">Si las categorías van entre las rayas cuando el otro eje no lo dice.</param>
    /// <param name="crossing">El eje que lo corta, que es quien dice por dónde.</param>
    private ChartAxis ReadAxis(XElement? axis, bool between, XElement? crossing)
    {
        if (axis is null)
        {
            return new ChartAxis { Deleted = true, Text = _text };
        }

        var scaling = axis.Element(C + "scaling");
        var line = Stroke(_style > 32 ? "000000" : Soft, _thin);
        var title = axis.Element(C + "title");
        var format = axis.Element(C + "numFmt");
        var units = Value(axis.Element(C + "dispUnits"), "builtInUnit") switch
        {
            "hundreds" => 1e2,
            "thousands" => 1e3,
            "tenThousands" => 1e4,
            "hundredThousands" => 1e5,
            "millions" => 1e6,
            "tenMillions" => 1e7,
            "hundredMillions" => 1e8,
            "billions" => 1e9,
            "trillions" => 1e12,
            _ => Number(axis.Element(C + "dispUnits"), "custUnit") ?? 1,
        };
        return new ChartAxis
        {
            Deleted = Flag(axis, "delete", false),
            Min = Number(scaling, "min"),
            Max = Number(scaling, "max"),
            Step = Number(axis, "majorUnit"),
            Reversed = Value(scaling, "orientation") == "maxMin",
            Logarithm = Number(scaling, "logBase") ?? 0,
            Format = (string?)format?.Attribute("sourceLinked") is "1" or "true" ? null : (string?)format?.Attribute("formatCode"),
            Labels = Value(axis, "tickLblPos") switch { "none" => ChartAxisLabels.None, "low" => ChartAxisLabels.Low, "high" => ChartAxisLabels.High, _ => ChartAxisLabels.NextTo },
            Ticks = Ticks(Value(axis, "majorTickMark"), ChartTicks.Cross),
            Title = title is null ? null : string.Concat(title.Descendants(A + "t").Select(t => t.Value)) is { Length: > 0 } text ? text : null,
            TitleText = TitleLetters(title),
            Text = Text(axis.Element(C + "txPr"), _text),
            Line = Paint(axis.Element(C + "spPr"), line),
            Grid = axis.Element(C + "majorGridlines") is { } grid ? Paint(grid.Element(C + "spPr"), line) : null,
            MinorGrid = axis.Element(C + "minorGridlines") is { } minor ? Paint(minor.Element(C + "spPr"), line) : null,
            Crosses = Number(crossing, "crossesAt") ?? (Value(crossing, "crosses") == "min" ? double.NegativeInfinity : null),
            CrossesAtEnd = Value(crossing, "crosses") == "max",
            Between = Value(crossing, "crossBetween") is { } cross ? cross == "between" : between,
            LabelEvery = (int)(Number(axis, "tickLblSkip") ?? 0),
            Unit = units,
        };
    }

    /// <summary>
    /// El color automático de la serie (o el sector) <paramref name="index"/> de <paramref name="count"/>: en los estilos de
    /// un color, de su tono más oscuro al más claro; en los de varios, los seis del tema y luego los mismos oscurecidos y aclarados.
    /// </summary>
    private string Automatic(int index, int count)
    {
        var column = (_style - 1) % 8;
        if (column == 0)
        {
            return DrawingColor.Mix("FFFFFF", Theme("dk1"), Grays[index % 6]);
        }

        var colorful = column == 1;
        var cycles = colorful ? ((count - 1) / 6) + 1 : count;
        var at = (((colorful ? index / 6 : index) + 1.0) / (cycles + 1.0) * 1.4) - 0.7;
        var color = Theme("accent" + (colorful ? (index % 6) + 1 : column - 1));
        return Math.Abs(at) < 1e-9 ? color : at < 0 ? DrawingColor.Mix("000000", color, 1 + at) : DrawingColor.Mix("FFFFFF", color, 1 - at);
    }

    /// <summary>Relleno automático de una barra o un sector.</summary>
    private Shape Solid(string color)
    {
        var shape = Row is 2 or 3 or 5 && _styles?.Fill(3) is { } themed ? _drawing.Look(new XElement(A + "spPr", themed), color) : Filled(color);
        return shape with { Line = Row switch { 1 => "FFFFFF", 4 => DrawingColor.Mix("000000", color, 0.5), _ => null }, LineWidth = _thin, Dash = LineDash.Solid };
    }

    private ChartSeriesLook ReadSeries(XElement series, XElement group, int index, int count, bool vary, int points, bool other, bool secondary)
    {
        var name = group.Name.LocalName;
        var number = (int)(Number(series, "idx") ?? index);
        var color = Automatic(number, Math.Max(count, vary ? 0 : number + 1));
        var strokes = name is "lineChart" or "line3DChart" or "stockChart" or "scatterChart" || (name == "radarChart" && Value(group, "radarStyle") != "filled");
        var automatic = strokes ? Stroke(color, _thin * (Row == 0 ? 3 : 5)) : Solid(color);
        if (name == "scatterChart" && Value(group, "scatterStyle") is "none" or "marker")
        {
            automatic = Empty;
        }

        var paint = Paint(series.Element(C + "spPr"), automatic)!;
        var marker = series.Element(C + "marker");
        var symbol = Value(marker, "symbol") switch
        {
            "none" => ChartMarker.None,
            "circle" => ChartMarker.Circle,
            "square" => ChartMarker.Square,
            "diamond" => ChartMarker.Diamond,
            "triangle" => ChartMarker.Triangle,
            "x" => ChartMarker.Cross,
            "star" => ChartMarker.Star,
            "plus" => ChartMarker.Plus,
            "dot" => ChartMarker.Dot,
            "dash" => ChartMarker.Dash,
            _ => name switch
            {
                "scatterChart" or "stockChart" => (ChartMarker)((number % 9) + 1),
                "lineChart" when Flag(group, "marker", false) => (ChartMarker)((number % 9) + 1),
                "radarChart" when Value(group, "radarStyle") == "marker" => (ChartMarker)((number % 9) + 1),
                _ => ChartMarker.None,
            },
        };
        var fills = ImmutableDictionary.CreateBuilder<int, Shape>();
        if (vary && !strokes)
        {
            for (var i = 0; i < points; i++)
            {
                fills[i] = Paint(series.Element(C + "spPr"), Solid(Automatic(i, points)))!;
            }
        }

        var explosions = ImmutableDictionary.CreateBuilder<int, double>();
        explosions[-1] = (Number(series, "explosion") ?? 0) / 100;
        foreach (var point in series.Elements(C + "dPt"))
        {
            var at = (int)(Number(point, "idx") ?? 0);
            fills[at] = Paint(point.Element(C + "spPr"), fills.GetValueOrDefault(at) ?? paint)!;
            explosions[at] = (Number(point, "explosion") ?? (explosions[-1] * 100)) / 100;
        }

        return new ChartSeriesLook
        {
            Kind = other ? Charts.KindOf(group) is ChartKind.Column && Value(group, "barDir") == "bar" ? ChartKind.Bar : Charts.KindOf(group) : null,
            Secondary = secondary,
            Paint = paint,
            Marker = symbol,
            MarkerSize = Number(marker, "size") ?? 5,
            MarkerPaint = Paint(marker?.Element(C + "spPr"), Empty with { Fill = strokes ? paint.Line ?? color : color, Line = strokes ? paint.Line ?? color : color, LineWidth = _thin }),
            Smooth = strokes && Flag(series, "smooth", name is "lineChart" or "scatterChart" or "stockChart"),
            Inverted = Flag(series, "invertIfNegative", name == "barChart"),
            Points = fills.ToImmutable(),
            Explosions = explosions.ToImmutable(),
            Labels = ReadLabels(series.Element(C + "dLbls") ?? group.Element(C + "dLbls")),
            Format = (series.Element(C + "val") ?? series.Element(C + "yVal"))?.Descendants(C + "formatCode").FirstOrDefault()?.Value,
            X = series.Element(C + "xVal") is { } x ? Numbers(x) : [],
            Sizes = series.Element(C + "bubbleSize") is { } sizes ? Numbers(sizes) : [],
        };
    }

    private static ImmutableArray<double?> Numbers(XElement data) =>
        [.. Charts.Points(data).Select((v, i) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : data.Element(C + "strRef") is null ? (double?)null : i + 1)];

    private ChartLabels? ReadLabels(XElement? labels)
    {
        if (labels is null || Flag(labels, "delete", false))
        {
            return null;
        }

        var all = One(labels, _text);
        var points = ImmutableDictionary.CreateBuilder<int, ChartLabels?>();
        foreach (var label in labels.Elements(C + "dLbl"))
        {
            points[(int)(Number(label, "idx") ?? 0)] = Flag(label, "delete", false) ? null : One(label, all.Text);
        }

        all = all with { Points = points.ToImmutable() };
        return all.Shown || points.Values.Any(p => p is not null) ? all : null;

        ChartLabels One(XElement label, ChartText inherited)
        {
            var format = label.Element(C + "numFmt");
            var rich = label.Element(C + "tx")?.Element(C + "rich");
            var place = Place(label.Element(C + "layout"));
            return new ChartLabels
            {
                Value = Flag(label, "showVal", false),
                Category = Flag(label, "showCatName", false),
                Series = Flag(label, "showSerName", false),
                Percent = Flag(label, "showPercent", false),
                Place = Value(label, "dLblPos") switch
                {
                    "outEnd" => ChartLabelPlace.OutsideEnd,
                    "inEnd" => ChartLabelPlace.InsideEnd,
                    "inBase" => ChartLabelPlace.InsideBase,
                    "ctr" => ChartLabelPlace.Center,
                    "t" => ChartLabelPlace.Above,
                    "b" => ChartLabelPlace.Below,
                    "l" => ChartLabelPlace.Left,
                    "r" => ChartLabelPlace.Right,
                    _ => ChartLabelPlace.Automatic,
                },
                Format = (string?)format?.Attribute("sourceLinked") is "1" or "true" ? null : (string?)format?.Attribute("formatCode"),
                Separator = label.Element(C + "separator")?.Value ?? (Flag(label, "showPercent", false) ? "\n" : ", "),
                Text = Text(label.Element(C + "txPr") ?? rich, inherited),
                Own = rich is null ? null : string.Join('\n', rich.Elements(A + "p").Select(p => string.Concat(p.Descendants(A + "t").Select(t => t.Value)))),
                Shift = place is { } moved ? (moved.X, moved.Y) : default,
            };
        }
    }
}
