// SPDX-License-Identifier: Apache-2.0
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.App.Views;
using TeXSync.Interop;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private string? ReferenceSource() => externalLatex ? latexDraft : null;
    private CitationLocation CitationProjectLocation() => new(LatexProjectRoot(), LatexSourceFile());
    private ulong WordRevision() => document.Render(640).Revision;

    private void OpenQuickCitation(FrameworkElement anchor)
    {
        if (!CanInsert(supportedInSource: true) || fileOperation || anchor.XamlRoot is null) return;
        var source = ReferenceSource();
        var offset = CitationOffset(source);
        var session = document;
        QuickCitationFlyout.Show(anchor, session.ReadBibliography(source, CitationProjectLocation()).Entries,
            entry => _ = RunWindowAction(() => InsertProjectCitationAsync(session, entry, source, offset)),
            import => _ = RunWindowAction(() => ShowCitationManagerAsync(import ? 2 : 1, offset, source)));
    }

    private uint CitationOffset(string? source) => source is null
        ? (uint)Encoding.UTF8.GetByteCount(WithLf(TextBeforeCaret()))
        : ExternalInsertOffset(source);

    private async Task ShowCitationManagerAsync(int section = 0, uint? offset = null, string? original = null)
    {
        if (!CanInsert(supportedInSource: true) || Root.XamlRoot is null) return;
        var session = document;
        original ??= ReferenceSource();
        var capturedOffset = offset ?? CitationOffset(original);
        var dialog = new CitationManagerDialog(session, ReferenceSource, CitationProjectLocation,
            entry =>
            {
                var current = ReferenceSource();
                var position = current == original ? capturedOffset : CitationOffset(current);
                _ = RunWindowAction(() => InsertProjectCitationAsync(session, entry, current, position));
            },
            (entry, oldKey) =>
            {
                if (oldKey is not null && oldKey != entry.Key)
                {
                    var source = ReferenceSource();
                    var updated = session.RenameCitationKey(WordRevision(), oldKey, entry.Key, source, entry, CitationProjectLocation());
                    if (source is not null && updated is not null) UpdateExternalDraft(source, updated, "Clave actualizada.");
                }
                else
                {
                    session.SaveCitationEntry(WordRevision(), entry, ReferenceSource(), CitationProjectLocation());
                }
                BibliographyChanged();
            },
            (key, replacement) =>
            {
                var source = ReferenceSource();
                var updated = session.DeleteCitationEntry(WordRevision(), key, replacement, source, CitationProjectLocation());
                if (source is not null && updated is not null) UpdateExternalDraft(source, updated, "Fuente eliminada.");
                BibliographyChanged();
            },
            style =>
            {
                session.SetCitationStyle(WordRevision(), style);
                BibliographyChanged();
            }, section) { XamlRoot = Root.XamlRoot };
        await dialog.ShowAsync();
    }

    private async Task InsertProjectCitationAsync(DocumentSession session, ProjectCitation citation, string? source, uint offset)
    {
        if (closed || session != document || ReferenceSource() != source) return;
        finishPreviewEdit?.Invoke(true);
        var updated = session.InsertCitationReference(WordRevision(), citation.Key, offset, source, CitationProjectLocation());
        if (source is not null && updated is not null)
        {
            UpdateExternalDraft(source, updated, "Cita insertada.");
        }
        else
        {
            await AcademicChanged("Cita insertada.");
        }
    }

    private void BibliographyChanged()
    {
        MarkProjectChanged();
        academicElements = document.ReadAcademicElements();
        RefreshPanelsAfterEdit();
    }

    private void RenderCitationNavigation()
    {
        var bibliography = document.ReadBibliography(ReferenceSource(), CitationProjectLocation());
        var filter = new TextBox { PlaceholderText = "Filtrar fuentes" };
        var style = new ComboBox { ItemsSource = new[] { "APA", "IEEE", "BibTeX" }, SelectedIndex = (int)bibliography.Style };
        var manage = QuietAction("Administrar fuentes");
        var list = new StackPanel { Spacing = 4 };
        NavigationBody.Children.Add(filter);
        NavigationBody.Children.Add(style);
        NavigationBody.Children.Add(manage);
        NavigationBody.Children.Add(list);
        manage.Click += (_, _) => _ = RunWindowAction(() => ShowCitationManagerAsync());
        filter.TextChanged += (_, _) => ShowEntries();
        style.SelectionChanged += (_, _) =>
        {
            if (style.SelectedIndex >= 0)
            {
                document.SetCitationStyle(WordRevision(), (BibliographyStyle)style.SelectedIndex);
                MarkProjectChanged();
            }
        };
        ShowEntries();

        void ShowEntries()
        {
            list.Children.Clear();
            var source = ReferenceSource();
            foreach (var entry in QuickCitationFlyout.Filter(bibliography.Entries, filter.Text).Take(100))
            {
                var count = document.QueryCitationUsages(entry.Key, source, CitationProjectLocation()).Count;
                var row = new StackPanel { Spacing = 3 };
                row.Children.Add(Label(entry.Title, 12, ink));
                row.Children.Add(Label($"{entry.Key} · {(count == 0 ? "Sin usar" : $"{count} usos")}", 11, muted));
                var insert = QuietAction("Insertar cita");
                insert.Click += (_, _) => _ = RunWindowAction(() => InsertProjectCitationAsync(document, entry,
                    source, CitationOffset(source)));
                row.Children.Add(insert);
                list.Children.Add(Frame(row, surface, new Thickness(7)));
            }
            if (filter.Text.Length == 0)
            {
                foreach (var citation in academicElements.OfType<AcademicElement.Citation>().Where(entry => entry.Key is null))
                    list.Children.Add(Label($"{citation.Author} ({citation.Year}) · {citation.Title}", 11, muted));
            }
        }
    }
}
