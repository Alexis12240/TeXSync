using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using TeXSync.Model;
using TeXSync.Pdfium;

namespace TeXSync.Rendering;

/// <summary>El texto de un PDF: seleccionarlo, copiarlo y buscar en él.</summary>
public sealed partial class PdfView
{
    private readonly Dictionary<int, ImmutableArray<PdfLetter>> _letters = [];
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    /// <summary>Donde empezó la selección y donde está ahora: la página y el hueco entre dos de sus letras.</summary>
    private (int Page, int At)? _anchor;
    private (int Page, int At)? _caret;

    private string _query = string.Empty;
    private SearchOptions _options;
    private List<(int Page, int First, int Last, string Before, string Match, string After)> _matches = [];

    public event Action? SelectionChanged;

    /// <summary>Terminó una búsqueda, que se hace aparte.</summary>
    public event Action? SearchChanged;

    private ImmutableArray<PdfLetter> LettersOf(int page) => _letters.TryGetValue(page, out var known) ? known : _letters[page] = _file.Letters(page);

    // ---- Selección ----

    public bool HasSelection => Selection() is not null;

    private ((int Page, int At) First, (int Page, int At) Last)? Selection() =>
        _anchor is not { } anchor || _caret is not { } caret || anchor == caret ? null
        : anchor.CompareTo(caret) < 0 ? (anchor, caret) : (caret, anchor);

    /// <summary>Lo seleccionado de cada página: su primera letra y la que sigue a la última.</summary>
    private IEnumerable<(int Page, int First, int End)> SelectedParts()
    {
        if (Selection() is not { } selection)
        {
            yield break;
        }

        for (var page = selection.First.Page; page <= selection.Last.Page; page++)
        {
            yield return (page, page == selection.First.Page ? selection.First.At : 0, page == selection.Last.Page ? selection.Last.At : LettersOf(page).Length);
        }
    }

    public string SelectedText => string.Join('\n', SelectedParts().Select(p => string.Concat(LettersOf(p.Page)[p.First..p.End].Select(l => l.Text)))).ReplaceLineEndings().Trim();

    public void SelectPage()
    {
        (_anchor, _caret) = ((_shown - 1, 0), (_shown - 1, LettersOf(_shown - 1).Length));
        ShowSelection();
    }

    private void ShowSelection()
    {
        _sheets.Redraw();
        SelectionChanged?.Invoke();
    }

    /// <summary>El hueco entre letras más cercano a un punto.</summary>
    private int PlaceAt(int page, double x, double y)
    {
        var letters = LettersOf(page);
        var (best, distance) = (0, double.MaxValue);
        for (var i = 0; i < letters.Length; i++)
        {
            var box = letters[i].Box;
            if (box.Width <= 0 || letters[i].Text.Length == 0)
            {
                continue;
            }

            var down = Math.Max(0, Math.Max(box.Top - y, y - box.Bottom));
            var across = Math.Max(0, Math.Max(box.Left - x, x - box.Right));
            if ((down * 8) + across < distance)
            {
                distance = (down * 8) + across;
                best = x > (box.Left + box.Right) / 2 ? i + 1 : i;
            }
        }

        return best;
    }

    private bool IsOverText(int page, double x, double y) => LettersOf(page).Any(l => l.Box.Width > 0 && l.Text.Length > 0 && l.Box.Contains(x, y));

    private void SelectWord(int page, double x, double y)
    {
        var letters = LettersOf(page);
        var at = Math.Clamp(PlaceAt(page, x, y), 0, Math.Max(0, letters.Length - 1));
        bool IsWord(int i) => i >= 0 && i < letters.Length && letters[i].Text is { Length: > 0 } text && (char.IsLetterOrDigit(text[0]) || char.IsSurrogate(text[0]) || text[0] == '_');
        at = IsWord(at) ? at : at - 1;
        if (!IsWord(at))
        {
            return;
        }

        var (first, end) = (at, at + 1);
        while (IsWord(first - 1))
        {
            first--;
        }

        while (IsWord(end))
        {
            end++;
        }

        (_anchor, _caret) = ((page, first), (page, end));
        ShowSelection();
    }

    /// <summary>Un rectángulo por renglón de unas letras seguidas.</summary>
    private List<PdfBox> Rows(int page, int first, int end)
    {
        var rows = new List<PdfBox>();
        foreach (var letter in LettersOf(page)[first..end].Where(l => l.Box.Width > 0 && l.Text is { Length: > 0 } and not "\n"))
        {
            if (rows.Count > 0 && rows[^1] is var row && Math.Abs(((row.Top + row.Bottom) / 2) - ((letter.Box.Top + letter.Box.Bottom) / 2)) < Math.Max(row.Height, letter.Box.Height) * 0.6 && letter.Box.Left > row.Left - 1)
            {
                rows[^1] = row.Union(letter.Box);
            }
            else
            {
                rows.Add(letter.Box);
            }
        }

        return rows;
    }

    private void RenderText(DrawingContext context, int page)
    {
        for (var i = 0; i < _matches.Count; i++)
        {
            if (_matches[i].Page == page && _matches[i].Last < LettersOf(page).Length)
            {
                foreach (var row in Rows(page, _matches[i].First, _matches[i].Last + 1))
                {
                    context.FillRectangle(i == CurrentMatch ? CurrentMatchBrush : MatchBrush, OnSheets(page, row));
                }
            }
        }

        foreach (var part in SelectedParts().Where(p => p.Page == page))
        {
            foreach (var row in Rows(page, part.First, part.End))
            {
                context.FillRectangle(SelectionBrush, OnSheets(page, row));
            }
        }
    }

    // ---- Buscar ----

    public int MatchCount => _matches.Count;

    /// <summary>El resultado de ahora, desde 0; -1 si ninguno.</summary>
    public int CurrentMatch { get; private set; } = -1;

    /// <summary>Lo que rodea a cada resultado, para listarlos.</summary>
    public IReadOnlyList<(string Before, string Match, string After)> MatchSnippets(int most) => [.. _matches.Take(most).Select(m => (m.Before, m.Match, m.After))];

    /// <summary>Busca en todo el archivo, aparte; al terminar se produce <see cref="SearchChanged"/>. Sin texto, deja de buscar.</summary>
    public void SetSearch(string? text, SearchOptions options)
    {
        (_query, _options) = (text?.Trim() ?? string.Empty, options);
        FindAll();
    }

    private async void FindAll()
    {
        _searchTimer.Stop();
        var (query, options, file, version) = (_query, _options, _file, _file.Version);
        List<(int Page, int First, int Last, string Before, string Match, string After)> found = [];
        if (query.Length > 0)
        {
            var words = string.Join(@"\s+", query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var pattern = new Regex(options.WholeWord ? $@"(?<!\w){words}(?!\w)" : words, options.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var (known, count) = (_letters.ToDictionary(), PageCount);
            var read = await Task.Run(() =>
            {
                for (var page = 0; page < count && !_disposed; page++)
                {
                    var letters = known.TryGetValue(page, out var own) ? own : known[page] = file.Letters(page);
                    Find(pattern, page, letters, found);
                }

                return known;
            });
            if (_disposed || file != _file || version != file.Version || query != _query || options != _options)
            {
                return; // Ya se busca otra cosa.
            }

            foreach (var (page, letters) in read)
            {
                _letters[page] = letters;
            }
        }

        _matches = found;
        CurrentMatch = -1;
        _sheets.Redraw();
        SearchChanged?.Invoke();
    }

    private static void Find(Regex pattern, int page, ImmutableArray<PdfLetter> letters, List<(int, int, int, string, string, string)> found)
    {
        var text = new StringBuilder();
        var owners = new List<int>();
        for (var i = 0; i < letters.Length; i++)
        {
            text.Append(letters[i].Text);
            owners.AddRange(Enumerable.Repeat(i, letters[i].Text.Length));
        }

        var whole = text.ToString();
        foreach (Match match in pattern.Matches(whole))
        {
            var (from, end) = (Math.Max(0, match.Index - 30), match.Index + match.Length);
            found.Add((page, owners[match.Index], owners[end - 1], whole[from..match.Index].Replace('\n', ' '), match.Value.Replace('\n', ' '), whole[end..Math.Min(whole.Length, end + 40)].Replace('\n', ' ')));
        }
    }

    public void SelectMatch(int index)
    {
        if (index < 0 || index >= _matches.Count)
        {
            return;
        }

        CurrentMatch = index;
        var match = _matches[index];
        if (Rows(match.Page, match.First, match.Last + 1) is [var row, ..])
        {
            Reveal(match.Page, row);
        }

        _sheets.Redraw();
    }

    /// <summary>El resultado siguiente o el anterior; el primero, desde la página que se ve.</summary>
    public void FindNext(bool backward)
    {
        if (_matches.Count == 0)
        {
            return;
        }

        var next = CurrentMatch >= 0 ? CurrentMatch + (backward ? -1 : 1)
            : backward ? _matches.FindLastIndex(m => m.Page < _shown) : Math.Max(0, _matches.FindIndex(m => m.Page >= _shown - 1));
        SelectMatch((next + _matches.Count) % _matches.Count);
    }
}
