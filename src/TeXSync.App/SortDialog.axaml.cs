using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro Ordenar.</summary>
internal sealed record SortChoice(int Column, bool Descending, bool Header);

/// <summary>Cuadro Ordenar de una tabla, como el de Word: columna, sentido y si la primera fila es encabezado.</summary>
public sealed partial class SortDialog : Window
{
    public SortDialog()
        : this([])
    {
    }

    /// <param name="columns">Texto de la primera fila de cada columna.</param>
    internal SortDialog(IReadOnlyList<string> columns)
    {
        InitializeComponent();
        void Names() => Column.ItemsSource = columns.Select((text, i) => Header.IsChecked == true && text.Length > 0 ? text : $"Columna {i + 1}").ToList();
        Names();
        Column.SelectedIndex = 0;
        Order.Show([("De menor a mayor", Sketches.Sorted(descending: false)), ("De mayor a menor", Sketches.Sorted(descending: true))]);
        Order.SelectedIndex = 0;
        Header.IsCheckedChanged += (_, _) =>
        {
            var selected = Column.SelectedIndex;
            Names();
            Column.SelectedIndex = selected;
        };
        OkButton.Click += (_, _) => Close(new SortChoice(Math.Max(Column.SelectedIndex, 0), Order.SelectedIndex == 1, Header.IsChecked == true));
        CancelButton.Click += (_, _) => Close(null);
    }
}
