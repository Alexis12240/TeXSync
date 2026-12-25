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
    private static readonly (string Name, string Sign, TableFunction Function)[] Functions =
    [
        ("Suma", "Σ", TableFunction.Sum), ("Promedio", "x̄", TableFunction.Average), ("Mínimo", "mín", TableFunction.Min), ("Máximo", "máx", TableFunction.Max),
        ("Contar", "n", TableFunction.Count), ("Producto", "×", TableFunction.Product),
    ];

    private static readonly (string Name, TableDirection Direction)[] Directions =
    [
        ("Las de arriba", TableDirection.Above), ("A la izquierda", TableDirection.Left), ("Las de abajo", TableDirection.Below), ("A la derecha", TableDirection.Right),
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
        Function.Show(Functions.Select(f => (f.Name, Sketches.Sign(f.Sign))));
        Direction.Show(Directions.Select(d => (d.Name, Sketches.Counted(d.Direction))));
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
            Result.Text = "Resultado: " + (preview(choice.Function, choice.Direction, choice.Picture) ?? "no hay números en esas celdas");
        }
    }

    private FormulaChoice Choice() => new(
        Functions[Math.Max(Function.SelectedIndex, 0)].Function,
        Directions[Math.Max(Direction.SelectedIndex, 0)].Direction,
        Picture.SelectedIndex > 0 ? Pictures[Picture.SelectedIndex] : null);
}
