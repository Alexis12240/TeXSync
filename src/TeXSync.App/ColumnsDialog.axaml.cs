using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Cuadro Columnas, como el de Word: cuántas, su ancho y el espacio entre ellas. Todas iguales, solo se pide el espacio; si no, el ancho
/// de cada una, y la última se queda con lo que dejan las demás para que siempre quepan justas.
/// </summary>
public sealed partial class ColumnsDialog : Window
{
    /// <summary>Lo menos que puede medir una columna: 1 cm.</summary>
    private const decimal Narrowest = 1;

    public sealed record Result(TextColumns? Columns, PageScope Scope);

    private readonly decimal _text;
    private readonly List<(decimal Width, decimal Space)> _columns = [];
    private bool _filling;

    public ColumnsDialog()
        : this(PageSetup.Default, default)
    {
    }

    public ColumnsDialog(PageSetup page, PageBinding binding)
    {
        InitializeComponent();
        _text = Cm(page.TextWidth(binding));
        var now = page.Columns;
        CountBox.Maximum = Math.Clamp(Math.Floor(_text / (Narrowest + 0.25m)), 1, 12);
        CountBox.Value = Math.Min(now?.Count ?? 1, CountBox.Maximum);
        EqualBox.IsChecked = now is null || now.Widths.IsEmpty;
        LineBox.IsChecked = now?.Separator == true;
        if (now is { Widths.IsEmpty: false })
        {
            _columns.AddRange(now.Widths.Select(w => (Cm(w.Width), Cm(w.Space))));
        }
        else
        {
            Share(Cm(now?.Spacing ?? TextColumns.DefaultSpacing));
        }

        CountBox.ValueChanged += (_, _) =>
        {
            Share(_columns.Count > 1 ? _columns[0].Space : Cm(TextColumns.DefaultSpacing));
            Fill();
        };
        EqualBox.IsCheckedChanged += (_, _) =>
        {
            Share(_columns.Count > 1 ? _columns[0].Space : Cm(TextColumns.DefaultSpacing));
            Fill();
        };
        LineBox.IsCheckedChanged += (_, _) => Refresh();
        OkButton.Click += (_, _) => Close(new Result(Columns, (PageScope)Math.Max(ApplyTo.SelectedIndex, 0)));
        CancelButton.Click += (_, _) => Close(null);
        Fill();
    }

    /// <summary>Las medidas que se escriben, por columna.</summary>
    internal List<(NumericUpDown Width, NumericUpDown? Space)> Boxes { get; } = [];

    private int Count => (int)(CountBox.Value ?? 1);

    private bool Equal => EqualBox.IsChecked == true;

    /// <summary>Las columnas elegidas; <c>null</c> si es una sola.</summary>
    internal TextColumns? Columns => Count < 2 ? null
        : new TextColumns(Count, Length(_columns[0].Space), LineBox.IsChecked == true) { Widths = Equal ? [] : [.. _columns.Select(c => (Length(c.Width), Length(c.Space)))] };

    private static decimal Cm(Length length) => Math.Round((decimal)length.Inches * 2.54m, 2);

    private static Length Length(decimal cm) => Model.Length.FromMillimeters((double)cm * 10);

    /// <summary>Reparte el ancho del texto por igual, con <paramref name="space"/> entre columnas mientras quepa.</summary>
    private void Share(decimal space)
    {
        var count = Count;
        space = count < 2 ? 0 : Math.Clamp(space, 0, Math.Max((_text - (count * Narrowest)) / (count - 1), 0));
        var width = (_text - (space * (count - 1))) / count;
        _columns.Clear();
        _columns.AddRange(Enumerable.Range(0, count).Select(i => (width, i < count - 1 ? space : 0m)));
    }

    /// <summary>Una fila por columna o, si son iguales, solo el espacio que las separa.</summary>
    private void Fill()
    {
        Measures.Children.Clear();
        Boxes.Clear();
        LineBox.IsEnabled = EqualBox.IsEnabled = Count > 1;
        for (var i = 0; i < (Count < 2 ? 0 : Equal ? 1 : Count); i++)
        {
            var column = i;
            var last = i == Count - 1;
            var width = Box(Equal ? "Ancho de las columnas" : $"Ancho de la columna {i + 1}");
            var space = last ? null : Box(Equal ? "Espacio entre columnas" : $"Espacio tras la columna {i + 1}");
            width.IsEnabled = !last && !Equal; // Sale de las demás medidas.
            width.ValueChanged += (_, _) => Changed(column);
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, Children = { new TextBlock { Text = Equal ? "Cada una" : $"Columna {i + 1}", Width = 84, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, width } };
            if (space is not null)
            {
                space.ValueChanged += (_, _) => Changed(column);
                row.Children.Add(new TextBlock { Text = "y un espacio de", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
                row.Children.Add(space);
            }

            Boxes.Add((width, space));
            Measures.Children.Add(row);
        }

        Write();
        Refresh();

        static NumericUpDown Box(string name)
        {
            var box = new NumericUpDown { Classes = { "size" } };
            AutomationProperties.SetName(box, name);
            return box;
        }
    }

    /// <summary>Se cambió una medida: la última columna cede o gana lo que haga falta, sin bajar del mínimo.</summary>
    private void Changed(int column)
    {
        if (_filling)
        {
            return;
        }

        var (width, space) = Boxes[column];
        if (Equal)
        {
            Share(space?.Value ?? 0);
        }
        else
        {
            var others = _columns.Where((_, i) => i != column && i != Count - 1).Sum(c => c.Width + c.Space) + Narrowest;
            var wide = Math.Clamp(width.Value ?? Narrowest, Narrowest, Math.Max(_text - others, Narrowest));
            var apart = Math.Clamp(space?.Value ?? 0, 0, Math.Max(_text - others - wide, 0));
            _columns[column] = (wide, apart);
            _columns[^1] = (Math.Max(_text - _columns.SkipLast(1).Sum(c => c.Width + c.Space), Narrowest), 0);
        }

        Write();
        Refresh();
    }

    private void Write()
    {
        _filling = true;
        foreach (var ((width, space), column) in Boxes.Zip(_columns))
        {
            width.Value = Math.Round(column.Width, 2);
            if (space is not null)
            {
                space.Value = Math.Round(column.Space, 2);
            }
        }

        _filling = false;
    }

    private void Refresh()
    {
        Preview.Content = Sketches.Columns([.. _columns.Select(c => (double)c.Width)], LineBox.IsChecked == true);
        Room.Text = $"El texto mide {_text.ToString("0.##", CultureInfo.CurrentCulture)} cm de ancho." + (Count > 1 && !Equal ? " La última columna se queda con lo que dejan las demás." : string.Empty);
    }
}
