using Avalonia.Controls;

namespace TeXSync.App;

/// <summary>
/// El panel de texto de un SmartArt, como el de Word: un cuadro por elemento, en su orden. Devuelve los textos cambiados
/// o <c>null</c> si se cancela.
/// </summary>
public sealed partial class DiagramTextDialog : Window
{
    public DiagramTextDialog()
        : this(["Texto"])
    {
    }

    internal DiagramTextDialog(IReadOnlyList<string> texts)
    {
        InitializeComponent();
        var boxes = texts.Select(t => new TextBox { Text = t }).ToList();
        boxes.ForEach(Items.Children.Add);
        OkButton.Click += (_, _) => Close((IReadOnlyList<string>)[.. boxes.Select(b => b.Text ?? string.Empty)]);
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => boxes.FirstOrDefault()?.Focus();
    }
}
