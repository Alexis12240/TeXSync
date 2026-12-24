using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Los datos de un gráfico con ejes: barras, áreas, líneas, puntos, burbujas y rangos bursátiles.</summary>
internal sealed partial class ChartPainter
{
    private void DrawData()
    {
        // Las áreas van detrás, luego las barras y encima las líneas y los puntos.
        foreach (var secondary in new[] { false, true })
        {
            var mine = Enumerable.Range(0, _series.Length).Where(s => _series[s].Secondary == secondary).ToList();
            mine.Where(s => KindOf(s) == ChartKind.Area).ToList().ForEach(DrawArea);
            DrawBars([.. mine.Where(s => KindOf(s) is ChartKind.Column or ChartKind.Bar)]);
        }

        DrawRanges();
        for (var s = 0; s < _series.Length; s++)
        {
            if (KindOf(s) is ChartKind.Line or ChartKind.Scatter)
            {
                DrawLine(s);
            }
        }
    }

    /// <summary>Principio y ancho, en fracciones del eje, de la barra número <paramref name="index"/> del grupo de una categoría.</summary>
    private (double At, double Width) BarSlot(int point, int index, int count)
    {
        var band = 1.0 / _count;
        var width = band / (count - ((count - 1) * _look.Overlap) + _look.Gap);
        return ((band * point) + (width * _look.Gap / 2) + (index * width * (1 - _look.Overlap)), width);
    }

    private void DrawBars(List<int> group)
    {
        if (group.Count == 0)
        {
            return;
        }

        var falling = _look.Variant == ChartVariant.Waterfall;
        var stacked = Stacks(group[0]);
        for (var i = 0; i < group.Count; i++)
        {
            var series = group[i];
            Point? before = null;
            for (var p = 0; p < _chart.Series[series].Values.Length; p++)
            {
                if (Span(series, p) is not { } span)
                {
                    continue;
                }

                var (at, width) = BarSlot(p, stacked ? 0 : i, stacked ? 1 : group.Count);
                var floor = stacked || falling ? Up(series, span.From) : Crossing();
                var top = Up(series, span.To);
                var box = new Rect(At(Along(at), floor), At(Along(at + width), top)).Normalize();
                var paint = PaintOf(series, p);
                if (falling)
                {
                    paint = paint with { Fill = PaletteAt(_look.Subtotals.Contains(p) ? 2 : span.To < span.From ? 1 : 0) };
                    if (before is { } last && _look.HighLow is { } link)
                    {
                        Stroke(link, last, new Point(box.X, last.Y));
                    }

                    before = new Point(box.Right, At(0, top).Y);
                }
                else if (span.To < 0 && _series[series].Inverted && !_series[series].Points.ContainsKey(p))
                {
                    paint = Bare with { Fill = "FFFFFF", Line = "000000", LineWidth = 0.75 };
                }

                if (box is { Width: > 0, Height: > 0 })
                {
                    Fill(paint, box);
                }

                LabelBar(series, p, box, stacked, span.To < span.From);
            }
        }
    }

    private void LabelBar(int series, int point, Rect box, bool stacked, bool down)
    {
        if (LabelOf(series, point) is not { } label)
        {
            return;
        }

        var (text, look) = label;
        var place = look.Place != ChartLabelPlace.Automatic ? look.Place : stacked ? ChartLabelPlace.Center : ChartLabelPlace.OutsideEnd;
        var reach = Horizontal ? (text.Width / 2) + 3.5 : (text.Height / 2) + 1.5;
        var length = Horizontal ? box.Width : box.Height;

        // Desde el principio de la barra, hacia donde crece.
        var along = place switch
        {
            ChartLabelPlace.InsideEnd => length - reach,
            ChartLabelPlace.InsideBase => reach,
            ChartLabelPlace.Center => length / 2,
            _ => length + reach,
        };
        var back = down != (_series[series].Secondary ? _look.SecondValues : _look.Values)?.Reversed;
        Label(text, look, Horizontal
            ? new Point(back ? box.Right - along : box.X + along, box.Center.Y)
            : new Point(box.Center.X, back ? box.Y + along : box.Bottom - along));
    }

    private void DrawArea(int series)
    {
        var count = _chart.Series[series].Values.Length;
        if (count == 0)
        {
            return;
        }

        var spans = Enumerable.Range(0, count).Select(p => Span(series, p) ?? (0, 0)).ToList();
        var top = spans.Select((s, p) => At(Along(SlotOf(p)), Up(series, s.To))).ToList();
        var floor = spans.Select((s, p) => At(Along(SlotOf(p)), Stacks(series) ? Up(series, s.From) : Crossing())).ToList();
        Fill(_series[series].Paint, _plot, Polygon([.. top, .. Enumerable.Reverse(floor)]));
        for (var p = 0; p < count; p++)
        {
            if (LabelOf(series, p) is { } label)
            {
                Label(label.Text, label.Look, new Point(top[p].X, (top[p].Y + floor[p].Y) / 2));
            }
        }
    }

    /// <summary>Las líneas de máximo a mínimo y las barras de apertura a cierre de un gráfico bursátil.</summary>
    private void DrawRanges()
    {
        if (_look.Variant == ChartVariant.Waterfall || (_look.HighLow is null && _look.UpBars is null && _look.DownBars is null))
        {
            return;
        }

        for (var p = 0; p < _count; p++)
        {
            var values = Enumerable.Range(0, _series.Length).Where(s => KindOf(s) == ChartKind.Line && !_series[s].Secondary).Select(s => ValueOf(s, p)).OfType<double>().ToList();
            if (values.Count < 2)
            {
                continue;
            }

            var slot = Along(SlotOf(p));
            double Height(double value) => _look.Values.Reversed ? 1 - _primary.At(value) : _primary.At(value);
            if (_look.HighLow is { } line)
            {
                Stroke(line, At(slot, Height(values.Max())), At(slot, Height(values.Min())));
            }

            if ((values[^1] >= values[0] ? _look.UpBars : _look.DownBars) is { } bar)
            {
                var half = 1.0 / _count / 2.5 / 2;
                Fill(bar, new Rect(At(slot - half, Height(values[0])), At(slot + half, Height(values[^1]))).Normalize());
            }
        }
    }

    private void DrawLine(int series)
    {
        var look = _series[series];
        var points = Enumerable.Range(0, _chart.Series[series].Values.Length)
            .Select(p => Span(series, p) is { } span ? At(Along(Numeric ? _across.At(XOf(series, p)) : SlotOf(p)), Up(series, span.To)) : (Point?)null)
            .ToList();
        if (_look.Variant == ChartVariant.Bubble)
        {
            DrawBubbles(series, points);
        }
        else if (PenOf(look.Paint) is { } pen)
        {
            pen = new Pen(pen.Brush, pen.Thickness, pen.DashStyle, look.Paint.RoundJoin ? PenLineCap.Round : PenLineCap.Flat, PenLineJoin.Round);
            for (var from = 0; from < points.Count;)
            {
                var run = points.Skip(from).TakeWhile(p => p is not null).Select(p => p!.Value).ToList();
                if (run.Count > 1)
                {
                    _context.DrawGeometry(null, pen, look.Smooth ? Curve(run) : Polygon(run, closed: false));
                }

                from += run.Count + 1;
            }
        }

        for (var p = 0; p < points.Count; p++)
        {
            if (points[p] is not { } at)
            {
                continue;
            }

            if (_look.Variant != ChartVariant.Bubble)
            {
                Mark(look, look.MarkerPaint, at);
            }

            if (LabelOf(series, p) is { } label)
            {
                var (text, chosen) = label;
                var reach = (look.Marker == ChartMarker.None ? 0 : look.MarkerSize / 2) + 3;
                Label(text, chosen, at + (chosen.Place switch
                {
                    ChartLabelPlace.Above => new Vector(0, -reach - (text.Height / 2)),
                    ChartLabelPlace.Below => new Vector(0, reach + (text.Height / 2)),
                    ChartLabelPlace.Left => new Vector(-reach - (text.Width / 2), 0),
                    ChartLabelPlace.Center => default,
                    _ => new Vector(reach + (text.Width / 2), 0),
                }));
            }
        }
    }

    /// <summary>La burbuja mayor mide un cuarto del lado corto del trazado; en las demás es el área la que va con el dato.</summary>
    private void DrawBubbles(int series, List<Point?> points)
    {
        var largest = _series.SelectMany(s => s.Sizes.IsDefault ? [] : s.Sizes).Select(v => Math.Abs(v ?? 0)).DefaultIfEmpty(1).Max();
        var sizes = _series[series].Sizes;
        for (var p = 0; p < points.Count; p++)
        {
            if (points[p] is { } at)
            {
                var share = (sizes.IsDefaultOrEmpty ? 1 : sizes.ElementAtOrDefault(p) ?? 0) / Math.Max(largest, 1e-9);
                var radius = Math.Min(_plot.Width, _plot.Height) / 8 * Math.Sqrt(Math.Max(share, 0));
                var box = new Rect(at.X - radius, at.Y - radius, radius * 2, radius * 2);
                Fill(PaintOf(series, p), box, new EllipseGeometry(box));
            }
        }
    }

    /// <summary>Una curva que pasa por todos los puntos.</summary>
    private static StreamGeometry Curve(List<Point> points)
    {
        var geometry = new StreamGeometry();
        using var figure = geometry.Open();
        figure.BeginFigure(points[0], false);
        for (var i = 0; i + 1 < points.Count; i++)
        {
            var before = points[Math.Max(i - 1, 0)];
            var after = points[Math.Min(i + 2, points.Count - 1)];
            figure.CubicBezierTo(points[i] + ((points[i + 1] - before) / 6), points[i + 1] - ((after - points[i]) / 6), points[i + 1]);
        }

        figure.EndFigure(false);
        return geometry;
    }
}
