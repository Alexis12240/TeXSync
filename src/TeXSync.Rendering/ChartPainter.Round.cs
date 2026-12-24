using System.Globalization;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Los gráficos redondos: circulares, anillos y radares.</summary>
internal sealed partial class ChartPainter
{
    private static Point On(Point center, double rx, double ry, double angle) => new(center.X + (Math.Cos(angle) * rx), center.Y + (Math.Sin(angle) * ry));

    /// <summary>Un sector de un anillo (o de un círculo, si <paramref name="hole"/> es 0), entre dos ángulos en radianes.</summary>
    private static StreamGeometry Sector(Point center, double rx, double ry, double hole, double start, double sweep)
    {
        var geometry = new StreamGeometry();
        using var figure = geometry.Open();
        var whole = sweep >= (2 * Math.PI) - 1e-6;
        var end = start + (whole ? (2 * Math.PI) - 1e-4 : sweep);
        void Arc(double from, double to, double x, double y)
        {
            // En dos mitades, para que un sector casi entero no se quede en nada.
            var way = to > from ? SweepDirection.Clockwise : SweepDirection.CounterClockwise;
            figure.ArcTo(On(center, x, y, (from + to) / 2), new Size(x, y), 0, false, way);
            figure.ArcTo(On(center, x, y, to), new Size(x, y), 0, false, way);
        }

        figure.BeginFigure(On(center, rx, ry, start), true);
        Arc(start, end, rx, ry);
        if (hole > 0)
        {
            var inner = On(center, rx * hole, ry * hole, end);
            if (whole)
            {
                figure.EndFigure(true);
                figure.BeginFigure(inner, true);
            }
            else
            {
                figure.LineTo(inner);
            }

            Arc(end, start, rx * hole, ry * hole);
        }
        else if (!whole)
        {
            figure.LineTo(center);
        }

        figure.EndFigure(true);
        return geometry;
    }

    private void DrawRound(Rect area)
    {
        // Alrededor queda el mismo aire por los cuatro lados.
        area = new Rect(Math.Max(area.X, Air), area.Y + Air - 5, Math.Max(area.Right - Math.Max(area.X, Air), 1), Math.Max(area.Height - (2 * Air) + 5 + Edge, 1));
        if (_look.PlotPlace is { Width: > 0, Height: > 0 } place)
        {
            area = new Rect(place.X * _width, place.Y * _height, place.Width * _width, place.Height * _height);
        }

        var rings = _chart.Kind == ChartKind.Doughnut ? _chart.Series.Length : 1;
        var solid = _look.Variant == ChartVariant.SolidPie;
        var labels = Enumerable.Range(0, _chart.Categories.Length).Select(p => LabelOf(0, p)).OfType<(FormattedText Text, ChartLabels Look)>().ToList();
        if (rings == 1 && _look.PlotPlace is null && _chart.Kind == ChartKind.Pie && labels.Exists(l => l.Look.Place == ChartLabelPlace.OutsideEnd))
        {
            area = area.Deflate(0.9 * labels.Max(l => LineHeight(l.Look.Text)));
        }

        var tilt = solid ? Math.Sin(Math.Clamp(_look.Tilt, 5, 90) * Math.PI / 180) : 1;
        var explosion = _series[0].Explosions.Values.DefaultIfEmpty(0).Max();
        var depth = solid ? 0.2 : 0;
        var radius = Math.Max(Math.Min(area.Width / 2, area.Height / (2 * tilt + depth)) / (1 + explosion), 1);
        var center = new Point(area.Center.X, area.Center.Y - (radius * depth / 2));
        var hole = _chart.Kind == ChartKind.Doughnut ? _look.Hole : 0;
        for (var ring = 0; ring < rings; ring++)
        {
            // El primer anillo es el de dentro.
            var outer = hole + ((1 - hole) * (ring + 1) / rings);
            var inner = hole + ((1 - hole) * ring / rings);
            DrawRing(ring, center, radius * outer, tilt, inner / outer, depth * radius, radius);
        }
    }

    private void DrawRing(int series, Point center, double radius, double tilt, double hole, double depth, double whole)
    {
        var values = _chart.Series[series].Values.Select(v => Math.Abs(v ?? 0)).ToList();
        var total = values.Sum();
        if (total <= 0)
        {
            return;
        }

        var shares = Shares(values, total);
        var explosions = _series[series].Explosions;
        var sectors = new List<(int Point, Point Center, double Start, double Sweep)>();
        var angle = (_look.Start - 90) * Math.PI / 180;
        for (var p = 0; p < values.Count; p++)
        {
            var sweep = values[p] / total * 2 * Math.PI;
            var apart = explosions.GetValueOrDefault(p, explosions.GetValueOrDefault(-1)) * whole;
            sectors.Add((p, On(center, apart, apart * tilt, angle + (sweep / 2)), angle, sweep));
            angle += sweep;
        }

        if (depth > 0)
        {
            // El canto: lo que se ve de cada sector por delante, más oscuro.
            foreach (var (p, at, start, sweep) in sectors)
            {
                DrawSide(PaintOf(series, p), at, radius, radius * tilt, depth, start, sweep);
            }
        }

        var box = new Rect(center.X - radius, center.Y - (radius * tilt), radius * 2, radius * tilt * 2);
        foreach (var (p, at, start, sweep) in sectors)
        {
            if (sweep > 0)
            {
                Fill(PaintOf(series, p), box, Sector(at, radius, radius * tilt, hole, start, sweep));
                LabelSector(series, p, at, radius, tilt, hole, start, sweep, shares[p]);
            }
        }
    }

    /// <summary>Lo que toca a cada sector en tantos por ciento enteros que suman cien, como los escribe Office.</summary>
    private static double[] Shares(List<double> values, double total)
    {
        var parts = values.Select(v => v / total * 100).ToList();
        var whole = parts.Select(Math.Floor).ToArray();
        var left = (int)Math.Round(100 - whole.Sum());
        foreach (var i in Enumerable.Range(0, parts.Count).OrderByDescending(i => Math.Round(parts[i] - whole[i], 9)).ThenBy(i => parts[i]).Take(left))
        {
            whole[i]++;
        }

        return [.. whole.Select(p => p / 100)];
    }

    private void DrawSide(Shape paint, Point center, double rx, double ry, double depth, double start, double sweep)
    {
        // Solo asoma la mitad de delante, de 0 a 180 grados.
        for (var turn = -1; turn <= 2; turn++)
        {
            var from = Math.Max(start, turn * 2 * Math.PI);
            var to = Math.Min(start + sweep, (turn * 2 * Math.PI) + Math.PI);
            if (to <= from)
            {
                continue;
            }

            var points = Enumerable.Range(0, 33).Select(i => On(center, rx, ry, from + ((to - from) * i / 32))).ToList();
            var side = Polygon([.. points, .. Enumerable.Reverse(points).Select(p => p + new Vector(0, depth))]);
            Fill(paint with { Line = null }, side.Bounds, side);
            _context.DrawGeometry(new SolidColorBrush(Colors.Black, 0.3), null, side);
        }
    }

    private void LabelSector(int series, int point, Point center, double radius, double tilt, double hole, double start, double sweep, double share)
    {
        if (LabelOf(series, point, share) is not { } label)
        {
            return;
        }

        var middle = start + (sweep / 2);
        var (text, look) = label;
        var (width, height) = (text.Width, text.Height);

        // Lo que mide el texto en la dirección del sector.
        var reach = Math.Min(width / 2 / Math.Max(Math.Abs(Math.Cos(middle)), 1e-6), height / 2 / Math.Max(Math.Abs(Math.Sin(middle)), 1e-6));
        var place = look.Place;
        if (_chart.Kind == ChartKind.Doughnut)
        {
            Label(text, look, On(center, radius * (1 + hole) / 2, radius * tilt * (1 + hole) / 2, middle));
            return;
        }

        if (place == ChartLabelPlace.Automatic)
        {
            // Dentro si sus cuatro esquinas caben en el sector y, si no, fuera.
            var inside = On(default, radius - reach - 3, radius - reach - 3, middle);
            bool Holds(double x, double y)
            {
                var turn = Math.Atan2(inside.Y + y, inside.X + x) - start;
                return turn - (Math.Floor(turn / (2 * Math.PI)) * 2 * Math.PI) <= sweep;
            }

            place = radius > reach + 3 && Holds(-width / 2, -height / 2) && Holds(width / 2, -height / 2) && Holds(-width / 2, height / 2) && Holds(width / 2, height / 2)
                ? ChartLabelPlace.InsideEnd : ChartLabelPlace.OutsideEnd;
        }

        var along = place switch
        {
            ChartLabelPlace.Center => radius / 2,
            ChartLabelPlace.InsideEnd or ChartLabelPlace.InsideBase => Math.Max(radius - reach - 3, radius / 2),
            _ => radius + reach + 2,
        };
        Label(text, look, On(center, along, along * tilt, middle));
    }

    private void DrawRadar(Rect area)
    {
        var count = _chart.Categories.Length;
        if (count < 1)
        {
            return;
        }

        var (categories, values) = (_look.Categories, _look.Values);
        var names = categories.Deleted || categories.Labels == ChartAxisLabels.None ? [] : Enumerable.Range(0, count).Select(i => Text(CategoryAt(i), categories.Text)).ToList();
        var line = names.Count > 0 ? names.Max(n => n.Height) : 0;
        double Angle(int i) => ((i / (double)count * 2) - 0.5) * Math.PI;
        var box = names.Count > 0 ? new Rect(area.X, area.Y + line + 4, area.Width, Math.Max(area.Height - (2 * line) - 6, 1)) : area;
        var radius = box.Height / 2;
        for (var i = 0; i < names.Count; i++)
        {
            // A los lados, el nombre va fuera del radar y tiene que caber.
            var across = Math.Abs(Math.Cos(Angle(i)));
            if (across > 0.1)
            {
                radius = Math.Min(radius, Math.Max(((box.Width / 2) - names[i].Width - 3) / across, 5));
            }
        }

        var center = box.Center;
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var value in _chart.Series.SelectMany(s => s.Values).OfType<double>())
        {
            (low, high) = (Math.Min(low, value), Math.Max(high, value));
        }

        var scale = ChartScale.For(low, high, (int)(2 * radius / LineHeight(values.Text)), values, air: false);
        List<Point> Ring(double at) => [.. Enumerable.Range(0, count).Select(i => On(center, radius * at, radius * at, Angle(i)))];
        foreach (var value in values.Grid is null ? [] : scale.Ticks.Skip(1))
        {
            _context.DrawGeometry(null, PenOf(values.Grid!), Polygon(Ring(scale.At(value))));
        }

        if (!values.Deleted && values.Line is { } spokes)
        {
            Ring(1).ForEach(end => Stroke(spokes, center, end));
        }

        for (var s = 0; s < _series.Length; s++)
        {
            var points = Enumerable.Range(0, count).Select(i => On(center, 1, 1, Angle(i)) - center)
                .Select((d, i) => center + (d * radius * Math.Clamp(scale.At(_chart.Series[s].Values.ElementAtOrDefault(i) ?? scale.Low), 0, 1))).ToList();
            if (_look.Variant == ChartVariant.FilledRadar)
            {
                Fill(_series[s].Paint, new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), Polygon(points));
            }
            else if (PenOf(_series[s].Paint) is { } pen)
            {
                _context.DrawGeometry(null, new Pen(pen.Brush, pen.Thickness, pen.DashStyle, pen.LineCap, PenLineJoin.Round), Polygon(points));
            }

            foreach (var point in points)
            {
                Mark(_series[s], _series[s].MarkerPaint, point);
            }
        }

        for (var i = 0; i < names.Count; i++)
        {
            var (cos, sin) = (Math.Cos(Angle(i)), Math.Sin(Angle(i)));
            var end = On(center, radius, radius, Angle(i));
            var (width, height) = (names[i].Width, names[i].Height);
            Write(names[i], Math.Abs(cos) < 0.1
                ? new Point(end.X, end.Y + (Math.Sign(sin) * ((height / 2) + 3.5)))
                : new Point(end.X + (Math.Sign(cos) * ((width / 2) + 3)), end.Y + (sin * 3)));
        }

        foreach (var (at, text, _) in Marks(scale, values, FormatOf(false)))
        {
            Write(text, new Point(center.X - (Beside * values.Text.Size) - (text.Width / 2), center.Y - (radius * at)));
        }
    }
}
