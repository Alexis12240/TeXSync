using System.Globalization;
using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>
/// Cuadro Símbolo, como el de Word: los caracteres de un subconjunto de Unicode en una cuadrícula, o uno por su código.
/// Insertar los pone en el cursor sin cerrar el cuadro.
/// </summary>
public sealed partial class SymbolDialog : Window
{
    /// <summary>Subconjuntos de Unicode que se ofrecen, con su primer y último carácter.</summary>
    private static readonly (string Name, int First, int Last)[] Subsets =
    [
        ("Latín-1 suplementario", 0x00A1, 0x00FF), ("Latín extendido A", 0x0100, 0x017F), ("Griego", 0x0391, 0x03C9),
        ("Puntuación general", 0x2010, 0x205E), ("Símbolos de moneda", 0x20A0, 0x20C0), ("Símbolos de tipo letra", 0x2100, 0x214F),
        ("Formas numéricas", 0x2150, 0x218B), ("Flechas", 0x2190, 0x21FF), ("Operadores matemáticos", 0x2200, 0x22FF),
        ("Técnicos", 0x2300, 0x23FF), ("Formas geométricas", 0x25A0, 0x25FF), ("Símbolos varios", 0x2600, 0x26FF), ("Dingbats", 0x2700, 0x27BF),
    ];

    private int _chosen = 0x00A9;
    private readonly Action<string> _insert;

    public SymbolDialog()
        : this(_ => { })
    {
    }

    /// <param name="insert">Pone el símbolo en el documento.</param>
    internal SymbolDialog(Action<string> insert)
    {
        InitializeComponent();
        _insert = insert;
        Subset.ItemsSource = Subsets.Select(s => s.Name).ToList();
        Subset.SelectionChanged += (_, _) => Fill(Subsets[Math.Max(Subset.SelectedIndex, 0)]);
        Subset.SelectedIndex = 0;
        Code.TextChanged += (_, _) =>
        {
            if (int.TryParse(Code.Text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) && IsInsertable(code))
            {
                Choose(code, updateCode: false);
            }
        };
        InsertButton.Click += (_, _) => insert(char.ConvertFromUtf32(_chosen));
        CloseButton.Click += (_, _) => Close();
        Choose(_chosen, updateCode: true);
    }

    private void Fill((string Name, int First, int Last) subset)
    {
        Grid.Children.Clear();
        for (var code = subset.First; code <= subset.Last; code++)
        {
            if (!IsInsertable(code))
            {
                continue;
            }

            var value = code;
            var cell = new Button
            {
                Content = char.ConvertFromUtf32(code),
                Classes = { "pick" },
                Tag = code,
                Width = 40,
                Height = 40,
                FontSize = 20,
                Padding = new Avalonia.Thickness(0),
                Margin = new Avalonia.Thickness(1),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            cell.Classes.Set("chosen", code == _chosen);
            Avalonia.Automation.AutomationProperties.SetName(cell, $"{cell.Content}, U+{code:X4}");
            cell.Click += (_, _) => Choose(value, updateCode: true);
            cell.DoubleTapped += (_, _) => _insert(char.ConvertFromUtf32(value));
            Grid.Children.Add(cell);
        }
    }

    private void Choose(int code, bool updateCode)
    {
        _chosen = code;
        Large.Text = char.ConvertFromUtf32(code);
        foreach (var cell in Grid.Children)
        {
            cell.Classes.Set("chosen", cell.Tag is int value && value == code);
        }

        if (updateCode)
        {
            Code.Text = code.ToString("X4", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Un carácter que se ve: ni de control ni sin asignar ni mitad de un par sustituto.</summary>
    internal static bool IsInsertable(int code) =>
        code is > 0x1F and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF)
        && CharUnicodeInfo.GetUnicodeCategory(code) is not (UnicodeCategory.Control or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Format or UnicodeCategory.SpaceSeparator);
}
