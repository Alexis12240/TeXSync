using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace TeXSync.App;

/// <summary>Una elección con miniaturas dentro de un cuadro, en vez de una lista desplegable: se ve todo y la elegida lleva su marco.</summary>
internal sealed class TilePicker : UserControl
{
    private readonly UniformGrid _grid = new() { Columns = 3, HorizontalAlignment = HorizontalAlignment.Left };

    public TilePicker() => Content = _grid;

    /// <summary>Se produce al elegir otra.</summary>
    public event EventHandler? SelectionChanged;

    public int Columns
    {
        get => _grid.Columns;
        set => _grid.Columns = value;
    }

    /// <summary>Los nombres van debajo de las miniaturas; si no, se dicen al pasar.</summary>
    public bool Named { get; set; } = true;

    public int SelectedIndex
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            Mark();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    } = -1;

    /// <summary>Pone las opciones; la elegida se queda si sigue habiéndola.</summary>
    public void Show(IEnumerable<(string Name, Control Picture)> choices)
    {
        _grid.Children.Clear();
        foreach (var (name, picture) in choices)
        {
            var content = new StackPanel { Spacing = 5, Children = { picture } };
            if (Named)
            {
                content.Children.Add(new TextBlock { Classes = { "tileName" }, Text = name });
            }

            var (button, index) = (new Button { Classes = { "pick", "tile" }, Content = content }, _grid.Children.Count);
            if (!Named)
            {
                ToolTip.SetTip(button, name);
            }

            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => SelectedIndex = index;
            _grid.Children.Add(button);
        }

        if (SelectedIndex >= _grid.Children.Count)
        {
            SelectedIndex = _grid.Children.Count - 1;
        }

        Mark();
    }

    private void Mark()
    {
        for (var i = 0; i < _grid.Children.Count; i++)
        {
            _grid.Children[i].Classes.Set("chosen", i == SelectedIndex);
            AutomationProperties.SetItemStatus(_grid.Children[i], i == SelectedIndex ? "Elegido" : string.Empty);
        }
    }
}
