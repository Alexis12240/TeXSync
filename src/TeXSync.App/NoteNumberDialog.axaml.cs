using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro: de qué notas, cómo se numeran y si es para todo el documento o solo la sección.</summary>
internal sealed record NoteNumberChoice(bool AtEnd, NoteNumbering Numbering, bool Everywhere);

/// <summary>Formato de los números de las notas, como el cuadro Notas al pie y notas al final de Word.</summary>
public sealed partial class NoteNumberDialog : Window
{
    /// <summary>Los formatos que ofrece, en el orden de Word.</summary>
    private static readonly NumberFormat[] Offered =
    [
        NumberFormat.Arabic, NumberFormat.LowerLetter, NumberFormat.UpperLetter, NumberFormat.LowerRoman, NumberFormat.UpperRoman, NumberFormat.Symbols,
    ];

    private NumberFormat[] _formats = Offered;

    public NoteNumberDialog()
        : this(NoteNumbering.Footnotes, NoteNumbering.Endnotes)
    {
    }

    internal NoteNumberDialog(NoteNumbering footnotes, NoteNumbering endnotes)
    {
        InitializeComponent();
        ScopeBox.ItemsSource = new[] { "Todo el documento", "Esta sección" };
        ScopeBox.SelectedIndex = 0;
        KindBox.Show([("Al pie de la página", Sketches.Notes(atEnd: false)), ("Al final", Sketches.Notes(atEnd: true))]);
        KindBox.SelectedIndex = 0;
        Show(footnotes, atEnd: false);
        KindBox.SelectionChanged += (_, _) => Show(AtEnd ? endnotes : footnotes, AtEnd);
        RestartBox.SelectionChanged += (_, _) =>
        {
            // Por página Word cuenta siempre desde 1.
            StartBox.IsEnabled = RestartBox.SelectedIndex != (int)NoteRestart.EachPage;
            StartBox.Value = StartBox.IsEnabled ? StartBox.Value : 1;
        };
        OkButton.Click += (_, _) => Close(Choice());
        CancelButton.Click += (_, _) => Close(null);
    }

    internal bool AtEnd => KindBox.SelectedIndex == 1;

    private void Show(NoteNumbering numbering, bool atEnd)
    {
        // Uno que el cuadro no ofrece se añade para no perderlo al aceptar.
        _formats = Offered.Contains(numbering.Format) ? Offered : [.. Offered, numbering.Format];
        FormatBox.Show(_formats.Select(f => (string.Join(", ", Enumerable.Range(1, 3).Select(n => ListCounter.Format(f, n))), Sketches.Sign(ListCounter.Format(f, 1)))));
        FormatBox.SelectedIndex = Array.IndexOf(_formats, numbering.Format);
        StartBox.Value = Math.Max(numbering.Start, 1);
        string[] restarts = ["Continua", "Reiniciar en cada sección", "Reiniciar en cada página"];
        RestartBox.ItemsSource = atEnd ? restarts[..2] : restarts; // Las del final no están en su página.
        RestartBox.SelectedIndex = Math.Min((int)numbering.Restart, atEnd ? 1 : 2);
    }

    internal NoteNumberChoice Choice() => new(
        AtEnd,
        new NoteNumbering(_formats[Math.Max(FormatBox.SelectedIndex, 0)], (int)(StartBox.Value ?? 1), (NoteRestart)Math.Max(RestartBox.SelectedIndex, 0)),
        ScopeBox.SelectedIndex == 0);
}
