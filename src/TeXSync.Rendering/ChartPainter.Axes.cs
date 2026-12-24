using System.Globalization;
using Avalonia;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>El área de trazado con ejes: las escalas, sus etiquetas, la cuadrícula y las líneas.</summary>
internal sealed partial class ChartPainter
{
    /// <summary>Largo de las rayitas de los ejes.</summary>
    private const double Tick = 3.1;

    private Rect _plot;
    private ChartScale _primary;
    private ChartScale _secondary;
    private ChartScale _across;
    private int _count;

    /// <summary>Una etiqueta de un eje y su lugar en él, de 0 a 1.</summary>
    private readonly record struct AxisMark(double At, FormattedText Text, double Width);

    /// <summary>Los nombres de las categorías, su giro y lo que ocupan desde el eje.</summary>
    private sealed record AxisNames(List<AxisMark> Marks, double Angle, double Size);

    private bool Horizontal => _chart.Kind == ChartKind.Bar;

    /// <summary>Con los dos ejes de números: puntos y burbujas.</summary>
    private bool Numeric => _chart.Kind == ChartKind.Scatter;

    /// <summary>Serie de un gráfico apilado; las de otra clase que lo acompañan no se apilan.</summary>
    private bool Stacks(int series) => _chart.Stacked && KindOf(series) == _chart.Kind && _chart.Kind != ChartKind.Scatter;

    private double? ValueOf(int series, int point)
    {
        var value = _chart.Series[series].Values.ElementAtOrDefault(point);
        if (!_chart.PercentStacked || !Stacks(series) || value is not { } number)
        {
            return value;
        }

        var total = StackOf(series, _chart.Series.Length).Sum(s => Math.Abs(_chart.Series[s].Values.ElementAtOrDefault(point) ?? 0));
        return total > 0 ? number / total : 0;
    }

    /// <summary>Las series que se apilan con esta, de las <paramref name="before"/> primeras.</summary>
    private IEnumerable<int> StackOf(int series, int before) =>
        Enumerable.Range(0, before).Where(s => Stacks(s) && _series[s].Secondary == _series[series].Secondary);

    /// <summary>Entre qué valores va un dato: desde cero o, si se apila, desde donde acaba el anterior de su signo.</summary>
    private (double From, double To)? Span(int series, int point)
    {
        if (_look.Variant == ChartVariant.Waterfall)
        {
            return Fall(series, point);
        }

        if (!Stacks(series))
        {
            return ValueOf(series, point) is { } alone ? (0, alone) : null;
        }

        var value = ValueOf(series, point) ?? 0;
        var together = KindOf(series) is ChartKind.Line or ChartKind.Area;
        var from = StackOf(series, series).Select(s => ValueOf(s, point) ?? 0).Where(v => together || v < 0 == value < 0).Sum();
        return (from, from + value);
    }

    private double XOf(int series, int point)
    {
        var own = _series[series].X;
        return (own.IsDefaultOrEmpty ? Chart.Number(_chart.Categories.ElementAtOrDefault(point)) : own.ElementAtOrDefault(point)) ?? point + 1;
    }

    private void DrawAxes(Rect area)
    {
        _count = _look.Variant == ChartVariant.BoxWhisker
            ? _chart.Categories.Distinct().Count()
            : Math.Max(_chart.Categories.Length, _chart.Series.Select(s => s.Values.Length).DefaultIfEmpty(0).Max());
        if (_count == 0)
        {
            return;
        }

        var categories = _look.Categories;
        var values = _look.Values;
        var second = _series.Any(s => s.Secondary) ? _look.SecondValues ?? new ChartAxis { Deleted = true } : null;

        // Los títulos de los ejes quitan sitio a sus etiquetas.
        var (across, along) = Horizontal ? (values, categories) : (categories, values);
        var (left, bottom, right) = (AxisTitle(along), AxisTitle(across), second is null ? null : AxisTitle(second));
        double Taken(FormattedText? title) => title is null ? 0 : title.Height + 9.7;
        area = new Rect(area.X + Taken(left), area.Y, Math.Max(area.Width - Taken(left) - Taken(right), 1), Math.Max(area.Height - Taken(bottom), 1));

        // El sitio de las etiquetas depende de la escala, y la escala, del sitio que dejan.
        _plot = area;
        List<AxisMark> marks = [], others = [];
        var names = new AxisNames([], 0, 0);
        for (var turn = 0; turn < 3; turn++)
        {
            _primary = ScaleOf(false, values);
            _secondary = second is null ? _primary : ScaleOf(true, second);
            _across = Numeric ? ScaleAcross(categories) : default;
            marks = Marks(_primary, values, FormatOf(false));
            others = second is null ? [] : Marks(_secondary, second, FormatOf(true));
            names = Numeric ? new AxisNames(Marks(_across, categories, _look.CategoryFormat), 0, LineHeight(categories.Text)) : Names(area);
            _plot = Place(area, marks, names, others);
        }

        if (_look.Plot is { } plot)
        {
            Fill(plot, _plot);
        }

        DrawGrid(values, [.. _primary.Ticks.Select(_primary.At)], _primary.Logarithm > 1, Horizontal);
        DrawGrid(categories, Numeric ? [.. _across.Ticks.Select(_across.At)] : [.. Enumerable.Range(0, _count + 1).Select(i => i / (double)_count)], false, !Horizontal);
        var end = AtEnd(categories, values);
        if (_look.Variant == ChartVariant.BoxWhisker)
        {
            DrawAxisLines(categories, values, second);
            DrawBoxes();
        }
        else
        {
            DrawData();
            DrawAxisLines(categories, values, second);
        }

        DrawMarks(marks, values, Horizontal, end);
        DrawNames(names, categories);
        if (second is not null)
        {
            DrawMarks(others, second, Horizontal, !end);
        }

        if (left is not null)
        {
            Write(left, new Point(area.X - 3 - (left.Height / 2), _plot.Center.Y), along.TitleText.Angle ?? -90);
        }

        if (bottom is not null)
        {
            Write(bottom, new Point(_plot.Center.X, area.Bottom + 3 + (bottom.Height / 2)));
        }

        if (right is not null)
        {
            Write(right, new Point(area.Right + 3 + (right.Height / 2), _plot.Center.Y), second!.TitleText.Angle ?? -90);
        }
    }

    private static FormattedText? AxisTitle(ChartAxis axis) => axis.Title is { } title && !axis.Deleted ? Text(title, axis.TitleText) : null;

    /// <summary>El eje de valores va al otro lado: porque lo cortan por el final o porque las categorías van al revés.</summary>
    private static bool AtEnd(ChartAxis categories, ChartAxis values) =>
        values.Labels == ChartAxisLabels.High || (values.Labels != ChartAxisLabels.Low && categories.CrossesAtEnd != categories.Reversed);

    /// <summary>Lugar en el trazado, de 0 a 1, por donde pasa el eje de las categorías.</summary>
    private double Crossing()
    {
        var values = _look.Values;
        var at = values.CrossesAtEnd ? 1
            : values.Crosses is { } cross ? double.IsNegativeInfinity(cross) ? 0 : _primary.At(cross)
            : _primary.Logarithm > 1 ? 0 : _primary.At(0);
        at = Math.Clamp(at, 0, 1);
        return values.Reversed ? 1 - at : at;
    }

    /// <summary>
    /// Lugar del eje junto al que van las categorías, y si van por encima. Con todos los datos negativos el eje queda arriba y
    /// sus nombres, igualmente debajo de él, sobre los datos.
    /// </summary>
    private (double Where, bool Over) NamesPlace(ChartAxis categories) => categories.Labels switch
    {
        ChartAxisLabels.Low => (0, false),
        ChartAxisLabels.High => (1, true),
        _ => (Crossing(), Crossing() >= 1 && (_look.Values.CrossesAtEnd || _look.Values.Reversed)),
    };

    private ChartScale ScaleOf(bool secondary, ChartAxis axis)
    {
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        for (var s = 0; s < _series.Length; s++)
        {
            var apart = Stacks(s) || _look.Variant == ChartVariant.Waterfall;
            for (var p = 0; p < _chart.Series[s].Values.Length && _series[s].Secondary == secondary; p++)
            {
                if (Span(s, p) is { } span)
                {
                    low = Math.Min(low, apart ? Math.Min(span.From, span.To) : span.To);
                    high = Math.Max(high, apart ? Math.Max(span.From, span.To) : span.To);
                }
            }
        }

        if (_chart.PercentStacked)
        {
            axis = axis with { Min = axis.Min ?? (low < 0 ? -1 : 0), Max = axis.Max ?? (high > 0 ? 1 : 0) };
        }

        if (_look.Variant == ChartVariant.Bubble)
        {
            high += Math.Max(high, 0) / 8; // Que quepa la burbuja mayor.
        }

        var line = LineHeight(axis.Text);
        return ChartScale.For(low, high, Horizontal ? (int)(_plot.Width / (2.4 * line)) : (int)((_plot.Height - (0.85 * line)) / line), axis);
    }

    private ChartScale ScaleAcross(ChartAxis axis)
    {
        var all = Enumerable.Range(0, _series.Length).SelectMany(s => Enumerable.Range(0, _chart.Series[s].Values.Length).Select(p => XOf(s, p))).DefaultIfEmpty(0).ToList();
        return ChartScale.For(all.Min(), all.Max(), (int)(_plot.Width / (2.4 * LineHeight(axis.Text))), axis);
    }

    /// <summary>El formato de los números de un eje que no dice el suyo.</summary>
    private string? FormatOf(bool secondary) =>
        _chart.PercentStacked ? "0%" : _series.Where(s => s.Secondary == secondary).Select(s => s.Format).FirstOrDefault(f => f is not null);

    private static List<AxisMark> Marks(ChartScale scale, ChartAxis axis, string? format)
    {
        if (axis.Deleted || axis.Labels == ChartAxisLabels.None)
        {
            return [];
        }

        return [.. scale.Ticks.Select(v =>
        {
            var text = Text(CellFormat.Format(v / axis.Unit, axis.Format ?? format, CultureInfo.CurrentCulture), axis.Text);
            return new AxisMark(axis.Reversed ? 1 - scale.At(v) : scale.At(v), text, text.Width);
        })];
    }

    /// <summary>
    /// Los nombres de las categorías: en una línea si caben, partidos por palabras si no y, si ni una palabra cabe, inclinados
    /// o de pie, saltándose los que hagan falta.
    /// </summary>
    private AxisNames Names(Rect area)
    {
        var axis = _look.Categories;
        if (axis.Deleted || axis.Labels == ChartAxisLabels.None)
        {
            return new AxisNames([], 0, 0);
        }

        var line = LineHeight(axis.Text);
        var band = Math.Max((Horizontal ? _plot.Height : _plot.Width) / Math.Max(axis.Between ? _count : _count - 1, 1), 1e-3);
        List<AxisMark> Take(int every, double? limit) => [.. Enumerable.Range(0, _count).Where(i => i % every == 0).Select(i =>
        {
            var text = Text(NameAt(i), axis.Text);
            if (limit is { } most && text.Width > most)
            {
                text = Text(NameAt(i), axis.Text, most);
                return new AxisMark(Along(SlotOf(i)), text, most);
            }

            return new AxisMark(Along(SlotOf(i)), text, text.Width);
        })];

        if (Horizontal)
        {
            var rows = Take(axis.LabelEvery > 0 ? axis.LabelEvery : (int)Math.Ceiling((line / band) - 1e-6), area.Width * 0.45);
            return new AxisNames(rows, 0, rows.Select(m => m.Width).DefaultIfEmpty(0).Max());
        }

        var skip = Math.Max(axis.LabelEvery, 1);
        var longest = Enumerable.Range(0, _count).Where(i => i % skip == 0).SelectMany(i => NameAt(i).Split(' ')).Distinct().Select(w => Text(w, axis.Text).Width).DefaultIfEmpty(0).Max();
        var angle = axis.Text.Angle ?? (longest <= band * skip ? 0 : band * skip >= 1.41 * line ? -45 : -90);
        if (angle == 0)
        {
            skip = axis.LabelEvery == 0 ? Math.Max((int)Math.Ceiling((longest / band) - 1e-6), 1) : skip;
            var texts = Take(skip, band * skip);
            return new AxisNames(texts, 0, texts.Select(m => m.Text.Height).DefaultIfEmpty(0).Max());
        }

        skip = axis.LabelEvery == 0 ? Math.Max((int)Math.Ceiling(((Math.Abs(angle) > 60 ? line : 1.41 * line) / band) - 1e-6), 1) : skip;
        var turned = Take(skip, null);
        var (sin, cos) = Math.SinCos(Math.Abs(angle) * Math.PI / 180);
        return new AxisNames(turned, angle, Math.Min(turned.Select(m => (m.Width * sin) + (line * cos)).DefaultIfEmpty(0).Max(), area.Height / 2));
    }

    private string NameAt(int index) => _look.Variant == ChartVariant.BoxWhisker ? _chart.Categories.Distinct().ElementAt(index) : CategoryAt(index);

    /// <summary>Lugar de una categoría en su eje: en medio de su banda o sobre su raya.</summary>
    private double SlotOf(int index) => _look.Categories.Between || _count == 1 ? (index + 0.5) / _count : index / (double)(_count - 1);

    private double Along(double slot) => _look.Categories.Reversed ? 1 - slot : slot;

    /// <summary>El área de trazado: lo que dejan las etiquetas de los ejes, o donde diga el archivo.</summary>
    private Rect Place(Rect area, List<AxisMark> marks, AxisNames names, List<AxisMark> others)
    {
        if (_look.PlotPlace is { Width: > 0, Height: > 0 } place)
        {
            area = new Rect(place.X * _width, place.Y * _height, Math.Max(place.Width * _width, 1), Math.Max(place.Height * _height, 1));
            if (place.Inner)
            {
                return area;
            }
        }

        var (categories, values) = (_look.Categories, _look.Values);
        var end = AtEnd(categories, values);
        double left = 0, right = 0, top = 0, bottom = 0;

        // Aparta sitio a un lado (el izquierdo o el de abajo, si no es el lejano).
        void Reserve(bool upright, bool far, double size)
        {
            if (upright)
            {
                (left, right) = far ? (left, Math.Max(right, size)) : (Math.Max(left, size), right);
            }
            else
            {
                (top, bottom) = far ? (Math.Max(top, size), bottom) : (top, Math.Max(bottom, size));
            }
        }

        double Size(List<AxisMark> list, ChartAxis axis) => Horizontal ? list[0].Text.Height + (Under * axis.Text.Size) : list.Max(m => m.Width) + (Beside * axis.Text.Size);
        if (marks.Count > 0)
        {
            Reserve(!Horizontal, end, Size(marks, values));
        }

        if (others.Count > 0)
        {
            Reserve(!Horizontal, !end, Size(others, _look.SecondValues!));
        }

        if (names.Marks.Count > 0)
        {
            // Las categorías que se escriben junto a un eje a media altura quitan solo lo que asoma por debajo.
            var (where, over) = NamesPlace(categories);
            var size = names.Size + ((Horizontal ? Beside : Under) * categories.Text.Size);
            Reserve(Horizontal, over, over ? size : size - (where * (Horizontal ? _plot.Width : _plot.Height)));
        }

        // La mitad de la primera y de la última etiqueta sale del trazado.
        var half = marks.Count > 0 ? (Horizontal ? marks[^1].Width : marks[0].Text.Height) / 2 : 0;
        if (Horizontal)
        {
            right = Math.Max(right, half - Air + Edge);
            top = Math.Max(top, Air - Edge);
        }
        else
        {
            top = Math.Max(top, half);
            bottom = Math.Max(bottom, half);
        }

        return new Rect(area.X + left, area.Y + top, Math.Max(area.Width - left - right, 1), Math.Max(area.Height - top - bottom, 1));
    }

    /// <summary>Punto del trazado: <paramref name="along"/> avanza por las categorías y <paramref name="up"/> por los valores, de 0 a 1.</summary>
    private Point At(double along, double up) => Horizontal
        ? new Point(_plot.X + (up * _plot.Width), _plot.Bottom - (along * _plot.Height))
        : new Point(_plot.X + (along * _plot.Width), _plot.Bottom - (up * _plot.Height));

    /// <summary>Altura de un valor en el trazado, de 0 a 1, en el eje de su serie.</summary>
    private double Up(int series, double value)
    {
        var (scale, axis) = _series[series].Secondary ? (_secondary, _look.SecondValues) : (_primary, _look.Values);
        var at = Math.Clamp(scale.At(value), 0, 1);
        return axis?.Reversed == true ? 1 - at : at;
    }

    /// <param name="places">Lugares de sus rayas, de 0 a 1.</param>
    /// <param name="upright">Las líneas son verticales.</param>
    private void DrawGrid(ChartAxis axis, List<double> places, bool logarithmic, bool upright)
    {
        void Line(Shape paint, double at)
        {
            at = axis.Reversed ? 1 - at : at;
            var (x, y) = (_plot.X + (at * _plot.Width), _plot.Bottom - (at * _plot.Height));
            Stroke(paint, upright ? new Point(x, _plot.Y) : new Point(_plot.X, y), upright ? new Point(x, _plot.Bottom) : new Point(_plot.Right, y));
        }

        if (axis.MinorGrid is { } minor && !logarithmic)
        {
            for (var i = 0; i + 1 < places.Count; i++)
            {
                for (var part = 1; part < 5; part++)
                {
                    Line(minor, places[i] + ((places[i + 1] - places[i]) * part / 5));
                }
            }
        }

        if (axis.Grid is { } grid)
        {
            places.ForEach(at => Line(grid, at));
        }
    }

    private void DrawAxisLines(ChartAxis categories, ChartAxis values, ChartAxis? second)
    {
        var crossing = Crossing();
        double side = categories.CrossesAtEnd != categories.Reversed ? 1 : 0;
        if (Numeric && !categories.CrossesAtEnd)
        {
            // Entre dos ejes de números, cada uno corta al otro en su cero.
            var at = categories.Crosses is { } cross && double.IsFinite(cross) ? cross : 0;
            side = Along(Math.Clamp(_across.Logarithm > 1 ? 0 : _across.At(at), 0, 1));
        }

        Line(values, _primary, side);
        if (second is not null)
        {
            Line(second, _secondary, 1 - side);
        }

        if (categories.Deleted)
        {
            return;
        }

        Stroke(categories.Line, At(0, crossing), At(1, crossing));
        var parts = Math.Max(categories.Between ? _count : _count - 1, 1);
        IEnumerable<double> places = Numeric ? _across.Ticks.Select(_across.At) : parts > 200 ? [] : Enumerable.Range(0, parts + 1).Select(i => i / (double)parts);
        foreach (var place in places)
        {
            TickAt(categories, At(Along(place), crossing), Horizontal, crossing >= 1 ? 1 : -1);
        }

        void Line(ChartAxis axis, ChartScale scale, double along)
        {
            if (axis.Deleted)
            {
                return;
            }

            Stroke(axis.Line, At(along, 0), At(along, 1));
            foreach (var value in scale.Ticks)
            {
                TickAt(axis, At(along, axis.Reversed ? 1 - scale.At(value) : scale.At(value)), !Horizontal, along >= 1 ? 1 : -1);
            }
        }
    }

    /// <param name="flat">La rayita es horizontal.</param>
    /// <param name="outside">Hacia dónde queda fuera: 1 a la derecha o arriba, -1 a la izquierda o abajo.</param>
    private void TickAt(ChartAxis axis, Point at, bool flat, int outside)
    {
        if (axis.Ticks != ChartTicks.None)
        {
            var direction = (flat ? new Vector(outside, 0) : new Vector(0, -outside)) * Tick;
            Stroke(axis.Line, axis.Ticks == ChartTicks.In ? at : at + direction, axis.Ticks == ChartTicks.Out ? at : at - direction);
        }
    }

    /// <param name="flat">El eje es horizontal.</param>
    /// <param name="far">Van a la derecha o arriba.</param>
    private void DrawMarks(List<AxisMark> marks, ChartAxis axis, bool flat, bool far)
    {
        var way = far ? 1 : -1;
        foreach (var (at, text, _) in marks)
        {
            Write(text, flat
                ? new Point(_plot.X + (at * _plot.Width), (far ? _plot.Y : _plot.Bottom) - (way * ((Under * axis.Text.Size) + (text.Height / 2))))
                : new Point((far ? _plot.Right : _plot.X) + (way * ((Beside * axis.Text.Size) + (text.Width / 2))), _plot.Bottom - (at * _plot.Height)));
        }
    }

    private void DrawNames(AxisNames names, ChartAxis axis)
    {
        var (where, over) = NamesPlace(axis);
        var way = over ? 1 : -1;
        var (sin, cos) = Math.SinCos(Math.Abs(names.Angle) * Math.PI / 180);
        foreach (var (at, text, width) in names.Marks)
        {
            var from = At(at, where);
            if (Horizontal)
            {
                Write(text, new Point(from.X + (way * ((Beside * axis.Text.Size) + (width / 2))), from.Y));
                continue;
            }

            var y = from.Y - (way * Under * axis.Text.Size);
            if (names.Angle == 0)
            {
                Write(text, new Point(from.X, y - (way * text.Height / 2)));
                continue;
            }

            // Girado, el final del texto queda bajo su sitio (o el principio, si va hacia abajo).
            var lean = names.Angle < 0 ? -1 : 1;
            Write(text, new Point(from.X + (lean * width / 2 * cos), y - (way * ((width / 2 * sin) + (text.Height / 2 * cos)))), names.Angle);
        }
    }
}
