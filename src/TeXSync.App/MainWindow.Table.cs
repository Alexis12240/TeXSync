using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using TeXSync.Model;
using Border = Avalonia.Controls.Border;

namespace TeXSync.App;

/// <summary>
/// Herramientas de tabla, como en Word: Insertar › Tabla con la cuadrícula para elegir el tamaño, y las pestañas
/// contextuales Diseño de tabla y Disposición de tabla, que aparecen con el cursor dentro de una tabla.
/// </summary>
public sealed partial class MainWindow
{
    private const int PickerColumns = 10;
    private const int PickerRows = 8;

    /// <summary>Colores de Sombreado: los temas claros y oscuros más usados, en filas de diez.</summary>
    private static readonly string[] ShadingColors =
    [
        "FFFFFF", "000000", "E7E6E6", "44546A", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5", "70AD47",
        "F2F2F2", "7F7F7F", "D0CECE", "D6DCE4", "D9E2F3", "FBE5D5", "EDEDED", "FFF2CC", "DEEAF6", "E2EFD9",
        "D8D8D8", "595959", "AEABAB", "ADB9CA", "B4C6E7", "F7CAAC", "DBDBDB", "FEE599", "BDD6EE", "C5E0B3",
        "BFBFBF", "3F3F3F", "757070", "8496B0", "8EAADB", "F4B083", "C9C9C9", "FFD965", "9CC3E5", "A8D08D",
        "C00000", "FF0000", "FFC000", "FFFF00", "92D050", "00B050", "00B0F0", "0070C0", "002060", "7030A0",
    ];

    private void BuildTableControls()
    {
        TableButton.Flyout = TablePicker();

        var shading = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        shading.Content = ShadingPalette(shading, Pages.ShadeCells);
        ShadingButton.Flyout = shading;

        // Los mismos colores y bordes, para los párrafos (grupo Párrafo de Inicio).
        var paragraphShading = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        paragraphShading.Content = ShadingPalette(paragraphShading, Pages.SetParagraphShading);
        ParagraphShadingButton.Flyout = paragraphShading;
        ParagraphBordersButton.Flyout = Menu(
            Item("\ue229", "Borde inferior", null, () => Pages.SetParagraphBorders(BorderPreset.Bottom)),
            Item("\ue232", "Borde superior", null, () => Pages.SetParagraphBorders(BorderPreset.Top)),
            Item("\ue22e", "Borde izquierdo", null, () => Pages.SetParagraphBorders(BorderPreset.Left)),
            Item("\ue230", "Borde derecho", null, () => Pages.SetParagraphBorders(BorderPreset.Right)),
            Item("\ue22a", "Sin borde", null, () => Pages.SetParagraphBorders(BorderPreset.None)),
            Item("\ue228", "Todos los bordes", null, () => Pages.SetParagraphBorders(BorderPreset.All)),
            Item("\ue22f", "Bordes externos", null, () => Pages.SetParagraphBorders(BorderPreset.Outside)),
            Item("\ue22c", "Borde entre párrafos", null, () => Pages.SetParagraphBorders(BorderPreset.InsideHorizontal)));

        BordersButton.Flyout = Menu(
            Item("\ue229", "Borde inferior", null, () => Pages.SetCellBorders(BorderPreset.Bottom)),
            Item("\ue232", "Borde superior", null, () => Pages.SetCellBorders(BorderPreset.Top)),
            Item("\ue22e", "Borde izquierdo", null, () => Pages.SetCellBorders(BorderPreset.Left)),
            Item("\ue230", "Borde derecho", null, () => Pages.SetCellBorders(BorderPreset.Right)),
            Item("\ue22a", "Sin borde", null, () => Pages.SetCellBorders(BorderPreset.None)),
            Item("\ue228", "Todos los bordes", null, () => Pages.SetCellBorders(BorderPreset.All)),
            Item("\ue22f", "Bordes externos", null, () => Pages.SetCellBorders(BorderPreset.Outside)),
            Item("\ue22d", "Bordes internos", null, () => Pages.SetCellBorders(BorderPreset.Inside)),
            Item("\ue22c", "Borde horizontal interno", null, () => Pages.SetCellBorders(BorderPreset.InsideHorizontal)),
            Item("\ue233", "Borde vertical interno", null, () => Pages.SetCellBorders(BorderPreset.InsideVertical)));

        SelectTableButton.Click += (_, _) => Act(Pages.SelectTable);
        DeleteTableButton.Flyout = Menu(
            Item("\ue872", "Eliminar filas", null, Pages.DeleteRows),
            Item("\ue872", "Eliminar columnas", null, Pages.DeleteColumns),
            Item("\ue872", "Eliminar tabla", null, Pages.DeleteTable));
        InsertAboveButton.Click += (_, _) => Act(() => Pages.InsertRows(below: false));
        InsertBelowButton.Click += (_, _) => Act(() => Pages.InsertRows(below: true));
        InsertLeftButton.Click += (_, _) => Act(() => Pages.InsertColumns(right: false));
        InsertRightButton.Click += (_, _) => Act(() => Pages.InsertColumns(right: true));
        MergeCellsButton.Click += (_, _) => Act(Pages.MergeCells);
        var split = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        split.Content = SplitForm(split);
        SplitCellsButton.Flyout = split;
        DistributeColumnsButton.Click += (_, _) => Act(Pages.DistributeColumns);
        HeaderRowsButton.Click += (_, _) => Act(Pages.ToggleHeaderRows);
        SortTableButton.Click += async (_, _) =>
        {
            var columns = Pages.SortColumns;
            if (columns.Count == 0)
            {
                Status.Text = "Esta tabla no se puede ordenar: tiene celdas combinadas en vertical o filas con columnas distintas.";
                return;
            }

            if (await new SortDialog(columns).ShowDialog<SortChoice?>(this) is { } sort)
            {
                Act(() => Pages.SortTable(sort.Column, sort.Descending, sort.Header));
            }
        };
        FormulaButton.Click += async (_, _) =>
        {
            if (await new FormulaDialog(Pages.FormulaPreview).ShowDialog<FormulaChoice?>(this) is { } formula)
            {
                Act(() => Pages.InsertFormula(formula.Function, formula.Direction, formula.Picture));
            }
        };

        foreach (var vertical in new[] { CellAlignment.Top, CellAlignment.Center, CellAlignment.Bottom })
        {
            foreach (var horizontal in new[] { ParagraphAlignment.Left, ParagraphAlignment.Center, ParagraphAlignment.Right })
            {
                var button = new Button { Classes = { "ribbon" }, Padding = new Thickness(4), Content = AlignmentGlyph(vertical, horizontal) };
                ToolTip.SetTip(button, $"Alinear {VerticalName(vertical)} {HorizontalName(horizontal)}");
                button.Click += (_, _) => Act(() => Pages.AlignCells(vertical, horizontal));
                CellAlignmentGrid.Children.Add(button);
            }
        }
    }

    /// <summary>Muestra las pestañas de tabla con el cursor dentro de una; si estaba abierta una de ellas, vuelve a Inicio.</summary>
    private void SyncTableControls()
    {
        var inTable = Pages.InTable;
        TableDesignTab.IsVisible = TableLayoutTab.IsVisible = inTable;
        if (!inTable && (Ribbon.SelectedItem == TableDesignTab || Ribbon.SelectedItem == TableLayoutTab))
        {
            Ribbon.SelectedIndex = 0;
        }

        MergeCellsButton.IsEnabled = Pages.CanMergeCells;
        HeaderRowsButton.IsChecked = inTable && Pages.HeaderRowsRepeated;
    }

    /// <summary>
    /// Cuadrícula de Insertar › Tabla: al pasar el ratón se marcan las celdas y el título dice el tamaño; al hacer
    /// clic se inserta. Debajo, filas y columnas a mano para tablas mayores que la cuadrícula.
    /// </summary>
    private Flyout TablePicker()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        var title = new TextBlock { Text = "Insertar tabla", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        var grid = new UniformGrid { Rows = PickerRows, Columns = PickerColumns };
        var squares = new Border[PickerRows, PickerColumns];
        var accent = (IBrush?)Application.Current!.FindResource("SystemControlHighlightAccentBrush") ?? Brushes.SteelBlue;

        void Mark(int rows, int columns)
        {
            title.Text = rows == 0 ? "Insertar tabla" : $"Tabla de {columns} x {rows}";
            for (var r = 0; r < PickerRows; r++)
            {
                for (var c = 0; c < PickerColumns; c++)
                {
                    squares[r, c].Background = r < rows && c < columns ? accent : Brushes.White;
                }
            }
        }

        for (var r = 0; r < PickerRows; r++)
        {
            for (var c = 0; c < PickerColumns; c++)
            {
                var (rows, columns) = (r + 1, c + 1);
                var square = new Border
                {
                    Width = 16,
                    Height = 16,
                    Margin = new Thickness(1),
                    Background = Brushes.White,
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    Cursor = new Cursor(StandardCursorType.Hand),
                };
                square.PointerEntered += (_, _) => Mark(rows, columns);
                square.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    flyout.Hide();
                    Act(() => Pages.InsertTable(rows, columns));
                };
                squares[r, c] = square;
                grid.Children.Add(square);
            }
        }

        grid.PointerExited += (_, _) => Mark(0, 0);

        var rowsBox = new NumericUpDown { Minimum = 1, Maximum = 500, Value = 2, Increment = 1, FormatString = "0", Width = 110 };
        var columnsBox = new NumericUpDown { Minimum = 1, Maximum = 63, Value = 5, Increment = 1, FormatString = "0", Width = 110 };
        var insert = new Button { Content = "Insertar", HorizontalAlignment = HorizontalAlignment.Right };
        insert.Click += (_, _) =>
        {
            flyout.Hide();
            Act(() => Pages.InsertTable((int)(rowsBox.Value ?? 2), (int)(columnsBox.Value ?? 5)));
        };

        flyout.Content = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                title,
                grid,
                new Separator(),
                Labeled("Columnas:", columnsBox),
                Labeled("Filas:", rowsBox),
                insert,
            },
        };
        flyout.Opening += (_, _) => Mark(0, 0);
        return flyout;
    }

    /// <summary>Paleta de Sombreado con "Sin color" arriba, como en Word.</summary>
    private StackPanel ShadingPalette(Flyout flyout, Action<string?> apply)
    {
        var none = new Button { Classes = { "ribbon" }, Content = "Sin color", HorizontalAlignment = HorizontalAlignment.Stretch };
        none.Click += (_, _) =>
        {
            flyout.Hide();
            Act(() => apply(null));
        };
        var swatches = new UniformGrid { Columns = 10 };
        foreach (var color in ShadingColors)
        {
            var swatch = new Button
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(1),
                Padding = new Thickness(0),
                Background = new SolidColorBrush(Color.Parse("#" + color)),
                BorderBrush = Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(0),
            };
            ToolTip.SetTip(swatch, "#" + color);
            swatch.Click += (_, _) =>
            {
                flyout.Hide();
                Act(() => apply(color));
            };
            swatches.Children.Add(swatch);
        }

        return new StackPanel { Spacing = 6, Children = { none, swatches } };
    }

    /// <summary>Formulario de Dividir celdas: número de columnas y de filas.</summary>
    private StackPanel SplitForm(Flyout flyout)
    {
        var columns = new NumericUpDown { Minimum = 1, Maximum = 63, Value = 2, Increment = 1, FormatString = "0", Width = 110 };
        var rows = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 1, Increment = 1, FormatString = "0", Width = 110 };
        var accept = new Button { Content = "Aceptar", HorizontalAlignment = HorizontalAlignment.Right };
        accept.Click += (_, _) =>
        {
            flyout.Hide();
            Act(() => Pages.SplitCell((int)(columns.Value ?? 2), (int)(rows.Value ?? 1)));
        };
        return new StackPanel
        {
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Dividir celdas", FontWeight = FontWeight.SemiBold },
                Labeled("Número de columnas:", columns),
                Labeled("Número de filas:", rows),
                accept,
            },
        };
    }

    private static DockPanel Labeled(string label, Control field) => new DockPanel
    {
        Children =
        {
            new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Width = 140 },
            field,
        },
    };

    /// <summary>Dibujo de los botones de Alineación: tres líneas de texto en la esquina o el centro de la celda.</summary>
    private static Border AlignmentGlyph(CellAlignment vertical, ParagraphAlignment horizontal)
    {
        var lines = new StackPanel
        {
            Spacing = 2,
            VerticalAlignment = vertical switch
            {
                CellAlignment.Center => VerticalAlignment.Center,
                CellAlignment.Bottom => VerticalAlignment.Bottom,
                _ => VerticalAlignment.Top,
            },
        };
        var align = horizontal switch
        {
            ParagraphAlignment.Center => HorizontalAlignment.Center,
            ParagraphAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };
        foreach (var width in new[] { 10.0, 6, 10 })
        {
            lines.Children.Add(new Border { Width = width, Height = 1.5, Background = Brushes.DimGray, HorizontalAlignment = align });
        }

        return new Border
        {
            Width = 16,
            Height = 16,
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(0.5),
            Padding = new Thickness(1.5),
            Child = lines,
        };
    }

    private static string VerticalName(CellAlignment alignment) => alignment switch
    {
        CellAlignment.Center => "al centro",
        CellAlignment.Bottom => "abajo",
        _ => "arriba",
    };

    private static string HorizontalName(ParagraphAlignment alignment) => alignment switch
    {
        ParagraphAlignment.Center => "en el centro",
        ParagraphAlignment.Right => "a la derecha",
        _ => "a la izquierda",
    };
}
