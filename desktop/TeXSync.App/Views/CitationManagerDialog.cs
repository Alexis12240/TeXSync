// SPDX-License-Identifier: Apache-2.0
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Core.Services;
using TeXSync.Interop;

namespace TeXSync.App.Views;

internal sealed class CitationManagerDialog : ContentDialog
{
    private readonly DocumentSession session;
    private readonly Func<string?> source;
    private readonly Func<CitationLocation> location;
    private readonly Action<ProjectCitation> insert;
    private readonly Action<ProjectCitation, string?> save;
    private readonly Action<string, string?> delete;
    private readonly Action<BibliographyStyle> changeStyle;
    private readonly DoiResolverService resolver = new();
    private readonly SelectorBar tabs = new();
    private readonly StackPanel content = new() { Spacing = 8 };
    private readonly TextBlock previewInline = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock previewReference = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly InfoBar feedback = new() { IsClosable = true };
    private readonly ComboBox styles = new() { Header = "Estilo", ItemsSource = new[] { "APA", "IEEE", "BibTeX" } };
    private readonly TextBox key = Field("Clave");
    private readonly TextBox author = Field("Autoría");
    private readonly TextBox title = Field("Título");
    private readonly TextBox year = Field("Año");
    private readonly TextBox publication = Field("Revista, editorial o congreso");
    private readonly TextBox doi = Field("DOI");
    private readonly TextBox url = Field("URL");
    private readonly ComboBox kind = new() { Header = "Tipo", ItemsSource = new[] { "Artículo", "Libro", "Congreso", "Web" }, SelectedIndex = 0 };
    private readonly TextBox filter = Field("Filtrar fuentes");
    private readonly ComboBox typeFilter = new() { Header = "Tipo", ItemsSource = new[] { "Todas", "Artículo", "Libro", "Congreso", "Web", "Sin usar" }, SelectedIndex = 0 };
    private string? editingKey;
    private ProjectCitation? selected;
    private bool filling;
    private bool disposed;

    internal CitationManagerDialog(DocumentSession session, Func<string?> source, Func<CitationLocation> location, Action<ProjectCitation> insert,
        Action<ProjectCitation, string?> save, Action<string, string?> delete, Action<BibliographyStyle> changeStyle, int section)
    {
        this.session = session;
        this.source = source;
        this.location = location;
        this.insert = insert;
        this.save = save;
        this.delete = delete;
        this.changeStyle = changeStyle;
        Title = "Administrar fuentes";
        CloseButtonText = "Cerrar";
        Resources["ContentDialogMaxWidth"] = 860d;
        foreach (var name in new[] { "Biblioteca del proyecto", "Alta y edición manual", "Importar DOI o BibTeX" })
            tabs.Items.Add(new SelectorBarItem { Text = name });
        var preview = new StackPanel { Spacing = 4, Children = { styles, previewInline,
            new ScrollViewer { MaxHeight = 130, Content = previewReference } } };
        var layout = new Grid { Width = 670, MaxWidth = 820, RowSpacing = 8 };
        for (var row = 0; row < 4; row++) layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(tabs, 0);
        Place(new ScrollViewer { MaxHeight = 320, Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 1);
        Place(preview, 2);
        Place(feedback, 3);
        Content = layout;
        styles.SelectedIndex = (int)session.ReadBibliography(source(), location()).Style;
        styles.SelectionChanged += (_, _) =>
        {
            if (styles.SelectedIndex < 0) return;
            Run(() => changeStyle((BibliographyStyle)styles.SelectedIndex));
            RefreshPreview();
        };
        foreach (var field in new[] { key, author, title, year, publication, doi, url })
            field.TextChanged += (_, _) =>
            {
                if (filling) return;
                if (referenceTab == 1) selected = ReadForm();
                RefreshPreview();
            };
        kind.SelectionChanged += (_, _) =>
        {
            if (filling || kind.SelectedIndex < 0) return;
            publication.Header = kind.SelectedIndex switch { 1 => "Editorial", 2 => "Congreso", 3 => "Sitio web", _ => "Revista" };
            selected = ReadForm();
            RefreshPreview();
        };
        tabs.SelectionChanged += (_, _) => RenderSection();
        filter.TextChanged += (_, _) => RenderLibrary();
        typeFilter.SelectionChanged += (_, _) => RenderLibrary();
        Closed += (_, _) => disposed = true;
        tabs.SelectedItem = tabs.Items[Math.Clamp(section, 0, 2)];
        RenderSection();

        void Place(FrameworkElement element, int row)
        {
            Grid.SetRow(element, row);
            layout.Children.Add(element);
        }
    }

    private int referenceTab => tabs.SelectedItem is { } item ? tabs.Items.IndexOf(item) : 0;

    private void RenderSection()
    {
        content.Children.Clear();
        switch (referenceTab)
        {
            case 0: RenderLibrary(); break;
            case 1:
                foreach (var element in new FrameworkElement[] { kind, key, author, title, year, publication, doi, url }) content.Children.Add(element);
                content.Children.Add(ActionButton("Guardar fuente", () => Run(SaveForm)));
                selected = ReadForm();
                break;
            case 2: RenderImport(); break;
        }
        RefreshPreview();
    }

    private void RenderLibrary()
    {
        if (referenceTab != 0) return;
        content.Children.Clear();
        content.Children.Add(filter);
        content.Children.Add(typeFilter);
        content.Children.Add(ActionButton("Nueva fuente", () => Edit(null)));
        var entries = QuickCitationFlyout.Filter(session.ReadBibliography(source(), location()).Entries, filter.Text);
        foreach (var entry in entries)
        {
            var usages = session.QueryCitationUsages(entry.Key, source(), location()).Count;
            if (typeFilter.SelectedIndex == 5 && usages > 0 || typeFilter.SelectedIndex is >= 1 and <= 4 &&
                (int)entry.Kind != typeFilter.SelectedIndex - 1) continue;
            var details = new TextBlock { Text = $"{entry.Key} · {entry.Title} · {(usages == 0 ? "Sin usar" : $"{usages} usos")}", TextWrapping = TextWrapping.Wrap };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4,
                Children = { ActionButton("Vista previa", () => { selected = entry; RefreshPreview(); }),
                    ActionButton("Insertar", () => { Hide(); insert(entry); }),
                    ActionButton("Editar", () => Edit(entry)),
                    ActionButton("Duplicar", () => Edit(entry, duplicate: true)),
                    ActionButton("Eliminar…", () => ShowDelete(entry)) } };
            content.Children.Add(new StackPanel { Spacing = 4, Children = { details, actions } });
        }
    }

    private void ShowDelete(ProjectCitation entry)
    {
        var uses = session.QueryCitationUsages(entry.Key, source(), location());
        content.Children.Clear();
        selected = entry;
        RefreshPreview();
        content.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = uses.Count == 0
            ? $"Eliminar {entry.Key}" : $"Eliminar {entry.Key}. Usos en {string.Join(", ", uses.Take(30).Select(x => $"{x.File} ({x.Line})"))}." });
        var replacements = session.ReadBibliography(source(), location()).Entries.Where(other => other.Key != entry.Key).ToArray();
        var replacement = new ComboBox { Header = "Reemplazar por", ItemsSource = replacements, MinWidth = 270 };
        content.Children.Add(replacement);
        var confirm = ActionButton("Eliminar y reemplazar", () => Run(() =>
        {
            if (replacement.SelectedItem is ProjectCitation other) { delete(entry.Key, other.Key); RenderLibrary(); }
        }));
        confirm.IsEnabled = false;
        replacement.SelectionChanged += (_, _) => confirm.IsEnabled = replacement.SelectedItem is not null;
        content.Children.Add(confirm);
        content.Children.Add(ActionButton("Eliminar y limpiar las citas", () => Run(() => { delete(entry.Key, null); RenderLibrary(); })));
        content.Children.Add(ActionButton("Cancelar", RenderLibrary));
    }

    private void RenderImport()
    {
        var raw = new TextBox { Header = "Pega BibTeX", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 85 };
        var input = Field("DOI");
        var candidates = new ListView { MaxHeight = 125, SelectionMode = ListViewSelectionMode.Single };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        content.Children.Add(raw);
        content.Children.Add(candidates);
        content.Children.Add(status);
        content.Children.Add(ActionButton("Abrir entrada seleccionada", () =>
        {
            if (candidates.SelectedItem is ProjectCitation entry) Edit(entry, duplicate: true, keepKey: true);
        }));
        content.Children.Add(input);
        var lookup = new Button { Content = "Resolver DOI" };
        lookup.Click += (_, _) => _ = ResolveAsync();
        content.Children.Add(lookup);
        raw.TextChanged += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(raw.Text)) { candidates.ItemsSource = null; status.Text = ""; return; }
            Run(() =>
            {
                var result = session.ParseBibtex(raw.Text);
                candidates.ItemsSource = result.Entries;
                var known = session.ReadBibliography(source(), location()).Entries;
                var unique = new HashSet<string>(StringComparer.Ordinal);
                var dois = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var count = result.Entries.Count(entry => !unique.Add(entry.Key) || entry.Doi.Length > 0 && !dois.Add(entry.Doi) ||
                    known.Any(other => other.Key == entry.Key || entry.Doi.Length > 0 && other.Doi.Equals(entry.Doi, StringComparison.OrdinalIgnoreCase)));
                status.Text = result.Error ?? $"{result.Entries.Count} entradas · {count} duplicadas por clave o DOI";
            });
        };
        candidates.SelectionChanged += (_, _) => { selected = candidates.SelectedItem as ProjectCitation; RefreshPreview(); };

        async Task ResolveAsync()
        {
            lookup.IsEnabled = false;
            status.Text = "Resolviendo DOI…";
            try
            {
                var entry = await resolver.ResolveAsync(input.Text);
                if (disposed) return;
                if (entry.Bibtex is { } bibtex)
                {
                    raw.Text = bibtex;
                    if (candidates.Items.Count == 1) candidates.SelectedIndex = 0;
                }
                else
                {
                    Edit(new("", CitationKind.Article, entry.Author, entry.Title, entry.Year, entry.Publication, entry.Doi),
                        duplicate: true);
                }
            }
            catch (Exception error)
            {
                if (!disposed) Report(error.Message);
            }
            finally { lookup.IsEnabled = true; }
        }
    }

    private void Edit(ProjectCitation? entry, bool duplicate = false, bool keepKey = false)
    {
        filling = true;
        editingKey = duplicate ? null : entry?.Key;
        key.Text = duplicate && !keepKey ? "" : entry?.Key ?? "";
        author.Text = entry?.Author ?? "";
        title.Text = entry?.Title ?? "";
        year.Text = entry?.Year ?? "";
        publication.Text = entry?.Publication ?? "";
        doi.Text = duplicate && !keepKey ? "" : entry?.Doi ?? "";
        url.Text = entry?.Url ?? "";
        kind.SelectedIndex = (int)(entry?.Kind ?? CitationKind.Article);
        filling = false;
        tabs.SelectedItem = tabs.Items[1];
        RenderSection();
    }

    private ProjectCitation ReadForm() => new(key.Text.Trim(), (CitationKind)Math.Max(0, kind.SelectedIndex),
        author.Text.Trim(), title.Text.Trim(), year.Text.Trim(), publication.Text.Trim(), doi.Text.Trim(), url.Text.Trim());

    private void SaveForm()
    {
        var entry = ReadForm();
        var known = session.ReadBibliography(source(), location()).Entries;
        if (entry.Title.Length == 0) { Report("Escribe un título."); return; }
        if (entry.Key.Length == 0)
        {
            var seed = Slug(entry.Author.Split(" and ")[0].Split(',')[0].Split(' ').LastOrDefault() ?? "") +
                entry.Year + Slug(entry.Title.Split(' ')[0]);
            if (seed.Length == 0) seed = "fuente";
            var id = seed;
            for (var index = 2; known.Any(other => other.Key == id); index++) id = seed + index;
            entry = entry with { Key = id };
        }
        if (known.Any(other => other.Key == entry.Key && other.Key != editingKey ||
            entry.Doi.Length > 0 && other.Key != editingKey && other.Doi.Equals(entry.Doi, StringComparison.OrdinalIgnoreCase)))
        {
            Report("Ya existe una fuente con esa clave o DOI.");
            return;
        }
        save(entry, editingKey);
        selected = entry;
        tabs.SelectedItem = tabs.Items[0];
        feedback.IsOpen = false;
    }

    private void RefreshPreview()
    {
        if (selected is not { Title.Length: > 0 } entry || styles.SelectedIndex < 0)
        {
            previewInline.Text = previewReference.Text = "";
            return;
        }
        var result = session.FormatCitationPreview(entry with { Key = entry.Key.Length == 0 ? "clave" : entry.Key },
            (BibliographyStyle)styles.SelectedIndex);
        previewInline.Text = result.Inline;
        previewReference.Text = result.Bibliography;
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (InvalidOperationException error) { Report(error.Message); }
    }

    private void Report(string message)
    {
        feedback.Message = message;
        feedback.Severity = InfoBarSeverity.Warning;
        feedback.IsOpen = true;
    }

    private static TextBox Field(string label) => new() { Header = label, MaxLength = 600 };
    private static Button ActionButton(string text, Action action)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => action();
        return button;
    }
    private static string Slug(string text) => new(text.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant()
        .Where(ch => char.IsAsciiLetterOrDigit(ch)).Take(30).ToArray());
}
