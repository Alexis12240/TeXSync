using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Los gráficos de Office 2016: cascada, embudo, cajas, rectángulos y proyección solar.</summary>
internal sealed partial class ChartPainter
{
    /// <summary>Entre qué valores va un paso de una cascada: desde donde quedó el anterior, o desde cero si es un total.</summary>
    private (double From, double To) Fall(int series, int point)
    {
        double Step(int at) => _chart.Series[series].Values.ElementAtOrDefault(at) ?? 0;
        var before = 0.0;
        for (var p = 0; p < point; p++)
        {
            before = _look.Subtotals.Contains(p) ? Step(p) : before + Step(p);
        }

        return _look.Subtotals.Contains(point) ? (0, Step(point)) : (before, before + Step(point));
    }

    private void DrawFunnel(Rect area)
    {
        var values = _chart.Series[0].Values.Select(v => Math.Abs(v ?? 0)).ToList();
        if (values.Count == 0 || values.Max() <= 0)
        {
            return;
        }

        var axis = _look.Categories;
        var names = axis.Deleted || axis.Labels == ChartAxisLabels.None ? [] : values.Select((_, i) => Text(CategoryAt(i), axis.Text)).ToList();
        var left = names.Count == 0 ? 0 : names.Max(n => n.Width) + (Beside * axis.Text.Size);
        _plot = new Rect(area.X + left, area.Y, Math.Max(area.Width - left, 1), area.Height);
        var band = _plot.Height / values.Count;
        var height = band / (1 + _look.Gap);
        for (var i = 0; i < values.Count; i++)
        {
            var width = values[i] / values.Max() * _plot.Width;
            var box = new Rect(_plot.Center.X - (width / 2), _plot.Y + (band * i) + ((band - height) / 2), width, height);
            if (width > 0)
            {
                Fill(PaintOf(0, i), box);
            }

            if (names.Count > 0)
            {
                Write(names[i], new Point(_plot.X - (Beside * axis.Text.Size) - (names[i].Width / 2), box.Center.Y));
            }

            if (LabelOf(0, i) is { } label)
            {
                Label(label.Text, label.Look, box.Center);
            }
        }
    }

    private void DrawBoxes()
    {
        var groups = _chart.Categories.Distinct().ToList();
        for (var s = 0; s < _series.Length; s++)
        {
            var look = _series[s];
            var paint = look.Paint;
            var line = Bare with { Line = Darker(paint.Fill ?? PaletteAt(s)), LineWidth = 0.75 };
            var own = look.Box ?? new ChartBox();
            for (var g = 0; g < groups.Count; g++)
            {
                var values = _chart.Series[s].Values.Where((_, i) => i < _chart.Categories.Length && _chart.Categories[i] == groups[g]).OfType<double>().Order().ToList();
                if (values.Count == 0)
                {
                    continue;
                }

                var (low, middle, high) = (Quartile(values, 0.25, own.Inclusive), Quartile(values, 0.5, own.Inclusive), Quartile(values, 0.75, own.Inclusive));
                var reach = 1.5 * (high - low);
                var usual = own.Outliers ? values.Where(v => v >= low - reach && v <= high + reach).ToList() : values;
                var (at, width) = BarSlot(g, s, _series.Length);
                Point P(double along, double value) => At(Along(at + (width * along)), Up(s, value));
                foreach (var (from, to) in new[] { (low, usual.DefaultIfEmpty(low).Min()), (high, usual.DefaultIfEmpty(high).Max()) })
                {
                    Stroke(line, P(0.5, from), P(0.5, to));
                    Stroke(line, P(0.35, to), P(0.65, to));
                }

                Fill(paint with { Line = line.Line, LineWidth = 0.75 }, new Rect(P(0, high), P(1, low)).Normalize());
                Stroke(line, P(0, middle), P(1, middle));
                var center = new Point(P(0.5, 0).X, 0);
                if (own.MeanMarker)
                {
                    Mark(new ChartSeriesLook { Marker = ChartMarker.Cross, MarkerSize = 5 }, line, center.WithY(P(0, values.Average()).Y));
                }

                var dots = new ChartSeriesLook { Marker = ChartMarker.Circle, MarkerSize = 3 };
                foreach (var value in values.Where(v => usual.Contains(v) ? own.Inside : own.Outliers))
                {
                    Mark(dots, paint with { Line = line.Line, LineWidth = 0.75 }, center.WithY(P(0, value).Y));
                }
            }

            if (own.MeanLine)
            {
                var means = groups.Select((name, g) => (Values: _chart.Series[s].Values.Where((_, i) => i < _chart.Categories.Length && _chart.Categories[i] == name).OfType<double>().ToList(), Slot: BarSlot(g, s, _series.Length)))
                    .Where(m => m.Values.Count > 0).Select(m => At(Along(m.Slot.At + (m.Slot.Width / 2)), Up(s, m.Values.Average()))).ToList();
                for (var i = 0; i + 1 < means.Count; i++)
                {
                    Stroke(line, means[i], means[i + 1]);
                }
            }
        }
    }

    /// <summary>Un cuartil de unos valores en orden, contando o no los extremos.</summary>
    private static double Quartile(List<double> values, double share, bool inclusive)
    {
        var at = Math.Clamp(inclusive ? share * (values.Count - 1) : (share * (values.Count + 1)) - 1, 0, values.Count - 1);
        var below = (int)at;
        return values[below] + ((values[Math.Min(below + 1, values.Count - 1)] - values[below]) * (at - below));
    }

    /// <summary>El color de los bordes de una caja: el de su relleno a tres cuartos.</summary>
    private static string Darker(string color)
    {
        var packed = int.Parse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        static int Part(int channel) => channel * 3 / 4;
        return $"{Part((packed >> 16) & 0xFF):X2}{Part((packed >> 8) & 0xFF):X2}{Part(packed & 0xFF):X2}";
    }

    private void DrawTreemap(Rect area)
    {
        var total = _look.Branches.Sum(b => b.Value);
        if (total <= 0)
        {
            return;
        }

        var labels = _series[0].Labels;
        var line = labels is null ? 0 : LineHeight(labels.Text);
        foreach (var (branch, box) in Squares(_look.Branches, area))
        {
            // El nombre de la rama va en una franja encima de las suyas o en lo alto de la primera, que lleva el suyo abajo.
            var inside = box;
            var banner = _look.Banners && labels is not null && !branch.Parts.IsEmpty && box.Height > (line + 4) * 2;
            if (banner)
            {
                inside = new Rect(box.X, box.Y + line + 4, box.Width, box.Height - line - 4);
                Fill(PaintOf(branch), new Rect(box.X, box.Y, box.Width, line + 4));
                Name(branch.Name, box);
            }

            foreach (var (leaf, place) in Leaves(branch, inside))
            {
                Fill(PaintOf(branch), place);
                var text = labels is null ? string.Empty : string.Join(labels.Separator, new[]
                {
                    labels.Category ? leaf.Name : null,
                    labels.Value ? CellFormat.Format(leaf.Value, labels.Format ?? _series[0].Format, CultureInfo.CurrentCulture) : null,
                }.OfType<string>());
                Name(text, place, low: true);
            }

            if (!banner && labels is not null && !branch.Parts.IsEmpty)
            {
                _labels.Add(() => Name(branch.Name, box));
            }
        }

        void Name(string name, Rect box, bool low = false)
        {
            if (labels is null || name.Length == 0)
            {
                return;
            }

            var text = Text(name, labels.Text);
            if (text.Width <= box.Width - 4 && text.Height + 4 <= box.Height)
            {
                _context.DrawText(text, new Point(box.X + 3, low ? box.Bottom - 3 - text.Height : box.Y + 3));
            }
        }
    }

    private Shape PaintOf(ChartBranch branch) => _series[0].Paint with { Fill = PaletteAt(branch.Color) };

    private static IEnumerable<(ChartBranch Leaf, Rect Box)> Leaves(ChartBranch branch, Rect box) =>
        branch.Parts.IsEmpty ? [(branch, box)] : Squares(branch.Parts, box).SelectMany(p => Leaves(p.Branch, p.Box));

    /// <summary>
    /// Reparte una caja entre unas ramas, de mayor a menor, en rectángulos lo menos alargados posible: se llena por el lado
    /// corto y se pasa a otra fila cuando la siguiente rama los alargaría.
    /// </summary>
    private static List<(ChartBranch Branch, Rect Box)> Squares(ImmutableArray<ChartBranch> branches, Rect box)
    {
        var result = new List<(ChartBranch Branch, Rect Box)>();
        var left = branches.Where(b => b.Value > 0).ToList();
        while (left.Count > 0 && box is { Width: > 0, Height: > 0 })
        {
            var scale = box.Width * box.Height / left.Sum(b => b.Value);
            var side = Math.Min(box.Width, box.Height);
            double Worst(int count)
            {
                var sum = left.Take(count).Sum(b => b.Value) * scale;
                return left.Take(count).Max(b => Math.Max(side * side * b.Value * scale / (sum * sum), sum * sum / (side * side * b.Value * scale)));
            }

            var row = 1;
            while (row < left.Count && Worst(row + 1) <= Worst(row))
            {
                row++;
            }

            var thick = left.Take(row).Sum(b => b.Value) * scale / side;
            var at = 0.0;
            var wide = box.Width >= box.Height;
            foreach (var branch in left.Take(row))
            {
                var length = branch.Value * scale / thick;
                result.Add((branch, wide ? new Rect(box.X, box.Y + at, thick, length) : new Rect(box.X + at, box.Y, length, thick)));
                at += length;
            }

            box = wide ? new Rect(box.X + thick, box.Y, Math.Max(box.Width - thick, 0), box.Height) : new Rect(box.X, box.Y + thick, box.Width, Math.Max(box.Height - thick, 0));
            left.RemoveRange(0, row);
        }

        return result;
    }

    /// <summary>Un texto partido por palabras y, si una no cabe en el ancho, por letras.</summary>
    private static string Broken(string text, ChartText style, double width)
    {
        var lines = new List<string> { string.Empty };
        foreach (var word in text.Split(' '))
        {
            var joined = lines[^1].Length == 0 ? word : lines[^1] + " " + word;
            if (Text(joined, style).Width <= width)
            {
                lines[^1] = joined;
                continue;
            }

            if (lines[^1].Length > 0)
            {
                lines.Add(string.Empty);
            }

            foreach (var letter in word)
            {
                if (lines[^1].Length > 0 && Text(lines[^1] + letter, style).Width > width)
                {
                    lines.Add(string.Empty);
                }

                lines[^1] += letter;
            }
        }

        return string.Join('\n', lines);
    }

    private void DrawSunburst(Rect area)
    {
        static int Depth(ChartBranch branch) => 1 + branch.Parts.Select(Depth).DefaultIfEmpty(0).Max();
        var total = _look.Branches.Sum(b => b.Value);
        if (total <= 0)
        {
            return;
        }

        // El hueco del centro mide lo que un anillo.
        var ring = (Math.Min(area.Width, area.Height) + 5) / 2 / (_look.Branches.Max(Depth) + 1);
        var center = area.Center;
        var labels = _series[0].Labels;
        Draw(_look.Branches, -Math.PI / 2, 1);

        void Draw(ImmutableArray<ChartBranch> branches, double start, int level)
        {
            foreach (var branch in branches)
            {
                var sweep = branch.Value / total * 2 * Math.PI;
                if (sweep <= 0)
                {
                    continue;
                }

                var radius = ring * (level + 1);
                Fill(PaintOf(branch), new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), Sector(center, radius, radius, level / (level + 1.0), start, sweep));
                if (labels is not null)
                {
                    Name(branch, start + (sweep / 2), ring * (level + 0.5), sweep);
                }

                Draw(branch.Parts, start, level + 1);
                start += sweep;
            }
        }

        void Name(ChartBranch branch, double middle, double distance, double sweep)
        {
            var name = string.Join(labels!.Separator, new[]
            {
                labels.Category ? branch.Name : null,
                labels.Value ? CellFormat.Format(branch.Value, labels.Format ?? _series[0].Format, CultureInfo.CurrentCulture) : null,
            }.OfType<string>());
            if (name.Length == 0)
            {
                return;
            }

            // A lo largo del radio, partido si no cabe en el anillo; si ni así cabe entre los lados, no se escribe.
            var text = Text(Broken(name, labels.Text, ring - 4), labels.Text, ring + 2);
            if (text.Height <= 2 * (distance - (ring / 2)) * Math.Tan(Math.Min(sweep / 2, 1.4)))
            {
                var angle = middle * 180 / Math.PI;
                var at = On(center, distance, distance, middle);
                _labels.Add(() => Write(text, at, Math.Cos(middle) < -1e-9 ? angle + 180 : angle));
            }
        }
    }
}
