using System.Globalization;
using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Cuadro de los datos de un gráfico, como la hoja de datos de Word: el título, la clase, si se apila, la leyenda y
/// una tabla con una fila por categoría y una columna por serie. Devuelve el gráfico cambiado o <c>null</c> si se cancela.
/// </summary>
public sealed partial class ChartDialog : Window
{
    /// <summary>Las clases de gráfico, con su nombre en Insertar › Gráfico.</summary>
    internal static readonly (string Name, ChartKind Kind)[] Kinds =
    [
        ("Columnas", ChartKind.Column),
        ("Barras", ChartKind.Bar),
        ("Líneas", ChartKind.Line),
        ("Áreas", ChartKind.Area),
        ("Circular", ChartKind.Pie),
        ("Anillo", ChartKind.Doughnut),
        ("Dispersión (X Y)", ChartKind.Scatter),
    ];

    private readonly Chart _chart;
    private readonly List<string> _series;
    private readonly List<(string Category, List<string> Values)> _rows;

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
        TitleBox.Text = chart.Title;
        KindBox.ItemsSource = Kinds.Select(k => k.Name).ToList();
        KindBox.SelectedIndex = Array.FindIndex(Kinds, k => k.Kind == chart.Kind);
        StackedBox.IsChecked = chart.Stacked && !chart.PercentStacked;
        PercentBox.IsChecked = chart.PercentStacked;
        LegendBox.IsChecked = chart.Legend;
        KindBox.SelectionChanged += (_, _) => SyncStacking();
        StackedBox.IsCheckedChanged += (_, _) => PercentBox.IsChecked = PercentBox.IsChecked == true && StackedBox.IsChecked != true;
        PercentBox.IsCheckedChanged += (_, _) => StackedBox.IsChecked = StackedBox.IsChecked == true && PercentBox.IsChecked != true;
        SyncStacking();

        AddRowButton.Click += (_, _) => Change(() => _rows.Add(($"Categoría {_rows.Count + 1}", [.. _series.Select(_ => string.Empty)])));
        RemoveRowButton.Click += (_, _) => Change(() => _rows.RemoveAt(_rows.Count - 1), _rows.Count > 1);
        AddSeriesButton.Click += (_, _) => Change(() =>
        {
            _series.Add($"Serie {_series.Count + 1}");
            _rows.ForEach(r => r.Values.Add(string.Empty));
        });
        RemoveSeriesButton.Click += (_, _) => Change(() =>
        {
            _series.RemoveAt(_series.Count - 1);
            _rows.ForEach(r => r.Values.RemoveAt(r.Values.Count - 1));
        }, _series.Count > 1);
        OkButton.Click += (_, _) => Close(Result());
        CancelButton.Click += (_, _) => Close(null);
        BuildTable();
    }

    private ChartKind Kind => KindBox.SelectedIndex is >= 0 and var index && index < Kinds.Length ? Kinds[index].Kind : _chart.Kind;

    /// <summary>Solo se apilan las columnas, las barras, las líneas y las áreas.</summary>
    private void SyncStacking() => StackedBox.IsEnabled = PercentBox.IsEnabled = Kind is ChartKind.Column or ChartKind.Bar or ChartKind.Line or ChartKind.Area;

    private void Change(Action change, bool allowed = true)
    {
        if (allowed)
        {
            change();
            BuildTable();
        }
    }

    /// <summary>La tabla: la esquina vacía, los nombres de las series arriba y una fila por categoría.</summary>
    private void BuildTable()
    {
        Table.Children.Clear();
        Table.ColumnDefinitions.Clear();
        Table.RowDefinitions.Clear();
        for (var c = 0; c <= _series.Count; c++)
        {
            Table.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(c == 0 ? 160 : 110)));
        }

        for (var r = 0; r <= _rows.Count; r++)
        {
            Table.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        void Cell(int row, int column, string text, Action<string> changed, bool header)
        {
            var box = new TextBox { Text = text, Margin = new Avalonia.Thickness(1), FontWeight = header ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal };
            box.TextChanged += (_, _) => changed(box.Text ?? string.Empty);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, column);
            Table.Children.Add(box);
        }

        for (var s = 0; s < _series.Count; s++)
        {
            var index = s;
            Cell(0, s + 1, _series[s], text => _series[index] = text, header: true);
        }

        for (var r = 0; r < _rows.Count; r++)
        {
            var row = r;
            Cell(r + 1, 0, _rows[r].Category, text => _rows[row] = (text, _rows[row].Values), header: true);
            for (var s = 0; s < _series.Count; s++)
            {
                var index = s;
                Cell(r + 1, s + 1, _rows[r].Values[s], text => _rows[row].Values[index] = text, header: false);
            }
        }
    }

    private Chart Result()
    {
        var kind = Kind;
        var stacks = StackedBox.IsEnabled;
        var percent = stacks && PercentBox.IsChecked == true;
        return _chart.WithData(_series, [.. _rows.Select(r => (r.Category, (IReadOnlyList<string>)r.Values))]) with
        {
            Kind = kind,
            Title = string.IsNullOrWhiteSpace(TitleBox.Text) ? null : TitleBox.Text.Trim(),
            Stacked = percent || (stacks && StackedBox.IsChecked == true),
            PercentStacked = percent,
            Legend = LegendBox.IsChecked == true,
            VaryColors = kind is ChartKind.Pie or ChartKind.Doughnut && (_chart.VaryColors || _chart.Kind is not (ChartKind.Pie or ChartKind.Doughnut)),
        };
    }
}
