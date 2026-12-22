using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Lo elegido en el cuadro Referencia cruzada.</summary>
internal sealed record CrossReferenceChoice(ReferenceChoice Target, ReferenceShows Shows);

/// <summary>
/// Cuadro Referencia cruzada, como el de Word: el tipo (títulos, cada clase de leyenda, marcadores), a qué se refiere y
/// si se inserta su texto, su número o su página.
/// </summary>
public sealed partial class CrossReferenceDialog : Window
{
    private readonly List<ReferenceChoice> _choices;
    private readonly List<string> _kinds;

    public CrossReferenceDialog()
        : this([])
    {
    }

    internal CrossReferenceDialog(List<ReferenceChoice> choices)
    {
        InitializeComponent();
        _choices = choices;
        _kinds = [.. choices.Select(c => c.Kind).Distinct(StringComparer.Ordinal)];
        if (_kinds.Count == 0)
        {
            _kinds = [ReferenceChoice.Heading];
        }

        Kind.ItemsSource = _kinds;
        Kind.SelectionChanged += (_, _) => Fill();
        Targets.DoubleTapped += (_, _) => Accept();
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Kind.SelectedIndex = 0;
    }

    /// <summary>Lo que se puede insertar de cada tipo: de un marcador no hay número.</summary>
    private static readonly (ReferenceShows Shows, string Name)[] HeadingShows =
        [(ReferenceShows.Text, "Texto del título"), (ReferenceShows.Number, "Número del título"), (ReferenceShows.Page, "Número de página")];

    private static readonly (ReferenceShows Shows, string Name)[] CaptionShows =
        [(ReferenceShows.Text, "Rótulo y número («Figura 1»)"), (ReferenceShows.Page, "Número de página")];

    private static readonly (ReferenceShows Shows, string Name)[] BookmarkShows =
        [(ReferenceShows.Text, "Texto del marcador"), (ReferenceShows.Number, "Número de párrafo"), (ReferenceShows.Page, "Número de página")];

    private static (ReferenceShows Shows, string Name)[] ShowsFor(string kind) =>
        kind == ReferenceChoice.Heading ? HeadingShows : kind == ReferenceChoice.Marked ? BookmarkShows : CaptionShows;

    private void Fill()
    {
        var kind = Kind.SelectedItem as string ?? ReferenceChoice.Heading;
        var items = _choices.Where(c => c.Kind == kind).ToList();
        Targets.ItemsSource = items.Select(c => c.Label).ToList();
        Targets.SelectedIndex = items.Count > 0 ? 0 : -1;
        var shows = ShowsFor(kind);
        var selected = Shows.SelectedIndex;
        Shows.ItemsSource = shows.Select(s => s.Name).ToList();
        Shows.SelectedIndex = Math.Clamp(selected, 0, shows.Length - 1);
        Empty.Text = kind == ReferenceChoice.Heading ? "El documento no tiene títulos." : "No hay nada de este tipo.";
        Empty.IsVisible = items.Count == 0;
        OkButton.IsEnabled = items.Count > 0;
    }

    private void Accept()
    {
        var kind = Kind.SelectedItem as string ?? ReferenceChoice.Heading;
        var items = _choices.Where(c => c.Kind == kind).ToList();
        if (Targets.SelectedIndex >= 0 && Targets.SelectedIndex < items.Count)
        {
            Close(new CrossReferenceChoice(items[Targets.SelectedIndex], ShowsFor(kind)[Math.Max(0, Shows.SelectedIndex)].Shows));
        }
    }
}
