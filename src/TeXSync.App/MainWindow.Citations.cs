using Avalonia.Input;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Grupo Citas y bibliografía de Referencias: insertar citas, administrar fuentes, el estilo y la bibliografía.</summary>
public sealed partial class MainWindow
{
    private static readonly CitationStyle[] CitationStyles = Enum.GetValues<CitationStyle>();

    private void BuildCitationControls()
    {
        CitationStyleBox.ItemsSource = CitationStyles.Select(Citations.Name).ToList();
        CitationStyleBox.SelectionChanged += (_, _) =>
        {
            if (!_syncing && CitationStyleBox.SelectedIndex >= 0)
            {
                Act(() => Pages.SetCitationStyle(CitationStyles[CitationStyleBox.SelectedIndex]));
            }
        };
        CitationButton.Click += async (_, _) => await InsertCitationAsync();
        SourcesButton.Click += async (_, _) => await ManageSourcesAsync();
        BibliographyButton.Click += (_, _) => Act(() => Pages.InsertBibliography());
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.C, KeyModifiers.Control | KeyModifiers.Alt), Command = new Command(() => _ = InsertCitationAsync()) });
    }

    private void SyncCitationControls()
    {
        CitationStyleBox.SelectedIndex = Array.IndexOf(CitationStyles, Pages.CitationStyle);
        BibliographyButton.IsEnabled = Pages.Document is not null && !Pages.HasBibliography;
    }

    /// <summary>Abre Insertar cita; sin fuentes todavía, primero se piden.</summary>
    private async Task InsertCitationAsync()
    {
        if (Pages.Document is null)
        {
            return;
        }

        if (Pages.Works.IsEmpty && !await ManageSourcesAsync())
        {
            return;
        }

        var dialog = new CitationDialog(Pages.Works, Pages.CitationStyle, ManageSourcesAsync, () => Pages.Works);
        if (await dialog.ShowDialog<CitationRequest?>(this) is { } request)
        {
            Act(() => Pages.InsertCitation(request));
        }

        Pages.Focus();
    }

    /// <summary>Abre el administrador de fuentes; devuelve si quedan fuentes que citar.</summary>
    private async Task<bool> ManageSourcesAsync()
    {
        var dialog = new SourcesDialog(Pages.Works, Pages.CitationStyle);
        if (await dialog.ShowDialog<System.Collections.Immutable.ImmutableArray<Work>?>(this) is { } works)
        {
            Act(() => Pages.SetWorks(works));
        }

        return !Pages.Works.IsEmpty;
    }
}
