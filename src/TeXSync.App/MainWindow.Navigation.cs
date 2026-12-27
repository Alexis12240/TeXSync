using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>El panel de navegación: los títulos del documento, para ir de uno a otro, y lo encontrado al buscar.</summary>
public sealed partial class MainWindow
{
    /// <summary>Un título del índice.</summary>
    /// <param name="Place">Su bloque en el documento o, en un PDF, su página.</param>
    private sealed record IndexEntry(int Level, string? Number, string Title, int Place)
    {
        /// <summary>Tiene otros dentro.</summary>
        public bool HasMore { get; init; }
    }

    private readonly DispatcherTimer _indexTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private List<IndexEntry> _headings = [];

    /// <summary>Los títulos plegados, por su texto: siguen así aunque se escriba más arriba.</summary>
    private readonly HashSet<string> _folded = new(StringComparer.Ordinal);

    private bool _syncingIndex;

    private void BuildNavigation()
    {
        IndexRailButton.Click += (_, _) => ToggleNavigation();
        KeyBindings.Add(new KeyBinding { Gesture = new KeyGesture(Key.D2, KeyModifiers.Alt), Command = new Command(ToggleNavigation) });
        CloseNavigationButton.Click += (_, _) =>
        {
            Settings.Navigation = false;
            CloseNavigation();
        };
        IndexTab.IsCheckedChanged += (_, _) => SyncNavigation();
        IndexList.ItemTemplate = new FuncDataTemplate<IndexEntry>((heading, _) => heading is null ? null : HeadingRow(heading));
        IndexList.SelectionChanged += (_, _) =>
        {
            if (!_syncingIndex && IndexList.SelectedItem is IndexEntry heading)
            {
                GoToHeading(heading);
            }
        };

        _indexTimer.Tick += (_, _) => ReadIndex();
        Pages.DocumentChanged += (_, _) =>
        {
            if (NavigationPane.IsVisible)
            {
                _indexTimer.Stop();
                _indexTimer.Start();
            }
        };
        Pages.Scrolled += (_, _) => FollowIndex();
        _code.Scrolled += (_, _) => FollowIndex();
    }

    private void ToggleNavigation()
    {
        Settings.Navigation = !NavigationPane.IsVisible;
        if (NavigationPane.IsVisible)
        {
            CloseNavigation();
        }
        else
        {
            OpenNavigation();
        }
    }

    private void OpenNavigation()
    {
        if (SideContent is not null)
        {
            CloseSidePanel();
        }

        NavigationPane.IsVisible = true;
        IndexRailButton.Classes.Set("on", true);
        ShowFiles();
        ReadIndex();
        _ = Motion.EnterAsync(NavigationBody, 24, 0, 220);
    }

    private void CloseNavigation()
    {
        if (NavigationPane.IsVisible)
        {
            NavigationPane.IsVisible = false;
            IndexRailButton.Classes.Set("on", false);
            _indexTimer.Stop();
            ShowFiles();
        }
    }

    /// <summary>Lee los títulos de lo que está abierto.</summary>
    private void ReadIndex()
    {
        _indexTimer.Stop();
        if (!NavigationPane.IsVisible)
        {
            return;
        }

        List<IndexEntry> found = _pdf is { } pdf ? [.. pdf.Outline().Select(o => new IndexEntry(o.Level, null, o.Title, o.Page))]
            : Pages.Document is { } document ? [.. new ReferenceIndex(document, live: false).Outline.Select(h => new IndexEntry(h.Level, h.Number, h.Paragraph.PlainText.Trim(), h.Block)).Where(h => h.Title.Length > 0)]
            : [];

        // El de más arriba queda pegado al borde, aunque el documento empiece por subsecciones.
        var top = found.Count > 0 ? found.Min(h => h.Level) - 1 : 0;
        _headings = [.. found.Select((h, i) => h with { Level = h.Level - top, HasMore = i + 1 < found.Count && found[i + 1].Level > h.Level })];
        FillIndex();
    }

    private void FillIndex()
    {
        var shown = new List<IndexEntry>();
        var hidden = int.MaxValue; // Dentro de uno plegado no se ve nada más hondo que él.
        foreach (var heading in _headings)
        {
            if (heading.Level > hidden)
            {
                continue;
            }

            hidden = heading.HasMore && _folded.Contains(heading.Title) ? heading.Level : int.MaxValue;
            shown.Add(heading);
        }

        _syncingIndex = true;
        if (IndexList.ItemsSource is not List<IndexEntry> before || !before.SequenceEqual(shown))
        {
            IndexList.ItemsSource = shown;
        }

        _syncingIndex = false;
        FollowIndex();
        SyncNavigation();
    }

    /// <summary>Marca el título por el que va la vista.</summary>
    private void FollowIndex()
    {
        if (!NavigationPane.IsVisible || IndexTab.IsChecked != true || IndexList.ItemsSource is not List<IndexEntry> shown)
        {
            return;
        }

        var at = _pdf is { } pdf ? pdf.ShownPage : OnScreen(Pages) ? Pages.TopBlock : TopBlock();
        var last = shown.FindLastIndex(h => h.Place <= (at ?? 0));
        if (last >= 0 && IndexList.SelectedItem is IndexEntry chosen && chosen.Place == _wentTo && _wentTo >= at)
        {
            return; // Se fue a uno que no llega a quedar arriba del todo, como el último.
        }

        _wentTo = -1;
        if (IndexList.SelectedIndex != last)
        {
            _syncingIndex = true;
            IndexList.SelectedIndex = last;
            _syncingIndex = false;
        }
    }

    /// <summary>El sitio al que se fue desde el índice; -1 si después se siguió leyendo.</summary>
    private int _wentTo = -1;

    private void GoToHeading(IndexEntry heading)
    {
        _wentTo = heading.Place;
        if (_pdf is { } pdf)
        {
            pdf.GoToPage(heading.Place);
            return;
        }

        Pages.PlaceCaret(heading.Place, string.Empty);
        if (OnScreen(_code) && OffsetOf(heading.Place) is { } offset)
        {
            Follow(() => _code.ShowAtTop(offset));
        }

        foreach (var view in new[] { Pages, _side }.Where(v => OnScreen(v) && (v == Pages || _shownKind == SideKind.Page)))
        {
            Follow(() => view.ShowBlock(heading.Place));
        }
    }

    /// <summary>Enseña la lista elegida o, si está vacía, por qué.</summary>
    private void SyncNavigation()
    {
        var index = IndexTab.IsChecked == true;
        IndexList.IsVisible = index;
        MatchList.IsVisible = !index;
        NavigationEmpty.IsVisible = (index ? IndexList.ItemCount : MatchList.ItemCount) == 0;
        NavigationEmpty.Text = !index ? string.IsNullOrEmpty(SearchBox.Text) ? "Escribe en la barra de búsqueda y aquí verás cada resultado con su texto." : "No hay resultados."
            : _pdf is not null ? "Este PDF no trae índice."
            : IsLatex ? "Aún no hay títulos. Aparecen aquí al escribir \\section{...} o \\chapter{...}."
            : "Aún no hay títulos. Da a un párrafo el estilo Título 1 o Título 2 y aparecerá aquí.";
    }

    private Grid HeadingRow(IndexEntry heading)
    {
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontWeight = heading.Level == 1 ? FontWeight.SemiBold : FontWeight.Normal };
        if (heading.Number is { Length: > 0 } number)
        {
            text.Inlines =
            [
                new Avalonia.Controls.Documents.Run(number.Trim() + "  ") { [!Avalonia.Controls.Documents.TextElement.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SubBrush") },
                new Avalonia.Controls.Documents.Run(heading.Title),
            ];
        }
        else
        {
            text.Text = heading.Title;
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*"), ColumnSpacing = 4, Margin = new Thickness((heading.Level - 1) * 14, 0, 0, 0), Children = { text } };
        Grid.SetColumn(text, 1);
        ToolTip.SetTip(row, heading.Title);
        if (heading.HasMore)
        {
            var folded = _folded.Contains(heading.Title);
            var fold = new Button { Classes = { "fold" }, Content = SidePieces.Icon(folded ? "\ue5cc" : "\ue5cf") };
            AutomationProperties.SetName(fold, (folded ? "Desplegar " : "Plegar ") + heading.Title);
            fold.Click += (_, _) =>
            {
                if (!_folded.Remove(heading.Title))
                {
                    _folded.Add(heading.Title);
                }

                IndexList.ItemsSource = null; // La flecha cambia aunque la lista sea la misma.
                FillIndex();
            };
            row.Children.Add(fold);
        }

        return row;
    }
}
