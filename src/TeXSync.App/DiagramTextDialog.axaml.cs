using Avalonia.Controls;
using Avalonia.Layout;

namespace TeXSync.App;

/// <summary>
/// El panel de texto de un SmartArt, como el de Word: un cuadro por elemento, en su orden. Si el diagrama lo admite,
/// se añaden y se quitan elementos (un cuadro vacío también se quita). Devuelve los textos o <c>null</c> si se cancela.
/// </summary>
public sealed partial class DiagramTextDialog : Window
{
    private readonly List<TextBox> _boxes = [];
    private readonly bool _items;

    public DiagramTextDialog()
        : this(["Texto"], items: true)
    {
    }

    internal DiagramTextDialog(IReadOnlyList<string> texts, bool items)
    {
        InitializeComponent();
        _items = items;
        foreach (var text in texts)
        {
            Add(text, Items.Children.Count);
        }

        AddButton.IsVisible = items;
        AddButton.Click += (_, _) => Add(string.Empty, Items.Children.Count).Focus();
        OkButton.Click += (_, _) => Close((IReadOnlyList<string>)[.. _boxes.Select(b => b.Text ?? string.Empty)]);
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => _boxes.FirstOrDefault()?.Focus();
    }

    /// <summary>Un cuadro más en la posición indicada, con su botón para quitarlo si se pueden quitar elementos.</summary>
    private TextBox Add(string text, int index)
    {
        var box = new TextBox { Text = text };
        var row = new DockPanel();
        if (_items)
        {
            var remove = new Button { Content = "Quitar", Margin = new Avalonia.Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(remove, "Quitar este elemento");
            remove.Click += (_, _) =>
            {
                if (_boxes.Count > 1)
                {
                    _boxes.Remove(box);
                    Items.Children.Remove(row);
                }
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);

            // Intro al final de un cuadro añade otro tras él, como en el panel de texto de Word.
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Avalonia.Input.Key.Enter)
                {
                    e.Handled = true;
                    Add(string.Empty, Items.Children.IndexOf(row) + 1).Focus();
                }
            };
        }

        row.Children.Add(box);
        Items.Children.Insert(index, row);
        _boxes.Insert(index, box);
        return box;
    }
}
