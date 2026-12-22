using System.Globalization;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>
/// Un gráfico dibujado en su caja con los datos que guarda: título arriba, leyenda abajo y, en medio, columnas,
/// barras, líneas, áreas o puntos sobre sus ejes, o los sectores de un circular o un anillo.
/// </summary>
internal sealed record ChartPrimitive(Chart Chart, Rect Box) : Primitive
{
    /// <summary>Colores de las series que no dicen el suyo, en orden.</summary>
    private static readonly string[] Palette = ["3E7CB1", "E07A3F", "7A9E4B", "C9A227", "8E5EA2", "3FA7A0", "C0504D", "5A6B7B"];

    private const double TitleSize = 14 * 96 / 72.0;
    private const double LabelSize = 9 * 96 / 72.0;

    private static readonly IBrush Ink = new SolidColorBrush(Color.FromRgb(0x40, 0x40, 0x40));
    private static readonly Pen Axis = new(new SolidColorBrush(Color.FromRgb(0xA6, 0xA6, 0xA6)), 0.75);
    private static readonly Pen Grid = new(new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE0)), 0.75);

    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by) };

    public override void Draw(DrawingContext context)
    {
        if (Box.Width < 8 || Box.Height < 8)
        {
            return;
        }

        context.FillRectangle(Brushes.White, Box);
        context.DrawRectangle(Axis, Box);
        using var clip = context.PushClip(Box);
        var area = Box.Deflate(8);
        if (Chart.Title is { Length: > 0 } title)
        {
            var text = Text(title, TitleSize);
            context.DrawText(text, new Point(area.Center.X - (text.Width / 2), area.Top));
            area = new Rect(area.X, area.Y + text.Height + 6, area.Width, Math.Max(area.Height - text.Height - 6, 1));
        }

        var pie = Chart.Kind is ChartKind.Pie or ChartKind.Doughnut;
        var legend = pie && (Chart.VaryColors || Chart.Series.Length == 1)
            ? Chart.Categories.Select((c, i) => (c, ColorAt(i, null))).ToList()
            : Chart.Series.Select((s, i) => (s.Name, ColorAt(i, s.Color))).ToList();
        if (Chart.Legend && legend.Count > 0)
        {
            area = DrawLegend(context, area, legend);
        }

        if (pie)
        {
            DrawPie(context, area);
        }
        else
        {
            DrawAxes(context, area);
        }
    }

    private static FormattedText Text(string text, double size) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, Ink);

    private static IBrush ColorAt(int index, string? color) =>
        Units.Brush(color ?? Palette[index % Palette.Length]) ?? Brushes.Gray;

    /// <summary>La leyenda en una fila centrada al pie (o en varias si no cabe); devuelve lo que queda encima.</summary>
    private static Rect DrawLegend(DrawingContext context, Rect area, List<(string Name, IBrush Brush)> entries)
    {
        var items = entries.Select(e => (Text: Text(e.Name, LabelSize), e.Brush)).ToList();
        var rows = new List<List<(FormattedText Text, IBrush Brush)>> { new() };
        var width = 0.0;
        foreach (var item in items)
        {
            var size = item.Text.Width + 18;
            if (width + size > area.Width && rows[^1].Count > 0)
            {
                rows.Add([]);
                width = 0;
            }

            rows[^1].Add(item);
            width += size;
        }

        var line = items.Max(i => i.Text.Height);
        var top = area.Bottom - (rows.Count * line);
        foreach (var row in rows)
        {
            var x = area.Center.X - (row.Sum(i => i.Text.Width + 18) / 2);
            foreach (var (text, brush) in row)
            {
                context.FillRectangle(brush, new Rect(x, top + ((line - 7) / 2), 7, 7));
                context.DrawText(text, new Point(x + 10, top));
                x += text.Width + 18;
            }

            top += line;
        }

        return new Rect(area.X, area.Y, area.Width, Math.Max(area.Height - (rows.Count * line) - 6, 1));
    }

    private void DrawPie(DrawingContext context, Rect area)
    {
        if (Chart.Series.FirstOrDefault() is not { } series)
        {
            return;
        }

        var values = series.Values.Select(v => Math.Max(v ?? 0, 0)).ToList();
        var total = values.Sum();
        if (total <= 0)
        {
            return;
        }

        var radius = Math.Min(area.Width, area.Height) / 2;
        var center = area.Center;
        var angle = -Math.PI / 2;
        var edge = new Pen(Brushes.White, 1);
        for (var i = 0; i < values.Count; i++)
        {
            var sweep = values[i] / total * 2 * Math.PI;
            if (sweep <= 0)
            {
                continue;
            }

            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var start = center + new Vector(Math.Cos(angle) * radius, Math.Sin(angle) * radius);
                var end = center + new Vector(Math.Cos(angle + sweep) * radius, Math.Sin(angle + sweep) * radius);
                g.BeginFigure(center, true);
                g.LineTo(start);
                if (sweep >= 2 * Math.PI - 1e-9)
                {
                    // Un solo sector: el círculo entero, en dos mitades.
                    var half = center + new Vector(Math.Cos(angle + Math.PI) * radius, Math.Sin(angle + Math.PI) * radius);
                    g.ArcTo(half, new Size(radius, radius), 0, false, SweepDirection.Clockwise);
                    g.ArcTo(start, new Size(radius, radius), 0, false, SweepDirection.Clockwise);
                }
                else
                {
                    g.ArcTo(end, new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise);
                }

                g.EndFigure(true);
            }

            context.DrawGeometry(ColorAt(i, Chart.VaryColors || Chart.Series.Length == 1 ? null : series.Color), edge, geometry);
            angle += sweep;
        }

        if (Chart.Kind == ChartKind.Doughnut)
        {
            context.DrawEllipse(Brushes.White, null, center, radius / 2, radius / 2);
        }
    }

    private void DrawAxes(DrawingContext context, Rect area)
    {
        var count = Math.Max(Chart.Categories.Length, Chart.Series.Select(s => s.Values.Length).DefaultIfEmpty(0).Max());
        if (count == 0 || Chart.Series.IsEmpty)
        {
            return;
        }

        var stacked = Chart.Stacked && Chart.Kind is ChartKind.Column or ChartKind.Bar or ChartKind.Area;
        double Value(int series, int category) => Chart.Series[series].Values.ElementAtOrDefault(category) ?? 0;
        double Total(int category) => Enumerable.Range(0, Chart.Series.Length).Sum(s => Math.Abs(Value(s, category)));
        double Shown(int series, int category) => Chart.PercentStacked && stacked && Total(category) > 0 ? Value(series, category) / Total(category) * 100 : Value(series, category);

        var tops = Enumerable.Range(0, count).Select(c => stacked ? Enumerable.Range(0, Chart.Series.Length).Sum(s => Math.Max(Shown(s, c), 0)) : Enumerable.Range(0, Chart.Series.Length).Max(s => Shown(s, c))).ToList();
        var bottoms = Enumerable.Range(0, count).Select(c => stacked ? Enumerable.Range(0, Chart.Series.Length).Sum(s => Math.Min(Shown(s, c), 0)) : Enumerable.Range(0, Chart.Series.Length).Min(s => Shown(s, c))).ToList();
        var (low, high, step) = Scale(Math.Min(0, bottoms.Min()), Math.Max(0, tops.Max()));

        // Etiquetas del eje de valores y de las categorías.
        var horizontal = Chart.Kind == ChartKind.Bar;
        var ticks = new List<(double Value, FormattedText Text)>();
        for (var v = low; v <= high + (step / 2); v += step)
        {
            ticks.Add((v, Text(Math.Round(v, 10).ToString("0.##", CultureInfo.CurrentCulture) + (Chart.PercentStacked && stacked ? " %" : string.Empty), LabelSize)));
        }

        var labels = Enumerable.Range(0, count).Select(i => Text(Chart.Categories.ElementAtOrDefault(i) ?? string.Empty, LabelSize)).ToList();
        var line = labels.Concat(ticks.Select(t => t.Text)).Max(t => t.Height);
        var left = horizontal ? Math.Min(labels.Max(t => t.Width), area.Width / 3) + 6 : ticks.Max(t => t.Text.Width) + 6;
        var plot = new Rect(area.X + left, area.Y + (line / 2), Math.Max(area.Width - left - 4, 1), Math.Max(area.Height - line - (line / 2) - 4, 1));

        double At(double value) => horizontal
            ? plot.Left + ((value - low) / (high - low) * plot.Width)
            : plot.Bottom - ((value - low) / (high - low) * plot.Height);

        foreach (var (value, text) in ticks)
        {
            var at = At(value);
            if (horizontal)
            {
                context.DrawLine(Grid, new Point(at, plot.Top), new Point(at, plot.Bottom));
                context.DrawText(text, new Point(at - (text.Width / 2), plot.Bottom + 2));
            }
            else
            {
                context.DrawLine(Grid, new Point(plot.Left, at), new Point(plot.Right, at));
                context.DrawText(text, new Point(plot.Left - text.Width - 4, at - (text.Height / 2)));
            }
        }

        var band = (horizontal ? plot.Height : plot.Width) / count;

        // En las barras horizontales la primera categoría va abajo, como en Word.
        int Slot(int category) => horizontal ? count - 1 - category : category;
        for (var c = 0; c < count; c++)
        {
            var text = labels[c];
            if (horizontal)
            {
                context.DrawText(text, new Point(plot.Left - text.Width - 4, plot.Top + (band * (Slot(c) + 0.5)) - (text.Height / 2)));
            }
            else if (text.Width <= band || c % Math.Max((int)Math.Ceiling(text.Width / band), 1) == 0)
            {
                context.DrawText(text, new Point(plot.Left + (band * (c + 0.5)) - (text.Width / 2), plot.Bottom + 2));
            }
        }

        var zero = At(0);
        if (Chart.Kind is ChartKind.Column or ChartKind.Bar)
        {
            var gap = band * 0.25;
            var width = stacked ? band - (2 * gap) : (band - (2 * gap)) / Chart.Series.Length;
            for (var c = 0; c < count; c++)
            {
                double up = 0, down = 0;
                for (var s = 0; s < Chart.Series.Length; s++)
                {
                    var value = Shown(s, c);
                    var from = stacked ? (value >= 0 ? up : down) : 0;
                    var to = from + value;
                    (up, down) = value >= 0 ? (stacked ? to : up, down) : (up, stacked ? to : down);
                    var offset = (band * Slot(c)) + gap + (stacked ? 0 : width * (horizontal ? Chart.Series.Length - 1 - s : s));
                    var (a, b) = (At(from), At(to));
                    var rect = horizontal
                        ? new Rect(Math.Min(a, b), plot.Top + offset, Math.Abs(b - a), width)
                        : new Rect(plot.Left + offset, Math.Min(a, b), width, Math.Abs(b - a));
                    context.FillRectangle(ColorAt(s, Chart.Series[s].Color), rect);
                }
            }
        }
        else
        {
            var baseline = new double[count];
            for (var s = 0; s < Chart.Series.Length; s++)
            {
                var brush = ColorAt(s, Chart.Series[s].Color);
                var points = Enumerable.Range(0, count).Select(c =>
                {
                    var value = Shown(s, c) + (stacked ? baseline[c] : 0);
                    return new Point(plot.Left + (band * (c + 0.5)), At(value));
                }).ToList();
                if (Chart.Kind == ChartKind.Area)
                {
                    var geometry = new StreamGeometry();
                    using (var g = geometry.Open())
                    {
                        g.BeginFigure(new Point(points[0].X, stacked ? At(baseline[0]) : zero), true);
                        foreach (var point in points)
                        {
                            g.LineTo(point);
                        }

                        for (var c = count - 1; c >= 0; c--)
                        {
                            g.LineTo(new Point(points[c].X, stacked ? At(baseline[c]) : zero));
                        }

                        g.EndFigure(true);
                    }

                    context.DrawGeometry(brush, null, geometry);
                }
                else if (Chart.Kind == ChartKind.Scatter)
                {
                    foreach (var point in points)
                    {
                        context.DrawEllipse(brush, null, point, 3, 3);
                    }
                }
                else
                {
                    var pen = new Pen(brush, 2.25, lineJoin: PenLineJoin.Round);
                    for (var c = 1; c < count; c++)
                    {
                        context.DrawLine(pen, points[c - 1], points[c]);
                    }
                }

                if (stacked)
                {
                    for (var c = 0; c < count; c++)
                    {
                        baseline[c] += Shown(s, c);
                    }
                }
            }
        }

        // El eje de las categorías, en el cero.
        if (horizontal)
        {
            context.DrawLine(Axis, new Point(zero, plot.Top), new Point(zero, plot.Bottom));
        }
        else
        {
            context.DrawLine(Axis, new Point(plot.Left, zero), new Point(plot.Right, zero));
        }
    }

    /// <summary>Límites y paso redondos del eje de valores, con unas cinco divisiones, como Word.</summary>
    internal static (double Low, double High, double Step) Scale(double low, double high)
    {
        if (high - low <= 0)
        {
            high = low + 1;
        }

        var raw = (high - low) / 5;
        var power = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var step = new[] { 1, 2, 2.5, 5, 10 }.Select(m => m * power).First(s => s >= raw);
        return (Math.Floor(low / step) * step, Math.Ceiling(high / step) * step, step);
    }
}

/// <summary>
/// Un dibujo hecho de otros elementos (las formas de un SmartArt) que se ve entero y no se edita por dentro: su texto
/// no cuenta como líneas de un párrafo.
/// </summary>
internal sealed record PicturePrimitive(System.Collections.Immutable.ImmutableArray<Primitive> Items, Rect Box) : Primitive
{
    public override Rect Bounds => Box;

    public override Primitive Offset(Vector by) => this with { Box = Box.Translate(by), Items = [.. Items.Select(i => i.Offset(by))] };

    public override void Draw(DrawingContext context)
    {
        foreach (var item in Items)
        {
            item.Draw(context);
        }
    }
}
