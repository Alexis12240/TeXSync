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
    private readonly Dictionary<int, PdfReading> _readings = [];
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    /// <summary>Donde empezó la selección y donde está ahora: la página y el puesto de la letra que sigue, en el orden en que se lee.</summary>
    private (int Page, int At)? _anchor;
    private (int Page, int At)? _caret;

    private string _query = string.Empty;
    private SearchOptions _options;
    private List<(int Page, int First, int Last, string Before, string Match, string After)> _matches = [];

    public event Action? SelectionChanged;

    /// <summary>Terminó una búsqueda, que se hace aparte.</summary>
    public event Action? SearchChanged;

    private ImmutableArray<PdfLetter> LettersOf(int page) => _letters.TryGetValue(page, out var known) ? known : _letters[page] = _file.Letters(page);

    private PdfReading ReadingOf(int page) => _readings.TryGetValue(page, out var known) ? known : _readings[page] = new PdfReading(LettersOf(page), _sizes[page].Width, _sizes[page].Height);

    /// <summary>Olvida las letras de una página, o las de todas, porque cambiaron.</summary>
    private void ForgetText(int? page = null)
    {
        if (page is { } one)
        {
            _letters.Remove(one);
            _readings.Remove(one);
            return;
        }

        _letters.Clear();
        _readings.Clear();
    }

    /// <summary>Si es una palabra en algún idioma. Con ella se sabe si el guion al final de un renglón parte una palabra o es suyo.</summary>
    public Func<string, bool>? KnowsWord { get; set; }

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
            yield return (page, page == selection.First.Page ? selection.First.At : 0, page == selection.Last.Page ? selection.Last.At : ReadingOf(page).Count);
        }
    }

    /// <summary>El texto seleccionado, con sus párrafos enteros: sin los renglones de la página ni las palabras que parten.</summary>
    public string SelectedText => PdfReading.TextOf([.. SelectedParts().Select(p => (ReadingOf(p.Page), p.First, p.End))], KnowsWord).ReplaceLineEndings();

    public void SelectPage()
    {
        (_anchor, _caret) = ((_shown - 1, 0), (_shown - 1, ReadingOf(_shown - 1).Count));
        ShowSelection();
    }

    private void ShowSelection()
    {
        _sheets.Redraw();
        SelectionChanged?.Invoke();
    }

    private bool IsOverText(int page, double x, double y) => ReadingOf(page).IsOver(x, y);

    private void SelectWord(int page, double x, double y)
    {
        var reading = ReadingOf(page);
        if (reading.WordAt(reading.PlaceAt(x, y)) is var (first, end) && first < end)
        {
            (_anchor, _caret) = ((page, first), (page, end));
            ShowSelection();
        }
    }

    private void RenderText(DrawingContext context, int page)
    {
        for (var i = 0; i < _matches.Count; i++)
        {
            if (_matches[i].Page == page && _matches[i].Last < LettersOf(page).Length)
            {
                foreach (var box in MatchBoxes(_matches[i]))
                {
                    context.FillRectangle(i == CurrentMatch ? CurrentMatchBrush : MatchBrush, OnSheets(page, box));
                }
            }
        }

        foreach (var part in SelectedParts().Where(p => p.Page == page && p.First < p.End))
        {
            context.DrawGeometry(SelectionBrush, null, OutlineOf([.. ReadingOf(page).Boxes(part.First, part.End, filled: true).Select(b => OnSheets(page, b))]));
        }
    }

    private IEnumerable<PdfBox> MatchBoxes((int Page, int First, int Last, string, string, string) match) =>
        ReadingOf(match.Page).PlacesOf(match.First, match.Last).SelectMany(p => ReadingOf(match.Page).Boxes(p.First, p.End));

    /// <summary>
    /// Una sola figura con unos rectángulos que van de arriba abajo: los que se tocan comparten contorno, y donde dos se pisan no se ve más
    /// oscuro, porque se pinta una vez.
    /// </summary>
    private static StreamGeometry OutlineOf(List<Rect> rows)
    {
        const double round = 3;
        var outline = new StreamGeometry();
        using var context = outline.Open();
        context.SetFillRule(FillRule.NonZero);
        for (var first = 0; first < rows.Count;)
        {
            var end = first + 1;
            while (end < rows.Count && Math.Abs(rows[end].Top - rows[end - 1].Bottom) < 0.01 && rows[end].Left < rows[end - 1].Right - (round * 2) && rows[end].Right > rows[end - 1].Left + (round * 2))
            {
                end++;
            }

            // Baja por la derecha y sube por la izquierda. Dos bordes casi iguales son el mismo: el de más afuera.
            var stack = rows[first..end];
            for (var i = 1; i < stack.Count; i++)
            {
                var (above, below, near) = (stack[i - 1], stack[i], stack[i].Height * 0.3);
                var (left, right) = (Math.Abs(above.Left - below.Left) < near ? Math.Min(above.Left, below.Left) : double.NaN, Math.Abs(above.Right - below.Right) < near ? Math.Max(above.Right, below.Right) : double.NaN);
                (stack[i - 1], stack[i]) = (Fit(above, left, right), Fit(below, left, right));
            }

            var corners = new List<Point>();
            foreach (var row in stack)
            {
                corners.AddRange([row.TopRight, row.BottomRight]);
            }

            foreach (var row in stack.AsEnumerable().Reverse())
            {
                corners.AddRange([row.BottomLeft, row.TopLeft]);
            }

            Draw(corners);
            first = end;
        }

        return outline;

        static Rect Fit(Rect row, double left, double right) => new(new Point(double.IsNaN(left) ? row.Left : left, row.Top), new Point(double.IsNaN(right) ? row.Right : right, row.Bottom));

        void Draw(List<Point> corners)
        {
            // Sin los que no doblan.
            corners = [.. corners.Where((c, i) => corners[(i + 1) % corners.Count] != c)];
            corners = [.. corners.Where((c, i) => corners[(i + corners.Count - 1) % corners.Count] is var before && corners[(i + 1) % corners.Count] is var after && !((before.X == c.X && c.X == after.X) || (before.Y == c.Y && c.Y == after.Y)))];
            for (var i = 0; i < corners.Count; i++)
            {
                var (before, corner, after) = (corners[(i + corners.Count - 1) % corners.Count], corners[i], corners[(i + 1) % corners.Count]);
                var (enter, leave) = (Toward(corner, before), Toward(corner, after));
                if (i == 0)
                {
                    context.BeginFigure(enter, isFilled: true);
                }
                else
                {
                    context.LineTo(enter);
                }

                context.QuadraticBezierTo(corner, leave);
            }

            context.EndFigure(isClosed: true);
        }

        static Point Toward(Point corner, Point other)
        {
            var length = Point.Distance(corner, other);
            return corner + ((other - corner) * (Math.Min(round, length / 2) / length));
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
        if (MatchBoxes(match).FirstOrDefault() is { Width: > 0 } row)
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
