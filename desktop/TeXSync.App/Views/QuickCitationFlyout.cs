// SPDX-License-Identifier: Apache-2.0
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TeXSync.Interop;

namespace TeXSync.App.Views;

internal static class QuickCitationFlyout
{
    internal static void Show(FrameworkElement target, IReadOnlyList<ProjectCitation> entries,
        Action<ProjectCitation> insert, Action<bool> manage)
    {
        var search = new AutoSuggestBox { PlaceholderText = "Clave, autor, título, año o DOI", Width = 350,
            DisplayMemberPath = nameof(ProjectCitation.Title), TextMemberPath = nameof(ProjectCitation.Key),
            ItemsSource = entries.Take(6).ToArray(), UpdateTextOnSelect = false };
        var add = new Button { Content = "+ Nueva cita…" };
        var import = new Button { Content = "Importar DOI o BibTeX…" };
        var sections = new StackPanel { Spacing = 8, Children = { search, add, import } };
        var flyout = new Flyout { Content = sections };
        search.TextChanged += (_, args) =>
        {
            if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
                search.ItemsSource = Filter(entries, search.Text).Take(6).ToArray();
        };
        search.QuerySubmitted += (_, args) =>
        {
            var entry = args.ChosenSuggestion as ProjectCitation ?? Filter(entries, args.QueryText).FirstOrDefault();
            if (entry is null) return;
            flyout.Hide();
            insert(entry);
        };
        add.Click += (_, _) => OpenManager(false);
        import.Click += (_, _) => OpenManager(true);
        flyout.Opened += (_, _) =>
        {
            search.Focus(FocusState.Programmatic);
            search.IsSuggestionListOpen = entries.Count > 0;
        };
        flyout.ShowAt(target);

        void OpenManager(bool imported)
        {
            flyout.Hide();
            target.DispatcherQueue.TryEnqueue(() => manage(imported));
        }
    }

    internal static IEnumerable<ProjectCitation> Filter(IEnumerable<ProjectCitation> entries, string filter) =>
        entries.Where(entry => new[] { entry.Key, entry.Author, entry.Title, entry.Year, entry.Doi }
            .Any(value => value.Contains(filter.Trim(), StringComparison.CurrentCultureIgnoreCase)));
}
