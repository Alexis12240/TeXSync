using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// El panel de texto de un SmartArt, como el de Word: un cuadro por elemento, en su orden y con la sangría de su nivel.
/// Si el diagrama lo admite, se añaden y se quitan elementos (un cuadro vacío también se quita) y se cambian de nivel
/// (Tab y Mayús+Tab, o las flechas de cada uno). Devuelve las líneas o <c>null</c> si se cancela.
/// </summary>
public sealed partial class DiagramTextDialog : Window
{
    private readonly List<Row> _rows = [];
    private readonly bool _items;
    private readonly int _depth;

    /// <summary>Un cuadro: el elemento que era (<c>null</c> si es nuevo), su nivel y su fila.</summary>
    private sealed class Row(int? item, int level, TextBox box, DockPanel panel)
    {
        public int? Item { get; } = item;

        public int Level { get; set; } = level;

        public TextBox Box { get; } = box;

        public DockPanel Panel { get; } = panel;
    }

    public DiagramTextDialog()
        : this([new DiagramLine(null, 0, "Texto")], items: true, depth: 0)
    {
    }

    internal DiagramTextDialog(IReadOnlyList<DiagramLine> lines, bool items, int depth)
    {
        InitializeComponent();
        (_items, _depth) = (items, depth);
        foreach (var line in lines)
        {
            Add(line.Item, line.Level, line.Text, _rows.Count);
        }

        AddButton.IsVisible = items;
        AddButton.Click += (_, _) => Add(null, _rows.Count > 0 ? _rows[^1].Level : 0, string.Empty, _rows.Count).Focus();
        OkButton.Click += (_, _) => Close((IReadOnlyList<DiagramLine>)[.. _rows.Select(r => new DiagramLine(r.Item, r.Level, r.Box.Text ?? string.Empty))]);
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => _rows.FirstOrDefault()?.Box.Focus();
    }

    /// <summary>Un cuadro más en la posición indicada, con sus botones para cambiarlo de nivel y quitarlo si se puede.</summary>
    private TextBox Add(int? item, int level, string text, int index)
    {
        var box = new TextBox { Text = text };
        var panel = new DockPanel();
        var row = new Row(item, level, box, panel);
        if (_items)
        {
            var remove = new Button { Content = "Quitar", Margin = new Avalonia.Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(remove, "Quitar este elemento");
            remove.Click += (_, _) =>
            {
                if (_rows.Count > 1)
                {
                    _rows.Remove(row);
                    Items.Children.Remove(panel);
                    Normalize();
                }
            };
            DockPanel.SetDock(remove, Dock.Right);
            panel.Children.Add(remove);
            if (_depth > 0)
            {
                var deeper = new Button { Content = "→", Margin = new Avalonia.Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                var higher = new Button { Content = "←", Margin = new Avalonia.Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(deeper, "Bajar un nivel (Tab)");
                ToolTip.SetTip(higher, "Subir un nivel (Mayús+Tab)");
                deeper.Click += (_, _) => Shift(row, 1);
                higher.Click += (_, _) => Shift(row, -1);
                DockPanel.SetDock(deeper, Dock.Right);
                DockPanel.SetDock(higher, Dock.Right);
                panel.Children.Add(deeper);
                panel.Children.Add(higher);
            }

            // Intro añade otro elemento del mismo nivel tras este; Tab y Mayús+Tab lo cambian de nivel, como en Word.
            box.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    Add(null, row.Level, string.Empty, _rows.IndexOf(row) + 1).Focus();
                }
                else if (e.Key == Key.Tab && _depth > 0)
                {
                    e.Handled = true;
                    Shift(row, e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
                }
            };
        }

        panel.Children.Add(box);
        Items.Children.Insert(index, panel);
        _rows.Insert(index, row);
        Indent(row);
        return box;
    }

    /// <summary>Cambia el nivel de un elemento: a lo más uno bajo el de antes.</summary>
    private void Shift(Row row, int by)
    {
        var index = _rows.IndexOf(row);
        var limit = index == 0 ? 0 : _rows[index - 1].Level + 1;
        row.Level = Math.Clamp(row.Level + by, 0, limit);
        Indent(row);
        Normalize();
    }

    /// <summary>Tras quitar o mover uno, cada elemento queda a lo más un nivel bajo el de antes.</summary>
    private void Normalize()
    {
        for (var k = 0; k < _rows.Count; k++)
        {
            var limit = k == 0 ? 0 : _rows[k - 1].Level + 1;
            if (_rows[k].Level > limit)
            {
                _rows[k].Level = limit;
                Indent(_rows[k]);
            }
        }
    }

    private static void Indent(Row row) => row.Panel.Margin = new Avalonia.Thickness(20 * row.Level, 0, 0, 0);
}
