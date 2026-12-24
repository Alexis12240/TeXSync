using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Dibuja un gráfico como Office: su fondo, el título arriba, la leyenda a un lado y los datos en lo que queda. Todo se mide
/// en puntos desde la esquina del gráfico; las distancias son las que usa Office, medidas en sus PDF.
/// </summary>
internal sealed partial class ChartPainter
{
    /// <summary>Largo de la raya de una serie de líneas en la leyenda.</summary>
    private const double KeyLine = 19.2;

    private static readonly Shape Bare = new(default, default, []) { Fill = null, Line = null };

    private static readonly Shape NewLine = Bare with { Line = "868686", LineWidth = 0.75 };

    /// <summary>Un gráfico que aún no se ha guardado se ve como lo escribe TeXSync y lo abre Office.</summary>
    private static readonly ChartLook New = new()
    {
        Background = NewLine with { Fill = "FFFFFF" },
        Legend = ChartSide.Bottom,
        Categories = new ChartAxis { Ticks = ChartTicks.None, Line = NewLine },
        Values = new ChartAxis { Ticks = ChartTicks.None, Line = NewLine, Grid = NewLine },
        Palette = ["3E7CB1", "E07A3F", "7A9E4B", "C9A227", "8E5EA2", "3FA7A0", "C0504D", "5A6B7B"],
        Gap = 2.19,
        Overlap = -0.27,
    };

    private readonly DrawingContext _context;
    private readonly Chart _chart;
    private readonly ChartLook _look;
    private readonly ChartSeriesLook[] _series;
    private readonly double _width;
    private readonly double _height;

    /// <summary>Etiquetas de los datos, que van sobre todo lo demás.</summary>
    private readonly List<Action> _labels = [];

    public ChartPainter(DrawingContext context, Chart chart, double width, double height)
    {
        (_context, _chart, _width, _height) = (context, chart, width, height);
        _look = chart.Look ?? New with
        {
            Kind = chart.Kind,
            Gap = chart.Stacked ? 1.5 : New.Gap,
            Overlap = chart.Stacked ? 1 : New.Overlap,
            Hole = 0.75,
        };
        if (_look.Kind != chart.Kind)
        {
            // Cambió de clase desde que se leyó: los ejes y las letras siguen; las series, solo con su color.
            _look = _look with { Kind = chart.Kind, Variant = ChartVariant.None };
            _series = [.. chart.Series.Select((s, i) => Plain(i, s.Color ?? _look.Series.ElementAtOrDefault(i)?.Paint.Fill ?? _look.Series.ElementAtOrDefault(i)?.Paint.Line))];
        }
        else
        {
            _series = [.. chart.Series.Select((s, i) => i < _look.Series.Length ? _look.Series[i] : Plain(i, s.Color))];
        }
    }

    /// <summary>De los gráficos de 2016, que Office compone con otras distancias.</summary>
    private bool Extended => _look.Variant >= ChartVariant.Waterfall;

    /// <summary>Aire entre el borde del gráfico y lo que lleva dentro.</summary>
    private double Edge => Extended ? 5 : 6.5;

    /// <summary>Aire entre el área de trazado y el borde o la leyenda.</summary>
    private double Air => Extended ? 6.6 : 11.1;

    /// <summary>Lo que se separa una etiqueta de su eje, en fracciones de su letra, a los lados.</summary>
    private double Beside => Extended ? 0.69 : 0.925;

    /// <summary>Y abajo.</summary>
    private double Under => Extended ? 0.78 : 0.63;

    private bool Round => _chart.Kind is ChartKind.Pie or ChartKind.Doughnut;

    /// <summary>Los colores van por categoría: cada una tiene su entrada en la leyenda.</summary>
    private bool ByCategory => Round || (_chart.Series.Length == 1 && !_series[0].Points.IsEmpty && _look.Variant != ChartVariant.Waterfall && _series[0].Points.Count >= _chart.Categories.Length && Stroked(0) is false
        && _series[0].Points.Values.Select(p => p.Fill).Distinct().Count() > 1);

    private ChartSeriesLook Plain(int index, string? color)
    {
        color ??= PaletteAt(index);
        return new ChartSeriesLook
        {
            Paint = _chart.Kind switch
            {
                ChartKind.Line => Bare with { Line = color, LineWidth = 2.25, RoundJoin = true },
                ChartKind.Scatter => Bare,
                _ => Bare with { Fill = color },
            },
            Marker = _chart.Kind == ChartKind.Scatter ? ChartMarker.Circle : ChartMarker.None,
            MarkerPaint = Bare with { Fill = color, Line = color, LineWidth = 0.75 },
        };
    }

    private string PaletteAt(int index)
    {
        var palette = _look.Palette.IsEmpty ? New.Palette : _look.Palette;
        return palette[index % palette.Length];
    }

    private ChartKind KindOf(int series) => _series[series].Kind ?? _chart.Kind;

    /// <summary>La serie es una línea y no una superficie.</summary>
    private bool Stroked(int series) => KindOf(series) is ChartKind.Line or ChartKind.Scatter && _look.Variant is not (ChartVariant.FilledRadar or ChartVariant.Bubble);

    /// <summary>El aspecto de un dato: el suyo si lo tiene.</summary>
    private Shape PaintOf(int series, int point) =>
        _series[series].Points.TryGetValue(point, out var own) ? own
        : Round && _chart.Kind is ChartKind.Pie or ChartKind.Doughnut && (_chart.VaryColors || _chart.Series.Length == 1) && _chart.Look?.Kind != _chart.Kind ? Bare with { Fill = PaletteAt(point), Line = "FFFFFF", LineWidth = 0.75 }
        : _series[series].Paint;

    public void Draw()
    {
        var all = new Rect(0, 0, _width, _height);
        if (_look.Background is { } background)
        {
            Fill(background, all);
        }

        var top = DrawTitle();
        var area = _chart.Legend ? DrawLegend(top) : new Rect(Edge, top + 5, Math.Max(_width - Edge - Air, 1), Math.Max(_height - top - 5 - Edge, 1));
        if (_chart.Series.IsEmpty && _look.Branches.IsEmpty)
        {
            return;
        }

        switch (_look.Variant)
        {
            case ChartVariant.Radar or ChartVariant.FilledRadar:
                DrawRadar(area);
                break;
            case ChartVariant.Funnel:
                DrawFunnel(area);
                break;
            case ChartVariant.Treemap:
                DrawTreemap(area);
                break;
            case ChartVariant.Sunburst:
                DrawSunburst(area);
                break;
            default:
                if (Round)
                {
                    DrawRound(area);
                }
                else
                {
                    DrawAxes(area);
                }

                break;
        }

        _labels.ForEach(draw => draw());
        if (_look.Background is { Line: not null } framed)
        {
            // El borde va sobre lo de dentro.
            Fill(framed with { Fill = null, Gradient = null, Pattern = null }, all);
        }
    }

    private static FormattedText Text(string text, ChartText style, double? width = null)
    {
        var made = new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(OfficeFonts.Family(style.Font ?? "Calibri", "Carlito"), style.Italic ? FontStyle.Italic : FontStyle.Normal, style.Bold ? FontWeight.Bold : FontWeight.Normal),
            Math.Max(style.Size, 1),
            Units.Brush(style.Color ?? "000000"));
        if (width is { } limit)
        {
            made.MaxTextWidth = Math.Max(limit, 1);
            made.TextAlignment = TextAlignment.Center;
        }

        return made;
    }

    /// <summary>Alto de una línea de esa letra.</summary>
    private static double LineHeight(ChartText style) => Text("0", style).Height;

    /// <summary>Escribe un texto centrado en un punto y girado.</summary>
    private void Write(FormattedText text, Point center, double angle = 0)
    {
        var width = double.IsFinite(text.MaxTextWidth) && text.MaxTextWidth > 0 ? text.MaxTextWidth : text.Width;
        using (_context.PushTransform(Matrix.CreateRotation(angle * Math.PI / 180) * Matrix.CreateTranslation(center.X, center.Y)))
        {
            _context.DrawText(text, new Point(-width / 2, -text.Height / 2));
        }
    }

    private static Pen? PenOf(Shape paint) => ShapeBrushes.Pen(paint) is { } pen
        ? new Pen(pen.Brush, pen.Thickness * 72 / 96, pen.DashStyle, pen.LineCap, pen.LineJoin)
        : null;

    private void Fill(Shape paint, Rect box) => Fill(paint, box, new RectangleGeometry(box));

    /// <summary>Rellena y traza un contorno; <paramref name="box"/> es la caja a la que se refiere su degradado.</summary>
    private void Fill(Shape paint, Rect box, Geometry outline)
    {
        var brush = ShapeBrushes.Fill(paint with { Width = Length.FromPoints(Math.Max(box.Width, 0.1)), Height = Length.FromPoints(Math.Max(box.Height, 0.1)) }, _ => null);
        _context.DrawGeometry(brush is null ? null : ShapeBrushes.OnBox(brush, box, outline.Bounds), PenOf(paint), outline);
    }

    private void Stroke(Shape? paint, Point from, Point to)
    {
        if (paint is not null && PenOf(paint) is { } pen)
        {
            _context.DrawLine(pen, from, to);
        }
    }

    private static StreamGeometry Polygon(List<Point> points, bool closed = true)
    {
        var geometry = new StreamGeometry();
        using var figure = geometry.Open();
        figure.BeginFigure(points[0], closed);
        foreach (var point in points.Skip(1))
        {
            figure.LineTo(point);
        }

        figure.EndFigure(closed);
        return geometry;
    }

    /// <summary>Escribe el título y devuelve dónde acaba; 0 si no hay o va sobre el gráfico.</summary>
    private double DrawTitle()
    {
        if (_chart.Title is not { Length: > 0 } title)
        {
            return 0;
        }

        var text = Text(title, _look.TitleText, _width * 0.8);
        if (_look.TitlePlace is { } place)
        {
            text.MaxTextWidth = double.PositiveInfinity;
            text.TextAlignment = TextAlignment.Left;
            _context.DrawText(text, new Point(place.X * _width, place.Y * _height));
        }
        else
        {
            Write(text, new Point(_width / 2, 8 + (text.Height / 2)));
        }

        return _look.TitleOver ? 0 : 8 + text.Height + 1;
    }

    /// <summary>Dibuja la leyenda y devuelve lo que queda para el trazado y las etiquetas de los ejes.</summary>
    private Rect DrawLegend(double top)
    {
        var style = _look.LegendText;
        var size = style.Size;
        var free = new Rect(Edge, top + 5, Math.Max(_width - Edge - Air, 1), Math.Max(_height - top - 5 - Edge, 1));
        var entries = Entries();
        if (entries.Count == 0)
        {
            return free;
        }

        var lines = entries.Exists(e => e.Line);
        var key = lines ? KeyLine + (0.22 * size) : 0.8 * size;
        var pitch = 1.805 * size;
        var side = _look.Legend;
        var rows = new List<List<(FormattedText Text, Action<Rect> Key)>>();
        double width, height;
        if (side is ChartSide.Top or ChartSide.Bottom)
        {
            var limit = (_look.LegendPlace is { Width: > 0 } wide ? wide.Width : 0.95) * _width;
            var used = 0.0;
            foreach (var (name, _, draw) in _chart.Kind == ChartKind.Bar && Reversed() ? Enumerable.Reverse(entries) : entries)
            {
                var text = Text(name, style);
                var taken = key + text.Width + 8.8;
                if (rows.Count == 0 || (used + taken - 8.8 > limit && rows[^1].Count > 0))
                {
                    rows.Add([]);
                    used = 0;
                }

                rows[^1].Add((text, draw));
                used += taken;
            }

            width = rows.Max(r => r.Sum(e => key + e.Text.Width + 8.8) - 8.8);
            height = rows.Count * pitch;
        }
        else
        {
            var limit = (_look.LegendPlace is { Width: > 0 } wide ? wide.Width * _width : _width / 3) - key - 8;
            foreach (var (name, _, draw) in Reversed() ? Enumerable.Reverse(entries) : entries)
            {
                var text = Text(name, style);
                if (text.Width > limit)
                {
                    text = Text(name, style, limit);
                    text.TextAlignment = TextAlignment.Left;
                }

                rows.Add([(text, draw)]);
            }

            width = key + rows.Max(r => r[0].Text.Width);
            height = rows.Sum(r => r[0].Text.Height - LineHeight(style) + pitch);
        }

        var middle = (top + _height) / 2;
        var inside = 2.2 + (0.27 * size);
        var (x, y) = side switch
        {
            ChartSide.Top => ((_width - width) / 2, top + 6.1),
            ChartSide.Bottom => ((_width - width) / 2, _height - 6 - height),
            ChartSide.Left => (Air, middle - (height / 2)),
            ChartSide.Corner => (_width - 10 - width, top + 6.1),
            _ => (_width - 10 - width, middle - (height / 2)),
        };
        if (_look.LegendPlace is { } place)
        {
            (x, y) = ((place.X * _width) + inside, place.Y * _height);
        }

        var at = y;
        foreach (var row in rows)
        {
            var left = side is ChartSide.Top or ChartSide.Bottom ? x + ((width - (row.Sum(e => key + e.Text.Width + 8.8) - 8.8)) / 2) : x;
            var tall = row.Max(e => e.Text.Height);
            var line = LineHeight(style);
            foreach (var (text, draw) in row)
            {
                var firstLine = at + (pitch / 2);
                draw(new Rect(left, firstLine - (0.275 * size), lines ? KeyLine : 0.55 * size, 0.55 * size));
                _context.DrawText(text, new Point(left + key, firstLine - (line / 2)));
                left += key + text.Width + 8.8;
            }

            at += tall - line + pitch;
        }

        if (_look.LegendOver)
        {
            return free;
        }

        switch (side)
        {
            case ChartSide.Top:
                var below = y + height + 5;
                return new Rect(free.X, below, free.Width, Math.Max(_height - below - Edge, 1));
            case ChartSide.Bottom:
                return new Rect(free.X, free.Y, free.Width, Math.Max(y - Edge - free.Y, 1));
            case ChartSide.Left:
                var from = x + width + Air;
                return new Rect(from, free.Y, Math.Max(_width - Air - from, 1), free.Height);
            default:
                return new Rect(free.X, free.Y, Math.Max(x - inside - Air - free.X, 1), free.Height);
        }
    }

    /// <summary>Las series van en el orden en que se ven: al revés si son barras horizontales o, en una columna, si se apilan hacia arriba.</summary>
    private bool Reversed() => !ByCategory && _chart.Kind switch
    {
        ChartKind.Bar => !_chart.Stacked && !_look.Categories.Reversed,
        ChartKind.Column or ChartKind.Area or ChartKind.Line => _chart.Stacked && _look.Variant == ChartVariant.None,
        _ => false,
    };

    private List<(string Name, bool Line, Action<Rect> Key)> Entries()
    {
        var entries = new List<(string Name, bool Line, Action<Rect> Key)>();
        if (_look.Variant == ChartVariant.Waterfall)
        {
            string[] names = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? ["Aumento", "Disminución", "Total"] : ["Increase", "Decrease", "Total"];
            for (var i = 0; i < names.Length; i++)
            {
                var color = PaletteAt(i);
                entries.Add((names[i], false, box => Fill(Bare with { Fill = color }, box)));
            }

            return entries;
        }

        if (!_look.Branches.IsEmpty)
        {
            foreach (var branch in _look.Branches)
            {
                entries.Add((branch.Name, false, box => Fill(Bare with { Fill = PaletteAt(branch.Color) }, box)));
            }

            return entries;
        }

        if (ByCategory)
        {
            for (var i = 0; i < _chart.Categories.Length; i++)
            {
                var point = i;
                if (!_look.LegendHidden.Contains(i))
                {
                    entries.Add((CategoryAt(i), false, box => Fill(PaintOf(0, point), box)));
                }
            }

            return entries;
        }

        for (var i = 0; i < _chart.Series.Length; i++)
        {
            var series = i;
            if (_look.LegendHidden.Contains(i) || _look.Variant == ChartVariant.Pareto)
            {
                continue;
            }

            var stroked = Stroked(i);
            entries.Add((_chart.Series[i].Name, stroked, box =>
            {
                if (!stroked)
                {
                    Fill(_series[series].Paint, box);
                    return;
                }

                Stroke(_series[series].Paint, new Point(box.X, box.Center.Y), new Point(box.Right, box.Center.Y));
                Mark(_series[series], _series[series].MarkerPaint, box.Center);
            }));
        }

        return entries;
    }

    /// <summary>El nombre de una categoría; si es un número (una fecha), con su formato.</summary>
    private string CategoryAt(int index)
    {
        var name = _chart.Categories.ElementAtOrDefault(index) ?? string.Empty;
        return (_look.Categories.Format ?? _look.CategoryFormat) is { } format && double.TryParse(name, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? CellFormat.Format(value, format, CultureInfo.CurrentCulture)
            : name;
    }

    /// <summary>Dibuja el marcador de una serie en un punto.</summary>
    private void Mark(ChartSeriesLook look, Shape? paint, Point at)
    {
        if (look.Marker == ChartMarker.None || paint is null)
        {
            return;
        }

        var r = look.MarkerSize / 2;
        Point P(double x, double y) => new(at.X + (x * r), at.Y + (y * r));
        var box = new Rect(P(-1, -1), P(1, 1));
        switch (look.Marker)
        {
            case ChartMarker.Circle:
                Fill(paint, box, new EllipseGeometry(box));
                break;
            case ChartMarker.Square:
                Fill(paint, box);
                break;
            case ChartMarker.Diamond:
                Fill(paint, box, Polygon([P(0, -1), P(1, 0), P(0, 1), P(-1, 0)]));
                break;
            case ChartMarker.Triangle:
                Fill(paint, box, Polygon([P(0, -1), P(1, 1), P(-1, 1)]));
                break;
            case ChartMarker.Dash:
                Fill(paint, new Rect(P(-1, -0.3), P(1, 0.3)));
                break;
            case ChartMarker.Dot:
                Fill(paint, new Rect(P(0, -0.3), P(1, 0.3)));
                break;
            default:
                if (look.Marker != ChartMarker.Plus)
                {
                    Stroke(paint, P(-1, -1), P(1, 1));
                    Stroke(paint, P(-1, 1), P(1, -1));
                }

                if (look.Marker != ChartMarker.Cross)
                {
                    Stroke(paint, P(0, -1), P(0, 1));
                }

                if (look.Marker == ChartMarker.Plus)
                {
                    Stroke(paint, P(-1, 0), P(1, 0));
                }

                break;
        }
    }

    /// <summary>La etiqueta de un dato ya compuesta, o <c>null</c> si no lleva.</summary>
    private (FormattedText Text, ChartLabels Look)? LabelOf(int series, int point, double share = 0)
    {
        if (_series[series].Labels is not { } labels)
        {
            return null;
        }

        var look = labels.Points.TryGetValue(point, out var own) ? own : labels;
        if (look is not { Shown: true })
        {
            return null;
        }

        var parts = new List<string>();
        if (look.Series)
        {
            parts.Add(_chart.Series[series].Name);
        }

        if (look.Category)
        {
            parts.Add(CategoryAt(point));
        }

        if (look.Value)
        {
            if (_chart.Series[series].Values.ElementAtOrDefault(point) is not { } value)
            {
                return null;
            }

            parts.Add(CellFormat.Format(value, look.Format is { } format && !look.Percent ? format : _series[series].Format, CultureInfo.CurrentCulture));
        }

        if (look.Percent)
        {
            parts.Add(CellFormat.Format(share, look.Format is null or "General" ? "0%" : look.Format, CultureInfo.CurrentCulture));
        }

        var text = look.Own ?? string.Join(look.Separator, parts);
        return text.Length == 0 ? null : (Text(text, look.Text, Round ? _width / 4 : null), look);
    }

    private void Label(FormattedText text, ChartLabels look, Point center) =>
        _labels.Add(() => Write(text, new Point(center.X + (look.Shift.X * _width), center.Y + (look.Shift.Y * _height)), look.Text.Angle ?? 0));
}
