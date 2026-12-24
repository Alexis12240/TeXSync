using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Diseño de tabla: la galería de estilos y sus opciones (encabezado, totales, bandas, primera columna).</summary>
public sealed partial class MainWindow
{
    /// <summary>El último diseño elegido: al cambiar una opción se vuelve a aplicar con ella.</summary>
    private TableDesign? _tableDesign;

    private TableLook CurrentLook => new(
        HeaderRowBox.IsChecked == true,
        FirstColumnBox.IsChecked == true,
        LastRowBox.IsChecked == true,
        BandedRowsBox.IsChecked == true,
        BandedColumnsBox.IsChecked == true);

    private void BuildTableDesignControls()
    {
        foreach (var design in TableDesigns.All)
        {
            var button = new Button { Classes = { "ribbon" }, Padding = new Thickness(3), Margin = new Thickness(1), Content = Preview(design, CurrentLook) };
            ToolTip.SetTip(button, design.Name);
            button.Click += (_, _) =>
            {
                _tableDesign = design;
                Act(() => Pages.ApplyTableDesign(design, CurrentLook));
            };
            TableDesignGallery.Children.Add(button);
        }

        foreach (var box in new[] { HeaderRowBox, LastRowBox, BandedRowsBox, FirstColumnBox, BandedColumnsBox })
        {
            box.IsCheckedChanged += (_, _) =>
            {
                // Las muestras de la galería siguen a las opciones, como en Word.
                for (var i = 0; i < TableDesigns.All.Length; i++)
                {
                    ((Button)TableDesignGallery.Children[i]).Content = Preview(TableDesigns.All[i], CurrentLook);
                }

                if (_tableDesign is { } design && Pages.InTable)
                {
                    Act(() => Pages.ApplyTableDesign(design, CurrentLook));
                }
            };
        }
    }

    /// <summary>Muestra del diseño: una tabla de cinco filas y cuatro columnas dibujada con sus colores.</summary>
    private static Canvas Preview(TableDesign design, TableLook look)
    {
        const int Rows = 5;
        const int Columns = 4;
        const double Width = 13;
        const double Height = 7;
        var canvas = new Canvas { Width = Columns * Width, Height = Rows * Height, Background = Brushes.White };
        var header = look.HeaderRow;
        for (var r = 0; r < Rows; r++)
        {
            for (var c = 0; c < Columns; c++)
            {
                var body = r - (header ? 1 : 0);
                var fill = header && r == 0 ? design.Header
                    : look.LastRow && r == Rows - 1 ? null
                    : look.BandedRows && body % 2 == 0 ? design.Band
                    : look.BandedColumns && c % 2 == (look.FirstColumn ? 1 : 0) ? design.Band
                    : null;
                if (fill is not null)
                {
                    canvas.Children.Add(Cell(c * Width, r * Height, Width, Height, Brush(fill)));
                }

                // Una raya por celda en lugar del texto: más gruesa donde el diseño pone negrita.
                var strong = (header && r == 0) || (look.LastRow && r == Rows - 1) || (look.FirstColumn && c == 0);
                var ink = header && r == 0 && design.HeaderText is { } text ? Brush(text) : new SolidColorBrush(Color.Parse("#555C72"));
                canvas.Children.Add(Cell((c * Width) + 3, (r * Height) + 3, Width - 6, strong ? 1.6 : 1, ink));
            }
        }

        void Line(TeXSync.Model.Border? border, double x1, double y1, double x2, double y2)
        {
            if (border is { IsVisible: true } b)
            {
                canvas.Children.Add(new Line { StartPoint = new Point(x1, y1), EndPoint = new Point(x2, y2), Stroke = Brush(b.Color ?? "000000"), StrokeThickness = Math.Clamp(b.WidthPoints, 0.6, 1.6) });
            }
        }

        var lines = design.Lines;
        for (var r = 1; r < Rows; r++)
        {
            Line(lines.InsideHorizontal, 0, r * Height, Columns * Width, r * Height);
        }

        for (var c = 1; c < Columns; c++)
        {
            Line(lines.InsideVertical, c * Width, 0, c * Width, Rows * Height);
        }

        Line(lines.Top, 0, 0.5, Columns * Width, 0.5);
        Line(lines.Bottom, 0, (Rows * Height) - 0.5, Columns * Width, (Rows * Height) - 0.5);
        Line(lines.Left, 0.5, 0, 0.5, Rows * Height);
        Line(lines.Right, (Columns * Width) - 0.5, 0, (Columns * Width) - 0.5, Rows * Height);
        if (design.Rule is { } rule)
        {
            if (header)
            {
                Line(rule, 0, Height, Columns * Width, Height);
            }

            if (look.LastRow)
            {
                Line(rule, 0, (Rows - 1) * Height, Columns * Width, (Rows - 1) * Height);
            }
        }

        return canvas;
    }

    private static Rectangle Cell(double x, double y, double width, double height, IBrush fill)
    {
        var cell = new Rectangle { Width = width, Height = height, Fill = fill };
        Canvas.SetLeft(cell, x);
        Canvas.SetTop(cell, y);
        return cell;
    }

    private static SolidColorBrush Brush(string rgb) => new(Color.Parse("#" + rgb));
}
