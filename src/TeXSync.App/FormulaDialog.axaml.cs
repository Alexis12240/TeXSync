using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro Fórmula.</summary>
internal sealed record FormulaChoice(TableFunction Function, TableDirection Direction, string? Picture);

/// <summary>
/// Cuadro Fórmula de una tabla, como el de Word: función, celdas y formato, con el resultado que tendrá en la celda.
/// Se guarda como el campo de Word (<c>=SUM(ABOVE)</c>), que Word recalcula con F9.
/// </summary>
public sealed partial class FormulaDialog : Window
{
    private static readonly (string Name, TableFunction Function)[] Functions =
    [
        ("Suma", TableFunction.Sum), ("Promedio", TableFunction.Average), ("Mínimo", TableFunction.Min), ("Máximo", TableFunction.Max),
        ("Contar", TableFunction.Count), ("Producto", TableFunction.Product),
    ];

    private static readonly (string Name, TableDirection Direction)[] Directions =
    [
        ("de arriba", TableDirection.Above), ("de la izquierda", TableDirection.Left), ("de abajo", TableDirection.Below), ("de la derecha", TableDirection.Right),
    ];

    private static readonly string[] Pictures = ["(general)", "0", "0.00", "#,##0", "#,##0.00", "$#,##0.00", "0%", "0.00%"];

    public FormulaDialog()
        : this((_, _, _) => null)
    {
    }

    /// <param name="preview">Resultado de la fórmula en la celda del cursor.</param>
    internal FormulaDialog(Func<TableFunction, TableDirection, string?, string?> preview)
    {
        InitializeComponent();
        Function.ItemsSource = Functions.Select(f => f.Name).ToList();
        Direction.ItemsSource = Directions.Select(d => d.Name).ToList();
        Picture.ItemsSource = Pictures;
        (Function.SelectedIndex, Direction.SelectedIndex, Picture.SelectedIndex) = (0, 0, 0);
        Function.SelectionChanged += (_, _) => Show();
        Direction.SelectionChanged += (_, _) => Show();
        Picture.SelectionChanged += (_, _) => Show();
        OkButton.Click += (_, _) => Close(Choice());
        CancelButton.Click += (_, _) => Close(null);
        Show();

        void Show()
        {
            var choice = Choice();
            Code.Text = Editing.FormulaField(choice.Function, choice.Direction, choice.Picture);
            Result.Text = "Resultado: " + (preview(choice.Function, choice.Direction, choice.Picture) ?? "—");
        }
    }

    private FormulaChoice Choice() => new(
        Functions[Math.Max(Function.SelectedIndex, 0)].Function,
        Directions[Math.Max(Direction.SelectedIndex, 0)].Direction,
        Picture.SelectedIndex > 0 ? Pictures[Picture.SelectedIndex] : null);
}
