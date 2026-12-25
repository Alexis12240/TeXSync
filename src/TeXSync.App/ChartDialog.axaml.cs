using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Model;
using Border = Avalonia.Controls.Border;

namespace TeXSync.App;

/// <summary>Un tipo de gráfico de Insertar › Gráfico: su clase y cómo junta las series.</summary>
internal sealed record ChartType(string Group, string Name, ChartKind Kind, bool Stacked = false, bool Percent = false)
{
    /// <summary>El mismo gráfico, de este tipo.</summary>
    public Chart Apply(Chart chart) => chart with
    {
        Kind = Kind,
        Stacked = Stacked,
        PercentStacked = Percent,
        VaryColors = Kind is ChartKind.Pie or ChartKind.Doughnut && (chart.VaryColors || chart.Kind is not (ChartKind.Pie or ChartKind.Doughnut)),
    };

    public bool Is(Chart chart) => chart.Kind == Kind && chart.PercentStacked == Percent && (chart.Stacked || chart.PercentStacked) == Stacked;
}

/// <summary>
/// Cuadro de los datos de un gráfico: arriba sus tipos en miniatura, a la izquierda una hoja con una fila por categoría y una
/// columna por serie, y a la derecha el gráfico, que cambia mientras se escribe. Devuelve el gráfico o <c>null</c> si se cancela.
/// </summary>
public sealed partial class ChartDialog : Window
{
    /// <summary>Los tipos que se pueden insertar, por grupos.</summary>
    internal static readonly ChartType[] AllTypes =
    [
        new("Columnas", "Agrupadas", ChartKind.Column), new("Columnas", "Apiladas", ChartKind.Column, true), new("Columnas", "Al 100 %", ChartKind.Column, true, true),
        new("Barras", "Agrupadas", ChartKind.Bar), new("Barras", "Apiladas", ChartKind.Bar, true), new("Barras", "Al 100 %", ChartKind.Bar, true, true),
        new("Líneas y áreas", "Líneas", ChartKind.Line), new("Líneas y áreas", "Áreas", ChartKind.Area), new("Líneas y áreas", "Áreas apiladas", ChartKind.Area, true),
        new("Partes de un todo y puntos", "Circular", ChartKind.Pie), new("Partes de un todo y puntos", "Anillo", ChartKind.Doughnut), new("Partes de un todo y puntos", "Dispersión (X Y)", ChartKind.Scatter),
    ];

    /// <summary>Los colores con que se ven las series que no dicen el suyo.</summary>
    private static readonly string[] SeriesColors = ["3E7CB1", "E07A3F", "7A9E4B", "C9A227", "8E5EA2", "3FA7A0", "C0504D", "5A6B7B"];

    private readonly Chart _chart;
    private readonly List<string> _series;
    private readonly List<(string Category, List<string> Values)> _rows;
    private readonly DispatcherTimer _soon = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private ChartType? _type;

    public ChartDialog()
        : this(Chart.Sample(ChartKind.Column))
    {
    }

    internal ChartDialog(Chart chart)
    {
        InitializeComponent();
        _chart = chart;
        _series = [.. chart.Series.Select(s => s.Name)];
        _rows = [.. chart.Categories.Select((c, k) => (c, chart.Series.Select(s => k < s.Values.Length && s.Values[k] is { } v ? v.ToString(CultureInfo.InvariantCulture) : string.Empty).ToList()))];

        // Uno que no está en la lista (líneas apiladas, por ejemplo) se queda como es mientras no se elija otro.
        _type = AllTypes.FirstOrDefault(t => t.Is(chart));
        TitleBox.Text = chart.Title;
        LegendBox.IsChecked = chart.Legend;
        TitleBox.TextChanged += (_, _) => ShowSoon();
        LegendBox.IsCheckedChanged += (_, _) => Redraw();
        _soon.Tick += (_, _) => Redraw();
        OkButton.Click += (_, _) => Close(Result());
        CancelButton.Click += (_, _) => Close(null);
        Closed += (_, _) => _soon.Stop();
        BuildTypes();
        BuildTable();
        Redraw();
    }

    private void BuildTypes()
    {
        Types.Children.Clear();
        foreach (var type in AllTypes)
        {
            var button = new Button { Classes = { "pick", "tile" }, Content = Sketches.Chart(type.Kind, type.Stacked, type.Percent, 0.86) };
            var name = type.Name == type.Group || !type.Group.Contains(' ', StringComparison.Ordinal) ? $"{type.Group}: {type.Name.ToLower(CultureInfo.CurrentCulture)}" : type.Name;
            button.Classes.Set("chosen", type == _type);
            AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);
            button.Click += (_, _) =>
            {
                _type = type;
                foreach (var other in Types.Children)
                {
                    other.Classes.Set("chosen", other == button);
                }

                Redraw();
            };
            Types.Children.Add(button);
        }
    }

    /// <summary>Al dejar de escribir un momento: dibujar el gráfico en cada tecla se notaría al escribir.</summary>
    private void ShowSoon()
    {
        _soon.Stop();
        _soon.Start();
    }

    private void Redraw()
    {
        _soon.Stop();
        var bad = _rows.SelectMany(r => r.Values).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) && Chart.Number(v) is null);
        Problem.Text = bad is null ? string.Empty : $"«{bad}» no es un número: ese punto queda vacío.";
        Preview.Content = Sketches.Real(Editing.NewChart(ChartKind.Column) with { Chart = Result() }, 460, 0.1);
    }

    private void Change(Action change)
    {
        change();
        BuildTable();
        Redraw();
    }

    /// <summary>La hoja: los nombres de las series arriba, con su color, una fila por categoría, y al final dónde añadir más.</summary>
    private void BuildTable()
    {
        Table.Children.Clear();
        Table.ColumnDefinitions = [new ColumnDefinition(new GridLength(140)), .. _series.Select(_ => new ColumnDefinition(new GridLength(104))), new ColumnDefinition(GridLength.Auto)];
        Table.RowDefinitions = [.. Enumerable.Range(0, _rows.Count + 2).Select(_ => new RowDefinition(GridLength.Auto))];
        Put(new Border { Classes = { "sheetCell", "head" }, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6, 0, 0, 0) }, 0, 0);
        for (var s = 0; s < _series.Count; s++)
        {
            var index = s;
            var color = s < _chart.Series.Length && _chart.Series[s].Color is { } own ? own : SeriesColors[s % SeriesColors.Length];
            Put(Cell(_series[s], text => _series[index] = text, "Nombre de la serie", new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Color.Parse("#" + color)), Margin = new Thickness(8, 0, 0, 0) },
                _series.Count > 1 ? () => Change(() =>
                {
                    _series.RemoveAt(index);
                    _rows.ForEach(r => r.Values.RemoveAt(index));
                }) : null, new Thickness(0, 1, 1, 1)), 0, s + 1);
        }

        for (var r = 0; r < _rows.Count; r++)
        {
            var row = r;
            Put(Cell(_rows[r].Category, text => _rows[row] = (text, _rows[row].Values), "Nombre de la categoría", null, _rows.Count > 1 ? () => Change(() => _rows.RemoveAt(row)) : null, new Thickness(1, 0, 1, 1)), r + 1, 0);
            for (var s = 0; s < _series.Count; s++)
            {
                var index = s;
                var box = new TextBox { Text = _rows[r].Values[s], TextAlignment = TextAlignment.Right, Tag = (r, s) };
                AutomationProperties.SetName(box, $"{_series[s]}, {_rows[r].Category}");
                box.TextChanged += (_, _) =>
                {
                    _rows[row].Values[index] = box.Text ?? string.Empty;
                    ShowSoon();
                };
                box.AddHandler(KeyDownEvent, Move, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                box.GotFocus += (_, _) => box.SelectAll();
                Put(new Border { Classes = { "sheetCell" }, Child = box }, r + 1, s + 1);
            }
        }

        Put(Add("Serie", () =>
        {
            _series.Add($"Serie {_series.Count + 1}");
            _rows.ForEach(r => r.Values.Add(string.Empty));
        }), 0, _series.Count + 1);
        Put(Add("Categoría", () => _rows.Add(($"Categoría {_rows.Count + 1}", [.. _series.Select(_ => string.Empty)]))), _rows.Count + 1, 0);

        void Put(Control control, int row, int column)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            Table.Children.Add(control);
        }

        Button Add(string what, Action action)
        {
            var button = new Button { Classes = { "pick", "command" }, Margin = new Thickness(2), Content = Labelled("\ue145", what) };
            button.Click += (_, _) => Change(action);
            return button;
        }
    }

    /// <summary>Un encabezado de la hoja, con el botón de quitarlo a la vista al pasar por él o al escribir en él.</summary>
    private Border Cell(string text, Action<string> changed, string name, Control? mark, Action? remove, Thickness lines)
    {
        var box = new TextBox { Text = text, FontWeight = FontWeight.SemiBold };
        AutomationProperties.SetName(box, name);
        box.TextChanged += (_, _) =>
        {
            changed(box.Text ?? string.Empty);
            ShowSoon();
        };
        var row = new DockPanel();
        if (mark is not null)
        {
            row.Children.Add(mark);
        }

        var cell = new Border { Classes = { "sheetCell", "head" }, BorderThickness = lines, Child = row };
        if (remove is not null)
        {
            var button = new Button { Classes = { "pick", "remove" }, Padding = new Thickness(3), Content = new TextBlock { Classes = { "icon" }, Text = "\ue5cd", FontSize = 14 } };
            AutomationProperties.SetName(button, "Quitar " + text);
            ToolTip.SetTip(button, "Quitar " + text);
            button.Click += (_, _) => remove();
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }

        row.Children.Add(box);
        return cell;
    }

    private static StackPanel Labelled(string icon, string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 5,
        Children = { new TextBlock { Classes = { "icon" }, Text = icon, FontSize = 17 }, new TextBlock { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center } },
    };

    /// <summary>Intro y las flechas arriba y abajo cambian de fila, como en una hoja de cálculo.</summary>
    private void Move(object? sender, KeyEventArgs e)
    {
        if (sender is TextBox { Tag: (int row, int column) } && e.Key is Key.Enter or Key.Down or Key.Up && e.KeyModifiers == KeyModifiers.None)
        {
            var next = row + (e.Key == Key.Up ? -1 : 1);
            if (Table.Children.OfType<Border>().Select(b => b.Child).OfType<TextBox>().FirstOrDefault(b => Equals(b.Tag, (next, column))) is { } box)
            {
                box.Focus();
                e.Handled = true;
            }
        }
    }

    private Chart Result()
    {
        var chart = _chart.WithData(_series, [.. _rows.Select(r => (r.Category, (IReadOnlyList<string>)r.Values))]) with
        {
            Title = string.IsNullOrWhiteSpace(TitleBox.Text) ? null : TitleBox.Text.Trim(),
            Legend = LegendBox.IsChecked == true,
        };
        return _type?.Apply(chart) ?? chart;
    }
}
