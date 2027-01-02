using System.Collections.Immutable;
using Avalonia;
using TeXSync.Model;

namespace TeXSync.Rendering;

/// <summary>Buscar y reemplazar, como el panel de navegación y el cuadro Buscar y reemplazar de Word.</summary>
internal sealed partial class DocumentEditor
{
    private (string Query, SearchOptions Options)? _search;
    private (Document Document, ImmutableArray<TextMatch> Matches)? _found;

    /// <summary>Coincidencias de la búsqueda activa en el documento actual, en orden de lectura.</summary>
    public ImmutableArray<TextMatch> Matches
    {
        get
        {
            if (_search is not var (query, options))
            {
                return [];
            }

            if (_found is not ({ } document, var matches) || !ReferenceEquals(document, Document))
            {
                matches = [.. Document.Find(query, options)];
                _found = (Document, matches);
            }

            return matches;
        }
    }

    /// <summary>Coincidencia seleccionada ahora (su índice en <see cref="Matches"/>); -1 si la selección no es una.</summary>
    public int CurrentMatch => Selection() is ({ } from, { } to) ? Matches.IndexOf(new TextMatch(from, to)) : -1;

    /// <summary>Empieza o cambia la búsqueda (vacía o <c>null</c> la quita): se resaltan todas las coincidencias.</summary>
    public void SetSearch(string? query, SearchOptions options = default)
    {
        _search = string.IsNullOrEmpty(query) ? null : (query, options);
        _found = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Selecciona la coincidencia siguiente al cursor (o la anterior), y vuelve a empezar al llegar al final, como
    /// Buscar siguiente. Devuelve <c>false</c> si no hay ninguna.
    /// </summary>
    public bool FindNext(bool backward = false)
    {
        var matches = Matches;
        if (matches.IsEmpty)
        {
            return false;
        }

        var current = CurrentMatch;
        int next;
        if (current >= 0)
        {
            next = (current + (backward ? matches.Length - 1 : 1)) % matches.Length;
        }
        else if (Caret is { } caret)
        {
            var from = Selection()?.From ?? caret;
            next = backward ? matches.LastIndexOf(matches.LastOrDefault(m => m.From < from)) : matches.IndexOf(matches.FirstOrDefault(m => m.From >= from));
            next = next >= 0 ? next : backward ? matches.Length - 1 : 0;
        }
        else
        {
            next = 0;
        }

        Select(matches[next]);
        return true;
    }

    /// <summary>
    /// Reemplaza la coincidencia seleccionada y pasa a la siguiente, como Reemplazar de Word; si la selección no es
    /// una coincidencia, solo busca la siguiente. Devuelve <c>true</c> si reemplazó algo.
    /// </summary>
    public bool ReplaceCurrent(string replacement)
    {
        var current = CurrentMatch;
        if (_search is not var (query, options) || current < 0 || !Document.CanReplace(Matches[current]) || Document.IsDeleted(Matches[current]))
        {
            FindNext();
            return false;
        }

        var (document, caret) = Replaced(Document, Matches[current], Document.ReplacementOf(Matches[current], query, replacement, options));
        Commit(null, document, caret, null, null);
        FindNext();
        return true;
    }

    /// <summary>Reemplaza todas las coincidencias en un solo paso que se deshace de una vez; devuelve cuántas.</summary>
    public int ReplaceAll(string replacement)
    {
        if (_search is not var (query, options))
        {
            return 0;
        }

        var (document, count) = Document.ReplaceAll(query, replacement, options, (d, match, text) => Replaced(d, match, text).Document);
        if (count > 0)
        {
            Commit(null, document, Caret is { } caret && caret.Paragraph.Steps.Length > 0 ? caret with { Offset = 0 } : null, null, null);
        }

        return count;
    }

    /// <summary>Con control de cambios, lo reemplazado también deja su rastro.</summary>
    private (Document Document, TextPosition Caret) Replaced(Document document, TextMatch match, string text) =>
        Tracking ? document.Replace(match, text, NewRevision(Wrapper.Deletion), NewRevision(Wrapper.Insertion)) : document.Replace(match, text);

    /// <summary>Rectángulos de las coincidencias de la búsqueda en una página, para resaltarlas.</summary>
    public IEnumerable<Rect> MatchBoxes(int page)
    {
        if (_search is null || page >= Pages.Length)
        {
            yield break;
        }

        var byParagraph = Matches.GroupBy(m => m.From.Paragraph).ToDictionary(g => g.Key, g => g.ToList());
        if (byParagraph.Count == 0)
        {
            yield break;
        }

        foreach (var line in PageLines(page))
        {
            if (!byParagraph.TryGetValue(new BlockPath(line.Path), out var matches))
            {
                continue;
            }

            foreach (var match in matches)
            {
                foreach (var box in line.BoundsOf(match.From.Offset, match.To.Offset))
                {
                    yield return box;
                }
            }
        }
    }

    /// <summary>Selecciona la coincidencia <paramref name="index"/> de <see cref="Matches"/>; <c>false</c> si no existe.</summary>
    public bool SelectMatch(int index)
    {
        var matches = Matches;
        if (index < 0 || index >= matches.Length)
        {
            return false;
        }

        Select(matches[index]);
        return true;
    }

    private void Select(TextMatch match)
    {
        SelectedImage = null;
        Anchor = match.From;
        Caret = match.To;
        _lastEdit = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
