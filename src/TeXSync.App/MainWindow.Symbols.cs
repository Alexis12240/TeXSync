using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace TeXSync.App;

/// <summary>Grupo Símbolos de Insertar: Símbolo (los más usados y el cuadro con todos) y Fecha y hora.</summary>
public sealed partial class MainWindow
{
    /// <summary>Los de la cuadrícula de Símbolo antes de usar ninguno, como en Word.</summary>
    private static readonly string[] CommonSymbols =
    [
        "©", "®", "™", "€", "£", "¥", "§", "¶", "°", "±",
        "×", "÷", "≈", "≠", "≤", "≥", "∞", "µ", "π", "Ω",
        "α", "β", "γ", "δ", "←", "→", "↑", "↓", "✓", "•",
    ];

    /// <summary>Usados hace poco, los primeros en la cuadrícula (compartidos entre ventanas).</summary>
    private static readonly List<string> RecentSymbols = [];

    private void BuildSymbolControls()
    {
        var flyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        flyout.Opening += (_, _) => flyout.Content = SymbolGrid(flyout);
        SymbolButton.Flyout = flyout;
        DateTimeButton.Click += async (_, _) =>
        {
            if (await new DateTimeDialog().ShowDialog<DateChoice?>(this) is { } choice)
            {
                Act(() => Pages.InsertDate(choice.Picture, choice.Field));
            }
        };
    }

    private StackPanel SymbolGrid(Flyout flyout)
    {
        var grid = new UniformGrid { Columns = 10 };
        foreach (var symbol in RecentSymbols.Concat(CommonSymbols).Distinct(StringComparer.Ordinal).Take(30))
        {
            var cell = new Button
            {
                Content = symbol,
                Width = 30,
                Height = 30,
                FontSize = 16,
                Padding = new Avalonia.Thickness(0),
                Margin = new Avalonia.Thickness(1),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            cell.Click += (_, _) =>
            {
                flyout.Hide();
                InsertSymbol(symbol);
            };
            grid.Children.Add(cell);
        }

        var more = new Button { Content = "Más símbolos...", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, Margin = new Avalonia.Thickness(1, 6, 1, 0) };
        more.Click += async (_, _) =>
        {
            flyout.Hide();
            await new SymbolDialog(InsertSymbol).ShowDialog(this);
        };
        return new StackPanel { Children = { grid, more } };
    }

    private void InsertSymbol(string symbol)
    {
        RecentSymbols.Remove(symbol);
        RecentSymbols.Insert(0, symbol);
        Act(() => Pages.InsertSymbol(symbol));
    }
}
