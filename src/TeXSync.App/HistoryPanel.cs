using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace TeXSync.App;

/// <summary>El historial: las versiones del documento por día, la más nueva primero.</summary>
internal sealed class HistoryPanel : UserControl
{
    private readonly StackPanel _list = new() { Margin = new Thickness(8, 0, 8, 16), Spacing = 2 };
    private readonly TextBox _name = new() { Classes = { "note" }, PlaceholderText = "Entrega final", MaxLength = 80 };
    private readonly Button _mark;
    private readonly StackPanel _naming;

    public HistoryPanel()
    {
        _mark = SidePieces.Button("\ue866", "Guardar esta versión con nombre", "Las versiones con nombre no se quitan nunca", StartNaming);
        AutomationProperties.SetName(_name, "Nombre de la versión");
        var save = new Button { Classes = { "primary", "short" }, Content = "Guardar" };
        save.Click += (_, _) => SendName();
        _name.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape)
            {
                if (e.Key == Key.Enter)
                {
                    SendName();
                }
                else
                {
                    _naming!.IsVisible = false;
                }

                e.Handled = true;
            }
        };
        _naming = new StackPanel { Spacing = 8, Margin = new Thickness(8, 4, 8, 0), IsVisible = false, Children = { _name, save } };
        save.HorizontalAlignment = HorizontalAlignment.Right;
        var header = SidePieces.Header("Historial de cambios", SidePieces.Button("\ue5cd", null, "Cerrar", () => Close?.Invoke()));
        var top = new StackPanel { Margin = new Thickness(8, 0, 8, 6), Children = { _mark, _naming } };
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(top, Dock.Top);
        Content = new DockPanel { Children = { header, top, new ScrollViewer { Content = _list, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } } };
    }

    public Action? Close { get; set; }

    public Action<SavedVersion>? Chosen { get; set; }

    /// <summary>Se pide guardar lo que hay ahora con un nombre.</summary>
    public Action<string>? Named { get; set; }

    /// <param name="chosen">La versión que se está viendo.</param>
    /// <param name="inside">Las versiones van dentro del archivo, que es un proyecto.</param>
    public void Show(ImmutableArray<SavedVersion> versions, string? chosen, bool inside, bool hasFile)
    {
        _list.Children.Clear();
        _mark.IsVisible = hasFile;
        string? day = null;
        foreach (var version in versions)
        {
            if (SidePieces.Day(version.Date, DateTimeOffset.Now) is var its && its != day)
            {
                day = its;
                _list.Children.Add(new TextBlock { Text = its, Margin = new Thickness(8, 12, 8, 4), FontWeight = FontWeight.SemiBold, Classes = { "detail" } });
            }

            _list.Children.Add(Row(version, version.Id == chosen));
        }

        _list.Children.Add(new TextBlock
        {
            Classes = { "detail" },
            Margin = new Thickness(8, 14),
            TextWrapping = TextWrapping.Wrap,
            Text = !hasFile ? "Las versiones aparecen aquí en cuanto el documento tiene archivo. Guárdalo con Ctrl+S."
                : versions.IsEmpty ? "Aún no hay versiones. La primera será el archivo como estaba al abrirlo."
                : inside ? "Elige una versión para ver qué cambió. Se guardan dentro del archivo."
                : "Elige una versión para ver qué cambió. Se guardan en este equipo; un proyecto .tsync las lleva dentro.",
        });
    }

    private Button Row(SavedVersion version, bool chosen)
    {
        var opened = version.Name == SavedVersion.Opened;
        var name = new TextBlock { Text = version.Name, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var who = opened ? $"Copia del original, {SidePieces.Time(version.Date)}" : $"{version.Author}, {SidePieces.Time(version.Date)}";
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1, Children = { name, new TextBlock { Classes = { "detail" }, Text = who, FontSize = 12 } } };
        Control face = opened ? new Border { Width = 26, Child = SidePieces.Icon("\ue873", 22) } : SidePieces.Avatar(version.Author);
        Grid.SetColumn(text, 1);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10, Children = { face, text } };
        if (version.Marked)
        {
            var mark = SidePieces.Icon("\ue866", 17);
            Grid.SetColumn(mark, 2);
            grid.Children.Add(mark);
        }

        var row = new Button { Classes = { "row" }, Padding = new Thickness(8), Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        row.Classes.Set("picked", chosen);
        AutomationProperties.SetName(row, $"{version.Name}, {SidePieces.Day(version.Date, DateTimeOffset.Now)}, {who}");
        row.Click += (_, _) => Chosen?.Invoke(version);
        return row;
    }

    private void StartNaming()
    {
        _naming.IsVisible = !_naming.IsVisible;
        _name.Text = string.Empty;
        Dispatcher.UIThread.Post(() => _name.Focus());
    }

    private void SendName()
    {
        if (_name.Text?.Trim() is { Length: > 0 } name)
        {
            _naming.IsVisible = false;
            Named?.Invoke(name);
        }
    }
}
