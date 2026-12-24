using System.Collections.Immutable;
using Avalonia.Controls;
using TeXSync.Model;

namespace TeXSync.App;

/// <summary>
/// Cuadro Insertar cita: buscar y elegir fuentes, con páginas y texto antes o después, y ver cómo queda en el estilo del
/// documento. Devuelve la cita o <c>null</c> si se cancela.
/// </summary>
public sealed partial class CitationDialog : Window
{
    private readonly CitationStyle _style;
    private readonly Func<ImmutableArray<Work>> _current;
    private ImmutableArray<Work> _works;

    public CitationDialog()
        : this([], CitationStyle.Apa, () => Task.FromResult(false), () => [])
    {
    }

    /// <param name="manage">Abre el administrador de fuentes.</param>
    /// <param name="current">Las fuentes del documento tras administrarlas.</param>
    internal CitationDialog(ImmutableArray<Work> works, CitationStyle style, Func<Task<bool>> manage, Func<ImmutableArray<Work>> current)
    {
        InitializeComponent();
        _style = style;
        _current = current;
        _works = works;
        Fill();
        Search.TextChanged += (_, _) => Fill();
        foreach (var box in new[] { Pages, Prefix, Suffix })
        {
            box.TextChanged += (_, _) => ShowPreview();
        }

        NoAuthor.IsCheckedChanged += (_, _) => ShowPreview();
        NoYear.IsCheckedChanged += (_, _) => ShowPreview();
        Works.SelectionChanged += (_, _) => ShowPreview();
        Works.DoubleTapped += (_, _) => Accept();
        SourcesButton.Click += async (_, _) =>
        {
            await manage();
            _works = _current();
            Fill();
        };
        OkButton.Click += (_, _) => Accept();
        CancelButton.Click += (_, _) => Close(null);
        Opened += (_, _) => Search.Focus();
    }

    /// <summary>Una fuente en la lista: «Pérez et al. (2010) · Título».</summary>
    private sealed record Item(Work Work)
    {
        public override string ToString()
        {
            var authors = Work.Creators.Length switch
            {
                0 => string.Empty,
                1 => Work.Creators[0].Family,
                2 => Work.Creators[0].Family + " y " + Work.Creators[1].Family,
                _ => Work.Creators[0].Family + " et al.",
            };
            return (authors + (Work.Year is { } year ? " (" + year + ")" : string.Empty)).Trim() + " · " + (Work.Title ?? Work.Key);
        }
    }

    private void Fill()
    {
        var selected = Works.SelectedItems?.OfType<Item>().Select(i => i.Work.Key).ToHashSet(StringComparer.Ordinal) ?? [];
        var words = (Search.Text ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var items = _works.Select(w => new Item(w))
            .Where(i => words.All(word => (i + " " + i.Work.Key + " " + i.Work.Container).Contains(word, StringComparison.CurrentCultureIgnoreCase)))
            .ToList();
        Works.ItemsSource = items;
        foreach (var item in items.Where(i => selected.Contains(i.Work.Key)))
        {
            Works.SelectedItems?.Add(item);
        }

        if (Works.SelectedItems is { Count: 0 } && items.Count == 1)
        {
            Works.SelectedIndex = 0;
        }

        ShowPreview();
    }

    private CitationRequest? Request()
    {
        var keys = Works.SelectedItems?.OfType<Item>().Select(i => i.Work.Key).ToImmutableArray() ?? [];
        static string? Text(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? null : box.Text.Trim();
        return keys.IsEmpty ? null : new CitationRequest(keys, Text(Pages), Text(Prefix), Text(Suffix), NoAuthor.IsChecked == true, NoYear.IsChecked == true);
    }

    private void ShowPreview()
    {
        var works = _works.ToDictionary(w => w.Key, StringComparer.Ordinal);
        Preview.Text = Request() is { } request
            ? Citations.Cite(_style, request, works, key => _works.IndexOf(works[key]) + 1)
            : "Elige una o varias fuentes.";
        OkButton.IsEnabled = Request() is not null;
    }

    private void Accept()
    {
        if (Request() is { } request)
        {
            Close(request);
        }
    }
}
