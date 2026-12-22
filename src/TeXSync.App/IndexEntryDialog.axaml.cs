using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>La entrada que se marca, y si es en todos los sitios donde sale el texto seleccionado.</summary>
internal sealed record IndexEntryChoice(IndexEntry Entry, bool Everywhere);

/// <summary>Cuadro Marcar entrada de índice, como el de Word: término, subtérmino y su página o un envío a otro.</summary>
public sealed partial class IndexEntryDialog : Window
{
    public IndexEntryDialog()
        : this(string.Empty)
    {
    }

    internal IndexEntryDialog(string selected)
    {
        InitializeComponent();
        var term = string.Join(' ', selected.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        TermBox.Text = term.Length <= 200 ? term : string.Empty;
        MarkAllButton.IsEnabled = term.Length > 0 && !selected.Contains('\n');
        void Check() => MarkButton.IsEnabled = !string.IsNullOrWhiteSpace(TermBox.Text);
        TermBox.TextChanged += (_, _) => Check();
        SeeBox.GotFocus += (_, _) => SeeButton.IsChecked = true;
        Check();
        MarkButton.Click += (_, _) => Close(Choice(everywhere: false));
        MarkAllButton.Click += (_, _) => Close(Choice(everywhere: true));
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => TermBox.Focus();
    }

    internal IndexEntryChoice? Choice(bool everywhere)
    {
        // En el campo de Word los dos puntos separan los niveles.
        var levels = new[] { TermBox.Text, SubtermBox.Text }.Select(t => t?.Trim(' ', ':') ?? string.Empty).Where(t => t.Length > 0).ToList();
        var see = SeeButton.IsChecked == true && !string.IsNullOrWhiteSpace(SeeBox.Text) ? SeeBox.Text.Trim() : null;
        return levels.Count == 0 ? null : new IndexEntryChoice(
            new IndexEntry(string.Join(':', levels)) { See = see, BoldPage = see is null && BoldBox.IsChecked == true, ItalicPage = see is null && ItalicBox.IsChecked == true },
            everywhere);
    }
}
