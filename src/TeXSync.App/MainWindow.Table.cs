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

    private static readonly string[] BaseColors = ["Blanco", "Negro", "Gris", "Azul grisáceo", "Azul", "Naranja", "Gris medio", "Dorado", "Celeste", "Verde"];

    /// <summary>Los colores de letra y de fondo: los del tema con sus tonos, en columnas, y los estándar.</summary>
    private static readonly (string Name, string Rgb)[] PaletteColors =
    [
        .. new[]
        {
            "FFFFFF", "000000", "E7E6E6", "44546A", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5", "70AD47",
            "F2F2F2", "7F7F7F", "D0CECE", "D6DCE4", "D9E2F3", "FBE5D5", "EDEDED", "FFF2CC", "DEEAF6", "E2EFD9",
            "D8D8D8", "595959", "AEABAB", "ADB9CA", "B4C6E7", "F7CAAC", "DBDBDB", "FEE599", "BDD6EE", "C5E0B3",
            "BFBFBF", "3F3F3F", "757070", "8496B0", "8EAADB", "F4B083", "C9C9C9", "FFD965", "9CC3E5", "A8D08D",
        }.Select((rgb, i) => (BaseColors[i % 10] + (i < 10 ? string.Empty : $", tono {i / 10}"), rgb)),
        .. FontColors.Take(10),
    ];

    private void BuildTableControls()
    {
        TableButton.Flyout = Gallery(FillTableMenu);

        ShadingButton.Flyout = Gallery(FillCellColors);
        ParagraphShadingButton.Flyout = Gallery(menu => Shading(menu, Pages.SetParagraphShading, Pages.CurrentParagraphStyle?.Shading));
        ParagraphBordersButton.Flyout = Gallery(menu => Borders(menu, Pages.SetParagraphBorders, cells: false,
            ("Abajo", BorderPreset.Bottom), ("Arriba", BorderPreset.Top), ("Izquierda", BorderPreset.Left), ("Derecha", BorderPreset.Right),
            ("Alrededor", BorderPreset.Outside), ("Entre párrafos", BorderPreset.InsideHorizontal), ("Todos", BorderPreset.All), ("Ninguno", BorderPreset.None)));
        BordersButton.Flyout = Gallery(FillCellBorders);

        SelectTableButton.Click += (_, _) => Act(Pages.SelectTable);
        DeleteTableButton.Flyout = Gallery(FillTableDeletion);
        InsertAboveButton.Click += (_, _) => Act(() => Pages.InsertRows(below: false));
        InsertBelowButton.Click += (_, _) => Act(() => Pages.InsertRows(below: true));
        InsertLeftButton.Click += (_, _) => Act(() => Pages.InsertColumns(right: false));
        InsertRightButton.Click += (_, _) => Act(() => Pages.InsertColumns(right: true));
        MergeCellsButton.Click += (_, _) => Act(Pages.MergeCells);
        var split = new SoftFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        split.Content = SplitForm(split);
        SplitCellsButton.Flyout = split;
        DistributeColumnsButton.Click += (_, _) => Act(Pages.DistributeColumns);
        DistributeRowsButton.Click += (_, _) => Act(Pages.DistributeRows);
        FitTableButton.Flyout = Gallery(menu => menu.Rows(
        [
            new("A su contenido", Sketches.TableWidth(toPage: false), Pages.FitColumnsToContent) { Detail = "Cada columna, del ancho de lo que lleva escrito" },
            new("A la página", Sketches.TableWidth(toPage: true), Pages.FitColumnsToPage) { Detail = "La tabla ocupa todo el ancho del texto" },
        ]));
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

    private static void Shading(Gallery menu, Action<string?> apply, string? current) =>
        menu.Colors(10, PaletteColors, "Sin color", current, apply, color => Sketches.ColoredText(null, color));

    private static void Borders(Gallery menu, Action<BorderPreset> apply, bool cells, params (string Name, BorderPreset Preset)[] presets) =>
        menu.Tiles(4, presets.Select(b => new Choice(b.Name, Sketches.Borders(b.Preset, cells), () => apply(b.Preset))));

    private void FillCellColors(Gallery menu) => Shading(menu, Pages.ShadeCells, null);

    private void FillCellBorders(Gallery menu) => Borders(menu, Pages.SetCellBorders, cells: true,
        ("Todos", BorderPreset.All), ("Alrededor", BorderPreset.Outside), ("Por dentro", BorderPreset.Inside), ("Ninguno", BorderPreset.None),
        ("Abajo", BorderPreset.Bottom), ("Arriba", BorderPreset.Top), ("Izquierda", BorderPreset.Left), ("Derecha", BorderPreset.Right),
        ("Entre filas", BorderPreset.InsideHorizontal), ("Entre columnas", BorderPreset.InsideVertical));

    private void FillTableDeletion(Gallery menu) => menu.Tiles(3,
    [
        new("Las filas", Sketches.DeleteFromTable(rows: true, columns: false), Pages.DeleteRows),
        new("Las columnas", Sketches.DeleteFromTable(rows: false, columns: true), Pages.DeleteColumns),
        new("Toda la tabla", Sketches.DeleteFromTable(rows: true, columns: true), Pages.DeleteTable),
    ]);

    /// <summary>Muestra las pestañas de tabla con el cursor dentro de una; si estaba abierta una de ellas, vuelve a Inicio.</summary>
    private void SyncTableControls()
    {
        var inTable = Pages.InTable;
        ShowTab(TableDesignTab, inTable);
        ShowTab(TableLayoutTab, inTable);
        if (!inTable && (Ribbon.SelectedItem == TableDesignTab || Ribbon.SelectedItem == TableLayoutTab))
        {
            Ribbon.SelectedIndex = 0;
        }

        MergeCellsButton.IsEnabled = Pages.CanMergeCells;
        HeaderRowsButton.IsChecked = inTable && Pages.HeaderRowsRepeated;
    }

    /// <summary>
    /// Insertar › Tabla: la cuadrícula, que se marca al pasar el ratón y se elige con un clic; filas y columnas a mano para
    /// las que no caben en ella, y tablas ya con su diseño.
    /// </summary>
    private void FillTableMenu(Gallery menu)
    {
        const double cell = 25;
        var title = new TextBlock { Classes = { "galleryTitle" } };
        var (rows, columns) = (0, 0);
        var grid = new Sketch((PickerColumns * cell) + 1, (PickerRows * cell) + 1, (s, c) =>
        {
            var (line, on, edge) = (new Pen(s.Brush("SubBrush")) { Brush = new Avalonia.Media.SolidColorBrush(((ISolidColorBrush)s.Brush("SubBrush")).Color, 0.6) }, s.Brush("PickBrush"), new Pen(s.Brush("BlueBrush"), 1.5));
            for (var r = 0; r < PickerRows; r++)
            {
                for (var k = 0; k < PickerColumns; k++)
                {
                    var chosen = r < rows && k < columns;
                    c.DrawRectangle(chosen ? on : s.Brush("CardBrush"), chosen ? edge : line, new Rect((k * cell) + 1.5, (r * cell) + 1.5, cell - 3, cell - 3), 3, 3);
                }
            }
        })
        { Cursor = new Cursor(StandardCursorType.Hand), Margin = new Thickness(6, 0, 6, 4), Focusable = true };
        Avalonia.Automation.AutomationProperties.SetName(grid, "Tamaño de la tabla: flechas para elegirlo e Intro para insertarla");
        Mark(0, 0);
        grid.PointerMoved += (_, e) => Mark((int)(e.GetPosition(grid).Y / cell) + 1, (int)(e.GetPosition(grid).X / cell) + 1);
        grid.PointerExited += (_, _) => Mark(0, 0);
        grid.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            Mark((int)(e.GetPosition(grid).Y / cell) + 1, (int)(e.GetPosition(grid).X / cell) + 1);
            Insert(rows, columns);
        };
        grid.KeyDown += (_, e) =>
        {
            var step = e.Key switch { Key.Right => (0, 1), Key.Left => (0, -1), Key.Down => (1, 0), Key.Up => (-1, 0), _ => (0, 0) };
            if (step != (0, 0))
            {
                e.Handled = true;
                Mark(Math.Max(rows + step.Item1, 1), Math.Max(columns + step.Item2, 1));
            }
            else if (e.Key == Key.Enter && rows > 0)
            {
                e.Handled = true;
                Insert(rows, columns);
            }
        };

        var columnsBox = new NumericUpDown { Minimum = 1, Maximum = 63, Value = 5, Increment = 1, FormatString = "0", Width = 76, Classes = { "ribbon" } };
        var rowsBox = new NumericUpDown { Minimum = 1, Maximum = 500, Value = 12, Increment = 1, FormatString = "0", Width = 76, Classes = { "ribbon" } };
        var insert = new Button { Classes = { "primary", "short" }, Content = "Insertar", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        insert.Click += (_, _) => Insert((int)(rowsBox.Value ?? 2), (int)(columnsBox.Value ?? 5));
        Avalonia.Automation.AutomationProperties.SetName(columnsBox, "Columnas");
        Avalonia.Automation.AutomationProperties.SetName(rowsBox, "Filas");

        menu.Add(title);
        menu.Add(grid);
        menu.Title("Más grande");
        menu.Add(new DockPanel
        {
            Margin = new Thickness(6, 0, 6, 4),
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { Named("Columnas", columnsBox), Named("Filas", rowsBox) } }, insert },
        });
        menu.Title("Con su diseño, de 4 × 5");
        menu.Tiles(4, TableDesigns.All.Where(d => d.Header is not null || d.Band is not null || d.Rule is not null).Take(8).Select(design => new Choice(design.Name, new Viewbox { Width = 58, Height = 40, Child = Preview(design, CurrentLook) }, () =>
        {
            Pages.InsertTable(5, 4);
            _tableDesign = design;
            Pages.ApplyTableDesign(design, CurrentLook);
        })), named: false);

        static StackPanel Named(string name, Control box) => new() { Spacing = 2, Children = { new TextBlock { Classes = { "detail" }, Text = name, FontSize = 12 }, box } };

        void Insert(int r, int c) => menu.Run(() => Pages.InsertTable(r, c));
        void Mark(int r, int c)
        {
            (rows, columns) = (Math.Min(r, PickerRows), Math.Min(c, PickerColumns));
            title.Text = rows == 0 ? "Pasa por la cuadrícula para elegir el tamaño" : $"{columns} {(columns == 1 ? "columna" : "columnas")} × {rows} {(rows == 1 ? "fila" : "filas")}";
            grid?.InvalidateVisual();
        }
    }

    /// <summary>Formulario de Dividir celdas: número de columnas y de filas.</summary>
    private StackPanel SplitForm(Flyout flyout)
    {
        var columns = new NumericUpDown { Minimum = 1, Maximum = 63, Value = 2, Increment = 1, FormatString = "0", Width = 110 };
        var rows = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 1, Increment = 1, FormatString = "0", Width = 110 };
        var accept = new Button { Classes = { "primary", "short" }, Content = "Dividir", HorizontalAlignment = HorizontalAlignment.Right };
        var picture = new Sketch(120, 72, (s, c) =>
        {
            // La celda, partida como quedará; con muchas, solo las que caben a la vista.
            var (across, down) = ((int)Math.Clamp(columns.Value ?? 1, 1, 24), (int)Math.Clamp(rows.Value ?? 1, 1, 14));
            c.DrawRectangle(s.Brush("PickBrush"), new Pen(s.Brush("BlueBrush"), 1.5), new Rect(1, 1, 118, 70), 3, 3);
            var pen = new Pen(s.Brush("BlueBrush"));
            for (var i = 1; i < across; i++)
            {
                c.DrawLine(pen, new Point(1 + (118.0 * i / across), 1), new Point(1 + (118.0 * i / across), 71));
            }

            for (var i = 1; i < down; i++)
            {
                c.DrawLine(pen, new Point(1, 1 + (70.0 * i / down)), new Point(119, 1 + (70.0 * i / down)));
            }
        }) { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4) };
        columns.ValueChanged += (_, _) => picture.InvalidateVisual();
        rows.ValueChanged += (_, _) => picture.InvalidateVisual();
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
                picture,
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
