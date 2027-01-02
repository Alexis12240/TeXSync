using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>La leyenda que se pone.</summary>
/// <param name="Label">Su palabra: «Figura», «Tabla»...</param>
internal sealed record CaptionChoice(string Label, string Text, bool Above);

/// <summary>Cuadro Insertar leyenda, como Insertar título de Word: de qué es, dónde va y qué dice, con su número a la vista.</summary>
public sealed partial class CaptionDialog : Window
{
    private readonly Func<string, bool, string> _number;

    /// <summary>Se eligió el sitio a mano: ya no cambia con la clase.</summary>
    private bool _placed;
    private bool _placing;

    public CaptionDialog()
        : this(["Figura"], "Figura", (_, _) => "1")
    {
    }

    /// <param name="labels">Las palabras que se ofrecen.</param>
    /// <param name="number">El número que tocaría a una palabra, encima o debajo.</param>
    internal CaptionDialog(IReadOnlyList<string> labels, string label, Func<string, bool, string> number)
    {
        InitializeComponent();
        _number = number;
        LabelBox.ItemsSource = labels;
        LabelBox.SelectedItem = label;
        LabelBox.SelectionChanged += (_, _) => Place();
        PlaceBox.SelectionChanged += (_, _) =>
        {
            _placed |= !_placing;
            ShowSample();
        };
        TextField.TextChanged += (_, _) => ShowSample();
        CancelButton.Click += (_, _) => Close(null);
        OkButton.Click += (_, _) => Close(Choice);
        Opened += (_, _) => TextField.Focus();
        Place();
        ShowSample();
    }

    internal CaptionChoice Choice => new(LabelBox.SelectedItem as string ?? string.Empty, TextField.Text?.Trim() ?? string.Empty, PlaceBox.SelectedIndex == 1);

    /// <summary>Lo corriente: el título de una tabla, encima; el pie de lo demás, debajo.</summary>
    private void Place()
    {
        if (!_placed)
        {
            _placing = true;
            PlaceBox.SelectedIndex = LabelBox.SelectedItem is "Tabla" or "Table" or "Cuadro" ? 1 : 0;
            _placing = false;
        }

        ShowSample();
    }

    private void ShowSample()
    {
        var choice = Choice;
        Shown.Text = $"{choice.Label} {_number(choice.Label, choice.Above)}{(choice.Text.Length > 0 ? ": " + choice.Text : string.Empty)}";
    }
}
