using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Panel de navegación con Buscar y Reemplazar, como el de Word (Ctrl+F, Ctrl+H, F3).</summary>
public sealed partial class MainWindow
{
    /// <summary>Resultados que se listan como mucho; la cuenta y la navegación llegan a todos.</summary>
    private const int MaxListed = 500;

    private bool _listing;

    private void BuildSearchControls()
    {
        FindButton.Click += (_, _) => OpenSearch(replace: false);
        ReplaceRibbonButton.Click += (_, _) => OpenSearch(replace: true);
        CloseSearchButton.Click += (_, _) => CloseSearch();
        SearchBox.TextChanged += (_, _) => RunSearch();
        MatchCaseBox.IsCheckedChanged += (_, _) => RunSearch();
        WholeWordBox.IsCheckedChanged += (_, _) => RunSearch();
        NextMatchButton.Click += (_, _) => Next(backward: false);
        PreviousMatchButton.Click += (_, _) => Next(backward: true);
        ReplaceButton.Click += (_, _) =>
        {
            Pages.ReplaceCurrent(ReplaceBox.Text ?? string.Empty);
            ShowMatches();
        };
        ReplaceAllButton.Click += (_, _) =>
        {
            var count = Pages.ReplaceAll(ReplaceBox.Text ?? string.Empty);
            ShowMatches();
            SearchStatus.Text = count switch
            {
                0 => "No se reemplazó nada",
                1 => "Se reemplazó 1 resultado",
                _ => $"Se reemplazaron {count} resultados",
            };
        };
        MatchList.SelectionChanged += (_, _) =>
        {
            if (!_listing && MatchList.SelectedIndex >= 0)
            {
                Pages.SelectMatch(MatchList.SelectedIndex);
                SearchStatus.Text = MatchCountText();
            }
        };

        // Intro busca el siguiente (Mayús+Intro, el anterior); Esc cierra el panel.
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Next(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
            }
        };
        SearchPane.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseSearch();
                e.Handled = true;
            }
        };

        Pages.DocumentChanged += (_, _) =>
        {
            if (SearchPane.IsVisible)
            {
                ShowMatches();
            }
        };
        Pages.SelectionChanged += (_, _) =>
        {
            if (SearchPane.IsVisible)
            {
                SearchStatus.Text = MatchCountText();
            }
        };

        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F, KeyModifiers.Control), Command = new Command(() => OpenSearch(replace: false)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.H, KeyModifiers.Control), Command = new Command(() => OpenSearch(replace: true)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F3), Command = new Command(() => Next(backward: false)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F3, KeyModifiers.Shift), Command = new Command(() => Next(backward: true)) });
    }

    /// <summary>Abre el panel con lo seleccionado como texto a buscar (si es una sola línea), como Word.</summary>
    private void OpenSearch(bool replace)
    {
        SearchPane.IsVisible = true;
        if (Pages.SelectedText() is { Length: > 0 and < 256 } selected && !selected.Contains('\n', StringComparison.Ordinal))
        {
            SearchBox.Text = selected;
        }

        RunSearch();
        var box = replace ? ReplaceBox : SearchBox;
        box.Focus();
        box.SelectAll();
    }

    private void CloseSearch()
    {
        SearchPane.IsVisible = false;
        Pages.SetSearch(null, default);
        Pages.Focus();
    }

    private void RunSearch()
    {
        if (!SearchPane.IsVisible)
        {
            return;
        }

        Pages.SetSearch(SearchBox.Text, new SearchOptions(MatchCaseBox.IsChecked == true, WholeWordBox.IsChecked == true));
        ShowMatches();
    }

    private void Next(bool backward)
    {
        if (!SearchPane.IsVisible)
        {
            OpenSearch(replace: false);
            return;
        }

        Pages.FindNext(backward);
        SearchStatus.Text = MatchCountText();
        _listing = true;
        MatchList.SelectedIndex = Pages.CurrentMatch < MaxListed ? Pages.CurrentMatch : -1;
        _listing = false;
    }

    /// <summary>Rellena la lista de resultados con su contexto, la coincidencia en negrita.</summary>
    private void ShowMatches()
    {
        _listing = true;
        MatchList.ItemsSource = Pages.MatchSnippets(MaxListed).Select(s => new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Inlines = [new Run(s.Before), new Run(s.Match) { FontWeight = FontWeight.Bold, Background = Brushes.Gold }, new Run(s.After)],
        }).ToList();
        MatchList.SelectedIndex = Pages.CurrentMatch < MaxListed ? Pages.CurrentMatch : -1;
        _listing = false;
        SearchStatus.Text = MatchCountText();
    }

    private string MatchCountText()
    {
        var count = Pages.MatchCount;
        if (string.IsNullOrEmpty(SearchBox.Text))
        {
            return string.Empty;
        }

        if (count == 0)
        {
            return "No hay resultados";
        }

        var current = Pages.CurrentMatch;
        return current >= 0 ? $"Resultado {current + 1} de {count}" : count == 1 ? "1 resultado" : $"{count} resultados";
    }
}
