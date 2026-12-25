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
        SymbolButton.Flyout = Gallery(menu =>
        {
            if (RecentSymbols.Count > 0)
            {
                menu.Title("Usados hace poco");
                menu.Tiles(10, RecentSymbols.Take(10).Select(Symbol), named: false);
            }

            menu.Title("Los más comunes");
            menu.Tiles(10, CommonSymbols.Select(Symbol), named: false);
            menu.Rule();
            menu.Command("\ue8b6", "Más símbolos...", () => _ = new SymbolDialog(InsertSymbol).ShowDialog(this));
        });

        Choice Symbol(string symbol) => new(symbol, new TextBlock { Text = symbol, FontSize = 18, Width = 22, Height = 24, TextAlignment = Avalonia.Media.TextAlignment.Center }, () => InsertSymbol(symbol));
        DateTimeButton.Click += async (_, _) =>
        {
            if (await new DateTimeDialog().ShowDialog<DateChoice?>(this) is { } choice)
            {
                Act(() => Pages.InsertDate(choice.Picture, choice.Field));
            }
        };
    }

    private void InsertSymbol(string symbol)
    {
        RecentSymbols.Remove(symbol);
        RecentSymbols.Insert(0, symbol);
        Act(() => Pages.InsertSymbol(symbol));
    }
}
