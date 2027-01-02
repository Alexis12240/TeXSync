using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>Buscar y Reemplazar, en una barra que flota sobre el documento (Ctrl+F, Ctrl+H, F3). Lo encontrado se lista en el panel de navegación.</summary>
public sealed partial class MainWindow
{
    /// <summary>Resultados que se listan como mucho; la cuenta y la navegación llegan a todos.</summary>
    private const int MaxListed = 500;

    private bool _listing;

    /// <summary>Lo encontrado en el código, y cuál es el de ahora; -1 si ninguno.</summary>
    private List<(int Start, int Length)> _codeMatches = [];
    private int _codeMatch = -1;

    /// <summary>En LaTeX se busca en el código, que es donde se escribe, mientras se vea.</summary>
    private bool SearchesCode => IsLatex && OnScreen(_code);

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
            if (SearchesCode)
            {
                ReplaceInCode();
            }
            else
            {
                Pages.ReplaceCurrent(ReplaceBox.Text ?? string.Empty);
            }

            ShowMatches();
        };
        ReplaceAllButton.Click += (_, _) =>
        {
            var count = _pdf is { } pdf ? pdf.MatchCount : SearchesCode ? ReplaceAllInCode() : Pages.ReplaceAll(ReplaceBox.Text ?? string.Empty);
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
                if (_pdf is { } pdf)
                {
                    pdf.SelectMatch(MatchList.SelectedIndex);
                }
                else if (SearchesCode)
                {
                    ShowCodeMatch(MatchList.SelectedIndex);
                }
                else
                {
                    Pages.SelectMatch(MatchList.SelectedIndex);
                }

                SearchStatus.Text = MatchCountText();
            }
        };

        // Intro busca el siguiente (Mayús+Intro, el anterior); Esc cierra la barra.
        SearchBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Next(e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                e.Handled = true;
            }
        };
        ReplaceBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                ReplaceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled = true;
            }
        };
        ShowReplaceButton.IsCheckedChanged += (_, _) => ShowReplace(ShowReplaceButton.IsChecked == true);
        FindRailButton.Click += (_, _) =>
        {
            if (_searching)
            {
                CloseSearch();
            }
            else
            {
                OpenSearch(replace: false);
            }
        };
        FindIsland.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                CloseSearch();
                e.Handled = true;
            }
        };

        Pages.DocumentChanged += (_, _) =>
        {
            if (_searching)
            {
                ShowMatches();
            }
        };
        _code.TextShown += (_, _) =>
        {
            // También el que cambia al escribir en las páginas: lo encontrado antes ya no estaría en su sitio.
            if (_searching && SearchesCode)
            {
                FindInCode();
                ShowMatches();
            }
        };
        Pages.SelectionChanged += (_, _) =>
        {
            if (_searching)
            {
                SearchStatus.Text = MatchCountText();
            }
        };

        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F, KeyModifiers.Control), Command = new Command(() => OpenSearch(replace: false)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.H, KeyModifiers.Control), Command = new Command(() => OpenSearch(replace: true)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F3), Command = new Command(() => Next(backward: false)) });
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.F3, KeyModifiers.Shift), Command = new Command(() => Next(backward: true)) });
    }

    /// <summary>Se está buscando. La barra tarda un momento más en irse.</summary>
    private bool _searching;

    /// <summary>Abre la barra con lo seleccionado como texto a buscar (si es una sola línea), como Word, y a su lado la navegación.</summary>
    private void OpenSearch(bool replace)
    {
        var opening = !_searching;
        _searching = true;
        if (Settings.Navigation && !NavigationPane.IsVisible)
        {
            OpenNavigation();
        }

        PlaceIsland();
        FindRailButton.Classes.Set("on", true);
        ShowReplaceButton.IsVisible = _pdf is null;
        ShowReplaceButton.IsChecked = _pdf is null && (replace || (!opening && ShowReplaceButton.IsChecked == true));
        if (opening)
        {
            FindIsland.IsVisible = true;
            _ = Motion.EnterAsync(FindIsland, 0, -Motion.Far, Motion.Panel);
        }

        if ((_pdf is { } pdf ? pdf.SelectedText : SearchesCode ? _code.Selected : Pages.SelectedText()) is { Length: > 0 and < 256 } selected && !selected.Contains('\n', StringComparison.Ordinal))
        {
            SearchBox.Text = selected;
        }

        RunSearch();
        var box = replace && _pdf is null && SearchBox.Text is { Length: > 0 } ? ReplaceBox : SearchBox;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>La fila de reemplazar se despliega bajo la de buscar.</summary>
    private void ShowReplace(bool shows)
    {
        const double Whole = 42;
        ShowReplaceIcon.Text = shows ? "\ue5ce" : "\ue5cf";
        var from = ReplaceRow.IsVisible ? ReplaceRow.Height : 0;
        var to = shows ? Whole : 0;
        ReplaceRow.IsVisible = true;
        if (!Motion.Enabled || !IsVisible || !FindIsland.IsVisible)
        {
            Reach(1);
            return;
        }

        var spent = 0.0;
        Motion.Frames(ReplaceRow, elapsed =>
        {
            if (ShowReplaceButton.IsChecked == true != shows)
            {
                return false; // Se cambió de idea a medio camino.
            }

            spent = Math.Min(1, spent + (elapsed / Motion.Menu));
            Reach(1 - Math.Pow(1 - spent, 3));
            return spent < 1;
        });

        void Reach(double part)
        {
            ReplaceRow.Height = from + ((to - from) * part);
            ReplaceRow.IsVisible = part < 1 || shows;
        }
    }

    /// <summary>En la vista dividida, la barra deja a la vista los botones del otro lado.</summary>
    private void PlaceIsland() =>
        FindIsland.Margin = new Thickness(12, _pdf is null && Views.Mode == ViewMode.Split && (_stacked ? _swapped : !_swapped) ? 54 : 12, 28, 12);

    private async void CloseSearch()
    {
        if (!_searching)
        {
            return;
        }

        _searching = false;
        FindRailButton.Classes.Set("on", false);
        _pdf?.SetSearch(null, default);
        Pages.SetSearch(null, default);
        IndexTab.IsChecked = true;
        if (FindIsland.IsKeyboardFocusWithin)
        {
            FocusText();
        }

        await Motion.LeaveAsync(FindIsland, -Motion.Near, Motion.Brief);
        if (!_searching)
        {
            FindIsland.IsVisible = false;
        }
    }

    private void RunSearch()
    {
        if (!_searching)
        {
            return;
        }

        (string.IsNullOrEmpty(SearchBox.Text) ? IndexTab : MatchesTab).IsChecked = true;

        SearchAgain();
    }

    /// <summary>Busca lo mismo donde se ve ahora: el código, las páginas o el PDF.</summary>
    private void SearchAgain()
    {
        if (!_searching)
        {
            return;
        }

        var options = new SearchOptions(MatchCaseBox.IsChecked == true, WholeWordBox.IsChecked == true);
        if (_pdf is { } pdf)
        {
            pdf.SetSearch(SearchBox.Text, options); // Al terminar se enseña lo encontrado.
            return;
        }

        FindInCode();
        Pages.SetSearch(SearchesCode ? null : SearchBox.Text, options);
        ShowMatches();
    }

    private void Next(bool backward)
    {
        if (!_searching)
        {
            OpenSearch(replace: false);
            return;
        }

        if (_pdf is { } pdf)
        {
            pdf.FindNext(backward);
        }
        else if (SearchesCode)
        {
            NextInCode(backward);
        }
        else
        {
            Pages.FindNext(backward);
        }

        SearchStatus.Text = MatchCountText();
        _listing = true;
        MatchList.SelectedIndex = CurrentMatch < MaxListed ? CurrentMatch : -1;
        _listing = false;
    }

    /// <summary>Rellena la lista de resultados con su contexto, la coincidencia en negrita.</summary>
    private void ShowMatches()
    {
        _listing = true;
        MatchList.ItemsSource = (_pdf is { } pdf ? pdf.MatchSnippets(MaxListed) : SearchesCode ? CodeSnippets() : Pages.MatchSnippets(MaxListed)).Select(s => new TextBlock
        {
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            Inlines = [new Run(s.Before), new Run(s.Match) { FontWeight = FontWeight.Bold, Background = Brushes.Gold, Foreground = Brushes.Black }, new Run(s.After)],
        }).ToList();
        MatchList.SelectedIndex = CurrentMatch < MaxListed ? CurrentMatch : -1;
        _listing = false;
        SearchStatus.Text = MatchCountText();
        SyncNavigation();
    }

    private string MatchCountText()
    {
        var count = _pdf is { } pdf ? pdf.MatchCount : SearchesCode ? _codeMatches.Count : Pages.MatchCount;
        if (string.IsNullOrEmpty(SearchBox.Text))
        {
            return string.Empty;
        }

        if (count == 0)
        {
            return "Sin resultados";
        }

        var current = CurrentMatch;
        return current >= 0 ? $"{current + 1} de {count}" : count == 1 ? "1 resultado" : $"{count} resultados";
    }

    private int CurrentMatch => _pdf is { } pdf ? pdf.CurrentMatch : SearchesCode ? _codeMatch : Pages.CurrentMatch;

    private void FindInCode()
    {
        _codeMatches = [];
        _codeMatch = -1;
        if (!SearchesCode || string.IsNullOrEmpty(SearchBox.Text))
        {
            return;
        }

        var pattern = Regex.Escape(SearchBox.Text);
        pattern = WholeWordBox.IsChecked == true ? $@"(?<!\w){pattern}(?!\w)" : pattern;
        _codeMatches = [.. Regex.Matches(_code.Text, pattern, MatchCaseBox.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Select(m => (m.Index, m.Length))];
    }

    private void ShowCodeMatch(int index)
    {
        _codeMatch = index;
        _code.Select(_codeMatches[index].Start, _codeMatches[index].Length);
    }

    private void NextInCode(bool backward)
    {
        if (_codeMatches.Count == 0)
        {
            return;
        }

        var next = _codeMatch >= 0 ? _codeMatch + (backward ? -1 : 1)
            : backward ? _codeMatches.FindLastIndex(m => m.Start < _code.Caret) : _codeMatches.FindIndex(m => m.Start >= _code.Caret);
        ShowCodeMatch((next + _codeMatches.Count) % _codeMatches.Count);
    }

    private void ReplaceInCode()
    {
        if (_codeMatch < 0)
        {
            NextInCode(backward: false);
            return;
        }

        var (start, length) = _codeMatches[_codeMatch];
        _code.Replace(start, length, ReplaceBox.Text ?? string.Empty);
        NextInCode(backward: false);
    }

    private int ReplaceAllInCode()
    {
        var found = _codeMatches;
        var text = new System.Text.StringBuilder(_code.Text);
        foreach (var (start, length) in Enumerable.Reverse(found))
        {
            text.Remove(start, length).Insert(start, ReplaceBox.Text);
        }

        if (found.Count > 0)
        {
            _code.Rewrite(text.ToString());
        }

        return found.Count;
    }

    private List<(string Before, string Match, string After)> CodeSnippets()
    {
        var text = _code.Text;
        return [.. _codeMatches.Take(MaxListed).Select(m =>
        {
            var from = Math.Max(text.LastIndexOf('\n', Math.Max(m.Start - 1, 0)) + 1, m.Start - 30);
            var end = m.Start + m.Length;
            var to = text.IndexOf('\n', end) is >= 0 and var line ? Math.Min(line, end + 40) : Math.Min(text.Length, end + 40);
            var (cutBefore, cutAfter) = (from > 0 && from < m.Start && text[from - 1] != '\n', to < text.Length && text[to] is not ('\n' or '\r'));
            return ((cutBefore ? "…" : string.Empty) + text[Math.Min(from, m.Start)..m.Start], text.Substring(m.Start, m.Length), text[end..to].TrimEnd('\r') + (cutAfter ? "…" : string.Empty));
        })];
    }
}
